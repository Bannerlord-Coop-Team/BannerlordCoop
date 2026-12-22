using E2E.Tests.Environment;
using GameInterface.Services.MapEvents;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

public class BattleRewardLoadRepairerTests : IDisposable
{
    private readonly E2ETestEnvironment environment;

    public BattleRewardLoadRepairerTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
    }

    public void Dispose() => environment.Dispose();

    [Fact]
    public void RepairLoadedRewards_NaNMoraleAndInfluence_ResetsThemAndTheCachedStrength()
    {
        var brokenPartyId = environment.CreateRegisteredObject<MobileParty>();
        var healthyPartyId = environment.CreateRegisteredObject<MobileParty>();
        var brokenClanId = environment.CreateRegisteredObject<Clan>();
        var healthyClanId = environment.CreateRegisteredObject<Clan>();

        environment.Server.Call(() =>
        {
            var brokenParty = environment.Server.GetRegisteredObject<MobileParty>(brokenPartyId);
            var healthyParty = environment.Server.GetRegisteredObject<MobileParty>(healthyPartyId);
            var brokenClan = environment.Server.GetRegisteredObject<Clan>(brokenClanId);
            var healthyClan = environment.Server.GetRegisteredObject<Clan>(healthyClanId);
            Assert.Contains(brokenParty, Campaign.Current.CampaignObjectManager.MobileParties);
            // A loaded save lists every clan in the campaign, test clans are only registered
            Campaign.Current.CampaignObjectManager.AddClan(brokenClan);
            Campaign.Current.CampaignObjectManager.AddClan(healthyClan);

            brokenParty._moraleDueToEvents = float.NaN;
            brokenClan._influence = float.NaN;
            healthyParty._moraleDueToEvents = 10f;
            healthyClan._influence = 50f;

            // A load marks the caches stale, and the first read caches the strength from the NaN morale
            brokenParty.Party.InitCache();
            Assert.True(float.IsNaN(brokenParty.Party.EstimatedStrength));

            Assert.Equal(2, environment.Server.Resolve<IBattleRewardLoadRepairer>().RepairLoadedRewards());

            Assert.Equal(0f, brokenParty._moraleDueToEvents);
            Assert.Equal(0f, brokenClan._influence);
            Assert.False(float.IsNaN(brokenParty.Party.EstimatedStrength));
            Assert.Equal(10f, healthyParty._moraleDueToEvents);
            Assert.Equal(50f, healthyClan._influence);
        });
    }
}
