using System.Linq;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents.Messages;
using Moq;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// Alley fights, brawls and prison breaks run <see cref="BattleAgentLogic"/> in a mission that has no
/// <see cref="MapEvent"/>, and a hero's hits there still have to earn combat xp on the server.
/// </summary>
public class SettlementFightHitRewardTests : MissionTestEnvironment
{
    private const string ThugCharacter = "settlement_fight_thug";

    private readonly string heroId;

    public SettlementFightHitRewardTests(ITestOutputHelper output) : base(output)
    {
        heroId = CreateRegisteredObject<Hero>();
        foreach (var instance in Clients.Prepend(Server))
            instance.Call(() => instance.CreateRegisteredObject<CharacterObject>(ThugCharacter));
    }

    [Fact]
    public void HeroHit_WithoutMapEvent_AwardsCombatXpOnServerOnce()
    {
        var skills = RunHit(heroAttacks: true);

        var call = Assert.Single(skills.Invocations, invocation => invocation.Method.Name == nameof(ISkillLevelingManager.OnCombatHit));
        Server.Call(() =>
        {
            Assert.Same(Server.GetRegisteredObject<Hero>(heroId).CharacterObject, call.Arguments[0]);
            Assert.Same(Server.GetRegisteredObject<CharacterObject>(ThugCharacter), call.Arguments[1]);
        });
    }

    [Fact]
    public void ThugHit_WithoutMapEvent_IsNotSent()
    {
        RunHit(heroAttacks: false);

        Assert.Single(Clients.First().InternalMessages.GetMessages<BattleHitReward>());
        Assert.Empty(Clients.First().NetworkSentMessages.GetMessages<NetworkBattleHitReward>());
    }

    /// <summary>Lands one blow in a client's mission and returns the server's skill leveling mock.</summary>
    private Mock<ISkillLevelingManager> RunHit(bool heroAttacks)
    {
        using var fixture = new MissionEngineFixture();
        var client = Clients.First();
        var skills = new Mock<ISkillLevelingManager>();
        ISkillLevelingManager original = null!;

        Server.Call(() =>
        {
            original = Campaign.Current.SkillLevelingManager;
            Campaign.Current.SkillLevelingManager = skills.Object;
        });

        try
        {
            client.Call(() =>
            {
                Assert.Null(MapEvent.PlayerMapEvent);

                var mission = fixture.CreateMission(client);
                mission.Shell.MissionBehaviors.Add(ObjectHelper.SkipConstructor<BattleAgentLogic>());

                var hero = SpawnFighter(mission, client.GetRegisteredObject<Hero>(heroId).CharacterObject, mission.AttackerTeam);
                var thug = SpawnFighter(mission, client.GetRegisteredObject<CharacterObject>(ThugCharacter), mission.DefenderTeam);
                var (attacker, victim) = heroAttacks ? (hero, thug) : (thug, hero);

                var blow = new Blow(attacker.Index)
                {
                    InflictedDamage = 30,
                    DamageType = DamageTypes.Blunt,
                    VictimBodyPart = BoneBodyPartType.Chest,
                    // The hit sound reads the native monster.
                    BlowFlag = BlowFlags.NoSound,
                };
                blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex = -1;
                AttackCollisionData collisionData = default;
                victim.RegisterBlow(blow, in collisionData);

                Assert.Equal(70f, victim.Health);
            });
        }
        finally
        {
            Server.Call(() => Campaign.Current.SkillLevelingManager = original);
        }

        return skills;
    }

    private static Agent SpawnFighter(MockMission mission, CharacterObject character, MockTeam team)
    {
        Agent agent = mission.SpawnAgent(new AgentBuildData(character)
            .Controller(AgentControllerType.AI)
            .Team(team.Shell));
        agent.HealthLimit = 100f;
        Assert.True(AgentMirror.TryGet(agent, out var mirror));
        // The constructor reads equipment the headless character doesn't have.
        var origin = ObjectHelper.SkipConstructor<SimpleAgentOrigin>();
        origin._troop = character;
        mirror.Origin = origin;
        // BattleAgentLogic's vanilla bodies run inside Harmony-patched methods.
        NativeAgentFields.Back(agent, mirror);
        return agent;
    }
}
