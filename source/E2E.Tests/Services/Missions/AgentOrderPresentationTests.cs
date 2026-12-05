using Common.Util;
using E2E.Tests.Environment.MockEngine;
using HarmonyLib;
using Missions.Agents.Handlers;
using Missions.Agents.Patches;
using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// Regression coverage for classifying player order gestures and voices.
/// </summary>
public class AgentOrderPresentationTests
{
    [Theory]
    [InlineData("act_command")]
    [InlineData("act_command_follow_unarmed")]
    [InlineData("act_horse_command")]
    [InlineData("act_horse_command_follow_2h")]
    public void IsOrderGesture_AcceptsPlayerCommandActions(string actionName)
    {
        Assert.True(AgentActionHandler.IsOrderGesture(actionName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("act_walk_forward")]
    [InlineData("act_mount")]
    public void IsOrderGesture_RejectsUnrelatedActions(string? actionName)
    {
        Assert.False(AgentActionHandler.IsOrderGesture(actionName));
    }

    [Fact]
    public void OrderVoiceContext_TracksNestedCalls()
    {
        Assert.False(OrderVoiceContextPatch.IsActive);

        OrderVoiceContextPatch.Enter();
        try
        {
            Assert.True(OrderVoiceContextPatch.IsActive);

            OrderVoiceContextPatch.Enter();
            try
            {
                Assert.True(OrderVoiceContextPatch.IsActive);
            }
            finally
            {
                OrderVoiceContextPatch.Exit();
            }

            Assert.True(OrderVoiceContextPatch.IsActive);
        }
        finally
        {
            OrderVoiceContextPatch.Exit();
        }

        Assert.False(OrderVoiceContextPatch.IsActive);
    }

    [Fact]
    public void NativeOrderReplay_UsesIssuerStanceAndPuppetMountForChannelOne()
    {
        using var engine = new MissionEngineFixture();
        var harmony = new Harmony($"{nameof(NativeOrderReplay_UsesIssuerStanceAndPuppetMountForChannelOne)}.{Guid.NewGuid()}");
        try
        {
            harmony.CreateClassProcessor(typeof(OrderGestureReplayPatch)).Patch();
            var puppet = ObjectHelper.SkipConstructor<Agent>();
            var mirror = new MirrorAgent { Controller = AgentControllerType.None };
            AgentMirror.Bind(puppet, mirror);

            OrderGestureReplayPatch.Play(puppet, OrderType.FollowMe, isLeftStance: true);
            int footFollow = Assert.Single(mirror.SetActionChannelIndices);
            Assert.Equal(ActionIndexCache.act_command_follow_unarmed_leftstance.Index, footFollow);
            Assert.Equal(1, mirror.LastSetActionChannel);
            Assert.False(mirror.LastSetActionIgnorePriority);

            mirror.SetActionChannelIndices.Clear();
            mirror.MountAgent = ObjectHelper.SkipConstructor<Agent>();
            OrderGestureReplayPatch.Play(puppet, OrderType.FollowMe, isLeftStance: true);
            int mountedFollow = Assert.Single(mirror.SetActionChannelIndices);
            Assert.Equal(ActionIndexCache.act_horse_command_follow_unarmed.Index, mountedFollow);
            Assert.NotEqual(footFollow, mountedFollow);

            mirror.SetActionChannelIndices.Clear();
            mirror.MountAgent = null;
            OrderGestureReplayPatch.Play(puppet, OrderType.FormWider, isLeftStance: false);
            int footWider = Assert.Single(mirror.SetActionChannelIndices);
            Assert.Equal(ActionIndexCache.act_command_unarmed.Index, footWider);
            Assert.NotEqual(footFollow, footWider);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }
}
