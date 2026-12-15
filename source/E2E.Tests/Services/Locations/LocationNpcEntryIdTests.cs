using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Util;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Messages;
using GameInterface.Services.Locations.Patches;
using HarmonyLib;
using Moq;
using SandBox;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

/// <summary>Checks that puppet binding and roster updates distinguish NPCs with the same template.</summary>
public class LocationNpcEntryIdTests : SettlementTestEnvironment
{
    public LocationNpcEntryIdTests(ITestOutputHelper output) : base(output)
    {
    }

    private (SettlementClientFixture host, Location serverLocation, string[] partyIds) EnterMissionWithSyncedNpcs(
        int count, params string[] controllerIds)
    {
        var (instanceId, partyIds) = CreateSettlement(controllerIds);
        string locationId = instanceId.Split('|')[1];
        var characterId = this.CreateSyncedCharacter();
        for (int index = 0; index < count; index++) this.AddCharacterToLocation(locationId, characterId);

        var host = EnterLocation(Clients.First(), instanceId);
        return (host, Server.GetRegisteredObject<Location>(locationId), partyIds);
    }

    private (SettlementClientFixture peer, LocationCharacterData data, string partyId) SpawnSecondNpcOnHost()
    {
        var (host, _, partyIds) = EnterMissionWithSyncedNpcs(2, "A", "B");
        var peer = EnterLocation(Clients.Last(), host.InstanceId);
        LocationCharacterData data = null!;
        host.Instance.Call(() =>
        {
            var agent = host.Mission.SpawnAgent(host.Location.GetCharacterList().Last().GetAgentBuildData());
            Assert.True(host.Instance.Resolve<ILocationPuppetRosterBinder>().TryExtractRosterData(agent, out data));
        });
        return (peer, data, partyIds[1]);
    }

    [Fact]
    public void PeerBindsSecondNpcFirst_MatchesHostEntryInsteadOfTemplate()
    {
        var (peer, data, _) = SpawnSecondNpcOnHost();
        peer.Instance.Call(() =>
        {
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            var expected = peer.Location.GetCharacterList().Last();
            Assert.True(binder.TryBindOrReconstruct(data, out var bound));
            Assert.Same(expected, bound);
            Assert.Equal(2, peer.Location.GetCharacterList().Count());
        });
    }

