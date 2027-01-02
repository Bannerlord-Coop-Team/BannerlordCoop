using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Util;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Messages;
using GameInterface.Services.Locations.Patches;
using GameInterface.Services.MapEvents.Patches;
using HarmonyLib;
using Missions.Locations;
using Missions.Messages;
using Moq;
using SandBox;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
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

    private NetworkLocationRosterSnapshot BroadcastRosterSnapshot(SettlementClientFixture peer, string partyId)
    {
        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            var settlement = Server.GetRegisteredObject<Settlement>(peer.InstanceId.Split('|')[0]);
            var party = Server.GetRegisteredObject<MobileParty>(partyId);
            Server.Resolve<SettlementPopulationTracker>().OnPartyEnteredSettlement(settlement, party);
        });

        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLocationRosterSnapshot>());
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
            // An active town encounter lets the snapshot's AddEntry notify the mission through ChangeLocation.
            Campaign.Current.LocationEncounter = new TownEncounter(peer.Settlement);
            // The peer missed the second add, so the puppet has to rebuild that NPC.
            Assert.True(peer.Location._characterList.Remove(peer.Location.GetCharacterList().Last()));
            var first = Assert.Single(peer.Location.GetCharacterList());
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            Assert.True(binder.TryBindOrReconstruct(data, out rebuilt));
            // Without the first NPC, only the snapshot can add it back.
            Assert.True(peer.Location._characterList.Remove(first));
        });

        var snapshot = BroadcastRosterSnapshot(peer, partyId);
        Assert.Equal(2, snapshot.Entries.Length);
        Assert.Single(snapshot.Entries, entry => entry.EntryId == lateAdd.Data.EntryId);
        peer.Instance.Call(() =>
        {
            var roster = peer.Instance.Resolve<ILocationNpcRoster>();
            var entries = peer.Location.GetCharacterList().ToList();
            Assert.Equal(2, entries.Count);
            Assert.Contains(rebuilt, entries);
            Assert.Single(entries, entry => roster.GetEntryId(entry) == adds[0].Data.EntryId);
            LocationCharacterListPatches.AddEntry(
                roster, peer.Location, LocationRosterSetup.CreateEntry(rebuilt.Character), lateAdd.Data.EntryId);
            Assert.Equal(entries, peer.Location.GetCharacterList());
        });
    }

    [Fact]
    public void PeerRebuiltAmbientNpc_SurvivesSnapshot()
    {
        var (peer, data, partyId) = SpawnSecondNpcOnHost();
        var adds = Server.NetworkSentMessages.GetMessages<NetworkAddLocationCharacter>().ToList();
        Assert.Equal(2, adds.Count);
        var firstEntryId = adds[0].Data.EntryId;
        // A host's local ambience has no server entry id.
        var ambientRecord = new LocationCharacterData(
            data.LocationId, data.CharacterId, null, null, data.SpawnTag, null, null,
            data.CharacterRelation, fixedLocation: false, useCivilianEquipment: true);
        LocationCharacter second = null!;
        LocationCharacter ambient = null!;
        peer.Instance.Call(() =>
        {
            // An active town encounter lets the snapshot's AddEntry notify the mission through ChangeLocation.
            Campaign.Current.LocationEncounter = new TownEncounter(peer.Settlement);
            // Without the first NPC, only the snapshot can add it back, which shows the snapshot ran.
            Assert.True(peer.Location._characterList.Remove(peer.Location.GetCharacterList().First()));
            second = Assert.Single(peer.Location.GetCharacterList());
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            Assert.True(binder.TryBindOrReconstruct(ambientRecord, out ambient));
            Assert.False(peer.Instance.Resolve<ILocationNpcRoster>().IsSynced(ambient));
        });

        BroadcastRosterSnapshot(peer, partyId);

        peer.Instance.Call(() =>
        {
            var roster = peer.Instance.Resolve<ILocationNpcRoster>();
            var entries = peer.Location.GetCharacterList().ToList();
            Assert.Equal(3, entries.Count);
            Assert.Contains(second, entries);
            Assert.Contains(ambient, entries);
            Assert.Single(entries, entry => roster.GetEntryId(entry) == firstEntryId);
        });
    }

    [Fact]
    public void ServerAddSpawnedInHostMission_RecordCarriesEntryId_PeerKeepsOneEntry()
    {
        var (instanceId, _) = CreateSettlement("A", "B");
        var characterId = this.CreateSyncedCharacter();
        var host = EnterLocation(Clients.First(), instanceId);
        var peer = EnterLocation(Clients.Last(), instanceId);
        Agent spawned = null!;
        host.Instance.Call(() =>
        {
            // An active town encounter lets AddEntry's ChangeLocation reach the mission notify that spawns the NPC.
            Campaign.Current.LocationEncounter = new TownEncounter(host.Settlement);
            // Stands in for vanilla SpawnEnteringLocationCharacter, which spawns the arrival inside ChangeLocation.
            Mock.Get(host.Instance.CampaignMissionContext)
                .Setup(mission =>
                    mission.OnCharacterLocationChanged(It.IsAny<LocationCharacter>(), null, host.Location))
                .Callback<LocationCharacter, Location, Location>((entry, _, _) =>
                    spawned = Mission.Current.SpawnAgent(entry.GetAgentBuildData()
                        .Controller(AgentControllerType.AI).Team(host.Mission.DefenderTeam.Shell)));
        });
        // An active town encounter lets the peer's AddEntry notify its mission through ChangeLocation.
        peer.Instance.Call(() => Campaign.Current.LocationEncounter = new TownEncounter(peer.Settlement));

        this.AddCharacterToLocation(instanceId.Split('|')[1], characterId);
        host.Tick(0f);
        DrainNetwork();

        var entryId = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAddLocationCharacter>()).Data.EntryId;
        Assert.NotNull(entryId);
        Assert.NotNull(spawned);
        var batch = Assert.Single(peer.Instance.InternalMessages.GetMessages<NetworkSpawnLocationAgents>());
        Assert.True(new LocationAgentSpawnBatchCodec().TryDecode(batch, out var records));
        var record = Assert.Single(records, candidate => candidate.CharacterId == characterId);
        Assert.Equal(entryId, record.RosterEntry.EntryId);
        var puppet = GetAgentInfo(peer, record.AgentId).Agent;
        peer.Instance.Call(() =>
        {
            var entry = Assert.Single(peer.Location.GetCharacterList());
            Assert.Equal(entryId, peer.Instance.Resolve<ILocationNpcRoster>().GetEntryId(entry));
            Assert.Same(entry.AgentOrigin, puppet.Origin);
        });
    }

    [Fact]
    public void RebuiltNpc_OlderSnapshotThenServerAdd_KeepsItsEntry()
    {
        var (peer, data, partyId) = SpawnSecondNpcOnHost();
        var adds = Server.NetworkSentMessages.GetMessages<NetworkAddLocationCharacter>().ToList();
        Assert.Equal(2, adds.Count);
        var lateAdd = adds[1];
        // Built while the peer still holds both NPCs, so applying it changes nothing.
        var snapshot = BroadcastRosterSnapshot(peer, partyId);
        var older = new NetworkLocationRosterSnapshot(snapshot.SettlementId,
            snapshot.Entries.Where(entry => entry.EntryId != lateAdd.Data.EntryId).ToArray());
        LocationCharacter first = null!;
        LocationCharacter rebuilt = null!;
        peer.Instance.Call(() =>
        {
            // The puppet record beats the second add, so the binder rebuilds that NPC.
            Assert.True(peer.Location._characterList.Remove(peer.Location.GetCharacterList().Last()));
            first = Assert.Single(peer.Location.GetCharacterList());
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            Assert.True(binder.TryBindOrReconstruct(data, out rebuilt));
        });

        peer.Instance.SimulateMessage(this, older);
        peer.Instance.Call(() =>
        {
            Assert.Equal(new[] { first, rebuilt }, peer.Location.GetCharacterList());
            LocationCharacterListPatches.AddEntry(peer.Instance.Resolve<ILocationNpcRoster>(),
                peer.Location, LocationRosterSetup.CreateEntry(rebuilt.Character), lateAdd.Data.EntryId);
            Assert.Equal(new[] { first, rebuilt }, peer.Location.GetCharacterList());
        });

        // The add confirmed the entry, so a snapshot without it now removes it.
        peer.Instance.SimulateMessage(this, older);
        peer.Instance.Call(() => Assert.Equal(new[] { first }, peer.Location.GetCharacterList()));
    }

    [Fact]
    public void RebuiltNpc_MatchedBySnapshot_LaterSnapshotWithoutItRemovesIt()
    {
        var (peer, data, partyId) = SpawnSecondNpcOnHost();
        LocationCharacter first = null!;
        peer.Instance.Call(() =>
        {
            Assert.True(peer.Location._characterList.Remove(peer.Location.GetCharacterList().Last()));
            first = Assert.Single(peer.Location.GetCharacterList());
            var binder = peer.Instance.Resolve<ILocationPuppetRosterBinder>();
            Assert.True(binder.TryBindOrReconstruct(data, out _));
        });

        // This snapshot's row for the rebuilt entry confirms it.
        var snapshot = BroadcastRosterSnapshot(peer, partyId);
        peer.Instance.SimulateMessage(this, new NetworkLocationRosterSnapshot(snapshot.SettlementId,
            snapshot.Entries.Where(entry => entry.EntryId != data.EntryId).ToArray()));

        peer.Instance.Call(() => Assert.Equal(new[] { first }, peer.Location.GetCharacterList()));
    }

    // The host spawns the last NPC, and its spawn record is still unsent when the server removes that NPC.
    private (SettlementClientFixture host, SettlementClientFixture peer, Location serverLocation, LocationCharacter removed,
        string removedId) EnterWithUnsentSpawnOfLastNpc()
    {
        var (host, serverLocation, _) = EnterMissionWithSyncedNpcs(2, "A", "B");
        var peer = EnterLocation(Clients.Last(), host.InstanceId);
        LocationCharacter removed = null!;
        string removedId = null!;
        peer.Instance.Call(() =>
        {
            removed = peer.Location.GetCharacterList().Last();
            removedId = peer.Instance.Resolve<ILocationNpcRoster>().GetEntryId(removed);
        });
        Assert.NotNull(removedId);
        host.Instance.Call(() => Mission.Current.SpawnAgent(host.Location.GetCharacterList().Last().GetAgentBuildData()
            .Controller(AgentControllerType.AI).Team(host.Mission.DefenderTeam.Shell)));
        return (host, peer, serverLocation, removed, removedId);
    }

    private static void AssertPeerSkippedSpawnRecord(SettlementClientFixture peer, LocationCharacter removed,
        string removedId)
    {
        var batch = Assert.Single(peer.Instance.InternalMessages.GetMessages<NetworkSpawnLocationAgents>());
        Assert.Equal(SpawnBatchPurpose.Initial, batch.Purpose);
        Assert.True(new LocationAgentSpawnBatchCodec().TryDecode(batch, out var records));
        Assert.Equal(removedId, Assert.Single(records).RosterEntry.EntryId);
        peer.Instance.Call(() =>
        {
            Assert.Null(peer.Instance.Resolve<ILocationNpcRoster>().FindById(peer.Location, removedId));
            Assert.DoesNotContain(Mission.Current.Agents, agent => agent.Character == removed.Character);
        });
    }

    [Fact]
    public void ServerRemovalBeforeDelayedInitialSpawn_PeerDoesNotRebuildEntry()
    {
        var (host, peer, serverLocation, removed, removedId) = EnterWithUnsentSpawnOfLastNpc();
        LocationCharacter survivor = null!;
        // The fixture removes the peer's row for this NPC, and the server removal arrives before the host's spawn record.
        // Only the exact removal carries the id that stops that late record from rebuilding it.
        peer.Instance.Call(() =>
        {
            survivor = peer.Location.GetCharacterList().First();
            peer.Location._characterList.Remove(removed);
            peer.Instance.Resolve<ILocationNpcRoster>().Unregister(removed);
        });

        Server.Call(() => serverLocation.RemoveLocationCharacter(serverLocation.GetCharacterList().Last()));
        // The server removal reached the peer before the host's spawn record.
        peer.Instance.Call(() => Assert.True(peer.Instance.Resolve<ILocationNpcRoster>().WasRemoved(removedId)));
        host.Tick(0f);
        DrainNetwork();

        AssertPeerSkippedSpawnRecord(peer, removed, removedId);
        peer.Instance.Call(() => Assert.Same(survivor, Assert.Single(peer.Location.GetCharacterList())));
    }

    [Fact]
    public void ServerClearBeforeDelayedInitialSpawn_PeerDoesNotRebuildEntry()
    {
        var (host, peer, serverLocation, removed, removedId) = EnterWithUnsentSpawnOfLastNpc();
        // The fixture removes the peer's row for this NPC, so only the clear's server ids can record its removal.
        peer.Instance.Call(() =>
        {
            peer.Location._characterList.Remove(removed);
            peer.Instance.Resolve<ILocationNpcRoster>().Unregister(removed);
        });

        Server.Call(() => serverLocation.RemoveAllCharacters());
        // The clear reached the peer before the host's spawn record.
        peer.Instance.Call(() => Assert.True(peer.Instance.Resolve<ILocationNpcRoster>().WasRemoved(removedId)));
        host.Tick(0f);
        DrainNetwork();

        AssertPeerSkippedSpawnRecord(peer, removed, removedId);
        peer.Instance.Call(() => Assert.Empty(peer.Location.GetCharacterList()));
    }

    [Fact]
    public void PeerClearOfLocalPassageMove_LaterSnapshotLetsThatNpcSpawn()
    {
        var otherId = CreateRegisteredObject<Location>();
        var (host, _, partyIds) = EnterMissionWithSyncedNpcs(1, "A", "B");
        var peer = EnterLocation(Clients.Last(), host.InstanceId);
        var roster = peer.Instance.Resolve<ILocationNpcRoster>();
        string movedId = null!;
        peer.Instance.Call(() =>
        {
            // Moves the NPC the way LocationPuppetRosterBinder mirrors a passage move; the server keeps it in the first location.
            var moved = Assert.Single(peer.Location.GetCharacterList());
            movedId = roster.GetEntryId(moved);
            Assert.True(peer.Location._characterList.Remove(moved));
            var other = peer.Instance.GetRegisteredObject<Location>(otherId);
            other._characterList ??= new List<LocationCharacter>();
            other._characterList.Add(moved);
            // An active town encounter lets the snapshot's add reach the mission notify without throwing.
            Campaign.Current.LocationEncounter = new TownEncounter(peer.Settlement);
        });
        Assert.NotNull(movedId);

        // The server's second location is empty, so the clear names no ids and only the peer's own list records the NPC.
        Server.Call(() => Server.GetRegisteredObject<Location>(otherId).RemoveAllCharacters());
        peer.Instance.Call(() => Assert.True(roster.WasRemoved(movedId)));

        // The server sends one snapshot, which still lists the moved NPC in the first location.
        var snapshot = BroadcastRosterSnapshot(peer, partyIds[1]);
        Assert.Contains(snapshot.Entries, entry => entry.EntryId == movedId);
        LocationCharacter restored = null!;
        peer.Instance.Call(() =>
        {
            restored = Assert.Single(peer.Location.GetCharacterList());
            Assert.Equal(movedId, roster.GetEntryId(restored));
            Assert.False(roster.IsUnconfirmed(restored));
            Assert.False(roster.WasRemoved(movedId));
        });

        host.Instance.Call(() => Mission.Current.SpawnAgent(host.Location.GetCharacterList().Single().GetAgentBuildData()
            .Controller(AgentControllerType.AI).Team(host.Mission.DefenderTeam.Shell)));
        host.Tick(0f);
        DrainNetwork();

        peer.Instance.Call(() =>
        {
            Assert.Same(restored, Assert.Single(peer.Location.GetCharacterList()));
            Assert.Single(Mission.Current.Agents, agent => agent.Origin == restored.AgentOrigin);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddEntry_MissionNotifyThrows_ReplayLeavesOneAgentOnTheEntry(bool spawnedBeforeThrow)
    {
        var (instanceId, _) = CreateSettlement("A");
        var characterId = this.CreateSyncedCharacter();
        var client = EnterLocation(Clients.First(), instanceId);
        var failure = new InvalidOperationException("spawn failed");
        client.Instance.Call(() =>
        {
            // An active town encounter lets AddEntry's ChangeLocation reach the mission notify.
            Campaign.Current.LocationEncounter = new TownEncounter(client.Settlement);
            // Stands in for vanilla SpawnEnteringLocationCharacter; its first call throws before or after the spawn.
            var calls = 0;
            Mock.Get(client.Instance.CampaignMissionContext)
                .Setup(mission =>
                    mission.OnCharacterLocationChanged(It.IsAny<LocationCharacter>(), null, client.Location))
                .Callback<LocationCharacter, Location, Location>((arrival, _, _) =>
                {
                    var firstCall = calls++ == 0;
                    if (firstCall && !spawnedBeforeThrow) throw failure;
                    Mission.Current.SpawnAgent(arrival.GetAgentBuildData()
                        .Controller(AgentControllerType.AI).Team(client.Mission.DefenderTeam.Shell));
                    if (firstCall) throw failure;
                });
            var character = client.Instance.GetRegisteredObject<CharacterObject>(characterId);
            var roster = client.Instance.Resolve<ILocationNpcRoster>();

            using (new AllowedThread())
            {
                Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
                    LocationCharacterListPatches.AddEntry(
                        roster, client.Location, LocationRosterSetup.CreateEntry(character), "7")));
                LocationCharacterListPatches.AddEntry(
                    roster, client.Location, LocationRosterSetup.CreateEntry(character), "7");
            }

            var entry = Assert.Single(client.Location.GetCharacterList());
            Assert.Equal("7", roster.GetEntryId(entry));
            var agent = Assert.Single(Mission.Current.Agents, candidate => candidate.Character == character);
            Assert.Same(entry.AgentOrigin, agent.Origin);
        });
    }

    [Theory]
    [InlineData(AgentState.Killed, LocationDespawnReason.Died, true)]
    [InlineData(AgentState.Killed, LocationDespawnReason.Died, false)]
    [InlineData(AgentState.Unconscious, LocationDespawnReason.Unconscious, true)]
    [InlineData(AgentState.Unconscious, LocationDespawnReason.Unconscious, false)]
    public void FightCasualty_FallsOnceBeforeDeregistration(AgentState state, LocationDespawnReason reason, bool fightFirst)
    {
        var (owner, receiver, _, id, spawn) = SpawnBoundNpc();
        var npc = GetAgentInfo(owner, id).Agent;
        var mirror = GetAgentState(GetAgentInfo(receiver, id).Agent);
        var removals = new List<(float Health, bool Killed)>();
        receiver.Instance.Call(() => receiver.Instance.Resolve<global::Missions.INetworkAgentRegistry>().AgentRemoved += info =>
        {
            if (info.AgentId == id) removals.Add((mirror.Health, mirror.WasKilled));
        });

        void SendDespawn()
        {
            owner.Instance.Call(() => owner.Controller.OnAgentRemoved(npc, null, state, default));
            owner.Tick(0f);
            DrainNetwork();
        }

        // A joining spectator gets the latest progress as Start, including fighters already down.
        var fight = new NetworkLocationFight(receiver.InstanceId, Guid.NewGuid(), owner.ControllerId,
            new[] { new LocationFighter(id, false, 0, 100, true, reason) }, LocationFightState.Start);
        var harmony = new Harmony($"{nameof(LocationNpcEntryIdTests)}.{Guid.NewGuid()}");
        var die = AccessTools.Method(typeof(Agent), nameof(Agent.Die));
        try
        {
            harmony.Patch(die, prefix: new HarmonyMethod(typeof(LocationNpcEntryIdTests), nameof(NativeDeath)));
            using var calls = new MethodCallRecorder(Priority.First, true, die,
                AccessTools.Method(typeof(Agent), nameof(Agent.FadeOut)));
            if (fightFirst) receiver.Instance.SimulateMessage(this, fight);
            else SendDespawn();
            Assert.Equal((0f, state == AgentState.Killed), Assert.Single(removals));

            if (fightFirst) SendDespawn();
            else receiver.Instance.SimulateMessage(this, fight);
            receiver.Instance.SimulateMessage(this, fight.WithState(LocationFightState.Won));
            receiver.Instance.SimulateMessage(this, spawn);
            receiver.Tick(0f);

            Assert.False(receiver.Controller.Fight.Busy);
            Assert.Equal(1, calls.Count);
            Assert.Single(removals);
            Assert.False(mirror.IsActive);
            Assert.Empty(receiver.Mesh.NetworkSentMessages.OfType<NetworkDespawnLocationAgents>());
            receiver.Instance.Call(() => Assert.False(receiver.Instance.Resolve<global::Missions.INetworkAgentRegistry>()
                .TryGetAgentInfo(id, out _)));
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    // Substitute only the engine call. A second mortality roll or a missing outcome leaves the puppet alive.
    private static bool NativeDeath(Agent __instance)
    {
        var state = AgentState.None;
        if (!ReplicatedDeathAgentStatePatch.Prefix(__instance, ref state) &&
            state is AgentState.Killed or AgentState.Unconscious)
            __instance.MakeDead(state == AgentState.Killed, default);
        return false;
    }

    [Fact]
    public void PassageRemoval_MovesTheBoundEntryAndFadesThePuppet()
    {
        var destinationId = CreateRegisteredObject<Location>();
        var (_, receiver, entry, id, _) = SpawnBoundNpc();
        var mirror = GetAgentState(GetAgentInfo(receiver, id).Agent);
        var health = mirror.Health;
        using var deaths = new MethodCallRecorder(AccessTools.Method(typeof(Agent), nameof(Agent.Die)));
        receiver.Instance.SimulateMessage(this, new NetworkDespawnLocationAgents(
            new[] { id }, new[] { (byte)LocationDespawnReason.Removed }, new[] { destinationId }));

        Assert.False(mirror.IsActive);
        Assert.Equal(health, mirror.Health);
        Assert.Equal(0, deaths.Count);
        Assert.DoesNotContain(entry, receiver.Location.GetCharacterList());
        Assert.Same(entry, Assert.Single(receiver.Instance.GetRegisteredObject<Location>(destinationId).GetCharacterList()));
    }

    private (SettlementClientFixture Owner, SettlementClientFixture Receiver, LocationCharacter Entry,
        Guid Id, NetworkSpawnLocationAgents Spawn) SpawnBoundNpc()
    {
        var (owner, receiver, _, entry, _) = EnterWithUnsentSpawnOfLastNpc();
        owner.Tick(0f);
        DrainNetwork();
        var spawn = Assert.Single(receiver.Instance.InternalMessages.GetMessages<NetworkSpawnLocationAgents>());
        Assert.True(new LocationAgentSpawnBatchCodec().TryDecode(spawn, out var records));
        return (owner, receiver, entry, Assert.Single(records).AgentId, spawn);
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

    // The host's mission runs the game's fade, with Coop's fade patch, for a server removal and records each entry
    // whose fade returned.
    private (SettlementClientFixture host, Location serverLocation, List<LocationCharacter> entries,
        List<LocationCharacter> faded) EnterMissionWithVanillaFade()
    {
        var (host, serverLocation, _) = EnterMissionWithSyncedNpcs(2, "A");
        List<LocationCharacter> entries = null!;
        var faded = new List<LocationCharacter>();
        host.Instance.Call(() =>
        {
            Campaign.Current.LocationEncounter = new TownEncounter(host.Settlement);
            var handler = host.Mission.LocationAgentHandler;
            // The fixture builds the handler without a mission, and vanilla's fade reads the mission's state.
            handler.Mission = host.Mission.Shell;
            // Stands in for vanilla CampaignMissionComponent, which fades the agent of an exiting entry.
            Mock.Get(host.Instance.CampaignMissionContext)
                .Setup(mission => mission.OnCharacterLocationChanged(It.IsAny<LocationCharacter>(), host.Location, null))
                .Callback<LocationCharacter, Location, Location>((entry, _, _) =>
                {
                    handler.FadeoutExitingLocationCharacter(entry);
                    // Added after the fade returns, so a fade throw that RunSafe absorbs still fails the test.
                    faded.Add(entry);
                });
            entries = host.Location.GetCharacterList().ToList();
        });
        return (host, serverLocation, entries, faded);
    }

    private static void AssertOnlyRemovedEntryFaded(SettlementClientFixture host, List<LocationCharacter> entries,
        List<LocationCharacter> faded, Agent survivor)
    {
        host.Instance.Call(() =>
        {
            Assert.Same(entries[1], Assert.Single(faded));
            Assert.Same(entries[0], Assert.Single(host.Location.GetCharacterList()));
            Assert.Null(host.Instance.Resolve<ILocationNpcRoster>().GetEntryId(entries[1]));
            Assert.True(survivor.IsActive());
        });
    }

    [Fact]
    public void ServerRemovalOfSameTemplateNpc_FadesOnlyThatNpcsAgent()
    {
        var (host, serverLocation, entries, faded) = EnterMissionWithVanillaFade();
        Agent survivor = null!;
        Agent removed = null!;
        host.Instance.Call(() =>
        {
            survivor = host.Mission.SpawnAgent(entries[0].GetAgentBuildData());
            removed = host.Mission.SpawnAgent(entries[1].GetAgentBuildData());
        });

        Server.Call(() => serverLocation.RemoveLocationCharacter(serverLocation.GetCharacterList().Last()));

        AssertOnlyRemovedEntryFaded(host, entries, faded, survivor);
        host.Instance.Call(() => Assert.False(removed.IsActive()));
    }

    [Fact]
    public void ServerRemovalOfUnspawnedSameTemplateNpc_KeepsTheSurvivorsAgent()
    {
        var (host, serverLocation, entries, faded) = EnterMissionWithVanillaFade();
        Agent survivor = null!;
        // The removed NPC has no agent, so vanilla's template match would fade the survivor's agent instead.
        host.Instance.Call(() => survivor = host.Mission.SpawnAgent(entries[0].GetAgentBuildData()));

        Server.Call(() => serverLocation.RemoveLocationCharacter(serverLocation.GetCharacterList().Last()));

        AssertOnlyRemovedEntryFaded(host, entries, faded, survivor);
    }

    [Fact]
    public void AddEntry_HeroNotifyThrows_HeroStaysListedUnsyncedUntilTheRetry()
    {
        var (instanceId, _) = CreateSettlement("A");
        var keepId = CreateRegisteredObject<Location>();
        var client = EnterLocation(Clients.First(), instanceId);
        var failure = new InvalidOperationException("spawn failed");
        client.Instance.Call(() =>
        {
            // An active town encounter lets AddEntry's ChangeLocation reach the mission notify.
            Campaign.Current.LocationEncounter = new TownEncounter(client.Settlement);
            Mock.Get(client.Instance.CampaignMissionContext)
                .SetupSequence(mission =>
                    mission.OnCharacterLocationChanged(It.IsAny<LocationCharacter>(), null, client.Location))
                .Throws(failure)
                .Pass();
            var keep = client.Instance.GetRegisteredObject<Location>(keepId);
            keep._ownerComplex = client.Location._ownerComplex;
            keep._ownerComplex._locations.Add("lordshall", keep);
            var heroCharacter = LocationRosterSetup.CreateClientHeroCharacter();
            var inKeep = LocationRosterSetup.CreateEntry(heroCharacter);
            keep._characterList = new List<LocationCharacter> { inKeep };
            var roster = client.Instance.Resolve<ILocationNpcRoster>();
            roster.Register(inKeep, null);

            using (new AllowedThread())
            {
                Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
                    LocationCharacterListPatches.AddEntry(
                        roster, client.Location, LocationRosterSetup.CreateEntry(heroCharacter), null)));
            }

            // Vanilla's hero add already took the hero out of the keep.
            Assert.Empty(keep.GetCharacterList());
            var stale = Assert.Single(client.Location.GetCharacterList());
            Assert.False(roster.IsSynced(stale));
            using (new AllowedThread())
            {
                LocationCharacterListPatches.AddEntry(
                    roster, client.Location, LocationRosterSetup.CreateEntry(heroCharacter), null);
            }
            var retried = Assert.Single(client.Location.GetCharacterList());
            Assert.NotSame(stale, retried);
            Assert.True(roster.IsSynced(retried));
        });
    }
}
