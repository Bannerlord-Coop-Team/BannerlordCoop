using Common.Messaging;
using Common.Util;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using Missions;
using Missions.Agents;
using Missions.Agents.Handlers;
using Missions.Agents.Messages;
using Missions.Agents.Packets;
using Missions.Agents.Patches;
using Missions.Battles;
using Missions.Messages;
using Missions.Missiles.Message;
using Moq;
using System.Reflection;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace E2E.Tests.Services.Missions;

public partial class MissileOutcomeTests
{
    private const short QuiverRounds = 24;
    private const short LargeBagExtraRounds = 5;
    private const short ResyncedPickups = 9; // One past the pending limit, which is when a client asks for a resync.
    private const short ResyncedRemainder = QuiverRounds - ResyncedPickups;
    private const EquipmentIndex CasualtySlot = EquipmentIndex.Weapon0;
    private const short ShieldHitPoints = 100;
    private const short DamagedShieldHitPoints = 40;

    [Theory]
    [InlineData(WeaponClass.OneHandedSword, 0)]
    [InlineData(WeaponClass.Arrow, QuiverRounds)]
    public void ReplicatedDeathDrop_SwapAfterIdentityResolution_UsesOwnerId(WeaponClass kind, short amount)
    {
        RunDeferredDeathDrop(kind, amount, (client, swap) =>
        {
            client.Drops.Tick(0f);
            swap();
        });
    }

    [Theory]
    [InlineData(WeaponClass.OneHandedSword, 0)]
    [InlineData(WeaponClass.Arrow, QuiverRounds)]
    public void ReplicatedDeathDrop_SwapBeforeIdentityResolution_WaitsForOwnerId(WeaponClass kind, short amount)
    {
        RunDeferredDeathDrop(kind, amount, (client, swap) =>
        {
            swap();
            Assert.Empty(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponPickedup>());
            client.Drops.Tick(0f);
        });
    }

    private void RunDeferredDeathDrop(WeaponClass kind, short amount, Action<Client, Action> act)
    {
        RunVictimDrop(kind, (client, _, native, drop) =>
        {
            client.Instance.Call(() => client.Mission.Shell.CurrentState = Mission.State.Initializing);
            client.Receive(drop);
            client.Instance.Call(() =>
            {
                ReplayDeath(client);
                var copy = native.DropWeapon(client, drop.EquipmentIndex);
                client.Mission.Shell.CurrentState = Mission.State.Continuing;
                client.Shooter.Equipment[drop.EquipmentIndex] = client.Weapon;
                act(client, () => TakeDrop(client, client.Shooter, copy, native));
                var pickup = Assert.Single(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponPickedup>());
                Assert.Equal(drop.WorldItemId, pickup.WorldItemId);
                Assert.Equal(amount, pickup.ResultingSlotAmount);
                Assert.Same(copy.WeaponCopy.Item, client.Shooter.Equipment[drop.EquipmentIndex].Item);
            });
        });
    }

    [Fact]
    public void ReplicatedDeathDrop_OwnerDropBeforeNativeDrop_LeavesOneItemToPickUp()
    {
        RunVictimDrop(WeaponClass.OneHandedSword, (client, _, native, drop) =>
        {
            client.Instance.Call(() => ReplayDeath(client));
            client.Receive(drop);
            PickUpAfterLateNativeDrop(client, native, drop, expectedSlotAmount: 0);
        });
    }

    // Each of the casualty's slots waits for its own late copy.
    [Fact]
    public void ReplicatedDeathDrop_OwnerDropsOfTwoSlotsBeforeNativeDrops_RemovesBothLateCopies()
    {
        const EquipmentIndex secondSlot = EquipmentIndex.Weapon1;
        RunVictimDrop(WeaponClass.OneHandedSword, (client, owner, native, drop) =>
        {
            MissionWeapon weapon = default;
            client.Instance.Call(() =>
            {
                weapon = client.Victim.Equipment[CasualtySlot];
                client.Victim.Equipment[secondSlot] = weapon;
                ReplayDeath(client);
            });
            NetworkWeaponDropped? second = null;
            owner.Instance.Call(() =>
            {
                owner.Victim.Equipment[secondSlot] = weapon;
                native.DropWeapon(owner, secondSlot);
                second = Assert.Single(owner.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropped>(),
                    message => message.EquipmentIndex == secondSlot);
            });
            client.Receive(drop);
            client.Receive(second!);
            PickUpAfterLateNativeDrop(client, native, drop, expectedSlotAmount: 0);
            AssertLateCopyRemoved(client, native, second!);
        });
    }

    // The drop waits for the mission, and the casualty flag must survive its aging so the late copy is still removed.
    [Fact]
    public void ReplicatedDeathDrop_DeferredUntilAfterDeath_RemovesLateNativeCopy()
    {
        RunVictimDrop(WeaponClass.OneHandedSword, (client, _, native, drop) =>
        {
            Assert.True(drop.IsCasualtyDrop);
            // A lifetime makes the drain rebuild the message with its time aged.
            client.Instance.Call(() => client.Mission.Shell.CurrentState = Mission.State.Initializing);
            client.Receive(WithLifeTime(drop, 60f));
            client.Instance.Call(() =>
            {
                Assert.False(client.Items.GetAll().ContainsKey(drop.WorldItemId));
                ReplayDeath(client);
                client.Mission.Shell.CurrentState = Mission.State.Continuing;
                client.Drops.Tick(0f);
            });
            PickUpAfterLateNativeDrop(client, native, drop, expectedSlotAmount: 0);
        });
    }

    private static NetworkWeaponDropped WithLifeTime(NetworkWeaponDropped drop, float remainingLifeTime) =>
        new(drop.DropId, drop.AgentId, drop.EquipmentIndex, drop.WorldItemId, drop.OriginControllerId,
            drop.ItemObjectId, drop.ItemModifierId, drop.BannerCode, drop.DataValue, drop.Position, drop.Rotation,
            drop.SpawnFlags, hasLifeTime: true, remainingLifeTime,
            drop.HasCurrentEquipment ? drop.CurrentEquipment : (AgentEquipmentData?)null, drop.IsCatchUp,
            drop.SiegeEquipmentGrant, drop.IsCasualtyDrop);

    // Another agent's pickup consumes the item before its owner drop arrives, while the victim is still registered
    // here. The drop empties the victim's slot, so its death replay drops no native copy to wait for.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplicatedDeathDrop_ConsumedBeforeOwnerDropWhileVictimHere_WaitsForNoNativeCopy(bool pickerHere)
    {
        RunVictimDrop(WeaponClass.OneHandedSword, (client, owner, native, drop) =>
        {
            Guid pickerId = Guid.NewGuid();
            NetworkWeaponPickedup pickup = ConsumeOnOwner(owner, native, drop, pickerId);
            // A picker known here records a slot transition, which sends the drop through the after-pickup path.
            if (pickerHere) client.Instance.Call(() => SpawnPicker(client, pickerId));
            client.Receive(pickup);
            client.Receive(drop);
            client.Instance.PumpGameThread();
            client.Instance.Call(() =>
            {
                Assert.True(client.Victim.Equipment[drop.EquipmentIndex].IsEmpty);
                ReplayDeath(client);
                Assert.False(client.DeathDrops.TryTake(client.VictimId, drop.EquipmentIndex, out _));
            });
        });
    }

