using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Localization;
using GameInterface.Services.Hideouts;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.SiegeEvents.Messages;
using Helpers;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Threading;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace GameInterface.Services.SiegeEvents.Handlers;

/// <summary>
/// [Client] The player's side of the keep (lord's hall) stage: the troop picker behind the encounter's Attack option,
/// the stage messages, and the keep mission request once the roster locked.
/// </summary>
internal sealed class SiegeKeepEntryHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<SiegeKeepEntryHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly INetworkConfig configuration;
    private readonly ITroopSelectionEntries selectionEntries;
    private readonly BattleStartCoordinator battleStarts;
    private readonly ConcurrentDictionary<string, PendingEntry> pendingEntries = new();

    public SiegeKeepEntryHandler(IMessageBroker messageBroker, INetwork network, IObjectManager objectManager,
        INetworkConfig configuration, ITroopSelectionEntries selectionEntries, BattleStartCoordinator battleStarts)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.configuration = configuration;
        this.selectionEntries = selectionEntries;
        this.battleStarts = battleStarts;
        messageBroker.Subscribe<NetworkSiegeKeepEntryReply>(Handle_EntryReply);
        messageBroker.Subscribe<NetworkSiegeKeepPhaseChanged>(Handle_PhaseChanged);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkSiegeKeepEntryReply>(Handle_EntryReply);
        messageBroker.Unsubscribe<NetworkSiegeKeepPhaseChanged>(Handle_PhaseChanged);
    }

    /// <summary>Opens the troop picker for the keep, called from the encounter's Attack option.</summary>
    internal void OpenTroopSelection(MenuCallbackArgs args, MapEvent battle)
    {
        if (!objectManager.TryGetIdWithLogging(battle, out var mapEventId)) return;
        Logger.Information("Attack on the keep of {MapEventId}: asking the server for this player's place", mapEventId);
        if (!RequestBlocking(mapEventId, queryOnly: true, Array.Empty<HideoutTroopSelectionEntry>(), out var reply)) return;

        if (reply.IsLocked)
        {
            RequestKeepMission(mapEventId);
            return;
        }

        if (reply.EscortAllowance == 0)
        {
            SubmitSelection(mapEventId, selectionEntries.CreateHeroOnlyRoster(Hero.MainHero));
            return;
        }

        // Both count the player's own hero, which the picker keeps selected.
        var maximum = reply.EscortAllowance + 1;
        var minimum = 1;
        var selected = MobilePartyHelper.GetStrongestAndPriorTroops(MobileParty.MainParty, maximum, includePlayer: true);
        args.MenuContext.OpenTroopSelection(MobileParty.MainParty.MemberRoster, selected,
            character => !character.IsPlayerCharacter,
            roster => SubmitSelection(mapEventId, roster), maximum, minimum);
        TextObject chooseTroopsText = new TextObject("{=str_coop_siege_keep_choose_troops}Choose up to {TROOP_COUNT} troops for the keep. " +
                "The assault starts in {SECONDS} seconds.")
            .SetTextVariable("TROOP_COUNT", reply.EscortAllowance)
            .SetTextVariable("SECONDS", reply.SecondsRemaining);
        InformationText.Show(chooseTroopsText);
    }

    private void SubmitSelection(string mapEventId, TroopRoster selected)
    {
        if (selected == null || !selectionEntries.TryCreateEntries(selected, out var troops)) return;
        if (!RequestBlocking(mapEventId, queryOnly: false, troops, out var reply)) return;
        if (!reply.IsLocked)
        {
            var troopsReadyText = new TextObject("{=str_coop_siege_keep_troops_ready}Your keep troops are ready. " +
                "Waiting for the other players.");
            InformationText.Show(troopsReadyText);
        }
    }

    private bool RequestBlocking(string mapEventId, bool queryOnly, HideoutTroopSelectionEntry[] troops,
        out NetworkSiegeKeepEntryReply reply)
    {
        reply = default;
        var requestId = Guid.NewGuid().ToString();
        var pending = new PendingEntry();
        pendingEntries[requestId] = pending;
        try
        {
            network.SendAll(new NetworkSiegeKeepEntryRequest(requestId, mapEventId, queryOnly, troops));
            if (!GameThread.WaitWhilePumping(() => pending.Completed.IsSet,
                    DateTime.UtcNow + configuration.ObjectCreationTimeout))
            {
                var timeoutText = new TextObject("{=str_coop_siege_keep_request_timeout}The server has not answered the keep request. " +
                    "Try again.");
                InformationText.Show(timeoutText);
                return false;
            }
            reply = pending.Reply;
            if (reply.Accepted) return true;

            // The server still sends its own reason text; only the fallback is localized here.
            var fallback = new TextObject("{=str_coop_siege_keep_join_failed}Unable to join the keep battle.");
            TextObject reason = LiteralText.OrFallback(reply.Reason, fallback);
            InformationText.Show(reason);
            return false;
        }
        finally
        {
            pendingEntries.TryRemove(requestId, out _);
        }
    }

    private void Handle_EntryReply(MessagePayload<NetworkSiegeKeepEntryReply> payload)
    {
        if (!pendingEntries.TryGetValue(payload.What.RequestId, out var pending)) return;
        pending.Reply = payload.What;
        pending.Completed.Set();
    }

    private void Handle_PhaseChanged(MessagePayload<NetworkSiegeKeepPhaseChanged> payload)
    {
        var message = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<MapEvent>(message.MapEventId, out var mapEvent)) return;
            if (!ReferenceEquals(MobileParty.MainParty?.MapEvent, mapEvent)) return;

            Logger.Information("Keep stage {Phase} for {MapEventId}: seated={Seated} escorts={Escorts}",
                message.Phase, message.MapEventId, message.IsSeated, message.EscortAllowance);
            ApplyPhase(mapEvent, message);
        }, context: nameof(Handle_PhaseChanged));
    }

    private void ApplyPhase(MapEvent mapEvent, NetworkSiegeKeepPhaseChanged message)
    {
        switch (message.Phase)
        {
            case SiegeKeepPhase.Choosing:
                ResetLocalWallsResult(mapEvent);
                if (!message.IsSeated)
                {
                    var noPlaceText = new TextObject("{=str_coop_siege_keep_walls_taken_no_place}Walls taken. " +
                        "The defenders fell back to the keep. " +
                        "The keep has no place left for you, you will see the result.");
                    InformationText.Show(noPlaceText);
                    return;
                }
                TextObject wallsTakenText = new TextObject("{=str_coop_siege_keep_walls_taken_choose}Walls taken. " +
                        "The defenders fell back to the keep. " +
                        "Attack to choose up to {TROOP_COUNT} troops within {SECONDS} seconds.")
                    .SetTextVariable("TROOP_COUNT", message.EscortAllowance)
                    .SetTextVariable("SECONDS", message.SecondsRemaining);
                InformationText.Show(wallsTakenText);
                return;
            case SiegeKeepPhase.Locked:
                if (!message.IsSeated)
                {
                    var battleStartedText = new TextObject("{=str_coop_siege_keep_battle_started}The keep battle has started. " +
                        "You will see the result.");
                    InformationText.Show(battleStartedText);
                    return;
                }
                var assaultStartingText = new TextObject("{=str_coop_siege_keep_assault_starting}The keep assault is starting.");
                InformationText.Show(assaultStartingText);
                RequestKeepMission(message.MapEventId);
                return;
            case SiegeKeepPhase.Closed:
                var notStartedText = new TextObject("{=str_coop_siege_keep_assault_not_started}The keep assault did not start. " +
                    "Press Attack to try again.");
                InformationText.Show(notStartedText);
                return;
        }
    }

    // The walls mission left its local pull-back (or a lagging victory) here; the server's event stays unresolved.
    private static void ResetLocalWallsResult(MapEvent mapEvent)
    {
        if (mapEvent.BattleState == BattleState.None) return;

        using (new AllowedThread())
        {
            mapEvent.ResetBattleState();
        }
    }

    // The server answers through the normal mission start, which opens the keep for every seated player.
    private void RequestKeepMission(string mapEventId)
    {
        if (!objectManager.TryGetIdWithLogging(MobileParty.MainParty, out var partyId)) return;
        if (!battleStarts.RequestBlocking(BattleStartMode.Mission, mapEventId, partyId))
        {
            var openFailedText = new TextObject("{=str_coop_siege_keep_open_failed}Unable to open the keep battle. " +
                "Press Attack to try again.");
            InformationText.Show(openFailedText);
        }
    }

    private sealed class PendingEntry
    {
        public ManualResetEventSlim Completed { get; } = new(false);
        public NetworkSiegeKeepEntryReply Reply;
    }
}
