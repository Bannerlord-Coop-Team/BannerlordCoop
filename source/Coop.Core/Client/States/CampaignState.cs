// Ignore Spelling: Finalizer

using Common;
using Common.Messaging;
using Common.Network;
using Coop.Core.Client.Messages;
using Coop.Core.Common;
using Coop.Core.Server.Connections.Messages;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.Time.Interfaces;
using GameInterface.Services.UI.Interfaces;
using GameInterface.Services.UI.Messages;
using System.Globalization;
using System;
using System.Threading;
using TaleWorlds.Localization;

namespace Coop.Core.Client.States;

/// <summary>
/// State controller for campaign client state
/// </summary>
public class CampaignState : ClientStateBase
{
    private readonly IMessageBroker messageBroker;
    private readonly ILoadingInterface loadingInterface;
    private readonly IGameStateInterface gameStateInterface;
    private readonly ICoopFinalizer coopFinalizer;
    private readonly INetwork network;
    private readonly IMapTimeTrackerInterface mapTimeTrackerInterface;
    private readonly bool waitingForJoinCatchUp;
    private bool replayAppliedQueued;
    private int lastReplayBatchId;
    private IDisposable joinCatchUpDrainBudget;
    private volatile bool baselineResponseExpected;
    private volatile bool finalBaselineResponseExpected;
    private int successfulBaselines;
    private volatile bool waitingForTimeCatchUp;
    private volatile bool finalTimeCatchUp;
    private volatile bool timeCatchUpCheckQueued;
    private volatile bool waitingForWorldReady;
    private volatile bool joinCompletionQueued;
    private volatile int lastJoinPacketsRemaining = -1;
#if DEBUG
    private int baselineRequestsSent;
    private int baselineApplicationFailures;

    internal string DebugJoinState =>
        $"state={nameof(CampaignState)} waitingForJoinCatchUp={waitingForJoinCatchUp} " +
        $"baselineResponseExpected={baselineResponseExpected} " +
        $"finalBaselineResponseExpected={finalBaselineResponseExpected} " +
        $"successfulBaselines={successfulBaselines} baselineRequestsSent={baselineRequestsSent} " +
        $"baselineApplicationFailures={baselineApplicationFailures} " +
        $"waitingForTimeCatchUp={waitingForTimeCatchUp} finalTimeCatchUp={finalTimeCatchUp} " +
        $"waitingForWorldReady={waitingForWorldReady} joinCompletionQueued={joinCompletionQueued} " +
        $"joinPacketsRemaining={lastJoinPacketsRemaining}";
#endif

    public CampaignState(
        IClientLogic logic,
        IMessageBroker messageBroker,
        INetwork network,
        ILoadingInterface loadingInterface,
        IGameStateInterface gameStateInterface,
        ICoopFinalizer coopFinalizer,
        IMapTimeTrackerInterface mapTimeTrackerInterface) : base(logic)
    {
        this.messageBroker = messageBroker;
        this.loadingInterface = loadingInterface;
        this.gameStateInterface = gameStateInterface;
        this.coopFinalizer = coopFinalizer;
        this.network = network;
        this.mapTimeTrackerInterface = mapTimeTrackerInterface;
        waitingForJoinCatchUp = logic.State is LoadingState;

        messageBroker.Subscribe<MainMenuEntered>(Handle_MainMenuEntered);
        messageBroker.Subscribe<MissionStateEntered>(Handle_MissionStateEntered);
        if (waitingForJoinCatchUp)
        {
            mapTimeTrackerInterface.ResetForCampaignJoin();
            messageBroker.Subscribe<NetworkJoinSync>(Handle_JoinSync);
            messageBroker.Subscribe<JoinCampaignBaselineApplied>(Handle_JoinCampaignBaselineApplied);
            messageBroker.Subscribe<CampaignTimeSampleReceived>(Handle_CampaignTimeSampleReceived);
        }

        loadingInterface.SetLoadingMessage(
            new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign").ToString(),
            new TextObject("{=str_coop_connection_creating_remote_heroes}Creating remote player heroes...").ToString());

        if (waitingForJoinCatchUp)
            joinCatchUpDrainBudget = GameThread.Instance.LimitFrameDrain(
                TimeSpan.FromMilliseconds(8), NetworkJoinLimits.ReplayAppliedTimeout);
        try
        {
            network.SendAll(new NetworkPlayerCampaignEntered());
        }
        catch
        {
            ReleaseJoinCatchUpDrainBudget();
            throw;
        }

        if (!waitingForJoinCatchUp)
        {
            CompleteCampaignEntry();
        }
    }

