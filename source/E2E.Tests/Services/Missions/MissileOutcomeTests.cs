using Common.Messaging;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.ObjectManager;
using GameInterface.Surrogates;
using HarmonyLib;
using Missions;
using Missions.Agents;
using Missions.Agents.Handlers;
using Missions.Agents.Messages;
using Missions.Agents.Packets;
using Missions.Agents.Patches;
using Missions.Battles;
using Missions.Messages;
using Missions.Missiles;
using Missions.Missiles.Handlers;
using Missions.Missiles.Message;
using Missions.Missiles.Patches;
using Moq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

[Collection(nameof(Tournaments.TournamentCombatInfrastructureCollection))]
public partial class MissileOutcomeTests : MissionTestEnvironment
{
    private const short QuiverRounds = 24;
    private const short LargeBagExtraRounds = 5;
    private const short ResyncedPickups = 9; // One past the pending limit, which is when a client asks for a resync.
    private const short ResyncedRemainder = QuiverRounds - ResyncedPickups;
    private readonly ITestOutputHelper output;

    public MissileOutcomeTests(ITestOutputHelper output) : base(output)
    {
        this.output = output;
        new SurrogateCollection();
    }

    [Theory]
    [InlineData(MissileOutcomeKind.Ground, false)]
    [InlineData(MissileOutcomeKind.Ground, true)]
    [InlineData(MissileOutcomeKind.BounceSettled, false)]
    [InlineData(MissileOutcomeKind.BounceSettled, true)]
    [InlineData(MissileOutcomeKind.Body, false)]
    [InlineData(MissileOutcomeKind.Body, true)]
    [InlineData(MissileOutcomeKind.Shield, false)]
    [InlineData(MissileOutcomeKind.Shield, true)]
    public void VisibleOutcome_ReplacesPeerCollisionInEitherOrder(MissileOutcomeKind kind, bool contactFirst)
    {
        RunClients((shooter, peer, native) =>
        {
            NetworkAgentShoot shot = shooter.Shoot();
            peer.Receive(shot);
            Mission.Missile? replay = null;
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                replay = Assert.Single(peer.Mission.Shell._missilesDictionary).Value;
                if (contactFirst) peer.Contact(replay, Mission.MissileCollisionReaction.Stick);
                if (kind == MissileOutcomeKind.Shield)
                {
                    native.OffhandSlots[shooter.Victim] = EquipmentIndex.Weapon2;
                    peer.HoldShield(EquipmentIndex.Weapon2);
                }
                Assert.Empty(peer.Items.GetAll());
            });

            NetworkMissileOutcome? sent = null;
            MatrixFrame expected = Frame(kind is MissileOutcomeKind.Body or MissileOutcomeKind.Shield);
            shooter.Instance.Call(() =>
            {
                Mission.Missile missile = Assert.Single(shooter.Mission.Shell._missilesDictionary).Value;
                bool attached = kind is MissileOutcomeKind.Body or MissileOutcomeKind.Shield;
                shooter.Contact(missile, kind == MissileOutcomeKind.BounceSettled
                    ? Mission.MissileCollisionReaction.BounceBack : Mission.MissileCollisionReaction.Stick,
                    kind == MissileOutcomeKind.BounceSettled ? MatrixFrame.Identity : expected,
                    attached ? shooter.Victim : null, kind == MissileOutcomeKind.Shield);
                if (kind == MissileOutcomeKind.BounceSettled)
                {
                    Assert.Empty(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
                    SpawnedItemEntity item = Assert.Single(shooter.Items.GetAll()).Value;
                    shooter.Spawner.Frames[item] = expected;
                    item.DisableDynamicBody();
                    item.DisableDynamicBody();
                }
                sent = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
                Assert.Equal(kind, sent.Kind);
            });
            peer.Receive(sent!);
            peer.Instance.Call(() =>
            {
                Assert.Empty(peer.Mission.Shell._missilesDictionary);
                Assert.Contains(replay!.Entity, native.RemovedEntities);
                Assert.Empty(peer.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
                if (kind is MissileOutcomeKind.Body or MissileOutcomeKind.Shield)
                {
                    Assert.Empty(peer.Items.GetAll());
                    NativeFixture.Attachment attached = Assert.Single(native.Attachments,
                        attachment => ReferenceEquals(attachment.Victim, peer.Victim));
                    Assert.Equal(kind == MissileOutcomeKind.Shield, attached.Shield);
                    Assert.Equal(kind == MissileOutcomeKind.Shield ? (int)EquipmentIndex.Weapon2 : 7, attached.Index);
                    AssertFrame(expected, attached.Frame, exact: true);
                    Assert.Equal(9, sent!.Rotation.Length);
                }
                else
                {
                    var item = Assert.Single(peer.Items.GetAll());
                    Assert.Equal(sent!.WorldItemId, item.Key);
                    Assert.Equal(MissileHandler.CreateMissileItemId(shot.AgentId, shot.ShotSequence), item.Key);
                    Assert.True(item.Value.IsStuckMissile());
                    AssertFrame(expected, peer.Spawner.Frames[item.Value], exact: false);
                    Assert.Equal(kind == MissileOutcomeKind.BounceSettled, item.Value.PhysicsStopped);
                    Assert.Equal(kind == MissileOutcomeKind.BounceSettled ? 1 : 0, native.SnapCalls);
                    Assert.Equal(4, sent.Rotation.Length);
                    Assert.Equal(1, peer.Spawner.SpawnCount);
                }
            });
        });
    }