    [Fact]
    public void Snapshot_RestoresMissingNpcById_AndRebuiltNpcIsNotDuplicated()
    {
        var (peer, data, partyId) = SpawnSecondNpcOnHost();
        var adds = Server.NetworkSentMessages.GetMessages<NetworkAddLocationCharacter>().ToList();
        Assert.Equal(2, adds.Count);
        var lateAdd = adds[1];
        Assert.NotNull(lateAdd.Data.EntryId);
        Assert.Equal(lateAdd.Data.EntryId, data.EntryId);
        LocationCharacter rebuilt = null!;
        peer.Instance.Call(() =>
        {
            // An active town encounter lets RemoveEntry notify the mission through ChangeLocation.
            Campaign.Current.LocationEncounter = new TownEncounter(peer.Settlement);
            // The peer missed the second add, so the puppet has to rebuild that NPC.
            Assert.True(peer.Location._characterList.Remove(peer.Location.GetCharacterList().Last()));
            var first = Assert.Single(peer.Location.GetCharacterList());
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            Assert.True(binder.TryBindOrReconstruct(data, out rebuilt));
            // Without the first NPC, only the snapshot can add it back.
            Assert.True(peer.Location._characterList.Remove(first));
        });

        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            var settlement = Server.GetRegisteredObject<Settlement>(peer.InstanceId.Split('|')[0]);
            var party = Server.GetRegisteredObject<MobileParty>(partyId);
            Server.Resolve<SettlementPopulationTracker>().OnPartyEnteredSettlement(settlement, party);
        });

        var snapshot = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLocationRosterSnapshot>());
        Assert.Equal(2, snapshot.Entries.Length);
        Assert.Single(snapshot.Entries, entry => entry.EntryId == lateAdd.Data.EntryId);
        peer.Instance.Call(() =>
        {
            var roster = peer.Instance.Resolve<ILocationNpcRoster>();
            var restored = peer.Location.GetCharacterList().Last();
            Assert.Equal(adds[0].Data.EntryId, roster.GetEntryId(restored));
            var expected = new[] { rebuilt, restored };
            Assert.Equal(expected, peer.Location.GetCharacterList());
            LocationCharacterListPatches.AddEntry(
                roster, peer.Location, LocationRosterSetup.CreateEntry(rebuilt.Character), lateAdd.Data.EntryId);
            Assert.Equal(expected, peer.Location.GetCharacterList());
        });
    }

    [Fact]
    public void MissionNpcPassageMove_KeepsServerEntry()
    {
        var otherId = CreateRegisteredObject<Location>();
        var (host, serverLocation, _) = EnterMissionWithSyncedNpcs(1, "A");
        var serverEntry = Assert.Single(serverLocation.GetCharacterList());
        host.Instance.Call(() =>
        {
            Campaign.Current.LocationEncounter = new TownEncounter(host.Settlement);
            var other = host.Instance.GetRegisteredObject<Location>(otherId);
            var entry = Assert.Single(host.Location.GetCharacterList());
            // Without ChangeLocation as a target, the recorder saw zero RemoveLocationCharacter calls in Release.
            using var calls = new MethodCallRecorder(Priority.First, true,
                AccessTools.Method(typeof(Location), nameof(Location.RemoveLocationCharacter)),
                AccessTools.Method(typeof(LocationComplex), nameof(LocationComplex.ChangeLocation)));
            LocationComplex.Current.ChangeLocation(entry, host.Location, other);
            Assert.Equal(new[] { nameof(LocationComplex.ChangeLocation), nameof(Location.RemoveLocationCharacter) },
                calls.CallsFor(host.Instance));
            Assert.Same(entry, Assert.Single(other.GetCharacterList()));
            Assert.False(host.Instance.Resolve<ILocationNpcAuthorityState>().IsPassageMove(entry));
        });

        Assert.Same(serverEntry, Assert.Single(serverLocation.GetCharacterList()));
        Assert.Empty(host.Location.GetCharacterList());
    }

    [Fact]
    public void HostRemovalInFlight_PartyLeavesSettlementBeforeDelivery_KeepsBothRosters()
    {
        var (host, serverLocation, _) = EnterMissionWithSyncedNpcs(1, "A");
        var router = Server.Resolve<TestNetworkRouter>();
        router.AutoDrainReady = false;

        host.Instance.Call(() => host.Location.RemoveLocationCharacter(Assert.Single(host.Location.GetCharacterList())));
        LeaveCampaignSettlement(host.ControllerId);
        router.DrainReady();

        Assert.Single(Server.InternalMessages.GetMessages<NetworkRequestRemoveLocationCharacter>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkRemoveLocationCharacter>());
        Assert.Single(serverLocation.GetCharacterList());
        Assert.Single(host.Location.GetCharacterList());
    }

    [Fact]
    public void OnAgentRemoved_SecondNpcOfSameTemplate_KeepsFirstOnServerAndBothClients()
    {
        var (host, serverLocation, _) = EnterMissionWithSyncedNpcs(2, "A", "B");
        var peer = EnterLocation(Clients.Last(), host.InstanceId);
        var serverSurvivor = serverLocation.GetCharacterList().First();
        var serverVictim = serverLocation.GetCharacterList().Last();
        var hostSurvivor = host.Location.GetCharacterList().First();
        var peerSurvivor = peer.Location.GetCharacterList().First();

        host.Instance.Call(() =>
        {
            Campaign.Current.LocationEncounter = new TownEncounter(host.Settlement);
            var victim = host.Mission.SpawnAgent(host.Location.GetCharacterList().Last().GetAgentBuildData());
            var logic = ObjectHelper.SkipConstructor<MissionLocationLogic>();
            logic.OnAgentRemoved(victim, null, AgentState.Killed, default);
        });

        Assert.Same(serverSurvivor, Assert.Single(serverLocation.GetCharacterList()));
        Assert.False(Server.Resolve<ILocationNpcRoster>().IsSynced(serverVictim));
        Assert.Same(hostSurvivor, Assert.Single(host.Location.GetCharacterList()));
        Assert.Same(peerSurvivor, Assert.Single(peer.Location.GetCharacterList()));
        var request = Assert.Single(host.Instance.NetworkSentMessages.GetMessages<NetworkRequestRemoveLocationCharacter>());
        var echo = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkRemoveLocationCharacter>());
        Assert.Equal(request.EntryId, echo.EntryId);
        Assert.Null(echo.CharacterId);
        Mock.Get(host.Instance.CampaignMissionContext).Verify(mission => mission.OnCharacterLocationChanged(
            It.IsAny<LocationCharacter>(), host.Location, null), Times.Never);
    }
}
