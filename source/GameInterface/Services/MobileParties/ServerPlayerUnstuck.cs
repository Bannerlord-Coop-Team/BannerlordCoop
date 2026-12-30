using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.Armies.Patches;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Unstuck;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Rafts.Interfaces;
using GameInterface.Services.Settlements.Interfaces;
using GameInterface.Services.SiegeEvents.Interfaces;
using Serilog;
using System;
using System.Collections.Generic;
using System.Globalization;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MobileParties;

/// <summary>
/// Server steps of the unstuck flow, shared by a player's own coop.unstuck request and an
/// operator's coop.unstuck on the server.
/// </summary>
internal interface IServerPlayerUnstuck
{
    /// <summary>
    /// Applies the recovery steps for the player's registered party and hero, sends a raft at sea toward
    /// shore again, releases every party (not only the player's) still linked to a battle that already ended,
    /// takes the party out of its battle, ends battles left with no healthy troops on one side,
    /// ends the raft state of a party stranded on land, then moves a free party
    /// off a map spot it cannot move from, each step guarded independently, and sends the result to the
    /// player's connection when it has one. Runs on the game thread.
    /// </summary>
    /// <param name="player">The registered player to recover.</param>
    /// <param name="forceCaptivityRelease">
    /// Only operators may force release. When false, a prisoner who still has a captor only gets the battle repairs.
    /// </param>
    /// <returns>One line per step applied, skipped or failed.</returns>
    string[] Apply(Player player, bool forceCaptivityRelease);
}

/// <inheritdoc cref="IServerPlayerUnstuck"/>
internal class ServerPlayerUnstuck : IServerPlayerUnstuck
{
    private static readonly ILogger Logger = LogManager.GetLogger<ServerPlayerUnstuck>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly ISettlementInterface settlementInterface;
    private readonly ISiegeEventInterface siegeEventInterface;
    private readonly IPartyNavigationRepair partyNavigationRepair;
    private readonly IMapEventLoadCleaner mapEventLoadCleaner;
    private readonly IStalledMapEventResolver stalledMapEventResolver;
    private readonly IPlayerRaftFleetInterface raftFleetInterface;

    public ServerPlayerUnstuck(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        ISettlementInterface settlementInterface,
        ISiegeEventInterface siegeEventInterface,
        IPartyNavigationRepair partyNavigationRepair,
        IMapEventLoadCleaner mapEventLoadCleaner,
        IStalledMapEventResolver stalledMapEventResolver,
        IPlayerRaftFleetInterface raftFleetInterface = null)
    {
        this.partyNavigationRepair = partyNavigationRepair;
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.settlementInterface = settlementInterface;
        this.siegeEventInterface = siegeEventInterface;
        this.mapEventLoadCleaner = mapEventLoadCleaner;
        this.stalledMapEventResolver = stalledMapEventResolver;
        this.raftFleetInterface = raftFleetInterface;
    }

