using Common;
using Common.Logging;
using Common.Network;
using Common.Util;
using Coop.Api.Messaging;
using GameInterface.Services.Hideouts;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Threading;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>
/// [Client] Opens the coop mission of the battle this player is in when the server sends its start
/// (<see cref="NetworkStartAttackMission"/>, <see cref="NetworkStartSiegeMission"/>). <see cref="BattleMissionStartHandler"/>
/// is the server half. The server counts the player as loading from the start until they enter the mission, so every
/// start that opens none is answered with <see cref="NetworkBattleOpenRefused"/>.
/// </summary>
internal class BattleMissionOpenHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleMissionOpenHandler>();

    private const int SiegeMissionOpenRetrySeconds = 30;

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private static long attackMissionStartSequence;

    public BattleMissionOpenHandler(IMessageBroker messageBroker, IObjectManager objectManager, INetwork network)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;

        messageBroker.Subscribe<NetworkStartAttackMission>(Handle_NetworkStartAttackMission);
        messageBroker.Subscribe<NetworkStartSiegeMission>(Handle_NetworkStartSiegeMission);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkStartAttackMission>(Handle_NetworkStartAttackMission);
        messageBroker.Unsubscribe<NetworkStartSiegeMission>(Handle_NetworkStartSiegeMission);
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
            AnswerUnopenedStart(message.MapEventId, message.ReservationId);
            return;
        }

        LoadingWindow.EnableGlobalLoadingWindow();
        LogAttackMissionLifecycle("queued", sequence, message.MapEventId);

        // MissionState enables the loading window only after building every mission behavior.
        // Defer that work one frame so the window is rendered before setup can stall the map.
        GameThread.EnqueueSafe(() =>
        {
            LogAttackMissionLifecycle("executing queued open", sequence, message.MapEventId);
            OpenAttackMission(message.MapEventId, message.ReservationId, message.MissionInitializer,
                message.WoundedEntryPartyId, sequence, message.IsHideout, message.IsDirectAssault);

            if (MissionState.Current == null)
                LoadingWindow.DisableGlobalLoadingWindow();
        }, context: nameof(Handle_NetworkStartAttackMission));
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
        // Stays false unless a mission opens or a retry is queued, so every other way out answers the start.
        bool openedOrRetrying = false;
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
                openedOrRetrying = true;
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
                        attackerWeapons, defenderWeapons, payload.IsSallyOut);
                }
                openedOrRetrying = mission != null;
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
            if (!openedOrRetrying)
                AnswerUnopenedStart(payload.MapEventId, payload.ReservationId);
        }
    }

    private void AnswerUnopenedStart(string mapEventId, Guid reservationId) =>
        network.SendAll(new NetworkBattleOpenRefused(mapEventId, reservationId));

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

    private void OpenAttackMission(string mapEventId, Guid reservationId, MissionInitializerRecord missionInitializer,
        string woundedEntryPartyId, long sequence, bool isHideout = false, bool isDirectAssault = false)
    {
        bool spawnGateEngaged = false;
        bool opened = false;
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
                opened = mission != null;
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

            opened = mission != null;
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
            if (!opened)
                AnswerUnopenedStart(mapEventId, reservationId);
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

    internal static bool ShouldOpenBattleMission(bool isPlayerWounded, string localPartyId, string woundedEntryPartyId)
    {
        return !isPlayerWounded ||
               (localPartyId != null && string.Equals(localPartyId, woundedEntryPartyId, StringComparison.Ordinal));
    }
}
