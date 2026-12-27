using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using Common.Util;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>
/// Runs auto-resolve battle simulations authoritatively on the server, paced by the requesting client.
/// </summary>
/// <remarks>
/// Client: the send-troops consequence prefix asks <c>BattleStartCoordinator</c> to start the auto-resolve, which
/// blocks on the server's accept before the scoreboard opens;
/// the local engine is disabled and <see cref="BattleSimulationReplay"/> instead drives the playback off
/// <c>_numTicks</c>, emitting <see cref="RequestAdvanceBattleSimulation"/> each round.
/// Server: on the request it only sets the simulation up; each advance resolves that many rounds, syncing
/// casualties (via the TroopRoster patches) and <c>BattleState</c> as it goes and streaming the round's
/// scoreboard updates back as <see cref="NetworkBattleSimulationRound"/>. When the battle is decided it
/// finalizes and sends <see cref="NetworkBattleSimulationFinished"/>.
/// Client: replays each round onto the scoreboard and finishes once playback drains.
/// </remarks>
internal class BattleSimulationRunHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleSimulationRunHandler>();

    // Safety bound so a non-terminating simulation can never hang the server thread.
    private const int MaxSimulationRounds = 10000;

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IMapEventLogger mapEventLogger;
    private readonly IPlayerManager playerManager;
    private readonly IRetreatedMapEventPartyTracker retreatedPartyTracker;
    private readonly IOrderAttackRule orderAttackRule;
    private readonly IBattleMissionClaim missionClaim;
    private readonly BattleStartCoordinator battleStarts;

    private sealed class ActiveSimulation
    {
        public NetPeer Peer;
        public PartyBase Party;
        public bool WasRetreated;
        public MapEvent MapEvent;
        public ForwardingBattleObserver Observer;
        public IBattleObserver PreviousObserver;
    }

    /// <summary>Who has the battle after an unfinished simulation was cancelled.</summary>
    private enum CancelOutcome
    {
        AlreadyEnded,
        Freed,
        KeptForMission,
    }

    private readonly Dictionary<string, ActiveSimulation> activeSimulations = new();
    private readonly object simLock = new();

    public BattleSimulationRunHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IMapEventLogger mapEventLogger,
        IPlayerManager playerManager,
        IRetreatedMapEventPartyTracker retreatedPartyTracker,
        IOrderAttackRule orderAttackRule,
        IBattleMissionClaim missionClaim,
        BattleStartCoordinator battleStarts)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.mapEventLogger = mapEventLogger;
        this.playerManager = playerManager;
        this.retreatedPartyTracker = retreatedPartyTracker;
        this.orderAttackRule = orderAttackRule;
        this.missionClaim = missionClaim;
        this.battleStarts = battleStarts;

        messageBroker.Subscribe<RequestAdvanceBattleSimulation>(Handle_RequestAdvanceBattleSimulation);
        messageBroker.Subscribe<RequestCancelBattleSimulation>(Handle_RequestCancelBattleSimulation);
        messageBroker.Subscribe<NetworkBattleStartRequest>(Handle_NetworkBattleStartRequest);
        messageBroker.Subscribe<NetworkAdvanceBattleSimulation>(Handle_NetworkAdvanceBattleSimulation);
        messageBroker.Subscribe<NetworkBattleSimulationRound>(Handle_NetworkBattleSimulationRound);
        messageBroker.Subscribe<NetworkBattleSimulationLoot>(Handle_NetworkBattleSimulationLoot);
        messageBroker.Subscribe<NetworkBattleSimulationFinished>(Handle_NetworkBattleSimulationFinished);
        messageBroker.Subscribe<NetworkBattleSimulationCancelled>(Handle_NetworkBattleSimulationCancelled);
        messageBroker.Subscribe<NetworkCancelBattleSimulation>(Handle_NetworkCancelBattleSimulation);
        messageBroker.Subscribe<NetworkOpenBattleSimulation>(Handle_NetworkOpenBattleSimulation);
        messageBroker.Subscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Subscribe<MapEventPartyBattlePartyAdded>(Handle_MapEventPartyBattlePartyAdded);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<RequestAdvanceBattleSimulation>(Handle_RequestAdvanceBattleSimulation);
        messageBroker.Unsubscribe<RequestCancelBattleSimulation>(Handle_RequestCancelBattleSimulation);
        messageBroker.Unsubscribe<NetworkBattleStartRequest>(Handle_NetworkBattleStartRequest);
        messageBroker.Unsubscribe<NetworkAdvanceBattleSimulation>(Handle_NetworkAdvanceBattleSimulation);
        messageBroker.Unsubscribe<NetworkBattleSimulationRound>(Handle_NetworkBattleSimulationRound);
        messageBroker.Unsubscribe<NetworkBattleSimulationLoot>(Handle_NetworkBattleSimulationLoot);
        messageBroker.Unsubscribe<NetworkBattleSimulationFinished>(Handle_NetworkBattleSimulationFinished);
        messageBroker.Unsubscribe<NetworkBattleSimulationCancelled>(Handle_NetworkBattleSimulationCancelled);
        messageBroker.Unsubscribe<NetworkCancelBattleSimulation>(Handle_NetworkCancelBattleSimulation);
        messageBroker.Unsubscribe<NetworkOpenBattleSimulation>(Handle_NetworkOpenBattleSimulation);
        messageBroker.Unsubscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Unsubscribe<MapEventPartyBattlePartyAdded>(Handle_MapEventPartyBattlePartyAdded);
    }

    /// <summary>[Client] Forward a playback-paced advance to the server.</summary>
    private void Handle_RequestAdvanceBattleSimulation(MessagePayload<RequestAdvanceBattleSimulation> payload)
    {
        network.SendAll(new NetworkAdvanceBattleSimulation(payload.What.MapEventId, payload.What.Rounds));
    }

    /// Forwards local simulation cancellation to the server.
    private void Handle_RequestCancelBattleSimulation(MessagePayload<RequestCancelBattleSimulation> payload)
    {
        if (ModInformation.IsServer) return;
        
        network.SendAll(new NetworkCancelBattleSimulation(payload.What.MapEventId));
    }

    /// <summary>[Server] Handle a battle-start request for the auto-resolve mode: gate it, set the simulation up
    /// (no rounds yet; the client paces it via advances), and reply. Requests for other modes are ignored here.</summary>
    private void Handle_NetworkBattleStartRequest(MessagePayload<NetworkBattleStartRequest> payload)
    {
        if (ModInformation.IsClient)
            return;

        if (payload.What.Mode != (int)BattleStartMode.Simulation)
            return;

        if (!(payload.Who is NetPeer requestingPeer))
        {
            Logger.Error("Received {Message} with no originating peer", nameof(NetworkBattleStartRequest));
            return;
        }

        var mapEventId = payload.What.MapEventId;
        var observer = new ForwardingBattleObserver(objectManager);
        MapEvent mapEvent = null;
        bool setupAccepted = false;
        bool unsupportedHostileAction = false;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging(mapEventId, out mapEvent))
                return;

            if (mapEvent.HasWinner)
            {
                mapEventLogger.DebugMapEvent(mapEvent, "Battle simulation requested for an already finished map event; rejecting");
                return;
            }
            if (mapEvent.IsUnsupportedMultiPlayerHostileAction())
            {
                Logger.Warning("Rejecting battle simulation for map event {MapEventId}: this hostile action does not support multiple player parties", mapEventId);
                unsupportedHostileAction = true;
                return;
            }

            if (!playerManager.TryGetSenderPartyInBattle(requestingPeer, payload.What.AttackerPartyId, mapEvent, out var player, out var attackerParty))
            {
                Logger.Warning("Rejecting battle simulation start for map event {MapEventId}: requester is not an authoritative participant", mapEventId);
                return;
            }

            // Server-authoritative mode gate: accept the auto-resolve only if no live mission already owns this event.
            if (!ServerBattleModeArbiter.TryClaimSimulation(mapEventId))
            {
                mapEventLogger.DebugMapEvent(mapEvent, "Rejecting battle simulation: a live mission is already underway for this event");
                return;
            }

            // An existing simulation owns the arbiter claim, so a duplicate rejection must not release it.
            lock (simLock)
            {
                if (activeSimulations.ContainsKey(mapEventId))
                {
                    mapEventLogger.DebugMapEvent(mapEvent, "Battle simulation already active for this event; rejecting duplicate start");
                    return;
                }
            }

            // From here on the claim is this request's own, so a start that fails hands the battle on.
            var previousObserver = mapEvent.BattleObserver;
            try
            {
                if (!objectManager.TryGetObjectWithLogging<Hero>(player.HeroId, out var requesterHero))
                    return;

                var requesterCharacter = requesterHero.CharacterObject;
                MapEventHostileActionConsequences.Apply(mapEvent, attackerParty.Party, "battle simulation attack");

                // Match vanilla MenuHelper.EncounterOrderAttackCondition: only a valid player attack clears protection.
                if (orderAttackRule.CanOrderAttack(mapEvent, attackerParty, requesterCharacter))
                    mapEvent.IsInvulnerable = false;

                // v1: simulate the full participating troop count (null), not the player's selected subset.
                mapEvent.BattleObserver = observer;
                mapEvent.SimulateBattleSetup(null);
                observer.FlushRound();

                lock (simLock)
                {
                    activeSimulations[mapEventId] = new ActiveSimulation
                    {
                        Peer = requestingPeer,
                        Party = attackerParty.Party,
                        WasRetreated = retreatedPartyTracker.IsRetreated(mapEvent, attackerParty.Party),
                        MapEvent = mapEvent,
                        Observer = observer,
                        PreviousObserver = previousObserver,
                    };
                }

                // Simulating is fighting the battle again, so an earlier mission retreat must not cost the requester the loot.
                retreatedPartyTracker.MarkReentered(mapEvent, attackerParty.Party);
                setupAccepted = true;
                // Greys the mission option for anyone at the menu, before the spectators' window and the reply go out.
                missionClaim.Announce(mapEventId, BattleStartMode.Simulation);
            }
            finally
            {
                if (!setupAccepted)
                {
                    // A player who joins later is sent into a simulation while its observer is on the battle.
                    mapEvent.BattleObserver = previousObserver;
                    if (ServerBattleModeArbiter.ReleaseSimulation(mapEventId))
                        missionClaim.ReturnAfterSimulation(mapEventId);
                }
            }
        }, blocking: true, context: nameof(Handle_NetworkBattleStartRequest));

        if (!setupAccepted)
        {
            if (unsupportedHostileAction)
            {
                // Reset the requester client from its tentative simulation state before the rejected start reply.
                network.Send(requestingPeer, new NetworkBattleSimulationCancelled(mapEventId));
                network.Send(requestingPeer, new NetworkBattleModeSet(mapEventId, (int)BattleStartMode.Unclaimed));
            }
            network.Send(requestingPeer, new NetworkBattleStartReply(payload.What.RequestId, false));
            return;
        }

        // Mirror the simulation onto every other client in this map event. Each client opens the window only if its
        // own party is in the event; the requesting client and uninvolved clients ignore it. The requester keeps
        // pacing; spectators replay passively.
        network.SendAllBut(requestingPeer, new NetworkOpenBattleSimulation(mapEventId));
        network.Send(requestingPeer, new NetworkBattleStartReply(payload.What.RequestId, true));

        mapEventLogger.DebugMapEvent(mapEvent, "Battle simulation set up; awaiting client-paced advances");
    }

    /// <summary>
    /// Cancels an unfinished simulation for the client pacing it and retreats: a joiner leaves the event, and a side leader
    /// finalizes it unless a teammate is fighting in its mission. A player whose simulation never opened doesn't retreat.
    /// </summary>
    private void Handle_NetworkCancelBattleSimulation(MessagePayload<NetworkCancelBattleSimulation> payload)
    {
        if (ModInformation.IsClient) return;

        if (!(payload.Who is NetPeer requestingPeer))
        {
            Logger.Warning("Received {Message} without an originating peer", nameof(NetworkCancelBattleSimulation));
            return;
        }
        
        var mapEventId = payload.What.MapEventId;
        var startTimedOut = payload.What.StartTimedOut;

        GameThread.RunCleanupSafe(() =>
        {
            ActiveSimulation simulation;
            lock (simLock)
            {
                if (!activeSimulations.TryGetValue(mapEventId, out simulation)) return;
            }

            if (simulation.Peer != requestingPeer)
            {
                Logger.Warning("Peer attempted to cancel a battle simulation it does not own. MapEventId={MapEventId}", mapEventId);
                return;
            }

            // No window opened for a timed out start, and the word of its end could close the one of the player's next try.
            var outcome = CancelSimulationSession(mapEventId, simulation, tellPacer: !startTimedOut);
            // only the cancel that released the claim owns the retreat, so a repeated cancel does nothing
            if (outcome != CancelOutcome.AlreadyEnded)
            {
                if (!startTimedOut)
                    LeaveOrFinalizeCancelledSimulation(requestingPeer, simulation.MapEvent, outcome);
                else if (simulation.WasRetreated)
                    retreatedPartyTracker.MarkRetreated(simulation.MapEvent, simulation.Party);
            }
            mapEventLogger.DebugMapEvent(simulation.MapEvent, "Battle simulation cancelled by initiating client");
        }, context: nameof(Handle_NetworkCancelBattleSimulation));
    }

    /// <summary>
    /// [Server] A party was added to a side that has an active simulation (a player joining the battle, or an
    /// AI reinforcement). The simulation's troop pool was allocated once at setup and never re-reads the side's
    /// parties, so without this the joiner never fights and never appears on any scoreboard. Fold its troops
    /// into the live pool; the +1s fired here are captured by the attached observer and stream out with the
    /// next advance, so every client with the window open gets the new rows through the normal round pipeline.
    /// </summary>
    private void Handle_MapEventPartyBattlePartyAdded(MessagePayload<MapEventPartyBattlePartyAdded> payload)
    {
        if (ModInformation.IsClient)
            return;

        var side = payload.What.MapEventSide;
        var joiningParty = payload.What.MapEventParty;
        if (side?.MapEvent == null || joiningParty == null)
            return;

        // Publishing happens during the native AddPartyInternal, which already runs on the game thread; this
        // only touches the simulation pool via the party object, so it is safe here. GameThread.RunSafe runs inline
        // when already on that thread.
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetId(side.MapEvent, out var mapEventId))
                return;

            ActiveSimulation sim;
            lock (simLock)
            {
                if (!activeSimulations.TryGetValue(mapEventId, out sim))
                    return;
            }

            if (sim.MapEvent.IsUnsupportedMultiPlayerHostileAction())
            {
                CancelSimulationSession(mapEventId, sim);

                mapEventLogger.DebugMapEvent(sim.MapEvent, "Stopped hostile-action battle simulation because an unsupported hostile-action player party joined");
                return;
            }

            AddPartyToActiveSimulation(side, joiningParty);
        }, context: nameof(Handle_MapEventPartyBattlePartyAdded));
    }

    /// <summary>[Server, main thread] Allocate a late-joining party's troops into the live simulation pool.</summary>
    private void AddPartyToActiveSimulation(MapEventSide side, MapEventParty joiningParty)
    {
        try
        {
            // A troop-limited battle (hideout, lord's hall) trims and locks its rosters at setup; vanilla
            // refuses to re-ready a locked side, so a late joiner cannot be folded in safely there.
            if (side._troopAllocationsLocked)
                return;

            if (side._simulationTroopList == null || side._allocatedTroops == null || side._readyTroopsPriorityList == null)
                return;

            var sizeOfParty = joiningParty.Party.NumberOfHealthyMembers;
            if (sizeOfParty <= 0)
                return;

            // Build the joiner's ready-troop entries and allocate them, mirroring MapEventSide.MakeReadyParty +
            // AllocateTroops but only for this one party so the existing parties' allocations stay untouched.
            int startIndex = side._readyTroopsPriorityList.Count;
            joiningParty.SetParticipatingTroopCount(sizeOfParty);
            joiningParty.Update();
            Campaign.Current.Models.TroopSupplierProbabilityModel
                .EnqueueTroopSpawnProbabilitiesAccordingToUnitSpawnPrioritization(
                    joiningParty, null, false, sizeOfParty, false, side._readyTroopsPriorityList);

            var observer = side.MapEvent.BattleObserver;
            int allocated = 0;
            for (int i = startIndex; i < side._readyTroopsPriorityList.Count; i++)
            {
                var (element, party, _) = side._readyTroopsPriorityList[i];
                var descriptor = element.Descriptor;
                if (side._allocatedTroops.ContainsKey(descriptor))
                    continue;

                side._simulationTroopList.Add(descriptor);
                side._allocatedTroops.Add(descriptor, party);
                observer?.TroopNumberChanged(side.MissionSide, party.Party, element.Troop, 1);
                allocated++;
            }

            side._readyTroopsPriorityList.RemoveRange(startIndex, side._readyTroopsPriorityList.Count - startIndex);

            mapEventLogger.DebugMapEvent(side.MapEvent,
                "Folded joining party {PartyId} into the active simulation ({TroopCount} troops)",
                joiningParty.Party.Id, allocated);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Failed to add joining party to active battle simulation");
        }
    }

    /// <summary>[Server] Resolve the requested number of rounds, streaming each round back.</summary>
    private void Handle_NetworkAdvanceBattleSimulation(MessagePayload<NetworkAdvanceBattleSimulation> payload)
    {
#if DEBUG
        var observation = payload.Who as global::GameInterface.Services.Villages.Commands.RaidLootWarningFixture.FixtureSession;
        if (observation != null) observation.SimulationAdvanceStage = "server-role-check";
        try
        {
#endif
        if (ModInformation.IsClient)
            return;

        var mapEventId = payload.What.MapEventId;

#if DEBUG
        if (observation != null) observation.SimulationAdvanceStage = "session-lookup";
#endif
        ActiveSimulation sim;
        lock (simLock)
        {
            if (!activeSimulations.TryGetValue(mapEventId, out sim))
                return;
        }

#if DEBUG
        if (observation != null)
        {
            observation.SimulationSessionMatches = observation.MapEventId == mapEventId && observation.MapEvent == sim.MapEvent;
            observation.SimulationAdvanceStage = "game-thread-dispatch";
        }
#endif
        var maxRounds = payload.What.MaxRounds;
        GameThread.RunSafe(() =>
        {
#if DEBUG
            try
            {
                if (observation != null) observation.SimulationAdvanceStage = "hostile-action-check";
#endif
            if (sim.MapEvent.IsUnsupportedMultiPlayerHostileAction())
            {
#if DEBUG
                if (observation != null) observation.SimulationAdvanceStage = "unsupported-hostile-action";
#endif
                CancelSimulationSession(mapEventId, sim);
                return;
            }

            // Accumulate every round resolved in this advance into one update. Normal playback advances
            // a single round per call (one packet per round, as before), but a "skip" resolves the whole
            // remaining battle in one advance: batching keeps that from flooding the peer's outbound
            // queue with a packet per round.
            var batched = new List<BattleSimTroopChange>();

            int rounds = 0;
            while (rounds < maxRounds && rounds < MaxSimulationRounds && !sim.MapEvent.HasWinner)
            {
                rounds++;
#if DEBUG
                if (observation != null)
                {
                    observation.SimulationAdvanceStage = "vanilla-round";
                    observation.SimulationRoundsEntered = rounds;
                }
#endif
                sim.MapEvent.SimulatePlayerEncounterBattle();
#if DEBUG
                if (observation != null)
                {
                    observation.SimulationRoundsCompleted = rounds;
                    observation.SimulationAdvanceStage = "flush-round";
                }
#endif

                var changes = sim.Observer.FlushRound();
                if (changes.Length > 0)
                    batched.AddRange(changes);
            }

#if DEBUG
            if (observation != null) observation.SimulationAdvanceStage = sim.MapEvent.HasWinner
                ? "winner-rounds-complete" : rounds == MaxSimulationRounds ? "round-limit" : "requested-rounds-complete";
#endif
            // Broadcast to everyone: the pacer and the spectators (clients in this event) all replay these rounds.
            // Clients not in the event ignore rounds for a map event they have no active playback for.
            if (batched.Count > 0)
                network.SendAll(new NetworkBattleSimulationRound(mapEventId, batched.ToArray()));

            if (sim.MapEvent.HasWinner)
            {
#if DEBUG
                if (observation != null) observation.SimulationAdvanceStage = "complete-session";
#endif
                CompleteSimulationSession(mapEventId, sim);
                mapEventLogger.DebugMapEvent(sim.MapEvent, "Server-side battle simulation finished. BattleState={BattleState}", sim.MapEvent.BattleState);
#if DEBUG
                if (observation != null) observation.SimulationAdvanceStage = "completed";
#endif
            }
#if DEBUG
            }
            catch (Exception exception)
            {
                if (observation != null) observation.SimulationAdvanceException = exception.ToString();
                throw;
            }
#endif
        }, blocking: true, context: nameof(Handle_NetworkAdvanceBattleSimulation));

#if DEBUG
        }
        catch (Exception exception)
        {
            if (observation != null) observation.SimulationAdvanceException = exception.ToString();
            throw;
        }
#endif
    }

    /// <summary>[Client] Resolve a streamed round and queue it for playback.</summary>
    private void Handle_NetworkBattleSimulationRound(MessagePayload<NetworkBattleSimulationRound> payload)
    {
        var message = payload.What;
        if (message.Changes == null || message.Changes.Length == 0)
            return;

        // Resolve and enqueue on the main thread: objectManager can be mutated by the main thread's
        // Add/Remove, and BattleSimulationReplay's round queue is drained on the main-thread tick.
        GameThread.RunSafe(() =>
        {
            // Rounds are broadcast to everyone; only clients actually playing this simulation (the pacer and the
            // in-event spectators) replay them. Checked here (not on the network thread) so it observes the Begin
            // done by NetworkOpenBattleSimulation, which is queued onto the main thread before this.
            if (!BattleSimulationReplay.IsActiveFor(message.MapEventId))
                return;

            var resolved = new List<BattleSimulationReplay.ResolvedChange>(message.Changes.Length);
            foreach (var change in message.Changes)
            {
                if (!objectManager.TryGetObject<PartyBase>(change.PartyId, out var party))
                    continue;

                // A client builds its own party's troops from its local scoreboard setup when it opens, so it must
                // never re-add them from the stream. The only positive change for the local party is the server's
                // fold-in +1 fired when this client joined an in-progress simulation, which would double its count.
                if (party == PartyBase.MainParty && change.Number > 0)
                    continue;

                if (!TryResolveCharacterObject(change.CharacterId, change.IsHero, out var character))
                    continue;

                resolved.Add(new BattleSimulationReplay.ResolvedChange(
                    (BattleSideEnum)change.Side, party, character,
                    change.Number, change.NumberKilled, change.NumberWounded, change.NumberRouted, change.KillCount, change.NumberReadyToUpgrade));
            }

            if (resolved.Count > 0)
                BattleSimulationReplay.EnqueueRound(resolved.ToArray());
        }, context: nameof(Handle_NetworkBattleSimulationRound));
    }

    /// <summary>[Server] True when a player party is on the winning side, so a client needs the loot screen.</summary>
    private static bool PlayerWonSimulation(MapEvent mapEvent)
    {
        if (mapEvent.WinningSide == BattleSideEnum.None)
            return false;

        return mapEvent.GetMapEventSide(mapEvent.WinningSide).Parties
            .Any(p => p.Party.MobileParty?.IsPlayerParty() == true);
    }

    /// <summary>[Server] Serialize each defeated party's simulation casualties for the client to replay.</summary>
    private BattleSimDefeatedParty[] CollectDefeatedCasualties(MapEvent mapEvent)
    {
        var parties = new List<BattleSimDefeatedParty>();

        foreach (var defeated in mapEvent.GetMapEventSide(mapEvent.DefeatedSide).Parties)
        {
            if (!objectManager.TryGetId(defeated.Party, out var partyId))
                continue;

            var died = SerializeCasualties(defeated.DiedInBattle);
            var wounded = SerializeCasualties(defeated.WoundedInBattle);
            if (died.Length == 0 && wounded.Length == 0)
                continue;

            parties.Add(new BattleSimDefeatedParty(partyId, died, wounded));
        }

        return parties.ToArray();
    }

    /// <summary>[Server] Serialize each winning party's battle contribution; the loot chance models need it &gt; 0.</summary>
    private BattleSimWinner[] CollectWinnerContributions(MapEvent mapEvent)
    {
        var winners = new List<BattleSimWinner>();

        foreach (var winner in mapEvent.GetMapEventSide(mapEvent.WinningSide).Parties)
        {
            if (!objectManager.TryGetId(winner.Party, out var partyId))
                continue;

            winners.Add(new BattleSimWinner(partyId, winner.ContributionToBattle));
        }

        return winners.ToArray();
    }

    private BattleSimCasualty[] SerializeCasualties(TroopRoster roster)
    {
        var casualties = new List<BattleSimCasualty>();

        foreach (var element in roster.GetTroopRoster())
        {
            var character = element.Character;
            if (character == null)
                continue;

            var isHero = character.IsHero;
            var objectToResolve = isHero ? (object)character.HeroObject : character;
            if (objectToResolve == null || !objectManager.TryGetId(objectToResolve, out var characterId))
                continue;

            casualties.Add(new BattleSimCasualty(characterId, isHero, element.Number, element.WoundedNumber));
        }

        return casualties.ToArray();
    }

    /// <summary>
    /// [Client] Replay the simulation casualties and apply the winning <c>BattleState</c> so the native
    /// PlayerEncounter result flow rolls the loot and opens the loot screen on the next tick.
    /// </summary>
    private void Handle_NetworkBattleSimulationLoot(MessagePayload<NetworkBattleSimulationLoot> payload)
    {
        var message = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!BattleSimulationReplay.IsActiveFor(message.MapEventId))
                return;

            if (!objectManager.TryGetObject<MapEvent>(message.MapEventId, out var mapEvent))
                return;

            // Broadcast message: only a client whose own party is on the winning side runs the loot flow;
            // losing or uninvolved spectators ignore it.
            if (!IsWinningLootRecipient(message))
                return;

            // Re-applying server-authoritative results; the roster patches must stand down during the apply.
            using (new AllowedThread())
            {
                ApplyWinnerContributions(mapEvent, message.Winners);
                ApplyDefeatedPartyCasualties(mapEvent, message.DefeatedParties);
                mapEvent.BattleState = message.WinningState;
            }
        });
    }

    private bool IsWinningLootRecipient(NetworkBattleSimulationLoot message)
    {
        if (!objectManager.TryGetId(PartyBase.MainParty, out var mainPartyId))
            return false;

        return message.Winners?.Any(w => w.PartyId == mainPartyId) == true;
    }

    private void ApplyWinnerContributions(MapEvent mapEvent, BattleSimWinner[] winners)
    {
        // The loot/capture chance models drop any winner with ContributionToBattle == 0, which is the
        // case on the client (its simulation engine never ran). Restore the server's values first.
        foreach (var winner in winners ?? Array.Empty<BattleSimWinner>())
        {
            if (!objectManager.TryGetObject<PartyBase>(winner.PartyId, out var winnerParty))
                continue;

            var winnerMapEventParty = mapEvent.FindMapEventParty(winnerParty);
            if (winnerMapEventParty != null)
                winnerMapEventParty._contributionToBattle = winner.ContributionToBattle;
        }
    }

    private void ApplyDefeatedPartyCasualties(MapEvent mapEvent, BattleSimDefeatedParty[] defeatedParties)
    {
        foreach (var defeated in defeatedParties ?? Array.Empty<BattleSimDefeatedParty>())
        {
            if (!objectManager.TryGetObject<PartyBase>(defeated.PartyId, out var party))
                continue;

            var mapEventParty = mapEvent.FindMapEventParty(party);
            if (mapEventParty == null)
                continue;

            ApplyCasualties(mapEventParty.DiedInBattle, defeated.Died);
            ApplyCasualties(mapEventParty.WoundedInBattle, defeated.Wounded);
        }
    }

    private void ApplyCasualties(TroopRoster roster, BattleSimCasualty[] casualties)
    {
        if (casualties == null)
            return;

        foreach (var casualty in casualties)
        {
            if (!TryResolveCharacterObject(casualty.CharacterId, casualty.IsHero, out var character))
                continue;

            roster.AddToCounts(character, casualty.Number, insertAtFront: false, casualty.WoundedNumber);
        }
    }

    /// <summary>[Client] Server finished simulating: end playback once the queued rounds drain.</summary>
    private void Handle_NetworkBattleSimulationFinished(MessagePayload<NetworkBattleSimulationFinished> payload)
    {
        battleStarts.TakeBackAccept(payload.What.MapEventId);

        // Both the encounter state and the replay's finish flag belong to the main-thread tick.
        GameThread.RunSafe(() =>
        {
            // Broadcast to everyone; only a client actually playing this simulation finishes it.
            if (!BattleSimulationReplay.IsActiveFor(payload.What.MapEventId))
                return;

            if (PlayerEncounter.CurrentBattleSimulation == null)
            {
                Logger.Warning("Received {Message} but no battle simulation is active", nameof(NetworkBattleSimulationFinished));
                return;
            }

            BattleSimulationReplay.RequestFinish();
        }, context: nameof(Handle_NetworkBattleSimulationFinished));
    }

    /// <summary>
    /// Server confirmed that the unfinished simulation was canceled. Discard the matching
    /// initiating or spectator replay without invoking normal battle-result handling.
    /// </summary>
    private void Handle_NetworkBattleSimulationCancelled(MessagePayload<NetworkBattleSimulationCancelled> payload)
    {
        if (ModInformation.IsServer) return;

        battleStarts.TakeBackAccept(payload.What.MapEventId);

        GameThread.RunSafe(() =>
        {
            if (!BattleSimulationReplay.IsActiveFor(payload.What.MapEventId)) return;

            var encounter = PlayerEncounter.Current;
            var simulation = encounter?.BattleSimulation;
            var mapState = Game.Current?.GameStateManager?.ActiveState as MapState;
            bool mapStateOwnsSimulation = simulation != null && mapState?._battleSimulation == simulation;
            
            BattleSimulationReplay.ConfirmCancellation(payload.What.MapEventId);

            if (mapStateOwnsSimulation)
                mapState.EndBattleSimulation();

            if (encounter != null && ReferenceEquals(encounter.BattleSimulation, simulation))
            {
                encounter.BattleSimulation = null;
            }
        }, context: nameof(Handle_NetworkBattleSimulationCancelled));
    }

    /// <summary>
    /// [Client] Another player started an auto-resolve simulation for a map event. If this client's own party is in
    /// that event (and it isn't the initiator), open the same simulation window as a passive spectator so it can
    /// watch the server-streamed results. Clients not in the event ignore it.
    /// </summary>
    private void Handle_NetworkOpenBattleSimulation(MessagePayload<NetworkOpenBattleSimulation> payload)
    {
        if (ModInformation.IsServer)
            return;

        var mapEventId = payload.What.MapEventId;

        GameThread.RunSafe(() =>
        {
            // The initiator already has it open and is pacing it — it opened synchronously when the server accepted
            // its blocking request, marking the replay active.
            if (BattleSimulationReplay.IsActiveFor(mapEventId))
                return;

            if (!objectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent) || mapEvent == null)
                return;

            // Only a player actually in this battle (in its encounter) spectates it.
            if (PlayerEncounter.Current == null || PlayerEncounter.Battle != mapEvent)
                return;

            if (PlayerEncounter.CurrentBattleSimulation != null)
                return;

            // A player in a mission stays there, also while it loads: the window's setup would reset their battle.
            if (MissionState.Current != null || Mission.Current != null)
                return;

            CloseEncounterMenuBehindSimulation();

            var mapState = Game.Current.GameStateManager.LastOrDefault<MapState>();
            if (mapState == null)
            {
                Logger.Warning("Cannot open spectator battle simulation: no active MapState");
                return;
            }

            // Begin (which marks the replay active) must precede StartBattleSimulation. InitSimulation(null, null)
            // builds the scoreboard from the event's full parties; the server-streamed rounds then drive it.
            BattleSimulationReplay.Begin(mapEventId, spectator: true);
            PlayerEncounter.InitSimulation(null, null);
            mapState.StartBattleSimulation();

            mapEventLogger.DebugMapEvent(mapEvent, "Opened spectator battle simulation window");
        }, context: nameof(Handle_NetworkOpenBattleSimulation));
    }

    private static void CloseEncounterMenuBehindSimulation()
    {
        var campaign = Campaign.Current;
        var mapState = Game.Current?.GameStateManager?.ActiveState as MapState;
        var menuContext = campaign?.CurrentMenuContext;

        try
        {
            GameMenu.ExitToLast();
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Failed to exit encounter menu before opening spectator battle simulation");
        }

        try
        {
            menuContext?.Destroy();
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Failed to destroy encounter menu before opening spectator battle simulation");
        }

        if (mapState?.AtMenu == true)
            mapState.ExitMenuMode();
        if (mapState != null)
            mapState.GameMenuId = null;
        if (campaign?.MapStateData != null)
            campaign.MapStateData.GameMenuId = null;
    }

    /// <summary>
    /// [Server] The pacing client dropped: finish and tear down any simulations it was driving so the
    /// swapped-in observer is restored and the tracking entry doesn't leak.
    /// </summary>
    internal void Handle_PlayerDisconnected(MessagePayload<PlayerDisconnected> payload)
    {
        if (ModInformation.IsClient)
            return;

        var peer = payload.What.PlayerId;

        List<KeyValuePair<string, ActiveSimulation>> orphaned;
        lock (simLock)
        {
            orphaned = activeSimulations.Where(entry => entry.Value.Peer == peer).ToList();
        }

        if (orphaned.Count == 0)
            return;

        GameThread.RunCleanupSafe(() =>
        {
            foreach (var entry in orphaned)
            {
                var sim = entry.Value;
                ResolveRemainingRounds(entry.Key, sim);
                FinishOrphanedSimulation(entry.Key, sim);
            }
        }, context: nameof(Handle_PlayerDisconnected));
    }

    private void ResolveRemainingRounds(string mapEventId, ActiveSimulation sim)
    {
        // No client left to pace the playback, so resolve whatever remains and let the battle reach its decision.
        try
        {
            int rounds = 0;
            while (rounds < MaxSimulationRounds && !sim.MapEvent.HasWinner)
            {
                rounds++;
                sim.MapEvent.SimulatePlayerEncounterBattle();
            }
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Battle simulation disconnect cleanup could not resolve another round for {MapEventId}", mapEventId);
        }
    }

    private void FinishOrphanedSimulation(string mapEventId, ActiveSimulation sim)
    {
        if (sim.MapEvent.HasWinner)
        {
            CompleteSimulationSession(mapEventId, sim);
            mapEventLogger.DebugMapEvent(sim.MapEvent,
                "Battle simulation client disconnected; finished server-side. BattleState={BattleState}",
                sim.MapEvent.BattleState);
        }
        else
        {
            CancelSimulationSession(mapEventId, sim);
            mapEventLogger.DebugMapEvent(sim.MapEvent,
                "Battle simulation client disconnected; cancelled unfinished session. BattleState={BattleState}",
                sim.MapEvent.BattleState);
        }
    }

    /// <summary>
    /// [Server, main thread] Complete a simulation that reached a winner: send the winner loot while the
    /// event is still registered, end the session, then let <see cref="BattleFinalizeHandler"/> finalize it
    /// (dedupe, encounter close, won-raid continuation) before telling every client the playback is over.
    /// </summary>
    private void CompleteSimulationSession(string mapEventId, ActiveSimulation sim)
    {
        lock (simLock)
            activeSimulations.Remove(mapEventId);

        if (PlayerWonSimulation(sim.MapEvent))
        {
            try
            {
                // Send loot while the event is still registered so clients can resolve its id.
                network.SendAll(new NetworkBattleSimulationLoot(
                    mapEventId,
                    sim.MapEvent.BattleState,
                    CollectDefeatedCasualties(sim.MapEvent),
                    CollectWinnerContributions(sim.MapEvent)));
            }
            catch (Exception exception)
            {
                Logger.Error(exception, "Failed to capture battle simulation completion data for {MapEventId}", mapEventId);
            }
        }

        EndSimulationSessionSafe(mapEventId, sim);

        // Release before the finalize publish; TryMarkFinalized releases the same claim inline, which would leave released false.
        var released = ServerBattleModeArbiter.ReleaseSimulation(mapEventId);

        messageBroker.Publish(this, new MapEventFinalizeAttempted(sim.MapEvent));
        if (released)
            missionClaim.Announce(mapEventId, BattleStartMode.Unclaimed);
        network.SendAll(new NetworkBattleSimulationFinished(mapEventId));
    }

    // A simulation leader ends the event while a joiner only removes its own party. A leader whose teammate fights in the
    // mission stays at the encounter menu, because ending the event would end that fight.
    private void LeaveOrFinalizeCancelledSimulation(NetPeer requester, MapEvent mapEvent, CancelOutcome outcome)
    {
        if (!playerManager.TryGetPlayer(requester, out var player) ||
            !objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party) ||
            party.MapEvent != mapEvent)
            return;

        if (!party.Party.LeadsItsMapEventSide())
            messageBroker.Publish(requester, new PlayerLeaveBattleAttempted(party.Party));
        else if (outcome == CancelOutcome.Freed)
            messageBroker.Publish(this, new MapEventFinalizeAttempted(mapEvent));
    }

    /// <summary>
    /// [Server, main thread] End an unfinished session; when this call released the simulation claim,
    /// tell the clients it was cancelled. A player who got into the mission meanwhile has the battle from then on
    /// (BR-003).
    /// </summary>
    private CancelOutcome CancelSimulationSession(string mapEventId, ActiveSimulation sim, bool tellPacer = true)
    {
        lock (simLock)
            activeSimulations.Remove(mapEventId);

        EndSimulationSessionSafe(mapEventId, sim);

        if (!ServerBattleModeArbiter.ReleaseSimulation(mapEventId))
            return CancelOutcome.AlreadyEnded;

        // A failed send must not keep the battle from the player who fights in its mission.
        GameThread.RunSafe(() =>
        {
            var cancelled = new NetworkBattleSimulationCancelled(mapEventId);
            if (tellPacer)
                network.SendAll(cancelled);
            else
                network.SendAllBut(sim.Peer, cancelled);
        }, context: $"Cancel the simulation of battle {mapEventId}");
        return missionClaim.ReturnAfterSimulation(mapEventId) ? CancelOutcome.KeptForMission : CancelOutcome.Freed;
    }

    private static void EndSimulationSessionSafe(string mapEventId, ActiveSimulation sim)
    {
        try
        {
            EndSimulationSession(sim);
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Failed to end battle simulation session for {MapEventId}", mapEventId);
        }
    }

    /// <summary>
    /// [Server, main thread] End the simulation session: commit XP and release the simulation troop
    /// allocations (mirroring <c>MapEvent.SimulateBattleRoundEndSession</c>), then restore the observer
    /// that was swapped out when the simulation began.
    /// </summary>
    private static void EndSimulationSession(ActiveSimulation sim)
    {
        // A cancel queued behind a completed advance arrives after the finalize tore the sides down.
        if (sim.MapEvent.IsFinalized)
            return;

        try
        {
            foreach (var side in sim.MapEvent._sides)
            {
                sim.MapEvent.CommitXpGains();
                side.EndSimulation();
            }
        }
        finally
        {
            sim.MapEvent.BattleObserver = sim.PreviousObserver;
        }
    }

    private bool TryResolveCharacterObject(string objectId, bool isHero, out CharacterObject characterObject)
    {
        characterObject = null;

        if (isHero)
        {
            if (!objectManager.TryGetObject<Hero>(objectId, out var hero))
                return false;

            characterObject = hero.CharacterObject;
            return characterObject != null;
        }

        return objectManager.TryGetObject(objectId, out characterObject);
    }
}
