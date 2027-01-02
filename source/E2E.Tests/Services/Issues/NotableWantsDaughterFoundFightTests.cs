using Common.Util;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Services.Locations;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;
using GameInterface.Services.Locations;
using HarmonyLib;
using Moq;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Exercise the owner's rollback between choosing a duel and receiving the server's decision.</summary>
public sealed class NotableWantsDaughterFoundFightTests : SettlementTestEnvironment
{
    public NotableWantsDaughterFoundFightTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void RefusedDuelRestoresTheCompanionsTeamAndTheRoguesHealth()
    {
        var (instance, _) = CreateSettlement("A");
        var owner = EnterLocation(Clients.First(), instance);
        var (_, characterId) = CreateHeroCharacter();
        var companion = SpawnCompanion(owner, characterId, Vec3.Zero);
        var rogue = SpawnNpc(owner, CreateRegisteredObject<CharacterObject>(), new Vec3(2f, 0f, 0f), Vec2.Forward);
        var fight = new Mock<ILocationFight>();
        var harmony = new Harmony($"daughter-duel-{Guid.NewGuid()}");
        try
        {
            // The fixture reads teams from the mirror, but SetTeam otherwise writes to the native engine.
            harmony.Patch(AccessTools.Method(typeof(Agent), nameof(Agent.SetTeam)),
                prefix: new HarmonyMethod(typeof(NotableWantsDaughterFoundFightTests), nameof(SetMirrorTeam)));
            owner.Instance.Call(() =>
            {
                var player = ((CharacterObject)owner.PlayerAgent.Character).HeroObject;
                using var scope = new MainHeroSubstitutionScope(player, player.PartyBelongedTo);
                using (new AllowedThread()) ((CharacterObject)companion.Character).HeroObject.CompanionOf = player.Clan;
                var quest = ObjectHelper.SkipConstructor<Quest>();
                quest._rogueAgent = rogue;
                var team = companion.Team;
                var health = rogue.Health;

                using var setup = new NotableWantsDaughterFoundFight();
                Assert.True(setup.Prepare(quest, fight.Object, duel: true));
                GetAgentState(companion).Team = owner.Mission.AttackerTeam.Shell;
                rogue.Health = health / 2;
                Assert.NotSame(team, companion.Team);

                fight.Raise(f => f.StartRefused += null, (MissionFightHandler.OnFightEndDelegate)quest.StartConversationAfterFight);

                Assert.Same(team, companion.Team);
                Assert.Equal(health, rogue.Health);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static bool SetMirrorTeam(Agent __instance, Team team)
    {
        if (!AgentMirror.TryGet(__instance, out var mirror)) return true;
        mirror.Team = team;
        return false;
    }
}