    [Fact]
    public void ReplicatedDeathDrop_OwnerDropWhilePuppetBuffered_LeavesOneItemToPickUp()
    {
        RunVictimDrop(WeaponClass.OneHandedSword, (client, _, native, drop) =>
        {
            client.Instance.Call(() => ReplayBufferedDeath(client, () => client.Receive(drop)));
            PickUpAfterLateNativeDrop(client, native, drop, expectedSlotAmount: 0);
        }, bufferVictim: true);
    }

    [Fact]
    public void ReplicatedDeathDrop_OwnerDropBeforeDeathBroadcast_RemovesLateNativeCopy()
    {
        RunVictimDrop(WeaponClass.OneHandedSword, (client, _, native, drop) =>
        {
            client.Receive(drop);
            client.Instance.Call(() => ReplayBufferedDeath(client));
            PickUpAfterLateNativeDrop(client, native, drop, expectedSlotAmount: 0);
        }, bufferVictim: true);
    }

    [Fact]
    public void CasualtyDrop_IsAwaitedUnlessItsVictimWasDeletedAndNotRegisteredAgain()
    {
        RunClients((client, _, _) => client.Instance.Call(() =>
        {
            var agents = client.Instance.Resolve<INetworkAgentRegistry>();
            using var tracker = new DeathDropTracker(agents);
            Guid unspawned = Guid.NewGuid();
            tracker.Expect(CasualtyDrop(unspawned));
            Assert.True(tracker.TryTake(unspawned, CasualtySlot, out _));

            Assert.True(agents.RemoveAgent(client.VictimId));
            agents.ForgetCosmeticAgent(client.Victim);
            tracker.Expect(CasualtyDrop(client.VictimId));
            Assert.False(tracker.TryTake(client.VictimId, CasualtySlot, out _));

            Assert.True(agents.TryRegisterAgent("peer", client.VictimId, client.Victim));
            tracker.Expect(CasualtyDrop(client.VictimId));
            Assert.True(tracker.TryTake(client.VictimId, CasualtySlot, out _));
        }));
    }

    [Fact]
    public void CasualtyDrop_IsNotAwaitedOnceAnotherAgentRegistersUnderItsVictimsId()
    {
        RunReplacedCasualtyWait((agents, _, victimId) =>
        {
            Agent replacement = ObjectHelper.SkipConstructor<Agent>();
            Assert.True(agents.TryRegisterAgent("peer", victimId, replacement));
            Assert.True(agents.TryGetAgentInfo(victimId, out var info));
            Assert.Same(replacement, info.Agent);
        });
    }

    [Fact]
    public void CasualtyDrop_IsNotAwaitedOnceItsVictimRegistersUnderANewId()
    {
        RunReplacedCasualtyWait((agents, victim, _) =>
        {
            Guid newId = Guid.NewGuid();
            Assert.True(agents.TryRegisterAgent("peer", newId, victim));
            Assert.True(agents.TryGetAgentInfo(newId, out var info));
            Assert.Same(victim, info.Agent);
        });
    }

    // The victim deregisters with its casualty drop awaited, then a new registration takes its id or its agent.
    private void RunReplacedCasualtyWait(Action<INetworkAgentRegistry, Agent, Guid> register)
    {
        RunClients((client, _, _) => client.Instance.Call(() =>
        {
            var agents = client.Instance.Resolve<INetworkAgentRegistry>();
            using var tracker = new DeathDropTracker(agents);
            Assert.True(agents.RemoveAgent(client.VictimId));
            tracker.Expect(CasualtyDrop(client.VictimId));

            register(agents, client.Victim, client.VictimId);

            Assert.False(tracker.TryTake(client.VictimId, CasualtySlot, out _));
        }));
    }

    private static NetworkWeaponDropped CasualtyDrop(Guid agentId) => new(Guid.NewGuid(), agentId, CasualtySlot,
        Guid.NewGuid(), "peer", "enemy_drop", null, null, 0, Vec3.Zero, Mat3.Identity, 0, false, 0f, null, false,
        isCasualtyDrop: true);

    [Fact]
    public void ReplicatedDeathDrop_PartialPickupThenOwnerDrop_LateNativeDropLeavesOnlyRemainder()
    {
        RunVictimDrop(WeaponClass.Arrow, (client, _, native, drop) =>
        {
            client.Instance.Call(() =>
            {
                ReplayDeath(client);
                client.Broker.Publish(this, new WeaponPickupApplied(Guid.NewGuid(), drop.EquipmentIndex,
                    drop.WorldItemId, resultingWorldItemAmount: 7, worldItemConsumed: false, pickupId: Guid.NewGuid()));
            });
            client.Receive(drop);
            PickUpAfterLateNativeDrop(client, native, drop, expectedSlotAmount: 7);
        });
    }

    // The casualty's native copy is seen first, then the resynced partial pickups, then the owner drop. The copy still
    // holds the full quiver, so the owner drop discards it, leaves only the remainder and waits for no further copy.
    [Fact]
    public void ReplicatedDeathDrop_NativeCopyBeforePartialPickupsResynced_LeavesOnlyRemainder()
    {
        RunVictimDrop(WeaponClass.Arrow, (client, owner, native, drop) =>
        {
            SpawnedItemEntity? copy = null;
            client.Instance.Call(() =>
            {
                ReplayDeath(client);
                copy = native.DropWeapon(client, drop.EquipmentIndex);
            });
            ResyncPartialPickups(client, owner, drop);

            client.Receive(drop);
            client.Instance.PumpGameThread();
            client.Instance.Call(() =>
            {
                Assert.True(copy!.IsRemoved);
                Assert.False(client.DeathDrops.TryTake(client.VictimId, drop.EquipmentIndex, out _));
                AssertOnlyRemainderOnGround(client, native);
            });
        });
    }

    // As above, but the owner drop waits for the mission and its lifetime runs out, so the remainder is retired before
    // the drop applies. The copy still holds the full quiver and must be discarded, with no copy left to wait for.
    [Fact]
    public void ReplicatedDeathDrop_NativeCopyBeforePartialPickupsThenExpired_LeavesNoExpectation()
    {
        RunVictimDrop(WeaponClass.Arrow, (client, owner, native, drop) =>
        {
            SpawnedItemEntity? copy = null;
            client.Instance.Call(() =>
            {
                ReplayDeath(client);
                copy = native.DropWeapon(client, drop.EquipmentIndex);
            });
            ResyncPartialPickups(client, owner, drop);

            client.Instance.Call(() => client.Mission.Shell.CurrentState = Mission.State.Initializing);
            client.Receive(WithLifeTime(drop, 0f));
            client.Instance.Call(() =>
            {
                client.Mission.Shell.CurrentState = Mission.State.Continuing;
                client.Drops.Tick(0f);
                Assert.True(copy!.IsRemoved);
                Assert.False(client.DeathDrops.TryTake(client.VictimId, drop.EquipmentIndex, out _));
                Assert.DoesNotContain(client.Mission.Shell._missionObjects.OfType<SpawnedItemEntity>(),
                    item => IsOnGround(item) && item.WeaponCopy.Item == copy.WeaponCopy.Item);
            });
        });
    }

