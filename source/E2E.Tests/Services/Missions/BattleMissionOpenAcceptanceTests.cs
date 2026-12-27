using Common.Network;
using Common.Util;
using Coop.Api.Messaging;
using Coop.Core.Server.Services.Instances.Handlers;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Tests.Utils;
using HarmonyLib;
using Missions.Messages;
using Missions.Services.Network;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Buildings;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// #2987 from the player's side: the server sends three players into a battle, and once nobody fights in it or loads into
/// it any more, "Send troops" works again at once. Everything runs through each instance's own handlers. Only the mission
/// launchers are stand-ins, because the engine can't open a mission here.
/// </summary>
public class BattleMissionOpenAcceptanceTests : MissionTestEnvironment
{
    private const int First = 0;
    private const int Enemy = 1;
    private const int Third = 2;
    private static readonly string[] Controllers = { "first", "enemy", "third" };

    public enum LauncherFault
    {
        ReturnsNoMission,
        Throws,
        Missing,
    }

    private readonly StandInLaunchers launchers = new();
    private readonly EnvironmentInstance[] clients;
    private readonly TestNetworkRouter router;

    // Each client is its own game, but the open mission is one static for the whole test process.
    private readonly MissionState?[] openMissions = new MissionState?[Controllers.Length];
    private readonly bool[] isWounded = new bool[Controllers.Length];
    private readonly bool[] hasNoLauncher = new bool[Controllers.Length];

    // The test base drops the clients' open handlers, and here they do the work.
    private readonly List<BattleMissionOpenHandler> openHandlers = new();

    private string mapEventId = null!;
    private string[] partyIds = null!;
    private string[] heroIds = null!;

    public BattleMissionOpenAcceptanceTests(ITestOutputHelper output) : base(output, Controllers.Length)
    {
        clients = Clients.ToArray();
        router = Server.Resolve<TestNetworkRouter>();
    }

    /// <summary>A player who came back wounded stands in the menu and doesn't open the start another player brings.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void WoundedPlayerInTheMenu_CanSendTroopsOnceTheOthersAreOut(bool isSiege)
    {
        SetupBattle(isSiege);
        AllFightInTheMission();
        Leave(Third);
        Leave(Enemy);
        Wound(Third);

        Attack(Enemy);
        ReceiveStart(First);
        ReceiveStart(Enemy);
        ReceiveStart(Third);
        Assert.NotNull(openMissions[Enemy]);
        Assert.Null(openMissions[Third]);
        Enter(Enemy);
        Assert.False(SendTroops(Third), "two players still fight in the mission");

        Leave(First);
        Leave(Enemy);
        Assert.True(SendTroops(Third), "nobody is in the mission or loads into it");
    }

    /// <summary>A player whose game can't open the mission is not loading into it.</summary>
    [Theory]
    [InlineData(false, LauncherFault.ReturnsNoMission)]
    [InlineData(false, LauncherFault.Throws)]
    [InlineData(false, LauncherFault.Missing)]
    [InlineData(true, LauncherFault.ReturnsNoMission)]
    [InlineData(true, LauncherFault.Throws)]
    [InlineData(true, LauncherFault.Missing)]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void PlayerWhoseMissionDoesNotOpen_CanSendTroopsOnceTheOthersAreOut(bool isSiege, LauncherFault fault)
    {
        SetupBattle(isSiege);
        hasNoLauncher[Third] = fault == LauncherFault.Missing;

        Attack(First);
        ReceiveStart(First);
        ReceiveStart(Enemy);
        bool launcherAsked = false;
        ReceiveStart(Third, _ =>
        {
            launcherAsked = true;
            return fault == LauncherFault.Throws ? throw new InvalidOperationException("no scene") : (Mission?)null;
        });
        Assert.Equal(fault != LauncherFault.Missing, launcherAsked);
        Assert.Null(openMissions[Third]);
        Assert.Single(clients[Third].NetworkSentMessages.GetMessages<NetworkBattleOpenRefused>());
        Assert.Equal(Guid.Empty, clients[Third].Resolve<IMissionContext>().StartReservationId);
        Enter(First);
        Enter(Enemy);
        Assert.False(SendTroops(Third), "two players still fight in the mission");

        Leave(First);
        Leave(Enemy);
        Assert.True(SendTroops(Third), "nobody is in the mission or loads into it");
    }

