using Coop.Api.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.ObjectManager;
using Missions;
using Missions.Battles;
using Missions.Messages;
using Moq;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TaleWorlds.Core;
using Xunit;

namespace Coop.Tests.Missions.Battles;

/// <summary>Late replays affect both the initial recovery count and the waiting crew checked each tick.</summary>
public class ReinforcementFielderLateReplayTests
{
    [Fact]
    public void CountMissingTroops_CountsAReplayOnceAndExcludesPendingDeathsAndCharactersWithNoSurvivors()
    {
        var replay = new CasualtyAttribution("party", 1, "recruit");
        var pendingDeath = new CasualtyAttribution("party", 2, null);
        // The rebuilt roster has new seeds for every troop.
        var roster = new[] { (3, "recruit", true), (4, "recruit", true), (5, "archer", false) };

        var (needed, unavailable, active, live) = ReinforcementFielder.CountMissingTroops(
            "party", new[] { replay, replay, pendingDeath }, roster);

        Assert.Equal(1, live);
        Assert.Equal(1, needed["recruit"]);
        Assert.Equal(0, needed["archer"]);
        Assert.True(unavailable.SetEquals(new[] { 1, 2, 5 }));
        Assert.True(active.SetEquals(new[] { 3, 4 }));
    }

    [Fact]
    public void CountFieldedHumans_ReservesOneSlotPerNewLiveAgentForItsPartyOwner()
    {
        const BattleSideEnum side = BattleSideEnum.Defender;
        BattleAgentSpawnData Replay(int seed) => new(Guid.NewGuid(), "recruit", default, side, 100f, "host",
            "returner", seed, null, default, null);
        var registered = Replay(1);
        var buffered = Replay(2);
        var pending = new[] { (registered, false), (buffered, false), (buffered.WithPosition(default), false), (Replay(3), true) };

        var counts = ReinforcementFielder.CountFieldedHumans(
            new[] { (side, "returner"), (BattleSideEnum.Attacker, "opponent") }, pending,
            id => id == registered.AgentId, (team, partyId) => team == side && partyId == "returner");

        Assert.Equal((Defenders: 2, Attackers: 1, OwnedDefenders: 2, OwnedAttackers: 0, Buffered: 1), counts);
    }

    // A waiting batch reads the agent registry once, not once per troop, so a large recovery doesn't scale with agents per troop.
    [Fact]
    public void RemoveLateReplayed_EnumeratesTheRegistryOncePerBatch()
    {
        var registry = new Mock<INetworkAgentRegistry>();
        registry.Setup(r => r.GetControllerIds()).Returns(new[] { "host" });
        registry.Setup(r => r.GetAgents("host")).Returns(Array.Empty<CoopAgentInfo>());
        var component = new Mock<ICoopMissionComponent>();
        component.SetupGet(c => c.AgentRegistry).Returns(registry.Object);
        using var fielder = new ReinforcementFielder(Mock.Of<IMessageBroker>(), Mock.Of<IObjectManager>(), component.Object,
            Mock.Of<IBattleSession>(), Mock.Of<IBattleDeploymentCoordinator>(), Mock.Of<IAgentFormationAssigner>(),
            Mock.Of<ICasualtyAttributionMap>(), Mock.Of<IBattleAgentBudget>(), Mock.Of<IBattleTeamResolver>(),
            () => Array.Empty<(BattleAgentSpawnData, bool)>());
        var waiting = new List<CoopAgentOrigin> { Origin(), Origin(), Origin() };

        fielder.RemoveLateReplayed(waiting);

        Assert.Equal(3, waiting.Count);
        registry.Verify(r => r.GetControllerIds(), Times.Once);
        registry.Verify(r => r.GetAgents("host"), Times.Once);
    }

    // A recovered origin with no descriptor or party; only the batch's registry reads matter here.
    private static CoopAgentOrigin Origin() => (CoopAgentOrigin)RuntimeHelpers.GetUninitializedObject(typeof(CoopAgentOrigin));
}