    // A living puppet still registered here drops its quiver natively before the resynced partial pickups and the owner
    // drop. The owner drop must discard that copy too, or both quivers stay on the ground.
    [Fact]
    public void ReplicatedDrop_PuppetNativeCopyBeforePartialPickupsResynced_LeavesOnlyRemainder()
    {
        RunVictimDrop(WeaponClass.Arrow, (client, owner, native, drop) =>
        {
            Assert.False(drop.IsCasualtyDrop);
            SpawnedItemEntity? copy = null;
            client.Instance.Call(() => copy = native.DropWeapon(client, drop.EquipmentIndex));
            ResyncPartialPickups(client, owner, drop);

            client.Receive(drop);
            client.Instance.PumpGameThread();
            client.Instance.Call(() =>
            {
                Assert.True(copy!.IsRemoved);
                AssertOnlyRemainderOnGround(client, native);
            });
        }, victimDies: false);
    }

    // Partial pickups reach this side before the owner drop, so the host's resync answer spawns the remainder first.
    // The owner drop then empties the slot of a victim still alive here, so no native copy of it will come.
    [Fact]
    public void ReplicatedDeathDrop_PartialPickupsResyncedBeforeOwnerDrop_WaitsForNoNativeCopy()
    {
        RunVictimDrop(WeaponClass.Arrow, (client, owner, native, drop) =>
        {
            ResyncPartialPickups(client, owner, drop);
            client.Instance.Call(() => Assert.False(client.Victim.Equipment[drop.EquipmentIndex].IsEmpty));

            client.Receive(drop);
            client.Instance.PumpGameThread();
            client.Instance.Call(() =>
            {
                Assert.True(client.Victim.Equipment[drop.EquipmentIndex].IsEmpty);
                ReplayDeath(client);
                Assert.False(client.DeathDrops.TryTake(client.VictimId, drop.EquipmentIndex, out _));
                AssertOnlyRemainderOnGround(client, native);
            });
        });
    }

    // The owner's partial pickups reach the client before the owner drop, past the pending limit, so the client asks
    // the host for a resync and the answer spawns the remainder.
    private static void ResyncPartialPickups(Client client, Client owner, NetworkWeaponDropped drop)
    {
        owner.Instance.Call(() =>
        {
            owner.Drops.ConfigureLocalHostProvider(() => true);
            Assert.True(owner.Items.TryGet(drop.WorldItemId, out var quiver));
            const EquipmentIndex slot = EquipmentIndex.Weapon0;
            for (short taken = 1; taken <= ResyncedPickups; taken++)
            {
                // Each picker's quiver has one round of room, so the pickup takes exactly one round from the stack.
                Agent picker = SpawnPicker(owner, Guid.NewGuid());
                var before = new MissionWeapon(quiver.WeaponCopy.Item, null, null) { Amount = QuiverRounds - 1 };
                var after = new MissionWeapon(quiver.WeaponCopy.Item, null, null) { Amount = QuiverRounds };
                picker.Equipment[slot] = after;
                owner.Broker.Publish(picker, new WeaponPickedup(picker, quiver, slot, after.Item, null, null,
                    new AgentEquipmentData(slot, EquipmentIndex.None, 0),
                    previousSlotAmount: QuiverRounds - 1,
                    previousWorldItemAmount: (short)(QuiverRounds - taken + 1),
                    resultingSlotAmount: QuiverRounds,
                    resultingWorldItemAmount: (short)(QuiverRounds - taken),
                    worldItemConsumed: false,
                    resultingSlotWeapon: after,
                    previousSlotWeapon: before,
                    pickupId: Guid.NewGuid()));
            }
        });
        foreach (var pickup in owner.Network.NetworkSentMessages.GetMessages<NetworkWeaponPickedup>())
            client.Receive(pickup);
        client.Instance.PumpGameThread();

        NetworkWeaponDropResyncRequest? request = null;
        client.Instance.Call(() =>
        {
            Assert.False(client.Items.TryGet(drop.WorldItemId, out _));
            request = Assert.Single(
                client.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropResyncRequest>());
        });
        owner.Receive(request!);
        owner.Instance.PumpGameThread();
        NetworkWeaponDropStateResponse? response = null;
        owner.Instance.Call(() => response =
            Assert.Single(owner.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropStateResponse>()));
        client.Receive(response!);
        client.Instance.PumpGameThread();
        client.Instance.Call(() =>
        {
            Assert.True(client.Items.TryGet(drop.WorldItemId, out var resynced));
            Assert.Equal(ResyncedRemainder, resynced.WeaponCopy.Amount);
        });
    }

    // One registered item holds the resynced remainder and no second quiver lies on the ground; the shooter takes it.
    private static void AssertOnlyRemainderOnGround(Client client, NativeFixture native)
    {
        var remaining = Assert.Single(client.Items.GetAll()).Value;
        // The registry keeps one item per id, so a second live quiver would only show in the scene.
        Assert.Same(remaining, Assert.Single(client.Mission.Shell._missionObjects.OfType<SpawnedItemEntity>(),
            item => IsOnGround(item) && item.WeaponCopy.Item == remaining.WeaponCopy.Item));
        Assert.Equal(ResyncedRemainder, remaining.WeaponCopy.Amount);
        TakeDrop(client, client.Shooter, remaining, native);
    }

    private static void PickUpAfterLateNativeDrop(Client client, NativeFixture native, NetworkWeaponDropped drop,
        short expectedSlotAmount)
    {
        client.Instance.Call(() => Assert.True(client.Items.TryGet(drop.WorldItemId, out _)));
        AssertLateCopyRemoved(client, native, drop);
        client.Instance.Call(() =>
        {
            Assert.True(client.Items.TryGet(drop.WorldItemId, out var canonical));
            Assert.True(IsOnGround(canonical));
            TakeDrop(client, client.Shooter, canonical, native);
            var pickup = Assert.Single(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponPickedup>());
            Assert.Equal(drop.WorldItemId, pickup.WorldItemId);
            Assert.Equal(expectedSlotAmount, pickup.ResultingSlotAmount);
        });
    }

    private static void AssertLateCopyRemoved(Client client, NativeFixture native, NetworkWeaponDropped drop)
    {
        SpawnedItemEntity? copy = null;
        client.Instance.Call(() =>
        {
            copy = native.DropWeapon(client, drop.EquipmentIndex);
            // The handler removes the duplicate a frame later, outside the engine's drop callback.
            Assert.False(copy.IsRemoved);
        });
        client.Instance.PumpGameThread();
        client.Instance.Call(() =>
        {
            Assert.True(copy!.IsRemoved);
            Assert.False(client.Drops.IsWorldItemIdentityPending(copy));
        });
    }

    [Fact]
    public void ReplicatedDeathDrop_NativeCopyAfterConsumedPickup_IsRemoved()
    {
        RunWinningPickup((client, native, drop, pickup) =>
        {
            client.Receive(pickup);
            client.Receive(drop);
            AssertLateCopyRemoved(client, native, drop);
        });
    }

    // The picker is not registered here, so no slot transition is recorded and the drop takes the retired path, not
    // the after-pickup one. The death replayed first, so the victim's slot is left alone and its copy can still come.
    [Fact]
    public void ReplicatedDeathDrop_NativeCopyAfterConsumedPickup_PickerNotHere_IsRemoved()
    {
        RunVictimDrop(WeaponClass.OneHandedSword, (client, owner, native, drop) =>
        {
            NetworkWeaponPickedup pickup = ConsumeOnOwner(owner, native, drop, Guid.NewGuid());
            client.Instance.Call(() => ReplayDeath(client));
            client.Receive(pickup);
            client.Receive(drop);
            AssertLateCopyRemoved(client, native, drop);
        });
    }

