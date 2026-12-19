using Autofac;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Configuration;
using GameInterface.Services.Heroes;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Heroes;

/// <summary>
/// Drives <see cref="IOfflineAging"/> on the server and checks the birthdays every client receives.
/// </summary>
public class OfflineAgingTests : IDisposable
{
    private const string OfflineControllerId = "OfflineAgingAway";
    private const string OnlineControllerId = "OfflineAgingHere";
    private static readonly CampaignTime StartBirthDay = CampaignTime.Years(1060);

    private readonly bool wasLifeDeathCycleDisabled = CampaignOptions.IsLifeDeathCycleDisabled;
    private E2ETestEnvironment TestEnvironment { get; }
    private EnvironmentInstance Server => TestEnvironment.Server;
    private IEnumerable<EnvironmentInstance> Clients => TestEnvironment.Clients;

    private readonly string offlineHeroId;
    private readonly string onlineHeroId;

    public OfflineAgingTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output,
            configureDependencies: builder => builder.RegisterInstance(SelfScopeConfig()).As<IModConfig>());
        CampaignOptions.IsLifeDeathCycleDisabled = false;

        offlineHeroId = CreatePlayerHero(OfflineControllerId);
        onlineHeroId = CreatePlayerHero(OnlineControllerId);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), OnlineControllerId);
    }

    public void Dispose()
    {
        CampaignOptions.IsLifeDeathCycleDisabled = wasLifeDeathCycleDisabled;
        TestEnvironment.Dispose();
    }

    [Fact]
    public void ADayOffline_MovesTheOfflineHerosBirthDayOnEveryClient()
    {
        RunHours(24);

        AssertBirthDay(offlineHeroId, StartBirthDay + CampaignTime.Days(1));
        AssertBirthDay(onlineHeroId, StartBirthDay);
    }

    [Fact]
    public void PlayerBackMidDay_GetsTheOwedHoursAtOnce()
    {
        RunHours(5);
        AssertBirthDay(offlineHeroId, StartBirthDay);

        TestEnvironment.ConnectRegisteredPlayer(Clients.Skip(1).First(), OfflineControllerId);
        RunHours(1);

        AssertBirthDay(offlineHeroId, StartBirthDay + CampaignTime.Hours(5));
    }

    private static IModConfig SelfScopeConfig()
    {
        var config = new Mock<IModConfig>();
        config.SetupGet(c => c.Data).Returns(new ModConfigData
        {
            ModOptions = new ModOptionsData { OfflineAging = OfflineAgingScope.Self },
        });
        return config.Object;
    }

    private void RunHours(int hours)
    {
        Server.Call(() =>
        {
            var offlineAging = Server.Resolve<IOfflineAging>();
            for (int hour = 0; hour < hours; hour++) offlineAging.OnHourlyTick();
        });
    }

    private void AssertBirthDay(string heroId, CampaignTime expected)
    {
        foreach (var instance in Clients.Append(Server))
        {
            Assert.True(instance.ObjectManager.TryGetObject(heroId, out Hero hero));
            Assert.Equal(expected.NumTicks, hero.BirthDay.NumTicks);
        }
    }

    private string CreatePlayerHero(string controllerId)
    {
        var clanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var characterId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject(heroId, out Hero hero));
                using (new AllowedThread())
                {
                    hero._birthDay = StartBirthDay;
                }

                Assert.True(instance.Resolve<IPlayerManager>().AddPlayer(
                    new Player(controllerId, heroId, partyId, clanId, characterId)));
            });
        }

        return heroId;
    }
}