    [Fact]
    public void OutcomeBeforeReconstruction_SpawnsWithoutCreatingAFlyingCopy()
    {
        RunClients((shooter, peer, native) =>
        {
            NetworkAgentShoot shot = shooter.Shoot();
            NetworkMissileOutcome? outcome = null;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(false));
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Receive(outcome!);
            peer.Receive(shot);
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                Assert.Empty(peer.Mission.Shell._missilesDictionary);
                Assert.Single(peer.Items.GetAll());
                Assert.Equal(0, native.ReconstructedMissiles);
            });
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LethalHit_AttachesAfterBothVictimsWereDeregistered(bool shield)
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                using var deaths = new AgentDeathHandler(peer.Instance.Resolve<INetworkAgentRegistry>(), peer.Broker);
                peer.Broker.Publish(this, new AgentDied(peer.Victim));
                Assert.False(peer.Instance.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(peer.VictimId, out _));
            });
            NetworkMissileOutcome? outcome = null;
            shooter.Instance.Call(() =>
            {
                var agents = shooter.Instance.Resolve<INetworkAgentRegistry>();
                Assert.True(agents.TryTransferAuthority("shooter", shooter.VictimId));
                using var deaths = new AgentDeathHandler(agents, shooter.Broker);
                shooter.Broker.Publish(this, new AgentDied(shooter.Victim));
                Assert.False(agents.TryGetAgentInfo(shooter.VictimId, out _));
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(true), shooter.Victim, shield);
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Receive(outcome!);
            peer.Instance.Call(() =>
            {
                var attachment = Assert.Single(native.Attachments, value => ReferenceEquals(value.Victim, peer.Victim));
                Assert.Equal(shield, attachment.Shield);
                AssertFrame(Frame(true), attachment.Frame, exact: true);
                Assert.Empty(peer.Mission.Shell._missilesDictionary);
                peer.Mission.Shell.GetMissionBehavior<CoopMissionController>().OnAgentDeleted(peer.Victim);
                var registry = peer.Instance.Resolve<INetworkAgentRegistry>();
                Assert.False(registry.TryGetCosmeticAgent(peer.VictimId, out _));
                Assert.False(registry.TryGetCosmeticAgentId(peer.Victim, out _));
            });
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissileLandingAfterShooterDeath_StillRegistersTheCanonicalWorldItem(bool nativeDeleted)
    {
        RunClients((shooter, peer, native) =>
        {
            NetworkAgentShoot shot = shooter.Shoot();
            peer.Receive(shot);
            NetworkMissileOutcome? outcome = null;
            Guid itemId = MissileHandler.CreateMissileItemId(shot.AgentId, shot.ShotSequence);
            shooter.Instance.Call(() =>
            {
                using var deaths = new AgentDeathHandler(shooter.Instance.Resolve<INetworkAgentRegistry>(), shooter.Broker);
                shooter.Broker.Publish(this, new AgentDied(shooter.Shooter));
                if (nativeDeleted)
                    shooter.Mission.Shell.GetMissionBehavior<CoopMissionController>().OnAgentDeleted(shooter.Shooter);
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(false));
                Assert.True(shooter.Items.TryGet(itemId, out var item));
                Assert.True(item.IsStuckMissile());
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Receive(outcome!);
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                Assert.True(peer.Items.TryGet(itemId, out _));
            });
        });
    }

    [Fact]
    public void GroundOutcome_UsesTheFinalGlobalItemFrame()
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            NetworkMissileOutcome? outcome = null;
            native.DropFrameOverride = Frame(false);
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, MatrixFrame.Identity);
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
                Assert.Equal(Frame(false).origin, outcome.Origin);
            });
            peer.Receive(outcome!);
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                var item = Assert.Single(peer.Items.GetAll());
                AssertFrame(Frame(false), peer.Spawner.Frames[item.Value], exact: false);
            });
        });
    }

    [Fact]
    public void OutcomeWhileSceneIsLoading_WaitsForTheSpawner()
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            peer.Instance.Call(() => peer.Handler.DrainPendingShots());
            NetworkMissileOutcome? outcome = null;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(false));
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Spawner.IsReady = false;
            peer.Receive(outcome!);
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                Assert.Empty(peer.Items.GetAll());
                peer.Spawner.IsReady = true;
                peer.Handler.DrainPendingShots();
                Assert.Single(peer.Items.GetAll());
                Assert.Empty(peer.Mission.Shell._missilesDictionary);
            });
        });
    }

    [Fact]
    public void InvisibleOutcome_SendsNothingAndPeerContactLeavesNothing()
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.BecomeInvisible);
                Assert.Empty(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
                Assert.Empty(shooter.Items.GetAll());
            });
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                peer.Contact(Assert.Single(peer.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.BounceBack);
                Assert.Empty(peer.Items.GetAll());
                Assert.Empty(peer.Mission.Shell._missilesDictionary);
                Assert.Empty(peer.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QueuedBodyOutcome_UsesTheVictimsStateOnTheGameThread(bool hasVisualEntity)
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            NetworkMissileOutcome? outcome = null;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(true), shooter.Victim);
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            var registry = peer.Instance.Resolve<INetworkAgentRegistry>();
            GameEntity? flying = null;
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                flying = Assert.Single(peer.Mission.Shell._missilesDictionary).Value.Entity;
                Assert.True(registry.RemoveAgent(peer.VictimId));
                if (hasVisualEntity)
                {
                    // Force the id lookup to wait until the victim is registered on the game thread.
                    registry.ForgetCosmeticAgent(peer.Victim);
                    Assert.False(registry.TryGetCosmeticAgent(peer.VictimId, out _));
                }
            });

            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            byte[] wire = MessagePacket.Create(outcome!, serializer).Data;
            peer.Instance.SimulateMessage(this, wire, markGameThread: false);
            Assert.DoesNotContain(native.Attachments, value => ReferenceEquals(value.Victim, peer.Victim));
            peer.Instance.Call(() =>
            {
                if (hasVisualEntity)
                {
                    Assert.True(registry.TryRegisterAgent("peer", peer.VictimId, peer.Victim));
                }
                else
                {
                    Assert.True(registry.TryGetCosmeticAgent(peer.VictimId, out var victim));
                    Assert.True(AgentMirror.TryGet(victim, out var mirror));
                    mirror.HasVisualEntity = false;
                }
            });
            peer.Instance.PumpGameThread();

            peer.Instance.Call(() =>
            {
                var attachments = native.Attachments.Where(value => ReferenceEquals(value.Victim, peer.Victim));
                if (hasVisualEntity)
                    AssertFrame(Frame(true), Assert.Single(attachments).Frame, exact: true);
                else
                    Assert.Empty(attachments);

                Assert.Empty(peer.Mission.Shell._missilesDictionary);
                Assert.Contains(flying!, native.RemovedEntities);
                Assert.Empty(peer.Items.GetAll());
            });
        });
    }

    [Fact]
    public void ShieldOutcome_WaitsWhileTheShootersShieldSlotIsEmpty()
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                peer.Victim.Equipment[EquipmentIndex.Weapon1] = MissionWeapon.Invalid;
            });
            NetworkMissileOutcome? sent = null;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(true), shooter.Victim, true);
                sent = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Receive(sent!);
            peer.Instance.Call(() =>
            {
                Assert.DoesNotContain(native.Attachments, value => ReferenceEquals(value.Victim, peer.Victim));
                peer.HoldShield(EquipmentIndex.Weapon1);
                peer.Handler.DrainPendingShots();
            });
            peer.Instance.PumpGameThread();
            NativeFixture.Attachment attached = Assert.Single(native.Attachments,
                value => ReferenceEquals(value.Victim, peer.Victim));
            Assert.Equal((int)EquipmentIndex.Weapon1, attached.Index);
        });
    }

    // A victim who switches shields between the hit and the outcome keeps the missile on the shield that was hit.
    [Fact]
    public void ShieldOutcome_StaysOnTheHitShieldAfterTheVictimSwitchesShields()
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            peer.Instance.Call(() => peer.Handler.DrainPendingShots());
            NetworkMissileOutcome? sent = null;
            shooter.Instance.Call(() =>
            {
                native.OffhandSlots[shooter.Victim] = EquipmentIndex.Weapon2;
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(true), shooter.Victim, true);
                sent = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
                Assert.Equal(EquipmentIndex.Weapon2, sent.ShieldSlot);
            });
            peer.Instance.Call(() =>
            {
                peer.HoldShield(EquipmentIndex.Weapon2);
                peer.HoldShield(EquipmentIndex.Weapon3);
                native.OffhandSlots[peer.Victim] = EquipmentIndex.Weapon3;
            });
            peer.Receive(sent!);
            peer.Instance.Call(() =>
            {
                NativeFixture.Attachment attached = Assert.Single(native.Attachments,
                    value => ReferenceEquals(value.Victim, peer.Victim));
                Assert.True(attached.Shield);
                Assert.Equal((int)EquipmentIndex.Weapon2, attached.Index);
                AssertFrame(Frame(true), attached.Frame, exact: true);
            });
        });
    }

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
        RunDeathDrop(kind, (client, _, native, drop) =>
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
        RunDeathDrop(WeaponClass.OneHandedSword, (client, _, native, drop) =>
        {
            client.Instance.Call(() => ReplayDeath(client));
            client.Receive(drop);
            PickUpAfterLateNativeDrop(client, native, drop, 0);
        });
    }

    // The drop waits for the mission, and the casualty flag must survive its aging so the late copy is still removed.
    [Fact]
    public void ReplicatedDeathDrop_DeferredUntilAfterDeath_RemovesLateNativeCopy()
    {
        RunDeathDrop(WeaponClass.OneHandedSword, (client, _, native, drop) =>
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
            PickUpAfterLateNativeDrop(client, native, drop, 0);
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
        RunDeathDrop(WeaponClass.OneHandedSword, (client, owner, native, drop) =>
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
        RunDeathDrop(WeaponClass.OneHandedSword, (client, _, native, drop) =>
        {
            client.Instance.Call(() => ReplayBufferedDeath(client, () => client.Receive(drop)));
            PickUpAfterLateNativeDrop(client, native, drop, 0);
        }, bufferVictim: true);
    }

    [Fact]
    public void ReplicatedDeathDrop_OwnerDropBeforeDeathBroadcast_RemovesLateNativeCopy()
    {
        RunDeathDrop(WeaponClass.OneHandedSword, (client, _, native, drop) =>
        {
            client.Receive(drop);
            client.Instance.Call(() => ReplayBufferedDeath(client));
            PickUpAfterLateNativeDrop(client, native, drop, 0);
        }, bufferVictim: true);
    }

    [Fact]
    public void ReplicatedDeathDrop_OwnerDropAfterVictimDeletion_LeavesNoExpectation()
    {
        RunClients((client, _, _) => client.Instance.Call(() =>
        {
            var agents = client.Instance.Resolve<INetworkAgentRegistry>();
            using var tracker = new DeathDropTracker(agents);
            const EquipmentIndex slot = EquipmentIndex.Weapon0;
            NetworkWeaponDropped Drop(Guid agentId) => new(Guid.NewGuid(), agentId, slot, Guid.NewGuid(), "peer",
                "enemy_drop", null, null, 0, Vec3.Zero, Mat3.Identity, 0, false, 0f, null, false, isCasualtyDrop: true);

            Guid unspawned = Guid.NewGuid();
            tracker.Expect(Drop(unspawned));
            Assert.True(tracker.TryTake(unspawned, slot, out _));

            Assert.True(agents.RemoveAgent(client.VictimId));
            agents.ForgetCosmeticAgent(client.Victim);
            tracker.Expect(Drop(client.VictimId));
            Assert.False(tracker.TryTake(client.VictimId, slot, out _));

            Assert.True(agents.TryRegisterAgent("peer", client.VictimId, client.Victim));
            tracker.Expect(Drop(client.VictimId));
            Assert.True(tracker.TryTake(client.VictimId, slot, out _));
        }));
    }

    [Fact]
    public void ReplicatedDeathDrop_PartialPickupThenOwnerDrop_LateNativeDropLeavesOnlyRemainder()
    {
        RunDeathDrop(WeaponClass.Arrow, (client, _, native, drop) =>
        {
            client.Instance.Call(() =>
            {
                ReplayDeath(client);
                client.Broker.Publish(this, new WeaponPickupApplied(Guid.NewGuid(), drop.EquipmentIndex,
                    drop.WorldItemId, resultingWorldItemAmount: 7, worldItemConsumed: false, pickupId: Guid.NewGuid()));
            });
            client.Receive(drop);
            PickUpAfterLateNativeDrop(client, native, drop, 7);
        });
    }

    // The casualty's native copy is seen first, then the resynced partial pickups, then the owner drop. The copy still
    // holds the full quiver, so the owner drop discards it, leaves only the remainder and waits for no further copy.
    [Fact]
    public void ReplicatedDeathDrop_NativeCopyBeforePartialPickupsResynced_LeavesOnlyRemainder()
    {
        RunDeathDrop(WeaponClass.Arrow, (client, owner, native, drop) =>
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
        RunDeathDrop(WeaponClass.Arrow, (client, owner, native, drop) =>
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

    // Partial pickups reach this side before the owner drop, so the host's resync answer spawns the remainder first.
    // The owner drop then empties the slot of a victim still alive here, so no native copy of it will come.
    [Fact]
    public void ReplicatedDeathDrop_PartialPickupsResyncedBeforeOwnerDrop_WaitsForNoNativeCopy()
    {
        RunDeathDrop(WeaponClass.Arrow, (client, owner, native, drop) =>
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

    private static void PickUpAfterLateNativeDrop(Client client, NativeFixture native, NetworkWeaponDropped drop, short amount)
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
            Assert.Equal(amount, pickup.ResultingSlotAmount);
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
        RunDeathDrop(WeaponClass.OneHandedSword, (client, owner, native, drop) =>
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

    [Fact]
    public void ReplicatedDeathDrop_CompetingSwap_KeepsOnlyTheReplacedItemOnGround()
    {
        RunWinningPickup((client, native, drop, pickup) =>
        {
            SpawnedItemEntity? copy = null;
            client.Instance.Call(() =>
            {
                copy = native.DropWeapon(client, drop.EquipmentIndex);
                Assert.True(client.Drops.IsWorldItemIdentityPending(copy));
                client.Shooter.Equipment[drop.EquipmentIndex] = client.Weapon;
                TakeDrop(client, client.Shooter, copy, native);
            });
            client.Receive(pickup);
            client.Receive(drop);
            client.Instance.Call(() =>
            {
                var replaced = Assert.Single(client.Items.GetAll());
                Assert.Same(client.Weapon.Item, replaced.Value.WeaponCopy.Item);
                Assert.True(IsOnGround(replaced.Value));
                Assert.False(IsOnGround(copy!));
                Assert.False(client.Drops.IsWorldItemIdentityPending(copy));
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
                Assert.False(WeaponPickupHandler.StackedOntoSlot(swap));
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
                // The rollback records the shooter's equipment with the slot empty, not refilled by the old quiver.
                Assert.True(client.Shooter.Equipment[EquipmentIndex.Weapon0].IsEmpty);
                var agents = client.Instance.Resolve<INetworkAgentRegistry>();
                Assert.True(agents.TryGetAgentInfo(client.Shooter, out var shooterInfo));
                Assert.True(shooterInfo.TryGetAuthoritativeEquipment(out AgentEquipmentData recorded));
                Assert.Equal(new AgentEquipmentData(client.Shooter), recorded);
            });
        }, WeaponClass.Arrow, largeBag);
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
        RunDeathDrop(kind, (client, owner, native, drop) =>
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
        RunDeathDrop(WeaponClass.Banner, (client, _, native, drop) =>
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

    [Fact]
    public void DeathDropAfterDeregistration_OutsideABattle_IsNotAnnounced()
    {
        RunClients((_, owner, native) => owner.Instance.Call(() =>
        {
            native.EnableAgentDrops();
            owner.Victim.Equipment[EquipmentIndex.Weapon0] = owner.Weapon;
            KillAndDeregister(owner);
            native.DropWeapon(owner, EquipmentIndex.Weapon0);
            Assert.Empty(owner.Network.NetworkSentMessages.GetMessages<NetworkWeaponDropped>());
        }), realParenting: true);
    }

    private void RunDeathDrop(WeaponClass kind, Action<Client, Client, NativeFixture, NetworkWeaponDropped> test,
        bool bufferVictim = false, ItemModifier? modifier = null)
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
                    _ => default
                };
                var item = MissileShotReplayTests.CreateItem("enemy_drop", kind, flags, false);
                if (kind == WeaponClass.Arrow) item.PrimaryWeapon.MaxDataValue = QuiverRounds;
                var weapon = new MissionWeapon(item, modifier, null);
                var slot = kind == WeaponClass.Banner ? EquipmentIndex.ExtraWeaponSlot : EquipmentIndex.Weapon0;
                NetworkWeaponDropped? drop = null;
                owner.Instance.Call(() =>
                {
                    Arm(owner, item, slot, weapon);
                    KillAndDeregister(owner);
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

    [Fact]
    public void SettledMissilePickup_RetiresTheOtherClientCopy()
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            NetworkMissileOutcome? outcome = null;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.BounceBack, Frame(false));
                Assert.Single(shooter.Items.GetAll()).Value.DisableDynamicBody();
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Receive(outcome!);
            NetworkWeaponPickedup? pickedUp = null;
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                SpawnedItemEntity item = Assert.Single(peer.Items.GetAll()).Value;
                Assert.True(item.PhysicsStopped);
                peer.Spawner.TryRemove(item);
                pickedUp = peer.PickUp(peer.Victim, item);
                Assert.True(pickedUp.IsStuckMissile);
                Assert.Equal(outcome!.WorldItemId, pickedUp.WorldItemId);
            });
            peer.Instance.PumpGameThread();
            shooter.Receive(pickedUp!);
            shooter.Instance.Call(() =>
            {
                Assert.Empty(shooter.Items.GetAll());
                Assert.Equal(1, native.PickupCalls);
            });
        });
    }

    // #4878: a thrown weapon stuck in a body becomes a pickable item on every client when the victim turns into a
    // corpse. Arrows stuck first give it a different attachment index on each client, and vanilla skips them.
    [Fact]
    public void BodyMissilePickupFromCorpse_RetiresTheOtherClientCopy()
    {
        RunClients((shooter, peer, native) =>
        {
            shooter.Weapon.Item.ItemFlags |= ItemFlags.CanBePickedUpFromCorpse;
            shooter.Instance.Call(() => shooter.StickArrows(1));
            peer.Instance.Call(() => peer.StickArrows(2));
            peer.Receive(shooter.Shoot());
            peer.Instance.Call(() => peer.Handler.DrainPendingShots());
            NetworkMissileOutcome? outcome = null;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(true), shooter.Victim);
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Receive(outcome!);
            SpawnedItemEntity? peerItem = null;
            peer.Instance.Call(() =>
            {
                peer.Mission.Shell.OnAgentAddedAsCorpse(peer.Victim, 0);
                Assert.True(peer.Items.TryGet(outcome!.WorldItemId, out peerItem));
                Assert.True(peer.Spawner.IsPresent(peerItem));
            });
            NetworkWeaponPickedup? pickedUp = null;
            shooter.Instance.Call(() =>
            {
                shooter.Mission.Shell.OnAgentAddedAsCorpse(shooter.Victim, 0);
                Assert.True(shooter.Items.TryGet(outcome!.WorldItemId, out var item));
                Assert.True(shooter.Spawner.TryRemove(item));
                pickedUp = shooter.PickUp(shooter.Shooter, item);
                Assert.Equal(outcome!.WorldItemId, pickedUp.WorldItemId);
            });
            shooter.Instance.PumpGameThread();
            peer.Receive(pickedUp!);
            peer.Instance.Call(() =>
            {
                Assert.Empty(peer.Items.GetAll());
                Assert.True(peer.Spawner.IsRemoved(peerItem!));
                Assert.Equal(1, native.PickupCalls);
            });
        });
    }

    // #4878: each thrown weapon stuck in one body keeps its own shot's id on the corpse, so picking one up leaves the
    // other with its id and still pickable on both clients.
    [Fact]
    public void TwoBodyMissilesOnOneCorpse_EachKeepsItsOwnId()
    {
        const int FirstMissile = 7, SecondMissile = 8;
        RunClients((shooter, peer, native) =>
        {
            // Arrange: two thrown weapons in flight, each set to stick with its own frame.
            int[] missiles = { FirstMissile, SecondMissile };
            MatrixFrame secondFrame = Frame(false);
            secondFrame.origin += new Vec3(0.4f, -0.2f, 0.3f);
            secondFrame.rotation.RotateAboutUp(1.1f);
            MatrixFrame[] frames = { Frame(false), secondFrame };
            shooter.Weapon.Item.ItemFlags |= ItemFlags.CanBePickedUpFromCorpse;
            foreach (int missile in missiles) peer.Receive(shooter.Shoot(missile));
            peer.Instance.Call(() => peer.Handler.DrainPendingShots());

            // Act: both stick in the victim, which then turns into a corpse on both clients.
            NetworkMissileOutcome[] outcomes = Array.Empty<NetworkMissileOutcome>();
            shooter.Instance.Call(() =>
            {
                for (int i = 0; i < missiles.Length; i++)
                    shooter.Contact(shooter.Mission.Shell._missilesDictionary[missiles[i]],
                        Mission.MissileCollisionReaction.Stick, frames[i], shooter.Victim);
                outcomes = shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>().ToArray();
                shooter.Mission.Shell.OnAgentAddedAsCorpse(shooter.Victim, 0);
            });
            foreach (NetworkMissileOutcome outcome in outcomes) peer.Receive(outcome);
            peer.Instance.Call(() => peer.Mission.Shell.OnAgentAddedAsCorpse(peer.Victim, 0));

            // Assert: on both clients each shot's id names the corpse item that stuck with that shot's frame.
            Assert.Equal(missiles.Length, outcomes.Length);
            Assert.NotEqual(outcomes[0].WorldItemId, outcomes[1].WorldItemId);
            var peerItems = new SpawnedItemEntity[missiles.Length];
            for (int i = 0; i < missiles.Length; i++)
            {
                shooter.Instance.Call(() =>
                    AssertCorpseItem(shooter, outcomes[i].WorldItemId, frames[i], missiles[i], out _));
                peer.Instance.Call(() =>
                    AssertCorpseItem(peer, outcomes[i].WorldItemId, frames[i], missiles[i], out peerItems[i]));
            }

            // Act: pick up the first missile's item on the shooter.
            PickUpOnShooter(0);

            // Assert: only the first missile's copy is gone on the peer; the second keeps its id and stays pickable.
            peer.Instance.Call(() =>
            {
                Assert.True(peer.Spawner.IsRemoved(peerItems[0]), $"missile {FirstMissile}: peer copy still present");
                Assert.True(peer.Items.TryGet(outcomes[1].WorldItemId, out var other), $"missile {SecondMissile}: id lost");
                Assert.Same(peerItems[1], other);
                Assert.True(peer.Spawner.IsPresent(other), $"missile {SecondMissile}: peer copy removed");
            });

            // Act: pick up the second missile's item.
            PickUpOnShooter(1);

            // Assert: both copies are gone on the peer.
            peer.Instance.Call(() =>
            {
                Assert.True(peer.Spawner.IsRemoved(peerItems[1]), $"missile {SecondMissile}: peer copy still present");
                Assert.Empty(peer.Items.GetAll());
                Assert.Equal(2, native.PickupCalls);
            });

            void PickUpOnShooter(int i)
            {
                NetworkWeaponPickedup? pickedUp = null;
                shooter.Instance.Call(() =>
                {
                    Assert.True(shooter.Items.TryGet(outcomes[i].WorldItemId, out var item),
                        $"missile {missiles[i]}: no shooter item");
                    Assert.True(shooter.Spawner.TryRemove(item), $"missile {missiles[i]}: shooter item not removed");
                    pickedUp = shooter.PickUp(shooter.Shooter, item);
                    Assert.True(outcomes[i].WorldItemId == pickedUp.WorldItemId,
                        $"missile {missiles[i]}: pickup sent another id");
                });
                shooter.Instance.PumpGameThread();
                peer.Receive(pickedUp!);
            }
        });
    }

    private static void AssertCorpseItem(Client client, Guid id, MatrixFrame expected, int missile,
        out SpawnedItemEntity item)
    {
        Assert.True(client.Items.TryGet(id, out item), $"missile {missile}: no corpse item for its id");
        Assert.True(client.Spawner.Frames.TryGetValue(item, out MatrixFrame frame), $"missile {missile}: item not spawned");
        Assert.True(expected.origin.Equals(frame.origin),
            $"missile {missile}: id names the item at {frame.origin}, expected {expected.origin}");
        AssertFrame(expected, frame, exact: false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AttachmentBeforeVictimRegistration_WaitsWithoutRemovingTheFlyingReplay(bool shield)
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            Mission.Missile? flying = null;
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                flying = Assert.Single(peer.Mission.Shell._missilesDictionary).Value;
                var agents = peer.Instance.Resolve<INetworkAgentRegistry>();
                Assert.True(agents.RemoveAgent(peer.VictimId));
                agents.ForgetCosmeticAgent(peer.Victim);
            });
            NetworkMissileOutcome? outcome = null;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(true), shooter.Victim, shield);
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Receive(outcome!);
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                Assert.Same(flying, Assert.Single(peer.Mission.Shell._missilesDictionary).Value);
                Assert.DoesNotContain(flying!.Entity, native.RemovedEntities);
                Assert.DoesNotContain(native.Attachments, value => ReferenceEquals(value.Victim, peer.Victim));
                Assert.True(peer.Instance.Resolve<INetworkAgentRegistry>().TryRegisterAgent("peer", peer.VictimId, peer.Victim));
                peer.Handler.DrainPendingShots();
                var attachment = Assert.Single(native.Attachments, value => ReferenceEquals(value.Victim, peer.Victim));
                Assert.Equal(shield, attachment.Shield);
                AssertFrame(Frame(true), attachment.Frame, exact: true);
                Assert.Empty(peer.Mission.Shell._missilesDictionary);
            });
        });
    }

    [Theory]
    [InlineData("scene")]
    [InlineData("item")]
    [InlineData("ship")]
    public void UnavailableParentOutcome_CachesSceneMissesButRecoversLateRuntimeParents(string identity)
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            peer.Instance.Call(() => peer.Handler.DrainPendingShots());
            Guid canonicalId = Guid.NewGuid();
            NetworkMissileOutcome outcome = null!;
            shooter.Instance.Call(() =>
            {
                var parent = native.AddParent(shooter, 37, MatrixFrame.Identity,
                    identity != "scene", identity == "item");
                if (identity == "item") shooter.Items.Register(canonicalId, (SpawnedItemEntity)parent);
                if (identity == "ship")
                    Assert.True(shooter.Ships.TryRegister(new NetworkShipInfo(canonicalId, "shooter", null, false, parent, null)));
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(false), parent: parent);
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Receive(outcome);
            peer.Instance.Call(() =>
            {
                native.MissionObjectReads.TryGetValue(peer.Mission.Shell, out int reads);
                for (int i = 0; i < 3; i++) peer.Handler.DrainPendingShots();
                native.MissionObjectReads.TryGetValue(peer.Mission.Shell, out int afterRetries);
                Assert.Equal(reads, afterRetries);
                Assert.Empty(peer.Items.GetAll());
                Assert.Single(peer.Mission.Shell._missilesDictionary);
                if (identity == "scene") return;

                var parent = native.AddParent(peer, 75, MatrixFrame.Identity, runtime: true, worldItem: identity == "item");
                if (identity == "item") peer.Items.Register(canonicalId, (SpawnedItemEntity)parent);
                else Assert.True(peer.Ships.TryRegister(new NetworkShipInfo(canonicalId, "shooter", null, false, parent, null)));
                peer.Handler.DrainPendingShots();
                var item = Assert.Single(peer.Items.GetAll(), value => value.Key != canonicalId).Value;
                Assert.Same(parent, peer.Spawner.Parents[item]);
                AssertFrame(Frame(false), peer.Spawner.Frames[item], exact: false);
                Assert.Empty(peer.Mission.Shell._missilesDictionary);
            });
        });
    }

    [Theory]
    [InlineData(false, "scene", false)]
    [InlineData(true, "scene", false)]
    [InlineData(false, "item", false)]
    [InlineData(true, "item", false)]
    [InlineData(false, "ship", false)]
    [InlineData(true, "ship", false)]
    [InlineData(false, "scene", true)]
    [InlineData(true, "scene", true)]
    public void ParentedOutcome_FollowsThePeersMovingParent(bool bounce, string identity, bool scaled)
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            MissionObject? sourceParent = null;
            MissionObject? targetParent = null;
            Guid canonicalId = Guid.NewGuid();
            var sourceParentFrame = new MatrixFrame(Mat3.Identity, new Vec3(10f, 20f, 30f));
            var targetParentFrame = new MatrixFrame(Mat3.Identity, new Vec3(40f, 50f, 60f));
            if (scaled)
            {
                sourceParentFrame.rotation.s *= 1.5f;
                sourceParentFrame.rotation.f *= 2f;
                sourceParentFrame.rotation.u *= 0.8f;
                targetParentFrame.rotation = sourceParentFrame.rotation;
            }
            shooter.Instance.Call(() => sourceParent = native.AddParent(shooter, 37, sourceParentFrame,
                identity != "scene", identity == "item"));
            peer.Instance.Call(() => targetParent = native.AddParent(peer, identity == "scene" ? 37 : 75,
                targetParentFrame, identity != "scene", identity == "item"));
            if (identity == "item")
            {
                shooter.Items.Register(canonicalId, (SpawnedItemEntity)sourceParent!);
                peer.Items.Register(canonicalId, (SpawnedItemEntity)targetParent!);
            }
            if (identity == "ship")
            {
                Assert.True(shooter.Ships.TryRegister(new NetworkShipInfo(canonicalId, "shooter", null, false, sourceParent!, null)));
                Assert.True(peer.Ships.TryRegister(new NetworkShipInfo(canonicalId, "shooter", null, false, targetParent!, null)));
            }
            NetworkMissileOutcome? outcome = null;
            MatrixFrame localFrame = Frame(false);
            shooter.Instance.Call(() =>
            {
                MatrixFrame contactFrame = bounce ? sourceParentFrame.TransformToParent(in localFrame) : localFrame;
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    bounce ? Mission.MissileCollisionReaction.BounceBack : Mission.MissileCollisionReaction.Stick,
                    contactFrame, parent: bounce ? null : sourceParent);
                if (bounce)
                {
                    native.SettleParent = sourceParent;
                    Assert.True(shooter.Items.TryGet(MissileHandler.CreateMissileItemId(
                        Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkAgentShoot>()).AgentId,
                        Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkAgentShoot>()).ShotSequence), out var item));
                    item.DisableDynamicBody();
                }
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
                Assert.Equal(identity == "scene" ? 37 : (int?)null, outcome.ParentMissionObjectId);
                Assert.Equal(identity == "item" ? canonicalId : (Guid?)null, outcome.ParentWorldItemId);
                Assert.Equal(identity == "ship" ? canonicalId : (Guid?)null, outcome.ParentShipId);
            });
            peer.Receive(outcome!);
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                Assert.True(peer.Items.TryGet(outcome!.WorldItemId, out var item));
                Assert.Same(targetParent, peer.Spawner.Parents[item]);
                Assert.True((localFrame.origin - peer.Spawner.LocalFrames[item].origin).Length < 0.0001f);
                MatrixFrame moved = targetParentFrame;
                moved.origin += new Vec3(100f, -20f, 5f);
                moved.rotation.RotateAboutUp(0.7f);
                native.EntityFrames[targetParent!.GameEntity.Pointer] = moved;
                Assert.True(peer.Spawner.TryGetState(item, out var frame, out _));
                Assert.True((frame.origin - moved.TransformToParent(in localFrame).origin).Length < 0.001f);
                if (bounce)
                    Assert.Equal(targetParent.GameEntity.Pointer, native.SnapParents[item]!.Pointer);
                var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
                output.WriteLine($"{outcome.Kind} parent={identity} scaled={scaled}: MessagePacket.Data={MessagePacket.Create(outcome, serializer).Data.Length} bytes");
            });
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DestructibleOutcome_KeepsTheShootersStateWhenThePeerChangesState(bool destructionBeforeReceipt)
    {
        RunClients((shooter, peer, native) =>
        {
            DestructableComponent source = null!, target = null!;
            GameEntity sourceState = null!, targetState = null!, sourceBroken = null!, targetBroken = null!;
            var parentFrame = new MatrixFrame(Mat3.Identity, new Vec3(10f, 20f, 30f));
            shooter.Instance.Call(() => source = native.AddDestructible(shooter, 37, parentFrame, out sourceState, out sourceBroken));
            peer.Instance.Call(() => target = native.AddDestructible(peer, 37, parentFrame, out targetState, out targetBroken));
            var stateOffset = new MatrixFrame(Mat3.Identity, new Vec3(3f, 4f, 5f));
            native.EntityFrames[sourceState.Pointer] = stateOffset;
            native.EntityFrames[targetState.Pointer] = stateOffset;
            peer.Receive(shooter.Shoot());
            NetworkMissileOutcome outcome = null!;
            SpawnedItemEntity sourceItem = null!, targetItem = null!;
            MatrixFrame attachLocal = default;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(false), parent: source);
                sourceItem = Assert.Single(shooter.Items.GetAll()).Value;
                Assert.Same(sourceState, native.ParentOf(sourceItem.GameEntity));
                MatrixFrame sourceFrame = sourceItem.GameEntity.GetGlobalFrame();
                attachLocal = sourceState.GetGlobalFrame().TransformToLocalNonOrthogonal(in sourceFrame);
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            if (destructionBeforeReceipt)
                peer.Instance.Call(() => target.SetDestructionLevel(1, -1, 5f, Vec3.Zero, Vec3.Up, noEffects: true));
            peer.Receive(outcome);
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                targetItem = Assert.Single(peer.Items.GetAll()).Value;
                Assert.Same(targetState, native.ParentOf(targetItem.GameEntity));
                Assert.True((sourceItem.GameEntity.GetGlobalFrame().origin - targetItem.GameEntity.GetGlobalFrame().origin).Length < 0.001f);
                target.SetDestructionLevel(1, -1, 5f, Vec3.Zero, Vec3.Up, noEffects: true);
                Assert.Same(targetBroken, target.CurrentState);
            });
            shooter.Instance.Call(() =>
            {
                source.SetDestructionLevel(1, -1, 5f, Vec3.Zero, Vec3.Up, noEffects: true);
                Assert.Same(sourceBroken, source.CurrentState);
            });
            var movingState = new MatrixFrame(Mat3.Identity, new Vec3(50f, 0f, 5f));
            native.EntityFrames[sourceState.Pointer] = movingState;
            native.EntityFrames[targetState.Pointer] = movingState;
            native.EntityFrames[targetBroken.Pointer] = new MatrixFrame(Mat3.Identity, new Vec3(-100f, 0f, 0f));
            Assert.Same(targetState, native.ParentOf(targetItem.GameEntity));
            MatrixFrame expected = parentFrame.TransformToParent(movingState).TransformToParent(attachLocal);
            Assert.True((expected.origin - targetItem.GameEntity.GetGlobalFrame().origin).Length < 0.001f);
            Assert.True((sourceItem.GameEntity.GetGlobalFrame().origin - targetItem.GameEntity.GetGlobalFrame().origin).Length < 0.001f);
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            output.WriteLine($"Ground parent=destructible: MessagePacket.Data={MessagePacket.Create(outcome, serializer).Data.Length} bytes");
        }, realParenting: true);
    }