    public string[] Apply(Player player, bool forceCaptivityRelease)
    {
        var partyId = player.MobilePartyId;
        var actions = new List<string>();

        if (!objectManager.TryGetObjectWithLogging(partyId, out MobileParty party))
        {
            actions.Add($"Party '{partyId}' was not found on the server; nothing was applied.");
            return SendResult(player, null, actions);
        }

        var hero = ResolvePlayerHero(player, party);

        // Every step runs with patches live (no AllowedThread) so the applied changes replicate to
        // clients through their normal sync flows, and each step is guarded independently.
        if (hero != null && hero.IsPrisoner)
        {
            if (!forceCaptivityRelease && HasCaptor(hero))
            {
                // A stuck battle can hold the captor even while the prisoner's party is parked.
                ReleaseEndedBattles(actions);
                ResolveStalledBattles(actions);
                return SendResult(player, hero, actions);
            }

            TryStep(actions, "captivity release", () =>
            {
                var captor = hero.PartyBelongedToAsPrisoner;
                var captorId = captor?.MobileParty?.StringId ?? captor?.Settlement?.StringId ?? "<unknown captor>";
                // The coop patch routes player heroes through the release handler to restore the parked party.
                EndCaptivityAction.ApplyByEscape(hero);
                if (hero.IsPrisoner || hero.PartyBelongedToAsPrisoner != null)
                    throw new InvalidOperationException($"The captivity release of hero {hero.StringId} did not finish.");

                return $"Applied captivity release (escape) for hero {hero.StringId} from {captorId}.";
            });
        }

        var army = party.Army;
        if (army?.LeaderParty == party)
        {
            actions.Add("Preserved the player-led army and its attached parties.");
        }
        else if (army != null)
        {
            TryStep(actions, "army removal", () =>
            {
                // Same pair the army-removal network flow uses: the publish makes ArmyHandler
                // broadcast NetworkRemovePartyInArmy to clients, the port applies it here.
                messageBroker.Publish(party, new MobilePartyInArmyRemoved(army, party, null));
                ArmyPatches.RemoveMobilePartyInArmy(party, army, null);
                return $"Removed the party from the army of {army.LeaderParty?.StringId ?? "<unknown leader>"}.";
            });
        }

        if (party.BesiegerCamp != null)
        {
            TryStep(actions, "siege camp removal", () =>
            {
                // Same application the break-siege request handler uses on the server.
                siegeEventInterface.BreakSiege(party);
                return "Removed the party from its siege camp.";
            });
        }

        var settlement = party.CurrentSettlement;
        if (settlement != null)
        {
            TryStep(actions, "settlement exit", () =>
            {
                // Patches live: the leave prefix publishes the attempt, which the settlement exit
                // handler broadcasts to clients while the native leave applies here.
                settlementInterface.PartyLeaveSettlement(party);
                return $"Removed the party from settlement {settlement.StringId}.";
            });
        }

        // A raft at sea outside a battle whose move to shore was lost. Before every step that can clear the party's map event
        // side, because leaving a battle fires PartyOccupancyChanged and PlayerRaftHandler resumes the raft from there.
        // raftFleetInterface is only registered while War Sails is on
        if (raftFleetInterface != null)
        {
            TryStep(actions, "raft resume", () =>
                raftFleetInterface.ResumeRaft(party)
                    ? $"Sent the raft toward the nearest shore at {Format(party.MoveTargetPoint)}."
                    : null);
        }

        ReleaseEndedBattles(actions);

        if (party.Party?.MapEvent != null)
        {
            TryStep(actions, "map event removal", () =>
            {
                // The party-side setter also releases attached members on the server and clients.
                messageBroker.Publish(party, new PlayerLeaveBattleAttempted(party.Party));
                if (party.Party.MapEvent != null)
                    throw new InvalidOperationException("The battle leave flow did not remove the party from its map event.");

                return "Removed the party from its map event.";
            });
        }

        // A battle that only the player kept waiting can now end too.
        ResolveStalledBattles(actions);

        // Registered only while War Sails is on
        if (raftFleetInterface != null)
        {
            TryStep(actions, "put ashore", () =>
                raftFleetInterface.PutAshore(party)
                    ? $"Put the party ashore at {Format(party.Position)}, it stood on land but was still on a raft or marked at sea."
                    : null);
        }

        // Last, so a party the exits above just freed is checked at its final spot.
        TryStep(actions, "map position repair", () =>
            partyNavigationRepair.TryRepair(party, out var previousPosition)
                ? $"Moved the party from {Format(previousPosition)}, a map spot it could not move from, to {Format(party.Position)}."
                : null);

        if (actions.Count == 0)
        {
            actions.Add("No server-side stuck state found (captivity, map event, army, siege camp, settlement, raft or at sea, map position).");
        }

        return SendResult(player, hero, actions);
    }

