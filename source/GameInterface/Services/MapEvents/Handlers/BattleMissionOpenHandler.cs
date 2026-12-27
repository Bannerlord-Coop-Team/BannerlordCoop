using Common;
using Common.Logging;
using Common.Network;
using Common.Util;
using Coop.Api.Messaging;
using GameInterface.Services.Hideouts;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Interfaces;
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
/// [Client] Opens the coop mission of this player's battle when <see cref="BattleMissionStartHandler"/> sends its start.
/// The server counts the player as loading until they enter it, so a start that opens no mission is answered with
/// <see cref="NetworkBattleOpenRefused"/>.
/// </summary>
internal class BattleMissionOpenHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleMissionOpenHandler>();

    private const int SiegeMissionOpenRetrySeconds = 30;

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IPlayerEncounterInterface playerEncounterInterface;
    private readonly Func<ICoopFieldBattleLauncher> getFieldLauncher;
    private readonly Func<ICoopSiegeBattleLauncher> getSiegeLauncher;
    private readonly Func<ICoopNavalBattleLauncher> getNavalLauncher;
    private readonly Func<ICoopHideoutMissionLauncher> getHideoutLauncher;
    private readonly Func<DateTime> getUtcNow;
    private static long attackMissionStartSequence;

    // The launchers live in Missions, and the naval one only where NavalDLC is, so one that isn't there stays null.
    public BattleMissionOpenHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        IPlayerEncounterInterface playerEncounterInterface,
        Func<ICoopFieldBattleLauncher> getFieldLauncher = null,
        Func<ICoopSiegeBattleLauncher> getSiegeLauncher = null,
        Func<ICoopNavalBattleLauncher> getNavalLauncher = null,
        Func<ICoopHideoutMissionLauncher> getHideoutLauncher = null,
        Func<DateTime> getUtcNow = null)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.playerEncounterInterface = playerEncounterInterface;
        this.getFieldLauncher = getFieldLauncher;
        this.getSiegeLauncher = getSiegeLauncher;
        this.getNavalLauncher = getNavalLauncher;
        this.getHideoutLauncher = getHideoutLauncher;
        this.getUtcNow = getUtcNow ?? (() => DateTime.UtcNow);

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
            () => OpenOrRefuse(message.MapEventId, message.ReservationId, () => QueueAttackMission(message, sequence)),
            context: $"queue the attack mission of {message.MapEventId}");
    }

    private void Handle_NetworkStartSiegeMission(MessagePayload<NetworkStartSiegeMission> payload)
    {
        var message = payload.What;
        var retryDeadline = getUtcNow().AddSeconds(SiegeMissionOpenRetrySeconds);
        GameThread.RunSafe(() => OpenOrRefuseSiegeMission(message, retryDeadline),
            context: $"open the siege mission of {message.MapEventId}");
    }

    /// <summary>Runs one step of a start. Unless it opened the mission or queued the next step, which is what
    /// <paramref name="open"/> returns, the server hears that this start opens none.</summary>
    private void OpenOrRefuse(string mapEventId, Guid reservationId, Func<bool> open)
    {
        bool openedOrQueued = false;
        try
        {
            openedOrQueued = open();
        }
        finally
        {
            if (!openedOrQueued)
                network.SendAll(new NetworkBattleOpenRefused(mapEventId, reservationId));
        }
    }

    private bool QueueAttackMission(NetworkStartAttackMission message, long sequence)
    {
        if (!TryGetValidBattle(nameof(NetworkStartAttackMission), message.MapEventId, out _))
        {
            LogAttackMissionLifecycle("rejected before queue", sequence, message.MapEventId);
            return false;
        }

        LoadingWindow.EnableGlobalLoadingWindow();
        LogAttackMissionLifecycle("queued", sequence, message.MapEventId);

        // MissionState enables the loading window only after building every mission behavior.
        // Defer that work one frame so the window is rendered before setup can stall the map.
        GameThread.EnqueueSafe(() =>
        {
            LogAttackMissionLifecycle("executing queued open", sequence, message.MapEventId);
            try
            {
                OpenOrRefuse(message.MapEventId, message.ReservationId, () => OpenAttackMission(message, sequence));
            }
            finally
            {
                if (MissionState.Current == null)
                    LoadingWindow.DisableGlobalLoadingWindow();
            }
        }, context: $"open the attack mission of {message.MapEventId}");
        return true;
    }

    private bool OpenAttackMission(NetworkStartAttackMission message, long sequence)
    {
        if (!TryGetBattleToOpen(nameof(NetworkStartAttackMission), message.MapEventId, message.WoundedEntryPartyId, out var battle))
        {
            LogAttackMissionLifecycle("rejected at open", sequence, message.MapEventId);
            return false;
        }

        // Before the open, because that drops a win this player waits with, and the battle would look unfinished again.
        if (message.IsHideout &&
            (battle.EventType != MapEvent.BattleTypes.Hideout || battle.IsFinalized || battle.BattleState != BattleState.None))
        {
            Logger.Information("Not opening the hideout mission of {MapEventId}: the raid is over", message.MapEventId);
            return false;
        }

        var navalLauncher = battle.IsNavalMapEvent ? getNavalLauncher?.Invoke() : null;
        if (battle.IsNavalMapEvent && navalLauncher == null)
        {
            Logger.Error("[BattleSync] ICoopNavalBattleLauncher unavailable (NavalDLC or the coop naval code missing); cannot open naval map event {MapEventId}", message.MapEventId);
            return false;
        }

        LogAttackMissionLifecycle("opening", sequence, message.MapEventId);
        var mission = OpenMission(nameof(NetworkStartAttackMission), message.MapEventId, message.ReservationId, battle,
            () => LaunchAttackMission(message, navalLauncher));
        if (mission == null)
            return false;

        MissionStateFinalizeDiagnosticsPatch.RecordCorrelation(mission, sequence, message.MapEventId);
        Logger.Information(
            "[BattleMissionLifecycle] Attack mission opened: sequence={Sequence} mapEvent={MapEventId} naval={IsNaval} scene={Scene} missionStatePresent={MissionStatePresent} missionPresent={MissionPresent}",
            sequence,
            message.MapEventId,
            battle.IsNavalMapEvent,
            mission.SceneName,
            MissionState.Current != null,
            Mission.Current != null);
        return true;
    }

    // Coop opens a custom battle mission (per-client troop suppliers) instead of the native one. There is deliberately no
    // native fallback: BattleMissionEntryPatch couldn't attach the lifecycle that owns EndBattle, while the already-engaged
    // spawn patches could corrupt native setup.
    private Mission LaunchAttackMission(NetworkStartAttackMission message, ICoopNavalBattleLauncher navalLauncher)
    {
        if (message.IsHideout)
            return getHideoutLauncher?.Invoke()?.OpenCoopHideoutMission(message.MissionInitializer, message.IsDirectAssault);
        if (navalLauncher != null)
            return navalLauncher.OpenCoopNavalBattle(message.MissionInitializer);
        return getFieldLauncher?.Invoke()?.OpenCoopFieldBattle(message.MissionInitializer);
    }

    private void OpenOrRefuseSiegeMission(NetworkStartSiegeMission message, DateTime retryDeadline) =>
        OpenOrRefuse(message.MapEventId, message.ReservationId, () => OpenSiegeMission(message, retryDeadline));

    private bool OpenSiegeMission(NetworkStartSiegeMission message, DateTime retryDeadline)
    {
        if (!TryGetBattleToOpen(nameof(NetworkStartSiegeMission), message.MapEventId, message.WoundedEntryPartyId, out var battle))
            return false;

        switch (ResolveMissionSettlement(battle, message.SettlementId, out var settlement))
        {
            case MissionSettlementResolution.Rejected:
                return false;
            case MissionSettlementResolution.Retry:
                if (getUtcNow() >= retryDeadline)
                {
                    Logger.Error("Timed out waiting for settlement {SettlementId} for siege map event {MapEventId}",
                        message.SettlementId, message.MapEventId);
                    return false;
                }

                GameThread.EnqueueSafe(() => OpenOrRefuseSiegeMission(message, retryDeadline),
                    context: $"open the siege mission of {message.MapEventId}");
                return true;
        }

        if (battle.MapEventSettlement == null)
        {
            using (new AllowedThread())
                battle.Component.MapEventSettlement = settlement;
        }

        return OpenMission(nameof(NetworkStartSiegeMission), message.MapEventId, message.ReservationId, battle,
            () => LaunchSiegeMission(message, settlement)) != null;
    }

    // No native fallback: SandBoxMissions.OpenSiegeMissionWithDeployment would size to whole-side
    // counts and never attach the coop behaviors, so a missing launcher opens nothing.
    private Mission LaunchSiegeMission(NetworkStartSiegeMission message, Settlement settlement)
    {
        var launcher = getSiegeLauncher?.Invoke();
        if (launcher == null)
            return null;

        var initializer = CreateSiegeMissionInitializer(message, settlement);
        if (message.IsLordsHall)
            return launcher.OpenCoopLordsHallBattle(initializer);

        return launcher.OpenCoopSiegeBattle(initializer, message.WallHitPointRatios,
            SiegeEngineStateConverter.ToMissionWeapons(message.AttackerEngines),
            SiegeEngineStateConverter.ToMissionWeapons(message.DefenderEngines), message.IsSallyOut);
    }

    // The scene is the fixed settlement scene keyed by wall level — no terrain seed on the siege
    // path. Mirrors vanilla CreateSandBoxMissionInitializerRecord; atmosphere is client-local,
    // same tolerance as the field path. The keep loads the lord's hall the way vanilla's hall menu does.
    private static MissionInitializerRecord CreateSiegeMissionInitializer(NetworkStartSiegeMission message, Settlement settlement)
    {
        string locationId = "center";
        string sceneLevels = Campaign.Current.Models.LocationModel.GetUpgradeLevelTag(message.WallLevel) + " siege";
        if (message.IsLordsHall)
        {
            locationId = Extensions.MapEventExtensions.LordsHallLocationId;
            sceneLevels = "siege";
        }

        string sceneName = settlement.LocationComplex.GetLocationWithId(locationId).GetSceneName(message.WallLevel);
        return new MissionInitializerRecord(sceneName)
        {
            SceneLevels = sceneLevels,
            DamageToFriendsMultiplier = Campaign.Current.Models.DifficultyModel.GetPlayerTroopsReceivedDamageMultiplier(),
            DamageFromPlayerToFriendsMultiplier = Campaign.Current.Models.DifficultyModel.GetPlayerTroopsReceivedDamageMultiplier(),
            PlayingInCampaignMode = true,
            AtmosphereOnCampaign = Campaign.Current.Models.MapWeatherModel.GetAtmosphereModel(MobileParty.MainParty.Position),
            TerrainType = (int)Campaign.Current.MapSceneWrapper.GetFaceTerrainType(MobileParty.MainParty.CurrentNavigationFace),
            DecalAtlasGroup = 3,
        };
    }

    /// <summary>The part every battle kind shares: the player's encounter, a win they still wait with, the spawn gate and the
    /// launch. Null when the launch opened no mission.</summary>
    private Mission OpenMission(string messageName, string mapEventId, Guid reservationId, MapEvent battle, Func<Mission> launch)
    {
        playerEncounterInterface.InitializePlayerEncounter(battle);

        // From here on the new mission's result counts, not a win this player still waits with.
        var giveWinBack = PlayerEncounter.Current.DiscardWonResult();
        Mission mission = null;
        try
        {
            // Engaged before the launch, because the deployment controller spawns the first wave while the mission is built,
            // earlier than CoopBattleController is attached.
            if (BattleSpawnConfig.Enabled)
            {
                BattleSpawnGate.BeginBattle(mapEventId);
                Logger.Information("[BattleSync] Engaged spawn gate for {Message}: mapEvent={MapEventId}", messageName, mapEventId);
            }

            // The launch announces the entry, so what it names has to be known before.
            messageBroker.Publish(this, new BattleMissionOpening(reservationId));
            mission = launch();
            if (mission == null)
                Logger.Warning("[BattleSync] {Message} opened no mission for map event {MapEventId}: its launcher is missing or refused", messageName, mapEventId);
            return mission;
        }
        finally
        {
            // The lifecycle attached to an opened mission owns EndBattle from here.
            if (mission == null)
            {
                giveWinBack?.Invoke();
                UnwindSpawnGateAfterFailedOpen(BattleSpawnConfig.Enabled);
                messageBroker.Publish(this, new BattleMissionOpening(Guid.Empty));
            }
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

        return MissionSettlementResolution.Resolved;
    }

    private enum MissionSettlementResolution
    {
        Resolved,
        Retry,
        Rejected,
    }

    // A valid battle whose mission this player enters: a wounded one only enters the start they asked for.
    private bool TryGetBattleToOpen(string messageName, string mapEventId, string woundedEntryPartyId, out MapEvent battle)
    {
        if (!TryGetValidBattle(messageName, mapEventId, out battle))
            return false;

        objectManager.TryGetId(MobileParty.MainParty, out var localPartyId);
        if (ShouldOpenBattleMission(Hero.MainHero?.IsWounded == true, localPartyId, woundedEntryPartyId))
            return true;

        Logger.Information("Not opening {Message}: the local party is not the wounded-entry party", messageName);
        return false;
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
        return objectManager.TryGetId(battle, out var actualMapEventId)
            && string.Equals(actualMapEventId, expectedMapEventId, StringComparison.Ordinal);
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
