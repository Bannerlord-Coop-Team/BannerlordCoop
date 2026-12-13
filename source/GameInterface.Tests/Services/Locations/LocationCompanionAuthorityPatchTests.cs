using GameInterface.Services.Entity;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Hosting;
using GameInterface.Services.Locations.Patches;
using Moq;
using System;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.MountAndBlade;
using Xunit;
using FormatterServices = System.Runtime.Serialization.FormatterServices;
using MissionRemoval = GameInterface.Services.Locations.Patches.LocationCharacterListPatches.MissionRemoval;

namespace GameInterface.Tests.Services.Locations;

public class LocationCompanionAuthorityPatchTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void SpawnCapture_ExcludesPlayerOwnedPartyAgents(
        bool isLocalPlayerPartyAgent,
        bool expected)
    {
        Assert.Equal(expected,
            LocationAgentSpawnedPatch.ShouldCaptureAsAmbientNpc(isLocalPlayerPartyAgent));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void DefaultLocationSpawn_BypassesNativeSpawnSuppressionOnlyForOwnedCompanions(
        bool isOwnedCompanion,
        bool suppressNativeSpawns,
        bool expected)
    {
        Assert.Equal(expected,
            LocationNativeSpawnSuppressionPatches.ShouldAllowDefaultLocationSpawn(
                isOwnedCompanion,
                suppressNativeSpawns));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void EnteringLocationSpawn_BypassesNativeSpawnSuppressionOnlyForOwnedCompanions(
        bool isOwnedCompanion,
        bool suppressNativeSpawns,
        bool expected)
    {
        Assert.Equal(expected,
            LocationNativeSpawnSuppressionPatches.ShouldAllowEnteringLocationSpawn(
                isOwnedCompanion,
                suppressNativeSpawns));
    }

    [Fact]
    public void DelayedPopulationSimulation_SkipsMainAgentRegardlessOfOrigin()
    {
        var mainAgent = CreateAgentWithSimpleOrigin();

        using var state = CreateAuthorityState();

        Assert.True(state.IsPlayerPartyAgent(mainAgent, mainAgent));
    }

    [Fact]
    public void DelayedPopulationSimulation_SkipsRegisteredRemotePartyPuppet()
    {
        var remotePartyPuppet = CreateAgentWithSimpleOrigin();
        var ambientNpc = CreateAgentWithSimpleOrigin();
        using var state = CreateAuthorityState();
        state.BeginMission(
            "settlement|tavern",
            agent => ReferenceEquals(agent, remotePartyPuppet));

        using (state.ReplayNativePopulation())
        {
            Assert.False(LocationNativeSpawnSuppressionPatches.ShouldSimulateAgent(state, remotePartyPuppet, mainAgent: null));
            Assert.True(LocationNativeSpawnSuppressionPatches.ShouldSimulateAgent(state, ambientNpc, mainAgent: null));
        }

        Assert.True(LocationNativeSpawnSuppressionPatches.ShouldSimulateAgent(state, remotePartyPuppet, mainAgent: null));
    }

    [Theory]
    [InlineData(true, true, true, true, true, MissionRemoval.RunOriginal)]
    [InlineData(false, true, true, false, true, MissionRemoval.RunOriginal)]
    [InlineData(true, false, true, false, true, MissionRemoval.RunOriginal)]
    [InlineData(true, true, true, false, true, MissionRemoval.Request)]
    [InlineData(true, true, false, false, true, MissionRemoval.BlockNonHost)]
    [InlineData(true, true, true, false, false, MissionRemoval.AlreadyGone)]
    public void DecideMissionRemoval_RequestsOnlyPresentNpcsOnTheHost(
        bool isCurrentLocation, bool missionActive, bool isHost, bool isPassageMove, bool containsEntry, Enum expected)
    {
        var authority = Mock.Of<ILocationNpcAuthorityState>(state =>
            state.IsCoopLocationMissionActive == missionActive && state.IsLocalHostConfirmed == isHost);

        Assert.Equal(expected, LocationCharacterListPatches.DecideMissionRemoval(
            authority, isCurrentLocation, isPassageMove, containsEntry));
    }

    /// <summary>Builds an authority state over a real, empty host registry.</summary>
    private static LocationNpcAuthorityState CreateAuthorityState()
        => new LocationNpcAuthorityState(new LocationHostRegistry(new ControllerIdProvider()));

    private static Agent CreateAgentWithSimpleOrigin()
    {
        var agent = (Agent)FormatterServices.GetUninitializedObject(typeof(Agent));
        agent.Origin = (SimpleAgentOrigin)FormatterServices.GetUninitializedObject(typeof(SimpleAgentOrigin));
        return agent;
    }
}
