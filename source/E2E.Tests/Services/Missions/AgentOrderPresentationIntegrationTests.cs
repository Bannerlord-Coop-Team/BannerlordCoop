using Autofac;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Util;
using Common.Voice;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Entity;
using HarmonyLib;
using Missions;
using Missions.Agents.Handlers;
using Missions.Agents.Messages;
using Missions.Agents.Packets;
using Missions.Agents.Patches;
using Missions.Agents.Voice;
using Missions.Messages;
using Missions.Services.Network;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;
using AgentData = Missions.Agents.Packets.AgentData;

namespace E2E.Tests.Services.Missions;

/// <summary>Exercises native order capture and its replay through the mission handlers.</summary>
public class AgentOrderPresentationIntegrationTests : MissionTestEnvironment
{
    private const string Sample = "selected-order-clip";
    private const long PastRetryWindowMilliseconds = 501;

    public AgentOrderPresentationIntegrationTests(ITestOutputHelper output) : base(output, 2, ConfigureVoiceCapture) { }

    private static void ConfigureVoiceCapture(ContainerBuilder builder)
    {
        builder.RegisterType<TestVoiceClock>().AsSelf().As<IVoiceClock>().InstancePerLifetimeScope();
        builder.RegisterType<OrderVoiceTestService>().AsSelf().As<IVanillaOrderVoiceService>().InstancePerLifetimeScope();
    }

    private sealed class TestVoiceClock : IVoiceClock
    {
        public long Milliseconds { get; set; }
    }

    [Fact]
    public void MountedOrder_AfterRetryWindow_DoesNotReplayWhenMountArrives()
    {
        RunScenario((context, harmony) =>
        {
            PatchVoiceBoundary(harmony);
            Agent puppet = context.Spawn("remote", out var mirror, out var id);
            var gesture = new OrderGestureData(OrderType.FollowMe, WeaponClass.Undefined,
                isMounted: true, isLeftStance: false);
            context.Instance.SimulateMessage(this, new NetworkAgentVoicePlayed(id, "Follow", Sample, gesture));
            Assert.Equal(Sample, context.Instance.Resolve<OrderVoiceTestService>().PlayedSample);

            context.Instance.Resolve<TestVoiceClock>().Milliseconds = PastRetryWindowMilliseconds;
            context.Mission.SpawnMount(puppet);
            context.Component.AgentVoiceHandler.PollVoices();

            Assert.Empty(mirror.SetActionChannelIndices);
            Assert.Equal(1, context.Instance.Resolve<OrderVoiceTestService>().Plays);
        });
    }

    [Fact]
    public void SilentOrderBeforeRegistration_PlaysOnRegistration()
    {
        RunScenario((context, harmony) =>
        {
            PatchVoiceBoundary(harmony);
            var id = Guid.NewGuid();
            var handler = context.Component.AgentVoiceHandler;
            var message = new NetworkAgentVoicePlayed(
                id, null, null, new OrderGestureData(OrderType.FormWider, WeaponClass.Undefined,
                    isMounted: false, isLeftStance: false));
            context.Instance.SimulateMessage(this, message);
            handler.PollVoices();

            context.Spawn("remote", id, out var mirror);
            handler.PollVoices();
            Assert.Equal(ActionIndexCache.act_command_unarmed.Index, Assert.Single(mirror.SetActionChannelIndices));
            Assert.Equal(1, mirror.LastSetActionChannel);
            Assert.Equal(0, context.Instance.Resolve<OrderVoiceTestService>().Plays);
        });
    }