    [Fact]
    public void ReplicatedDeathDrop_NativeCopyBeforeConsumedPickup_IsRemoved()
    {
        RunWinningPickup((client, native, drop, pickup) =>
        {
            SpawnedItemEntity? copy = null;
            client.Instance.Call(() => copy = native.DropWeapon(client, drop.EquipmentIndex));
            client.Receive(pickup);
            client.Receive(drop);
            client.Instance.Call(() => Assert.True(copy!.IsRemoved));
        });
    }

    // The shooter drops a weapon it took off the casualty's native copy before the copy's identity came. The pickup is
    // taken back with the drop, so when a peer wins the copy the weapon is not on the ground twice.
    [Fact]
    public void ReplicatedDeathDrop_LostPickupOfNativeCopyDroppedBeforeIdentity_LeavesNoSecondWeapon()
    {
        RunWinningPickup((client, native, drop, pickup) =>
        {
            SpawnedItemEntity? dropped = null;
            client.Instance.Call(() =>
            {
                TakeDrop(client, client.Shooter, native.DropWeapon(client, drop.EquipmentIndex), native);
                dropped = native.DropWeapon(client, EquipmentIndex.Weapon0, client.Shooter);
            });
            client.Instance.PumpGameThread();
            client.Receive(pickup);
            client.Receive(drop);
            client.Instance.Call(() =>
            {
                Assert.Empty(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropped>());
                Assert.False(IsOnGround(dropped!));
                Assert.False(client.Items.TryGetId(dropped!, out _));
            });
        });
    }

    // A broken shield leaves its slot without a drop, so one slot can take two pending pickups. Its drop takes back the
    // latest, whatever order the candidates come in.
    [Fact]
    public void DroppedPendingPickup_IsTheLatestByItsAgentIntoItsSlot()
    {
        Agent picker = ObjectHelper.SkipConstructor<Agent>();
        Agent other = ObjectHelper.SkipConstructor<Agent>();
        var arrows = MissileShotReplayTests.CreateItem("pending_pickup_arrows", WeaponClass.Arrow, WeaponFlags.Consumable,
            usingTableau: false);
        arrows.PrimaryWeapon.MaxDataValue = QuiverRounds;
        var full = new MissionWeapon(arrows, null, null);
        WeaponDropHandler.ObservedDrop Pending(Agent agent, EquipmentIndex slot, long order, short previousAmount = 0)
        {
            MissionWeapon previous = previousAmount == 0
                ? default
                : new MissionWeapon(arrows, null, null) { Amount = previousAmount };
            var observed = new WeaponDropHandler.ObservedDrop(agent, slot, full, null);
            observed.RecordPendingPickup(new WeaponPickedup(agent, null, slot, arrows, null, null, default,
                previousSlotAmount: previousAmount,
                previousWorldItemAmount: full.Amount,
                resultingSlotAmount: full.Amount,
                resultingWorldItemAmount: 0,
                worldItemConsumed: true,
                resultingSlotWeapon: full,
                previousSlotWeapon: previous), order);
            return observed;
        }

        var earlier = Pending(picker, EquipmentIndex.Weapon0, 1);
        var latest = Pending(picker, EquipmentIndex.Weapon0, 2);
        var takenBack = Pending(picker, EquipmentIndex.Weapon0, 3);
        takenBack.HasPendingPickup = false;
        var refill = Pending(picker, EquipmentIndex.Weapon0, 4, previousAmount: 1);
        Assert.True(refill.PendingPickup.StackedOntoSlot);
        var candidates = new[]
        {
            earlier, latest, takenBack, refill,
            Pending(other, EquipmentIndex.Weapon0, 5), Pending(picker, EquipmentIndex.Weapon1, 6)
        };

        foreach (var order in new[] { candidates, candidates.AsEnumerable().Reverse() })
            Assert.Same(latest, WeaponDropHandler.SelectDroppedPendingPickup(order, picker, EquipmentIndex.Weapon0));
    }

    // A refill's drop also holds the shooter's own rounds, so it goes out at once instead of being taken back.
    // Accepted limit, as at base: if a peer wins the copy, the refilled rounds stay on the ground.
    [Fact]
    public void ReplicatedDeathDrop_RefillFromNativeCopyDroppedBeforeIdentity_SendsTheDropAtOnce()
    {
        RunWinningPickup((client, native, drop, pickup) =>
        {
            client.Instance.Call(() =>
            {
                SpawnedItemEntity copy = native.DropWeapon(client, drop.EquipmentIndex);
                var own = new MissionWeapon(copy.WeaponCopy.Item, null, null) { Amount = 1 };
                var refilled = new MissionWeapon(copy.WeaponCopy.Item, null, null);
                client.Shooter.Equipment[EquipmentIndex.Weapon0] = refilled;
                client.Broker.Publish(client.Shooter, new WeaponPickedup(client.Shooter, copy, EquipmentIndex.Weapon0,
                    copy.WeaponCopy.Item, null, null,
                    new AgentEquipmentData(EquipmentIndex.Weapon0, EquipmentIndex.None, 0),
                    previousSlotAmount: own.Amount,
                    previousWorldItemAmount: QuiverRounds,
                    resultingSlotAmount: refilled.Amount,
                    resultingWorldItemAmount: (short)(QuiverRounds - (refilled.Amount - own.Amount)),
                    worldItemConsumed: false,
                    resultingSlotWeapon: refilled,
                    previousSlotWeapon: own,
                    pickupId: Guid.NewGuid()));
                native.DropWeapon(client, EquipmentIndex.Weapon0, client.Shooter);
                Assert.Single(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropped>());
            });
            client.Receive(pickup);
            client.Receive(drop);
        }, WeaponClass.Arrow);
    }

    // The shooter takes the casualty's native copy before its identity comes, then swaps it for an identical sword
    // that has one. The copy's pickup is taken back with its drop, so only the swap goes out, the sword stays in the
    // slot and the copy returns with its owner's drop.
    [Fact]
    public void ReplicatedDeathDrop_PickupOfNativeCopySwappedBeforeIdentity_SendsOnlyTheSwap()
    {
        RunVictimDrop(WeaponClass.OneHandedSword, (client, owner, native, drop) =>
        {
            SpawnedItemEntity? dropped = null;
            Guid swappedInId = Guid.NewGuid();
            client.Instance.Call(() =>
            {
                ReplayDeath(client);
                TakeDrop(client, client.Shooter, native.DropWeapon(client, drop.EquipmentIndex), native);
                var swappedIn = (SpawnedItemEntity)native.AddParent(client, 93, MatrixFrame.Identity, runtime: true,
                    worldItem: true);
                swappedIn._weapon = client.Shooter.Equipment[EquipmentIndex.Weapon0];
                client.Items.Register(swappedInId, swappedIn);
                // Vanilla drops the slot's weapon before it equips the new one.
                dropped = native.DropWeapon(client, EquipmentIndex.Weapon0, client.Shooter);
                TakeDrop(client, client.Shooter, swappedIn, native);
            });
            client.Instance.PumpGameThread();
            client.Receive(drop);
            client.Instance.Call(() =>
            {
                Assert.Empty(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropped>());
                var swap = Assert.Single(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponPickedup>());
                Assert.Equal(swappedInId, swap.WorldItemId);
                Assert.False(client.Shooter.Equipment[EquipmentIndex.Weapon0].IsEmpty);
                Assert.False(IsOnGround(dropped!));
                Assert.False(client.Items.TryGetId(dropped!, out _));
                Assert.True(client.Items.TryGet(drop.WorldItemId, out var returned));
                Assert.True(IsOnGround(returned));
                client.Shooter.Equipment[EquipmentIndex.Weapon0] = default;
                TakeDrop(client, client.Shooter, returned, native);
            });
        });
    }

