using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using GameInterface.CoopSessionData;
using GameInterface.Services.Heroes.Data;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Heroes;

/// <summary>A practice battle of one of the spouses doesn't cancel a player's open marriage offer; an ordinary battle does.</summary>
public class MarriageOfferPracticeBattleTests : MapEventTestBase
{
    public MarriageOfferPracticeBattleTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void OpenMarriageOffer_StaysThroughAPracticeBattle_WhileAnOrdinaryBattleCancelsIt()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);
        var playerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var otherSpouseId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            var marriages = ObjectHelper.SkipConstructor<MarriageOfferCampaignBehavior>();

            // One spouse of the offer is in the battle, from the player's clan or from the other one, as a battle starts.
            bool KeepsOffer(bool playerClanSpouseFights, MapEventContext battle, MapEventContext startingBattle)
            {
                var offer = OpenMarriageOffer(playerHeroId, playerClanSpouseFights, LeaderId(battle), otherSpouseId);

                var started = Server.GetRegisteredObject<MapEvent>(startingBattle.MapEventId);
                marriages.OnMapEventStarted(started, started.AttackerSide.LeaderParty, started.DefenderSide.LeaderParty);
                return offer.CurrentOfferedPlayerClanHeroId != null;
            }

            foreach (var playerClanSpouseFights in new[] { true, false })
            {
                Assert.True(KeepsOffer(playerClanSpouseFights, practice, startingBattle: practice));
                Assert.True(KeepsOffer(playerClanSpouseFights, practice, startingBattle: ordinary));
                Assert.False(KeepsOffer(playerClanSpouseFights, ordinary, startingBattle: ordinary));
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpenMarriageOffer_DuringAPracticeBattle_IsCancelledByAWarOnlyForAnotherReason(bool playerClanSpouseFights)
    {
        var ordinary = CreateServerMapEvent();
        var otherOrdinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);
        var playerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var otherSpouseId = TestEnvironment.CreateRegisteredObject<Hero>();
        var unrelatedClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            var marriages = ObjectHelper.SkipConstructor<MarriageOfferCampaignBehavior>();
            var playerClan = Server.GetRegisteredObject<Hero>(playerHeroId).Clan;
            var unrelatedClan = Server.GetRegisteredObject<Clan>(unrelatedClanId);

            // The fighter is in the battle as the player's clan goes to war, with the clan of the other clan's spouse or a third one.
            bool KeepsOffer(MapEventContext battle, string spouseId, bool withOtherSpousesClan)
            {
                var offer = OpenMarriageOffer(playerHeroId, playerClanSpouseFights, LeaderId(battle), spouseId);
                var otherSpousesClan = Server.GetRegisteredObject<Hero>(offer.CurrentOfferedOtherClanHeroId).Clan;
                Assert.NotSame(playerClan, otherSpousesClan);
                Assert.False(playerClan.IsAtWarWith(otherSpousesClan));
                var enemy = withOtherSpousesClan ? otherSpousesClan : unrelatedClan;
                FactionManager.DeclareWar(playerClan, enemy);

                marriages.OnWarDeclared(playerClan, enemy, DeclareWarAction.DeclareWarDetail.Default);
                return offer.CurrentOfferedPlayerClanHeroId != null;
            }

            Assert.False(KeepsOffer(ordinary, otherSpouseId, withOtherSpousesClan: false));
            Assert.True(KeepsOffer(practice, otherSpouseId, withOtherSpousesClan: false));
            Assert.False(KeepsOffer(practice, LeaderId(otherOrdinary), withOtherSpousesClan: false));
            Assert.False(KeepsOffer(practice, otherSpouseId, withOtherSpousesClan: true));
        });
    }

    private string LeaderId(MapEventContext battle)
    {
        Assert.True(Server.ObjectManager.TryGetId(
            Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId).LeaderHero, out string leaderId));
        return leaderId;
    }

    /// <summary>
    /// Opens an offer with one spouse in the battle, from the player's clan or from the other one. The player's side
    /// shares the player's clan, as in a real offer.
    /// </summary>
    private MarriageOfferData OpenMarriageOffer(string playerHeroId, bool playerClanSpouseFights, string fighterId, string otherSpouseId)
    {
        var offer = playerClanSpouseFights
            ? new MarriageOfferData(fighterId, otherSpouseId, 0)
            : new MarriageOfferData(otherSpouseId, fighterId, 0);
        Server.GetRegisteredObject<Hero>(offer.CurrentOfferedPlayerClanHeroId).Clan = Server.GetRegisteredObject<Hero>(playerHeroId).Clan;
        Server.Resolve<ICoopSessionProvider>().CoopSession.AgingPlayerData.PlayerMarriageOffers[playerHeroId] = offer;
        return offer;
    }
}
