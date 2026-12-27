using Common;
using Common.Logging;
using Common.Network;
using Common.Util;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

/// <summary>What became of a battle start on this client.</summary>
internal enum PlayerBattleOpening
{
    /// <summary>The battle is not this player's, or never arrived.</summary>
    None,
    /// <summary>The server had already closed the battle for one of the two.</summary>
    AlreadyClosed,
    Opened
}

/// <summary>[Client] Puts this player into a battle the server created for two player parties.</summary>
internal interface IPlayerBattleOpener
{
    /// <summary>Waits until the battle reached this client and opens its encounter. <paramref name="localParty"/> is this player's
    /// party, or null when the answer is <see cref="PlayerBattleOpening.None"/>.</summary>
    PlayerBattleOpening TryOpen(NetworkPlayerPartyBattleStarted message, out MobileParty localParty);

    /// <summary>Remembers that the server closed the party's encounter, which can arrive before the battle's start. A null map event
    /// id closes any battle start of that party.</summary>
    void RecordClosed(string partyId, string mapEventId);

    /// <summary>Forgets an earlier close, because a new talk of the party began.</summary>
    void ForgetClosed(string partyId);
}

/// <inheritdoc cref="IPlayerBattleOpener"/>
internal sealed class PlayerBattleOpener : IPlayerBattleOpener
{
    private static readonly ILogger Logger = LogManager.GetLogger<PlayerBattleOpener>();

    private readonly IObjectManager objectManager;
    private readonly INetworkConfig configuration;

    // Player party id to the map event its close named.
    private readonly Dictionary<string, string> closedBattleMapEventIds = new Dictionary<string, string>();

    public PlayerBattleOpener(IObjectManager objectManager, INetworkConfig configuration)
    {
        this.objectManager = objectManager;
        this.configuration = configuration;
    }

    public void RecordClosed(string partyId, string mapEventId) => closedBattleMapEventIds[partyId] = mapEventId;

    public void ForgetClosed(string partyId) => closedBattleMapEventIds.Remove(partyId);

    public PlayerBattleOpening TryOpen(NetworkPlayerPartyBattleStarted message, out MobileParty localParty)
    {
        localParty = null;
        if (!TryResolvePlayerBattle(message, out var attacker, out var defender, out var mapEvent))
            return PlayerBattleOpening.None;

        var localSide = GetLocalBattleSide(attacker, defender);
        if (localSide == BattleSideEnum.None)
            return PlayerBattleOpening.None;

        localParty = localSide == BattleSideEnum.Attacker ? attacker.MobileParty : defender.MobileParty;
        if (IsPlayerBattleClosed(message))
        {
            closedBattleMapEventIds.Remove(message.AttackerPartyId);
            closedBattleMapEventIds.Remove(message.DefenderPartyId);
            return PlayerBattleOpening.AlreadyClosed;
        }

        OpenPlayerBattle(attacker, defender, mapEvent, localSide);
        return PlayerBattleOpening.Opened;
    }

    private bool IsPlayerBattleClosed(NetworkPlayerPartyBattleStarted message)
        => IsPartyEncounterClosed(message.AttackerPartyId, message.MapEventId) ||
           IsPartyEncounterClosed(message.DefenderPartyId, message.MapEventId);

    // A battle's close names its map event, so it must not close that party's encounter in a later battle.
    private bool IsPartyEncounterClosed(string partyId, string mapEventId)
        => partyId != null &&
           closedBattleMapEventIds.TryGetValue(partyId, out var closedMapEventId) &&
           ClosesPlayerBattle(closedMapEventId, mapEventId);

    private static bool ClosesPlayerBattle(string closedMapEventId, string startedMapEventId)
        => closedMapEventId == null || closedMapEventId == startedMapEventId;

