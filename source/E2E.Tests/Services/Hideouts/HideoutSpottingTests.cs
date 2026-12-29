using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Hideouts;

/// <summary>Covers when the server reveals a hidden hideout and who is credited as its spotter.</summary>
public class HideoutSpottingTests : MapEventTestBase
{
    public HideoutSpottingTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void HourlyTickSettlement_InactivePlayerPartyDoesNotSpotHideout()
    {
        var (_, playerPartyId) = CreatePlayerHeroParty("inactive-hideout-spotter");

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            playerParty.IsActive = false;
            playerParty.Position = new CampaignVec2(Vec2.Zero, true);

            var (settlement, _) = CreateInfestedHideout("E2EInactiveSpotterBandit");

            var behavior = new HideoutCampaignBehavior();
            behavior.HourlyTickSettlement(settlement);
            Assert.False(settlement.IsVisible);

            playerParty.IsActive = true;
            behavior.HourlyTickSettlement(settlement);
            Assert.True(settlement.IsVisible);
        });
    }

    [Fact]
    public void BanditEntersHideout_RevealsAndCreditsPlayerPartyOnlyWithinSeeingRange()
    {
        var (_, playerPartyId) = CreatePlayerHeroParty("bandit-entry-spotter");
        string settlementId = null!;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            playerParty.IsActive = true;
            var seeingRange = playerParty.SeeingRange;
            Assert.True(seeingRange > 0f);

            var (settlement, banditParty) = CreateInfestedHideout("E2EBanditEntrySpotter");
            Assert.True(Server.ObjectManager.TryGetId(settlement, out settlementId));

            PartyBase? spottedBy = null;
            CampaignEvents.OnHideoutSpottedEvent.AddNonSerializedListener(this, (party, _) => spottedBy = party);
            var gameStarted = Campaign.Current.GameStarted;
            Campaign.Current.GameStarted = true;
            try
            {
                var behavior = new BanditSpawnCampaignBehavior();

                // The server reads every active party as visible, so a player out of range must not reveal it.
                playerParty.Position = new CampaignVec2(new Vec2(seeingRange * 1.5f, 0f), true);
                behavior.OnSettlementEntered(banditParty, settlement, null);
                Assert.False(settlement.IsVisible);
                Assert.Null(spottedBy);

                playerParty.Position = new CampaignVec2(new Vec2(seeingRange * 0.5f, 0f), true);
                behavior.OnSettlementEntered(banditParty, settlement, null);
                Assert.True(settlement.IsVisible);
                Assert.Same(playerParty.Party, spottedBy);
            }
            finally
            {
                Campaign.Current.GameStarted = gameStarted;
                CampaignEvents.OnHideoutSpottedEvent.ClearListeners(this);
            }
        });

        // The reveal must reach clients through the AutoSynced setter, which is why the transpiler is queued late.
        foreach (var client in Clients)
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var clientSettlement));
                Assert.True(clientSettlement.IsVisible);
            });
    }

    /// <summary>
    /// Creates a hidden hideout at the origin with enough bandit parties inside to infest it, and returns the
    /// settlement and the last bandit party created inside it.
    /// </summary>
    private static (Settlement settlement, MobileParty bandit) CreateInfestedHideout(string banditNamePrefix)
    {
        var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
        settlement._position = new CampaignVec2(Vec2.Zero, true);
        var hideout = GameObjectCreator.CreateInitializedObject<Hideout>();
        settlement.SetSettlementComponent(hideout);
        // A new hideout starts hidden, as Hideout.OnInit leaves an authored one (the spotted state
        // is on the settlement, which is constructed visible).
        hideout.OnInit();

        var requiredBanditParties = System.Math.Max(
            1,
            Campaign.Current.Models.BanditDensityModel.NumberOfMinimumBanditPartiesInAHideoutToInfestIt);
        MobileParty bandit = null!;
        for (var i = 0; i < requiredBanditParties; i++)
        {
            var banditClan = GameObjectCreator.CreateInitializedObject<Clan>();
            banditClan.Culture = GameObjectCreator.CreateInitializedObject<CultureObject>();
            bandit = BanditPartyComponent.CreateBanditParty(
                $"{banditNamePrefix}{i}",
                banditClan,
                hideout,
                isBossParty: false,
                pt: null,
                new CampaignVec2(Vec2.Zero, true));
            bandit.CurrentSettlement = settlement;
        }

        Assert.True(hideout.IsInfested);
        return (settlement, bandit);
    }
}