    [Fact]
    public void MountedOrderBeforeRegistration_PlaysVoiceOnRegistrationAndPoseAfterMount()
    {
        RunScenario((context, harmony) =>
        {
            PatchVoiceBoundary(harmony);
            var id = Guid.NewGuid();
            var handler = context.Component.AgentVoiceHandler;
            var service = context.Instance.Resolve<OrderVoiceTestService>();
            var message = new NetworkAgentVoicePlayed(
                id, "Follow", Sample,
                new OrderGestureData(OrderType.FollowMe, WeaponClass.Undefined,
                    isMounted: true, isLeftStance: false));
            context.Instance.SimulateMessage(this, message);
            handler.PollVoices();

            Agent puppet = context.Spawn("remote", id, out var mirror);
            handler.PollVoices();
            Assert.Empty(mirror.SetActionChannelIndices);
            Assert.Equal(Sample, service.PlayedSample);
            context.Mission.SpawnMount(puppet);
            handler.PollVoices();

            Assert.Equal(ActionIndexCache.act_horse_command_follow_unarmed.Index,
                Assert.Single(mirror.SetActionChannelIndices));
            Assert.Equal(1, mirror.LastSetActionChannel);
            Assert.Equal(1, service.Plays);
        });
    }

    [Fact]
    public void LateSpawnedIssuer_PlaysCalloutThenOrderAndPosesBetweenMountAndDismountPackets()
    {
        RunScenario((context, harmony) =>
        {
            PatchVoiceBoundary(harmony);
            const string remote = "remote";
            var instance = context.Instance;
            var peer = context.Network.NetPeer;
            var missionContext = instance.Resolve<IMissionContext>();
            missionContext.MapPeer(remote, peer);
            instance.Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered(remote, "order-battle"));

            var id = Guid.NewGuid();
            var service = instance.Resolve<OrderVoiceTestService>();
            instance.SimulateMessage(this, new NetworkAgentVoicePlayed(id, "Infantry", "infantry-callout"));
            var gesture = new OrderGestureData(OrderType.FollowMe, WeaponClass.Undefined,
                isMounted: true, isLeftStance: false);
            instance.SimulateMessage(this, new NetworkAgentVoicePlayed(id, "Follow", Sample, gesture));
            Assert.Empty(service.PlayedSamples);

            Agent puppet = context.Spawn(remote, id, out var mirror);
            Agent puppetHorse = context.Mission.SpawnMount();
            var horseId = Guid.NewGuid();
            Assert.True(context.Registry.TryRegisterAgent(remote, horseId, puppetHorse));

            Agent sender = context.Spawn("peer", out _, out _);
            context.Mission.SpawnMount(sender);
            var mounted = new AgentData(sender, horseId);
            sender.MountAgent = null;
            var dismounted = new AgentData(sender);

            Assert.Empty(mirror.SetActionChannelIndices);
            context.Component.AgentVoiceHandler.PollVoices();
            Assert.Equal(new[] { "infantry-callout", Sample }, service.PlayedSamples);
            Assert.Equal(2, service.Plays);

            var movement = context.Component.AgentMovementHandler;
            movement.HandlePacket(peer, new MovementPacket(new[] { id }, new[] { mounted }, remote, sampleSequence: 1));
            movement.HandlePacket(peer, new MovementPacket(new[] { id }, new[] { dismounted }, remote, sampleSequence: 2));
            Assert.Null(puppet.MountAgent);
            Assert.Equal(ActionIndexCache.act_horse_command_follow_unarmed.Index,
                Assert.Single(mirror.SetActionChannelIndices));
        });
    }

    [Fact]
    public void ReceivedOrderGesture_PlaysBeforeALaterMountChangeInTheSameFrame()
    {
        RunScenario((context, _) =>
        {
            Agent puppet = context.Spawn("remote", out var mirror, out var agentId);
            var gesture = new OrderGestureData(OrderType.FormWider, WeaponClass.Undefined,
                isMounted: false, isLeftStance: false);
            context.Instance.SimulateMessage(this, new NetworkAgentVoicePlayed(agentId, null, null, gesture));
            context.Mission.SpawnMount(puppet);
            context.Component.AgentVoiceHandler.PollVoices();

            Assert.Equal(ActionIndexCache.act_command_unarmed.Index, Assert.Single(mirror.SetActionChannelIndices));
            Assert.Equal(1, mirror.LastSetActionChannel);
        });
    }

    [Fact]
    public void SerializedOrder_PlaysOnWeaponUpdateAndSurvivesSameFrameSheathe()
    {
        RunScenario((context, harmony) =>
        {
            PatchVoiceBoundary(harmony);
            Agent puppet = context.Spawn("remote", out var mirror, out var id);
            context.Mission.SpawnMount(puppet);
            using (new AllowedThread())
            {
                var sword = new ItemObject("order_test_sword");
                var component = new WeaponComponent(sword);
                component.AddWeapon(new WeaponComponentData(sword, WeaponClass.OneHandedSword, default), null);
                sword.ItemComponent = component;
                mirror.Equipment[EquipmentIndex.Weapon0] = new MissionWeapon(sword, null, null);
            }

            mirror.Controller = AgentControllerType.Player;
            var snapshot = new AgentActionData(puppet);
            mirror.Controller = AgentControllerType.None;
            var armed = snapshot.WithEquipment(1, new AgentEquipmentData(EquipmentIndex.Weapon0, EquipmentIndex.None, 0));
            var sheathed = snapshot.WithEquipment(2, new AgentEquipmentData(EquipmentIndex.None, EquipmentIndex.None, 0));
            var equipPacket = new AgentActionPacket("remote", new[] { id }, new[] { armed }, new[] { 1L });
            var sheathePacket = new AgentActionPacket("remote", new[] { id }, new[] { sheathed }, new[] { 2L });
            var gesture = new OrderGestureData(OrderType.FollowMe, WeaponClass.OneHandedSword,
                isMounted: true, isLeftStance: false);
            var presentation = new NetworkAgentVoicePlayed(id, "Follow", Sample, gesture);
            var serializer = context.Instance.Resolve<ICommonSerializer>();
            var voiceService = context.Instance.Resolve<OrderVoiceTestService>();
            var actionHandler = context.Component.AgentActionHandler;

            context.Instance.SimulateMessage(this, MessagePacket.Create(presentation, serializer).Data);
            Assert.Empty(mirror.SetActionChannelIndices);
            Assert.Equal(Sample, voiceService.PlayedSample);
            actionHandler.HandlePacket(null, equipPacket);
            actionHandler.HandlePacket(null, sheathePacket);

            Assert.Equal(EquipmentIndex.None, mirror.PrimaryWieldedItemIndex);
            Assert.Single(mirror.SetActionChannelIndices, index => index == ActionIndexCache.act_horse_command_follow.Index);
            Assert.Equal(ActionIndexCache.act_horse_command_follow.Index, mirror.Action1Index);
            Assert.Equal(1, voiceService.Plays);
            Assert.Equal(0, mirror.VanillaVoiceCalls);
        });
    }

    [Fact]
    public void JoinWhileFollowMeIsQueued_ReceivesEquipmentAndStartsTheGestureOnlyOnce()
    {
        Guid id = Guid.Empty;
        byte[] baseline = null!;
        byte[] order = null!;
        RunScenario((sender, harmony) =>
        {
            var controller = MountedOrderController(sender, harmony, out var mirror, out id);
            controller.PlayOrderGestures(OrderType.FollowMe);
            Assert.Equal(ActionIndexCache.act_horse_command_follow_unarmed.Index, mirror.Action1Index);
            Assert.Empty(sender.Network.NetworkSentMessages.GetMessages<NetworkAgentVoicePlayed>());

            sender.Component.AgentActionHandler.CatchUpJoiner("joiner");
            baseline = Assert.Single(sender.Network.SerializedPacketSends).Payload;
            sender.Component.AgentVoiceHandler.PollVoices();
            var message = Assert.Single(sender.Network.NetworkSentMessages.GetMessages<NetworkAgentVoicePlayed>());
            order = MessagePacket.Create(message, sender.Instance.Resolve<ICommonSerializer>()).Data;
        }, joiner =>
        {
            Agent puppet = joiner.Spawn("peer", id, out var mirror);
            joiner.Mission.SpawnMount(puppet);
            var serializer = joiner.Instance.Resolve<ICommonSerializer>();
            var packet = Assert.IsType<AgentActionPacket>(serializer.Deserialize<IPacket>(baseline));
            Assert.NotNull(Assert.Single(packet.Actions).Equipment);
            joiner.Component.AgentActionHandler.HandlePacket(null, packet);
            Assert.Empty(mirror.SetActionChannelIndices);

            joiner.Instance.SimulateMessage(this, order);
            Assert.Equal(ActionIndexCache.act_horse_command_follow_unarmed.Index,
                Assert.Single(mirror.SetActionChannelIndices));
            Assert.Equal(1, joiner.Instance.Resolve<OrderVoiceTestService>().Plays);
        });
    }

    [Fact]
    public void FormationSelection_SendsOneCalloutWithoutAnOrderGesture()
    {
        RunScenario((context, harmony) =>
        {
            PatchVoiceBoundary(harmony);
            var issuer = context.Spawn("peer", out _, out var id);
            context.Mission.MainAgent = issuer;
            var formation = ObjectHelper.SkipConstructor<Formation>();
            formation._logicalClass = FormationClass.Infantry;
            AccessTools.Field(typeof(Formation), nameof(Formation._logicalClassCounts)).SetValue(formation, new[] { 1 });

            OrderController.PlayFormationSelectedGesture(formation, issuer);
            context.Component.AgentVoiceHandler.PollVoices();

            var voice = Assert.Single(context.Network.NetworkSentMessages.GetMessages<NetworkAgentVoicePlayed>());
            Assert.Equal(id, voice.AgentId);
            Assert.Equal(SkinVoiceManager.VoiceType.Infantry.TypeID, voice.VoiceTypeId);
            Assert.Null(voice.Gesture);
            Assert.False(context.Instance.Resolve<IOrderVoiceContext>().IsActive);
        });
    }

    [Fact]
    public void FailedOrder_RestoresTheVoiceContextWithoutPublishing()
    {
        RunScenario((context, harmony) =>
        {
            var controller = MountedOrderController(context, harmony, out var mirror, out _);
            harmony.Patch(AccessTools.Method(typeof(OrderController), nameof(OrderController.PlayOrderGestures)),
                postfix: new HarmonyMethod(typeof(AgentOrderPresentationIntegrationTests), nameof(FailAfterGesture)));

            Assert.Throws<InvalidOperationException>(() => controller.PlayOrderGestures(OrderType.FollowMe));
            Assert.Single(mirror.SetActionChannelIndices);
            Assert.False(context.Instance.Resolve<IOrderVoiceContext>().IsActive);
            context.Component.AgentVoiceHandler.PollVoices();
            Assert.Empty(context.Instance.InternalMessages.GetMessages<AgentOrderPresented>());
            Assert.Empty(context.Network.NetworkSentMessages.GetMessages<NetworkAgentVoicePlayed>());
        });
    }

    private static void FailAfterGesture() => throw new InvalidOperationException("Order failed after gesture capture");

    [Theory]
    [InlineData(OrderType.FollowMe, "Follow", true, true, 0, Sample, 1, 0)]
    [InlineData(OrderType.FormWider, null, true, true, 1, null, 0, 0)]
    [InlineData(OrderType.FollowMe, "Follow", false, true, 0, Sample, 1, 0)]
    [InlineData(OrderType.FollowMe, "Follow", true, false, 1, null, 0, 1)]
    public void LocalOrder_SendsOneCompletedPresentation(
        OrderType order,
        string? expectedVoice,
        bool accepted,
        bool sampleAvailable,
        int expectedSentBeforeTick,
        string? expectedSampleName,
        int expectedClipPlays,
        int expectedVanillaVoiceCalls)
    {
        RunScenario((context, harmony) =>
        {
            var controller = MountedOrderController(context, harmony, out var mirror, out var agentId);
            mirror.SetActionChannelResult = accepted;
            var voiceService = context.Instance.Resolve<OrderVoiceTestService>();
            voiceService.SampleAvailable = sampleAvailable;
            var voiceHandler = context.Component.AgentVoiceHandler;

            controller.PlayOrderGestures(order);
            Assert.Single(context.Instance.InternalMessages.GetMessages<AgentOrderPresented>());
            Assert.Equal(expectedSentBeforeTick,
                context.Network.NetworkSentMessages.GetMessageCount<NetworkAgentVoicePlayed>());
            voiceHandler.PollVoices();

            var packet = Assert.Single(context.Network.NetworkSentMessages.GetMessages<NetworkAgentVoicePlayed>());
            Assert.Equal(agentId, packet.AgentId);
            Assert.Equal(expectedVoice, packet.VoiceTypeId);
            Assert.Equal(expectedSampleName, packet.SampleName);
            OrderGestureData? expectedGesture = accepted
                ? new OrderGestureData(order, WeaponClass.Undefined, isMounted: true, isLeftStance: true)
                : null;
            Assert.Equal(expectedGesture, packet.Gesture);
            Assert.Equal(expectedClipPlays, voiceService.Plays);
            Assert.Equal(expectedVanillaVoiceCalls, mirror.VanillaVoiceCalls);
            Assert.Single(mirror.SetActionChannelIndices);
        });
    }

    private static OrderController MountedOrderController(Context context, Harmony harmony, out MirrorAgent mirror, out Guid id)
    {
        PatchVoiceBoundary(harmony);
        PatchPrefix(harmony, AccessTools.PropertyGetter(typeof(LoadingWindow), nameof(LoadingWindow.IsLoadingWindowActive)),
            nameof(ShowOrderVoices));
        PatchPrefix(harmony, AccessTools.Method(typeof(Formation), nameof(Formation.GetMedianAgent)),
            nameof(NoFormationMedian));
        PatchPrefix(harmony, AccessTools.Method(typeof(Formation), nameof(Formation.GetCountOfUnitsWithCondition)),
            nameof(StubFormationCount));
        PatchPrefix(harmony, AccessTools.PropertyGetter(typeof(Formation), nameof(Formation.CountOfUnits)),
            nameof(StubFormationCount));
        // Regenerate the production wrapper after the headless engine and formation shims are installed.
        harmony.Patch(AccessTools.Method(typeof(OrderController), nameof(OrderController.PlayOrderGestures)),
            postfix: new HarmonyMethod(typeof(AgentOrderPresentationIntegrationTests), nameof(OrderGesturesPostfix)));

        Agent issuer = context.Spawn("peer", out mirror, out id);
        mirror.IsLeftStance = true;
        context.Mission.MainAgent = issuer;
        context.Mission.SpawnMount(issuer);

        var controller = ObjectHelper.SkipConstructor<OrderController>();
        controller.Owner = issuer;
        AccessTools.Field(typeof(OrderController), nameof(OrderController._selectedFormations)).SetValue(controller,
            new MBList<Formation> { ObjectHelper.SkipConstructor<Formation>() });
        return controller;
    }

    private static void PatchVoiceBoundary(Harmony harmony)
    {
        PatchPrefix(harmony, AccessTools.Constructor(typeof(SkinVoiceManager.SkinVoiceType), new[] { typeof(string) }),
            nameof(DefineVoiceType));
        PatchPrefix(harmony, AccessTools.Method(typeof(Agent), nameof(Agent.GetAgentVoiceDefinition)),
            nameof(IssuerVoiceDefinition));
        var method = AccessTools.Method(typeof(Agent), nameof(Agent.MakeVoice),
            new[] { typeof(SkinVoiceManager.SkinVoiceType), typeof(SkinVoiceManager.CombatVoiceNetworkPredictionType) });
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(AgentOrderPresentationIntegrationTests),
            nameof(PlayVanillaVoice)) { priority = Priority.Last });
    }

    private static void PatchPrefix(Harmony harmony, MethodBase original, string prefix) =>
        harmony.Patch(original, prefix: new HarmonyMethod(typeof(AgentOrderPresentationIntegrationTests), prefix));

    private static bool ShowOrderVoices(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool DefineVoiceType(ref SkinVoiceManager.SkinVoiceType __instance, string __0)
    {
        __instance.TypeID = __0;
        return false;
    }

    private static bool IssuerVoiceDefinition(ref string __result)
    {
        __result = "test-order-voice";
        return false;
    }

    private static bool PlayVanillaVoice(Agent __instance)
    {
        if (AgentMirror.TryGet(__instance, out var mirror))
            mirror.VanillaVoiceCalls++;
        return false;
    }

    private static bool NoFormationMedian(ref Agent __result)
    {
        __result = null;
        return false;
    }

    private static bool StubFormationCount(ref int __result)
    {
        __result = 1;
        return false;
    }

    private static void OrderGesturesPostfix() { }

    /// <summary>Supplies a fixed recording while the native order capture and network send run normally.</summary>
    private sealed class OrderVoiceTestService : IVanillaOrderVoiceService
    {
        public int Plays { get; private set; }
        public string? PlayedSample { get; private set; }
        public List<string> PlayedSamples { get; } = new List<string>();
        public bool SampleAvailable { get; set; } = true;

        public bool TrySelectClip(string voiceDefinition, string voiceTypeId, out VanillaOrderVoiceClip clip)
        {
            clip = SampleAvailable ? new VanillaOrderVoiceClip(Sample, voiceTypeId, null, Array.Empty<byte>()) : null;
            return SampleAvailable;
        }

        public bool TryGetClip(string sampleName, string voiceTypeId, string voiceDefinition,
            out VanillaOrderVoiceClip clip)
        {
            clip = new VanillaOrderVoiceClip(sampleName, voiceTypeId, null, Array.Empty<byte>());
            return true;
        }

        public bool TryPlay(Agent agent, VanillaOrderVoiceClip clip)
        {
            Plays++;
            PlayedSample = clip.SampleName;
            PlayedSamples.Add(clip.SampleName);
            return true;
        }

        public void WarmUp() { }
        public void Tick() { }
        public void Dispose() { }
    }

    private void RunScenario(Action<Context, Harmony> scenario, Action<Context>? join = null)
    {
        using var fixture = new MissionEngineFixture();
        EnvironmentInstance instance = Clients.First();
        SetControllerId(instance, "peer");
        var harmony = new Harmony($"{nameof(AgentOrderPresentationIntegrationTests)}.{Guid.NewGuid()}");
        try
        {
            // The environment installs mission patches before the fixture can intercept native agent calls.
            harmony.CreateClassProcessor(typeof(OrderGestureReplayPatch)).Patch();
            instance.Call(() =>
            {
                var context = new Context(fixture.CreateMission(instance), instance);
                scenario(context, harmony);
            });
            if (join != null)
            {
                var joiner = Clients.Last();
                SetControllerId(joiner, "joiner");
                joiner.Call(() => join(new Context(fixture.CreateMission(joiner), joiner)));
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private sealed class Context
    {
        public EnvironmentInstance Instance { get; }
        public MockMission Mission { get; }
        public ICoopMissionComponent Component { get; }
        public INetworkAgentRegistry Registry => Component.AgentRegistry;
        public MockBattleNetwork Network { get; }

        public Context(MockMission mission, EnvironmentInstance instance)
        {
            Instance = instance;
            Mission = mission;
            Component = instance.Resolve<ICoopMissionComponent>();
            Network = instance.Resolve<MockBattleNetwork>();
        }

        public Agent Spawn(string owner, out MirrorAgent mirror, out Guid id)
        {
            id = Guid.NewGuid();
            return Spawn(owner, id, out mirror);
        }

        public Agent Spawn(string owner, Guid id, out MirrorAgent mirror)
        {
            bool local = owner == Instance.Resolve<IControllerIdProvider>().ControllerId;
            Agent agent = Mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(local ? AgentControllerType.Player : AgentControllerType.None));
            Assert.True(AgentMirror.TryGet(agent, out mirror));
            Assert.True(Registry.TryRegisterAgent(owner, id, agent));
            return agent;
        }
    }
}
