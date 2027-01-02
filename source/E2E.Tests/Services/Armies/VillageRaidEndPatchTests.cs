using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;
using static E2E.Tests.Services.Armies.ArmyTestHelpers;

namespace E2E.Tests.Services.Armies;

public class VillageRaidEndPatchTests : MapEventTestBase
{
    private IEnumerable<EnvironmentInstance> AllEnvironmentInstances => Clients.Append(Server);

    public VillageRaidEndPatchTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void PlayerLeavesArmyWhileRaiding()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetMainParty(client, partyId);
        var (armyId, _) = SetupArmyWithMember(TestEnvironment);
        PutPartyInArmy(TestEnvironment, partyId, armyId);
        ClearMessages(TestEnvironment);

        client.Call(() => InvokeMethod(
            typeof(VillageHostileActionCampaignBehavior),
            nameof(VillageHostileActionCampaignBehavior.wait_menu_end_raiding_at_army_by_leaving_on_consequence)));

        foreach (var instance in AllEnvironmentInstances)
            AssertOutOfArmy(instance, partyId, armyId);
    }

    [Fact]
    public void PlayerAbandonsArmyWhileRaiding()
    {
        var client = Clients.First();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var (armyId, _) = SetupArmyWithMember(TestEnvironment);
        PutPartyInArmy(TestEnvironment, partyId, armyId);
        SetMainParty(client, partyId);
        RegisterPlayer(client, "leaderhero", partyId);
        float influenceBefore = 0;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            influenceBefore = party.LeaderHero.Clan.Influence;
        });
        ClearMessages(TestEnvironment);

        client.Call(() => InvokeMethod(
            typeof(VillageHostileActionCampaignBehavior),
            nameof(VillageHostileActionCampaignBehavior.wait_menu_end_raiding_at_army_by_abandoning_on_consequence)));

        foreach (var instance in AllEnvironmentInstances)
        {
            AssertOutOfArmy(instance, partyId, armyId);
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                Assert.Equal(
                    influenceBefore - Campaign.Current.Models.DiplomacyModel.GetInfluenceCostOfAbandoningArmy(),
                    party.LeaderHero.Clan.Influence);
            });
        }
    }

    private void RegisterPlayer(EnvironmentInstance client, string controllerId, string mobilePartyId)
    {
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            var player = new Player(controllerId, null, mobilePartyId, null, null);
            Assert.True(playerManager.AddPlayer(player));
            playerManager.TrySetPeer(player, client.NetPeer);
        });
    }
}