    public override void Dispose()
    {
        ReleaseJoinCatchUpDrainBudget();
        messageBroker.Unsubscribe<MainMenuEntered>(Handle_MainMenuEntered);
        messageBroker.Unsubscribe<MissionStateEntered>(Handle_MissionStateEntered);
        if (waitingForJoinCatchUp)
        {
            messageBroker.Unsubscribe<NetworkJoinSync>(Handle_JoinSync);
            messageBroker.Unsubscribe<JoinCampaignBaselineApplied>(Handle_JoinCampaignBaselineApplied);
            messageBroker.Unsubscribe<CampaignTimeSampleReceived>(Handle_CampaignTimeSampleReceived);
        }
    }

    internal void Handle_JoinSync(MessagePayload<NetworkJoinSync> obj)
    {
        if (obj.What.Signal == JoinSyncSignal.ReplayBatchComplete)
        {
            int batchId = obj.What.ReplayBatchId;
            if (batchId <= 0 || batchId <= lastReplayBatchId) return;
            lastReplayBatchId = batchId;
            // The acknowledgement runs after earlier queued applications, even in a nested pump.
            GameThread.EnqueueSafe(() =>
            {
                if (!ReferenceEquals(Logic.State, this)) return;
                SendJoinSignal(JoinSyncSignal.ReplayBatchApplied, batchId);
            }, context: nameof(JoinSyncSignal.ReplayBatchComplete));
            return;
        }

        if (obj.What.Signal == JoinSyncSignal.ReplayComplete)
        {
            if (replayAppliedQueued) return;

            replayAppliedQueued = true;
            GameThread.RunSafe(() =>
            {
                if (ReferenceEquals(Logic.State, this) == false) return;

                baselineResponseExpected = true;
                SendJoinSignal(JoinSyncSignal.ReplayApplied);
            }, context: nameof(JoinSyncSignal.ReplayComplete));
            return;
        }

        if (obj.What.Signal != JoinSyncSignal.WorldReady ||
            !waitingForWorldReady || joinCompletionQueued) return;

        joinCompletionQueued = true;
        GameThread.RunSafe(() =>
        {
            if (ReferenceEquals(Logic.State, this) == false) return;

            CompleteCampaignEntry();
            SendJoinSignal(JoinSyncSignal.CatchUpApplied);
        }, context: nameof(JoinSyncSignal.WorldReady));
    }

    internal void Handle_JoinCampaignBaselineApplied(MessagePayload<JoinCampaignBaselineApplied> obj)
    {
        if (!baselineResponseExpected || waitingForTimeCatchUp || waitingForWorldReady) return;

        bool isFinalBaseline = finalBaselineResponseExpected;
        baselineResponseExpected = false;
        finalBaselineResponseExpected = false;

        SetCatchUpLoadingMessage();
        if (!obj.What.Success)
        {
#if DEBUG
            baselineApplicationFailures++;
#endif
            RequestBaseline(isFinalBaseline);
            return;
        }

        if (isFinalBaseline)
        {
            waitingForTimeCatchUp = true;
            finalTimeCatchUp = true;
            return;
        }

        successfulBaselines++;
        if (successfulBaselines < 2)
        {
            RequestBaseline(isFinalBaseline: false);
            return;
        }

        waitingForTimeCatchUp = true;
        finalTimeCatchUp = false;
    }

    private void RequestBaseline(bool isFinalBaseline)
    {
#if DEBUG
        baselineRequestsSent++;
#endif
        waitingForTimeCatchUp = false;
        finalTimeCatchUp = false;
        mapTimeTrackerInterface.ResetForCampaignJoin();
        baselineResponseExpected = true;
        finalBaselineResponseExpected = isFinalBaseline;
        SendJoinSignal(JoinSyncSignal.BaselineRequested);
    }