    /// <summary>The real field battle launcher opens no mission while this player's game knows nobody on one side.</summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void PlayerWhoseGameHasAnEmptySide_CanSendTroopsOnceTheOthersAreOut()
    {
        SetupBattle(isSiege: false);

        Attack(First);
        ReceiveStart(First);
        ReceiveStart(Enemy);
        ReceiveStartWithAnEmptySide(Third);
        Enter(First);
        Enter(Enemy);
        Assert.False(SendTroops(Third), "two players still fight in the mission");

        Leave(First);
        Leave(Enemy);
        Assert.True(SendTroops(Third), "nobody is in the mission or loads into it");
    }

    /// <summary>The normal start: a player who really loads keeps "Send troops" locked until they are in and out again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void PlayerWhoStillLoads_KeepsSendTroopsLockedUntilTheyAreOut(bool isSiege)
    {
        SetupBattle(isSiege);

        Attack(First);
        ReceiveStart(First);
        ReceiveStart(Enemy);
        ReceiveStart(Third);
        Assert.NotNull(openMissions[Third]);
        Enter(First);
        Enter(Enemy);
        Leave(First);
        Leave(Enemy);
        Assert.False(SendTroops(First), "the third player still loads into the mission");

        Enter(Third);
        Assert.False(SendTroops(First), "the third player fights in the mission");

        Leave(Third);
        Assert.True(SendTroops(First), "nobody is in the mission or loads into it");
    }

