using Common;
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
    public void CasualtyDrop_OfAVictimNotYetSpawned_WaitsForItsNativeCopy()
    {
        tracker.Expect(CasualtyDrop(victimId));

        Assert.True(tracker.TryTake(victimId, Slot, out _));
    }

    [Fact]
    public void CasualtyDrop_AfterTheVictimsNativeCopyWasDeleted_IsNotWaitedFor()
    {
        ForgetVictim();

        tracker.Expect(CasualtyDrop(victimId));

        Assert.False(tracker.TryTake(victimId, Slot, out _));
    }

    [Fact]
    public void CasualtyDrop_OfADeletedVictimWhoseIdIsRegisteredAgain_WaitsForItsNativeCopy()
    {
        ForgetVictim();
        Agent? agent = null;
        registry.Setup(r => r.TryGetCosmeticAgent(victimId, out agent)).Returns(true);

        tracker.Expect(CasualtyDrop(victimId));

        Assert.True(tracker.TryTake(victimId, Slot, out _));
    }

    [Fact]
    public void RegistryReset_ForgetsDeletedVictims()
    {
        ForgetVictim();

        registry.Raise(r => r.AgentsCleared += null);
        DrainGameThread();
        tracker.Expect(CasualtyDrop(victimId));

        Assert.True(tracker.TryTake(victimId, Slot, out _));
    }

    [Fact]
    public void VictimDeletion_DropsOnlyThatVictimsWaitingDrops()
    {
        Guid otherVictimId = Guid.NewGuid();
        tracker.Expect(CasualtyDrop(victimId));
        tracker.Expect(CasualtyDrop(otherVictimId));

        ForgetVictim();

        Assert.False(tracker.TryTake(victimId, Slot, out _));
        Assert.True(tracker.TryTake(otherVictimId, Slot, out _));
    }

    [Fact]
    public void CasualtyDrops_OfOneVictimInTwoSlots_AreTakenBySlot()
    {
        const EquipmentIndex OtherSlot = EquipmentIndex.Weapon1;
        NetworkWeaponDropped first = CasualtyDrop(victimId);
        NetworkWeaponDropped second = CasualtyDrop(victimId, OtherSlot);
        tracker.Expect(first);
        tracker.Expect(second);

        Assert.True(tracker.TryTake(victimId, OtherSlot, out var takenSecond));
        Assert.Same(second, takenSecond);
        Assert.True(tracker.TryTake(victimId, Slot, out var takenFirst));
        Assert.Same(first, takenFirst);
        Assert.False(tracker.TryTake(victimId, OtherSlot, out _));
        Assert.False(tracker.TryTake(victimId, Slot, out _));
    }

    private void ForgetVictim()
    {
        registry.Raise(r => r.CosmeticAgentForgotten += null, victimId);
        DrainGameThread();
    }

    // The registry events queue the tracker's work through GameThread.RunSafe.
    private static void DrainGameThread() => GameThread.Run(() => { }, blocking: true);

    private static NetworkWeaponDropped CasualtyDrop(Guid agentId, EquipmentIndex slot = Slot) =>
        new(Guid.NewGuid(), agentId, slot, Guid.NewGuid(), "owner", "arrows", null, null, 1, default, default, 0,
            false, 0f, null, false, isCasualtyDrop: true);
}
