using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Villages.Data;
using GameInterface.Services.Villages.Interfaces;
using Serilog;
using System;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Villages;

/// <summary>Defers a client's force-transfer loot screen until the current mission ends.</summary>
public interface IClientDeferredForceTransferScreenTracker
{
    /// <summary>[Client, game thread] Open the authorized loot screen now or on the first tick after the mission.</summary>
    void OpenForceTransferLootScreen(ForceTransferPoolData pool);
}

/// <inheritdoc cref="IClientDeferredForceTransferScreenTracker"/>
internal sealed class ClientDeferredForceTransferScreenTracker : IClientDeferredForceTransferScreenTracker, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<ClientDeferredForceTransferScreenTracker>();

    private readonly IMessageBroker messageBroker;
    private readonly IVillageHostileActionInterface villageHostileActionInterface;
    private ForceTransferPoolData? parkedForceTransferScreen;

    public ClientDeferredForceTransferScreenTracker(IMessageBroker messageBroker, IVillageHostileActionInterface villageHostileActionInterface)
    {
        this.messageBroker = messageBroker;
        this.villageHostileActionInterface = villageHostileActionInterface;
        messageBroker.Subscribe<CampaignTick>(Handle_CampaignTick);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<CampaignTick>(Handle_CampaignTick);
        parkedForceTransferScreen = null;
    }

    public void OpenForceTransferLootScreen(ForceTransferPoolData pool) =>
        OpenForceTransferLootScreen(pool, IsInMission());

    internal void OpenForceTransferLootScreen(ForceTransferPoolData pool, bool inMission)
    {
        // Opening the screen during a battle interrupts the mission's exit flow.
        if (inMission)
        {
            ParkForceTransferScreen(pool);
            Logger.Information(
                "ForceTransfer loot screen deferred until mission end (Action={Action}, Settlement={SettlementId}, Request={RequestId})",
                pool.Action,
                pool.SettlementId,
                pool.RequestId);
            return;
        }

        villageHostileActionInterface.OpenForceTransferLootScreenNow(pool);
    }

    private void Handle_CampaignTick(MessagePayload<CampaignTick> payload) =>
        OpenParkedForceTransferScreen(IsInMission());

    internal void OpenParkedForceTransferScreen(bool inMission)
    {
        if (inMission) return;
        if (parkedForceTransferScreen is not ForceTransferPoolData pool) return;
        parkedForceTransferScreen = null;

        Logger.Information(
            "ForceTransfer deferred loot screen opened after mission (Action={Action}, Settlement={SettlementId}, Request={RequestId})",
            pool.Action,
            pool.SettlementId,
            pool.RequestId);
        // The parked pool opens as received. The server validates it when the player clicks Done.
        villageHostileActionInterface.OpenForceTransferLootScreenNow(pool);
    }

    private void ParkForceTransferScreen(ForceTransferPoolData pool)
    {
        // Keep the most recent reward if two authorizations arrive before the next eligible tick.
        if (parkedForceTransferScreen is ForceTransferPoolData parkedPool)
        {
            Logger.Warning(
                "ForceTransfer deferred screen replaced (OldRequest={OldRequestId}, NewRequest={NewRequestId})",
                parkedPool.RequestId,
                pool.RequestId);
        }

        parkedForceTransferScreen = pool;
    }

    private static bool IsInMission()
    {
        return MissionState.Current != null || Mission.Current != null;
    }
}
