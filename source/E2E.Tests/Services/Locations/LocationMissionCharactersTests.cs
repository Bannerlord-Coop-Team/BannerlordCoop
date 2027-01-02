using GameInterface.Registry.Auto;
using GameInterface.Services.Locations;
using Missions;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

public class LocationMissionCharactersTests : SettlementTestEnvironment
{
    public LocationMissionCharactersTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void LeavingBeforeTheFirstTick_DoesNotSpawnTheOldGroupOnReentry()
    {
        var (instance, _) = CreateSettlement("A", "B");
        var template = this.CreateSyncedCharacter();
        EnterLocation(Clients.First(), instance);
        var guest = Clients.Last();
        var first = EnterLocation(guest, instance);
        guest.Call(() =>
        {
            var service = guest.Resolve<ILocationMissionCharacters>();
            using (service.Capture(new object(), () => true))
                first.Location.AddCharacter(LocationRosterSetup.CreateEntry(guest.GetRegisteredObject<CharacterObject>(template)));
            Assert.Single(service.Groups);
        });
        LeaveLocation(guest);

        var second = EnterLocation(guest, instance, enableNativePopulationBoundary: true);
        DrainNetwork();
        second.Tick(0f);
        var character = guest.GetRegisteredObject<CharacterObject>(template);
        Assert.DoesNotContain(second.Mission.Agents, a => GetAgentState(a).Character == character);
        Assert.Empty(second.Location.GetCharacterList());
    }

    [Fact]
    public void GuestQuestCharacters_AppearAsPuppetsOnTheHost_AndLeaveWhenTheQuestEnds()
    {
        var (instance, _) = CreateSettlement("A", "B");
        var locationId = instance.Split('|')[1];
        var template = this.CreateSyncedCharacter();
        this.AddCharacterToLocation(locationId, this.CreateSyncedCharacter());
        var serverLocation = Server.GetRegisteredObject<Location>(locationId);
        var serverEntry = Assert.Single(serverLocation.GetCharacterList());
        var host = EnterLocation(Clients.First(), instance);
        var hostEntry = Assert.Single(host.Location.GetCharacterList());
        var guest = Clients.Last();
        var owner = new object();
        bool ongoing = true;
        var service = guest.Resolve<ILocationMissionCharacters>();
        var visit = EnterLocation(guest, instance, enableNativePopulationBoundary: true, beforeMissionReady: _ =>
        {
            var location = guest.GetRegisteredObject<Location>(locationId);
            var character = guest.GetRegisteredObject<CharacterObject>(template);
            // A previous opening collected an entry but never reached this mission.
            using (service.Capture(owner, () => true))
                location.AddCharacter(LocationRosterSetup.CreateEntry(character));
            using (service.Capture(owner, () => ongoing))
            using (new TransientEquipmentSyncScope())
            {
                // Both use the same template. Their temporary outfits differ from each other.
                foreach (var type in new[] { Equipment.EquipmentType.Battle, Equipment.EquipmentType.Civilian })
                {
                    var entry = LocationRosterSetup.CreateEntry(character);
                    entry.AgentData.Equipment(new Equipment(type));
                    location.AddCharacter(entry);
                }
            }
        });

        DrainNetwork();
        visit.Tick(0f);
        DrainNetwork();
        guest.Call(() => Assert.True(service.Ready(owner)));
        var guestCharacter = guest.GetRegisteredObject<CharacterObject>(template);
        var hostCharacter = host.Instance.GetRegisteredObject<CharacterObject>(template);
        var originals = visit.Mission.Agents.Where(a => GetAgentState(a).Character == guestCharacter).ToArray();
        var puppets = host.Mission.Agents.Where(a => GetAgentState(a).Character == hostCharacter).ToArray();
        Assert.Equal(2, originals.Length);
        Assert.Equal(2, puppets.Length);
        Assert.Single(puppets, a => GetAgentState(a).SpawnEquipment.IsCivilian);
        Assert.Same(hostEntry, Assert.Single(host.Location.GetCharacterList()));
        Assert.Same(serverEntry, Assert.Single(serverLocation.GetCharacterList()));
        foreach (var original in originals)
        {
            var id = GetAgentInfo(visit, original).AgentId;
            var remote = GetAgentInfo(host, id);
            Assert.Contains(remote.Agent, puppets);
            Assert.Equal(visit.ControllerId, remote.OriginalOwner);
            Assert.Equal(visit.ControllerId, remote.CurrentAuthority);
            var state = GetAgentState(remote.Agent);
            Assert.Equal(AgentControllerType.None, state.Controller);
            Assert.Same(Team.Invalid, state.Team);
            Assert.NotSame(GetAgentState(original).SpawnEquipment, state.SpawnEquipment);
            Assert.Equal(GetAgentState(original).SpawnEquipment._equipmentType, state.SpawnEquipment._equipmentType);
        }

        ongoing = false;
        visit.Tick(0f);
        DrainNetwork();

        Assert.Single(visit.Location.GetCharacterList());
        Assert.Same(hostEntry, Assert.Single(host.Location.GetCharacterList()));
        Assert.Same(serverEntry, Assert.Single(serverLocation.GetCharacterList()));
        Assert.All(originals, agent => Assert.False(GetAgentState(agent).IsActive));
        Assert.All(puppets, agent =>
        {
            Assert.False(GetAgentState(agent).IsActive);
            Assert.False(host.Instance.Resolve<INetworkAgentRegistry>().TryGetAgentInfo(agent, out _));
        });
    }
}
