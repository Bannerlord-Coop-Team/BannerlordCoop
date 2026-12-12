using HarmonyLib;
using Missions.Battles;
using Moq;
using System.Runtime.CompilerServices;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace Coop.Tests.Missions.Battles;

[Collection("Mission.Current")]
public class BattleTeamResolverTests
{
    private static readonly object Main = new object();
    private static readonly object Ally = new object();
    private static readonly object Other = new object();

    [Fact]
    public void ResolveReinforcementTeam_OnlySplitsIndependentTroopsOnThePlayersSide()
    {
        using var mission = new MissionCurrentScope();
        var teams = new Mission.TeamCollection(mission.Instance);
        AccessTools.Property(typeof(Mission), nameof(Mission.Teams)).SetValue(mission.Instance, teams);
        var player = (Team)RuntimeHelpers.GetUninitializedObject(typeof(Team));
        var enemy = (Team)RuntimeHelpers.GetUninitializedObject(typeof(Team));
        var ally = (Team)RuntimeHelpers.GetUninitializedObject(typeof(Team));
        AccessTools.Field(typeof(Mission.TeamCollection), "_playerTeam").SetValue(teams, player);
        var independent = Mock.Of<IAgentOriginBase>();
        var commanded = Mock.Of<IAgentOriginBase>(origin => origin.IsUnderPlayersCommand);

        Assert.Same(player, ReinforcementFielder.ResolveReinforcementTeam(player, independent));

        AccessTools.Property(typeof(Mission.TeamCollection), nameof(teams.PlayerAlly)).SetValue(teams, ally);
        Assert.Same(enemy, ReinforcementFielder.ResolveReinforcementTeam(enemy, independent));
        Assert.Same(player, ReinforcementFielder.ResolveReinforcementTeam(player, commanded));
        Assert.Same(ally, ReinforcementFielder.ResolveReinforcementTeam(player, independent));
    }

    [Fact]
    public void Choose_OwnRecord_UsesTheSideMainTeam()
    {
        Assert.Same(Main, BattleTeamResolver.Choose(Main, Ally, Main, isOwn: true));
    }

    [Fact]
    public void Choose_AnotherOwnerOnOurSide_UsesTheAllyTeam()
    {
        Assert.Same(Ally, BattleTeamResolver.Choose(Main, Ally, Main, isOwn: false));
    }

    [Fact]
    public void Choose_AnotherOwnerOnTheOpposingSide_UsesThatSideMainTeam()
    {
        Assert.Same(Main, BattleTeamResolver.Choose(Main, Ally, Other, isOwn: false));
    }

    [Fact]
    public void Choose_TheHostsAiHullOnTheEnemySide_GoesToTheEnemyMainTeamOnAPeer()
    {
        var enemyMain = new object();
        var enemyAlly = new object();
        var playerTeam = new object();

        Assert.Same(enemyMain, BattleTeamResolver.Choose(enemyMain, enemyAlly, playerTeam, isOwn: false));
    }

    [Fact]
    public void Choose_AnotherOwnerOnOurSideWithoutAllyTeam_Waits()
    {
        Assert.Null(BattleTeamResolver.Choose(Main, null, Main, isOwn: false));
    }
}