    // Vanilla OnItemPickup picks the slot and makes the swap; Coop must not count it as a refill when it rolls it back.
    [Fact]
    public void ReplicatedDeathDrop_LargeBagSwapForFullQuiver_KeepsOnlyTheOldQuiverOnGround()
    {
        ItemModifier largeBag;
        using (new AllowedThread()) largeBag = new ItemModifier { StringId = "large_bag_arrows" };
        largeBag.StackCount = LargeBagExtraRounds;
        var sword = MissileShotReplayTests.CreateItem("missile_outcome_sword", WeaponClass.OneHandedSword,
            WeaponFlags.MeleeWeapon, usingTableau: false);
        RunWinningPickup((client, native, drop, pickup) =>
        {
            SpawnedItemEntity? copy = null;
            MissionWeapon fullQuiver = default;
            client.Instance.Call(() =>
            {
                native.EnableVanillaPickup(client);
                copy = native.DropWeapon(client, drop.EquipmentIndex);
                Assert.Same(largeBag, copy.WeaponCopy.ItemModifier);
                Assert.Equal(QuiverRounds + LargeBagExtraRounds, copy.WeaponCopy.Amount);
                fullQuiver = new MissionWeapon(copy.WeaponCopy.Item, null, null);
                Assert.Equal(QuiverRounds, fullQuiver.Amount);
                Assert.Equal(QuiverRounds, fullQuiver.ModifiedMaxAmount);
                // Every other slot is taken too, so the only room vanilla can make is by dropping the full quiver.
                client.Shooter.Equipment[EquipmentIndex.Weapon0] = fullQuiver;
                for (var slot = EquipmentIndex.Weapon1; slot < EquipmentIndex.ExtraWeaponSlot; slot++)
                    client.Shooter.Equipment[slot] = new MissionWeapon(sword, null, null);

                WeaponPickedup swap = client.PickUpAsVanilla(client.Shooter, copy);

                Assert.Equal(EquipmentIndex.Weapon0, swap.EquipmentIndex);
                Assert.Equal(fullQuiver.Amount, swap.PreviousSlotAmount);
                Assert.Same(fullQuiver.Item, swap.PreviousSlotWeapon.Item);
                Assert.Null(swap.PreviousSlotWeapon.ItemModifier);
                Assert.Equal(copy.WeaponCopy.Amount, swap.ResultingSlotAmount);
                Assert.Same(largeBag, swap.ResultingSlotWeapon.ItemModifier);
                Assert.True(swap.WorldItemConsumed);
                Assert.Same(largeBag, client.Shooter.Equipment[EquipmentIndex.Weapon0].ItemModifier);
                Assert.Equal(copy.WeaponCopy.Amount, client.Shooter.Equipment[EquipmentIndex.Weapon0].Amount);
                // Vanilla dropped the full quiver as a drop of its own, which Coop synced.
                var dropped = Assert.Single(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropped>());
                Assert.Equal(EquipmentIndex.Weapon0, dropped.EquipmentIndex);
                Assert.True(client.Items.TryGet(dropped.WorldItemId, out var oldQuiver));
                Assert.Null(oldQuiver.WeaponCopy.ItemModifier);
                Assert.Equal(fullQuiver.Amount, oldQuiver.WeaponCopy.Amount);
            });
            client.Receive(pickup);
            client.Receive(drop);
            client.Instance.Call(() =>
            {
                var replaced = Assert.Single(client.Items.GetAll()).Value;
                Assert.Null(replaced.WeaponCopy.ItemModifier);
                Assert.Equal(fullQuiver.Amount, replaced.WeaponCopy.Amount);
                Assert.True(IsOnGround(replaced));
                Assert.False(IsOnGround(copy!));
                Assert.False(client.Drops.IsWorldItemIdentityPending(copy));
                // The rollback records the shooter's equipment with the slot empty, not refilled by the old quiver.
                Assert.True(client.Shooter.Equipment[EquipmentIndex.Weapon0].IsEmpty);
                var agents = client.Instance.Resolve<INetworkAgentRegistry>();
                Assert.True(agents.TryGetAgentInfo(client.Shooter, out var shooterInfo));
                Assert.True(shooterInfo.TryGetAuthoritativeEquipment(out AgentEquipmentData recorded));
                Assert.Equal(new AgentEquipmentData(client.Shooter), recorded);
            });
        }, WeaponClass.Arrow, largeBag);
    }

    // A shield keeps its hit points in the field ammo uses for its amount, so a damaged shield swapped for a healthier
    // copy of the same item looks like a refill unless the rollback checks for ammo.
    [Fact]
    public void ReplicatedDeathDrop_DamagedShieldSwapForHealthierCopy_KeepsOnlyTheDamagedShieldOnGround()
    {
        var sword = MissileShotReplayTests.CreateItem("missile_outcome_sword", WeaponClass.OneHandedSword,
            WeaponFlags.MeleeWeapon, usingTableau: false);
        RunWinningPickup((client, native, drop, pickup) =>
        {
            SpawnedItemEntity? copy = null;
            client.Instance.Call(() =>
            {
                native.EnableVanillaPickup(client);
                copy = native.DropWeapon(client, drop.EquipmentIndex);
                Assert.Equal(ShieldHitPoints, copy.WeaponCopy.HitPoints);
                var damaged = new MissionWeapon(copy.WeaponCopy.Item, null, null) { HitPoints = DamagedShieldHitPoints };
                // The shooter wields the damaged shield and every other slot is taken, so vanilla swaps it out.
                client.Shooter.Equipment[EquipmentIndex.Weapon0] = damaged;
                for (var slot = EquipmentIndex.Weapon1; slot < EquipmentIndex.ExtraWeaponSlot; slot++)
                    client.Shooter.Equipment[slot] = new MissionWeapon(sword, null, null);
                native.OffhandSlots[client.Shooter] = EquipmentIndex.Weapon0;

                WeaponPickedup swap = client.PickUpAsVanilla(client.Shooter, copy);

                Assert.Equal(EquipmentIndex.Weapon0, swap.EquipmentIndex);
                Assert.Equal(DamagedShieldHitPoints, swap.PreviousSlotAmount);
                Assert.Equal(ShieldHitPoints, client.Shooter.Equipment[EquipmentIndex.Weapon0].HitPoints);
                var dropped = Assert.Single(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropped>());
                Assert.True(client.Items.TryGet(dropped.WorldItemId, out var damagedOnGround));
                Assert.Equal(DamagedShieldHitPoints, damagedOnGround.WeaponCopy.HitPoints);
            });
            client.Receive(pickup);
            client.Receive(drop);
            client.Instance.Call(() =>
            {
                var agents = client.Instance.Resolve<INetworkAgentRegistry>();
                Assert.True(agents.TryGetAgentInfo(pickup.AgentId, out var winner));
                Assert.Equal(ShieldHitPoints, winner.Agent.Equipment[drop.EquipmentIndex].HitPoints);
                Assert.True(client.Shooter.Equipment[EquipmentIndex.Weapon0].IsEmpty);
                var onGround = Assert.Single(client.Mission.Shell._missionObjects.OfType<SpawnedItemEntity>(),
                    item => IsOnGround(item) && item.WeaponCopy.Item == copy!.WeaponCopy.Item);
                Assert.Equal(DamagedShieldHitPoints, onGround.WeaponCopy.HitPoints);
            });
        }, WeaponClass.LargeShield);
    }

