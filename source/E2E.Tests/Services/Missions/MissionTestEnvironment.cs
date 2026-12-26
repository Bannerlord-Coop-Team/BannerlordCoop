using Coop.Api.Messaging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Hideouts;
using Missions.Messages;
using Missions.Services.Network;
using Moq;
using SandBox.Missions;
using SandBox.GauntletUI.Map;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// E2E test environment for the battle host/mission stack. Extends <see cref="E2ETestEnvironment"/> with
/// helpers to stand up a coop battle (a <see cref="MapEvent"/> whose sides hold one player party per
/// controller id) and to drive + inspect server-authoritative host election.
/// <para>
/// Host election and migration travel the campaign router. Connected mock missions also route serialized
/// spawning, control and movement traffic through the mission mesh. <see cref="MissionEngineFixture"/>
/// replaces the native mission/agent boundaries, not co-op handlers or authority decisions.
/// </para>
/// </summary>
public class MissionTestEnvironment : E2ETestEnvironment
{
    protected const string RaidInstanceId = "raid";
    protected const int InitialHideoutPopulation = 25;

    /// <summary>Methods to suppress when constructing a <see cref="MapEvent"/> headlessly.</summary>
    protected IReadOnlyList<MethodBase> MapEventDisabledMethods { get; }

    public MissionTestEnvironment(ITestOutputHelper output, int numClients = 2,
        Action<Autofac.ContainerBuilder>? configureDependencies = null) : base(output, numClients, configureDependencies)
    {
        MapEventDisabledMethods = new List<MethodBase>
        {
            // The real map-event visual needs a live render context; the mocked visual NREs in Initialize.
            AccessTools.Method(typeof(GauntletMapEventVisual), nameof(GauntletMapEventVisual.Initialize)),
        };
    }

    protected static void PollReadingEachActionTypeOnce(MirrorAgent mirror, Action poll)
    {
        mirror.Action0TypeReads = 0;
        mirror.Action1TypeReads = 0;
        poll();
        Assert.Equal(1, mirror.Action0TypeReads);
        Assert.Equal(1, mirror.Action1TypeReads);
    }

