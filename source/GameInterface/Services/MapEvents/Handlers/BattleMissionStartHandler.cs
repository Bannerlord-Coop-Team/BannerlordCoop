using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Barters;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.Hideouts;
using GameInterface.Services.Hideouts.Handlers;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.SiegeEvents;
using Helpers;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Concurrent;
using TaleWorlds.CampaignSystem;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>
/// [Server] Owns the live battle-mission start flow (split out of <see cref="BattleHandler"/>). It answers the
/// mission-mode <see cref="NetworkBattleStartRequest"/>: gate it against <see cref="ServerBattleModeArbiter"/>, apply
/// the attack's hostile consequences, make the sides mission-ready, reply, send the mission start to participants
/// (<see cref="NetworkStartAttackMission"/>), and claim the mission mode on every client
/// (<see cref="NetworkBattleModeSet"/>). <see cref="BattleMissionOpenHandler"/> opens the mission on each client.
/// </summary>
internal class BattleMissionStartHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleMissionStartHandler>();

    // Exclusive upper bound for the terrain seed, preserving the range of the original
    // client-side MBRandom.RandomInt(10000) roll this replaces.
    private const int MaxTerrainSeed = 10000;

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly INetwork network;
    private readonly IMapEventLogger mapEventLogger;
    private readonly IBattleMissionInitializerResolver missionInitializerResolver;
    private readonly IBattleTroopReserveBuilder reserveBuilder;
    private readonly IBattleHostRetentionPolicy retentionPolicy;
    private readonly HideoutRaidHandler hideoutRaids;
    private readonly ISiegeKeepRoster keepRoster;

    // Server-side: the complete mission initializer chosen once per map event and reused for late entrants.
    private readonly ConcurrentDictionary<string, MissionInitializerRecord> mapEventMissionInitializers =
        new ConcurrentDictionary<string, MissionInitializerRecord>();
    private readonly Random terrainSeedRandom = new Random();

    // Server-side: the siege mission inputs, rebuilt on each new mission claim and shared by joiners while that
    // mission is open so they load the same scene. Evicted with the terrain seed when the event finalizes.
    private readonly ConcurrentDictionary<string, NetworkStartSiegeMission> siegeMissionSnapshots = new ConcurrentDictionary<string, NetworkStartSiegeMission>();

    // Server-side: the initiator of the first attack start sent to participants, cleared on a new claim or event finalization.
    private readonly ConcurrentDictionary<string, string> missionInitiators = new ConcurrentDictionary<string, string>();

    public BattleMissionStartHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        INetwork network,
        IMapEventLogger mapEventLogger,
        IBattleMissionInitializerResolver missionInitializerResolver,
        IBattleTroopReserveBuilder reserveBuilder,
        IBattleHostRetentionPolicy retentionPolicy,
        ISiegeKeepRoster keepRoster,
        HideoutRaidHandler hideoutRaids = null)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.network = network;
        this.mapEventLogger = mapEventLogger;
        this.missionInitializerResolver = missionInitializerResolver;
        this.reserveBuilder = reserveBuilder;
        this.retentionPolicy = retentionPolicy;
        this.hideoutRaids = hideoutRaids;
        this.keepRoster = keepRoster;

        messageBroker.Subscribe<NetworkBattleStartRequest>(Handle_NetworkBattleStartRequest);
        messageBroker.Subscribe<MapEventFinalized>(Handle_MapEventFinalized);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkBattleStartRequest>(Handle_NetworkBattleStartRequest);
        messageBroker.Unsubscribe<MapEventFinalized>(Handle_MapEventFinalized);
    }

    /// <summary>The battle ended — drop its cached mission inputs (server-side; a no-op on a client's empty maps).</summary>
    private void Handle_MapEventFinalized(MessagePayload<MapEventFinalized> payload)
    {
        if (objectManager.TryGetId(payload.What.MapEvent, out var mapEventId))
        {
            mapEventMissionInitializers.TryRemove(mapEventId, out _);
            siegeMissionSnapshots.TryRemove(mapEventId, out _);
            missionInitiators.TryRemove(mapEventId, out _);
        }
    }

    /// <summary>[Server] Handle a battle-start request for the live-mission mode: gate it, make the sides
    /// mission-ready, send the mission start to participants, and reply. Other modes are ignored here.</summary>
    private void Handle_NetworkBattleStartRequest(MessagePayload<NetworkBattleStartRequest> payload)
    {
        if (ModInformation.IsClient)
            return;

        if (payload.What.Mode != (int)BattleStartMode.Mission)
            return;

        if (!(payload.Who is NetPeer requester))
        {
            Logger.Error("Received {Message} with no originating peer", nameof(NetworkBattleStartRequest));
            return;
        }

        // _sides is game state the main-thread tick also touches; mutating it from the
        // network thread races the tick. Make the sides mission-ready on the main thread.
        // Re-resolve the event at drain time: it may have finalized between this request
        // arriving and the queued action running, in which case a captured reference would
        // point at a torn-down event.
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObject(payload.What.MapEventId, out MapEvent mapEvent))
                return;

            var operation = "validate requesting participant";
            var isNewMissionClaim = false;
            var startAccepted = false;
            // The reservation of each player this start loads into the mission, until the player is told to open it.
            var unsentStarts = new Dictionary<string, Guid>();

            // Refusing a start is returning before it is accepted: the finally block gives everything back and replies.
            try
            {
                if (!playerManager.TryGetCurrentPlayer(requester, out var requestingPlayer) ||
                    !TryGetParticipantParty(requestingPlayer, payload.What, mapEvent, out var attackerMobileParty))
                {
                    Logger.Warning("Rejecting attack mission start for map event {MapEventId}: requester is not an authoritative participant",
                        payload.What.MapEventId);
                    return;
                }

                // A kept naval host stays at the encounter until the server concludes the result it reported (R41a).
                operation = "validate kept naval host";
                if (retentionPolicy.RefusesEntry(payload.What.MapEventId, requestingPlayer.ControllerId))
                {
                    Logger.Information("Rejecting attack mission start for map event {MapEventId}: host {ControllerId} already reported its naval result",
                        payload.What.MapEventId, requestingPlayer.ControllerId);
                    return;
                }

                HideoutRaidState hideoutRaid = null;
                Hero hideoutPlayerHero = null;
                if (mapEvent.EventType == MapEvent.BattleTypes.Hideout &&
                    (mapEvent.IsFinalized || mapEvent.BattleState != BattleState.None ||
                     hideoutRaids == null || !hideoutRaids.TryGetRaid(mapEvent, out hideoutRaid) ||
                     !hideoutRaids.IsAdmitted(mapEvent, attackerMobileParty) ||
                     !objectManager.TryGetObject(requestingPlayer.HeroId, out hideoutPlayerHero)))
                {
                    return;
                }

                operation = "validate hostile action mode";
                if (mapEvent.IsUnsupportedMultiPlayerHostileAction())
                {
                    Logger.Warning("Rejecting attack mission start for map event {MapEventId}: this hostile action does not support multiple player parties", payload.What.MapEventId);
                    return;
                }

                operation = "validate naval battle";
                if (!IsNavalBattleAdmitted(mapEvent.IsNavalMapEvent, ModInformation.IsNavalEnabled))
                {
                    Logger.Warning("Rejecting attack mission start for map event {MapEventId}: naval battles need NavalDLC and the coop naval code on the server", payload.What.MapEventId);
                    return;
                }

                if (mapEvent.IsNavalBattleWithoutShips(attackerMobileParty))
                {
                    Logger.Warning("Rejecting attack mission start for map event {MapEventId}: the requesting party has no ships", payload.What.MapEventId);
                    return;
                }

                // A siege in the lord's hall only opens the keep for the players its locked keep roster seated.
                // Rejected before the arbiter claim so the event stays open for auto-resolve.
                operation = "validate siege stage";
                bool isLordsHall = mapEvent.IsSiegeKeepStage();
                if (isLordsHall && !keepRoster.IsAdmitted(mapEvent, attackerMobileParty))
                {
                    Logger.Information("Rejecting keep mission for {MapEventId}: the requester has no place in a locked keep roster",
                        payload.What.MapEventId);
                    return;
                }

                // Server-authoritative mode gate: accept the live mission only if no auto-resolve simulation already
                // owns this event. On reject, don't make the sides mission-ready or reply — the requesting client
                // waits for NetworkStartAttackMission to open the mission, so it simply stays at the encounter menu.
                operation = "claim mission mode";
                if (!ServerBattleModeArbiter.TryClaimMission(payload.What.MapEventId, out isNewMissionClaim))
                {
                    mapEventLogger.DebugMapEvent(mapEvent, "Rejecting attack mission: an auto-resolve simulation is already underway for this event");
                    return;
                }

                // From here on the requester counts as loading, so taking wounded players out can't free the claim.
                operation = "reserve requesting player";
                ReserveMissionEntry(payload.What.MapEventId, requestingPlayer.ControllerId, requester, unsentStarts);

                // Naval village raids are single player until #4117, so only the first claim opens the battle and nobody else is sent into it
                operation = "claim naval raid mission";
                if (MapEventHelper.IsNavalRaid(mapEvent))
                {
                    if (!isNewMissionClaim)
                    {
                        Logger.Warning("Rejecting attack mission start for naval raid {MapEventId}: it is already claimed and naval village raids are single player", payload.What.MapEventId);
                        return;
                    }

                    ApplyClientAttackHostileConsequences(mapEvent, attackerMobileParty.Party);
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, true));
                    startAccepted = true;
                    // The accepted reply alone opens this mission.
                    unsentStarts.Remove(requestingPlayer.ControllerId);
                    network.SendAll(new NetworkBattleModeSet(payload.What.MapEventId, (int)BattleStartMode.Mission));
                    return;
                }

                mapEventLogger.DebugMapEvent(mapEvent, "Handling network attack mission attempted for map event. Making sides mission-ready and replying with mission start");

                // Apply the diplomatic consequences of the client's attack (war / relation)
                // authoritatively before the mission opens, reproducing the hostile-action head of
                // vanilla EncounterAttackConsequence that neither the client nor the server runs.
                operation = "apply attack hostile-action consequences";
                ApplyClientAttackHostileConsequences(mapEvent, attackerMobileParty.Party);

                // Wounded players were never seated in the keep, and they stay in the siege to see its result.
                if (isNewMissionClaim && !isLordsHall)
                {
                    operation = "remove wounded non-initiating players";
                    if (!RemoveWoundedNonInitiatorParties(
                            payload.What.MapEventId,
                            mapEvent,
                            payload.What.AttackerPartyId))
                    {
                        return;
                    }
                }

                operation = "make map event sides mission-ready";
                if (hideoutRaid == null)
                    reserveBuilder.PrepareMissionReserves(mapEvent, attackerMobileParty);
                else if (isNewMissionClaim)
                {
                    // Native hideout priorities read MainParty, which is absent on a dedicated server.
                    using var context = new BarterPlayerContext(hideoutPlayerHero, attackerMobileParty);
                    reserveBuilder.PrepareMissionReserves(mapEvent, attackerMobileParty);
                }

                if (isNewMissionClaim)
                    missionInitiators.TryRemove(payload.What.MapEventId, out _);

                string initiatingPartyId;
                if (hideoutRaid != null)
                    initiatingPartyId = hideoutRaid.InitiatingPartyId;
                else if (!missionInitiators.TryGetValue(payload.What.MapEventId, out initiatingPartyId))
                    initiatingPartyId = payload.What.AttackerPartyId;

                operation = "build mission start";
                IMessage missionStartMessage;
                if (hideoutRaid != null)
                    missionStartMessage = CreateHideoutStart(payload.What.MapEventId, mapEvent, attackerMobileParty, hideoutRaid);
                else if (StartsSiegeMission(payload.What.MapEventId, mapEvent))
                    missionStartMessage = CreateSiegeStart(payload.What, mapEvent, isNewMissionClaim, isLordsHall);
                else
                    missionStartMessage = CreateAttackStart(payload.What, mapEvent, initiatingPartyId);

                operation = "snapshot mission participants";
                var participants = GetMissionParticipants(payload.What.MapEventId, mapEvent);
                // Everyone can drop while the start is prepared, and a new claim nobody loads into has to go.
                if (isNewMissionClaim && participants.Count == 0)
                {
                    Logger.Warning("Rejecting attack mission start for map event {MapEventId}: found no participant to send into the mission", payload.What.MapEventId);
                    return;
                }

                operation = "reserve mission participants";
                foreach (var participant in participants)
                    ReserveMissionEntry(payload.What.MapEventId, participant.ControllerId, participant.Peer, unsentStarts);

                // Reply first so the requesting client's blocked consequence unblocks before the mission-open
                // message arrives — the mission then opens off the menu-consequence stack, as in the pre-coordinator
                // flow, rather than re-entrantly during the blocking wait.
                operation = "send battle start reply";
                network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, true));
                startAccepted = true;
                // An empty start must leave the initiator unset for the first start that reaches a participant.
                bool startsAttackMission = missionStartMessage is NetworkStartAttackMission;
                if (participants.Count > 0 && startsAttackMission)
                    missionInitiators.TryAdd(payload.What.MapEventId, initiatingPartyId);

                operation = "send mission start";
                SendMissionStart(participants, missionStartMessage, unsentStarts);

                // Claim the event for the mission mode on every client, so one still sitting at the encounter menu
                // greys out the auto-resolve option — a map event is fought as a live mission XOR an auto-resolve,
                // never both (see BattleModeEncounterOptionsPatch / BattleModeRegistry).
                operation = "send battle mode";
                network.SendAll(new NetworkBattleModeSet(payload.What.MapEventId, (int)BattleStartMode.Mission));
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to {Operation} for {Message}", operation, nameof(NetworkBattleStartRequest));
            }
            finally
            {
                // The claim goes first, so cancelling the joins doesn't tell clients about a mission they never heard of.
                if (!startAccepted && isNewMissionClaim)
                    ServerBattleModeArbiter.Release(payload.What.MapEventId);

                foreach (var unsentStart in unsentStarts)
                {
                    messageBroker.Publish(this,
                        new BattleJoinCancelled(payload.What.MapEventId, unsentStart.Key, unsentStart.Value));
                }

                if (!startAccepted)
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
            }
        }, context: nameof(Handle_NetworkBattleStartRequest));
    }

    private bool TryGetParticipantParty(
        Player player,
        NetworkBattleStartRequest request,
        MapEvent mapEvent,
        out MobileParty party)
    {
        party = null;
        return string.Equals(player.MobilePartyId, request.AttackerPartyId, StringComparison.Ordinal) &&
            objectManager.TryGetObject(player.MobilePartyId, out party) &&
            mapEvent.FindMapEventParty(party.Party) != null;
    }

    private NetworkStartAttackMission CreateHideoutStart(string mapEventId, MapEvent mapEvent, MobileParty attackerParty,
        HideoutRaidState hideoutRaid)
    {
        var initializer = GetOrCreateMissionInitializerSnapshot(mapEventId,
            () => CreateHideoutMissionInitializer(mapEvent, attackerParty, hideoutRaid));
        return new NetworkStartAttackMission(mapEventId, initializer,
            hideoutRaid.InitiatingPartyId, woundedEntryPartyId: hideoutRaid.InitiatingPartyId,
            isHideout: true, isDirectAssault: hideoutRaid.IsDirectAssault);
    }

    // Vanilla flips Siege and SiegeOutside as defenders outside the walls join or leave, so a late
    // joiner gets the mission kind the battle opened with instead of re-reading the live type.
    private bool StartsSiegeMission(string mapEventId, MapEvent mapEvent) =>
        siegeMissionSnapshots.ContainsKey(mapEventId) ||
        (!mapEventMissionInitializers.ContainsKey(mapEventId) && (mapEvent.IsSiegeAssault || mapEvent.IsSiegeAmbush));

    private NetworkStartSiegeMission CreateSiegeStart(NetworkBattleStartRequest request, MapEvent mapEvent,
        bool isNewMissionClaim, bool isLordsHall)
    {
        // A new claim means no mission is open, so re-read the engine and wall damage the last one wrote
        // back, keeping the siege kind it opened with.
        if (isNewMissionClaim || !siegeMissionSnapshots.TryGetValue(request.MapEventId, out var snapshot))
        {
            snapshot = BuildSiegeMissionSnapshot(request.MapEventId, mapEvent);
            siegeMissionSnapshots[request.MapEventId] = snapshot;
        }
        // Wounded non-initiators were removed before; the client-side eligibility check remains a fallback.
        return new NetworkStartSiegeMission(
            snapshot.MapEventId,
            snapshot.WallLevel,
            snapshot.WallHitPointRatios,
            snapshot.AttackerEngines,
            snapshot.DefenderEngines,
            snapshot.SettlementId,
            woundedEntryPartyId: request.AttackerPartyId,
            isSallyOut: snapshot.IsSallyOut,
            isLordsHall: isLordsHall);
    }

    private NetworkStartAttackMission CreateAttackStart(NetworkBattleStartRequest request, MapEvent mapEvent,
        string initiatingPartyId)
    {
        MissionInitializerRecord missionInitializer = GetOrCreateMissionInitializerSnapshot(
            request.MapEventId,
            () => missionInitializerResolver.Create(
                mapEvent,
                RollTerrainSeed(),
                GetAtmosphereOnCampaign(mapEvent)));
        return new NetworkStartAttackMission(
            request.MapEventId, missionInitializer,
            initiatingPartyId, woundedEntryPartyId: request.AttackerPartyId);
    }

    // The connected players in the map event that open the mission; a kept naval host waits for the conclusion instead,
    // and a ship-less player in a naval battle is left out.
    private IReadOnlyList<MissionParticipant> GetMissionParticipants(string mapEventId, MapEvent mapEvent)
    {
        var participants = new List<MissionParticipant>();
        foreach (var player in playerManager.Players)
        {
            if (retentionPolicy.RefusesEntry(mapEventId, player.ControllerId) ||
                !playerManager.TryGetPeer(player.ControllerId, out var peer) ||
                !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party) ||
                mapEvent.FindMapEventParty(party.Party, out var side) is not MapEventParty mapEventParty ||
                !objectManager.TryGetIdWithLogging(side, out var sideId) ||
                !objectManager.TryGetIdWithLogging(mapEventParty, out var mapEventPartyId) ||
                !objectManager.TryGetIdWithLogging(party.Party, out var partyId))
            {
                continue;
            }

            if (mapEvent.EventType == MapEvent.BattleTypes.Hideout &&
                hideoutRaids?.IsAdmitted(mapEvent, party) != true)
                continue;

            if (mapEvent.IsNavalBattleWithoutShips(party))
                continue;

            // Walls players without a keep place watch for the result instead.
            if (keepRoster.IsLocked(mapEvent) && !keepRoster.IsAdmitted(mapEvent, party))
                continue;

            participants.Add(new MissionParticipant(
                player.ControllerId,
                peer,
                sideId,
                mapEventPartyId,
                partyId));
        }

        return participants;
    }

    private void ReserveMissionEntry(string mapEventId, string controllerId, NetPeer peer, Dictionary<string, Guid> unsentStarts)
    {
        if (unsentStarts.ContainsKey(controllerId))
            return;

        var reservationId = Guid.NewGuid();
        unsentStarts.Add(controllerId, reservationId);
        messageBroker.Publish(this, new BattleJoinAccepted(mapEventId, controllerId, reservationId, peer, entersMission: true));
    }

    private void SendMissionStart(IReadOnlyList<MissionParticipant> participants, IMessage message,
        Dictionary<string, Guid> unsentStarts)
    {
        if (message is NetworkStartAttackMission attackMission)
        {
            Logger.Information(
                "[BattleMissionLifecycle] Sending attack mission start: mapEvent={MapEventId} initiatingParty={InitiatingPartyId} participantCount={ParticipantCount}",
                attackMission.MapEventId,
                attackMission.InitiatingPartyId,
                participants.Count);
        }

        foreach (var participant in participants)
        {
            // Replay the recipient's authoritative membership first. The ordered channel and
            // idempotent client attachment make it present before the mission-start guard runs.
            network.Send(participant.Peer, new NetworkAddBattleParty(
                participant.MapEventSideId,
                participant.MapEventPartyId,
                participant.PartyId));
            network.Send(participant.Peer, message);
            unsentStarts.Remove(participant.ControllerId);
        }
    }

    private sealed class MissionParticipant
    {
        public string ControllerId { get; }
        public NetPeer Peer { get; }
        public string MapEventSideId { get; }
        public string MapEventPartyId { get; }
        public string PartyId { get; }

        public MissionParticipant(
            string controllerId,
            NetPeer peer,
            string mapEventSideId,
            string mapEventPartyId,
            string partyId)
        {
            ControllerId = controllerId;
            Peer = peer;
            MapEventSideId = mapEventSideId;
            MapEventPartyId = mapEventPartyId;
            PartyId = partyId;
        }
    }

    internal MissionInitializerRecord GetOrCreateMissionInitializerSnapshot(
        string mapEventId,
        Func<MissionInitializerRecord> create)
    {
        return mapEventMissionInitializers.GetOrAdd(mapEventId, _ => create());
    }

    private static AtmosphereInfo GetAtmosphereOnCampaign(MapEvent mapEvent)
    {
        var weatherModel = Campaign.Current?.Models?.MapWeatherModel;
        if (weatherModel == null)
            return default;

        try
        {
            return weatherModel.GetAtmosphereModel(mapEvent.Position);
        }
        catch (Exception e)
        {
            Logger.Warning(e, "Failed to read campaign atmosphere for map event; using default atmosphere");
            return default;
        }
    }

    /// <summary>
    /// When a client attacks a not-already-hostile party, declares war on the target faction and
    /// applies the player-hostility relation penalty against its leader - the war block of vanilla
    /// MenuHelper.EncounterAttackConsequence (BeHostileAction.ApplyEncounterHostileAction), which
    /// neither the client (it defers to the server) nor the dedicated server (it never opens the
    /// encounter menu) runs.
    /// </summary>
    private static void ApplyClientAttackHostileConsequences(MapEvent mapEvent, PartyBase attackerParty)
    {
        MapEventHostileActionConsequences.Apply(mapEvent, attackerParty, "attack");
    }

    private bool RemoveWoundedNonInitiatorParties(
        string mapEventId,
        MapEvent mapEvent,
        string initiatingPartyId)
    {
        foreach (var player in playerManager.Players)
        {
            if (string.Equals(player.MobilePartyId, initiatingPartyId, StringComparison.Ordinal) ||
                !objectManager.TryGetObject<Hero>(player.HeroId, out var hero) ||
                !hero.IsWounded ||
                !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var mobileParty) ||
                mapEvent.FindMapEventParty(mobileParty.Party) == null ||
                !objectManager.TryGetId(mobileParty.Party, out var partyId))
                continue;

            bool leaveSiege = mapEvent.IsSiegeAssault && mobileParty.Party.Side == BattleSideEnum.Attacker;
            mobileParty.Party.MapEventSide = null;
            messageBroker.Publish(this, new BattleJoinCancelled(mapEventId, player.ControllerId));

            if (mapEvent.IsFinalized)
                return false;

            // Preserve the client's PlayerSiege reference until its explicit cleanup runs.
            network.SendAll(new NetworkPartyLeftBattle(partyId, leaveSiege));

            if (leaveSiege && mobileParty.BesiegerCamp != null)
                mobileParty.BesiegerCamp = null;
        }

        return true;
    }

    internal bool RemoveWoundedNonInitiatorParties(MapEvent mapEvent, string initiatingPartyId)
    {
        if (!objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId))
            return false;

        return RemoveWoundedNonInitiatorParties(mapEventId, mapEvent, initiatingPartyId);
    }

    private int RollTerrainSeed()
    {
        // This runs on the network thread, so it avoids MBRandom, which mutates the
        // game's shared main-thread RNG state. System.Random is not thread-safe, so
        // the shared instance is guarded.
        lock (terrainSeedRandom)
        {
            return terrainSeedRandom.Next(MaxTerrainSeed);
        }
    }

    internal static MissionInitializerRecord CreateHideoutMissionInitializer(MapEvent mapEvent,
        MobileParty initiatingParty, HideoutRaidState raid)
    {
        var location = mapEvent.MapEventSettlement.LocationComplex.GetLocationWithId("hideout_center");
        return new MissionInitializerRecord(location.GetSceneName(0))
        {
            SceneLevels = raid.IsDirectAssault ? "level_2" : "level_1",
            PlayingInCampaignMode = Campaign.Current.GameMode == CampaignGameMode.Campaign,
            DamageToFriendsMultiplier = Campaign.Current.Models.DifficultyModel.GetPlayerTroopsReceivedDamageMultiplier(),
            DamageFromPlayerToFriendsMultiplier = Campaign.Current.Models.DifficultyModel.GetPlayerTroopsReceivedDamageMultiplier(),
            AtmosphereOnCampaign = GetAtmosphereOnCampaign(mapEvent),
            TerrainType = Campaign.Current.MapSceneWrapper == null ? 0 :
                (int)Campaign.Current.MapSceneWrapper.GetFaceTerrainType(initiatingParty.CurrentNavigationFace),
            DecalAtlasGroup = 3,
            DisableCorpseFadeOut = !raid.IsDirectAssault,
        };
    }

    /// <summary>[Server] Snapshot the mission-defining siege inputs for one map event.</summary>
    private NetworkStartSiegeMission BuildSiegeMissionSnapshot(string mapEventId, MapEvent mapEvent)
    {
        var settlement = mapEvent.MapEventSettlement;
        if (settlement == null || settlement.SiegeEvent == null)
            throw new InvalidOperationException($"Siege map event {mapEventId} has no active settlement siege");
        if (!objectManager.TryGetIdWithLogging(settlement, out var settlementId))
            throw new InvalidOperationException($"Siege settlement for {mapEventId} is not registered");

        var siegeEvent = settlement.SiegeEvent;
        int wallLevel = settlement.Town.GetWallLevel();

        var attackerEngines = SiegeEngineStateConverter.ToEngineStates(siegeEvent.GetPreparedAndActiveSiegeEngines(siegeEvent.GetSiegeEventSide(BattleSideEnum.Attacker)));
        var defenderEngines = SiegeEngineStateConverter.ToEngineStates(siegeEvent.GetPreparedAndActiveSiegeEngines(siegeEvent.GetSiegeEventSide(BattleSideEnum.Defender)));

        return new NetworkStartSiegeMission(mapEventId, wallLevel,
            settlement.SettlementWallSectionHitPointsRatioList.ToArray(), attackerEngines, defenderEngines,
            settlementId, woundedEntryPartyId: null, isSallyOut: mapEvent.IsSiegeAmbush);
    }

    // A naval battle opens only where NavalDLC is enabled and the coop naval code shipped (ModInformation.IsNavalEnabled).
    internal static bool IsNavalBattleAdmitted(bool isNavalMapEvent, bool navalEnabled)
    {
        return !isNavalMapEvent || navalEnabled;
    }
}
