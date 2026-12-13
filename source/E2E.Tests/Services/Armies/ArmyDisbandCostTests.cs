using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Actions.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Armies;

/// <summary>A player's disband request is applied on the server, which has no player clan of its own.</summary>
public class ArmyDisbandCostTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private EnvironmentInstance Server => environment.Server;
    private EnvironmentInstance Member => environment.Clients.First();

    public ArmyDisbandCostTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
    }

    public void Dispose() => environment.Dispose();

    [Fact]
    public void DisbandRequest_DisbandsTheArmyAndChargesTheDisbandingClan()
    {
        var (dispersals, armyId, memberPartyId, influenceBefore) = Setup();

        Server.SimulateMessage(Member.NetPeer, new NetworkDisbandArmyApplyInternal(armyId, memberPartyId));
        Server.PumpGameThread();

        Server.Call(() =>
        {
            var member = Server.GetRegisteredObject<MobileParty>(memberPartyId);
            Assert.False(Server.ObjectManager.TryGetObject<Army>(armyId, out _));
            Assert.Null(member.Army);
            Assert.True(member.LeaderHero.Clan.Influence < influenceBefore);

            // A menu on the server zeroes the campaign dt before TickPartialHourlyAi, so lord and bandit AI stop thinking
            Assert.Null(Campaign.Current.GameMenuManager.NextGameMenuId);
            Assert.False(Assert.Single(dispersals));
        });
        foreach (var client in environment.Clients)
        {
            client.Call(() =>
            {
                var member = client.GetRegisteredObject<MobileParty>(memberPartyId);
                Assert.False(client.ObjectManager.TryGetObject<Army>(armyId, out _));
                Assert.Null(member.Army);
                Assert.True(member.LeaderHero.Clan.Influence < influenceBefore);
            });
        }
    }

    [Fact]
    public void AbandonRequest_PartyLeavesTheArmyAndChargesTheAbandoningClan() // This test does not cause army disbanding
    {
        var (dispersals, armyId, memberPartyId, influenceBefore) = Setup();
        SetMainParty(Member, memberPartyId);
        Member.Call(Invoke_wait_menu_army_abandon_on_consequence);
        var cost = Campaign.Current.Models.DiplomacyModel.GetInfluenceCostOfAbandoningArmy();
        var expected = influenceBefore - cost;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(memberPartyId, out var party));
            Assert.True(Server.ObjectManager.TryGetObject<Army>(armyId, out _));
            Assert.Equal(expected, party.LeaderHero.Clan.Influence);

        });

        foreach (var instance in environment.Clients)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(memberPartyId, out var party));
                Assert.True(instance.ObjectManager.TryGetObject<Army>(armyId, out var army));
                Assert.Null(party.Army);
                Assert.Null(party.AttachedTo);
                Assert.DoesNotContain(party, army._parties);

                Assert.Equal(expected, party.LeaderHero.Clan.Influence);
            });
        }
    }

    internal (List<bool> dispersals, string armyId, string memberPartyId, float influenceBefore) Setup()
    {
        var dispersals = new List<bool>();
        var armyId = environment.CreateRegisteredObject<Army>();
        var memberPartyId = environment.CreateRegisteredObject<MobileParty>();
        float influenceBefore = 0;
        Server.Call(() =>
        {
            Assert.Null(Clan.PlayerClan);
            var army = Server.GetRegisteredObject<Army>(armyId);
            var member = Server.GetRegisteredObject<MobileParty>(memberPartyId);
            member.Army = army;
            member.AttachedTo = army.LeaderParty;
            var memberHero = member.LeaderHero;
            if (memberHero.Clan == null) memberHero.Clan = GameObjectCreator.CreateInitializedObject<Clan>();
            memberHero.Clan.Influence = 100f;
            influenceBefore = memberHero.Clan.Influence;

            Assert.True(Server.ObjectManager.TryGetId(memberHero, out var heroId));
            var playerManager = Server.Resolve<IPlayerManager>();
            Assert.True(playerManager.AddPlayer(new Player("Member", heroId, memberPartyId, null, null)));
            playerManager.BindRegisteredPeer("Member", Member.NetPeer);

            // The dedicated server runs vanilla's army wait behavior, which opens a menu for its own player's army
            ObjectHelper.SkipConstructor<PlayerArmyWaitBehavior>().RegisterEvents();
            CampaignEvents.ArmyDispersed.AddNonSerializedListener(this, (_, _, isPlayersArmy) => dispersals.Add(isPlayersArmy));
        });
        return (dispersals, armyId, memberPartyId, influenceBefore);
    }

    private static void Invoke_wait_menu_army_abandon_on_consequence()
    {
        var method = AccessTools.Method(
            typeof(PlayerArmyWaitBehavior),
            nameof(PlayerArmyWaitBehavior.wait_menu_army_abandon_on_consequence));
        Assert.NotNull(method);

        var behavior = ObjectHelper.SkipConstructor<PlayerArmyWaitBehavior>();
        method.Invoke(behavior, new object[] { null });
    }

    internal static void SetMainParty(EnvironmentInstance instance, string partyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Campaign.Current.MainParty = party;
            Assert.Same(party, MobileParty.MainParty);
        });
    }
}