    // A stuck round refills a quiver with room; when a better ranked pickup of that missile wins, only the gained round
    // comes back off, on the picker's own client and on a client that applied the refill from the wire.
    [Fact]
    public void LostStuckMissileRefill_OfAQuiverWithRoom_TakesBackOnlyTheGainedRoundOnEveryClient()
    {
        const short RoundsBeforeRefill = QuiverRounds - 1;
        RunClients((shooter, peer, native) =>
        {
            ItemObject ammo = shooter.Weapon.Item;
            ammo.PrimaryWeapon.MaxDataValue = QuiverRounds;
            Guid rivalId = Guid.NewGuid();
            foreach (Client client in new[] { shooter, peer })
            {
                client.Instance.Call(() =>
                {
                    var quiver = new MissionWeapon(ammo, null, null) { Amount = RoundsBeforeRefill };
                    client.Victim.Equipment[EquipmentIndex.Weapon0] = quiver;
                    SpawnPicker(client, rivalId, "rival");
                });
            }

            // The stuck missile lands on both clients under one id.
            peer.Receive(shooter.Shoot());
            peer.Instance.Call(() => peer.Handler.DrainPendingShots());
            NetworkMissileOutcome? outcome = null;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(false));
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
                Assert.True(shooter.Items.TryGet(outcome.WorldItemId, out _));
            });
            peer.Receive(outcome!);

            // The peer's own player picks the round up through vanilla, which adds it to the quiver.
            NetworkWeaponPickedup? refill = null;
            peer.Instance.Call(() =>
            {
                native.EnableVanillaPickup(peer);
                Assert.True(peer.Items.TryGet(outcome!.WorldItemId, out var stuck));
                Assert.True(stuck.IsStuckMissile());
                Assert.Equal(1, stuck.WeaponCopy.Amount);

                WeaponPickedup local = peer.PickUpAsVanilla(peer.Victim, stuck);

                Assert.Equal(EquipmentIndex.Weapon0, local.EquipmentIndex);
                Assert.Equal(RoundsBeforeRefill, local.PreviousSlotAmount);
                Assert.Equal(QuiverRounds, local.ResultingSlotAmount);
                Assert.Equal(QuiverRounds, peer.Victim.Equipment[EquipmentIndex.Weapon0].Amount);
                refill = Assert.Single(peer.Network.NetworkSentMessages.GetMessages<NetworkWeaponPickedup>());
                Assert.True(refill.IsStuckMissile);
                Assert.True(refill.WorldItemConsumed);
                Assert.True(refill.StackedOntoSlot);
            });
            peer.Instance.PumpGameThread();

            // The shooter's client applies the refill before it hears of the better ranked pickup.
            shooter.Receive(refill!);
            shooter.Instance.PumpGameThread();
            shooter.Instance.Call(() =>
                Assert.Equal(QuiverRounds, shooter.Victim.Equipment[EquipmentIndex.Weapon0].Amount));