    internal static bool HasCaptor(Hero hero)
    {
        var captor = hero.PartyBelongedToAsPrisoner;
        if (captor == null) return false;
        if (captor.IsSettlement) return true;

        var party = captor.MobileParty;
        if (party == null) return false;
        if (party.IsActive) return true;

        // A disconnected player's party can be inactive and still hold prisoners.
        return party.IsPlayerParty() && party.PrisonRoster.GetTroopCount(hero.CharacterObject) > 0;
    }

    private void ReleaseEndedBattles(List<string> actions)
    {
        // Nothing ends a battle again once it ended, so parties it kept linked never move. Release them
        // all, lords and garrisons too, since they can block a town for everyone.
        TryStep(actions, "ended battle release", () =>
        {
            var (releasedParties, failedMapEventIds) = mapEventLoadCleaner.ReleaseEndedMapEventLinks();
            var broadcastCount = 0;
            foreach (var releasedParty in releasedParties)
            {
                if (!objectManager.TryGetIdWithLogging(releasedParty, out var releasedPartyId))
                    continue;

                network.SendAll(new NetworkPartyLeftBattle(releasedPartyId, finishLocalMenus: false));
                broadcastCount++;
            }

            var lines = new List<string>();
            if (releasedParties.Length > 0)
                lines.Add($"Released {releasedParties.Length} parties still linked to a battle that already ended.");

            var unreported = releasedParties.Length - broadcastCount;
            if (unreported > 0)
                lines.Add($"Could not tell clients about {unreported} of them, see the server log.");

            // The cleaner logs a battle that fails and moves on to the next one, so only this line reports it.
            if (failedMapEventIds.Length > 0)
                lines.Add($"Failed ended battle release for map events {string.Join(", ", failedMapEventIds)}, see the server log.");

            return lines.Count == 0 ? null : string.Join(" ", lines);
        });
    }

    private void ResolveStalledBattles(List<string> actions)
    {
        TryStep(actions, "stalled battle resolve", () =>
        {
            var resolved = stalledMapEventResolver.ResolveStalledMapEvents();
            return resolved == 0
                ? null
                : $"Ended {resolved} battles left with no healthy troops on one side.";
        });
    }

    private static string Format(CampaignVec2 position) =>
        string.Format(CultureInfo.InvariantCulture, "{0:0.##},{1:0.##}", position.X, position.Y);

    private string[] SendResult(Player player, Hero hero, List<string> actions)
    {
        var result = actions.ToArray();
        if (!playerManager.TryGetPeer(player.ControllerId, out var peer)) return result;

        // Missing ids, a prisoner without a captor and inconsistent hero state all leave captivity unknown.
        var captivity = UnstuckCaptivity.Unknown;
        string heroId = null;
        string captorId = null;
        if (hero != null && objectManager.TryGetIdWithLogging(hero, out heroId))
        {
            var captor = hero.PartyBelongedToAsPrisoner;
            if (hero.IsPrisoner && captor != null && objectManager.TryGetIdWithLogging(captor, out captorId))
                captivity = UnstuckCaptivity.Held;
            else if (hero.IsActive && captor == null)
                captivity = UnstuckCaptivity.Free;
        }

        network.Send(peer, new NetworkPlayerUnstuckResult(player.MobilePartyId, result, captivity, heroId, captorId));

        return result;
    }

    /// <summary>
    /// The registered player's hero, else the party leader. A captured player's party can have no
    /// leader, so the registration comes first.
    /// </summary>
    private Hero ResolvePlayerHero(Player player, MobileParty party)
    {
        if (!string.IsNullOrEmpty(player.HeroId) && objectManager.TryGetObject(player.HeroId, out Hero playerHero)) return playerHero;

        return party.LeaderHero;
    }

    private static void TryStep(List<string> actions, string step, Func<string> apply)
    {
        try
        {
            // A step returning null had nothing to apply.
            var line = apply();
            if (line != null) actions.Add(line);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Unstuck step {Step} failed", step);
            actions.Add($"Failed {step}: {e.GetType().Name} ({e.Message}).");
        }
    }
}
