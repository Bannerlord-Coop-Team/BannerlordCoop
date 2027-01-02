using Common.Util;
using GameInterface.Services.Entity;
using Missions;
using Missions.Agents.Extensions;
using Missions.Agents.Packets;
using Moq;
using System;
using System.Collections.Generic;
using System.Threading;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// Unit tests for <see cref="NetworkAgentRegistry.TryTransferAuthority"/> — the per-agent authority move that
/// underpins host migration (a successor adopting the old host's agents) and control transfer. Also covers the
/// per-agent removal that shares the same controller bookkeeping. Uses an
/// uninitialized <see cref="Agent"/> as a registry key; no agent behaviour is exercised, so no live mission
/// is needed.
/// </summary>
public class NetworkAgentRegistryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CosmeticIdentity_SurvivesDeregistrationUntilDeletionOrReset(bool reset)
    {
        var (registry, agent, id) = RegisterAgent("owner", "owner");
        Assert.True(registry.TryGetCosmeticAgentInfo(agent, out _, out _, out bool registered));
        Assert.True(registered);
        Assert.True(registry.RemoveAgent(id));
        Assert.False(registry.TryGetAgentInfo(id, out _));
        Assert.True(registry.TryGetCosmeticAgentInfo(
            agent, out var cosmeticInfo, out bool locallyControlled, out registered));
        Assert.Equal(id, cosmeticInfo.AgentId);
        Assert.True(locallyControlled);
        Assert.False(registered);
        Assert.True(registry.TryGetCosmeticAgent(id, out var corpse));
        Assert.Same(agent, corpse);
        Assert.True(registry.TryGetCosmeticAgentId(agent, out Guid cosmeticId));
        Assert.Equal(id, cosmeticId);
        if (reset) registry.Clear();
        else registry.ForgetCosmeticAgent(agent);
        Assert.False(registry.TryGetCosmeticAgent(id, out _));
        Assert.False(registry.TryGetCosmeticAgentId(agent, out _));
        Assert.Equal(!reset, registry.WasRemoved(id));
        Assert.True(registry.TryRegisterAgent("owner", id, agent));
        Assert.False(registry.WasRemoved(id));
    }

    [Fact]
    public void DeletedAgent_IsNotReturned_ButItsEntryStaysUntilRemoved()
    {
        var (registry, agent, id) = RegisterAgent("owner", "me");
        Assert.True(registry.TryGetAgentInfo(id, out var info));
        Assert.Same(agent, info.Agent);

        agent.OnDelete();

        Assert.True(registry.TryGetAgentInfo(id, out info));
        Assert.Null(info.Agent);
        Assert.False(agent.IsLive());
        Assert.True(registry.RemoveAgent(id));
        Assert.False(registry.TryGetAgentInfo(agent, out _));
    }

    private static NetworkAgentRegistry NewRegistry(string localControllerId)
    {
        var provider = new Mock<IControllerIdProvider>();
        provider.SetupGet(p => p.ControllerId).Returns(localControllerId);
        return new NetworkAgentRegistry(provider.Object);
    }

    private static (NetworkAgentRegistry registry, Agent agent, Guid id) RegisterAgent(string ownerControllerId, string localControllerId)
    {
        var registry = NewRegistry(localControllerId);
        var agent = ObjectHelper.SkipConstructor<Agent>();
        var id = Guid.NewGuid();

        Assert.True(registry.TryRegisterAgent(ownerControllerId, id, agent));
        return (registry, agent, id);
    }

    [Fact]
    public void TransferAuthority_MovesCurrentAuthority_PreservingOriginalOwner()
    {
        var (registry, _, id) = RegisterAgent(ownerControllerId: "host", localControllerId: "me");

        Assert.True(registry.TryGetAgentInfo(id, out var before));
        Assert.Equal("host", before.CurrentAuthority);
        Assert.Equal("host", before.OriginalOwner);
        Assert.Equal(0, before.AuthorityRevision);

        Assert.True(registry.TryTransferAuthority("me", id));

        Assert.True(registry.TryGetAgentInfo(id, out var after));
        Assert.Equal("me", after.CurrentAuthority);   // authority moved to the successor
        Assert.Equal("host", after.OriginalOwner);     // original owner is preserved
        Assert.Equal(1, after.AuthorityRevision);
    }

    [Fact]
    public void CatchUpRegistration_PreservesAuthorityRevisionAcrossNextTransfer()
    {
        var registry = NewRegistry(localControllerId: "successor");
        var agent = ObjectHelper.SkipConstructor<Agent>();
        Guid agentId = Guid.NewGuid();

        Assert.True(registry.TryRegisterAgent(
            "current", "origin", "origin:epoch-1", agentId, 42, agent,
            authorityRevision: 4));

        Assert.True(registry.TryGetAgentInfo(agentId, out var caughtUp));
        Assert.Equal(4, caughtUp.AuthorityRevision);

        Assert.True(registry.TryTransferAuthority("successor", agentId));

        Assert.True(registry.TryGetAgentInfo(agentId, out var transferred));
        Assert.Equal("successor", transferred.CurrentAuthority);
        Assert.Equal(5, transferred.AuthorityRevision);
    }

    [Fact]
    public void AuthoritativeMigrationRevision_ConvergesExistingAndRejoinedRegistries()
    {
        var existing = NewRegistry(localControllerId: "observer");
        var rejoined = NewRegistry(localControllerId: "rejoined");
        Guid agentId = Guid.NewGuid();

        Assert.True(existing.TryRegisterAgent(
            "host-a", "host-a", "host-a:epoch-1", agentId, 7,
            ObjectHelper.SkipConstructor<Agent>()));
        Assert.True(existing.TryTransferAuthority("host-b", agentId, authorityRevision: 1));

        Assert.True(rejoined.TryRegisterAgent(
            "host-b", "host-a", "host-a:epoch-1", agentId, 7,
            ObjectHelper.SkipConstructor<Agent>(), authorityRevision: 1));

        Assert.True(existing.TryTransferAuthority("host-c", agentId, authorityRevision: 2));
        Assert.True(rejoined.TryTransferAuthority("host-c", agentId, authorityRevision: 2));

        Assert.True(existing.TryGetAgentInfo(agentId, out var existingInfo));
        Assert.True(rejoined.TryGetAgentInfo(agentId, out var rejoinedInfo));
        Assert.Equal("host-c", existingInfo.CurrentAuthority);
        Assert.Equal("host-c", rejoinedInfo.CurrentAuthority);
        Assert.Equal(2, existingInfo.AuthorityRevision);
        Assert.Equal(2, rejoinedInfo.AuthorityRevision);
    }

    [Fact]
    public void DelayedOldHostRecord_AfterTwoMigrations_ConvergesPromotedAndObserverRegistries()
    {
        var promoted = NewRegistry(localControllerId: "host-c");
        var observer = NewRegistry(localControllerId: "observer");
        Guid agentId = Guid.NewGuid();

        Assert.True(promoted.TryRegisterAgent(
            "host-b", "host-a", "host-a:epoch-1", agentId, 7,
            ObjectHelper.SkipConstructor<Agent>(), authorityRevision: 0));
        Assert.True(observer.TryRegisterAgent(
            "host-b", "host-a", "host-a:epoch-1", agentId, 7,
            ObjectHelper.SkipConstructor<Agent>(), authorityRevision: 0));

        Assert.True(promoted.TryTransferAuthority("host-c", agentId, authorityRevision: 2));
        Assert.True(observer.TryTransferAuthority("host-c", agentId, authorityRevision: 2));

        Assert.True(promoted.TryGetAgentInfo(agentId, out var promotedInfo));
        Assert.True(observer.TryGetAgentInfo(agentId, out var observerInfo));
        Assert.Equal("host-c", promotedInfo.CurrentAuthority);
        Assert.Equal("host-c", observerInfo.CurrentAuthority);
        Assert.Equal(2, promotedInfo.AuthorityRevision);
        Assert.Equal(2, observerInfo.AuthorityRevision);
        Assert.True(promoted.IsLocallyControlled(agentId));
        Assert.False(observer.IsLocallyControlled(agentId));
    }

    [Fact]
    public void TransferAuthority_ToLocalController_MakesAgentLocallyControlled()
    {
        var (registry, agent, id) = RegisterAgent(ownerControllerId: "host", localControllerId: "me");

        Assert.False(registry.IsLocallyControlled(id));

        Assert.True(registry.TryTransferAuthority("me", id));

        Assert.True(registry.IsLocallyControlled(id));
        Assert.True(registry.IsLocallyControlled(agent));
    }

    [Fact]
    public void ReturnRetainedPlayer_NotifiesOnceAfterCommittingRiderAndMountTogether()
    {
        var (registry, _, riderId) = RegisterAgent("host", "me");
        Guid mountId = Guid.NewGuid();
        Assert.True(registry.TryRegisterAgent("host", mountId, ObjectHelper.SkipConstructor<Agent>()));
        var notified = new List<Guid>();
        registry.AgentBecameLocallyControlled += info =>
        {
            // A separate reader detects a notification made under the reentrant registry lock.
            bool committed = false;
            var reader = new Thread(() =>
                committed = registry.IsLocallyControlled(riderId) && registry.IsLocallyControlled(mountId))
            {
                IsBackground = true,
            };
            reader.Start();
            Assert.True(reader.Join(TimeSpan.FromSeconds(5)));
            Assert.True(committed);
            notified.Add(info.AgentId);
        };

        Assert.True(registry.TryReturnRetainedPlayer("host", "me", riderId, 0, mountId, 0));
        Assert.True(registry.TryReturnRetainedPlayer("host", "me", riderId, 0, mountId, 0));
        Assert.Equal(new[] { riderId, mountId }, notified);
    }

    [Fact]
    public void TransferAuthority_ReindexesControllerLists()
    {
        var (registry, _, id) = RegisterAgent(ownerControllerId: "host", localControllerId: "me");

        Assert.Single(registry.GetAgents("host"));
        Assert.Empty(registry.GetAgents("me"));

        Assert.True(registry.TryTransferAuthority("me", id));

        Assert.Empty(registry.GetAgents("host"));
        Assert.Single(registry.GetAgents("me"));
    }

    [Fact]
    public void TransferAuthority_IsIdempotent_WhenTargetAlreadyHoldsIt()
    {
        var (registry, _, id) = RegisterAgent(ownerControllerId: "host", localControllerId: "me");

        Assert.True(registry.TryTransferAuthority("host", id));

        Assert.True(registry.TryGetAgentInfo(id, out var info));
        Assert.Equal("host", info.CurrentAuthority);
    }

    [Fact]
    public void TransferAuthority_ClearsEquipmentStateFromPreviousController()
    {
        var (registry, _, id) = RegisterAgent(ownerControllerId: "host", localControllerId: "me");
        Assert.True(registry.TryGetAgentInfo(id, out var info));
        info.RecordAuthoritativeEquipment(new AgentEquipmentData(
            EquipmentIndex.Weapon0,
            EquipmentIndex.Weapon2,
            0));


        Assert.True(registry.TryTransferAuthority("me", id));

        Assert.False(info.TryGetAuthoritativeEquipment(out _));
    }

    [Fact]
    public void TransferAuthority_ForUnknownAgent_Fails()
    {
        var registry = NewRegistry(localControllerId: "me");

        Assert.False(registry.TryTransferAuthority("me", Guid.NewGuid()));
    }

    [Fact]
    public void CompactMovementIdentity_StaysInMovementScopeAfterTransfer()
    {
        var registry = NewRegistry(localControllerId: "successor");
        var agent = ObjectHelper.SkipConstructor<Agent>();
        Guid agentId = Guid.NewGuid();

        Assert.True(registry.TryRegisterAgent("host", agentId, 42, agent));
        Assert.True(registry.TryTransferAuthority("successor", agentId));

        Assert.True(registry.TryGetAgentInfo("host", 42, out var resolved));
        Assert.Same(agent, resolved.Agent);
        Assert.Equal("host", resolved.OriginalOwner);
        Assert.Equal("host", resolved.MovementScopeId);
        Assert.Equal("successor", resolved.CurrentAuthority);
    }

    [Fact]
    public void CompactMovementIdentity_IsUniqueWithinMovementScope()
    {
        var registry = NewRegistry(localControllerId: "me");

        Assert.True(registry.TryRegisterAgent(
            "host", "host", "host:epoch-1", Guid.NewGuid(), 7,
            ObjectHelper.SkipConstructor<Agent>()));
        Assert.False(registry.TryRegisterAgent(
            "host", "host", "host:epoch-1", Guid.NewGuid(), 7,
            ObjectHelper.SkipConstructor<Agent>()));
        Assert.True(registry.TryRegisterAgent(
            "host", "host", "host:epoch-2", Guid.NewGuid(), 7,
            ObjectHelper.SkipConstructor<Agent>()));
    }

    [Fact]
    public void RemoveAgent_DropsTheControllerEntryWithItsLastAgent()
    {
        var registry = NewRegistry(localControllerId: "me");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Assert.True(registry.TryRegisterAgent("host", first, ObjectHelper.SkipConstructor<Agent>()));
        Assert.True(registry.TryRegisterAgent("host", second, ObjectHelper.SkipConstructor<Agent>()));

        Assert.True(registry.RemoveAgent(first));
        Assert.Contains("host", registry.GetControllerIds());

        Assert.True(registry.RemoveAgent(second));
        Assert.DoesNotContain("host", registry.GetControllerIds());
    }

    [Fact]
    public void CatchUpRegistration_PreservesSeparateRiderAndMountMovementScopes()
    {
        var registry = NewRegistry(localControllerId: "observer");
        var rider = ObjectHelper.SkipConstructor<Agent>();
        var mount = ObjectHelper.SkipConstructor<Agent>();

        Assert.True(registry.TryRegisterAgent(
            "successor", "rider-origin", "rider-origin:epoch-1",
            Guid.NewGuid(), 11, rider));
        Assert.True(registry.TryRegisterAgent(
            "successor", "mount-origin", "mount-origin:epoch-4",
            Guid.NewGuid(), 9, mount));

        Assert.True(registry.TryGetAgentInfo("rider-origin:epoch-1", 11, out var resolvedRider));
        Assert.Same(rider, resolvedRider.Agent);
        Assert.Equal("rider-origin", resolvedRider.OriginalOwner);
        Assert.Equal("successor", resolvedRider.CurrentAuthority);

        Assert.True(registry.TryGetAgentInfo("mount-origin:epoch-4", 9, out var resolvedMount));
        Assert.Same(mount, resolvedMount.Agent);
        Assert.Equal("mount-origin", resolvedMount.OriginalOwner);
        Assert.Equal("successor", resolvedMount.CurrentAuthority);
    }

    /// <summary>The agent id resolves back to the same agent and keeps the stable owner for result attribution.</summary>
    [Fact]
    [Trait("Requirement", "BR-105")]
    public void AgentIdentifier_RoundTripsToTheSameAgent_AndPreservesStableOwner()
    {
        var provider = new Mock<IControllerIdProvider>();
        provider.SetupGet(p => p.ControllerId).Returns("me");
        var registry = new NetworkAgentRegistry(provider.Object);

        var agent = ObjectHelper.SkipConstructor<Agent>();
        var agentId = Guid.NewGuid();

        Assert.True(registry.TryRegisterAgent("owner1", agentId, agent));

        // The id resolves to the same agent and carries the stable owner.
        Assert.True(registry.TryGetAgentInfo(agentId, out var byId));
        Assert.Same(agent, byId.Agent);
        Assert.Equal(agentId, byId.AgentId);
        Assert.Equal("owner1", byId.OriginalOwner);

        // The reverse lookup resolves to the same stable id.
        Assert.True(registry.TryGetAgentInfo(agent, out var byAgent));
        Assert.Equal(agentId, byAgent.AgentId);
    }
}
