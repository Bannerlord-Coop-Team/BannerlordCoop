using Common.Messaging;
using Common.Serialization;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Hideouts.Messages;
using GameInterface.Services.Players;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Hideouts;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Missions.MissionLogics;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

public sealed class HideoutRogueryXpTests : MissionTestEnvironment
{
    private const float SucceededXp = 800f;
    private const float FailedXp = 300f;
    private const float GhostXp = 1200f;

    public HideoutRogueryXpTests(ITestOutputHelper output) : base(output, numClients: 3)
        => RegisterSkill(() => DefaultSkills.Roguery, "SkillObject_roguery");

    private static bool FixedMissionEndXp(bool isSucceeded, ref float __result)
    {
        __result = isSucceeded ? SucceededXp : FailedXp;
        return false;
    }

    private static bool FixedGhostXp(ref float __result)
    {
        __result = GhostXp;
        return false;
    }

    [Fact]
    public void BattleHostWinsTheRaid_EachRaidingPlayerHeroGetsTheRogueryXpOnce()
    {
        AssertEachRaiderGetsRogueryXpOnce(HideoutRogueryXpReward.MissionSucceeded, SucceededXp, (host, fixture) =>
        {
            var mock = fixture.CreateMission(host);
            var (logic, nativeLogic, attackerTeam, defenderTeam) =
                CreateHideout(mock, host.Resolve<IMessageBroker>(), direct: false, HideoutPhase.BossBattle);
            var native = (CoopHideoutAmbushController)nativeLogic;
            // These stand in for the mission init the headless ambush skips, so TickAuthority reaches the boss fight's resolution.
            native._isMissionInitialized = true;
            native._troopsInitialized = true;
            native._playerPriorTroops = new List<IAgentOriginBase>();
            native._battleEndLogic = new BattleEndLogic { Mission = mock.Shell, _missionAgentSpawnLogic = Mock.Of<IMissionAgentSpawnLogic>() };
            native._missionObjectiveLogic = ObjectHelper.SkipConstructor<MissionObjectiveLogic>();
            var leader = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.Player));
            var boss = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(defenderTeam).Controller(AgentControllerType.AI));
            mock.MainAgent = leader;
            logic.OnAgentBuild(leader, null);
            logic.OnAgentBuild(boss, null);
            Assert.True(AgentMirror.TryGet(boss, out var fallenBoss));
            fallenBoss.IsActive = false;
            // The mock engine's enemy team is always the attackers; native checks the bandits through it here.
            var enemyTeam = new Harmony($"hideout-roguery-xp-enemy.{Guid.NewGuid()}");
            enemyTeam.Patch(AccessTools.PropertyGetter(typeof(Mission), nameof(Mission.PlayerEnemyTeam)),
                prefix: new HarmonyMethod(typeof(HideoutRogueryXpTests), nameof(DefendersAsPlayerEnemy)) { priority = Priority.First });
            try
            {
                // The native boss fight resolves on the battle host's tick, which keeps running after it.
                native.TickAuthority(0.1f);
                native.TickAuthority(0.1f);
                Assert.Equal(HideoutPhase.Resolved, native.Phase);
            }
            finally
            {
                enemyTeam.UnpatchAll(enemyTeam.Id);
                logic.OnRemoveBehavior();
            }
        });
    }

    private static bool DefendersAsPlayerEnemy(Mission __instance, ref Team __result)
    {
        if (!MockMission.ForShell(__instance, out var mock)) return true;
        __result = mock.DefenderTeam.Shell;
        return false;
    }

    [Fact]
    public void BattleHostSpottedInStealth_EachRaidingPlayerHeroGetsTheFailedRogueryXpOnce()
    {
        AssertEachRaiderGetsRogueryXpOnce(HideoutRogueryXpReward.MissionFailed, FailedXp, (host, fixture) =>
        {
            var mock = fixture.CreateMission(host);
            var (logic, _, _, _) = CreateHideout(mock, host.Resolve<IMessageBroker>(), direct: false, HideoutPhase.Stealth);
            var battle = AttachBattle(logic,
                Mock.Of<IBattleSession>(value => value.HasInstance && value.IsLocalHost && value.HostEpoch == 1 && value.InstanceId == "raid"));
            AttachBattleEndLogic(mock, battle);
            // The resolved phase snapshot reads the defenders still standing.
            mock.DefenderTeam.Shell._activeAgents = new MBList<Agent>();
            try
            {
                // Both the fail counter and its popup end the raid, as they do natively.
                logic.OnStealthFailure();
                logic.OnStealthFailure();
                Assert.Equal(HideoutPhase.Resolved, logic.Native.Phase);
            }
            finally { logic.OnRemoveBehavior(); }
        });
    }

    [Fact]
    public void BattleHostLightsTheSignalFireUnseen_EachRaidingPlayerHeroGetsTheGhostBonusOnceAndIsSentIt()
    {
        AssertEachRaiderGetsRogueryXpOnce(HideoutRogueryXpReward.ClearedAsGhost, GhostXp, (host, fixture) =>
            RunWithTrackedAlarms(() => HideoutMissionRuntimeTests.RunWithSceneShims(() =>
            {
                var mock = fixture.CreateMission(host);
                var (logic, nativeLogic, attackerTeam, defenderTeam) =
                    CreateHideout(mock, host.Resolve<IMessageBroker>(), direct: false, HideoutPhase.Stealth);
                var native = (CoopHideoutAmbushController)nativeLogic;
                AttachBattle(logic, Mock.Of<IBattleSession>(value => value.IsLocalHost));
                var hero = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.Player));
                var sentry = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(defenderTeam).Controller(AgentControllerType.AI));
                mock.MainAgent = hero;
                var (areaLogic, fire, _) = HideoutMissionRuntimeTests.AttachSignalFire(mock, native, sentry);
                // Native SpawnAllyAgent spawns each called troop alarmed, through SpawnTroop's SetWatchState.
                areaLogic.SpawnReinforcementAllyTroopsEvent += (_, _) =>
                {
                    var troop = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.AI));
                    troop.SetWatchState(Agent.WatchState.Alarmed);
                    return new MBList<Agent> { troop };
                };
                try
                {
                    native.OnObjectUsed(hero, fire);
                    Assert.Equal(HideoutPhase.CallingTroops, native.Phase);
                }
                finally { logic.OnRemoveBehavior(); }
            })));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JoinerTakesOverAsHost_GivesTheGhostBonusOnlyIfNoSentryFell(bool sentryKilled)
    {
        var (_, partyIds, _) = SetupCoopBattleWithHeroes("host", "bandits", "joiner");
        var host = Clients.ElementAt(0);
        var joiner = Clients.ElementAt(2);
        using var fixture = new MissionEngineFixture();
        NetworkHideoutState caughtUp = null;
        host.Call(() => HideoutMissionRuntimeTests.RunWithSceneShims(() =>
        {
            var network = new Mock<IBattleNetwork>();
            network.Setup(value => value.Send("joiner", It.IsAny<IMessage>()))
                .Callback<string, IMessage>((_, message) => caughtUp = (NetworkHideoutState)message);
            var mock = fixture.CreateMission(host);
            var (logic, nativeLogic, attackerTeam, defenderTeam) =
                CreateHideout(mock, host.Resolve<IMessageBroker>(), direct: false, HideoutPhase.Stealth, network.Object);
            AttachBattle(logic, Mock.Of<IBattleSession>(value =>
                value.IsLocalHost && value.InstanceId == "raid" && value.OwnControllerId == "host" && value.HostEpoch == 1));
            var hero = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.Player));
            var sentry = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(defenderTeam).Controller(AgentControllerType.AI));
            mock.MainAgent = hero;
            // The phase snapshot reads the defenders still standing.
            mock.DefenderTeam.Shell._activeAgents = new MBList<Agent>();
            try
            {
                // A sentry falling while the raid is still sneaking natively costs the ghost bonus.
                if (sentryKilled)
                    nativeLogic.OnAgentRemoved(sentry, hero, AgentState.Killed, default);
                logic.CatchUpJoiner("joiner");
            }
            finally { logic.OnRemoveBehavior(); }
        }));
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        var received = (NetworkHideoutState)serializer.Deserialize(serializer.Serialize(caughtUp));

        joiner.Call(() => RunWithTrackedAlarms(() => HideoutMissionRuntimeTests.RunWithSceneShims(() =>
        {
            bool promoted = false;
            var session = new Mock<IBattleSession>();
            session.SetupGet(value => value.InstanceId).Returns("raid");
            session.SetupGet(value => value.IsLocalHost).Returns(() => promoted);
            session.SetupGet(value => value.HostControllerId).Returns(() => promoted ? "joiner" : "host");
            session.SetupGet(value => value.HostEpoch).Returns(() => promoted ? 2 : 1);
            var mock = fixture.CreateMission(joiner);
            var (logic, nativeLogic, attackerTeam, defenderTeam) =
                CreateHideout(mock, joiner.Resolve<IMessageBroker>(), direct: false, HideoutPhase.Stealth);
            var native = (CoopHideoutAmbushController)nativeLogic;
            AttachBattle(logic, session.Object);
            var hero = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(attackerTeam).Controller(AgentControllerType.Player));
            var sentry = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Team(defenderTeam).Controller(AgentControllerType.AI));
            mock.MainAgent = hero;
            var (areaLogic, fire, _) = HideoutMissionRuntimeTests.AttachSignalFire(mock, native, sentry);
            areaLogic.SpawnReinforcementAllyTroopsEvent += (_, _) => new MBList<Agent>();
            var previousMainParty = Campaign.Current.MainParty;
            Campaign.Current.MainParty = joiner.GetRegisteredObject<MobileParty>(partyIds[2]);
            try
            {
                // The joiner only knows the raid through the battle host's snapshot, then takes over as host.
                joiner.Resolve<IMessageBroker>().Publish(this, received);
                promoted = true;
                native.OnObjectUsed(hero, fire);
                Assert.Equal(HideoutPhase.CallingTroops, native.Phase);
            }
            finally
            {
                Campaign.Current.MainParty = previousMainParty;
                logic.OnRemoveBehavior();
            }
        })));

        var rewards = joiner.NetworkSentMessages.GetMessages<NetworkHideoutRogueryXpEarned>();
        if (sentryKilled)
            Assert.Empty(rewards);
        else
            Assert.Equal(HideoutRogueryXpReward.ClearedAsGhost, Assert.Single(rewards).Reward);
    }

    // The engine reports each alarm change back through OnAgentAlarmedStateChanged, which the mock engine doesnt.
    private static void RunWithTrackedAlarms(Action action)
    {
        var harmony = new Harmony($"hideout-roguery-xp-alarms.{Guid.NewGuid()}");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(Agent), nameof(Agent.SetAlarmState)),
                postfix: new HarmonyMethod(typeof(HideoutRogueryXpTests), nameof(ReportAlarmChange)));
            harmony.Patch(AccessTools.PropertyGetter(typeof(Agent), nameof(Agent.AIStateFlags)),
                prefix: new HarmonyMethod(typeof(HideoutRogueryXpTests), nameof(TrackedAlarmState)) { priority = Priority.First });
            action();
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            alarmedAgents.Clear();
        }
    }

    private static readonly HashSet<Agent> alarmedAgents = new();

    private static void ReportAlarmChange(Agent __instance, Agent.AIStateFlag alarmStateFlag)
    {
        if (!AgentMirror.TryGet(__instance, out _)) return;
        bool changed;
        if (alarmStateFlag == Agent.AIStateFlag.Alarmed) changed = alarmedAgents.Add(__instance);
        else changed = alarmedAgents.Remove(__instance);
        if (changed)
            __instance.OnAgentAlarmedStateChanged(alarmStateFlag);
    }

    private static bool TrackedAlarmState(Agent __instance, ref Agent.AIStateFlag __result)
    {
        if (!AgentMirror.TryGet(__instance, out _)) return true;
        __result = alarmedAgents.Contains(__instance) ? Agent.AIStateFlag.Alarmed : default;
        return false;
    }

    private void AssertEachRaiderGetsRogueryXpOnce(
        HideoutRogueryXpReward reward,
        float rolledXp,
        Action<EnvironmentInstance, MissionEngineFixture> raidOnBattleHost)
    {
        var raid = SetUpRaid(rolledXp);
        RunOnBattleHost(raid, raidOnBattleHost);

        var sent = Assert.Single(raid.Host.NetworkSentMessages.GetMessages<NetworkHideoutRogueryXpEarned>());
        Assert.Equal(raid.MapEventId, sent.MapEventId);
        Assert.Equal(reward, sent.Reward);
        var after = new Dictionary<string, float>();
        Server.Call(() =>
        {
            foreach (var heroId in raid.Before.Keys)
                after[heroId] = Server.GetRegisteredObject<Hero>(heroId).HeroDeveloper.GetSkillXp(DefaultSkills.Roguery);
        });

        AssertOnlyTheRaidersGainedTheXp(raid, after);
        AssertOnlyTheGhostBonusIsAnnounced(raid, reward, rolledXp, after);
    }

    /// <summary>The players in the battle, with each hero's roguery xp before the raid and what each raider should gain.</summary>
    private sealed record Raid(
        string MapEventId,
        string HostPartyId,
        string DefenderHeroId,
        string[] RaiderIds,
        EnvironmentInstance Host,
        EnvironmentInstance DefenderClient,
        Dictionary<string, EnvironmentInstance> RaiderClients,
        Dictionary<string, float> Before,
        Dictionary<string, float> Gain);

    private Raid SetUpRaid(float rolledXp)
    {
        // The battle helper needs a second side, so "bandits" defends; the host and "joiner" raid.
        var (mapEventId, partyIds, heroIds) = SetupCoopBattleWithHeroes("host", "bandits", "joiner");
        var (hostHeroId, defenderHeroId, joinerHeroId) = (heroIds[0], heroIds[1], heroIds[2]);
        var raid = new Raid(mapEventId, partyIds[0], defenderHeroId, new[] { hostHeroId, joinerHeroId },
            Clients.ElementAt(0), Clients.ElementAt(1),
            new Dictionary<string, EnvironmentInstance> { [hostHeroId] = Clients.ElementAt(0), [joinerHeroId] = Clients.ElementAt(2) },
            new Dictionary<string, float>(), new Dictionary<string, float>());
        Server.Call(() =>
        {
            var players = Server.Resolve<IPlayerManager>();
            players.SetPeer("host", raid.Host.NetPeer);
            players.SetPeer("bandits", raid.DefenderClient.NetPeer);
            players.SetPeer("joiner", raid.RaiderClients[joinerHeroId].NetPeer);
            foreach (var heroId in heroIds)
                raid.Before[heroId] = Server.GetRegisteredObject<Hero>(heroId).HeroDeveloper.GetSkillXp(DefaultSkills.Roguery);
            foreach (var heroId in raid.RaiderIds)
            {
                var hero = Server.GetRegisteredObject<Hero>(heroId);
                raid.Gain[heroId] = rolledXp
                    * Campaign.Current.Models.GenericXpModel.GetXpMultiplier(hero)
                    * hero.HeroDeveloper.GetFocusFactor(DefaultSkills.Roguery);
            }
        });
        return raid;
    }

    private static void RunOnBattleHost(Raid raid, Action<EnvironmentInstance, MissionEngineFixture> raidOnBattleHost)
    {
        // The model rolls a random amount, so fix it to check the exact xp each hero gets.
        var harmony = new Harmony($"hideout-roguery-xp.{Guid.NewGuid()}");
        harmony.Patch(AccessTools.Method(typeof(DefaultHideoutModel), nameof(DefaultHideoutModel.GetRogueryXpGainOnHideoutMissionEnd)),
            prefix: new HarmonyMethod(typeof(HideoutRogueryXpTests), nameof(FixedMissionEndXp)));
        harmony.Patch(AccessTools.Method(typeof(DefaultHideoutModel), nameof(DefaultHideoutModel.GetRogueryXpGainAsGhost)),
            prefix: new HarmonyMethod(typeof(HideoutRogueryXpTests), nameof(FixedGhostXp)));
        try
        {
            using var fixture = new MissionEngineFixture();
            raid.Host.Call(() =>
            {
                var previousMainParty = Campaign.Current.MainParty;
                Campaign.Current.MainParty = raid.Host.GetRegisteredObject<MobileParty>(raid.HostPartyId);
                try
                {
                    Assert.NotNull(MapEvent.PlayerMapEvent);
                    raidOnBattleHost(raid.Host, fixture);
                }
                finally { Campaign.Current.MainParty = previousMainParty; }
            });
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private void AssertOnlyTheRaidersGainedTheXp(Raid raid, Dictionary<string, float> after)
    {
        Assert.Equal(raid.Before[raid.DefenderHeroId], after[raid.DefenderHeroId]);
        foreach (var heroId in raid.RaiderIds)
        {
            Assert.True(raid.Gain[heroId] > 0);
            Assert.Equal(raid.Before[heroId] + raid.Gain[heroId], after[heroId]);
        }

        FlushCoalescer();
        foreach (var client in Clients)
            client.Call(() =>
            {
                foreach (var heroId in raid.RaiderIds)
                    Assert.Equal(after[heroId], client.GetRegisteredObject<Hero>(heroId).HeroDeveloper.GetSkillXp(DefaultSkills.Roguery));
            });
    }

    // Only the ghost bonus is announced, and each raider's own client is told its own gain.
    private static void AssertOnlyTheGhostBonusIsAnnounced(
        Raid raid, HideoutRogueryXpReward reward, float rolledXp, Dictionary<string, float> after)
    {
        foreach (var heroId in raid.RaiderIds)
        {
            var bonuses = raid.RaiderClients[heroId].InternalMessages.GetMessages<NetworkHideoutGhostBonusGained>();
            if (reward == HideoutRogueryXpReward.ClearedAsGhost)
            {
                var bonus = Assert.Single(bonuses);
                Assert.Equal(after[heroId] - raid.Before[heroId], bonus.Xp);
                Assert.Equal(rolledXp, bonus.BaseXp);
            }
            else
            {
                Assert.Empty(bonuses);
            }
        }
        Assert.Empty(raid.DefenderClient.InternalMessages.GetMessages<NetworkHideoutGhostBonusGained>());
    }
}