#if COOP_NAVAL
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RuntimeShipChildOutcome_ResolvesTheNavalPathAndFollowsTheChild(bool bounce)
    {
        var shipEngine = new global::Missions.Naval.NavalShipEngine(null!, null!, null!, null!, null!, null!, null!, null!, null!);
        RunClients((shooter, peer, native) =>
        {
            MissionObject sourceHull = null!, targetHull = null!, sourceChild = null!, targetChild = null!;
            Guid shipId = Guid.NewGuid();
            var hullFrame = new MatrixFrame(Mat3.Identity, new Vec3(10f, 20f, 30f));
            var childFrame = new MatrixFrame(Mat3.Identity, new Vec3(3f, 4f, 5f));
            shooter.Instance.Call(() =>
            {
                sourceHull = native.AddParent(shooter, 37, hullFrame, runtime: true);
                sourceChild = native.AddShipChild(shooter, sourceHull, 38, childFrame);
                Assert.True(shooter.Ships.TryRegister(new NetworkShipInfo(shipId, "shooter", null, false, sourceHull, null)));
            });
            peer.Instance.Call(() =>
            {
                targetHull = native.AddParent(peer, 70, hullFrame, runtime: true);
                targetChild = native.AddShipChild(peer, targetHull, 71, childFrame);
                Assert.True(peer.Ships.TryRegister(new NetworkShipInfo(shipId, "shooter", null, false, targetHull, null)));
            });
            peer.Receive(shooter.Shoot());
            NetworkMissileOutcome outcome = null!;
            shooter.Instance.Call(() =>
            {
                MatrixFrame local = Frame(false);
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    bounce ? Mission.MissileCollisionReaction.BounceBack : Mission.MissileCollisionReaction.Stick,
                    bounce ? sourceChild.GameEntity.GetGlobalFrame().TransformToParent(in local) : local,
                    parent: bounce ? null : sourceChild);
                if (bounce)
                {
                    native.SettleParent = sourceChild;
                    Assert.Single(shooter.Items.GetAll()).Value.DisableDynamicBody();
                }
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
                Assert.Equal(shipId, outcome.ParentShipId);
                Assert.Equal("0:platform/0:ballista", outcome.ParentShipObjectKey);
                Assert.Equal(1, outcome.ParentShipObjectIndex);
                Assert.Null(outcome.ParentMissionObjectId);
            });
            peer.Receive(outcome);
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                var item = Assert.Single(peer.Items.GetAll()).Value;
                Assert.Same(native.EntityOf(targetChild.GameEntity), native.ParentOf(item.GameEntity));
                MatrixFrame movingChild = childFrame;
                movingChild.origin += new Vec3(5f, 0f, 2f);
                movingChild.rotation.RotateAboutUp(0.7f);
                native.EntityFrames[targetChild.GameEntity.Pointer] = movingChild;
                MatrixFrame expected = targetChild.GameEntity.GetGlobalFrame().TransformToParent(Frame(false));
                Assert.True((expected.origin - item.GameEntity.GetGlobalFrame().origin).Length < 0.001f);
                var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
                output.WriteLine($"{outcome.Kind} parent=ship-child key={outcome.ParentShipObjectKey} index={outcome.ParentShipObjectIndex}: MessagePacket.Data={MessagePacket.Create(outcome, serializer).Data.Length} bytes");
            });
        }, realParenting: true, shipEngine);
    }
