using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using Common.Logging;
using Common.Messaging;
using Common.PacketHandlers;
using Common.Serialization;
using E2E.Tests.Environment.Extensions;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Locations;
using LiteNetLib;
using Missions;
using Missions.Agents;
using Missions.Agents.Handlers;
using Missions.Agents.Packets;
using Missions.Messages;
using Missions.Services.Network;
using Moq;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;
using AgentData = Missions.Agents.Packets.AgentData;

namespace E2E.Tests.Services.Missions;

public class MountedPuppetMovementTests : MissionTestEnvironment
{
    public MountedPuppetMovementTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void RiderAndStandaloneMountSamples_ShareOrderingOnlyForTheSameAuthority(
        bool sameAuthority, bool standaloneArrivesLast)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");
        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer riderSender = RegisterMovementSender(peer, "rider-owner");
            NetPeer horseSender = sameAuthority ? riderSender : RegisterMovementSender(peer, "horse-owner");
            string horseOwner = sameAuthority ? "rider-owner" : "horse-owner";
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var handler = peer.Resolve<ICoopMissionComponent>().AgentMovementHandler;
            Guid riderId = Guid.NewGuid();
            Guid horseId = Guid.NewGuid();
            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount();
            Assert.True(registry.TryRegisterAgent("rider-owner", riderId, 1, rider, 3));
            Assert.True(registry.TryRegisterAgent(horseOwner, horseId, 2, horse, 7));
            Agent sourceHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            sourceHorseMirror.Position = new Vec3(2f, 0f, 0f);
            var mounted = CreateAgentData(new Vec3(2f, 0f, 1f), Vec2.Forward, 2f,
                new AgentMountData(sourceHorse, mountAgentId: horseId, mountAuthorityRevision: 7));
            var riddenPacket = new MovementPacket(new[] { riderId }, new[] { mounted },
                "rider-owner", new[] { 3L }, sampleSequence: 10);
            sourceHorseMirror.Position = new Vec3(4f, 0f, 0f);
            var standalonePacket = new MountMovementPacket(new[] { horseId },
                new[] { new AgentMountData(sourceHorse, horseId) }, horseOwner, new[] { 7L },
                sampleSequence: standaloneArrivesLast ? 9 : 20);

