using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.Hideouts.Handlers;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players.Data;
using Serilog;
using System;
using System.Collections.Concurrent;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] Builds the message that opens a battle's mission, and keeps what it is made of, so a player who enters
/// later loads the same scene.</summary>
internal interface IBattleMissionStartBuilder
{
    /// <summary>Creates the hideout, siege or attack start for an accepted request.</summary>
    IMessage Create(BattleMissionStartRequest request, bool isNewMissionClaim);

    /// <summary>Lets later attack starts name the same initiator, until a new mission is claimed. Call it once
    /// <paramref name="missionStart"/> goes out to a player.</summary>
    void KeepInitiator(IMessage missionStart);

    /// <summary>Drops everything that is kept for a battle that ended.</summary>
    void Forget(string mapEventId);
}

/// <summary>A mission start request that passed the server's checks. The hideout values are null in every other
/// battle.</summary>
internal sealed record BattleMissionStartRequest(
    string MapEventId,
    MapEvent MapEvent,
    Player Player,
    MobileParty Party,
    HideoutRaidState HideoutRaid,
    Hero HideoutHero,
    bool IsLordsHall);

/// <inheritdoc cref="IBattleMissionStartBuilder"/>
internal class BattleMissionStartBuilder : IBattleMissionStartBuilder
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleMissionStartBuilder>();

    // Exclusive upper bound for the terrain seed, preserving the range of the original
    // client-side MBRandom.RandomInt(10000) roll this replaces.
    private const int MaxTerrainSeed = 10000;

    private readonly IObjectManager objectManager;
    private readonly IBattleMissionInitializerResolver missionInitializerResolver;

    // The complete mission initializer chosen once per map event and reused for late entrants.
    private readonly ConcurrentDictionary<string, MissionInitializerRecord> mapEventMissionInitializers =
        new ConcurrentDictionary<string, MissionInitializerRecord>();
    private readonly Random terrainSeedRandom = new Random();

    // The siege mission inputs, rebuilt on each new mission claim and shared by everyone who enters under
    // that claim so they load the same scene.
    private readonly ConcurrentDictionary<string, NetworkStartSiegeMission> siegeMissionSnapshots = new ConcurrentDictionary<string, NetworkStartSiegeMission>();

    // The initiator of the first attack start sent to participants, cleared on a new claim.
    private readonly ConcurrentDictionary<string, string> missionInitiators = new ConcurrentDictionary<string, string>();

    public BattleMissionStartBuilder(IObjectManager objectManager, IBattleMissionInitializerResolver missionInitializerResolver)
    {
        this.objectManager = objectManager;
        this.missionInitializerResolver = missionInitializerResolver;
    }

    public IMessage Create(BattleMissionStartRequest request, bool isNewMissionClaim)
    {
        if (isNewMissionClaim)
            missionInitiators.TryRemove(request.MapEventId, out _);

        if (request.HideoutRaid != null)
            return CreateHideoutStart(request, request.HideoutRaid.InitiatingPartyId);
        if (StartsSiegeMission(request.MapEventId, request.MapEvent))
            return CreateSiegeStart(request, isNewMissionClaim);

        return CreateAttackStart(request,
            missionInitiators.TryGetValue(request.MapEventId, out var initiatingPartyId) ? initiatingPartyId : request.Player.MobilePartyId);
    }

    public void KeepInitiator(IMessage missionStart)
    {
        if (missionStart is NetworkStartAttackMission attackStart)
            missionInitiators.TryAdd(attackStart.MapEventId, attackStart.InitiatingPartyId);
    }

    public void Forget(string mapEventId)
    {
        mapEventMissionInitializers.TryRemove(mapEventId, out _);
        siegeMissionSnapshots.TryRemove(mapEventId, out _);
        missionInitiators.TryRemove(mapEventId, out _);
    }

    private NetworkStartAttackMission CreateHideoutStart(BattleMissionStartRequest request, string initiatingPartyId)
    {
        var initializer = GetOrCreateMissionInitializerSnapshot(request.MapEventId,
            () => CreateHideoutMissionInitializer(request.MapEvent, request.Party, request.HideoutRaid));
        return new NetworkStartAttackMission(request.MapEventId, initializer,
            initiatingPartyId, woundedEntryPartyId: initiatingPartyId,
            isHideout: true, isDirectAssault: request.HideoutRaid.IsDirectAssault);
    }

    // Vanilla flips Siege and SiegeOutside as defenders outside the walls join or leave, so a late
    // joiner gets the mission kind the battle opened with instead of re-reading the live type.
    private bool StartsSiegeMission(string mapEventId, MapEvent mapEvent) =>
        siegeMissionSnapshots.ContainsKey(mapEventId) ||
        (!mapEventMissionInitializers.ContainsKey(mapEventId) && (mapEvent.IsSiegeAssault || mapEvent.IsSiegeAmbush));

    private NetworkStartSiegeMission CreateSiegeStart(BattleMissionStartRequest request, bool isNewMissionClaim)
    {
        // A new claim means nobody is in the mission or loads into it, so re-read the engine and wall damage the
        // last one wrote back, keeping the siege kind it opened with.
        if (isNewMissionClaim || !siegeMissionSnapshots.TryGetValue(request.MapEventId, out var snapshot))
        {
            snapshot = BuildSiegeMissionSnapshot(request.MapEventId, request.MapEvent);
            siegeMissionSnapshots[request.MapEventId] = snapshot;
        }
        // Wounded non-initiators were removed before; the client-side eligibility check remains a fallback.
        return snapshot with { WoundedEntryPartyId = request.Player.MobilePartyId, IsLordsHall = request.IsLordsHall };
    }

    private NetworkStartAttackMission CreateAttackStart(BattleMissionStartRequest request, string initiatingPartyId)
    {
        MissionInitializerRecord missionInitializer = GetOrCreateMissionInitializerSnapshot(
            request.MapEventId,
            () => missionInitializerResolver.Create(
                request.MapEvent,
                RollTerrainSeed(),
                GetAtmosphereOnCampaign(request.MapEvent)));
        return new NetworkStartAttackMission(
            request.MapEventId, missionInitializer,
            initiatingPartyId, woundedEntryPartyId: request.Player.MobilePartyId);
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

    private static MissionInitializerRecord CreateHideoutMissionInitializer(MapEvent mapEvent,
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
}
