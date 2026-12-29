using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEventParties.Handlers;

internal class MapEventPartyHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<MapEventPartyHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager players;
    private readonly IScriptedBattleTracker scriptedBattles;

    public MapEventPartyHandler(IMessageBroker messageBroker, INetwork network, IObjectManager objectManager,
        IPlayerManager players, IScriptedBattleTracker scriptedBattles)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.players = players;
        this.scriptedBattles = scriptedBattles;

        messageBroker.Subscribe<OnTroopKilledAttempted>(Handle_OnTroopKilledAttempted);
        messageBroker.Subscribe<NetworkTroopKilled>(Handle_NetworkTroopKilled);

        messageBroker.Subscribe<OnTroopWoundedAttempted>(Handle_OnTroopWoundedAttempted);
        messageBroker.Subscribe<NetworkTroopWounded>(Handle_NetworkTroopWounded);

        messageBroker.Subscribe<OnTroopRoutedAttempted>(Handle_OnTroopRoutedAttempted);
        messageBroker.Subscribe<NetworkTroopRouted>(Handle_NetworkTroopRouted);

        messageBroker.Subscribe<OnTroopScoreHitAttempted>(Handle_OnTroopScoreHitAttempted);
        messageBroker.Subscribe<NetworkTroopScoreHit>(Handle_NetworkTroopScoreHit);

        // Client
        messageBroker.Subscribe<RequestMapEventPartyUpdate>(Handle_RequestMapEventPartyUpdate);
        messageBroker.Subscribe<NetworkRequestMapEventPartyUpdate>(Handle_NetworkRequestMapEventPartyUpdate);

        // Server
        messageBroker.Subscribe<MapEventPartyUpdated>(Handle_MapEventPartyUpdated);
        messageBroker.Subscribe<NetworkUpdateMapEventParty>(Handle_NetworkUpdateMapEventParty);
    }



    public void Dispose()
    {
        messageBroker.Unsubscribe<OnTroopKilledAttempted>(Handle_OnTroopKilledAttempted);
        messageBroker.Unsubscribe<NetworkTroopKilled>(Handle_NetworkTroopKilled);

        messageBroker.Unsubscribe<OnTroopWoundedAttempted>(Handle_OnTroopWoundedAttempted);
        messageBroker.Unsubscribe<NetworkTroopWounded>(Handle_NetworkTroopWounded);

        messageBroker.Unsubscribe<OnTroopRoutedAttempted>(Handle_OnTroopRoutedAttempted);
        messageBroker.Unsubscribe<NetworkTroopRouted>(Handle_NetworkTroopRouted);

        messageBroker.Unsubscribe<OnTroopScoreHitAttempted>(Handle_OnTroopScoreHitAttempted);
        messageBroker.Unsubscribe<NetworkTroopScoreHit>(Handle_NetworkTroopScoreHit);
        messageBroker.Unsubscribe<RequestMapEventPartyUpdate>(Handle_RequestMapEventPartyUpdate);
        messageBroker.Unsubscribe<NetworkRequestMapEventPartyUpdate>(Handle_NetworkRequestMapEventPartyUpdate);
        messageBroker.Unsubscribe<MapEventPartyUpdated>(Handle_MapEventPartyUpdated);
        messageBroker.Unsubscribe<NetworkUpdateMapEventParty>(Handle_NetworkUpdateMapEventParty);
    }

    private void Handle_RequestMapEventPartyUpdate(MessagePayload<RequestMapEventPartyUpdate> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.MapEventParty, out var mapEventPartyId))
            return;

        network.SendAll(new NetworkRequestMapEventPartyUpdate(mapEventPartyId));
    }

    private void Handle_NetworkRequestMapEventPartyUpdate(MessagePayload<NetworkRequestMapEventPartyUpdate> payload)
    {
        var obj = payload.What;

        GameThread.Run(() =>
        {
            try
            {
                if (!objectManager.TryGetObjectWithLogging<MapEventParty>(obj.MapEventPartyId, out var mapEventParty))
                    return;

                mapEventParty.Update();
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply {Message}", nameof(NetworkRequestMapEventPartyUpdate));
            }
        });
    }

    private void Handle_MapEventPartyUpdated(MessagePayload<MapEventPartyUpdated> payload)
    {
        var obj = payload.What;

        if (!objectManager.TryGetIdWithLogging(obj.MapEventParty, out var mapEventPartyId))
            return;

        var flattenedTroops = FlattenedTroopSerializer.Serialize(obj.Roster, objectManager);

        var message = new NetworkUpdateMapEventParty(mapEventPartyId, flattenedTroops);
        network.SendAll(message);
    }

    private void Handle_NetworkUpdateMapEventParty(MessagePayload<NetworkUpdateMapEventParty> payload)
    {
        var obj = payload.What;

        GameThread.Run(() =>
        {
            try
            {
                if (!objectManager.TryGetObjectWithLogging<MapEventParty>(obj.MapEventPartyId, out var mapEventParty))
                    return;

                mapEventParty._roster = FlattenedTroopSerializer.Deserialize(obj.FlattenedTroops, objectManager);

                messageBroker.Publish(this, new MapEventTroopsUpdated(mapEventParty));
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply {Message}", nameof(NetworkUpdateMapEventParty));
            }
        });
    }

    private void Handle_OnTroopKilledAttempted(MessagePayload<OnTroopKilledAttempted> payload)
    {
        var obj = payload.What;

        if (!objectManager.TryGetIdWithLogging(obj.MapEventParty, out var mapEventPartyId))
            return;

        var message = new NetworkTroopKilled(mapEventPartyId, obj.TroopSeed);

        network.SendAll(message);
    }

    private void Handle_NetworkTroopKilled(MessagePayload<NetworkTroopKilled> payload)
    {
        var obj = payload.What;

        GameThread.Run(() =>
        {
            try
            {
                if (!objectManager.TryGetObjectWithLogging(obj.MapEventPartyId, out MapEventParty mapEventParty))
                    return;

                var troopDescriptor = new UniqueTroopDescriptor(obj.TroopSeed);

                if (ModInformation.IsServer)
                {
                    var troop = mapEventParty.GetTroop(troopDescriptor);
                    mapEventParty.OnTroopKilled(troopDescriptor);

                    // No battle host reports side totals for a scripted battle. Incidents read them when it ends.
                    if (scriptedBattles.Contains(mapEventParty.Party?.MapEvent))
                        mapEventParty.Party.MapEventSide.TroopCasualties++;

                    // Native mission origins only run on the client
                    if (troop.IsHero)
                        KillCharacterAction.ApplyByBattle(troop.HeroObject, null, false);
                }
                else
                {
                    // Only the scoreboard tally; Party.MemberRoster arrives separately.
                    using (new AllowedThread())
                    {
                        mapEventParty.Troops.OnTroopKilled(troopDescriptor);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error handling NetworkTroopKilled message for MapEventParty with ID {MapEventPartyId}", obj.MapEventPartyId);
            }
        });
    }

    private void Handle_OnTroopWoundedAttempted(MessagePayload<OnTroopWoundedAttempted> payload)
    {
        var obj = payload.What;

        if (!objectManager.TryGetIdWithLogging(obj.MapEventParty, out var mapEventPartyId))
            return;

        var message = new NetworkTroopWounded(mapEventPartyId, obj.TroopSeed);

        network.SendAll(message);
    }

    private void Handle_NetworkTroopWounded(MessagePayload<NetworkTroopWounded> payload)
    {
        var obj = payload.What;

        GameThread.Run(() =>
        {
            try
            {
                if (!objectManager.TryGetObjectWithLogging(obj.MapEventPartyId, out MapEventParty mapEventParty))
                    return;

                var troopDescriptor = new UniqueTroopDescriptor(obj.TroopSeed);

                if (ModInformation.IsServer)
                {
                    mapEventParty.OnTroopWounded(troopDescriptor);

                    if (scriptedBattles.Contains(mapEventParty.Party?.MapEvent))
                        mapEventParty.Party.MapEventSide.TroopCasualties++;
                }
                else
                {
                    // Only the scoreboard tally; Party.MemberRoster arrives separately.
                    using (new AllowedThread())
                    {
                        mapEventParty.Troops.OnTroopWounded(troopDescriptor);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error handling NetworkTroopWounded message for MapEventParty with ID {MapEventPartyId}", obj.MapEventPartyId);
            }
        });
    }

    private void Handle_OnTroopRoutedAttempted(MessagePayload<OnTroopRoutedAttempted> payload)
    {
        var data = payload.What;
        if (objectManager.TryGetIdWithLogging(data.MapEventParty, out var id))
            network.SendAll(new NetworkTroopRouted(id, data.TroopSeed));
    }

    private void Handle_NetworkTroopRouted(MessagePayload<NetworkTroopRouted> payload)
    {
        if (ModInformation.IsClient || !(payload.Who is NetPeer peer)) return;
        var data = payload.What;
        GameThread.RunSafe(() =>
        {
            if (objectManager.TryGetObjectWithLogging<MapEventParty>(data.MapEventPartyId, out var party))
                ApplyRout(peer, party, new UniqueTroopDescriptor(data.TroopSeed));
        }, context: nameof(Handle_NetworkTroopRouted));
    }

    private void ApplyRout(NetPeer peer, MapEventParty party, UniqueTroopDescriptor troop)
    {
        var battle = party.Party?.MapEvent;
        if (!scriptedBattles.Contains(battle) || battle.IsFinalized ||
            !players.TryGetCurrentPlayer(peer, out var player) ||
            !objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var owner) ||
            battle.AttackerSide.LeaderParty != owner.Party || owner.MapEvent != battle) return;

        if (party.Troops == null || !party.Troops._elementDictionary.TryGetValue(troop, out var fighter) ||
            fighter.IsKilled || fighter.IsWounded || fighter.IsRouted || fighter.Troop.HeroObject?.IsWounded == true) return;

        party.OnTroopRouted(troop);
        // RoutedInBattle only records regulars. Count a routed hero here too.
        party.Party.MapEventSide.TroopCasualties++;
    }

    private void Handle_OnTroopScoreHitAttempted(MessagePayload<OnTroopScoreHitAttempted> payload)
    {
        var obj = payload.What;

        if (ModInformation.IsServer) return;

        if (!objectManager.TryGetIdWithLogging(obj.MapEventParty, out var mapEventPartyId))
            return;

        if (!objectManager.TryGetIdWithLogging(obj.AttackingTroop, out var attackingTroopId))
            return;

        if (!objectManager.TryGetIdWithLogging(obj.AttackedTroop, out var attackedTroopId))
            return;

        // A hit without a captain is normal and TryGetIdWithLogging logs an error on null, so only look one
        // up when set. A failed lookup still sends the hit, without its captain.
        string captainId = null;
        if (obj.Captain != null)
        {
            objectManager.TryGetIdWithLogging(obj.Captain, out captainId);
        }

        network.SendAll(new NetworkTroopScoreHit(
            mapEventPartyId,
            attackingTroopId,
            attackedTroopId,
            obj.Damage,
            obj.IsFatal,
            obj.IsSimulatedHit,
            // vanilla only reads the weapon for a hero attacker (OnHeroCombatHit)
            obj.AttackingTroop.IsHero ? obj.AttackerWeapon : null,
            captainId));
    }

    private void Handle_NetworkTroopScoreHit(MessagePayload<NetworkTroopScoreHit> payload)
    {
        // Server-authoritative: clients receive the resulting contribution through the
        // MapEventParty._contributionToBattle autosync and the roster xp through the roster sync.
        if (ModInformation.IsClient) return;

        var obj = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging(obj.MapEventPartyId, out MapEventParty mapEventParty))
                return;

            if (!objectManager.TryGetObjectWithLogging(obj.AttackingTroopId, out CharacterObject attackingTroop))
                return;

            if (!objectManager.TryGetObjectWithLogging(obj.AttackedTroopId, out CharacterObject attackedTroop))
                return;

            CharacterObject captain = null;
            if (!string.IsNullOrEmpty(obj.CaptainId))
            {
                objectManager.TryGetObjectWithLogging(obj.CaptainId, out captain);
            }

            ApplyTroopScoreHit(
                mapEventParty,
                attackingTroop,
                attackedTroop,
                obj.Damage,
                obj.IsFatal,
                obj.IsSimulatedHit,
                obj.AttackerWeapon,
                captain);
        }, context: nameof(Handle_NetworkTroopScoreHit));
    }

    private void ApplyTroopScoreHit(
        MapEventParty mapEventParty,
        CharacterObject attackingTroop,
        CharacterObject attackedTroop,
        int damage,
        bool isFatal,
        bool isSimulatedHit,
        WeaponComponentData attackerWeapon,
        CharacterObject captain)
    {
        var roster = mapEventParty.Troops;
        UniqueTroopDescriptor? fallbackDescriptor = null;
        if (roster != null)
        {
            foreach (var element in roster)
            {
                if (element.Troop != attackingTroop) continue;
                fallbackDescriptor ??= element.Descriptor;
                if (element.IsKilled || element.IsWounded || element.IsRouted) continue;

                mapEventParty.OnTroopScoreHit(
                    element.Descriptor,
                    attackedTroop,
                    damage,
                    isFatal,
                    isTeamKill: false,
                    attackerWeapon,
                    isSimulatedHit,
                    captain);
                return;
            }
        }

        if (fallbackDescriptor.HasValue)
        {
            // The score message may arrive after the matching attacker became a casualty.
            mapEventParty.OnTroopScoreHit(
                fallbackDescriptor.Value,
                attackedTroop,
                damage,
                isFatal,
                isTeamKill: false,
                attackerWeapon,
                isSimulatedHit,
                captain);
            return;
        }

        Logger.Warning(
            "Score hit for {AttackingTroop} dropped: no matching troop in party {Party}'s current roster",
            attackingTroop.StringId,
            mapEventParty.Party?.Id);
    }
}
