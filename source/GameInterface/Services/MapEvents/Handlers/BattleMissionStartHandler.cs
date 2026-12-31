using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.Barters;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.Hideouts;
using GameInterface.Services.Hideouts.Handlers;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.SiegeEvents;
using Helpers;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Linq;
using TaleWorlds.CampaignSystem;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>
/// Owns the live battle-mission start flow (split out of <see cref="BattleHandler"/>). On the server it answers the
/// mission-mode <see cref="NetworkBattleStartRequest"/>: gate it against <see cref="ServerBattleModeArbiter"/>, apply
/// the attack's hostile consequences, make the sides mission-ready, reply, send the mission start to participants
/// (<see cref="NetworkStartAttackMission"/>), and claim the mission mode on every client
/// (<see cref="NetworkBattleModeSet"/>). Eligible clients in the map event open the coop field-battle mission.
/// </summary>
internal class BattleMissionStartHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleMissionStartHandler>();

    // Exclusive upper bound for the terrain seed, preserving the range of the original
    // client-side MBRandom.RandomInt(10000) roll this replaces.
    private const int MaxTerrainSeed = 10000;
    private const int SiegeMissionOpenRetrySeconds = 30;

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly IRetreatedMapEventPartyTracker retreatedPartyTracker;
    private readonly INetwork network;
    private readonly IMapEventLogger mapEventLogger;
    private readonly IBattleMissionInitializerResolver missionInitializerResolver;
    private readonly IBattleTroopReserveBuilder reserveBuilder;
    private readonly IBattleHostRetentionPolicy retentionPolicy;
    private readonly HideoutRaidHandler hideoutRaids;
    private readonly ISiegeKeepRoster keepRoster;
    private readonly ISiegeDeploymentRoster siegeDeployment;
    private static long attackMissionStartSequence;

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
        IRetreatedMapEventPartyTracker retreatedPartyTracker,
        INetwork network,
        IMapEventLogger mapEventLogger,
        IBattleMissionInitializerResolver missionInitializerResolver,
        IBattleTroopReserveBuilder reserveBuilder,
        IBattleHostRetentionPolicy retentionPolicy,
        ISiegeKeepRoster keepRoster,
        ISiegeDeploymentRoster siegeDeployment,
        HideoutRaidHandler hideoutRaids = null)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.retreatedPartyTracker = retreatedPartyTracker;
        this.network = network;
        this.mapEventLogger = mapEventLogger;
        this.missionInitializerResolver = missionInitializerResolver;
        this.reserveBuilder = reserveBuilder;
        this.retentionPolicy = retentionPolicy;
        this.hideoutRaids = hideoutRaids;
        this.keepRoster = keepRoster;
        this.siegeDeployment = siegeDeployment;

        messageBroker.Subscribe<NetworkBattleStartRequest>(Handle_NetworkBattleStartRequest);
        messageBroker.Subscribe<NetworkStartAttackMission>(Handle_NetworkStartAttackMission);
        messageBroker.Subscribe<NetworkStartSiegeMission>(Handle_NetworkStartSiegeMission);
        messageBroker.Subscribe<MapEventFinalized>(Handle_MapEventFinalized);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkBattleStartRequest>(Handle_NetworkBattleStartRequest);
        messageBroker.Unsubscribe<NetworkStartAttackMission>(Handle_NetworkStartAttackMission);
        messageBroker.Unsubscribe<NetworkStartSiegeMission>(Handle_NetworkStartSiegeMission);
        messageBroker.Unsubscribe<MapEventFinalized>(Handle_MapEventFinalized);
    }

    /// <summary>The battle ended — drop its cached mission inputs (server-side; a no-op on a client's empty maps).</summary>
    private void Handle_MapEventFinalized(MessagePayload<MapEventFinalized> payload)
    {
        if (objectManager.TryGetId(payload.What.MapEvent, out var mapEventId))
        {
            mapEventMissionInitializers.TryRemove(mapEventId, out _);
            siegeMissionSnapshots.TryRemove(mapEventId, out _);
            siegeDeployment.Forget(mapEventId);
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
            var operation = "resolve map event";
            var isNewMissionClaim = false;
            var startAccepted = false;

            try
            {
                if (!objectManager.TryGetObject(payload.What.MapEventId, out MapEvent mapEvent))
                {
                    Logger.Information("Rejecting attack mission start for map event {MapEventId}: the battle is no longer registered",
                        payload.What.MapEventId);
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                    return;
                }

                operation = "validate requesting participant";
                if (!TryGetRequestingParticipant(requester, payload.What, mapEvent, out var attackerMobileParty, out var controllerId))
                {
                    Logger.Warning("Rejecting attack mission start for map event {MapEventId}: requester is not an authoritative participant",
                        payload.What.MapEventId);
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                    return;
                }

                // A kept naval host stays at the encounter until the server concludes the result it reported (R41a).
                operation = "validate kept naval host";
                if (retentionPolicy.RefusesEntry(payload.What.MapEventId, controllerId))
                {
                    Logger.Information("Rejecting attack mission start for map event {MapEventId}: host {ControllerId} already reported its naval result",
                        payload.What.MapEventId, controllerId);
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                    return;
                }

                HideoutRaidState hideoutRaid = null;
                Hero hideoutPlayerHero = null;
                if (mapEvent.EventType == MapEvent.BattleTypes.Hideout &&
                    (mapEvent.IsFinalized || mapEvent.BattleState != BattleState.None ||
                     hideoutRaids == null || !hideoutRaids.TryGetRaid(mapEvent, out hideoutRaid) ||
                     !hideoutRaids.IsAdmitted(mapEvent, attackerMobileParty) ||
                     !playerManager.TryGetPlayer(requester, out var hideoutPlayer) ||
                     !objectManager.TryGetObject(hideoutPlayer.HeroId, out hideoutPlayerHero)))
                {
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                    return;
                }

                operation = "validate hostile action mode";
                if (mapEvent.IsUnsupportedMultiPlayerHostileAction())
                {
                    Logger.Warning("Rejecting attack mission start for map event {MapEventId}: this hostile action does not support multiple player parties", payload.What.MapEventId);
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                    return;
                }

                operation = "validate naval battle";
                if (!IsNavalBattleAdmitted(mapEvent.IsNavalMapEvent, ModInformation.IsNavalEnabled))
                {
                    Logger.Warning("Rejecting attack mission start for map event {MapEventId}: naval battles need NavalDLC and the coop naval code on the server", payload.What.MapEventId);
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                    return;
                }

                if (mapEvent.IsNavalBattleWithoutShips(attackerMobileParty))
                {
                    Logger.Warning("Rejecting attack mission start for map event {MapEventId}: the requesting party has no ships", payload.What.MapEventId);
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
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
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                    return;
                }

                // Server-authoritative mode gate: accept the live mission only if no auto-resolve simulation already
                // owns this event. On reject, don't make the sides mission-ready or reply — the requesting client
                // waits for NetworkStartAttackMission to open the mission, so it simply stays at the encounter menu.
                operation = "claim mission mode";
                if (!ServerBattleModeArbiter.TryClaimMission(payload.What.MapEventId, out isNewMissionClaim))
                {
                    mapEventLogger.DebugMapEvent(mapEvent, "Rejecting attack mission: an auto-resolve simulation is already underway for this event");
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                    return;
                }

                // The first keep start can share the walls claim.
                siegeMissionSnapshots.TryGetValue(payload.What.MapEventId, out var openMission);
                bool keepAlreadyOpen = siegeDeployment.IsKeepOpen(payload.What.MapEventId);
                bool openingKeep = isLordsHall && !keepAlreadyOpen;
                bool isLateJoin = !isNewMissionClaim && !openingKeep;
                if (isLateJoin && openMission != null && siegeDeployment.WasInvited(
                    payload.What.MapEventId, controllerId, mapEvent.FindMapEventParty(attackerMobileParty.Party), out bool entered))
                {
                    operation = "resend siege start";
                    ResendSiegeStart(requester, payload.What, mapEvent, openMission, controllerId, entered, ref startAccepted);
                    return;
                }

                // There is no exterior for a new party in the keep or an ambush.
                if (isLateJoin && mapEvent.IsClosedToNewParties())
                {
                    Logger.Warning("Rejecting late start for {MapEventId} by {PartyId}. Keep={Keep}, ambush={Ambush}",
                        payload.What.MapEventId, payload.What.AttackerPartyId, isLordsHall, mapEvent.IsSiegeAmbush);
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                    return;
                }

                // Naval village raids are single player until #4117, so only the first claim opens the battle and nobody else is sent into it
                operation = "claim naval raid mission";
                if (MapEventHelper.IsNavalRaid(mapEvent))
                {
                    if (!isNewMissionClaim)
                    {
                        Logger.Warning("Rejecting attack mission start for naval raid {MapEventId}: it is already claimed and naval village raids are single player", payload.What.MapEventId);
                        network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                        return;
                    }

                    ApplyClientAttackHostileConsequences(mapEvent, attackerMobileParty.Party);
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, true));
                    startAccepted = true;
                    network.SendAll(new NetworkBattleModeSet(payload.What.MapEventId, (int)BattleStartMode.Mission));
                    return;
                }

                mapEventLogger.DebugMapEvent(mapEvent, "Handling network attack mission attempted for map event. Making sides mission-ready and replying with mission start");

                // Apply the diplomatic consequences of the client's attack (war / relation)
                // authoritatively before the mission opens, reproducing the hostile-action head of
                // vanilla EncounterAttackConsequence that neither the client nor the server runs.
                operation = "apply attack hostile-action consequences";
                ApplyClientAttackHostileConsequences(mapEvent, attackerMobileParty.Party);
                if (mapEvent.IsFinalized)
                {
                    Logger.Information("Rejecting attack mission start for map event {MapEventId}: declaring war ended the battle",
                        payload.What.MapEventId);
                    ServerBattleModeArbiter.Release(payload.What.MapEventId);
                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                    return;
                }

                // Wounded players were never seated in the keep, and they stay in the siege to see its result.
                if (isNewMissionClaim && !isLordsHall)
                {
                    operation = "remove wounded non-initiating players";
                    if (!RemoveWoundedNonInitiatorParties(
                            payload.What.MapEventId,
                            mapEvent,
                            payload.What.AttackerPartyId))
                    {
                        ServerBattleModeArbiter.Release(payload.What.MapEventId);
                        network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                        return;
                    }
                }

                if (isNewMissionClaim)
                {
                    // Repeating MakeReadyForMission would replace the troop seeds already in the reserve ledger.
                    operation = "make map event sides mission-ready";
                    // Native hideout priorities read MainParty, which is absent on a dedicated server.
                    using var context = hideoutRaid == null ? null : new BarterPlayerContext(hideoutPlayerHero, attackerMobileParty);
                    reserveBuilder.PrepareMissionReserves(mapEvent, attackerMobileParty);
                    missionInitiators.TryRemove(payload.What.MapEventId, out _);
                }

                string initiatingPartyId;
                if (hideoutRaid != null)
                    initiatingPartyId = hideoutRaid.InitiatingPartyId;
                else if (!missionInitiators.TryGetValue(payload.What.MapEventId, out initiatingPartyId))
                    initiatingPartyId = payload.What.AttackerPartyId;

                IMessage missionStartMessage;
                if (hideoutRaid != null)
                {
                    var initializer = GetOrCreateMissionInitializerSnapshot(payload.What.MapEventId,
                        () => CreateHideoutMissionInitializer(mapEvent, attackerMobileParty, hideoutRaid));
                    missionStartMessage = new NetworkStartAttackMission(payload.What.MapEventId, initializer,
                        initiatingPartyId, woundedEntryPartyId: initiatingPartyId,
                        isHideout: true, isDirectAssault: hideoutRaid.IsDirectAssault);
                }
                // Vanilla flips Siege and SiegeOutside as defenders outside the walls join or leave, so a late
                // joiner gets the mission kind the battle opened with instead of re-reading the live type.
                else if (openMission != null ||
                         (!mapEventMissionInitializers.ContainsKey(payload.What.MapEventId) &&
                          (mapEvent.IsSiegeAssault || mapEvent.IsSiegeAmbush)))
                {
                    operation = "build siege mission snapshot";
                    // A new claim means no mission is open, so re-read the engine and wall damage the last one wrote
                    // back, keeping the siege kind it opened with.
                    if (isNewMissionClaim || openingKeep || openMission == null)
                    {
                        openMission = BuildSiegeMissionSnapshot(payload.What.MapEventId, mapEvent, payload.What.AttackerPartyId);
                        siegeMissionSnapshots[payload.What.MapEventId] = openMission;
                    }
                    missionStartMessage = openMission;
                    if (isLateJoin)
                        missionStartMessage = openMission with { WoundedEntryPartyId = payload.What.AttackerPartyId, IsLateJoin = true };
                }
                else
                {
                    operation = "build attack mission snapshot";
                    MissionInitializerRecord missionInitializer = GetOrCreateMissionInitializerSnapshot(
                        payload.What.MapEventId,
                        () => missionInitializerResolver.Create(
                            mapEvent,
                            RollTerrainSeed(),
                            GetAtmosphereOnCampaign(mapEvent)));
                    missionStartMessage = new NetworkStartAttackMission(
                        payload.What.MapEventId, missionInitializer,
                        initiatingPartyId, woundedEntryPartyId: payload.What.AttackerPartyId);
                }

                operation = "snapshot mission participants";
                var participants = GetMissionParticipants(payload.What.MapEventId, mapEvent, controllerId);

                if (!isLateJoin && missionStartMessage is NetworkStartSiegeMission)
                    siegeDeployment.RecordStart(payload.What.MapEventId, mapEvent,
                        participants.Select(p => (p.ControllerId, p.Member)));

                operation = "reserve mission participants";
                ReserveMissionParticipants(payload.What.MapEventId, participants);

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
                SendMissionStart(participants, missionStartMessage);

                // Claim the event for the mission mode on every client, so one still sitting at the encounter menu
                // greys out the auto-resolve option — a map event is fought as a live mission XOR an auto-resolve,
                // never both (see BattleModeEncounterOptionsPatch / BattleModeRegistry).
                operation = "send battle mode";
                network.SendAll(new NetworkBattleModeSet(payload.What.MapEventId, (int)BattleStartMode.Mission));
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to {Operation} for {Message}", operation, nameof(NetworkBattleStartRequest));
                if (!startAccepted)
                {
                    if (isNewMissionClaim)
                        ServerBattleModeArbiter.Release(payload.What.MapEventId);

                    network.Send(requester, new NetworkBattleStartReply(payload.What.RequestId, false));
                }
            }
        }, context: nameof(Handle_NetworkBattleStartRequest));
    }

    private void ResendSiegeStart(NetPeer requester, NetworkBattleStartRequest request, MapEvent mapEvent,
        NetworkStartSiegeMission openMission, string controllerId, bool entered, ref bool startAccepted)
    {
        if (entered)
        {
            Logger.Debug("Ignoring duplicate siege start for {Controller} already in {MapEventId}", controllerId, request.MapEventId);
            network.Send(requester, new NetworkBattleStartReply(request.RequestId, true));
            return;
        }

        // A client still on the walls scoreboard drops the first keep start. Refresh only
        // its membership and reservation, without preparing either side's troops again.
        var retry = GetMissionParticipants(request.MapEventId, mapEvent, controllerId)
            .Where(p => p.Peer == requester).ToList();
        if (retry.Count != 1)
        {
            Logger.Warning("Cannot resend siege start for {MapEventId}: missing participant {Controller}", request.MapEventId, controllerId);
            network.Send(requester, new NetworkBattleStartReply(request.RequestId, false));
            return;
        }

        Logger.Information("Resending siege start for {MapEventId} to {Controller} awaiting entry. Keep={Keep}",
            request.MapEventId, controllerId, openMission.IsLordsHall);
        ReserveMissionParticipants(request.MapEventId, retry);
        network.Send(requester, new NetworkBattleStartReply(request.RequestId, true));
        startAccepted = true;
        SendMissionStart(retry, openMission);
    }

    private bool TryGetRequestingParticipant(
        NetPeer requester,
        NetworkBattleStartRequest request,
        MapEvent mapEvent,
        out MobileParty party,
        out string controllerId)
    {
        party = null;
        controllerId = null;
        if (requester == null ||
            !playerManager.TryGetPlayer(requester, out var player) ||
            !string.Equals(player.MobilePartyId, request.AttackerPartyId, StringComparison.Ordinal) ||
            !objectManager.TryGetObject(player.MobilePartyId, out party))
        {
            return false;
        }

        controllerId = player.ControllerId;
        return mapEvent.FindMapEventParty(party.Party) != null;
    }

    // The connected players in the map event that open the mission; a kept naval host waits for the conclusion instead,
    // and a ship-less player in a naval battle is left out.
    private IReadOnlyList<MissionParticipant> GetMissionParticipants(
        string mapEventId, MapEvent mapEvent, string requestingControllerId)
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

            // Retreat leaves the party in the map event so it can choose to fight again.
            if (player.ControllerId != requestingControllerId && retreatedPartyTracker.RequiresExplicitEntry(mapEvent, party.Party))
                continue;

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
                mapEventParty,
                peer,
                sideId,
                mapEventPartyId,
                partyId));
        }

        return participants;
    }

    private void ReserveMissionParticipants(string mapEventId, IReadOnlyList<MissionParticipant> participants)
    {
        foreach (var participant in participants)
        {
            messageBroker.Publish(participant.Peer,
                new BattleJoinAccepted(mapEventId, participant.ControllerId, Guid.NewGuid()));
        }
    }

    private void SendMissionStart(IReadOnlyList<MissionParticipant> participants, IMessage message)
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
            if (message is NetworkStartSiegeMission siege)
                siegeDeployment.RecordStartSent(siege.MapEventId, participant.ControllerId);
            network.Send(participant.Peer, message);
        }
    }

    private sealed class MissionParticipant
    {
        public string ControllerId { get; }
        public NetPeer Peer { get; }
        public MapEventParty Member { get; }
        public string MapEventSideId { get; }
        public string MapEventPartyId { get; }
        public string PartyId { get; }

        public MissionParticipant(
            string controllerId,
            MapEventParty member,
            NetPeer peer,
            string mapEventSideId,
            string mapEventPartyId,
            string partyId)
        {
            ControllerId = controllerId;
            Member = member;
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

    private void Handle_NetworkStartAttackMission(MessagePayload<NetworkStartAttackMission> payload)
    {
        // Opening a mission pushes a screen, and ScreenManager only tolerates screen
        // changes from the main thread; doing it from the network thread races its
        // layer lists and crashes the game.
        var message = payload.What;
        long sequence = Interlocked.Increment(ref attackMissionStartSequence);
        Logger.Information(
            "[BattleMissionLifecycle] Received attack mission start: sequence={Sequence} mapEvent={MapEventId} initiatingParty={InitiatingPartyId}",
            sequence,
            message.MapEventId,
            message.InitiatingPartyId);
        GameThread.RunSafe(
            () => ShowLoadingScreenAndQueueAttackMission(message, sequence),
            context: nameof(Handle_NetworkStartAttackMission));
    }

    private void ShowLoadingScreenAndQueueAttackMission(NetworkStartAttackMission message, long sequence)
    {
        if (!TryGetValidBattle(nameof(NetworkStartAttackMission), message.MapEventId, out _))
        {
            LogAttackMissionLifecycle("rejected before queue", sequence, message.MapEventId);
            return;
        }

        LoadingWindow.EnableGlobalLoadingWindow();
        LogAttackMissionLifecycle("queued", sequence, message.MapEventId);

        // MissionState enables the loading window only after building every mission behavior.
        // Defer that work one frame so the window is rendered before setup can stall the map.
        GameThread.EnqueueSafe(() =>
        {
            LogAttackMissionLifecycle("executing queued open", sequence, message.MapEventId);
            OpenAttackMission(message.MapEventId, message.MissionInitializer,
                message.WoundedEntryPartyId, sequence, message.IsHideout, message.IsDirectAssault);

            if (MissionState.Current == null)
                LoadingWindow.DisableGlobalLoadingWindow();
        }, context: nameof(Handle_NetworkStartAttackMission));
    }

    /// <summary>[Server] Snapshot the mission-defining siege inputs for one map event.</summary>
    private NetworkStartSiegeMission BuildSiegeMissionSnapshot(string mapEventId, MapEvent mapEvent, string woundedEntryPartyId)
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
            settlementId, woundedEntryPartyId, isSallyOut: mapEvent.IsSiegeAmbush, isLordsHall: mapEvent.IsSiegeKeepStage());
    }

    private void Handle_NetworkStartSiegeMission(MessagePayload<NetworkStartSiegeMission> payload)
    {
        var message = payload.What;
        var retryDeadline = DateTime.UtcNow.AddSeconds(SiegeMissionOpenRetrySeconds);
        GameThread.RunSafe(() => OpenSiegeMission(message, retryDeadline),
            context: nameof(Handle_NetworkStartSiegeMission));
    }

    private void OpenSiegeMission(NetworkStartSiegeMission payload, DateTime retryDeadline)
    {
        bool spawnGateEngaged = false;
        try
        {
            if (!TryGetValidBattle(nameof(NetworkStartSiegeMission), payload.MapEventId, out var battle))
                return;

            objectManager.TryGetId(MobileParty.MainParty, out var localPartyId);
            if (!ShouldOpenBattleMission(Hero.MainHero?.IsWounded == true, localPartyId,
                    payload.WoundedEntryPartyId))
            {
                Logger.Information("Not opening {Message}: the local party is not the wounded-entry party", nameof(NetworkStartSiegeMission));
                return;
            }

            var settlementResolution = ResolveMissionSettlement(battle, payload.SettlementId, out var settlement);
            if (settlementResolution == MissionSettlementResolution.Retry)
            {
                if (DateTime.UtcNow >= retryDeadline)
                {
                    Logger.Error("Timed out waiting for settlement {SettlementId} for siege map event {MapEventId}",
                        payload.SettlementId, payload.MapEventId);
                    return;
                }

                GameThread.EnqueueSafe(() => OpenSiegeMission(payload, retryDeadline),
                    context: nameof(Handle_NetworkStartSiegeMission));
                return;
            }
            if (settlementResolution == MissionSettlementResolution.Rejected)
                return;

            InitializePlayerEncounter(battle);

            // The scene is the fixed settlement scene keyed by wall level — no terrain seed on the siege
            // path. Mirrors vanilla CreateSandBoxMissionInitializerRecord; atmosphere is client-local,
            // same tolerance as the field path. The keep loads the lord's hall the way vanilla's hall menu does.
            string locationId = "center";
            string sceneLevels = Campaign.Current.Models.LocationModel.GetUpgradeLevelTag(payload.WallLevel) + " siege";
            if (payload.IsLordsHall)
            {
                locationId = Extensions.MapEventExtensions.LordsHallLocationId;
                sceneLevels = "siege";
            }

            string sceneName = settlement.LocationComplex.GetLocationWithId(locationId).GetSceneName(payload.WallLevel);
            var rec = new MissionInitializerRecord(sceneName)
            {
                SceneLevels = sceneLevels,
                DamageToFriendsMultiplier = Campaign.Current.Models.DifficultyModel.GetPlayerTroopsReceivedDamageMultiplier(),
                DamageFromPlayerToFriendsMultiplier = Campaign.Current.Models.DifficultyModel.GetPlayerTroopsReceivedDamageMultiplier(),
                PlayingInCampaignMode = true,
                AtmosphereOnCampaign = Campaign.Current.Models.MapWeatherModel.GetAtmosphereModel(MobileParty.MainParty.Position),
                TerrainType = (int)Campaign.Current.MapSceneWrapper.GetFaceTerrainType(MobileParty.MainParty.CurrentNavigationFace),
                DecalAtlasGroup = 3,
            };

            if (BattleSpawnConfig.Enabled)
            {
                BattleSpawnGate.BeginBattle(payload.MapEventId);
                spawnGateEngaged = true;
                Logger.Information("[BattleSync] Engaged spawn gate in OpenSiegeMission: mapEvent={MapEventId}", payload.MapEventId);
            }

            // No native fallback: SandBoxMissions.OpenSiegeMissionWithDeployment would size to whole-side
            // counts and never attach the coop behaviors, so a missing launcher is a hard error.
            if (ContainerProvider.TryResolve(out ICoopSiegeBattleLauncher siegeLauncher))
            {
                Mission mission;
                if (payload.IsLordsHall)
                {
                    mission = siegeLauncher.OpenCoopLordsHallBattle(rec);
                }
                else
                {
                    var attackerWeapons = SiegeEngineStateConverter.ToMissionWeapons(payload.AttackerEngines);
                    var defenderWeapons = SiegeEngineStateConverter.ToMissionWeapons(payload.DefenderEngines);
                    mission = siegeLauncher.OpenCoopSiegeBattle(rec, payload.WallHitPointRatios,
                        attackerWeapons, defenderWeapons, payload.IsSallyOut, payload.IsLateJoin);
                }
                if (mission != null)
                    spawnGateEngaged = false; // the attached mission lifecycle owns EndBattle from here
                else
                    Logger.Error("[BattleSync] Coop siege launcher returned no mission");
            }
            else
            {
                Logger.Error("[BattleSync] ICoopSiegeBattleLauncher unavailable; cannot open the siege mission");
            }
        }
        catch (Exception e)
        {
            // GameThread runs queued actions unguarded, so a throw from here
            // would escape into the game's main tick and crash it.
            Logger.Error(e, "Failed to open the siege mission for {Message}", nameof(NetworkStartSiegeMission));
        }
        finally
        {
            UnwindSpawnGateAfterFailedOpen(spawnGateEngaged);
        }
    }

    private MissionSettlementResolution ResolveMissionSettlement(
        MapEvent battle,
        string settlementId,
        out Settlement settlement)
    {
        settlement = battle.MapEventSettlement;
        if (settlement != null)
        {
            if (string.IsNullOrEmpty(settlementId))
                return MissionSettlementResolution.Resolved;

            if (!objectManager.TryGetId(settlement, out var currentSettlementId) ||
                !string.Equals(currentSettlementId, settlementId, StringComparison.Ordinal))
            {
                Logger.Error("Received {Message} for settlement {SettlementId}, but the map event is bound to a different settlement",
                    nameof(NetworkStartSiegeMission), settlementId);
                return MissionSettlementResolution.Rejected;
            }

            return MissionSettlementResolution.Resolved;
        }

        if (string.IsNullOrEmpty(settlementId))
        {
            Logger.Error("Received {Message} without a settlement id while the battle settlement is missing",
                nameof(NetworkStartSiegeMission));
            return MissionSettlementResolution.Rejected;
        }

        if (!objectManager.TryGetObject(settlementId, out settlement))
            return MissionSettlementResolution.Retry;

        using (new AllowedThread())
            battle.Component.MapEventSettlement = settlement;
        return MissionSettlementResolution.Resolved;
    }

    private enum MissionSettlementResolution
    {
        Resolved,
        Retry,
        Rejected,
    }

    /// <summary>[Client] Re-validates everything a mission open depends on: the battle can end (or
    /// another mission can open) between the server round-trip and the queued open running. The
    /// MissionState check covers a second start queued in the same frame.</summary>
    private bool TryGetValidBattle(string messageName, string expectedMapEventId, out MapEvent battle)
    {
        battle = null;
        if (Campaign.Current == null)
        {
            Logger.Warning("Received {Message} but the campaign was not loaded, not opening the mission", messageName);
            return false;
        }

        battle = MobileParty.MainParty?.MapEvent;
        if (battle == null)
        {
            Logger.Warning("Received {Message} but the main party is no longer in a map event, not opening the mission", messageName);
            return false;
        }

        if (!MatchesMapEventId(objectManager, battle, expectedMapEventId))
        {
            Logger.Warning("Received {Message} for map event {MapEventId}, but the local player is not in that battle; not opening the mission", messageName, expectedMapEventId);
            return false;
        }

        if (battle.FindMapEventParty(PartyBase.MainParty) == null)
        {
            Logger.Warning("Received {Message} for map event {MapEventId}, but the main party has no authoritative side membership; not opening the mission",
                messageName, expectedMapEventId);
            return false;
        }

        if (MissionState.Current != null)
        {
            Logger.Warning("Received {Message} but a mission is already open, not opening the mission", messageName);
            return false;
        }

        return true;
    }

    internal static bool MatchesMapEventId(IObjectManager objectManager, MapEvent battle, string expectedMapEventId)
    {
        return objectManager != null
            && battle != null
            && objectManager.TryGetId(battle, out var actualMapEventId)
            && string.Equals(actualMapEventId, expectedMapEventId, StringComparison.Ordinal);
    }

    private void OpenAttackMission(string mapEventId, MissionInitializerRecord missionInitializer,
        string woundedEntryPartyId, long sequence, bool isHideout = false, bool isDirectAssault = false)
    {
        bool spawnGateEngaged = false;
        try
        {
            if (!TryGetValidBattle(nameof(NetworkStartAttackMission), mapEventId, out var battle))
            {
                LogAttackMissionLifecycle("rejected at open", sequence, mapEventId);
                return;
            }

            ICoopNavalBattleLauncher navalLauncher = null;
            if (battle.IsNavalMapEvent && !ContainerProvider.TryResolve(out navalLauncher))
            {
                Logger.Error("[BattleSync] ICoopNavalBattleLauncher unavailable (NavalDLC or the coop naval code missing); cannot open naval map event {MapEventId}", mapEventId);
                LogAttackMissionLifecycle("naval launcher unavailable", sequence, mapEventId);
                return;
            }

            objectManager.TryGetId(MobileParty.MainParty, out var localPartyId);
            if (!ShouldOpenBattleMission(Hero.MainHero?.IsWounded == true, localPartyId, woundedEntryPartyId))
            {
                Logger.Information("Not opening {Message}: the local party is not the wounded-entry party", nameof(NetworkStartAttackMission));
                LogAttackMissionLifecycle("rejected wounded non-requester", sequence, mapEventId);
                return;
            }

            LogAttackMissionLifecycle("opening", sequence, mapEventId);
            InitializePlayerEncounter(battle);

            // Engage the spawn gate BEFORE OpenBattleMission builds the mission — the deployment controller
            // spawns the initial wave during mission setup (inside OpenBattleMission), earlier than the
            // CoopBattleController attach. The gate only marks "a coop battle is active" for the spawn patches;
            // who fields which troops is decided by the server-fed reserves (CoopTroopSupplier).
            if (BattleSpawnConfig.Enabled)
            {
                BattleSpawnGate.BeginBattle(mapEventId);
                spawnGateEngaged = true;
                Logger.Information("[BattleSync] Engaged spawn gate in OpenAttackMission: mapEvent={MapEventId}", mapEventId);
            }

            // Coop opens a custom battle mission (per-client troop suppliers) instead of the native one; the
            // launcher lives in Missions and is resolved from the container. There is deliberately no native
            // fallback: the same unavailable container would prevent BattleMissionEntryPatch from attaching the
            // lifecycle that owns EndBattle, while the already-engaged spawn patches could corrupt native setup.
            Mission mission;
            if (isHideout)
            {
                if (battle.EventType != MapEvent.BattleTypes.Hideout ||
                    battle.IsFinalized || battle.BattleState != BattleState.None ||
                    !ContainerProvider.TryResolve(out ICoopHideoutMissionLauncher hideoutLauncher))
                    return;
                mission = hideoutLauncher.OpenCoopHideoutMission(missionInitializer, isDirectAssault);
                if (mission != null)
                {
                    spawnGateEngaged = false;
                    MissionStateFinalizeDiagnosticsPatch.RecordCorrelation(mission, sequence, mapEventId);
                }
                return;
            }

            if (navalLauncher != null)
            {
                mission = navalLauncher.OpenCoopNavalBattle(missionInitializer);
            }
            else if (ContainerProvider.TryResolve(out ICoopFieldBattleLauncher battleLauncher))
            {
                mission = battleLauncher.OpenCoopFieldBattle(missionInitializer);
            }
            else
            {
                Logger.Error("[BattleSync] ICoopFieldBattleLauncher unavailable; cannot safely open the field battle mission");
                LogAttackMissionLifecycle("launcher unavailable", sequence, mapEventId);
                return;
            }

            if (mission != null)
            {
                spawnGateEngaged = false; // the attached mission lifecycle owns EndBattle from here
                MissionStateFinalizeDiagnosticsPatch.RecordCorrelation(mission, sequence, mapEventId);
                Logger.Information(
                    "[BattleMissionLifecycle] Attack mission opened: sequence={Sequence} mapEvent={MapEventId} naval={IsNaval} scene={Scene} missionStatePresent={MissionStatePresent} missionPresent={MissionPresent}",
                    sequence,
                    mapEventId,
                    battle.IsNavalMapEvent,
                    mission.SceneName,
                    MissionState.Current != null,
                    Mission.Current != null);
            }
            else
            {
                Logger.Error("[BattleSync] Coop battle launcher returned no mission");
                LogAttackMissionLifecycle("launcher returned no mission", sequence, mapEventId);
            }
        }
        catch (Exception e)
        {
            // GameThread runs queued actions unguarded, so a throw from here
            // would escape into the game's main tick and crash it.
            Logger.Error(e,
                "[BattleMissionLifecycle] Failed to open attack mission: sequence={Sequence} mapEvent={MapEventId} message={Message}",
                sequence,
                mapEventId,
                nameof(NetworkStartAttackMission));
        }
        finally
        {
            UnwindSpawnGateAfterFailedOpen(spawnGateEngaged);
        }
    }

    private void LogAttackMissionLifecycle(string stage, long sequence, string mapEventId)
    {
        Logger.Information(
            "[BattleMissionLifecycle] Attack mission {Stage}: sequence={Sequence} mapEvent={MapEventId} missionStatePresent={MissionStatePresent} missionPresent={MissionPresent}",
            stage,
            sequence,
            mapEventId,
            MissionState.Current != null,
            Mission.Current != null);
    }

    internal static void InitializePlayerEncounter(MapEvent battle)
    {
        if (PlayerEncounter.Battle == battle)
            return;

        PlayerEncounter.Start();
        var encounter = PlayerEncounter.Current;
        var playerSide = battle.PlayerSide;
        var opponentSide = playerSide.GetOppositeSide();
        var opponentParty = playerSide == BattleSideEnum.Attacker
            ? battle.DefenderSide.LeaderParty
            : battle.AttackerSide.LeaderParty;

        // The server already assigned map-event membership; restore this client's joined-battle context.
        encounter._attackerParty = playerSide == BattleSideEnum.Attacker ? PartyBase.MainParty : opponentParty;
        encounter._defenderParty = playerSide == BattleSideEnum.Defender ? PartyBase.MainParty : opponentParty;
        encounter._encounteredParty = opponentParty;
        encounter._mapEvent = battle;
        encounter.PlayerSide = playerSide;
        encounter.OpponentSide = opponentSide;
        encounter.EncounterSettlementAux = battle.MapEventSettlement;
        encounter.PlayerPartyInitialStrength = PartyBase.MainParty.CalculateCurrentStrength();
        encounter.IsJoinedBattle = true;
    }

    internal static void UnwindSpawnGateAfterFailedOpen(bool spawnGateEngaged)
    {
        if (spawnGateEngaged) BattleSpawnGate.EndBattle();
    }

    // A naval battle opens only where NavalDLC is enabled and the coop naval code shipped (ModInformation.IsNavalEnabled).
    internal static bool IsNavalBattleAdmitted(bool isNavalMapEvent, bool navalEnabled)
    {
        return !isNavalMapEvent || navalEnabled;
    }

    internal static bool ShouldOpenBattleMission(bool isPlayerWounded, string localPartyId, string woundedEntryPartyId)
    {
        return !isPlayerWounded ||
               (localPartyId != null && string.Equals(localPartyId, woundedEntryPartyId, StringComparison.Ordinal));
    }
}
