using Common;
using Common.Util;
using GameInterface.Services.Entity;
using Missions;
using Missions.Agents.Handlers;
using Missions.Agents.Messages;
using Moq;
using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace Coop.Tests.Missions.Agents;

public class DeathDropTrackerTests
{
    private const EquipmentIndex Slot = EquipmentIndex.Weapon0;
    private readonly Guid victimId = Guid.NewGuid();
    private readonly Mock<INetworkAgentRegistry> registry = new();
    private readonly DeathDropTracker tracker;

    public DeathDropTrackerTests() => tracker = new DeathDropTracker(registry.Object);

    [Fact]
    public void VictimDeletion_DropsOnlyThatVictimsWaitingDrops()
    {
        Guid otherVictimId = Guid.NewGuid();
        tracker.Expect(CasualtyDrop(victimId));
        tracker.Expect(CasualtyDrop(otherVictimId));

        registry.Raise(r => r.CosmeticAgentForgotten += null, victimId);
        DrainGameThread();

        Assert.False(tracker.TryTake(victimId, Slot, out _));
        Assert.True(tracker.TryTake(otherVictimId, Slot, out _));
    }

    [Fact]
    public void CasualtyDrop_IsAwaitedUnlessItsVictimWasDeletedAndNotRegisteredAgain()
    {
        var agents = new NetworkAgentRegistry(Mock.Of<IControllerIdProvider>());
        Agent victim = ObjectHelper.SkipConstructor<Agent>();
        Assert.True(agents.TryRegisterAgent("peer", victimId, victim));
        using var waits = new DeathDropTracker(agents);
        Guid unspawned = Guid.NewGuid();
        waits.Expect(CasualtyDrop(unspawned));
        Assert.True(waits.TryTake(unspawned, Slot, out _));

        Assert.True(agents.RemoveAgent(victimId));
        agents.ForgetCosmeticAgent(victim);
        DrainGameThread();
        waits.Expect(CasualtyDrop(victimId));
        Assert.False(waits.TryTake(victimId, Slot, out _));

        Assert.True(agents.TryRegisterAgent("peer", victimId, victim));
        waits.Expect(CasualtyDrop(victimId));
        Assert.True(waits.TryTake(victimId, Slot, out _));
    }

    [Fact]
    public void CasualtyDrop_IsNotAwaitedOnceAnotherAgentRegistersUnderItsVictimsId()
    {
        AssertWaitEndsWhenReplaced((agents, _) =>
            Assert.True(agents.TryRegisterAgent("peer", victimId, ObjectHelper.SkipConstructor<Agent>())));
    }

    [Fact]
    public void CasualtyDrop_IsNotAwaitedOnceItsVictimRegistersUnderANewId()
    {
        AssertWaitEndsWhenReplaced((agents, victim) =>
            Assert.True(agents.TryRegisterAgent("peer", Guid.NewGuid(), victim)));
    }

    // The victim deregisters with its casualty drop awaited, then a new registration takes its id or its agent.
    private void AssertWaitEndsWhenReplaced(Action<NetworkAgentRegistry, Agent> register)
    {
        var agents = new NetworkAgentRegistry(Mock.Of<IControllerIdProvider>());
        Agent victim = ObjectHelper.SkipConstructor<Agent>();
        Assert.True(agents.TryRegisterAgent("peer", victimId, victim));
        using var waits = new DeathDropTracker(agents);
        Assert.True(agents.RemoveAgent(victimId));
        waits.Expect(CasualtyDrop(victimId));

        register(agents, victim);
        DrainGameThread();

        Assert.False(waits.TryTake(victimId, Slot, out _));
    }

    // The registry events queue the tracker's work through GameThread.RunSafe.
    private static void DrainGameThread() => GameThread.Run(() => { }, blocking: true);

    private static NetworkWeaponDropped CasualtyDrop(Guid agentId) =>
        new(Guid.NewGuid(), agentId, Slot, Guid.NewGuid(), "owner", "arrows", null, null, 1, default, default, 0,
            false, 0f, null, false, isCasualtyDrop: true);
}