    private bool TryResolvePlayerBattle(
        NetworkPlayerPartyBattleStarted message,
        out PartyBase attacker,
        out PartyBase defender,
        out MapEvent mapEvent)
    {
        attacker = null;
        defender = null;
        mapEvent = null;

        var resolvedAttacker = default(PartyBase);
        var resolvedDefender = default(PartyBase);
        var resolvedMapEvent = default(MapEvent);
        var deadline = DateTime.UtcNow + configuration.ObjectCreationTimeout;
        bool IsReady() =>
            objectManager.TryGetObject(message.AttackerPartyId, out resolvedAttacker) &&
            objectManager.TryGetObject(message.DefenderPartyId, out resolvedDefender) &&
            objectManager.TryGetObject(message.MapEventId, out resolvedMapEvent) &&
            IsPlayerBattleReady(resolvedMapEvent, resolvedAttacker, resolvedDefender);

        if (GameThread.WaitWhilePumping(IsReady, deadline))
        {
            attacker = resolvedAttacker;
            defender = resolvedDefender;
            mapEvent = resolvedMapEvent;
            return true;
        }
        Logger.Error(
            "Timed out waiting for player-party battle map event. SessionId={SessionId}, MapEventId={MapEventId}, AttackerPartyId={AttackerPartyId}, DefenderPartyId={DefenderPartyId}",
            message.SessionId,
            message.MapEventId,
            message.AttackerPartyId,
            message.DefenderPartyId);
        return false;
    }

    private static bool IsPlayerBattleReady(MapEvent mapEvent, PartyBase attacker, PartyBase defender)
    {
        if (mapEvent == null || attacker == null || defender == null)
            return false;

        if (attacker.MapEventSide == null || defender.MapEventSide == null)
            return false;

        return HasMapEventParty(attacker.MapEventSide, attacker) &&
               HasMapEventParty(defender.MapEventSide, defender) &&
               (mapEvent.AttackerSide == attacker.MapEventSide || mapEvent.DefenderSide == attacker.MapEventSide) &&
               (mapEvent.AttackerSide == defender.MapEventSide || mapEvent.DefenderSide == defender.MapEventSide);
    }

    private static bool HasMapEventParty(MapEventSide side, PartyBase party)
        => side?.Parties?.Any(p => p.Party == party) == true;

    private static void OpenPlayerBattle(PartyBase attacker, PartyBase defender, MapEvent mapEvent, BattleSideEnum localSide)
    {
        if (PlayerEncounter.Current != null && PlayerEncounter.Battle != mapEvent)
            PlayerEncounter.Finish(true);

        using (new AllowedThread())
        {
            var tracker = mapEvent.TroopUpgradeTracker;
            EncounterManager.RestartPlayerEncounter(attacker, defender);
            RestoreTroopUpgradeTracker(mapEvent, tracker);
        }

        AssignLocalPlayerBattle(attacker, defender, mapEvent, localSide);
    }

    /// <summary>
    /// [Client, under AllowedThread] Restarting finishes a joined encounter, and vanilla LeaveBattle then drops the main
    /// party's tracker that the server keeps, so a later hero hit would find none. The party is re-attached right after.
    /// </summary>
    internal static void RestoreTroopUpgradeTracker(MapEvent mapEvent, TroopUpgradeTracker tracker)
    {
        if (tracker == null || mapEvent.IsFinalized || mapEvent.TroopUpgradeTracker != null) return;

        mapEvent.TroopUpgradeTracker = tracker;
    }

    private static BattleSideEnum GetLocalBattleSide(PartyBase attacker, PartyBase defender)
    {
        if (attacker.MobileParty?.IsControlledByThisInstance() == true)
            return BattleSideEnum.Attacker;

        if (defender.MobileParty?.IsControlledByThisInstance() == true)
            return BattleSideEnum.Defender;

        return BattleSideEnum.None;
    }

    private static void AssignLocalPlayerBattle(PartyBase attacker, PartyBase defender, MapEvent mapEvent, BattleSideEnum localSide)
    {
        var encounter = PlayerEncounter.Current;
        if (encounter == null) return;
        if (localSide != BattleSideEnum.Attacker && localSide != BattleSideEnum.Defender) return;

        var localParty = localSide == BattleSideEnum.Attacker ? attacker : defender;
        localParty._mapEventSide = mapEvent.GetMapEventSide(localSide);
        encounter._attackerParty = attacker;
        encounter._defenderParty = defender;
        encounter._encounteredParty = localSide == BattleSideEnum.Attacker ? defender : attacker;
        encounter._mapEvent = mapEvent;
        encounter.PlayerSide = localSide;
        encounter.OpponentSide = localSide == BattleSideEnum.Attacker ? BattleSideEnum.Defender : BattleSideEnum.Attacker;
        encounter.IsJoinedBattle = true;

        GameMenu.SwitchToMenu("encounter");
    }
}