            // A third player's pickup of the same missile, ranked first, reaches both clients.
            var firstRankedPickupId = new Guid("00000000-0000-0000-0000-000000000001");
            var rivalPickup = new NetworkWeaponPickedup(rivalId, EquipmentIndex.Weapon0, refill!.WorldItemId,
                refill.ItemObjectId, null, null, new AgentEquipmentData(EquipmentIndex.Weapon0, EquipmentIndex.None, 0),
                previousSlotAmount: 0,
                previousWorldItemAmount: 1,
                resultingSlotAmount: 1,
                resultingWorldItemAmount: 0,
                worldItemConsumed: true,
                resultingSlotItemObjectId: refill.ItemObjectId,
                pickupId: firstRankedPickupId,
                isStuckMissile: true);
            foreach (Client client in new[] { peer, shooter })
            {
                client.Receive(rivalPickup);
                client.Instance.PumpGameThread();
                client.Instance.Call(() =>
                {
                    MissionWeapon quiver = client.Victim.Equipment[EquipmentIndex.Weapon0];
                    Assert.Same(ammo, quiver.Item);
                    Assert.Equal(RoundsBeforeRefill, quiver.Amount);
                    Assert.True(client.Instance.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(rivalId, out var rival));
                    Assert.Same(ammo, rival.Agent.Equipment[EquipmentIndex.Weapon0].Item);
                });
            }
        });
    }

    private void RunWinningPickup(Action<Client, NativeFixture, NetworkWeaponDropped, NetworkWeaponPickedup> act,
        WeaponClass kind = WeaponClass.OneHandedSword, ItemModifier? modifier = null)
    {
        RunVictimDrop(kind, (client, owner, native, drop) =>
        {
            Guid pickerId = Guid.NewGuid();
            NetworkWeaponPickedup pickup = ConsumeOnOwner(owner, native, drop, pickerId);
            Agent? winner = null;
            ItemObject? expected = null;
            client.Instance.Call(() =>
            {
                winner = SpawnPicker(client, pickerId);
                expected = client.Victim.Equipment[drop.EquipmentIndex].Item;
                ReplayDeath(client);
            });
            act(client, native, drop, pickup);
            client.Instance.Call(() =>
            {
                Assert.Same(expected, winner!.Equipment[drop.EquipmentIndex].Item);
                Assert.Empty(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponPickedup>());
                Assert.True(client.Shooter.Equipment[drop.EquipmentIndex].IsEmpty);
            });
        }, modifier: modifier);
    }

    // The owner's picker takes the death drop whole; returns the consuming pickup the owner sent.
    private static NetworkWeaponPickedup ConsumeOnOwner(Client owner, NativeFixture native, NetworkWeaponDropped drop,
        Guid pickerId)
    {
        NetworkWeaponPickedup? pickup = null;
        owner.Instance.Call(() =>
        {
            Assert.True(owner.Items.TryGet(drop.WorldItemId, out var item));
            TakeDrop(owner, SpawnPicker(owner, pickerId), item, native);
            pickup = Assert.Single(owner.Network.NetworkSentMessages.GetMessages<NetworkWeaponPickedup>());
            Assert.True(pickup.WorldItemConsumed);
        });
        owner.Instance.PumpGameThread();
        return pickup!;
    }

    [Fact]
    public void ReplicatedDeathBannerDrop_ObserverPairsTheBannerDuringDeathReplay()
    {
        RunVictimDrop(WeaponClass.Banner, (client, _, native, drop) =>
        {
            SpawnedItemEntity? observed = null;
            client.Instance.Call(() =>
            {
                ReplayDeath(client, () => observed = DropItem(client, drop.EquipmentIndex, native));
                Assert.True(client.Drops.IsWorldItemIdentityPending(observed));
            });
            client.Receive(drop);
            client.Instance.Call(() =>
            {
                Assert.True(client.Items.TryGet(drop.WorldItemId, out var paired));
                Assert.Same(observed, paired);
            });
        });
    }

    private void RunVictimDrop(WeaponClass kind, Action<Client, Client, NativeFixture, NetworkWeaponDropped> test,
        bool bufferVictim = false, ItemModifier? modifier = null, bool victimDies = true)
    {
        BattleSpawnGate.BeginBattle("missile-outcome-test");
        try
        {
            RunClients((client, owner, native) =>
            {
                native.EnableAgentDrops();
                var flags = kind switch
                {
                    WeaponClass.OneHandedSword => WeaponFlags.MeleeWeapon,
                    WeaponClass.Arrow => WeaponFlags.Consumable,
                    WeaponClass.LargeShield => WeaponFlags.HasHitPoints,
                    _ => default
                };
                var item = MissileShotReplayTests.CreateItem("enemy_drop", kind, flags, false);
                if (kind == WeaponClass.Arrow) item.PrimaryWeapon.MaxDataValue = QuiverRounds;
                if (kind == WeaponClass.LargeShield)
                {
                    item.PrimaryWeapon.MaxDataValue = ShieldHitPoints;
                    item.ItemFlags = ItemFlags.HeldInOffHand;
                }
                var weapon = new MissionWeapon(item, modifier, null);
                var slot = kind == WeaponClass.Banner ? EquipmentIndex.ExtraWeaponSlot : EquipmentIndex.Weapon0;
                NetworkWeaponDropped? drop = null;
                owner.Instance.Call(() =>
                {
                    Arm(owner, item, slot, weapon);
                    if (victimDies) KillAndDeregister(owner);
                    // Death drops a banner through Agent.DropItem; other gear goes through the native drop callback.
                    if (kind == WeaponClass.Banner) DropItem(owner, slot, native);
                    else native.DropWeapon(owner, slot);
                    drop = Assert.Single(owner.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropped>());
                    Assert.NotEqual(Guid.Empty, drop.WorldItemId);
                    Assert.Equal(slot, drop.EquipmentIndex);
                });
                client.Instance.Call(() => Arm(client, item, slot, weapon));
                test(client, owner, native, drop!);
                client.Instance.PumpGameThread();
                client.Instance.Call(() =>
                {
                    Assert.DoesNotContain(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropped>(),
                        message => message.AgentId == client.VictimId);
                    // The banner test leaves its paired copy registered; the others pick up or remove the item.
                    if (kind != WeaponClass.Banner) Assert.False(client.Items.GetAll().ContainsKey(drop!.WorldItemId));
                });
            }, realParenting: true, bufferVictim: bufferVictim);
        }
        finally { BattleSpawnGate.EndBattle(); }
    }

    private static void TakeDrop(Client client, Agent picker, SpawnedItemEntity copy, NativeFixture native)
    {
        var weapon = copy.WeaponCopy;
        const EquipmentIndex slot = EquipmentIndex.Weapon0;
        var previous = picker.Equipment[slot];
        if (!previous.IsEmpty)
        {
            var replaced = native.DropWeapon(client, slot, picker);
            var sent = Assert.Single(client.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropped>());
            Assert.True(client.Items.TryGet(sent.WorldItemId, out var registered));
            Assert.Same(replaced, registered);
        }
        picker.Equipment[slot] = weapon;
        client.Broker.Publish(picker, new WeaponPickedup(picker, copy, slot, weapon.Item, null, null,
            new AgentEquipmentData(slot, EquipmentIndex.None, 0),
            previousSlotAmount: previous.IsEmpty ? (short)0 : previous.Amount,
            previousWorldItemAmount: weapon.Amount,
            resultingSlotAmount: weapon.Amount,
            resultingWorldItemAmount: 0,
            worldItemConsumed: true,
            resultingSlotWeapon: weapon,
            previousSlotWeapon: previous,
            pickupId: Guid.NewGuid()));
        copy._isDeactivated = true;
    }

    private static bool IsOnGround(SpawnedItemEntity item) => new WeaponDropWorldItemSpawner().IsPresent(item);

    private static Agent SpawnPicker(Client client, Guid pickerId, string controllerId = "peer")
    {
        Agent picker = client.Mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
            .Controller(AgentControllerType.None));
        Assert.True(client.Instance.Resolve<INetworkAgentRegistry>().TryRegisterAgent(controllerId, pickerId, picker));
        return picker;
    }

    private static void Arm(Client client, ItemObject item, EquipmentIndex slot, MissionWeapon weapon)
    {
        var objects = client.Instance.Resolve<IObjectManager>();
        Assert.True(objects.AddExisting(item.StringId, item));
        if (weapon.ItemModifier != null) Assert.True(objects.AddExisting(weapon.ItemModifier.StringId, weapon.ItemModifier));
        client.Victim.Equipment[slot] = weapon;
    }

    private static void KillAndDeregister(Client owner)
    {
        Mission mission = owner.Mission.Shell;
        mission.MissionBehaviors.Remove(mission.GetMissionBehavior<CoopMissionController>());
        using (new AllowedThread())
            owner.Victim.RegisterBlow(new Blow(-1) { InflictedDamage = 1000 }, default);
        Assert.True(owner.Instance.Resolve<INetworkAgentRegistry>().RemoveAgent(owner.VictimId));
    }

    private void ReplayDeath(Client client, Action? onRemoved = null)
    {
        using var deaths = StartDeathReplay(client, onRemoved, out INetworkAgentRegistry registry);
        PublishDeath(client);
        Assert.False(registry.TryGetAgentInfo(client.VictimId, out _));
    }

    // The victim's puppet is still buffered, so its death applies only once the puppet spawns.
    private void ReplayBufferedDeath(Client client, Action? beforeVictimSpawns = null)
    {
        using var deaths = StartDeathReplay(client, null, out INetworkAgentRegistry registry);
        PublishDeath(client);
        Assert.False(registry.TryGetCosmeticAgent(client.VictimId, out _));
        beforeVictimSpawns?.Invoke();
        Assert.True(registry.TryRegisterAgent("peer", client.VictimId, client.Victim));
        deaths.DrainPendingDeaths();
        Assert.False(registry.TryGetAgentInfo(client.VictimId, out _));
    }

    private static PuppetDeathApplier StartDeathReplay(Client client, Action? onRemoved,
        out INetworkAgentRegistry registry)
    {
        Mission mission = client.Mission.Shell;
        var controller = mission.GetMissionBehavior<CoopMissionController>();
        mission.MissionBehaviors.Remove(controller);
        if (onRemoved != null) mission.MissionBehaviors.Add(new AfterRemoval(onRemoved));
        registry = controller.MissionComponent.AgentRegistry;
        return new PuppetDeathApplier(client.Broker, controller.MissionComponent,
            Mock.Of<ICasualtyAttributionMap>(), Mock.Of<IPuppetMountStateRepairer>());
    }

    private void PublishDeath(Client client) =>
        client.Broker.Publish(this, new NetworkBattleAgentDied(client.VictimId, false, Guid.Empty, 100,
            BoneBodyPartType.Neck, hasKillFeedContext: true));

    // Runs Coop's Agent.DropItem patch around the native drop, as the game does.
    private static SpawnedItemEntity DropItem(Client client, EquipmentIndex slot, NativeFixture native, Agent? agent = null)
    {
        agent ??= client.Victim;
        AgentDropPatch.DropState state = AgentDropPatch.Capture(agent, slot);
        Assert.True(state.IsCaptured);
        SpawnedItemEntity? item = null;
        SpawnedItemEntity captured = WeaponDropItemTracker.CaptureDroppedItem(
            () => item = native.DropWeapon(client, slot, agent));
        AgentDropPatch.Publish(agent, slot, state.Weapon, captured);
        return item!;
    }

    /// <summary>Runs a callback from OnAgentRemoved, while the replayed death is still in progress.</summary>
    private sealed class AfterRemoval : MissionBehavior
    {
        private readonly Action onRemoved;
        public AfterRemoval(Action onRemoved) => this.onRemoved = onRemoved;
        public override MissionBehaviorType BehaviorType => MissionBehaviorType.Other;
        public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent, AgentState agentState,
            KillingBlow blow) => onRemoved();
    }

    private sealed partial class Client
    {
        // Call on the game thread after NativeFixture.EnableVanillaPickup: vanilla Agent.OnItemPickup chooses the slot
        // and makes the pickup; returns what Coop's pickup patch published for it.
        public WeaponPickedup PickUpAsVanilla(Agent picker, SpawnedItemEntity item)
        {
            // The optimized patched OnItemPickup inlines Agent getters past the fixture shims, so back the real fields.
            Assert.True(AgentMirror.TryGet(picker, out var mirror));
            NativeAgentFields.BackForProximityCheck(picker, mirror);
            NativeAgentFields.BackWieldedIndices(picker, mirror);
            picker.Equipment = mirror.Equipment;
            AccessTools.Field(typeof(Agent), "_components").SetValue(picker, new MBList<AgentComponent>());
            WeaponPickedup? published = null;
            Action<MessagePayload<WeaponPickedup>> record = payload => published = payload.What;
            IMBAgent engine = MBAPI.IMBAgent;
            IMBAgent pickupEngine = NativeFixture.PickupEngine(picker);
            Broker.Subscribe(record);
            try
            {
                MBAPI.IMBAgent = pickupEngine;
                picker.OnItemPickup(item, EquipmentIndex.None, out _);
            }
            finally
            {
                MBAPI.IMBAgent = engine;
                Broker.Unsubscribe(record);
            }
            Assert.True(published.HasValue);
            return published!.Value;
        }
    }

    private sealed partial class NativeFixture
    {
        private const int VictimDropObjectId = 91;
        private const int OtherDropObjectId = 92;
        private WeakGameEntity dropEntity;

        public SpawnedItemEntity DropWeapon(Client client, EquipmentIndex slot, Agent? agent = null)
        {
            agent ??= client.Victim;
            int objectId = agent == client.Victim ? VictimDropObjectId : OtherDropObjectId;
            var item = (SpawnedItemEntity)AddParent(client, objectId, MatrixFrame.Identity, runtime: true,
                worldItem: true);
            dropEntity = item.GameEntity;
            var state = NativeAgentDropPatch.Capture(agent, slot);
            item._weapon = agent.Equipment[slot];
            item.SpawnFlags = Mission.WeaponSpawnFlags.WithPhysics;
            agent.Equipment[slot] = default;
            NativeAgentDropPatch.Publish(agent, slot, state);
            return item;
        }

        public void EnableAgentDrops()
        {
            Patch(typeof(Agent), nameof(Agent.GetWeaponEntityFromEquipmentSlot), nameof(WeaponEntity));
            Patch(typeof(Agent), nameof(Agent.RemoveEquippedWeapon), nameof(RemoveWeapon));
        }

        private static bool WeaponEntity(ref WeakGameEntity __result)
        {
            __result = current.dropEntity;
            return false;
        }

        private static bool RemoveWeapon(Agent __instance, EquipmentIndex slotIndex)
        {
            __instance.Equipment[slotIndex] = default;
            return false;
        }

        private readonly List<Client> pickupClients = new();

        // Lets vanilla Agent.OnItemPickup make the pickup decision under Coop's pickup patch; only its engine calls
        // are stubbed. Call on the game thread.
        public void EnableVanillaPickup(Client client)
        {
            if (pickupClients.Count == 0)
            {
                Patch(typeof(Agent), nameof(Agent.DropItem), nameof(DropForPickup));
                Patch(typeof(Agent), nameof(Agent.EquipWeaponFromSpawnedItemEntity), nameof(EquipFromItem));
                Patches? patches = Harmony.GetPatchInfo(AccessTools.Method(typeof(Agent), nameof(Agent.OnItemPickup)));
                if (patches == null || !patches.Postfixes.Any(patch => patch.PatchMethod.DeclaringType == typeof(AgentPickupPatch)))
                    harmony.CreateClassProcessor(typeof(AgentPickupPatch)).Patch();
            }
            pickupClients.Add(client);
        }

        // The optimized patched OnItemPickup inlines Agent's one line engine calls past any Harmony stub, so the
        // picker's pickup answers them at the engine API.
        public static IMBAgent PickupEngine(Agent picker)
        {
            IMBAgent engine = DispatchProxy.Create<IMBAgent, EntityEngine>();
            ((EntityEngine)(object)engine).Call = (method, args) =>
            {
                switch (method.Name)
                {
                    case nameof(IMBAgent.TryToWieldWeaponInSlot): return null;
                    case nameof(IMBAgent.SetWeaponAmountInSlot):
                        if (!(bool)args[3]!)
                            throw new InvalidOperationException("SetWeaponAmountInSlot without enforcePrimaryItem");
                        bool mirrored = MissionEngineFixture.TrySetMirroredWeaponAmount(
                            picker, (EquipmentIndex)(int)args[1]!, (short)args[2]!);
                        if (mirrored) return null;
                        throw new InvalidOperationException(
                            "SetWeaponAmountInSlot not handled: no mirror for the picker");
                }
                throw new InvalidOperationException("Unexpected agent engine call: " + method.Name);
            };
            return engine;
        }

        private static bool DropForPickup(Agent __instance, EquipmentIndex itemIndex)
        {
            Client client = current.pickupClients.Single(candidate => candidate.Mission.Shell == __instance.Mission);
            DropItem(client, itemIndex, current, __instance);
            return false;
        }

        // The managed half of vanilla's EquipWeaponFromSpawnedItemEntity: a refill already set the slot's amount,
        // a swap moves the weapon into the slot vanilla emptied, and either way the item leaves the ground.
        private static bool EquipFromItem(Agent __instance, EquipmentIndex slotIndex, SpawnedItemEntity spawnedItemEntity,
            bool removeWeapon)
        {
            if (!removeWeapon) return false;
            if (__instance.Equipment[slotIndex].IsEmpty) __instance.Equipment[slotIndex] = spawnedItemEntity.WeaponCopy;
            if (current.ItemSpawners.TryGetValue(spawnedItemEntity, out var spawner))
                Assert.True(spawner.TryRemove(spawnedItemEntity));
            spawnedItemEntity._isDeactivated = true;
            return false;
        }
    }
}