    /// <summary>
    /// <see cref="MapEventDisabledMethods"/> plus the reward, loot and menu steps a victory finalization runs, which need
    /// campaign state the headless server does not have.
    /// </summary>
    protected IReadOnlyList<MethodBase> VictoryConclusionDisabledMethods()
        => MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(DefaultBattleRewardModel), nameof(DefaultBattleRewardModel.GetCaptureMemberChancesForWinnerParties)))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyCasualties"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyItems"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyPrisoners"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyShips"))
            .Append(AccessTools.Method(typeof(MapEvent), "CalculateMapEventResults"))
            .Append(AccessTools.Method(typeof(MapEvent), "CommitCalculatedMapEventResults"))
            .Append(AccessTools.Method(typeof(MapEvent), "CaptureDefeatedPartyMembers"))
            .Append(AccessTools.Method(typeof(MapEvent), "MovePartyToSuitablePositionOnMapEventFinalize"))
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)))
            .Append(AccessTools.Method(typeof(MapEventRegistry), "CloseDestroyedMapEventEncounterIfNeeded"))
            .ToList();

    /// <summary>
    /// Registers a pre-existing skill on every instance, which the headless environment skips at join. Each instance
    /// has its own game, so <paramref name="skill"/> is read inside each one.
    /// </summary>
    protected void RegisterSkill(Func<SkillObject> skill, string id)
    {
        uint handle = 0;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.AddExisting(id, skill()));
            Assert.True(Server.ObjectManager.TryGetHandle(skill(), out handle));
        });
        foreach (var client in Clients)
            client.Call(() => Assert.True(client.ObjectManager.AddExisting(id, skill(), handle)));
    }

    /// <summary>Sets a client's network identity — the value host election ranks by.</summary>
    protected void SetControllerId(EnvironmentInstance instance, string controllerId)
    {
        instance.Call(() => instance.Resolve<IControllerIdProvider>().SetControllerId(controllerId));
    }

    protected static MockMission CreateMovementMission(
        MissionEngineFixture fixture,
        EnvironmentInstance instance)
    {
        MockMission mission = fixture.CreateMission(instance);
        instance.Resolve<IMessageBroker>().Publish(
            fixture,
            new NetworkMissionPeerEntered("movement-receiver", "movement-test"));
        return mission;
    }

    /// <summary>Creates a headless mission and joins its client to the deterministic mission mesh.</summary>
    protected static MockMission CreateConnectedMission(
        MissionEngineFixture fixture,
        EnvironmentInstance instance,
        string instanceId)
    {
        MockMission mission = fixture.CreateMission(instance);
        MockBattleNetwork mesh = instance.Resolve<MockBattleNetwork>();
        mesh.Start();
        mesh.ConnectToInstance(instanceId);
        return mission;
    }

    /// <summary>Enter on the acting client. A null assignment leaves the first host announcement in flight.</summary>
    protected (MockMission Mission, CoopBattleController Controller) EnterArmyBattle(
        MissionEngineFixture fixture, EnvironmentInstance client, string battleId, BattleArmy[] armies,
        BattleHostAssignment? assignment, BattleSideEnum? side = null, bool openLayout = false)
    {
        var mission = CreateConnectedMission(fixture, client, battleId);
        if (side.HasValue) mission.PlayerTeam = side == BattleSideEnum.Attacker ? mission.AttackerTeam : mission.DefenderTeam;
        var controller = client.Resolve<CoopBattleController>();
        Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battleId, out var battle));
        client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(battle, armies));
        if (assignment != null) client.Resolve<IBattleHostRegistry>().Set(battleId, assignment);
        if (openLayout) controller.ArmyDeployment.OpenLayout();
        return (mission, controller);
    }

    /// <summary>Resolve the supply ledger keys for the attacking parties, in controller order.</summary>
    protected string[] AttackerPartyIds(params string[] partyIds)
    {
        var keys = new string[partyIds.Length];
        Server.Call(() =>
        {
            for (int i = 0; i < partyIds.Length; i++)
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyIds[i], out var party));
                var entry = party.MapEvent.AttackerSide.Parties.Single(p => p.Party == party.Party);
                Assert.True(Server.ObjectManager.TryGetId(entry, out keys[i]));
            }
        });
        return keys;
    }

    protected void FieldArmyWave(EnvironmentInstance client, MockMission mission, CoopTroopSupplier supplier, int count)
    {
        var wave = supplier.SupplyTroops(count).ToArray();
        Assert.Equal(count, wave.Length);
        foreach (var origin in wave)
        {
            var agent = mission.SpawnAgent(new AgentBuildData(origin.Troop).TroopOrigin(origin)
                .Team(mission.PlayerTeam.Shell).Controller(AgentControllerType.AI));
            agent.Formation = mission.PlayerTeam.GetFormation(FormationClass.Infantry).Shell;
            client.Resolve<IMessageBroker>().Publish(this, new AgentSpawnedInBattle(agent));
        }
    }

    // Each headless client shares the process registry, including automatic reserves queued at entry.
    protected static void WithArmySupplier(string battleId, CoopTroopSupplier supplier, Action action)
    {
        CoopTroopSupplierRegistry.ClearBattle(battleId);
        CoopTroopSupplierRegistry.Register(supplier);
        try { action(); }
        finally { CoopTroopSupplierRegistry.ClearBattle(battleId); }
    }

    /// <summary>
    /// Builds an initialized co-op hideout raid in <paramref name="mock"/>, with the real native assault (direct) or
    /// ambush controller as its <see cref="CoopHideoutMissionLogic.Native"/>, starting in <paramref name="phase"/>.
    /// </summary>
    internal static (CoopHideoutMissionLogic logic, MissionLogic native, Team attackerTeam, Team defenderTeam) CreateHideout(
        MockMission mock, IMessageBroker broker, bool direct, HideoutPhase phase, IBattleNetwork network = null,
        IMissionContext missionContext = null)
    {
        var attackerTeam = mock.AddTeam(BattleSideEnum.Attacker);
        mock.PlayerTeam = mock.AttackerTeam;
        var defenderTeam = mock.AddTeam(BattleSideEnum.Defender);
        var attacker = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Attacker, null, null);
        var defender = new CoopTroopSupplier(RaidInstanceId, BattleSideEnum.Defender, null, null);
        var logic = new CoopHideoutMissionLogic(network ?? Mock.Of<IBattleNetwork>(), broker,
            missionContext ?? Mock.Of<IMissionContext>(), defender, attacker, direct);
        AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(logic, mock.Shell);
        AccessTools.Field(typeof(CoopHideoutMissionLogic), "initialized").SetValue(logic, true);
        var suppliers = new IMissionTroopSupplier[] { logic.Defender, logic.Attacker };
        var native = direct ? (MissionLogic)new CoopHideoutAssaultController(logic, suppliers)
            : new CoopHideoutAmbushController(logic, suppliers);
        AccessTools.Property(typeof(MissionBehavior), nameof(MissionBehavior.Mission)).SetValue(native, mock.Shell);
        logic.Native = (ICoopHideoutNativeController)native;
        mock.Shell.MissionBehaviors.Add(logic);
        mock.Shell.MissionBehaviors.Add(native);
        // The launcher always gives the ambush a fail counter.
        if (!direct)
            mock.Shell.MissionBehaviors.Add(new StealthFailCounterMissionLogic { Mission = mock.Shell });
        logic.Native.Apply(phase, null, InitialHideoutPopulation);
        return (logic, native, attackerTeam, defenderTeam);
    }

    /// <summary>Gives a hideout raid a skip-constructor battle controller running <paramref name="session"/>.</summary>
    internal static CoopBattleController AttachBattle(CoopHideoutMissionLogic logic, IBattleSession session)
    {
        var battle = ObjectHelper.SkipConstructor<CoopBattleController>();
        AccessTools.Field(typeof(CoopBattleController), "<Session>k__BackingField").SetValue(battle, session);
        AccessTools.Field(typeof(CoopHideoutMissionLogic), "battle").SetValue(logic, battle);
        return battle;
    }

    /// <summary>Attaches the real battle end logic with a headless troop spawner.</summary>
    protected static BattleEndLogic AttachBattleEndLogic(MockMission mission, CoopBattleController controller)
    {
        var endLogic = new BattleEndLogic
        {
            Mission = mission.Shell,
            _missionAgentSpawnLogic = Mock.Of<IMissionAgentSpawnLogic>(),
        };
        mission.Shell.MissionBehaviors.Add(endLogic);
        controller.Mission = mission.Shell;
        return endLogic;
    }

    /// <summary>Decodes a received battle-agent batch from its actual wire payload.</summary>
    protected static BattleAgentSpawnData[] DecodeSpawnBatch(
        EnvironmentInstance instance,
        NetworkSpawnBattleAgents message)
    {
        Assert.True(instance.Resolve<IBattleAgentSpawnBatchCodec>().TryDecode(message, out var agents));
        return agents;
    }

    /// <summary>
    /// Stands up a coop field battle: one player <see cref="MobileParty"/> per supplied controller id, all in
    /// a single <see cref="MapEvent"/> and registered as players on every instance, with client <c>i</c> given
    /// <c>controllerIds[i]</c>. Returns the map event id and the per-controller party ids.
    /// </summary>
    protected (string mapEventId, string[] partyIds) SetupCoopBattle(params string[] controllerIds)
    {
        var setup = SetupCoopBattleWithHeroes(controllerIds);
        return (setup.mapEventId, setup.partyIds);
    }

    /// <summary>Creates the same battle as <see cref="SetupCoopBattle"/> and also returns each registered player hero id.</summary>
    protected (string mapEventId, string[] partyIds, string[] heroIds) SetupCoopBattleWithHeroes(params string[] controllerIds)
    {
        Assert.True(controllerIds.Length >= 2, "Need at least two players for a battle");

        var clients = Clients.ToArray();
        for (int i = 0; i < controllerIds.Length && i < clients.Length; i++)
            SetControllerId(clients[i], controllerIds[i]);

        string? mapEventId = null;
        var partyIds = new string[controllerIds.Length];

        Server.Call(() =>
        {
            var parties = new MobileParty[controllerIds.Length];
            for (int i = 0; i < parties.Length; i++)
                parties[i] = GameObjectCreator.CreateInitializedObject<MobileParty>();

            var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
            mapEvent.MapEventVisual = ObjectHelper.SkipConstructor<GauntletMapEventVisual>();
            mapEvent.Initialize(parties[0].Party, parties[1].Party, new FieldBattleEventComponent(mapEvent));

            // Any additional players reinforce the attacker side (coop allies).
            for (int i = 2; i < parties.Length; i++)
                parties[i].Party.MapEventSide = mapEvent.AttackerSide;

            mapEvent.MapEventVisual = null;
            Campaign.Current.MapEventManager.OnMapEventCreated(mapEvent);

            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            for (int i = 0; i < parties.Length; i++)
                Assert.True(Server.ObjectManager.TryGetId(parties[i], out partyIds[i]));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);

        var heroIds = new string[controllerIds.Length];
        for (int i = 0; i < controllerIds.Length; i++)
        {
            heroIds[i] = CreateRegisteredObject<Hero>();
            RegisterAsPlayerParty(controllerIds[i], heroIds[i], partyIds[i]);
        }

        OpenAiJoinWindow(mapEventId!);

        return (mapEventId!, partyIds, heroIds);
    }

    /// <summary>
    /// Opens the AI join window a live player battle opens when it starts. Fixtures that register their players after
    /// <see cref="MapEvent.Initialize"/> never get one, so the server would block their later AI joins.
    /// </summary>
    protected void OpenAiJoinWindow(string mapEventId) =>
        Server.Call(() => InteractionPatches.OpenAiJoinWindowAndPublish(Server.GetRegisteredObject<MapEvent>(mapEventId), () => { }));

    /// <summary>Registers a hero/party pair as a player on every instance (controller id → party).</summary>
    protected void RegisterAsPlayerParty(
        string controllerId,
        string heroId,
        string partyId,
        string characterObjectId = "MyCharacterObjectId")
    {
        void Register(EnvironmentInstance instance)
        {
            instance.Call(() =>
            {
                var registry = instance.Resolve<IPlayerManager>();
                registry.AddPlayer(new Player(controllerId, heroId, partyId, "MyClanId", characterObjectId));
                Assert.True(registry.TryGetPlayer(controllerId, out _));
            });
        }

        Register(Server);
        foreach (var client in Clients)
            Register(client);
    }

    /// <summary>
    /// Simulates <paramref name="client"/> joining the battle. Publishes <see cref="PlayerEnteredBattle"/>
    /// (opening the mission — its <c>BattleHostHandler</c> requests this client's OWN reserves) and, by
    /// default, immediately follows with <see cref="MakeMissionReady"/> (finished loading — the handler
    /// requests host election, BR-010). Pass <paramref name="missionReady"/> = false to model a player still
    /// on the loading screen (entered but not yet mission-ready). The whole round-trip runs synchronously
    /// through the mock network (GameThread.Run is inline on the test's game thread).
    /// </summary>
    protected void EnterBattle(EnvironmentInstance client, string mapEventId, bool missionReady = true)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            client.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(mapEvent));
        });

        if (missionReady)
            MakeMissionReady(client, mapEventId);
    }

    /// <summary>
    /// Simulates <paramref name="client"/> finishing its battle mission load (MISSION-READY, BR-010):
    /// publishes <see cref="BattleMissionReady"/> — in the live game <c>CoopBattleController.AfterStart</c>
    /// does this — which makes its <c>BattleHostHandler</c> request host election from the server.
    /// </summary>
    protected void MakeMissionReady(EnvironmentInstance client, string mapEventId)
    {
        client.Call(() =>
        {
            client.Resolve<IMessageBroker>().Publish(this, new BattleMissionReady(mapEventId));
        });
    }

    /// <summary>
    /// Simulates the server observing <paramref name="controllerId"/> leave/drop from the battle instance:
    /// publishes <see cref="MissionMemberDeparted"/> on the server, which drives host migration (promote the
    /// next successor) or successor-line cleanup. The promotion broadcast travels the mock campaign network.
    /// </summary>
    protected void DepartBattle(string controllerId, string mapEventId, bool wasRetreat = false, bool isInstanceEmpty = false)
    {
        Server.Call(() =>
        {
            if (wasRetreat)
            {
                Server.Resolve<IMessageBroker>().Publish(this, new BattlePartyRetreated(controllerId, mapEventId));
            }

            // The server's membership handler withdraws a disconnect at sea too (D4).
            bool withdraws = wasRetreat || Server.Resolve<IBattleHostRetentionPolicy>().DisconnectWithdraws(mapEventId);
            Server.Resolve<IMessageBroker>().Publish(this,
                new MissionMemberDeparted(controllerId, mapEventId, wasRetreat, isInstanceEmpty, withdraws));
        });
    }

    /// <summary>Asserts no host assignment exists for the battle on <paramref name="instance"/> — e.g. every
    /// participant is still on the loading screen, so no one is mission-ready and no election ran (BR-010).</summary>
    protected void AssertNoHost(EnvironmentInstance instance, string mapEventId)
    {
        instance.Call(() =>
        {
            var registry = instance.Resolve<IBattleHostRegistry>();
            Assert.False(registry.TryGet(mapEventId, out _),
                $"Expected no host assignment for {mapEventId} on {instance.GetType().Name}");
        });
    }

    /// <summary>Asserts the elected host and successor order recorded on <paramref name="instance"/>.</summary>
    protected void AssertHost(EnvironmentInstance instance, string mapEventId, string expectedHost, params string[] expectedSuccessors)
    {
        instance.Call(() =>
        {
            var registry = instance.Resolve<IBattleHostRegistry>();
            Assert.True(registry.TryGet(mapEventId, out var assignment), $"No host assignment on {instance.GetType().Name}");
            Assert.Equal(expectedHost, assignment.HostControllerId);
            Assert.Equal(expectedSuccessors, assignment.SuccessorControllerIds.ToArray());
        });
    }

    /// <summary>Asserts whether <paramref name="instance"/> considers itself the host of the battle.</summary>
    protected void AssertIsLocalHost(EnvironmentInstance instance, string mapEventId, bool expected)
    {
        instance.Call(() =>
        {
            var registry = instance.Resolve<IBattleHostRegistry>();
            Assert.Equal(expected, registry.IsHost(mapEventId));
        });
    }

    /// <summary>
    /// The harness boots a <see cref="Campaign"/> without the campaign-start flow that would populate
    /// <c>Campaign.Models</c>, so give the server the models the native scorer runs through
    /// (xp-from-hit, troop power and max hitpoints), with every hit worth <paramref name="xpPerHit"/>. Clients never run the scorer.
    /// </summary>
    protected void EnsureServerCampaignModels(int xpPerHit)
    {
        Server.Call(() =>
        {
            var gameModels = new GameModels(new List<GameModel>
            {
                new FixedCombatXpModel(xpPerHit),
                new DefaultMilitaryPowerModel(),
                new DefaultCharacterStatsModel(),
            });
            Server.GameInstance.Game._gameModelManagers[typeof(GameModels)] = gameModels;
            Campaign.Current._gameModels = gameModels;
        });
    }

    protected sealed class FixedCombatXpModel : CombatXpModel
    {
        private readonly int xpPerHit;

        /// <summary>The captain of the last hit, which v1.5.7 hands to the model for the captain perk bonus.</summary>
        public CharacterObject? LastCaptain { get; private set; }

        public FixedCombatXpModel(int xpPerHit) => this.xpPerHit = xpPerHit;

        public override float CaptainRadius => 0f;

        public override SkillObject GetSkillForWeapon(WeaponComponentData weapon, bool isSiegeEngineHit) => null;

        public override ExplainedNumber GetXpFromHit(
            CharacterObject attackerTroop,
            CharacterObject captain,
            CharacterObject attackedTroop,
            PartyBase attackerParty,
            int damage,
            bool isFatal,
            MissionTypeEnum missionType)
        {
            LastCaptain = captain;
            return new ExplainedNumber(xpPerHit);
        }

        public override float GetXpMultiplierFromShotDifficulty(float shotDifficulty) => 1f;
    }
}
