using E2E.Tests.Environment;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.Services.Difficulties.Handlers;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Heroes;

/// <summary>
/// Hero.Age is frozen while the life/death cycle is off and counts from the birthday while it is on. The server's
/// birthAndDeath setting can switch it on a world that ran with it off, which must not add the frozen years at once (#4867).
/// </summary>
public class LifeDeathCycleToggleTests : IDisposable
{
    private readonly E2ETestEnvironment environment;

    public LifeDeathCycleToggleTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
    }

    public void Dispose() => environment.Dispose();

    [Fact]
    public void TurningBirthAndDeathOn_KeepsTheAgeHeroesHadWhileItWasOff()
    {
        var server = environment.Server;
        var heroId = environment.CreateRegisteredObject<Hero>();
        long serverBirthDay = 0;
        // Apply reads BannerlordConfig, whose static initializer asks the native layer for the system language
        var disabledMethods = new[] { AccessTools.Method(typeof(TaleWorlds.Engine.Utilities), nameof(TaleWorlds.Engine.Utilities.GetSystemLanguage)) };

        server.Call(() =>
        {
            var hero = server.GetRegisteredObject<Hero>(heroId);
            hero._heroState = Hero.CharacterStates.Active;
            hero.SetBirthDay(CampaignTime.YearsFromNow(-20));
            CampaignOptions.IsLifeDeathCycleDisabled = true;
            Campaign.Current.MapTimeTracker._numTicks += CampaignTime.Years(13).NumTicks;
            Assert.Equal(20f, hero.Age, 2);

            var config = new TestModConfig();
            config.Data.Difficulty = new DifficultyConfigData { BirthAndDeath = true };
            new CampaignDifficultyHandler(server.Resolve<Common.Messaging.IMessageBroker>(), config).Apply();

            Assert.False(CampaignOptions.IsLifeDeathCycleDisabled);
            Assert.Equal(20f, hero.Age, 2);
            serverBirthDay = hero._birthDay.NumTicks;
        }, disabledMethods);

        foreach (var client in environment.Clients)
        {
            client.Call(() => Assert.Equal(serverBirthDay, client.GetRegisteredObject<Hero>(heroId)._birthDay.NumTicks));
        }
    }

    private sealed class TestModConfig : IModConfig
    {
        public ModConfigData Data { get; } = new ModConfigData();
    }
}