            if (standaloneArrivesLast)
            {
                peer.SimulatePacket(riderSender, riddenPacket);
                Assert.Same(horse, rider.MountAgent);
                handler.Interpolator.Tick(1f / 60f);
                var onFoot = CreateAgentData(new Vec3(3f, 0f, 0f), Vec2.Forward, 1f, null);
                peer.SimulatePacket(riderSender, new MovementPacket(new[] { riderId }, new[] { onFoot },
                    "rider-owner", new[] { 3L }, sampleSequence: 11));
                Assert.False(rider.HasMount);
                Assert.False(handler.Interpolator.TryGetTargetFrame(horse, out _, out _, out _));
                peer.SimulatePacket(horseSender, standalonePacket);
                Assert.Equal(!sameAuthority,
                    handler.Interpolator.TryGetTargetFrame(horse, out _, out _, out _));
            }
            else
            {
                peer.SimulatePacket(horseSender, standalonePacket);
                Assert.True(handler.Interpolator.TryGetTargetFrame(horse, out var position, out _, out long sequence));
                peer.SimulatePacket(riderSender, riddenPacket);
                Assert.Equal(!sameAuthority, rider.HasMount);
                Assert.True(handler.Interpolator.TryGetTargetFrame(rider, out var riderPosition, out _, out _));
                Assert.Equal(mounted.Position, riderPosition);
                if (sameAuthority)
                {
                    Assert.True(handler.Interpolator.TryGetTargetFrame(horse, out var retained, out _, out long retainedSequence));
                    Assert.Equal(position, retained);
                    Assert.Equal(sequence, retainedSequence);
                    handler.Interpolator.Tick(1f / 60f);
                    Assert.True(handler.Interpolator.TryGetTargetFrame(horse, out retained, out _, out retainedSequence));
                    Assert.Equal(position, retained);
                    Assert.Equal(sequence, retainedSequence);

                    peer.SimulatePacket(riderSender, new MovementPacket(new[] { riderId }, new[] { mounted },
                        "rider-owner", new[] { 3L }, sampleSequence: 21));
                    Assert.Same(horse, rider.MountAgent);
                    Assert.True(handler.Interpolator.TryGetTargetFrame(rider, out var mountedPosition, out _, out long mountedSequence));
                    peer.SimulatePacket(horseSender, new MountMovementPacket(new[] { horseId },
                        standalonePacket.Mounts, horseOwner, new[] { 7L }, sampleSequence: 23));
                    peer.SimulatePacket(riderSender, new MovementPacket(new[] { riderId }, new[] { mounted },
                        "rider-owner", new[] { 3L }, sampleSequence: 22));
                    Assert.False(handler.Interpolator.TryGetTargetFrame(horse, out _, out _, out _));
                    Assert.True(handler.Interpolator.TryGetTargetFrame(rider, out var retainedMountedPosition, out _, out long retainedMountedSequence));
                    Assert.Equal(mountedPosition, retainedMountedPosition);
                    Assert.Equal(mountedSequence, retainedMountedSequence);
                }
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObsoleteRiderSample_CannotReverseMountTransition(bool newerMounted)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");
        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var handler = peer.Resolve<ICoopMissionComponent>().AgentMovementHandler;
            Guid riderId = Guid.NewGuid();
            Guid horseId = Guid.NewGuid();
            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount();
            Assert.True(registry.TryRegisterAgent("owner", riderId, rider));
            Assert.True(registry.TryRegisterAgent("owner", horseId, horse));
            Agent sourceHorse = mock.SpawnMount();
            var mounted = CreateAgentData(new Vec3(2f, 0f, 1f), Vec2.Forward, 2f,
                new AgentMountData(sourceHorse, horseId));
            var onFoot = CreateAgentData(new Vec3(1f, 0f, 0f), Vec2.Forward, 1f, null);
            var newer = newerMounted ? mounted : onFoot;
            var older = newerMounted ? onFoot : mounted;
            handler.HandlePacket(sender, new MovementPacket(new[] { riderId }, new[] { newer }, sampleSequence: 2));
            handler.Interpolator.Tick(1f / 60f);
            Assert.Equal(newerMounted, rider.HasMount);
            Assert.True(handler.Interpolator.TryGetTargetFrame(rider, out var position, out _, out long sequence));

            handler.HandlePacket(sender, new MovementPacket(new[] { riderId }, new[] { older }, sampleSequence: 1));
            handler.Interpolator.Tick(1f / 60f);
            Assert.Equal(newerMounted, rider.HasMount);
            Assert.True(handler.Interpolator.TryGetTargetFrame(rider, out var retained, out _, out long retainedSequence));
            Assert.Equal(position, retained);
            Assert.Equal(sequence, retainedSequence);
        });
    }

    [Fact]
    public void MovementPacket_DisablesPuppetHorseAi_AndRestoresTheOwnerDirectionsAfterTeleport()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var riderId = Guid.NewGuid();
            var horseId = Guid.NewGuid();

            Agent puppetRider = SpawnRider(mock);
            Agent puppetHorse = mock.SpawnMount(puppetRider);
            Assert.True(AgentMirror.TryGet(puppetRider, out var puppetRiderMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            puppetHorseMirror.Controller = AgentControllerType.AI;
            Assert.True(registry.TryRegisterAgent("owner", riderId, puppetRider));
            Assert.True(registry.TryRegisterAgent("owner", horseId, puppetHorse));

            Agent sourceHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            sourceHorseMirror.Position = new Vec3(1f, 0f, 0f);
            sourceHorseMirror.MovementDirection = new Vec2(0f, 1f);
            sourceHorseMirror.LookDirection = new Vec3(0f, 1f, 0f);
            sourceHorseMirror.RealGlobalVelocity = new Vec3(3f, 4f, 12f);

            AgentData data = CreateMountedData(
                riderPosition: new Vec3(1f, 0f, 1f),
                riderDirection: new Vec2(1f, 0f),
                ownerSpeed: 2f,
                mountData: new AgentMountData(sourceHorse, horseId),
                riderLookDirection: new Vec3(-1f, 0f, 0f));

            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(new[] { riderId }, new[] { data }));

            Assert.Equal(AgentControllerType.None, puppetHorseMirror.Controller);
            Assert.Equal(5f, puppetHorseMirror.MaximumSpeedLimit);
            Assert.False(puppetHorseMirror.LastMaximumSpeedLimitIsMultiplier);
            Assert.Equal(1, puppetHorseMirror.SetMaximumSpeedLimitCalls);

            component.AgentMovementHandler.Interpolator.Tick(1f / 60f);

            Assert.Equal(data.MovementDirection, puppetRiderMirror.MovementDirection);
            Assert.Equal(sourceHorseMirror.MovementDirection, puppetHorseMirror.MovementDirection);
            Assert.Equal(1, puppetHorseMirror.TeleportToPositionCalls);
            Assert.InRange(puppetHorseMirror.Position.X, 0.19f, 0.21f);
        });
    }

    [Fact]
    public void MovementPacket_ReplaysRemoteSyntheticMountTurnAfterNativeTick()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var riderId = Guid.NewGuid();
            var horseId = Guid.NewGuid();

            Agent puppetRider = SpawnRider(mock);
            Agent puppetHorse = mock.SpawnMount(puppetRider);
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            puppetHorseMirror.HasVisualSkeleton = true;
            Assert.True(registry.TryRegisterAgent("owner", riderId, puppetRider));
            Assert.True(registry.TryRegisterAgent("owner", horseId, puppetHorse));

            Agent sourceHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            sourceHorseMirror.RealGlobalVelocity = Vec3.Zero;
            sourceHorseMirror.Action0Index = 101;

            const int turnActionIndex = 902;
            AgentData turnData = CreateMountedData(
                riderPosition: Vec3.Zero,
                riderDirection: Vec2.Forward,
                ownerSpeed: 0f,
                mountData: new AgentMountData(
                    sourceHorse,
                    mountAgentId: horseId,
                    mountAction0TurnDirection: AgentMountData.TurnRight,
                    mountAction0TurnActionIndex: turnActionIndex,
                    mountAction0TurnProgress: 0.25f));
            Assert.Equal(
                0.25f,
                turnData.MountData.MountAction0Progress,
                precision: 3);
            Assert.True(
                turnData.MountData.MountSpeed
                    <= AgentMountData.StationarySpeedThreshold);
            Assert.Equal(
                AgentMountData.TurnRight,
                turnData.MountData.MountAction0TurnDirection);
            Assert.Equal(
                turnActionIndex,
                turnData.MountData.MountAction0TurnActionIndex);

            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(
                    new[] { riderId },
                    new[] { turnData }, sampleSequence: 1));
            Assert.True(puppetRider.HasMount);
            Assert.Same(puppetHorse, puppetRider.MountAgent);
            Assert.Equal(0, puppetHorseMirror.SetActionChannelCalls);
            puppetHorseMirror.SkeletonAction0Index =
                ActionIndexCache.act_none.Index;

            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();

            Assert.Equal(
                turnActionIndex,
                puppetHorseMirror.SkeletonAction0Index);
            Assert.Equal(
                0.25f,
                puppetHorseMirror.RawVisualAction0Progress,
                precision: 3);
            Assert.Equal(
                -0.2f,
                puppetHorseMirror.LastAgentVisualActionBlendPeriodOverride);

            AgentData settledData = CreateMountedData(
                riderPosition: Vec3.Zero,
                riderDirection: Vec2.Forward,
                ownerSpeed: 0f,
                mountData: new AgentMountData(sourceHorse, horseId));
            PropertyInfo wireProperty = typeof(AgentMountData).GetProperty(
                "MountAction0TurnActionIndexWire",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(wireProperty);
            Assert.Equal(0, wireProperty.GetValue(settledData.MountData));
            Assert.Equal(
                AgentMountData.NoActionIndex,
                ProtoBuf.Serializer.DeepClone(settledData.MountData)
                    .MountAction0TurnActionIndex);
            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(
                    new[] { riderId },
                    new[] { settledData }, sampleSequence: 2));

            AgentData resumedTurnData = CreateMountedData(
                riderPosition: Vec3.Zero,
                riderDirection: Vec2.Forward,
                ownerSpeed: 0f,
                mountData: new AgentMountData(
                    sourceHorse,
                    mountAgentId: horseId,
                    mountAction0TurnDirection: AgentMountData.TurnRight,
                    mountAction0TurnActionIndex: turnActionIndex,
                    mountAction0TurnProgress: 0.1f,
                    mountAction0IsSyntheticTurn: true));
            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(
                    new[] { riderId },
                    new[] { resumedTurnData }, sampleSequence: 3));
            puppetHorseMirror.SkeletonAction0Index =
                ActionIndexCache.act_none.Index;
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();
            Assert.Equal(
                0.1f,
                puppetHorseMirror.RawVisualAction0Progress,
                precision: 3);

            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(
                    new[] { riderId },
                    new[] { settledData }, sampleSequence: 4));
            puppetHorseMirror.SkeletonAction0Index =
                ActionIndexCache.act_none.Index;
            int installsBeforeGrace =
                puppetHorseMirror.InstallAgentVisualActionCalls;

            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();
            int installsAfterGrace =
                puppetHorseMirror.InstallAgentVisualActionCalls;
            puppetHorseMirror.SkeletonAction0Index =
                ActionIndexCache.act_none.Index;
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();

            Assert.True(installsAfterGrace > installsBeforeGrace);
            Assert.Equal(
                installsAfterGrace,
                puppetHorseMirror.InstallAgentVisualActionCalls);

            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(
                    new[] { riderId },
                    new[] { turnData }, sampleSequence: 5));
            Assert.True(registry.TryTransferAuthority("peer", riderId));
            puppetHorseMirror.SkeletonAction0Index =
                ActionIndexCache.act_none.Index;
            int installsBeforeAuthorityTransferReplay =
                puppetHorseMirror.InstallAgentVisualActionCalls;
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();
            Assert.Equal(
                installsBeforeAuthorityTransferReplay,
                puppetHorseMirror.InstallAgentVisualActionCalls);
        });
    }

    [Fact]
    public void ApplyMount_CapsAStationaryPuppetAtZeroUsingHorizontalSpeed()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceHorse = mock.SpawnMount();
            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            sourceHorseMirror.RealGlobalVelocity = new Vec3(0f, 0f, 3f);
            puppetHorseMirror.Controller = AgentControllerType.None;

            new AgentMountData(sourceHorse).ApplyMount(puppetHorse);

            Assert.Equal(0f, puppetHorseMirror.MaximumSpeedLimit);
            Assert.False(puppetHorseMirror.LastMaximumSpeedLimitIsMultiplier);
            Assert.Equal(1, puppetHorseMirror.SetMaximumSpeedLimitCalls);
        });
    }

    [Fact]
    public void ApplyMount_DoesNotRewriteMatchingEmptyActionChannels()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceHorse = mock.SpawnMount();
            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));

            new AgentMountData(sourceHorse).ApplyMount(puppetHorse);

            Assert.Equal(0, puppetHorseMirror.SetActionChannelCalls);
            Assert.Equal(0, puppetHorseMirror.SetCurrentActionProgressCalls);
        });
    }

    [Fact]
    public void ApplyMount_DoesNotRewriteMatchingContinuousStateOrSpeedLimit()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceHorse = mock.SpawnMount();
            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetMirror));

            sourceMirror.MovementDirection = new Vec2(0.25f, 0.75f);
            sourceMirror.LookDirection = new Vec3(0f, 1f, 0f);
            sourceMirror.InputVector = new Vec2(0.5f, 0.5f);
            sourceMirror.RealGlobalVelocity = new Vec3(3f, 4f, 0f);
            sourceMirror.MovementFlags =
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnRight;
            puppetMirror.MovementDirection = sourceMirror.MovementDirection;
            puppetMirror.LookDirection = sourceMirror.LookDirection;
            puppetMirror.InputVector = sourceMirror.InputVector;
            puppetMirror.MaximumSpeedLimit = 5f;
            puppetMirror.MovementFlags = sourceMirror.MovementFlags;

            new AgentMountData(sourceHorse).ApplyMount(puppetHorse);

            Assert.Equal(0, puppetMirror.SetMovementDirectionCalls);
            Assert.Equal(0, puppetMirror.SetLookDirectionCalls);
            Assert.Equal(0, puppetMirror.SetMovementInputCalls);
            Assert.Equal(0, puppetMirror.SetMovementFlagsCalls);
            Assert.Equal(0, puppetMirror.SetMaximumSpeedLimitCalls);
        });
    }

    [Fact]
    public void ApplyMount_DoesNotRewindMatchingActiveActionChannels()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceHorse = mock.SpawnMount();
            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            sourceHorseMirror.Action0Index = 1001;
            sourceHorseMirror.Action0Progress = 0.25f;
            sourceHorseMirror.Action1Index = 1002;
            sourceHorseMirror.Action1Progress = 0.2f;
            puppetHorseMirror.Action0Index = 1001;
            puppetHorseMirror.Action0Progress = 0.75f;
            puppetHorseMirror.Action1Index = 1002;
            puppetHorseMirror.Action1Progress = 0.8f;

            new AgentMountData(sourceHorse).ApplyMount(puppetHorse);

            Assert.Equal(0, puppetHorseMirror.SetActionChannelCalls);
            Assert.Equal(0, puppetHorseMirror.SetCurrentActionProgressCalls);
            Assert.Equal(0.75f, puppetHorseMirror.Action0Progress);
            Assert.Equal(0.8f, puppetHorseMirror.Action1Progress);
        });
    }

    [Fact]
    public void AgentData_AppliesRiderAndMountLocomotionFlagsWithoutClearingDefend()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceRider = SpawnRider(mock);
            Agent sourceHorse = mock.SpawnMount(sourceRider);
            Agent puppetRider = SpawnRider(mock);
            Agent puppetHorse = mock.SpawnMount(puppetRider);
            Assert.True(AgentMirror.TryGet(sourceRider, out var sourceRiderMirror));
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            Assert.True(AgentMirror.TryGet(puppetRider, out var puppetRiderMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            puppetRiderMirror.ClearLocomotionFlagsOnContinuousStateWrite = true;
            puppetHorseMirror.ClearLocomotionFlagsOnContinuousStateWrite = true;

            sourceRiderMirror.MovementFlags =
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnLeft |
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendUp;
            sourceHorseMirror.MovementFlags =
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnLeft;
            puppetRiderMirror.MovementFlags =
                Agent.MovementControlFlag.Backward |
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendRight;
            puppetHorseMirror.MovementFlags =
                Agent.MovementControlFlag.Backward |
                Agent.MovementControlFlag.DefendDown;

            new AgentData(sourceRider).Apply(puppetRider);

            Assert.Equal(
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnLeft |
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendRight,
                puppetRiderMirror.MovementFlags);
            Assert.Equal(
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnLeft |
                Agent.MovementControlFlag.DefendDown,
                puppetHorseMirror.MovementFlags);
        });
    }

    [Fact]
    public void ApplyMount_SettlesAStationaryPuppetGaitAndClearsItsInput()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceHorse = mock.SpawnMount();
            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            sourceHorseMirror.RealGlobalVelocity = Vec3.Zero;
            sourceHorseMirror.Action0Index = 101;
            sourceHorseMirror.InputVector = Vec2.Forward;
            puppetHorseMirror.Action0Index = 101;
            puppetHorseMirror.InputVector = Vec2.Forward;

            new AgentMountData(
                sourceHorse,
                mountAction0Speed: 1f,
                mountAction0IsLocomotion: true).ApplyMount(puppetHorse);

            Assert.Equal(ActionIndexCache.act_none.Index, puppetHorseMirror.Action0Index);
            Assert.Equal(Vec2.Zero, puppetHorseMirror.InputVector);
            Assert.Equal(1, puppetHorseMirror.SetActionChannelCalls);
            Assert.Equal(0, puppetHorseMirror.LastSetActionChannel);
        });
    }

    [Fact]
    public void ApplyMount_LeavesSyntheticStationaryTurnsToTheVisualTimeline()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceHorse = mock.SpawnMount();
            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            sourceHorseMirror.RealGlobalVelocity = Vec3.Zero;
            sourceHorseMirror.Action0Index = 101;
            sourceHorseMirror.Action0Progress = 0.9f;
            sourceHorseMirror.Action0Flags =
                AnimFlags.amf_priority_defend | AnimFlags.anf_cyclic;
            sourceHorseMirror.InputVector = new Vec2(0.4f, 0.6f);
            puppetHorseMirror.Action0Index = ActionIndexCache.act_none.Index;

            var mountData = new AgentMountData(
                sourceHorse,
                mountAction0Speed: 0.8f,
                mountAction0IsLocomotion: true,
                mountAction0TurnDirection: AgentMountData.TurnRight,
                mountAction0TurnActionIndex: 902,
                mountAction0TurnProgress: 0.35f);
            mountData.ApplyMount(puppetHorse);

            Assert.Equal(0UL, mountData.MountAction0Flag);
            Assert.Equal(0.35f, mountData.MountAction0Progress);
            Assert.Equal(1f, mountData.MountAction0Speed);
            Assert.False(mountData.MountAction0IsLocomotion);
            Assert.True(mountData.MountAction0IsSyntheticTurn);
            Assert.Equal(sourceHorseMirror.InputVector, puppetHorseMirror.InputVector);
            Assert.Equal(
                Agent.MovementControlFlag.None,
                puppetHorseMirror.MovementFlags);
            Assert.Equal(0, puppetHorseMirror.SetActionChannelCalls);
            Assert.Equal(0, puppetHorseMirror.SetMovementFlagsCalls);

            var newerMountData = new AgentMountData(
                sourceHorse,
                mountAction0TurnDirection: AgentMountData.TurnRight,
                mountAction0TurnActionIndex: 902,
                mountAction0TurnProgress: 0.65f);
            newerMountData.ApplyMount(puppetHorse);

            Assert.Equal(0f, puppetHorseMirror.Action0Progress);
            Assert.Equal(0, puppetHorseMirror.SetCurrentActionProgressCalls);

            var olderMountData = new AgentMountData(
                sourceHorse,
                mountAction0TurnDirection: AgentMountData.TurnRight,
                mountAction0TurnActionIndex: 902,
                mountAction0TurnProgress: 0.5f);
            olderMountData.ApplyMount(puppetHorse);

            Assert.Equal(0f, puppetHorseMirror.Action0Progress);
            Assert.Equal(0, puppetHorseMirror.SetCurrentActionProgressCalls);
            Assert.Equal(0, puppetHorseMirror.SetMovementFlagsCalls);

            const int unknownTurnActionIndex = 1000000;
            sourceHorseMirror.Action0Index = unknownTurnActionIndex;
            sourceHorseMirror.Action0Progress = 0.35f;
            sourceHorseMirror.Action0Flags = AnimFlags.anf_cyclic;
            var unknownTurnData = new AgentMountData(
                sourceHorse,
                mountAction0Speed: 0.7f,
                mountAction0TurnDirection: AgentMountData.TurnRight,
                mountAction0TurnActionIndex: unknownTurnActionIndex);
            unknownTurnData.ApplyMount(puppetHorse);

            Assert.False(unknownTurnData.MountAction0IsSyntheticTurn);
            Assert.Equal(0, puppetHorseMirror.SetActionChannelCalls);
            Assert.Equal(
                Agent.MovementControlFlag.TurnRight,
                puppetHorseMirror.MovementFlags);
        });
    }

    [Fact]
    public void ApplyMount_ClearsThePuppetGaitWhenTheOwnerActionIsNone()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceHorse = mock.SpawnMount();
            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            sourceHorseMirror.RealGlobalVelocity = Vec3.Zero;
            sourceHorseMirror.Action0Index = ActionIndexCache.act_none.Index;
            puppetHorseMirror.Action0Index = 101;

            new AgentMountData(sourceHorse).ApplyMount(puppetHorse);

            Assert.Equal(ActionIndexCache.act_none.Index, puppetHorseMirror.Action0Index);
            Assert.Equal(1, puppetHorseMirror.SetActionChannelCalls);
        });
    }

    [Fact]
    public void ApplyMount_UpdatesThePlaybackSpeedOfAnExistingMovingGait()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceHorse = mock.SpawnMount();
            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            sourceHorseMirror.RealGlobalVelocity = new Vec3(3f, 4f, 0f);
            sourceHorseMirror.Action0Index = 101;
            puppetHorseMirror.Action0Index = 101;

            new AgentMountData(sourceHorse, mountAction0Speed: 0.65f).ApplyMount(puppetHorse);

            Assert.Equal(0.65f, puppetHorseMirror.Action0Speed);
            Assert.Equal(1, puppetHorseMirror.SetCurrentActionSpeedCalls);
            Assert.Equal(0, puppetHorseMirror.SetActionChannelCalls);
        });
    }

    [Fact]
    public void PollMovement_StartsAndBroadcastsAStationaryTurnWhenFacingChangesDuringIdle()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var horseId = Guid.NewGuid();

            Agent sourceHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            sourceHorseMirror.MovementDirection = Vec2.Forward;
            sourceHorseMirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            sourceHorseMirror.Action0Index = 101;
            Assert.True(registry.TryRegisterAgent("peer", horseId, sourceHorse));

            component.AgentMovementHandler.PollMovement(0f);
            sourceHorseMirror.RealGlobalVelocity = Vec3.Zero;
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Equal(0, sourceHorseMirror.SetActionChannelCalls);
            network.NetworkSentPackets.Packets.Clear();

            sourceHorseMirror.MovementDirection = new Vec2(-0.007f, 0.999975f);
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Equal(0, sourceHorseMirror.SetActionChannelCalls);
            sourceHorseMirror.MovementDirection = new Vec2(-0.014f, 0.999902f);
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Equal(0, sourceHorseMirror.SetActionChannelCalls);
            network.NetworkSentPackets.Packets.Clear();

            sourceHorseMirror.MovementDirection = new Vec2(-0.021f, 0.99978f);
            component.AgentMovementHandler.PollMovement(0.025f);

            int turnActionIndex = ActionIndexCache.Create("act_horse_turn_left").Index;
            Assert.Equal(101, sourceHorseMirror.Action0Index);
            Assert.Equal(0, sourceHorseMirror.SetActionChannelCalls);
            Assert.Equal(
                Agent.MovementControlFlag.None,
                sourceHorseMirror.MovementFlags);
            Assert.Equal(AgentControllerType.None, sourceHorseMirror.Controller);

            AgentMountData sentMount = Assert.Single(
                Assert.Single(network.NetworkSentPackets.GetPackets<MountMovementPacket>())
                    .Mounts);
            Assert.Equal(AgentMountData.TurnLeft, sentMount.MountAction0TurnDirection);
            Assert.Equal(turnActionIndex, sentMount.MountAction0TurnActionIndex);

            sourceHorseMirror.MovementDirection = new Vec2(-0.2f, 0.98f);
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Equal(0, sourceHorseMirror.SetActionChannelCalls);
            Assert.Equal(
                Agent.MovementControlFlag.None,
                sourceHorseMirror.MovementFlags);
            Assert.Equal(AgentControllerType.None, sourceHorseMirror.Controller);
        });
    }

    [Fact]
    public void PollMovement_StartsAStationaryTurnWhenFacingChangesAsTheMountStops()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var horseId = Guid.NewGuid();

            Agent sourceHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            sourceHorseMirror.MovementDirection = Vec2.Forward;
            sourceHorseMirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            sourceHorseMirror.Action0Index = 101;
            Assert.True(registry.TryRegisterAgent("peer", horseId, sourceHorse));

            component.AgentMovementHandler.PollMovement(0f);
            network.NetworkSentPackets.Packets.Clear();

            sourceHorseMirror.MovementDirection = new Vec2(-1f, 0f);
            sourceHorseMirror.RealGlobalVelocity = Vec3.Zero;
            component.AgentMovementHandler.PollMovement(0.025f);

            int turnActionIndex = ActionIndexCache.Create("act_horse_turn_left").Index;
            Assert.Equal(101, sourceHorseMirror.Action0Index);
            Assert.Equal(0, sourceHorseMirror.SetActionChannelCalls);
            Assert.Equal(
                Agent.MovementControlFlag.None,
                sourceHorseMirror.MovementFlags);
            Assert.Equal(AgentControllerType.None, sourceHorseMirror.Controller);

            AgentMountData sentMount = Assert.Single(
                Assert.Single(network.NetworkSentPackets.GetPackets<MountMovementPacket>())
                    .Mounts);
            Assert.Equal(AgentMountData.TurnLeft, sentMount.MountAction0TurnDirection);
            Assert.Equal(turnActionIndex, sentMount.MountAction0TurnActionIndex);
        });
    }

    [Fact]
    public void PollMovement_PreservesTheTurnBaselineThroughAnIdlePhysicsPulse()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var horseId = Guid.NewGuid();

            Agent sourceHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            sourceHorseMirror.MovementDirection = Vec2.Forward;
            sourceHorseMirror.RealGlobalVelocity = Vec3.Zero;
            sourceHorseMirror.InputVector = Vec2.Zero;
            sourceHorseMirror.Action0Index = -1;
            Assert.True(registry.TryRegisterAgent("peer", horseId, sourceHorse));

            component.AgentMovementHandler.PollMovement(0.025f);
            network.NetworkSentPackets.Packets.Clear();

            sourceHorseMirror.MovementDirection = new Vec2(-0.087156f, 0.996195f);
            sourceHorseMirror.RealGlobalVelocity = new Vec3(0.89f, 0f, 0f);
            component.AgentMovementHandler.PollMovement(0.025f);
            sourceHorseMirror.RealGlobalVelocity = new Vec3(0.25f, 0f, 0f);
            component.AgentMovementHandler.PollMovement(0.025f);
            sourceHorseMirror.RealGlobalVelocity = Vec3.Zero;
            network.NetworkSentPackets.Packets.Clear();

            component.AgentMovementHandler.PollMovement(0.025f);

            AgentMountData sentMount = Assert.Single(
                Assert.Single(network.NetworkSentPackets.GetPackets<MountMovementPacket>())
                    .Mounts);
            Assert.Equal(AgentMountData.TurnLeft, sentMount.MountAction0TurnDirection);
            Assert.Equal(
                ActionIndexCache.Create("act_horse_turn_left").Index,
                sentMount.MountAction0TurnActionIndex);
        });
    }

    [Fact]
    public void PollMovement_ClearsASyntheticStationaryTurnAfterFacingStabilizes()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var horseId = Guid.NewGuid();

            Agent sourceHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            sourceHorseMirror.MovementDirection = Vec2.Forward;
            sourceHorseMirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            sourceHorseMirror.Action0Index = 101;
            Assert.True(registry.TryRegisterAgent("peer", horseId, sourceHorse));

            component.AgentMovementHandler.PollMovement(0f);
            sourceHorseMirror.RealGlobalVelocity = Vec3.Zero;
            component.AgentMovementHandler.PollMovement(0.025f);
            sourceHorseMirror.MovementDirection = new Vec2(-0.2f, 0.98f);
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Equal(
                Agent.MovementControlFlag.None,
                sourceHorseMirror.MovementFlags);
            Assert.Equal(AgentControllerType.None, sourceHorseMirror.Controller);
            Assert.NotNull(sourceHorse.CommonAIComponent);
            Assert.Single(
                sourceHorseMirror.Components.OfType<CommonAIComponent>());

            network.NetworkSentPackets.Packets.Clear();
            for (int i = 0; i < 100; i++)
                component.AgentMovementHandler.PollMovement(0.025f);

            Assert.Equal(
                Agent.MovementControlFlag.None,
                sourceHorseMirror.MovementFlags);
            Assert.Equal(AgentControllerType.AI, sourceHorseMirror.Controller);
            Assert.NotNull(sourceHorse.CommonAIComponent);
            Assert.Single(
                sourceHorseMirror.Components.OfType<CommonAIComponent>());
            AgentMountData finalMount = network.NetworkSentPackets
                .GetPackets<MountMovementPacket>()
                .Last()
                .Mounts
                .Single();
            Assert.Equal(
                AgentMountData.NoTurn,
                finalMount.MountAction0TurnDirection);
        });
    }

    [Fact]
    public void PollMovement_KeepsTheSyntheticTurnWhenNativeRealizesTheMatchingAction()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var riderId = Guid.NewGuid();
            var horseId = Guid.NewGuid();

            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            horseMirror.HasVisualSkeleton = true;
            horseMirror.SkeletonAction0Index = 101;
            horseMirror.MovementDirection = Vec2.Forward;
            horseMirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            horseMirror.Action0Index = 101;
            Assert.True(registry.TryRegisterAgent("peer", riderId, rider));
            Assert.True(registry.TryRegisterAgent("peer", horseId, horse));

            component.AgentMovementHandler.PollMovement(0f);
            horseMirror.MovementDirection = new Vec2(-1f, 0f);
            horseMirror.RealGlobalVelocity = Vec3.Zero;
            component.AgentMovementHandler.PollMovement(0.025f);
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();

            int turnActionIndex =
                ActionIndexCache.Create("act_horse_turn_left").Index;
            horseMirror.Action0Index = turnActionIndex;
            network.NetworkSentPackets.Packets.Clear();

            component.AgentMovementHandler.PollMovement(0.025f);
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();

            AgentMountData realizedMount = Assert.Single(
                    network.NetworkSentPackets.GetPackets<MovementPacket>())
                .Agents
                .Single()
                .MountData;
            Assert.Equal(
                AgentMountData.TurnLeft,
                realizedMount.MountAction0TurnDirection);
            Assert.Equal(turnActionIndex, realizedMount.MountAction0TurnActionIndex);
            Assert.Equal(0.0125f, realizedMount.MountAction0Progress, precision: 4);
            Assert.Equal(
                Agent.MovementControlFlag.None,
                horseMirror.MovementFlags);
            Assert.Equal(AgentControllerType.None, horseMirror.Controller);
            Assert.Equal(turnActionIndex, horseMirror.SkeletonAction0Index);
            Assert.Equal(0.0125f, horseMirror.RawVisualAction0Progress, precision: 4);
            Assert.Equal(1, horseMirror.InstallAgentVisualActionCalls);

            horseMirror.Action0Index = -1;
            network.NetworkSentPackets.Packets.Clear();
            component.AgentMovementHandler.PollMovement(0.025f);
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();

            AgentMountData replayedMount = Assert.Single(
                    network.NetworkSentPackets.GetPackets<MovementPacket>())
                .Agents
                .Single()
                .MountData;
            Assert.Equal(
                AgentMountData.TurnLeft,
                replayedMount.MountAction0TurnDirection);
            Assert.Equal(0.025f, replayedMount.MountAction0Progress, precision: 4);
            Assert.Equal(turnActionIndex, horseMirror.SkeletonAction0Index);
            Assert.Equal(0.025f, horseMirror.RawVisualAction0Progress, precision: 4);
            Assert.Equal(1, horseMirror.InstallAgentVisualActionCalls);

            const int wireTurnActionIndex = 902;
            horseMirror.Action0Index = wireTurnActionIndex;
            puppetHorseMirror.Action0Index = 101;
            AgentMountData receivedRealizedMount =
                ProtoBuf.Serializer.DeepClone(
                    new AgentMountData(
                        horse,
                        mountAction0TurnDirection: AgentMountData.TurnLeft,
                        mountAction0TurnActionIndex: wireTurnActionIndex,
                        mountAction0TurnProgress: 0.0125f,
                        mountAction0IsSyntheticTurn: true));
            Assert.True(receivedRealizedMount.MountAction0IsSyntheticTurn);
            Assert.Equal(
                0.0125f,
                receivedRealizedMount.MountAction0Progress,
                precision: 4);
            receivedRealizedMount.ApplyMount(puppetHorse);
            Assert.Equal(0, puppetHorseMirror.SetActionChannelCalls);
            Assert.Equal(101, puppetHorseMirror.Action0Index);

            AgentMountData receivedReplayedMount =
                ProtoBuf.Serializer.DeepClone(
                    new AgentMountData(
                        horse,
                        mountAction0TurnDirection: AgentMountData.TurnLeft,
                        mountAction0TurnActionIndex: wireTurnActionIndex,
                        mountAction0TurnProgress: 0.025f,
                        mountAction0IsSyntheticTurn: true));
            Assert.True(receivedReplayedMount.MountAction0IsSyntheticTurn);
            Assert.Equal(
                0.025f,
                receivedReplayedMount.MountAction0Progress,
                precision: 4);
            receivedReplayedMount.ApplyMount(puppetHorse);
            Assert.Equal(0, puppetHorseMirror.SetActionChannelCalls);
            Assert.Equal(0f, puppetHorseMirror.Action0Progress, precision: 4);
        });
    }

    [Fact]
    public void PollMovement_DrivesARiddenStationaryTurnForAFullStableWindow()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var riderId = Guid.NewGuid();
            var horseId = Guid.NewGuid();

            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            horseMirror.HasVisualSkeleton = true;
            horseMirror.SkeletonAction0Index = 101;
            horseMirror.MovementDirection = Vec2.Forward;
            horseMirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            horseMirror.Action0Index = 101;
            riderMirror.MovementFlags =
                Agent.MovementControlFlag.Backward |
                Agent.MovementControlFlag.DefendBlock;
            horseMirror.MovementFlags =
                Agent.MovementControlFlag.Forward;
            Assert.True(registry.TryRegisterAgent("peer", riderId, rider));
            Assert.True(registry.TryRegisterAgent("peer", horseId, horse));
            component.AgentMovementHandler.Configure(MovementCadenceProfile.Battle);
            Assert.True(component.AgentMovementHandler.TrySetForcedBulkHz(10, out _));

            component.AgentMovementHandler.PollMovement(0f);
            horseMirror.MovementDirection = new Vec2(-1f, 0f);
            horseMirror.RealGlobalVelocity = Vec3.Zero;
            network.NetworkSentPackets.Packets.Clear();
            component.AgentMovementHandler.PollMovement(0.1f);

            Assert.Equal(
                Agent.MovementControlFlag.Backward |
                    Agent.MovementControlFlag.DefendBlock,
                riderMirror.MovementFlags);
            Assert.Equal(
                Agent.MovementControlFlag.Forward,
                horseMirror.MovementFlags);
            Assert.Equal(AgentControllerType.None, horseMirror.Controller);
            AgentMountData initialMount = Assert.Single(
                    network.NetworkSentPackets.GetPackets<MovementPacket>())
                .Agents
                .Single()
                .MountData;
            Assert.Equal(
                AgentMountData.TurnLeft,
                initialMount.MountAction0TurnDirection);
            Assert.Equal(0f, initialMount.MountAction0Progress);
            Assert.Empty(
                network.NetworkSentPackets.GetPackets<MountMovementPacket>());
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();
            int turnActionIndex =
                ActionIndexCache.Create("act_horse_turn_left").Index;
            Assert.Equal(
                turnActionIndex,
                horseMirror.SkeletonAction0Index);
            Assert.Equal(0f, horseMirror.RawVisualAction0Progress);
            Assert.Equal(1, horseMirror.InstallAgentVisualActionCalls);
            Assert.Equal(
                -0.2f,
                horseMirror.LastAgentVisualActionBlendPeriodOverride);

            network.NetworkSentPackets.Packets.Clear();
            for (int i = 0; i < 5; i++)
            {
                riderMirror.MovementFlags =
                    Agent.MovementControlFlag.Backward |
                    Agent.MovementControlFlag.DefendBlock;
                horseMirror.MovementFlags =
                    Agent.MovementControlFlag.Forward;
                horseMirror.MovementDirection = new Vec2(
                    -1f,
                    0.001f * (i + 1));
                component.AgentMovementHandler.PollMovement(0.1f);
            }
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();

            Assert.Equal(
                5,
                network.NetworkSentPackets.GetPackets<MovementPacket>().Count());

            Assert.Equal(
                Agent.MovementControlFlag.Backward |
                    Agent.MovementControlFlag.DefendBlock,
                riderMirror.MovementFlags);
            Assert.Equal(
                Agent.MovementControlFlag.Forward,
                horseMirror.MovementFlags);
            Assert.Equal(AgentControllerType.None, horseMirror.Controller);
            Assert.Equal(
                turnActionIndex,
                horseMirror.SkeletonAction0Index);
            Assert.Equal(
                0.25f,
                horseMirror.RawVisualAction0Progress,
                precision: 3);
            Assert.Equal(1, horseMirror.InstallAgentVisualActionCalls);
            AgentMountData advancingMount = network.NetworkSentPackets
                .GetPackets<MovementPacket>()
                .Last()
                .Agents
                .Single()
                .MountData;
            Assert.Equal(
                AgentMountData.TurnLeft,
                advancingMount.MountAction0TurnDirection);
            Assert.Equal(
                0.25f,
                advancingMount.MountAction0Progress,
                precision: 3);

            for (int i = 5; i < 19; i++)
            {
                riderMirror.MovementFlags =
                    Agent.MovementControlFlag.Backward |
                    Agent.MovementControlFlag.DefendBlock;
                horseMirror.MovementFlags =
                    Agent.MovementControlFlag.Forward;
                horseMirror.MovementDirection = new Vec2(
                    -1f,
                    0.001f * (i + 1));
                component.AgentMovementHandler.PollMovement(0.1f);
            }
            component.AgentMovementHandler.PollMovement(0.1f);

            Assert.Equal(
                Agent.MovementControlFlag.Backward |
                    Agent.MovementControlFlag.DefendBlock,
                riderMirror.MovementFlags);
            Assert.Equal(
                Agent.MovementControlFlag.Forward,
                horseMirror.MovementFlags);
            Assert.Equal(AgentControllerType.AI, horseMirror.Controller);
            AgentMountData finalMount = network.NetworkSentPackets
                .GetPackets<MovementPacket>()
                .Last()
                .Agents
                .Single()
                .MountData;
            Assert.Equal(
                AgentMountData.NoTurn,
                finalMount.MountAction0TurnDirection);
        });
    }

    [Fact]
    public void PollMovement_CancelsTheSyntheticTurnWhenTheRiderStartsMoving()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var network = Assert.IsType<MockBattleNetwork>(peer.Resolve<IBattleNetwork>());
            var riderId = Guid.NewGuid();
            var horseId = Guid.NewGuid();

            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            horseMirror.MovementDirection = Vec2.Forward;
            horseMirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            horseMirror.Action0Index = 101;
            Assert.True(registry.TryRegisterAgent("peer", riderId, rider));
            Assert.True(registry.TryRegisterAgent("peer", horseId, horse));

            component.AgentMovementHandler.PollMovement(0f);
            horseMirror.MovementDirection = new Vec2(-1f, 0f);
            horseMirror.RealGlobalVelocity = Vec3.Zero;
            component.AgentMovementHandler.PollMovement(0.025f);
            Assert.Equal(AgentControllerType.None, horseMirror.Controller);

            riderMirror.InputVector = Vec2.Forward;
            network.NetworkSentPackets.Packets.Clear();
            component.AgentMovementHandler.PollMovement(0.025f);

            Assert.Equal(AgentControllerType.AI, horseMirror.Controller);
            AgentMountData resumedMount = Assert.Single(
                    network.NetworkSentPackets.GetPackets<MovementPacket>())
                .Agents
                .Single()
                .MountData;
            Assert.Equal(
                AgentMountData.NoTurn,
                resumedMount.MountAction0TurnDirection);
        });
    }

    [Fact]
    public void MountedFollow_ReplaysTheLatestOwnerInputsAfterNativeClearsThePuppet()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceRider = SpawnRider(mock);
            Agent sourceHorse = mock.SpawnMount(sourceRider);
            Agent puppetRider = SpawnRider(mock);
            Agent puppetHorse = mock.SpawnMount(puppetRider);
            Assert.True(AgentMirror.TryGet(sourceRider, out var sourceRiderMirror));
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            Assert.True(AgentMirror.TryGet(puppetRider, out var puppetRiderMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            puppetRiderMirror.ClearLocomotionFlagsOnContinuousStateWrite = true;
            puppetHorseMirror.ClearLocomotionFlagsOnContinuousStateWrite = true;

            sourceRiderMirror.Position = new Vec3(1f, 0f, 1f);
            sourceRiderMirror.MovementDirection = new Vec2(1f, 0f);
            sourceRiderMirror.LookDirection = new Vec3(-1f, 0f, 0f);
            sourceRider.MovementInputVector = new Vec2(0f, 1f);
            sourceRiderMirror.MovementFlags =
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnLeft;
            sourceHorseMirror.Position = new Vec3(1f, 0f, 0f);
            sourceHorseMirror.MovementDirection = new Vec2(1f, 0f);
            sourceHorseMirror.LookDirection = new Vec3(-1f, 0f, 0f);
            sourceHorseMirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            sourceHorse.MovementInputVector = new Vec2(0f, 1f);
            sourceHorseMirror.MovementFlags =
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnLeft;

            var data = new AgentData(sourceRider);
            data.Apply(puppetRider);
            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetMountedRiderTarget(puppetRider, data);

            puppetRiderMirror.MovementFlags =
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendUp;
            puppetRiderMirror.LookDirection = new Vec3(1f, 0f, 0f);
            puppetRider.MovementInputVector = Vec2.Zero;
            puppetHorseMirror.MovementFlags = Agent.MovementControlFlag.None;
            puppetHorseMirror.LookDirection = new Vec3(1f, 0f, 0f);
            puppetHorse.MovementInputVector = Vec2.Zero;

            interpolator.Tick(1f / 60f);

            Assert.Equal(
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnLeft |
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendUp,
                puppetRiderMirror.MovementFlags);
            Assert.Equal(
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnLeft,
                puppetHorseMirror.MovementFlags);
            Assert.Equal(sourceRiderMirror.LookDirection, puppetRiderMirror.LookDirection);
            Assert.Equal(sourceHorseMirror.LookDirection, puppetHorseMirror.LookDirection);
            Assert.Equal(sourceRider.MovementInputVector, puppetRider.MovementInputVector);
            Assert.Equal(sourceHorse.MovementInputVector, puppetHorse.MovementInputVector);
        });
    }

    [Fact]
    public void MountedFollow_AppliesRetainedContinuousStateOnceAfterTeleport()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceRider = SpawnRider(mock);
            Agent sourceHorse = mock.SpawnMount(sourceRider);
            Agent puppetRider = SpawnRider(mock);
            Agent puppetHorse = mock.SpawnMount(puppetRider);
            Assert.True(AgentMirror.TryGet(sourceRider, out var sourceRiderMirror));
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            Assert.True(AgentMirror.TryGet(puppetRider, out var puppetRiderMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));

            sourceRiderMirror.Position = new Vec3(2f, 0f, 1f);
            sourceRiderMirror.MovementDirection = new Vec2(1f, 0f);
            sourceRiderMirror.LookDirection = new Vec3(1f, 0f, 0f);
            sourceRiderMirror.InputVector = new Vec2(0f, 1f);
            sourceRiderMirror.MovementFlags = Agent.MovementControlFlag.Forward;
            sourceHorseMirror.Position = new Vec3(2f, 0f, 0f);
            sourceHorseMirror.MovementDirection = new Vec2(0f, 1f);
            sourceHorseMirror.LookDirection = new Vec3(0f, 1f, 0f);
            sourceHorseMirror.InputVector = new Vec2(0.5f, 0.5f);
            sourceHorseMirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            sourceHorseMirror.MovementFlags = Agent.MovementControlFlag.TurnRight;

            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetMountedRiderTarget(
                puppetRider,
                new AgentData(sourceRider));
            interpolator.Tick(1f / 60f);

            Assert.Equal(1, puppetHorseMirror.TeleportToPositionCalls);
            Assert.Equal(1, puppetRiderMirror.SetMovementDirectionCalls);
            Assert.Equal(1, puppetRiderMirror.SetLookDirectionCalls);
            Assert.Equal(1, puppetRiderMirror.SetMovementInputCalls);
            Assert.Equal(1, puppetRiderMirror.SetMovementFlagsCalls);
            Assert.Equal(1, puppetHorseMirror.SetMovementDirectionCalls);
            Assert.Equal(1, puppetHorseMirror.SetLookDirectionCalls);
            Assert.Equal(1, puppetHorseMirror.SetMovementInputCalls);
            Assert.Equal(1, puppetHorseMirror.SetMovementFlagsCalls);
        });
    }

    [Fact]
    public void MountedDisplayReplay_RestoresLatestOwnerLookWithoutChangingMovementState()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceRider = SpawnRider(mock);
            Agent sourceHorse = mock.SpawnMount(sourceRider);
            Agent puppetRider = SpawnRider(mock);
            Agent puppetHorse = mock.SpawnMount(puppetRider);
            Assert.True(AgentMirror.TryGet(sourceRider, out var sourceRiderMirror));
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            Assert.True(AgentMirror.TryGet(puppetRider, out var puppetRiderMirror));
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));

            sourceRiderMirror.Position = new Vec3(1f, 0f, 1f);
            sourceRiderMirror.MovementDirection = new Vec2(1f, 0f);
            sourceRiderMirror.LookDirection = new Vec3(-1f, 0f, 0f);
            sourceRider.MovementInputVector = new Vec2(0f, 1f);
            sourceRiderMirror.MovementFlags =
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnLeft;
            sourceHorseMirror.Position = new Vec3(1f, 0f, 0f);
            sourceHorseMirror.MovementDirection = new Vec2(1f, 0f);
            sourceHorseMirror.LookDirection = new Vec3(-1f, 0f, 0f);
            sourceHorse.MovementInputVector = new Vec2(0f, 1f);
            sourceHorseMirror.MovementFlags =
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnLeft;

            var data = new AgentData(sourceRider);
            data.Apply(puppetRider);
            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetMountedRiderTarget(
                puppetRider,
                data);
            interpolator.Tick(1f / 60f);
            int teleportCalls = puppetHorseMirror.TeleportToPositionCalls;

            puppetRiderMirror.MovementFlags =
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendRight;
            puppetRiderMirror.MovementDirection = new Vec2(0f, -1f);
            puppetRiderMirror.LookDirection = new Vec3(1f, 0f, 0f);
            puppetRider.MovementInputVector = Vec2.Zero;
            puppetHorseMirror.MovementFlags = Agent.MovementControlFlag.None;
            puppetHorseMirror.MovementDirection = new Vec2(-1f, 0f);
            puppetHorseMirror.LookDirection = new Vec3(1f, 0f, 0f);
            puppetHorse.MovementInputVector = Vec2.Zero;

            interpolator.ReplayLookDirections();

            Assert.Equal(
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendRight,
                puppetRiderMirror.MovementFlags);
            Assert.Equal(
                Agent.MovementControlFlag.None,
                puppetHorseMirror.MovementFlags);
            Assert.Equal(
                new Vec2(0f, -1f),
                puppetRiderMirror.MovementDirection);
            Assert.Equal(
                new Vec2(-1f, 0f),
                puppetHorseMirror.MovementDirection);
            Assert.Equal(
                sourceRiderMirror.LookDirection,
                puppetRiderMirror.LookDirection);
            Assert.Equal(
                sourceHorseMirror.LookDirection,
                puppetHorseMirror.LookDirection);
            Assert.Equal(
                Vec2.Zero,
                puppetRider.MovementInputVector);
            Assert.Equal(
                Vec2.Zero,
                puppetHorse.MovementInputVector);
            Assert.Equal(
                teleportCalls,
                puppetHorseMirror.TeleportToPositionCalls);
        });
    }

    [Fact]
    public void MountedTargetFrame_ReportsTheLatestOwnerUpdateSequence()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent sourceRider = SpawnRider(mock);
            mock.SpawnMount(sourceRider);
            Agent puppetRider = SpawnRider(mock);
            mock.SpawnMount(puppetRider);
            Assert.True(AgentMirror.TryGet(
                sourceRider,
                out var sourceRiderMirror));

            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            sourceRiderMirror.LookDirection =
                new Vec3(1f, 0f, 0f);
            interpolator.SetMountedRiderTarget(
                puppetRider,
                new AgentData(sourceRider));

            Assert.True(
                interpolator.TryGetTargetFrame(
                    puppetRider,
                    out Vec3 firstPosition,
                    out Vec3 firstLook,
                    out long firstSequence));
            Assert.Equal(sourceRiderMirror.Position, firstPosition);
            Assert.Equal(new Vec3(1f, 0f, 0f), firstLook);

            sourceRiderMirror.LookDirection =
                new Vec3(0f, 1f, 0f);
            interpolator.SetMountedRiderTarget(
                puppetRider,
                new AgentData(sourceRider));

            Assert.True(
                interpolator.TryGetTargetFrame(
                    puppetRider,
                    out Vec3 secondPosition,
                    out Vec3 secondLook,
                    out long secondSequence));
            Assert.Equal(sourceRiderMirror.Position, secondPosition);
            Assert.Equal(new Vec3(0f, 1f, 0f), secondLook);
            Assert.True(secondSequence > firstSequence);
        });
    }

    [Fact]
    public void OnFootFollow_ReplaysTheLatestOwnerInputsAfterNativeClearsThePuppet()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent source = SpawnRider(mock);
            Agent puppet = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(source, out var sourceMirror));
            Assert.True(AgentMirror.TryGet(puppet, out var puppetMirror));
            puppetMirror.ClearLocomotionFlagsOnContinuousStateWrite = true;

            sourceMirror.Position = new Vec3(1f, 0f, 0f);
            sourceMirror.MovementDirection = new Vec2(1f, 0f);
            sourceMirror.LookDirection = new Vec3(-1f, 0f, 0f);
            sourceMirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            source.MovementInputVector = new Vec2(0f, 1f);
            sourceMirror.MovementFlags =
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnRight;

            var data = new AgentData(source);
            data.Apply(puppet);
            Vec2 expectedInput = puppet.MovementInputVector;
            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetRiderTarget(puppet, data);

            puppetMirror.MovementFlags =
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendRight;
            puppetMirror.LookDirection = new Vec3(1f, 0f, 0f);
            puppet.MovementInputVector = Vec2.Zero;

            interpolator.Tick(1f / 60f);

            Assert.Equal(
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnRight |
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendRight,
                puppetMirror.MovementFlags);
            Assert.Equal(sourceMirror.LookDirection, puppetMirror.LookDirection);
            Assert.Equal(expectedInput, puppet.MovementInputVector);
        });
    }

    [Fact]
    public void OnFootDisplayReplay_RestoresLatestOwnerLookWithoutChangingMovementState()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent source = SpawnRider(mock);
            Agent puppet = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(source, out var sourceMirror));
            Assert.True(AgentMirror.TryGet(puppet, out var puppetMirror));

            sourceMirror.Position = new Vec3(1f, 0f, 0f);
            sourceMirror.MovementDirection = new Vec2(1f, 0f);
            sourceMirror.LookDirection = new Vec3(-1f, 0f, 0f);
            sourceMirror.RealGlobalVelocity = new Vec3(1f, 0f, 0f);
            source.MovementInputVector = new Vec2(0f, 1f);
            sourceMirror.MovementFlags =
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnRight;

            var data = new AgentData(source);
            data.Apply(puppet);
            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetRiderTarget(puppet, data);
            interpolator.Tick(1f / 60f);
            int targetFrameCalls =
                puppetMirror.SetTargetPositionAndDirectionCalls;

            puppetMirror.MovementFlags =
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendLeft;
            puppetMirror.MovementDirection = new Vec2(0f, -1f);
            puppetMirror.LookDirection = new Vec3(1f, 0f, 0f);
            puppet.MovementInputVector = Vec2.Zero;

            interpolator.ReplayLookDirections();

            Assert.Equal(
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendLeft,
                puppetMirror.MovementFlags);
            Assert.Equal(
                new Vec2(0f, -1f),
                puppetMirror.MovementDirection);
            Assert.Equal(sourceMirror.LookDirection, puppetMirror.LookDirection);
            Assert.Equal(Vec2.Zero, puppet.MovementInputVector);
            Assert.Equal(
                targetFrameCalls,
                puppetMirror.SetTargetPositionAndDirectionCalls);
        });
    }

    [Fact]
    public void OnFootFollow_ReleasesTheTargetFrameOnlyWhileTheOwnerOutrunsIt()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent puppet = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(puppet, out var puppetMirror));
            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());

            AgentMovementLockedState FollowAt(float ownerSpeed)
            {
                interpolator.SetRiderTarget(
                    puppet,
                    CreateAgentData(new Vec3(1f, 0f, 0f), Vec2.Forward, ownerSpeed, mountData: null));
                interpolator.Tick(1f / 60f);
                return puppetMirror.MovementLockedState;
            }

            // 3.2 m/s sits between the retake and release speeds, so the puppet keeps the state it already had.
            Assert.Equal(AgentMovementLockedState.FrameLocked, FollowAt(1f));
            Assert.Equal(AgentMovementLockedState.FrameLocked, FollowAt(3.2f));
            Assert.Equal(AgentMovementLockedState.None, FollowAt(5f));
            Assert.Equal(Vec2.Forward, puppet.MovementInputVector);
            Assert.Equal(AgentMovementLockedState.None, FollowAt(3.2f));
            Assert.Equal(AgentMovementLockedState.FrameLocked, FollowAt(2f));
        });
    }

    [Fact]
    public void OnFootFollow_StopsARunningPuppetWithoutLockingItWhenItsOwnerSamplesStop()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent puppet = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(puppet, out var puppetMirror));
            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetRiderTarget(
                puppet,
                CreateAgentData(new Vec3(1f, 0f, 0f), Vec2.Forward, 5f, mountData: null));
            interpolator.Tick(1f / 60f);
            puppet.MovementInputVector = Vec2.Forward;
            puppetMirror.MovementFlags = Agent.MovementControlFlag.Forward;

            // Past the stale target timeout.
            interpolator.Tick(2f);

            Assert.Equal(AgentMovementLockedState.None, puppetMirror.MovementLockedState);
            Assert.Equal(Vec2.Zero, puppet.MovementInputVector);
            Assert.Equal(Agent.MovementControlFlag.None, puppetMirror.MovementFlags);
            Assert.False(interpolator.TryGetTargetFrame(puppet, out _, out _, out _));
        });
    }

    [Fact]
    public void OnFootFollow_DiscardsTheTargetWhenThePuppetReachesZeroHealth()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent source = SpawnRider(mock);
            Agent puppet = SpawnRider(mock);
            Assert.True(AgentMirror.TryGet(source, out var sourceMirror));
            Assert.True(AgentMirror.TryGet(puppet, out var puppetMirror));

            sourceMirror.Position = new Vec3(1f, 0f, 0f);
            sourceMirror.MovementDirection = new Vec2(1f, 0f);
            sourceMirror.LookDirection = new Vec3(-1f, 0f, 0f);
            source.MovementInputVector = new Vec2(0f, 1f);
            sourceMirror.MovementFlags =
                Agent.MovementControlFlag.Forward |
                Agent.MovementControlFlag.TurnRight;

            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetRiderTarget(puppet, new AgentData(source));

            puppetMirror.Health = 0f;
            puppetMirror.MovementDirection = new Vec2(0f, -1f);
            puppetMirror.LookDirection = new Vec3(1f, 0f, 0f);
            puppet.MovementInputVector = Vec2.Zero;
            puppetMirror.MovementFlags =
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendLeft;

            interpolator.Tick(1f / 60f);

            Assert.Equal(new Vec2(0f, -1f), puppetMirror.MovementDirection);
            Assert.Equal(new Vec3(1f, 0f, 0f), puppetMirror.LookDirection);
            Assert.Equal(Vec2.Zero, puppet.MovementInputVector);
            Assert.Equal(
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendLeft,
                puppetMirror.MovementFlags);
            Assert.False(
                interpolator.TryGetTargetMovementFlags(
                    puppet,
                    out _,
                    out _));
        });
    }

    [Fact]
    public void MovementPacket_DoesNotChangeALocallyControlledHorse()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var riderId = Guid.NewGuid();
            var horseId = Guid.NewGuid();

            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            horseMirror.Controller = AgentControllerType.AI;
            Assert.True(registry.TryRegisterAgent("peer", riderId, rider));
            Assert.True(registry.TryRegisterAgent("peer", horseId, horse));

            Agent sourceHorse = mock.SpawnMount();
            AgentData data = CreateMountedData(
                riderPosition: new Vec3(1f, 0f, 1f),
                riderDirection: new Vec2(1f, 0f),
                ownerSpeed: 2f,
                mountData: new AgentMountData(sourceHorse, horseId));

            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(new[] { riderId }, new[] { data }));

            Assert.Equal(AgentControllerType.AI, horseMirror.Controller);
            Assert.Equal(-1f, horseMirror.MaximumSpeedLimit);
            Assert.Equal(0, horseMirror.SetMaximumSpeedLimitCalls);
            Assert.Equal(0, horseMirror.TeleportToPositionCalls);
        });
    }

    [Fact]
    public void MountedFollow_CatchesUpThenStopsAtThePositionEpsilon()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));

            var target = new Vec3(0.02f, 0f, 0f);
            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetMountedRiderTarget(rider, target, Vec2.Forward, Vec2.Forward, target);

            for (int i = 0; i < 60; i++)
                interpolator.Tick(1f / 60f);

            int settledCallCount = horseMirror.TeleportToPositionCalls;
            Assert.True(settledCallCount > 0);
            Assert.InRange(horseMirror.Position.Distance(target), 0f, 0.0001f);

            for (int i = 0; i < 120; i++)
                interpolator.Tick(1f / 60f);

            Assert.Equal(settledCallCount, horseMirror.TeleportToPositionCalls);
        });
    }

    [Fact]
    public void MountedFollow_HeldGuard_SnapsMeasurablePositionDrift()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            riderMirror.MovementFlags =
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendUp;

            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetMountedRiderTarget(
                rider,
                new Vec3(2f, 0f, 0f),
                new Vec2(1f, 0f),
                new Vec2(0f, 1f),
                new Vec3(2f, 0f, 0f));

            interpolator.Tick(1f / 60f);

            Assert.Equal(1, horseMirror.TeleportToPositionCalls);
            Assert.Equal(new Vec3(2f, 0f, 0f), horseMirror.Position);
            Assert.Equal(new Vec2(0f, 1f), horseMirror.MovementDirection);
            Assert.Equal(new Vec2(1f, 0f), riderMirror.MovementDirection);

            horseMirror.Position = new Vec3(3f, 0f, 0f);
            interpolator.Tick(1f / 60f);

            Assert.Equal(1, horseMirror.TeleportToPositionCalls);
            Assert.Equal(new Vec3(3f, 0f, 0f), horseMirror.Position);

            interpolator.SetMountedRiderTarget(
                rider,
                new Vec3(4f, 0f, 0f),
                new Vec2(1f, 0f),
                new Vec2(0f, 1f),
                new Vec3(4f, 0f, 0f));
            interpolator.Tick(1f / 60f);

            Assert.Equal(2, horseMirror.TeleportToPositionCalls);
            Assert.Equal(new Vec3(4f, 0f, 0f), horseMirror.Position);

            riderMirror.MovementFlags = Agent.MovementControlFlag.None;
            interpolator.Tick(1f / 60f);

            Assert.Equal(2, horseMirror.TeleportToPositionCalls);
        });
    }

    [Fact]
    public void MountedFollow_HeldGuard_DoesNotCorrectSubToleranceDrift()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            riderMirror.MovementFlags =
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendRight;

            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetMountedRiderTarget(
                rider,
                new Vec3(0.1f, 0f, 0f),
                new Vec2(1f, 0f),
                new Vec2(0f, 1f),
                new Vec3(0.1f, 0f, 0f));

            interpolator.Tick(1f / 60f);

            Assert.Equal(0, horseMirror.TeleportToPositionCalls);
            Assert.Equal(new Vec2(0f, 1f), horseMirror.MovementDirection);
            Assert.Equal(new Vec2(1f, 0f), riderMirror.MovementDirection);

            horseMirror.Position = new Vec3(1f, 0f, 0f);
            interpolator.Tick(1f / 60f);

            Assert.Equal(0, horseMirror.TeleportToPositionCalls);
            Assert.Equal(new Vec3(1f, 0f, 0f), horseMirror.Position);
        });
    }

    [Fact]
    public void MountedFollow_GuardReaction_SnapsMeasurablePositionDrift()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            riderMirror.Action1CodeType =
                Agent.ActionCodeType.BlockedMelee;

            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetMountedRiderTarget(
                rider,
                new Vec3(2f, 0f, 0f),
                Vec2.Forward,
                Vec2.Forward,
                new Vec3(2f, 0f, 0f));

            interpolator.Tick(1f / 60f);

            Assert.Equal(1, horseMirror.TeleportToPositionCalls);
            Assert.Equal(new Vec3(2f, 0f, 0f), horseMirror.Position);
        });
    }

    [Fact]
    public void MountedFollow_HeldGuardStillSnapsALargePositionGap()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(rider, out var riderMirror));
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            riderMirror.MovementFlags =
                Agent.MovementControlFlag.DefendBlock |
                Agent.MovementControlFlag.DefendUp;

            var target = new Vec3(13f, 0f, 0f);
            var interpolator = new AgentPositionInterpolator(Mock.Of<ILocationNpcAuthorityState>());
            interpolator.SetMountedRiderTarget(
                rider,
                target,
                Vec2.Forward,
                Vec2.Forward,
                target);

            interpolator.Tick(1f / 60f);

            Assert.Equal(1, horseMirror.TeleportToPositionCalls);
            Assert.Equal(target, horseMirror.Position);
        });
    }

    [Fact]
    public void RemoteDismount_RestoresALocallyAuthoritativeHorseController()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var riderId = Guid.NewGuid();
            var horseId = Guid.NewGuid();

            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            horseMirror.Controller = AgentControllerType.None;
            horseMirror.MaximumSpeedLimit = 0f;
            Assert.True(registry.TryRegisterAgent("owner", riderId, rider));
            Assert.True(registry.TryRegisterAgent("peer", horseId, horse));

            AgentData data = CreateAgentData(
                riderPosition: Vec3.Zero,
                riderDirection: Vec2.Forward,
                ownerSpeed: 0f,
                mountData: null);
            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(new[] { riderId }, new[] { data }));

            Assert.Null(rider.MountAgent);
            Assert.Null(horse.RiderAgent);
            Assert.Equal(AgentControllerType.AI, horseMirror.Controller);
            Assert.Equal(-1f, horseMirror.MaximumSpeedLimit);
            Assert.Equal(1, horseMirror.SetMaximumSpeedLimitCalls);
        });
    }

    [Fact]
    public void RemoteDismount_RestoresAnUnregisteredHorseController()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var riderId = Guid.NewGuid();

            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            horseMirror.Controller = AgentControllerType.None;
            horseMirror.MaximumSpeedLimit = 0f;
            Assert.True(registry.TryRegisterAgent("owner", riderId, rider));

            AgentData data = CreateAgentData(
                riderPosition: Vec3.Zero,
                riderDirection: Vec2.Forward,
                ownerSpeed: 0f,
                mountData: null);
            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(new[] { riderId }, new[] { data }));

            Assert.Null(rider.MountAgent);
            Assert.Null(horse.RiderAgent);
            Assert.Equal(AgentControllerType.AI, horseMirror.Controller);
            Assert.Equal(-1f, horseMirror.MaximumSpeedLimit);
            Assert.Equal(1, horseMirror.SetMaximumSpeedLimitCalls);
        });
    }

    [Fact]
    public void RemoteDismount_PreservesTheRemoteHorsesAiComponent()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var riderId = Guid.NewGuid();
            var horseId = Guid.NewGuid();

            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount(rider);
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            Assert.True(registry.TryRegisterAgent("owner", riderId, rider));
            Assert.True(registry.TryRegisterAgent("owner", horseId, horse));

            AgentData data = CreateAgentData(
                riderPosition: Vec3.Zero,
                riderDirection: Vec2.Forward,
                ownerSpeed: 0f,
                mountData: null);
            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(new[] { riderId }, new[] { data }));

            Assert.Null(rider.MountAgent);
            Assert.Null(horse.RiderAgent);
            Assert.Equal(AgentControllerType.None, horse.Controller);
            Assert.NotNull(horse.CommonAIComponent);
            Assert.Single(horseMirror.Components.OfType<CommonAIComponent>());
        });
    }

    [Fact]
    public void RemoteHorseSwitch_RestoresTheOldLocalHorse_AndPuppetsTheNewHorse()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var riderId = Guid.NewGuid();
            var oldHorseId = Guid.NewGuid();
            var newHorseId = Guid.NewGuid();

            Agent rider = SpawnRider(mock);
            Agent oldHorse = mock.SpawnMount(rider);
            Agent newHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(oldHorse, out var oldHorseMirror));
            Assert.True(AgentMirror.TryGet(newHorse, out var newHorseMirror));
            oldHorseMirror.Controller = AgentControllerType.None;
            oldHorseMirror.MaximumSpeedLimit = 0f;
            newHorseMirror.Controller = AgentControllerType.AI;
            Assert.True(registry.TryRegisterAgent("owner", riderId, rider));
            Assert.True(registry.TryRegisterAgent("peer", oldHorseId, oldHorse));
            Assert.True(registry.TryRegisterAgent("owner", newHorseId, newHorse));

            AgentData data = CreateAgentData(
                riderPosition: Vec3.Zero,
                riderDirection: new Vec2(1f, 0f),
                ownerSpeed: 0f,
                mountData: new AgentMountData(newHorse, newHorseId));
            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(new[] { riderId }, new[] { data }));

            Assert.Same(newHorse, rider.MountAgent);
            Assert.Null(oldHorse.RiderAgent);
            Assert.Equal(AgentControllerType.AI, oldHorseMirror.Controller);
            Assert.Equal(-1f, oldHorseMirror.MaximumSpeedLimit);
            Assert.Equal(1, oldHorseMirror.SetMaximumSpeedLimitCalls);
            Assert.Equal(AgentControllerType.None, newHorseMirror.Controller);
        });
    }

    // CR-RUT8F: each MountAgent write on a puppet logs one line naming both agents and their spawn ages.
    [Theory]
    [InlineData("dismount")]
    [InlineData("remount")]
    [InlineData("switch")]
    public void MountWrite_LogsOneMountDiagLine(string linkCase)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        var riderId = Guid.NewGuid();
        var horseId = Guid.NewGuid();
        var lines = new ConcurrentQueue<string>();
        Action<string> capture = message =>
        {
            if (message.Contains("[MountDiag] SyncMountState") && message.Contains(riderId.ToString()))
                lines.Enqueue(message);
        };
        OutputSinkManager.AddLogCallback(capture);

        try
        {
            peer.Call(() =>
            {
                var mock = CreateMovementMission(fixture, peer);
                NetPeer sender = RegisterMovementSender(peer, "owner");
                var registry = peer.Resolve<INetworkAgentRegistry>();
                var component = peer.Resolve<ICoopMissionComponent>();

                Agent rider = SpawnRider(mock);
                Agent seatHorse = linkCase == "remount" ? null : mock.SpawnMount(rider);
                Agent reportedHorse = linkCase == "dismount" ? null : mock.SpawnMount();
                Assert.True(registry.TryRegisterAgent("owner", riderId, rider));
                if (seatHorse != null)
                    Assert.True(registry.TryRegisterAgent("owner", linkCase == "dismount" ? horseId : Guid.NewGuid(), seatHorse));
                if (reportedHorse != null) Assert.True(registry.TryRegisterAgent("owner", horseId, reportedHorse));

                AgentData data = CreateAgentData(
                    riderPosition: Vec3.Zero,
                    riderDirection: Vec2.Forward,
                    ownerSpeed: 0f,
                    mountData: reportedHorse == null ? null : new AgentMountData(reportedHorse, horseId));
                component.AgentMovementHandler.HandlePacket(
                    sender,
                    new MovementPacket(new[] { riderId }, new[] { data }));

                Assert.Same(reportedHorse, rider.MountAgent);
            });
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(capture);
        }

        string line = Assert.Single(lines);
        Assert.Contains($"SyncMountState {linkCase}:", line);
        Assert.Contains($"horseId={horseId}", line);
        Assert.Contains($"horseSource={(linkCase == "dismount" ? "none" : "registered")}", line);
        Assert.Contains("riderSpawnAgeSec=0.000", line);
        Assert.Contains("horseSpawnAgeSec=0.000", line);
    }

    [Fact]
    public void GuidMovementPacket_UsesTheRegisteredRiderScopeToResolveACompactMount()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            const string movementScopeId = "owner-movement-scope";
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            Guid riderId = Guid.NewGuid();
            Guid horseId = Guid.NewGuid();
            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount();

            Assert.True(registry.TryRegisterAgent(
                "owner", "owner", movementScopeId, riderId, 1, rider));
            Assert.True(registry.TryRegisterAgent(
                "owner", "owner", movementScopeId, horseId, 2, horse));

            AgentData data = CreateAgentData(
                riderPosition: Vec3.Zero,
                riderDirection: Vec2.Forward,
                ownerSpeed: 0f,
                mountData: new AgentMountData(horse, 2));
            component.AgentMovementHandler.HandlePacket(
                sender,
                new MovementPacket(new[] { riderId }, new[] { data }));

            Assert.Same(horse, rider.MountAgent);
        });
    }

    [Fact]
    public void MovementPolling_RestoresAiOnlyWhenTheLocalHorseIsLocallyDriven()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();

            Agent remoteRider = SpawnRider(mock);
            Agent localHorse = mock.SpawnMount(remoteRider);
            Assert.True(AgentMirror.TryGet(remoteRider, out var remoteRiderMirror));
            Assert.True(AgentMirror.TryGet(localHorse, out var localHorseMirror));
            localHorseMirror.Controller = AgentControllerType.None;
            localHorseMirror.MaximumSpeedLimit = 0f;
            Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), remoteRider));
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), localHorse));

            component.AgentMovementHandler.PollMovement(0.05f);
            Assert.Equal(AgentControllerType.None, localHorseMirror.Controller);
            Assert.Equal(0f, localHorseMirror.MaximumSpeedLimit);
            Assert.Equal(0, localHorseMirror.SetMaximumSpeedLimitCalls);

            remoteRiderMirror.IsActive = false;
            component.AgentMovementHandler.PollMovement(0.05f);
            Assert.Equal(AgentControllerType.AI, localHorseMirror.Controller);
            Assert.Equal(-1f, localHorseMirror.MaximumSpeedLimit);
            Assert.Equal(1, localHorseMirror.SetMaximumSpeedLimitCalls);

            remoteRiderMirror.IsActive = true;
            localHorseMirror.Controller = AgentControllerType.None;
            localHorseMirror.MaximumSpeedLimit = 0f;
            localHorseMirror.SetMaximumSpeedLimitCalls = 0;
            remoteRider.MountAgent = null;
            component.AgentMovementHandler.PollMovement(0.05f);
            Assert.Equal(AgentControllerType.AI, localHorseMirror.Controller);
            Assert.Equal(-1f, localHorseMirror.MaximumSpeedLimit);
            Assert.Equal(1, localHorseMirror.SetMaximumSpeedLimitCalls);

            Agent localRider = SpawnRider(mock);
            Agent remoteHorse = mock.SpawnMount(localRider);
            Assert.True(AgentMirror.TryGet(remoteHorse, out var remoteHorseMirror));
            remoteHorseMirror.Controller = AgentControllerType.None;
            remoteHorseMirror.MaximumSpeedLimit = 0f;
            Assert.True(registry.TryRegisterAgent("peer", Guid.NewGuid(), localRider));
            Assert.True(registry.TryRegisterAgent("owner", Guid.NewGuid(), remoteHorse));

            component.AgentMovementHandler.PollMovement(0.05f);
            Assert.Equal(AgentControllerType.AI, remoteHorseMirror.Controller);
            Assert.Equal(-1f, remoteHorseMirror.MaximumSpeedLimit);
            Assert.Equal(1, remoteHorseMirror.SetMaximumSpeedLimitCalls);

            remoteHorseMirror.Controller = AgentControllerType.None;
            remoteHorseMirror.MaximumSpeedLimit = 0f;
            remoteHorseMirror.SetMaximumSpeedLimitCalls = 0;
            remoteHorseMirror.IsActive = false;
            component.AgentMovementHandler.PollMovement(0.05f);
            Assert.Equal(AgentControllerType.None, remoteHorseMirror.Controller);
            Assert.Equal(0f, remoteHorseMirror.MaximumSpeedLimit);
            Assert.Equal(0, remoteHorseMirror.SetMaximumSpeedLimitCalls);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleMasterlessPacket_DoesNotAddADirectTargetAfterRemount(bool masterlessPacketArrivesLast)
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var riderId = Guid.NewGuid();
            var horseId = Guid.NewGuid();

            Agent rider = SpawnRider(mock);
            Agent horse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            Assert.True(registry.TryRegisterAgent("owner", riderId, rider));
            Assert.True(registry.TryRegisterAgent("owner", horseId, horse));

            Agent sourceHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            sourceHorseMirror.Position = new Vec3(1f, 0f, 0f);
            sourceHorseMirror.MovementDirection = new Vec2(0f, 1f);
            var mountData = new AgentMountData(sourceHorse, horseId);
            var mountPacket = new MountMovementPacket(new[] { horseId }, new[] { mountData });
            var riderData = CreateAgentData(
                riderPosition: new Vec3(1f, 0f, 1f),
                riderDirection: new Vec2(1f, 0f),
                ownerSpeed: 2f,
                mountData: mountData);
            var riderPacket = new MovementPacket(new[] { riderId }, new[] { riderData });

            if (!masterlessPacketArrivesLast)
                component.AgentMovementHandler.MountMovementApplier.HandlePacket(sender, mountPacket);
            component.AgentMovementHandler.HandlePacket(sender, riderPacket);
            if (masterlessPacketArrivesLast)
                component.AgentMovementHandler.MountMovementApplier.HandlePacket(sender, mountPacket);

            Assert.Same(horse, rider.MountAgent);
            component.AgentMovementHandler.Interpolator.Tick(1f / 60f);

            Assert.Equal(0, horseMirror.SetTargetPositionAndDirectionCalls);
            Assert.Equal(1, horseMirror.TeleportToPositionCalls);
        });
    }

    [Fact]
    public void MasterlessPacket_AppliesTheOwnersMovingSpeedLimit()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var horseId = Guid.NewGuid();

            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(puppetHorse, out var puppetHorseMirror));
            puppetHorseMirror.Controller = AgentControllerType.AI;
            Assert.True(registry.TryRegisterAgent("owner", horseId, puppetHorse));

            Agent sourceHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            sourceHorseMirror.RealGlobalVelocity = new Vec3(0.6f, 0.8f, 5f);
            var packet = new MountMovementPacket(
                new[] { horseId },
                new[] { new AgentMountData(sourceHorse, horseId) });
            component.AgentMovementHandler.MountMovementApplier.HandlePacket(sender, packet);

            Assert.Equal(AgentControllerType.None, puppetHorseMirror.Controller);
            Assert.Equal(1f, puppetHorseMirror.MaximumSpeedLimit);
            Assert.False(puppetHorseMirror.LastMaximumSpeedLimitIsMultiplier);
            Assert.Equal(1, puppetHorseMirror.SetMaximumSpeedLimitCalls);
            Assert.NotNull(puppetHorse.CommonAIComponent);

            puppetHorse.CommonAIComponent.OnMountReserved(47);
            component.AgentMovementHandler.MountMovementApplier.HandlePacket(sender, packet);
            Assert.Equal(47, puppetHorse.CommonAIComponent.ReservedRiderAgentIndex);
        });
    }

    [Fact]
    public void MasterlessPacket_ReplaysASyntheticStationaryTurn()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var horseId = Guid.NewGuid();

            Agent puppetHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(
                puppetHorse,
                out var puppetHorseMirror));
            puppetHorseMirror.HasVisualSkeleton = true;
            puppetHorseMirror.SkeletonAction0Index = 101;
            puppetHorseMirror.Action0Index = 101;
            Assert.True(registry.TryRegisterAgent(
                "owner",
                horseId,
                puppetHorse));

            Agent sourceHorse = mock.SpawnMount();
            const int turnActionIndex = 902;
            var turnData = new AgentMountData(
                sourceHorse,
                mountAction0TurnDirection: AgentMountData.TurnLeft,
                mountAction0TurnActionIndex: turnActionIndex,
                mountAction0TurnProgress: 0.25f,
                mountAction0IsSyntheticTurn: true);
            component.AgentMovementHandler.MountMovementApplier.HandlePacket(
                sender,
                new MountMovementPacket(
                    new[] { horseId },
                    new[] { turnData }));

            Assert.Equal(0, puppetHorseMirror.SetActionChannelCalls);
            component.AgentMovementHandler
                .ReplaySyntheticMountTurnAnimationsAfterNativeTick();

            Assert.Equal(
                turnActionIndex,
                puppetHorseMirror.SkeletonAction0Index);
            Assert.Equal(
                0.25f,
                puppetHorseMirror.RawVisualAction0Progress,
                precision: 4);
            Assert.Equal(1, puppetHorseMirror.InstallAgentVisualActionCalls);
        });
    }

    [Fact]
    public void MasterlessPacket_DoesNotChangeALocallyControlledHorse()
    {
        using var fixture = new MissionEngineFixture();
        var peer = Clients.First();
        SetControllerId(peer, "peer");

        peer.Call(() =>
        {
            var mock = CreateMovementMission(fixture, peer);
            NetPeer sender = RegisterMovementSender(peer, "owner");
            var registry = peer.Resolve<INetworkAgentRegistry>();
            var component = peer.Resolve<ICoopMissionComponent>();
            var horseId = Guid.NewGuid();

            Agent horse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(horse, out var horseMirror));
            horseMirror.Controller = AgentControllerType.AI;
            horseMirror.MovementDirection = Vec2.Forward;
            Assert.True(registry.TryRegisterAgent("peer", horseId, horse));

            Agent sourceHorse = mock.SpawnMount();
            Assert.True(AgentMirror.TryGet(sourceHorse, out var sourceHorseMirror));
            sourceHorseMirror.MovementDirection = new Vec2(1f, 0f);
            component.AgentMovementHandler.MountMovementApplier.HandlePacket(
                sender,
                new MountMovementPacket(
                    new[] { horseId },
                    new[] { new AgentMountData(sourceHorse, horseId) }));
            component.AgentMovementHandler.Interpolator.Tick(1f / 60f);

            Assert.Equal(AgentControllerType.AI, horseMirror.Controller);
            Assert.Equal(-1f, horseMirror.MaximumSpeedLimit);
            Assert.Equal(0, horseMirror.SetMaximumSpeedLimitCalls);
            Assert.Equal(Vec2.Forward, horseMirror.MovementDirection);
            Assert.Equal(0, horseMirror.SetTargetPositionAndDirectionCalls);
            Assert.Equal(0, horseMirror.TeleportToPositionCalls);
        });
    }

    private static NetPeer RegisterMovementSender(EnvironmentInstance receiver, string controllerId)
    {
        NetPeer sender = NetPeerExtensions.CreatePeer();
        receiver.Resolve<IMessageBroker>().Publish(
            typeof(MountedPuppetMovementTests),
            new NetworkMissionPeerEntered(controllerId, "movement-test"));
        receiver.Resolve<IMissionContext>().MapPeer(controllerId, sender);
        return sender;
    }

    private static Agent SpawnRider(MockMission mock)
    {
        return mock.SpawnAgent(
            new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.None));
    }

    private static AgentData CreateMountedData(
        Vec3 riderPosition,
        Vec2 riderDirection,
        float ownerSpeed,
        AgentMountData mountData,
        Vec3? riderLookDirection = null)
    {
        return CreateAgentData(riderPosition, riderDirection, ownerSpeed, mountData, riderLookDirection);
    }

    private static AgentData CreateAgentData(
        Vec3 riderPosition,
        Vec2 riderDirection,
        float ownerSpeed,
        AgentMountData mountData,
        Vec3? riderLookDirection = null)
    {
        object boxed = default(AgentData);
        SetBackingField(boxed, nameof(AgentData.Position), riderPosition);
        SetBackingField(boxed, nameof(AgentData.MovementDirection), riderDirection);
        SetBackingField(
            boxed,
            nameof(AgentData.LookDirection),
            riderLookDirection ?? new Vec3(riderDirection.X, riderDirection.Y, 0f));
        SetBackingField(boxed, nameof(AgentData.InputVector), riderDirection);
        SetBackingField(boxed, nameof(AgentData.MountData), mountData);
        SetBackingField(boxed, nameof(AgentData.Speed), ownerSpeed);
        return (AgentData)boxed;
    }

    private static void SetBackingField(object boxed, string propertyName, object value)
    {
        FieldInfo field = typeof(AgentData).GetField(
            $"<{propertyName}>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (field == null) throw new MissingFieldException(typeof(AgentData).FullName, propertyName);
        field.SetValue(boxed, value);
    }
}