    private void UpdateJoinProgress(int packetsRemaining)
    {
        if (packetsRemaining < 0 || joinCompletionQueued ||
            packetsRemaining == lastJoinPacketsRemaining) return;

        lastJoinPacketsRemaining = packetsRemaining;
        GameThread.RunSafe(() =>
        {
            if (ReferenceEquals(Logic.State, this) == false || joinCompletionQueued) return;
            SetCatchUpLoadingMessage();
        }, context: nameof(UpdateJoinProgress));
    }

    private void SetCatchUpLoadingMessage()
    {
        string description = lastJoinPacketsRemaining switch
        {
            > 0 => new TextObject("{=str_coop_connection_catching_up_remaining}Catching up to the host... {COUNT} packets remaining")
                .SetTextVariable("COUNT", lastJoinPacketsRemaining.ToString("N0", CultureInfo.InvariantCulture))
                .ToString(),
            0 => new TextObject("{=str_coop_connection_finishing_sync}Finishing synchronization...").ToString(),
            _ => new TextObject("{=str_coop_connection_catching_up}Catching up to the host...").ToString(),
        };

        loadingInterface.SetLoadingMessage(new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign").ToString(), description);
    }

    internal void Handle_CampaignTimeSampleReceived(MessagePayload<CampaignTimeSampleReceived> obj)
    {
        UpdateJoinProgress(obj.What.JoinPacketsRemaining);

        if (!waitingForTimeCatchUp || timeCatchUpCheckQueued) return;

        timeCatchUpCheckQueued = true;
        GameThread.RunSafe(() =>
        {
            try
            {
                if (ReferenceEquals(Logic.State, this) == false) return;
                bool timeCaughtUp = mapTimeTrackerInterface.TryCompleteCampaignJoinCatchUp(
                    out bool baselineRefreshRequired);
                if (timeCaughtUp && baselineRefreshRequired)
                {
                    RequestBaseline(finalTimeCatchUp);
                    return;
                }

                bool packetBacklogAcceptable = finalTimeCatchUp &&
                    obj.What.JoinPacketsRemaining >= 0 &&
                    obj.What.JoinPacketsRemaining <= NetworkJoinSync.CompletionPacketThreshold;
                if (!timeCaughtUp && !packetBacklogAcceptable)
                {
                    return;
                }

                waitingForTimeCatchUp = false;
                if (finalTimeCatchUp)
                {
                    finalTimeCatchUp = false;
                    waitingForWorldReady = true;
                    SendJoinSignal(JoinSyncSignal.FinalBaselineApplied);
                    return;
                }

                mapTimeTrackerInterface.ResetForCampaignJoin();
                baselineResponseExpected = true;
                finalBaselineResponseExpected = true;
                SendJoinSignal(JoinSyncSignal.BaselineApplied);
            }
            finally
            {
                timeCatchUpCheckQueued = false;
            }
        }, context: nameof(Handle_CampaignTimeSampleReceived));
    }

    private void SendJoinSignal(JoinSyncSignal signal, int replayBatchId = 0) =>
        network.SendAll(new NetworkJoinSync(signal, replayBatchId));

    private void ReleaseJoinCatchUpDrainBudget() =>
        Interlocked.Exchange(ref joinCatchUpDrainBudget, null)?.Dispose();

    private void CompleteCampaignEntry()
    {
        ReleaseJoinCatchUpDrainBudget();
        messageBroker.Publish(this, new PlayerKillFeedColorResendRequested());
        loadingInterface.HideLoadingScreen();
        messageBroker.Publish(this, new ClientCampaignReady());
    }

    internal void Handle_MissionStateEntered(MessagePayload<MissionStateEntered> obj)
    {
        Logic.SetState<MissionState>();
    }

    internal void Handle_MainMenuEntered(MessagePayload<MainMenuEntered> obj)
    {
        coopFinalizer.Finalize(new TextObject("{=str_coop_connection_client_stopped}Client has been stopped").ToString());
    }

    public override void EnterMissionState()
    {
        // Mission state may be removed in the future
    }

    public override void EnterMainMenu()
    {
        gameStateInterface.GoToMainMenu();
    }

    public override void Connect()
    {
    }

    public override void Disconnect()
    {
        gameStateInterface.GoToMainMenu();
    }

    public override void ExitGame()
    {
    }

    public override void LoadSavedData()
    {
    }

    public override void StartCharacterCreation()
    {
    }

    public override void EnterCampaignState()
    {
    }

    public override void ValidateModules()
    {
    }
}