#endif

    [Fact]
    public void AllUnresolvedCapacity_RejectsNewWorkWithoutEvictingAdmittedShots()
    {
        RunClients((shooter, peer, native) =>
        {
            NetworkAgentShoot shot = shooter.Shoot();
            peer.Receive(shot);
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                var agents = peer.Instance.Resolve<INetworkAgentRegistry>();
                Assert.True(agents.RemoveAgent(peer.VictimId));
                agents.ForgetCosmeticAgent(peer.Victim);
            });
            NetworkMissileOutcome outcome = null!;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(true), shooter.Victim);
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Instance.Call(() =>
            {
                for (int i = 1; i <= 8192; i++)
                {
                    long sequence = shot.ShotSequence + i;
                    if (i < 8192)
                        peer.Broker.Publish(this, new NetworkAgentShoot(shot.AgentId, shot.Position, shot.Velocity,
                            shot.PackedOrientation, shot.ExactOrientation, shot.HasRigidBody, shot.MissileItemId,
                            shot.ItemModifierId, shot.Banner, shot.BaseSpeed, shot.Speed, shot.CurrentUsageIndex, sequence));
                    peer.Broker.Publish(this, new NetworkMissileOutcome(MissileHandler.CreateMissileItemId(shot.AgentId, sequence),
                        outcome.Kind, outcome.Origin, outcome.Rotation, outcome.VictimId, outcome.BoneIndex,
                        outcome.RemainingLifeTime));
                }
                peer.Handler.DrainPendingShots();
                var unresolved = (System.Collections.IDictionary)AccessTools.Field(typeof(MissileHandler), "replayOutcomes").GetValue(peer.Handler)!;
                var pending = (System.Collections.IDictionary)AccessTools.Field(typeof(MissileHandler), "pendingOutcomes").GetValue(peer.Handler)!;
                Assert.Equal(8192, unresolved.Count);
                int remainingSlots = 8192 - pending.Count;
                for (int i = 0; i < remainingSlots; i++)
                {
                    long sequence = shot.ShotSequence + 8194 + i;
                    peer.Broker.Publish(this, new NetworkMissileOutcome(MissileHandler.CreateMissileItemId(shot.AgentId, sequence),
                        outcome.Kind, outcome.Origin, outcome.Rotation, outcome.VictimId, outcome.BoneIndex,
                        outcome.RemainingLifeTime));
                }
                Assert.Equal(8192, pending.Count);
                peer.Broker.Publish(this, outcome);
                Assert.Equal(8192, pending.Count);
                Assert.False(pending.Contains(outcome.WorldItemId));
                long rejectedSequence = shot.ShotSequence + 8193;
                peer.Broker.Publish(this, new NetworkAgentShoot(shot.AgentId, shot.Position, shot.Velocity,
                    shot.PackedOrientation, shot.ExactOrientation, shot.HasRigidBody, shot.MissileItemId,
                    shot.ItemModifierId, shot.Banner, shot.BaseSpeed, shot.Speed, shot.CurrentUsageIndex, rejectedSequence));
                peer.Handler.DrainPendingShots();
                Assert.False(peer.Handler.IsReconstructionPending(shot.AgentId, rejectedSequence));
                Assert.Equal(8192, unresolved.Count);
                Assert.Single(peer.Mission.Shell._missilesDictionary);
                Assert.True(peer.Instance.Resolve<INetworkAgentRegistry>().TryRegisterAgent("peer", peer.VictimId, peer.Victim));
                peer.Handler.DrainPendingShots();
                Assert.Equal(8192, native.Attachments.Count(value => ReferenceEquals(value.Victim, peer.Victim)));
                Assert.Empty(unresolved);
                Assert.Empty(peer.Mission.Shell._missilesDictionary);
            });
        });
    }

    [Fact]
    public void CapacityPressure_EvictsCompletedHistoryBeforeAnUnresolvedShot()
    {
        RunClients((shooter, peer, native) =>
        {
            NetworkAgentShoot shot = shooter.Shoot();
            peer.Receive(shot);
            long secondSequence = shot.ShotSequence + 8193;
            peer.Receive(new NetworkAgentShoot(shot.AgentId, shot.Position, shot.Velocity, shot.PackedOrientation,
                shot.ExactOrientation, shot.HasRigidBody, shot.MissileItemId, shot.ItemModifierId, shot.Banner,
                shot.BaseSpeed, shot.Speed, shot.CurrentUsageIndex, secondSequence));
            peer.Instance.Call(() => peer.Handler.DrainPendingShots());
            NetworkMissileOutcome? outcome = null;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(true), shooter.Victim);
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Instance.Call(() =>
            {
                for (int i = 1; i <= 8192; i++)
                {
                    long sequence = shot.ShotSequence + i;
                    peer.Broker.Publish(this, new NetworkAgentShoot(shot.AgentId, shot.Position, shot.Velocity,
                        shot.PackedOrientation, shot.ExactOrientation, shot.HasRigidBody, shot.MissileItemId,
                        shot.ItemModifierId, shot.Banner, shot.BaseSpeed, shot.Speed, shot.CurrentUsageIndex, sequence));
                    peer.Broker.Publish(this, new NetworkMissileOutcome(MissileHandler.CreateMissileItemId(shot.AgentId, sequence),
                        outcome!.Kind, outcome.Origin, outcome.Rotation, outcome.VictimId, outcome.BoneIndex,
                        outcome.RemainingLifeTime));
                }
                peer.Broker.Publish(this, new NetworkMissileOutcome(MissileHandler.CreateMissileItemId(shot.AgentId, secondSequence),
                    outcome!.Kind, outcome.Origin, outcome.Rotation, outcome.VictimId, outcome.BoneIndex,
                    outcome.RemainingLifeTime));
                Assert.Single(native.Attachments, value => ReferenceEquals(value.Victim, peer.Victim));
                peer.Handler.DrainPendingShots();
                Assert.Equal(8193, native.Attachments.Count(value => ReferenceEquals(value.Victim, peer.Victim)));
                Assert.Single(peer.Mission.Shell._missilesDictionary);
            });
            peer.Receive(outcome!);
            peer.Instance.Call(() =>
            {
                Assert.Empty(peer.Mission.Shell._missilesDictionary);
                Assert.Equal(8194, native.Attachments.Count(value => ReferenceEquals(value.Victim, peer.Victim)));
            });
        });
    }

    [Fact]
    public void MissingVictim_ExpiresAtTheOriginalDeadlineWithoutRemovingTheReplay()
    {
        RunClients((shooter, peer, native) =>
        {
            peer.Receive(shooter.Shoot());
            peer.Instance.Call(() =>
            {
                peer.Handler.DrainPendingShots();
                var agents = peer.Instance.Resolve<INetworkAgentRegistry>();
                Assert.True(agents.RemoveAgent(peer.VictimId));
                agents.ForgetCosmeticAgent(peer.Victim);
            });
            NetworkMissileOutcome? outcome = null;
            shooter.Instance.Call(() =>
            {
                shooter.Contact(Assert.Single(shooter.Mission.Shell._missilesDictionary).Value,
                    Mission.MissileCollisionReaction.Stick, Frame(true), shooter.Victim);
                outcome = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
            });
            peer.Receive(outcome!);
            peer.Instance.Call(() =>
            {
                var unresolved = (System.Collections.IDictionary)AccessTools.Field(typeof(MissileHandler), "replayOutcomes").GetValue(peer.Handler)!;
                object replay = Assert.Single(unresolved.Values.Cast<object>());
                PropertyInfo expires = AccessTools.Property(replay.GetType(), "Expires");
                DateTime deadline = (DateTime)expires.GetValue(replay)!;
                peer.Handler.DrainPendingShots();
                Assert.Equal(deadline, (DateTime)expires.GetValue(replay)!);
                MethodInfo prune = AccessTools.Method(typeof(MissileHandler), "PruneOutcomes");
                prune.Invoke(peer.Handler, new object[] { deadline.AddTicks(-1) });
                Assert.Single(unresolved);
                Assert.Single(peer.Mission.Shell._missilesDictionary);
                prune.Invoke(peer.Handler, new object[] { deadline });
                Assert.Empty(unresolved);
                Assert.True(peer.Instance.Resolve<INetworkAgentRegistry>().TryRegisterAgent("peer", peer.VictimId, peer.Victim));
                peer.Handler.DrainPendingShots();
                Assert.Single(peer.Mission.Shell._missilesDictionary);
                Assert.DoesNotContain(native.Attachments, value => ReferenceEquals(value.Victim, peer.Victim));
            });
        });
    }

    [Theory]
    [InlineData(MissileOutcomeKind.Ground, false)]
    [InlineData(MissileOutcomeKind.Ground, true)]
    [InlineData(MissileOutcomeKind.BounceSettled, false)]
    [InlineData(MissileOutcomeKind.Body, true)]
    [InlineData(MissileOutcomeKind.Shield, true)]
    public void OutcomeWire_RoundTripsFramesAndMeasuresBytes(MissileOutcomeKind kind, bool exact)
    {
        RunClients((shooter, peer, native) =>
        {
            shooter.Shoot();
            shooter.Instance.Call(() =>
            {
                Mission.Missile missile = Assert.Single(shooter.Mission.Shell._missilesDictionary).Value;
                MatrixFrame frame = Frame(exact);
                bool attach = kind is MissileOutcomeKind.Body or MissileOutcomeKind.Shield;
                shooter.Contact(missile, kind == MissileOutcomeKind.BounceSettled
                    ? Mission.MissileCollisionReaction.BounceBack : Mission.MissileCollisionReaction.Stick,
                    frame, attach ? shooter.Victim : null, kind == MissileOutcomeKind.Shield);
                if (kind == MissileOutcomeKind.BounceSettled)
                    Assert.Single(shooter.Items.GetAll()).Value.DisableDynamicBody();
                var original = Assert.Single(shooter.Network.NetworkSentMessages.GetMessages<NetworkMissileOutcome>());
                var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
                var packet = MessagePacket.Create(original, serializer);
                var copy = Assert.IsType<NetworkMissileOutcome>(serializer.Deserialize<IMessage>(packet.Data));
                Assert.Equal(original.WorldItemId, copy.WorldItemId);
                Assert.Equal(original.Kind, copy.Kind);
                Assert.Equal(frame.origin, copy.Origin);
                Assert.Equal(original.Rotation, copy.Rotation);
                Assert.Equal(exact ? 9 : 4, copy.Rotation.Length);
                Assert.Equal(attach ? shooter.VictimId : (Guid?)null, copy.VictimId);
                Assert.Equal(original.BoneIndex, copy.BoneIndex);
                Assert.Equal(kind == MissileOutcomeKind.Shield ? 0 : original.BoneIndex, copy.BoneIndex);
                Assert.Equal(kind == MissileOutcomeKind.Shield ? EquipmentIndex.Weapon1 : EquipmentIndex.WeaponItemBeginSlot, copy.ShieldSlot);
                Assert.Equal(original.ParentMissionObjectId, copy.ParentMissionObjectId);
                Assert.Equal(original.ParentWorldItemId, copy.ParentWorldItemId);
                Assert.Equal(original.ParentShipId, copy.ParentShipId);
                Assert.Equal(original.RemainingLifeTime, copy.RemainingLifeTime);
                output.WriteLine($"{kind} exact={exact}: MessagePacket.Data={packet.Data.Length} bytes; rotation={copy.Rotation.Length * 4} bytes");
            });
        });
    }

    private void RunClients(Action<Client, Client, NativeFixture> test, bool realParenting = false,
        INavalShipEngine? shipEngine = null, bool bufferVictim = false)
    {
        using var engine = new MissionEngineFixture();
        using var native = new NativeFixture();
        if (realParenting) native.EnableRealParenting();
        EnvironmentInstance first = Clients.First();
        EnvironmentInstance second = Clients.Skip(1).First();
        SetControllerId(first, "shooter");
        SetControllerId(second, "peer");
        ItemObject? item = null;
        first.Call(() =>
        {
            using var allowed = new AllowedThread();
            item = new ItemObject { StringId = "outcome_javelin" };
            item.AddWeapon(new WeaponComponentData(item, WeaponClass.Javelin,
                WeaponFlags.RangedWeapon | WeaponFlags.Consumable), null);
#if DEBUG
            item.Weight = 1f;
            item.PrimaryWeapon.WeaponLength = 100;
            item.PrimaryWeapon.WeaponFlags |= WeaponFlags.AmmoSticksWhenShot;
#endif
        });
        Guid shooterId = Guid.NewGuid();
        Guid victimId = Guid.NewGuid();
        Client? shooter = null;
        Client? peer = null;
        first.Call(() => shooter = new Client(first, engine, native, item!, shooterId, victimId, shipEngine, bufferVictim));
        second.Call(() => peer = new Client(second, engine, native, item!, shooterId, victimId, shipEngine));
        native.ApplyProductPatches();
        try { test(shooter!, peer!, native); }
        finally
        {
            first.Call(() => shooter!.Dispose());
            second.Call(() => peer!.Dispose());
        }
    }

    private static MatrixFrame Frame(bool skewed)
    {
        Mat3 rotation = Mat3.Identity;
        rotation.RotateAboutUp(0.63f);
        rotation.RotateAboutSide(-0.21f);
        if (skewed) rotation.s *= 1.15f;
        return new MatrixFrame(rotation, new Vec3(123.456f, -78.901f, 2.345f));
    }

    private static void AssertFrame(MatrixFrame expected, MatrixFrame actual, bool exact)
    {
        Assert.Equal(expected.origin, actual.origin);
        if (exact)
        {
            Assert.Equal(expected.rotation.s, actual.rotation.s);
            Assert.Equal(expected.rotation.f, actual.rotation.f);
            Assert.Equal(expected.rotation.u, actual.rotation.u);
        }
        else
        {
            Assert.True((expected.rotation.s - actual.rotation.s).Length < 0.000002f);
            Assert.True((expected.rotation.f - actual.rotation.f).Length < 0.000002f);
            Assert.True((expected.rotation.u - actual.rotation.u).Length < 0.000002f);
        }
    }

    private static readonly object NativeObjectLock = new();

    // NativeObject's type initializer reads the engine's class table once and stays failed if that throws, which a
    // headless entity comparison would do; run it against an empty table first so every later test can build entities.
    internal static void InitializeNativeObject()
    {
        lock (NativeObjectLock)
        {
            var managed = AccessTools.Field(AccessTools.TypeByName("TaleWorlds.DotNet.LibraryApplicationInterface"), "IManaged");
            object? original = managed.GetValue(null);
            managed.SetValue(null, typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), Type.EmptyTypes)!
                .MakeGenericMethod(managed.FieldType, typeof(EmptyEngineClassTable)).Invoke(null, null));
            try
            {
                RuntimeHelpers.RunClassConstructor(AccessTools.TypeByName("TaleWorlds.DotNet.NativeObject").TypeHandle);
            }
            finally
            {
                managed.SetValue(null, original);
            }
        }
    }

    public class EmptyEngineClassTable : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == "GetClassTypeDefinitionCount") return 0;
            throw new InvalidOperationException("Unexpected native call: " + targetMethod.Name);
        }
    }

    public class EntityEngine : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Call { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Call(targetMethod!, args!);
    }

    private sealed class Client : IDisposable
    {
        private readonly ItemObject shield = MissileShotReplayTests.CreateItem("missile_outcome_shield",
            WeaponClass.LargeShield, WeaponFlags.HasHitPoints | WeaponFlags.CanBlockRanged, usingTableau: false);
        private readonly ItemObject arrow = MissileShotReplayTests.CreateItem("missile_outcome_arrow",
            WeaponClass.Arrow, WeaponFlags.RangedWeapon | WeaponFlags.Consumable, usingTableau: false);
        private readonly NativeFixture native;
        public EnvironmentInstance Instance { get; }
        public MockMission Mission { get; }
        public Agent Shooter { get; }
        public Agent Victim { get; }
        public Guid VictimId { get; }
        public MissionWeapon Weapon { get; }
        public IMessageBroker Broker { get; }
        public MockBattleNetwork Network { get; }
        public NetworkWorldItemRegistry Items { get; } = new();
        public NetworkShipRegistry Ships { get; } = new();
        public RecordingSpawner Spawner { get; }
        public MissileHandler Handler { get; }
        public WeaponDropHandler Drops { get; }
        public IDeathDropTracker DeathDrops { get; }
        private readonly WeaponPickupHandler pickups;

        public Client(EnvironmentInstance instance, MissionEngineFixture engine, NativeFixture native,
            ItemObject item, Guid shooterId, Guid victimId, INavalShipEngine? shipEngine, bool bufferVictim = false)
        {
            this.native = native;
            Instance = instance;
            VictimId = victimId;
            Mission = engine.CreateMission(instance);
            if (native.RealParenting)
            {
                Mission.Shell.Scene = ObjectHelper.SkipConstructor<Scene>();
                GC.SuppressFinalize(Mission.Shell.Scene);
                Mission.Shell.CurrentState = TaleWorlds.MountAndBlade.Mission.State.Continuing;
            }
            Mission.Shell._missilesDictionary = new Dictionary<int, Mission.Missile>();
            Mission.Shell._missilesList = new MBList<Mission.Missile>();
            AccessTools.Field(typeof(Mission), "_missionObjects").SetValue(Mission.Shell, new MBList<MissionObject>());
            Shooter = Mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            Victim = Mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop).Controller(AgentControllerType.None));
            // The native fixture's default offhand slot, since a shield outcome attaches only to a slot holding a shield.
            HoldShield(EquipmentIndex.Weapon1);
            var agents = instance.Resolve<INetworkAgentRegistry>();
            Assert.True(agents.TryRegisterAgent("shooter", shooterId, Shooter));
            if (!bufferVictim) Assert.True(agents.TryRegisterAgent("peer", victimId, Victim));
            MBObjectManager.Instance.RegisterObject(item);
            var weapon = new MissionWeapon(item, null, null);
            weapon.Amount = 1;
            Weapon = weapon;
            Assert.True(instance.Resolve<IObjectManager>().AddExisting(item.StringId, item));
            Broker = instance.Resolve<IMessageBroker>();
            Network = instance.Resolve<MockBattleNetwork>();
            Network.RouteMessages = false;
            Spawner = new RecordingSpawner(native);
            native.Spawners[Mission.Shell] = Spawner;
            IWeaponDropWorldItemSpawner spawner = native.RealParenting ? new WeaponDropWorldItemSpawner() : Spawner;
            Handler = new MissileHandler(Network, Broker, agents, new MissileOrientationCodec(), spawner, Items,
                new MissionObjectPath(), instance.Resolve<IAgentVisualActionAccessor>(), shipEngine);
            DeathDrops = instance.Resolve<IDeathDropTracker>();
            Drops = new WeaponDropHandler(agents, Items, Broker, Network, instance.Resolve<IObjectManager>(), spawner,
                instance.Resolve<IControllerIdProvider>(), DeathDrops);
            // The controller id lets this client ask the host for a resync, as the production handler can.
            pickups = new WeaponPickupHandler(agents, Items, Network, Broker, instance.Resolve<IObjectManager>(),
                instance.Resolve<IControllerIdProvider>());
            var controller = ObjectHelper.SkipConstructor<CoopBattleController>();
            var component = new Mock<ICoopMissionComponent>();
            component.SetupGet(value => value.MissileHandler).Returns(Handler);
            component.SetupGet(value => value.AgentRegistry).Returns(agents);
            component.SetupGet(value => value.ShipRegistry).Returns(Ships);
            typeof(CoopMissionController).GetField("coopMissionComponent", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(controller, component.Object);
            Mission.Shell.MissionBehaviors.Add(controller);
        }

        // Call on the game thread: publishes the picker's pickup of the item and returns the one message it sent.
        public NetworkWeaponPickedup PickUp(Agent picker, SpawnedItemEntity item)
        {
            int sent = Network.NetworkSentMessages.GetMessages<NetworkWeaponPickedup>().Count();
            Broker.Publish(this, new WeaponPickedup(picker, item, EquipmentIndex.Weapon0, Weapon.Item, null, null,
                new AgentEquipmentData(EquipmentIndex.Weapon0, EquipmentIndex.None, 0), 0, 1, 1, 0, true, Weapon));
            var pickups = Network.NetworkSentMessages.GetMessages<NetworkWeaponPickedup>().ToList();
            Assert.Equal(sent + 1, pickups.Count);
            return pickups[sent];
        }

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

        public NetworkAgentShoot Shoot(int missileIndex = 7)
        {
            NetworkAgentShoot? shot = null;
            Instance.Call(() =>
            {
                int sent = Network.NetworkSentMessages.GetMessages<NetworkAgentShoot>().Count();
                var missile = new Mission.Missile(Mission.Shell, missileIndex, native.NewEntity(), Shooter, Weapon, null);
                Mission.Shell._missilesDictionary[missileIndex] = missile;
                Mission.Shell._missilesList.Add(missile);
                Broker.Publish(this, new AgentShoot(Shooter, Weapon, Vec3.Zero, Vec3.Forward, Mat3.Identity,
                    50f, 50f, false, missileIndex));
                var shots = Network.NetworkSentMessages.GetMessages<NetworkAgentShoot>().ToList();
                Assert.Equal(sent + 1, shots.Count);
                shot = shots[sent];
            });
            return shot!;
        }

        public void HoldShield(EquipmentIndex slot) => Victim.Equipment[slot] = new MissionWeapon(shield, null, null);

        public void StickArrows(int count)
        {
            for (int i = 0; i < count; i++)
            {
                MatrixFrame frame = MatrixFrame.Identity;
                Victim.AttachWeaponToBone(new MissionWeapon(arrow, null, null), null, 0, ref frame);
            }
        }

        public void Receive(IMessage message)
        {
            var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
            byte[] wire = MessagePacket.Create(message, serializer).Data;
            Instance.Call(() => Broker.Publish(this, serializer.Deserialize<IMessage>(wire)));
        }

        public void Contact(Mission.Missile missile, Mission.MissileCollisionReaction reaction,
            MatrixFrame? frame = null, Agent? victim = null, bool shield = false, MissionObject? parent = null)
        {
            Mission.Shell.HandleMissileCollisionReaction(missile.Index, reaction, frame ?? MatrixFrame.Identity,
                true, missile.ShooterAgent, victim, shield, 7, parent, Vec3.Zero, Vec3.Zero, -1);
            Mission.Shell.OnMissileRemoved(missile.Index);
        }

        public void Dispose()
        {
            Handler.Dispose();
            Drops.Dispose();
            pickups.Dispose();
        }
    }

    private sealed class RecordingSpawner : IWeaponDropWorldItemSpawner
    {
        private readonly NativeFixture native;
        public Dictionary<SpawnedItemEntity, MatrixFrame> Frames { get; } = new();
        public Dictionary<SpawnedItemEntity, MissionObject> Parents { get; } = new();
        public Dictionary<SpawnedItemEntity, MatrixFrame> LocalFrames { get; } = new();
        public int SpawnCount { get; private set; }
        public bool IsReady { get; set; } = true;
        public RecordingSpawner(NativeFixture native) => this.native = native;
        public bool IsPresent(SpawnedItemEntity item) => Frames.ContainsKey(item);
        public bool IsRemoved(SpawnedItemEntity item) => !Frames.ContainsKey(item);
        public bool TryGetState(SpawnedItemEntity item, out MatrixFrame frame, out float remainingLifeTime)
        {
            remainingLifeTime = 175f;
            if (Parents.TryGetValue(item, out var parent))
                Frames[item] = parent.GameEntity.GetGlobalFrame().TransformToParent(LocalFrames[item]);
            return Frames.TryGetValue(item, out frame);
        }
        public bool TrySpawn(ref MissionWeapon weapon, Mission.WeaponSpawnFlags spawnFlags, bool hasLifeTime,
            float remainingLifeTime, MatrixFrame frame, out SpawnedItemEntity item, MissionObject? parent = null,
            GameEntity? attachmentParent = null)
        {
            SpawnCount++;
            item = ObjectHelper.SkipConstructor<SpawnedItemEntity>();
            item._weapon = weapon;
            item.SpawnFlags = spawnFlags;
            item.Id = new MissionObjectId(100 + SpawnCount, true);
            GameEntity entity = native.NewEntity();
            item._ownerGameEntity = entity;
            item._gameEntity = entity.WeakEntity;
            Frames.Add(item, parent == null ? frame : parent.GameEntity.GetGlobalFrame().TransformToParent(in frame));
            if (parent != null)
            {
                Parents[item] = parent;
                LocalFrames[item] = frame;
                native.SetParent(entity, parent);
            }
            native.ItemSpawners[item] = this;
            return true;
        }
        public bool TryRemove(SpawnedItemEntity item) => Frames.Remove(item);
    }

    private sealed partial class NativeFixture : IDisposable
    {
        private static NativeFixture current = null!;
        private readonly Harmony harmony = new("e2e.missile-outcome." + Guid.NewGuid().ToString("N"));
        private readonly Dictionary<GameEntity, SpawnedItemEntity?> entities = new();
        public Dictionary<UIntPtr, MatrixFrame> EntityFrames { get; } = new();
        public Dictionary<Mission, RecordingSpawner> Spawners { get; } = new();
        public Dictionary<SpawnedItemEntity, RecordingSpawner> ItemSpawners { get; } = new();
        public HashSet<GameEntity> RemovedEntities { get; } = new();
        public List<Attachment> Attachments { get; } = new();
        public Dictionary<Agent, EquipmentIndex> OffhandSlots { get; } = new();
        public Dictionary<Mission, int> MissionObjectReads { get; } = new();
        public int ReconstructedMissiles { get; private set; }
        public int SnapCalls { get; private set; }
        public int PickupCalls { get; private set; }
        public MatrixFrame? DropFrameOverride { get; set; }
        public MissionObject? SettleParent { get; set; }
        public Dictionary<SpawnedItemEntity, GameEntity?> SnapParents { get; } = new();
        private readonly Dictionary<UIntPtr, GameEntity> parents = new();
        private readonly Dictionary<UIntPtr, List<GameEntity>> children = new();
        private readonly Dictionary<UIntPtr, List<ScriptComponentBehavior>> scripts = new();
        private readonly Dictionary<UIntPtr, string> names = new();
        private FieldInfo? entityBridge;
        private object? originalEntityBridge;
        public bool RealParenting { get; private set; }
        public sealed record Attachment(Agent Victim, bool Shield, int Index, MatrixFrame Frame);

        public NativeFixture()
        {
            current = this;
            Patch(typeof(ScriptComponentBehavior), "CacheEditableFieldsForAllScriptComponents", nameof(Skip));
            harmony.Patch(AccessTools.Method(typeof(GameEntity), nameof(GameEntity.GetFirstScriptOfType))
                .MakeGenericMethod(typeof(SpawnedItemEntity)), prefix: Method(nameof(GetItem)));
            Patch(typeof(GameEntity), nameof(GameEntity.Remove), nameof(RemoveEntity));
            Patch(typeof(GameEntity), nameof(GameEntity.SetVisibilityExcludeParents), nameof(Skip));
            Patch(typeof(GameEntity), nameof(GameEntity.CreateFromWeakEntity), nameof(FromWeak));
            Patch(typeof(WeakGameEntity), nameof(WeakGameEntity.GetGlobalFrame), nameof(WeakGlobalFrame));
            Patch(typeof(WeakGameEntity), "get_Parent", nameof(WeakParent));
            Patch(typeof(MissionWeapon), nameof(MissionWeapon.GetWeaponData), nameof(SkipWeaponData));
            Patch(typeof(MissionWeapon), nameof(MissionWeapon.GetWeaponStatsDataForUsage), nameof(SkipStats));
            Patch(typeof(Mission), nameof(Mission.AddMissileSingleUsageAux), nameof(AddMissile));
            Patch(typeof(Mission), nameof(Mission.PrepareMissileWeaponForDrop), nameof(Skip));
            Patch(typeof(Mission), nameof(Mission.RemoveMissileAsClient), nameof(RemoveMissile));
            Patch(typeof(Mission), nameof(Mission.SpawnWeaponAsDropFromMissile), nameof(DropMissile));
            Patch(typeof(Agent), nameof(Agent.AttachWeaponToBone), nameof(AttachBody));
            Patch(typeof(Mission), nameof(Mission.SpawnAttachedWeaponOnCorpse), nameof(SpawnOnCorpse));
            Patch(typeof(Agent), nameof(Agent.AttachWeaponToWeapon), nameof(AttachShield));
            Patch(typeof(Agent), nameof(Agent.GetOffhandWieldedItemIndex), nameof(Offhand));
            Patch(typeof(Mission), "get_MissionObjects", nameof(ReadMissionObjects));
            Patch(typeof(SpawnedItemEntity), nameof(SpawnedItemEntity.DisableDynamicBody), nameof(DisablePhysics));
            Patch(typeof(SpawnedItemEntity), nameof(SpawnedItemEntity.StopPhysicsAndSetFrameForClient), nameof(Snap));
            Patch(typeof(WeaponPickupHandler), "ApplyWorldItemPickup", nameof(Pickup));
            Patch(typeof(WeaponPickupHandler), nameof(WeaponPickupHandler.IsWorldItemAvailable), nameof(AvailableItem));
            Patch(typeof(Agent), nameof(Agent.EquipWeaponWithNewEntity), nameof(Equip));
            Patch(typeof(AgentEquipmentData), nameof(AgentEquipmentData.Apply), nameof(Skip));
        }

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
                        // The fixture's prefix returns false once it has set the amount on the picker's mirror.
                        bool handled = !MissionEngineFixture.Agent_SetWeaponAmountInSlot(
                            picker, (EquipmentIndex)(int)args[1]!, (short)args[2]!, (bool)args[3]!);
                        if (handled) return null;
                        throw new InvalidOperationException("SetWeaponAmountInSlot not handled: " +
                            "no mirror for the picker or enforcePrimaryItem was false");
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
            if (current.ItemSpawners.TryGetValue(spawnedItemEntity, out var spawner)) spawner.TryRemove(spawnedItemEntity);
            spawnedItemEntity._isDeactivated = true;
            return false;
        }

        public void EnableRealParenting()
        {
            // Initialize NativeObject under the empty engine-class table before allocating a Scene shell.
            NewEntity();
            RealParenting = true;
            entityBridge = AccessTools.Field(AccessTools.TypeByName("TaleWorlds.Engine.EngineApplicationInterface"), "IGameEntity");
            originalEntityBridge = entityBridge.GetValue(null);
            object proxy = typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), Type.EmptyTypes)!
                .MakeGenericMethod(entityBridge.FieldType, typeof(EntityEngine)).Invoke(null, null)!;
            ((EntityEngine)proxy).Call = InvokeEntity;
            entityBridge.SetValue(null, proxy);
            harmony.Patch(AccessTools.Method(typeof(GameEntityExtensions), nameof(GameEntityExtensions.Instantiate),
                new[] { typeof(Scene), typeof(MissionWeapon), typeof(bool), typeof(bool) }), prefix: Method(nameof(InstantiateWeapon)));
            Patch(typeof(Mission), "SpawnWeaponAux", nameof(InitializeWeapon));
            // Rebuild callers after the terminal native stubs, keeping vanilla's managed parenting intact.
            harmony.Patch(AccessTools.Method(typeof(Mission), nameof(Mission.SpawnWeaponWithNewEntityAux)),
                postfix: Method(nameof(RebuildCollision)));
        }

        public GameEntity EntityOf(WeakGameEntity entity) => entities.Keys.Single(value => value.Pointer == entity.Pointer);
        public GameEntity? ParentOf(WeakGameEntity entity) => parents.GetValueOrDefault(entity.Pointer);
        public void SetParent(GameEntity entity, MissionObject parent) => parents[entity.Pointer] = EntityOf(parent.GameEntity);

        public MatrixFrame GlobalFrame(UIntPtr pointer) => parents.TryGetValue(pointer, out var parent)
            ? GlobalFrame(parent.Pointer).TransformToParent(EntityFrames[pointer]) : EntityFrames[pointer];

        private object? InvokeEntity(MethodInfo method, object?[] args)
        {
            UIntPtr pointer = args.Length > 0 && args[0] is UIntPtr value ? value : UIntPtr.Zero;
            switch (method.Name)
            {
                case "GetName": return names[pointer];
                case "GetParentPointer": return parents.GetValueOrDefault(pointer)?.Pointer ?? UIntPtr.Zero;
                case "GetParent": return parents.GetValueOrDefault(pointer);
                case "GetChildCount": return children[pointer].Count;
                case "GetChildPointer": return children[pointer][(int)args[1]!].Pointer;
                case "GetChild": return children[pointer][(int)args[1]!];
                case "GetScriptComponentCount": return scripts[pointer].Count;
                case "GetScriptComponentAtIndex": return scripts[pointer][(int)args[1]!];
                case "GetGlobalFrame": args[1] = GlobalFrame(pointer); return null;
                case "SetGlobalFrame":
                    var frame = (MatrixFrame)args[1]!;
                    EntityFrames[pointer] = parents.TryGetValue(pointer, out var frameParent)
                        ? GlobalFrame(frameParent.Pointer).TransformToLocalNonOrthogonal(in frame) : frame;
                    return null;
                case "AddChild":
                    var childPointer = (UIntPtr)args[1]!;
                    MatrixFrame global = GlobalFrame(childPointer);
                    if (parents.TryGetValue(childPointer, out var oldParent))
                        children[oldParent.Pointer].RemoveAll(child => child.Pointer == childPointer);
                    parents[childPointer] = entities.Keys.Single(entity => entity.Pointer == pointer);
                    children[pointer].Add(entities.Keys.Single(entity => entity.Pointer == childPointer));
                    if ((bool)args[2]!)
                        EntityFrames[childPointer] = GlobalFrame(pointer).TransformToLocalNonOrthogonal(in global);
                    return null;
                case "CreateAndAddScriptComponent":
                    var entity = entities.Keys.Single(entity => entity.Pointer == pointer);
                    var item = ObjectHelper.SkipConstructor<SpawnedItemEntity>();
                    item._ownerGameEntity = entity;
                    item._gameEntity = entity.WeakEntity;
                    item.Id = new MissionObjectId(100 + entities.Count, true);
                    entities[entity] = item;
                    scripts[pointer].Add(item);
                    Mission.Current._missionObjects.Add(item);
                    return null;
                case "Remove":
                    RemovedEntities.Add(entities.Keys.Single(value => value.Pointer == pointer));
                    foreach (SpawnedItemEntity removed in scripts[pointer].OfType<SpawnedItemEntity>())
                        removed._ownerGameEntity = null;
                    return null;
                case "GetSkeleton": return null;
                case "GetBodyFlags": return (uint)0;
                case "SetVisibilityExcludeParents":
                case "SetPhysicsState":
                case "BurstEntityParticle":
                case "SetFrameChanged": return null;
                default: throw new InvalidOperationException("Unexpected native entity call: " + method.Name);
            }
        }

        private static bool InstantiateWeapon(ref GameEntity __result)
        {
            __result = current.NewEntity();
            return false;
        }

        private static bool InitializeWeapon(WeakGameEntity weaponEntity, MissionWeapon weapon,
            Mission.WeaponSpawnFlags spawnFlags, bool hasLifeTime, ref SpawnedItemEntity __result)
        {
            __result = current.entities[current.EntityOf(weaponEntity)]!;
            __result._weapon = weapon;
            __result.SpawnFlags = spawnFlags;
            __result._hasLifeTime = hasLifeTime;
            __result._deletionTimer = new TaleWorlds.Core.Timer(Mission.Current.CurrentTime, 175f);
            return false;
        }

        public void ApplyProductPatches()
        {
            var targets = new[]
            {
                (typeof(MissileCollisionPatch), typeof(Mission), nameof(Mission.HandleMissileCollisionReaction)),
                (typeof(MissileItemDropPatch), typeof(Mission), nameof(Mission.SpawnWeaponAsDropFromMissile)),
                (typeof(MissileCorpseItemPatch), typeof(Mission), nameof(Mission.SpawnAttachedWeaponOnCorpse)),
                (typeof(MissileRemovedPatch), typeof(Mission), nameof(Mission.OnMissileRemoved)),
                (typeof(MissilePhysicsSettledPatch), typeof(SpawnedItemEntity), nameof(SpawnedItemEntity.DisableDynamicBody)),
#if DEBUG
                (typeof(MissileForcedBouncePatch), typeof(Mission), nameof(Mission.MissileHitCallback)),
#endif
            };
            foreach (var (patchType, targetType, name) in targets)
            {
                MethodInfo target = AccessTools.Method(targetType, name);
                Patches? patches = Harmony.GetPatchInfo(target);
                if (patches == null || !patches.Prefixes.Concat(patches.Postfixes).Concat(patches.Transpilers)
                    .Any(patch => patch.PatchMethod.DeclaringType == patchType))
                    harmony.CreateClassProcessor(patchType).Patch();
            }
            // Rebuild after native stubs are installed, including when the environment already applied the category.
            harmony.Patch(AccessTools.Method(typeof(Mission), nameof(Mission.HandleMissileCollisionReaction)),
                postfix: Method(nameof(RebuildCollision)));
        }

        public GameEntity NewEntity()
        {
            InitializeNativeObject();
            var entity = ObjectHelper.SkipConstructor<GameEntity>();
            GC.SuppressFinalize(entity);
            AccessTools.DeclaredProperty(AccessTools.TypeByName("TaleWorlds.DotNet.NativeObject"), "Pointer")
                .SetValue(entity, new UIntPtr((uint)entities.Count + 1));
            entities.Add(entity, null);
            EntityFrames[entity.Pointer] = MatrixFrame.Identity;
            children[entity.Pointer] = new List<GameEntity>();
            scripts[entity.Pointer] = new List<ScriptComponentBehavior>();
            names[entity.Pointer] = "entity";
            return entity;
        }

        public MissionObject AddParent(Client client, int id, MatrixFrame frame, bool runtime = false, bool worldItem = false)
        {
            MissionObject parent = worldItem ? ObjectHelper.SkipConstructor<SpawnedItemEntity>()
                : ObjectHelper.SkipConstructor<SynchedMissionObject>();
            parent.Id = new MissionObjectId(id, runtime);
            GameEntity entity = NewEntity();
            parent._gameEntity = entity.WeakEntity;
            EntityFrames[entity.Pointer] = frame;
            client.Mission.Shell._missionObjects.Add(parent);
            scripts[entity.Pointer].Add(parent);
            if (parent is SpawnedItemEntity item)
            {
                item._ownerGameEntity = entity;
                client.Spawner.Frames[item] = frame;
                ItemSpawners[item] = client.Spawner;
            }
            return parent;
        }

        public MissionObject AddShipChild(Client client, MissionObject hull, int id, MatrixFrame localFrame)
        {
            var platform = NewEntity();
            names[platform.Pointer] = "platform";
            hull.GameEntity.AddChild(platform.WeakEntity);
            var child = AddParent(client, id, localFrame, runtime: true);
            names[child.GameEntity.Pointer] = "ballista";
            platform.AddChild(EntityOf(child.GameEntity));
            var other = ObjectHelper.SkipConstructor<SynchedMissionObject>();
            other._gameEntity = child.GameEntity;
            scripts[child.GameEntity.Pointer].Insert(0, other);
            return child;
        }

        public DestructableComponent AddDestructible(Client client, int id, MatrixFrame frame,
            out GameEntity state, out GameEntity broken)
        {
            var root = NewEntity();
            EntityFrames[root.Pointer] = frame;
            var parent = ObjectHelper.SkipConstructor<DestructableComponent>();
            parent._gameEntity = root.WeakEntity;
            parent.Id = new MissionObjectId(id, false);
            scripts[root.Pointer].Add(parent);
            client.Mission.Shell._missionObjects.Add(parent);
            state = NewEntity();
            broken = NewEntity();
            names[broken.Pointer] = "broken";
            root.AddChild(state);
            root.AddChild(broken);
            parent.CurrentState = state;
            parent._originalState = state;
            parent._referenceEntity = root;
            parent._destructionStates = new[] { "broken" };
            return parent;
        }
        private void Patch(Type type, string target, string prefix) =>
            harmony.Patch(AccessTools.Method(type, target), prefix: Method(prefix));
        private static HarmonyMethod Method(string name) => new(typeof(NativeFixture), name) { priority = Priority.First };
        private static bool Skip() => false;
        private static void RebuildCollision() { }
        private static bool SkipWeaponData(ref WeaponData __result) { __result = default; return false; }
        private static bool SkipStats(ref WeaponStatsData __result) { __result = default; return false; }
        private static bool GetItem(GameEntity __instance, ref SpawnedItemEntity? __result)
        {
            if (!current.entities.TryGetValue(__instance, out __result)) return true;
            return false;
        }
        private static bool RemoveEntity(GameEntity __instance)
        {
            current.RemovedEntities.Add(__instance);
            return false;
        }
        private static bool FromWeak(WeakGameEntity weakEntity, ref GameEntity? __result)
        {
            __result = current.entities.Keys.Single(value => value.Pointer == weakEntity.Pointer);
            return false;
        }
        private static bool WeakGlobalFrame(WeakGameEntity __instance, ref MatrixFrame __result)
        {
            if (!current.EntityFrames.ContainsKey(__instance.Pointer)) return true;
            __result = current.GlobalFrame(__instance.Pointer);
            return false;
        }
        private static bool WeakParent(WeakGameEntity __instance, ref WeakGameEntity __result)
        {
            __result = current.ParentOf(__instance)?.WeakEntity ?? WeakGameEntity.Invalid;
            return false;
        }
        private static bool AddMissile(out GameEntity missileEntity, ref int __result)
        {
            current.ReconstructedMissiles++;
            missileEntity = current.NewEntity();
            __result = 50 + current.ReconstructedMissiles;
            return false;
        }
        private static bool RemoveMissile(Mission __instance, int missileIndex)
        {
            __instance.OnMissileRemoved(missileIndex);
            return false;
        }
        private static bool DropMissile(Mission __instance, int missileIndex, MissionObject? attachedMissionObject,
            in MatrixFrame attachLocalFrame,
            Mission.WeaponSpawnFlags spawnFlags, ref MissionObjectId __result)
        {
            if (current.RealParenting) return true;
            Mission.Missile missile = __instance._missilesDictionary[missileIndex];
            MissionWeapon weapon = missile.Weapon;
            current.Spawners[__instance].TrySpawn(ref weapon, spawnFlags, true, 175f,
                current.DropFrameOverride ?? attachLocalFrame, out var item, attachedMissionObject);
            current.entities[missile.Entity] = item;
            __result = item.Id;
            return false;
        }
        private static bool AttachBody(Agent __instance, MissionWeapon weapon, sbyte boneIndex,
            ref MatrixFrame attachLocalFrame)
        {
            current.Attachments.Add(new Attachment(__instance, false, boneIndex, attachLocalFrame));
            (__instance._attachedWeapons ??= new()).Add((weapon, attachLocalFrame, boneIndex));
            return false;
        }
        private static bool SpawnOnCorpse(Mission __instance, Agent agent, int attachedWeaponIndex,
            ref SpawnedItemEntity __result)
        {
            MissionWeapon weapon = agent.GetAttachedWeapon(attachedWeaponIndex);
            Assert.True(current.Spawners[__instance].TrySpawn(ref weapon, Mission.WeaponSpawnFlags.AsMissile, false, 0f,
                agent.GetAttachedWeaponFrame(attachedWeaponIndex), out __result));
            return false;
        }
        private static bool AttachShield(Agent __instance, EquipmentIndex slotIndex, ref MatrixFrame attachLocalFrame)
        {
            current.Attachments.Add(new Attachment(__instance, true, (int)slotIndex, attachLocalFrame));
            return false;
        }
        private static bool Offhand(Agent __instance, ref EquipmentIndex __result)
        {
            __result = current.OffhandSlots.TryGetValue(__instance, out var slot) ? slot : EquipmentIndex.Weapon1;
            return false;
        }
        private static void ReadMissionObjects(Mission __instance)
        {
            current.MissionObjectReads.TryGetValue(__instance, out int reads);
            current.MissionObjectReads[__instance] = reads + 1;
        }
        private static bool DisablePhysics(SpawnedItemEntity __instance)
        {
            __instance._physicsStopped = true;
            if (current.SettleParent != null)
            {
                if (current.RealParenting)
                {
                    MatrixFrame global = __instance.GameEntity.GetGlobalFrame();
                    __instance._groundEntityWhenDisabled = current.EntityOf(current.SettleParent.GameEntity);
                    current.SettleParent.GameEntity.AddChild(__instance.GameEntity);
                    __instance.GameEntity.SetGlobalFrame(in global);
                    return false;
                }
                var spawner = current.ItemSpawners[__instance];
                MatrixFrame frame = spawner.Frames[__instance];
                var parent = current.SettleParent;
                __instance._groundEntityWhenDisabled = current.entities.Keys.Single(value => value.Pointer == parent.GameEntity.Pointer);
                spawner.Parents[__instance] = parent;
                spawner.LocalFrames[__instance] = parent.GameEntity.GetGlobalFrame().TransformToLocalNonOrthogonal(in frame);
            }
            return false;
        }
        private static bool Snap(SpawnedItemEntity __instance, MatrixFrame frame, GameEntity? parent)
        {
            current.SnapCalls++;
            __instance._physicsStopped = true;
            current.SnapParents[__instance] = parent;
            if (current.RealParenting)
            {
                parent?.AddChild(__instance._ownerGameEntity);
                MatrixFrame global = parent == null ? frame : parent.GetGlobalFrame().TransformToParent(in frame);
                __instance.GameEntity.SetGlobalFrame(in global);
                return false;
            }
            current.ItemSpawners[__instance].Frames[__instance] = parent == null
                ? frame : current.EntityFrames[parent.Pointer].TransformToParent(in frame);
            return false;
        }
        // Vanilla deletes a world item once its pickup succeeds.
        private static bool Pickup(SpawnedItemEntity worldItem)
        {
            if (current.ItemSpawners.TryGetValue(worldItem, out var spawner)) Assert.True(spawner.TryRemove(worldItem));
            current.PickupCalls++;
            return false;
        }
        private static bool AvailableItem(ref bool __result) { __result = true; return false; }
        private static bool Equip(Agent __instance, EquipmentIndex slotIndex, ref MissionWeapon weapon)
        {
            __instance.Equipment[slotIndex] = weapon;
            return false;
        }
        public void Dispose()
        {
            harmony.UnpatchAll(harmony.Id);
#if DEBUG
            if (bounceModelsInstalled) MissionGameModels.Current = previousBounceModels;
            if (bounceVoiceBridge != null) bounceVoiceBridge.SetValue(null, previousBounceVoices);
#endif
            if (entityBridge != null) entityBridge.SetValue(null, originalEntityBridge);
            current = null!;
        }
    }
}