    /// <summary>
    /// A slow game answers a start so late that the server gave up on it and sent a new one. That answer must not count for
    /// the new start, which the player opens.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void LateAnswerToAnEndedStart_KeepsSendTroopsLockedWhileTheNewStartLoads()
    {
        SetupBattle(isSiege: false);
        SetLoadingTimeout(TimeSpan.Zero);
        Attack(First);
        ReceiveStart(First);
        ReceiveStart(Enemy);
        Enter(First);
        Enter(Enemy);
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()));
        SetLoadingTimeout(TimeSpan.FromMinutes(2));
        Leave(Enemy);

        // The answer to the first start is still on its way when the server sends the second one.
        router.PauseLink(clients[Third].NetPeer, Server.NetPeer);
        ReceiveStartWithAnEmptySide(Third);
        Attack(Enemy);
        router.ResumeLink(clients[Third].NetPeer, Server.NetPeer);
        router.DrainReady();

        ReceiveStart(First);
        ReceiveStart(Enemy);
        ReceiveStart(Third);
        Assert.NotNull(openMissions[Third]);
        Enter(Enemy);
        Leave(First);
        Leave(Enemy);
        Assert.False(SendTroops(First), "the third player loads into the mission of the second start");

        Enter(Third);
        Leave(Third);
        Assert.True(SendTroops(First), "nobody is in the mission or loads into it");
    }

    /// <summary>The same slow game, but it does get in from the start the server gave up on. That entry must not count for the
    /// new start either, which is still on its way.</summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    [Trait("Requirement", "BR-017")]
    public void LateEntryFromAnEndedStart_KeepsSendTroopsLockedWhileTheNewStartIsOnItsWay()
    {
        SetupBattle(isSiege: false);
        SetLoadingTimeout(TimeSpan.Zero);
        Attack(First);
        ReceiveStart(First);
        ReceiveStart(Enemy);
        ReceiveStart(Third);
        Assert.NotNull(openMissions[Third]);
        Enter(First);
        Enter(Enemy);
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()));
        SetLoadingTimeout(TimeSpan.FromMinutes(2));
        Leave(Enemy);

        Attack(Enemy);
        Enter(Third);
        ReceiveStart(First);
        ReceiveStart(Enemy);
        Enter(Enemy);
        Leave(Third);
        Leave(First);
        Leave(Enemy);
        Assert.False(SendTroops(First), "the second start still sends the third player into the mission");

        ReceiveStart(Third);
        Assert.NotNull(openMissions[Third]);
        Enter(Third);
        Leave(Third);
        Assert.True(SendTroops(First), "nobody is in the mission or loads into it");
    }

    private void SetupBattle(bool isSiege)
    {
        (mapEventId, partyIds, heroIds) = SetupCoopBattleWithHeroes(Controllers);
        PreparePlayersForMissionStart(Controllers, partyIds);
        for (int i = 0; i < clients.Length; i++)
        {
            int player = i;
            var client = clients[player];
            client.Call(() => openHandlers.Add(new BattleMissionOpenHandler(
                client.Resolve<IMessageBroker>(), client.ObjectManager, client.Resolve<INetwork>(),
                client.Resolve<IPlayerEncounterInterface>(),
                getFieldLauncher: () => hasNoLauncher[player] ? null : launchers.Field,
                getSiegeLauncher: () => hasNoLauncher[player] ? null : launchers.Siege)));
        }
        if (isSiege)
            TurnIntoSiege();
    }

    private void AllFightInTheMission()
    {
        Attack(First);
        for (int player = 0; player < clients.Length; player++)
        {
            ReceiveStart(player);
            Assert.NotNull(openMissions[player]);
            Enter(player);
        }
    }

    /// <summary>The player clicks "Attack". What the server sends waits until <see cref="ReceiveStart"/>.</summary>
    private void Attack(int player)
    {
        foreach (var client in clients)
            router.PauseLink(Server.NetPeer, client.NetPeer);

        RequestMissionStart(clients[player], mapEventId, partyIds[player]);
    }

    /// <summary>The player's game gets the start and handles it, with <paramref name="open"/> as its launcher.</summary>
    private void ReceiveStart(int player, Func<MissionInitializerRecord, Mission?>? open = null)
    {
        var client = clients[player];
        launchers.Open = open ?? OpenMission;
        client.Call(() => AsPlayer(player, () =>
        {
            router.ResumeLink(Server.NetPeer, client.NetPeer);
            router.DrainReady();
            client.PumpGameThread();
        }), MapEventDisabledMethods);
    }

    private void ReceiveStartWithAnEmptySide(int player)
    {
        var client = clients[player];
        var realLauncher = client.Resolve<ICoopFieldBattleLauncher>();
        var defenders = client.GetRegisteredObject<MapEvent>(mapEventId).DefenderSide._battleParties;
        var parties = defenders.ToArray();
        bool asked = false;

        defenders.Clear();
        ReceiveStart(player, record =>
        {
            asked = true;
            return realLauncher.OpenCoopFieldBattle(record);
        });
        foreach (var party in parties)
            defenders.Add(party);

        Assert.True(asked);
        Assert.Null(openMissions[player]);
    }

    private static Mission OpenMission(MissionInitializerRecord record)
    {
        MissionState.Current = ObjectHelper.SkipConstructor<MissionState>();
        return ObjectHelper.SkipConstructor<Mission>();
    }

    /// <summary>The player's game tells the server that it is in the mission, and names the start it came in from.</summary>
    private void Enter(int player) =>
        Server.SimulateMessage(clients[player].NetPeer, new NetworkMissionEntered(
            Controllers[player], mapEventId, 0, clients[player].Resolve<IMissionContext>().StartReservationId));

    private void Leave(int player)
    {
        openMissions[player] = null;
        Server.SimulateMessage(clients[player].NetPeer, new NetworkMissionLeft(Controllers[player], mapEventId));
    }

    /// <summary>The player clicks "Send troops". Returns whether the server lets them.</summary>
    private bool SendTroops(int player)
    {
        var client = clients[player];
        var requestId = Guid.NewGuid().ToString();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
            requestId, (int)BattleStartMode.Simulation, mapEventId, partyIds[player])), MapEventDisabledMethods);
        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>(),
            reply => reply.RequestId == requestId).Accepted;
    }

    private void Wound(int player)
    {
        isWounded[player] = true;
        Server.Call(() => Server.GetRegisteredObject<Hero>(heroIds[player]).HitPoints = 1);
        foreach (var client in clients)
        {
            client.Call(() =>
            {
                using (new AllowedThread())
                    client.GetRegisteredObject<Hero>(heroIds[player]).HitPoints = 1;
            });
        }
    }

    private void SetLoadingTimeout(TimeSpan timeout) =>
        Server.Call(() => Server.Resolve<ServerBattleJoinHandler>().JoinReservationTimeout = timeout);

    // Gives the client's game its player, that player's open mission and the campaign parts the headless game lacks.
    private void AsPlayer(int player, Action play)
    {
        var client = clients[player];
        var campaign = Campaign.Current;
        var models = campaign.Models;
        var (mainParty, encounter, playerTroop, scene) =
            (campaign.MainParty, campaign.PlayerEncounter, Game.Current.PlayerTroop, campaign._mapSceneWrapper);
        var (location, difficulty, weather, power) =
            (models.LocationModel, models.DifficultyModel, models.MapWeatherModel, models.MilitaryPowerModel);
        try
        {
            campaign.MainParty = client.GetRegisteredObject<MobileParty>(partyIds[player]);
            campaign.PlayerEncounter = null;
            campaign._mapSceneWrapper = Mock.Of<IMapScene>();
            models.LocationModel = Mock.Of<LocationModel>();
            models.DifficultyModel = Mock.Of<DifficultyModel>();
            models.MapWeatherModel = Mock.Of<MapWeatherModel>();
            models.MilitaryPowerModel = Mock.Of<MilitaryPowerModel>();
            if (isWounded[player])
                Game.Current.PlayerTroop = client.GetRegisteredObject<Hero>(heroIds[player]).CharacterObject;
            Assert.Same(client.GetRegisteredObject<MapEvent>(mapEventId), MobileParty.MainParty.MapEvent);
            Assert.Equal(isWounded[player], Hero.MainHero.IsWounded);
            MissionState.Current = openMissions[player];

            play();

            openMissions[player] = MissionState.Current;
            if (openMissions[player] == null)
                Assert.False(BattleSpawnGate.IsCoopBattleActive, "a start that opened no mission left the spawn gate on");
        }
        finally
        {
            MissionState.Current = null;
            BattleSpawnGate.EndBattle();
            (campaign.MainParty, campaign.PlayerEncounter, Game.Current.PlayerTroop, campaign._mapSceneWrapper) =
                (mainParty, encounter, playerTroop, scene);
            (models.LocationModel, models.DifficultyModel, models.MapWeatherModel, models.MilitaryPowerModel) =
                (location, difficulty, weather, power);
        }
    }

    // Vanilla's siege constructors need a full campaign, so wire only what the server reads to send the siege start.
    private void TurnIntoSiege()
    {
        var settlementId = CreateRegisteredObject<Settlement>();
        foreach (var instance in clients.Append(Server))
        {
            instance.Call(() =>
            {
                var battle = instance.GetRegisteredObject<MapEvent>(mapEventId);
                battle.SetBattleType(MapEvent.BattleTypes.Siege);
                using (new AllowedThread())
                    battle.Position = new CampaignVec2(default, isOnLand: true);
            });
        }

        Server.Call(() =>
        {
            var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
            var siegeEvent = ObjectHelper.SkipConstructor<SiegeEvent>();
            var besiegerCamp = ObjectHelper.SkipConstructor<BesiegerCamp>();
            using (new AllowedThread())
            {
                besiegerCamp.SiegeEngines = new SiegeEvent.SiegeEnginesContainer(BattleSideEnum.Attacker, null);
                AccessTools.Field(typeof(SiegeEvent), nameof(SiegeEvent.BesiegerCamp)).SetValue(siegeEvent, besiegerCamp);
                AccessTools.Field(typeof(SiegeEvent), nameof(SiegeEvent.BesiegedSettlement)).SetValue(siegeEvent, settlement);
                settlement.SiegeEngines = new SiegeEvent.SiegeEnginesContainer(BattleSideEnum.Defender, null);
                settlement.Town = ObjectHelper.SkipConstructor<Town>();
                settlement.Town.Buildings = new MBList<Building>();
                settlement.SiegeEvent = siegeEvent;
                Server.GetRegisteredObject<MapEvent>(mapEventId).SetMapEventSettlement(settlement);
            }
        });

        foreach (var client in clients)
        {
            client.Call(() =>
            {
                var settlement = client.GetRegisteredObject<Settlement>(settlementId);
                settlement.LocationComplex = new LocationComplex();
                settlement.LocationComplex._locations.Add("center", new Location(
                    "center", new TextObject("castle"), new TextObject("gate"), 0, false, false,
                    "CanAlways", "CanAlways", "CanAlways", "CanAlways",
                    new[] { "castle", "castle", "castle", "castle" }, settlement.LocationComplex));
            });
        }
    }

    // They only ask Open for a mission. The real launchers build one in the engine.
    private sealed class StandInLaunchers
    {
        private readonly Mock<ICoopFieldBattleLauncher> field = new();
        private readonly Mock<ICoopSiegeBattleLauncher> siege = new();

        public ICoopFieldBattleLauncher Field => field.Object;
        public ICoopSiegeBattleLauncher Siege => siege.Object;

        /// <summary>What the launcher of the game that gets a start does.</summary>
        public Func<MissionInitializerRecord, Mission?> Open { get; set; } = _ => null;

        public StandInLaunchers()
        {
            field.Setup(launcher => launcher.OpenCoopFieldBattle(It.IsAny<MissionInitializerRecord>()))
                .Returns((MissionInitializerRecord record) => Open(record)!);
            siege.Setup(launcher => launcher.OpenCoopSiegeBattle(It.IsAny<MissionInitializerRecord>(), It.IsAny<float[]>(),
                    It.IsAny<List<MissionSiegeWeapon>>(), It.IsAny<List<MissionSiegeWeapon>>(), It.IsAny<bool>()))
                .Returns((MissionInitializerRecord record, float[] _, List<MissionSiegeWeapon> _, List<MissionSiegeWeapon> _,
                    bool _) => Open(record)!);
        }
    }
}
