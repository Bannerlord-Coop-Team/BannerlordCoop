using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Weather.Messages;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;
using static TaleWorlds.CampaignSystem.ComponentInterfaces.MapWeatherModel;

namespace E2E.Tests.Services.Weather;

/// <summary>Exercises both weather patches through the same update vanilla runs for each node.</summary>
public class WeatherSyncTests : SyncTestBase
{
    // Danustica is in cell (24, 10) on the land map.
    private readonly int index;
    private static CampaignVec2 Position => new(new Vec2(658.7773f, 277.16354f), isOnLand: true);

    public WeatherSyncTests(ITestOutputHelper output) : base(output)
    {
        index = (10 * Server.GameInstance.Campaign.DefaultWeatherNodeDimension) + 24;
        foreach (var instance in Clients.Prepend(Server))
            UseFullSnow(instance);
    }

    [Fact]
    public void ServerWeatherReachesClientsAndClientsNeverReroll()
    {
        var weather = WeatherEvent.Clear;
        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            var model = (DefaultMapWeatherModel)Campaign.Current.Models.MapWeatherModel;
            weather = model.UpdateWeatherForPosition(Position, CampaignTime.Zero);
            Assert.True(weather is WeatherEvent.Snowy or WeatherEvent.Blizzard);
            Assert.Equal(weather, model._weatherDataCache[index]);

            // The cell is unchanged, so this must not send again.
            model.UpdateWeatherForPosition(Position, CampaignTime.Zero);
        });

        var change = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkWeatherUpdate>());
        Assert.Equal((byte)weather, Assert.Single(change.Events));
        Assert.Equal(index, change.StartIndex);
        foreach (var client in Clients)
        {
            client.PumpGameThread();
            client.Call(() =>
            {
                // The bootstrap randomizes GetWeatherEventInPosition, so inspect the cache directly.
                var model = (DefaultMapWeatherModel)Campaign.Current.Models.MapWeatherModel;
                Assert.Equal(weather, model._weatherDataCache[index]);

                // Full snow would always replace Clear if the client ran vanilla's update.
                model._weatherDataCache[index] = WeatherEvent.Clear;
                model.UpdateWeatherForPosition(Position, CampaignTime.Zero);
                Assert.Equal(WeatherEvent.Clear, model._weatherDataCache[index]);
            });
        }
    }

    [Fact]
    public void OpeningABattleKeepsTheWeatherAlreadyOnTheMap()
    {
        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            // Vanilla reads the main party's settlement for the atmosphere name.
            Campaign.Current.MainParty = ObjectHelper.SkipConstructor<MobileParty>();
            var model = (DefaultMapWeatherModel)Campaign.Current.Models.MapWeatherModel;

            // Full snow would replace Clear if the battle rerolled the cell.
            model.GetAtmosphereModel(Position);
            Assert.Equal(WeatherEvent.Clear, model._weatherDataCache[index]);
        });

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkWeatherUpdate>());
    }

    private static void UseFullSnow(EnvironmentInstance instance)
    {
        instance.Call(() =>
        {
            var scene = new Mock<IMapScene>();
            scene.Setup(s => s.GetTerrainSize()).Returns(new Vec2(848f, 848f));
            scene.Setup(s => s.GetSnowAmountAtPosition(It.IsAny<Vec2>())).Returns(255f);
            scene.Setup(s => s.GetAtmosphereStates()).Returns(new List<AtmosphereState>());
            Campaign.Current._mapSceneWrapper = scene.Object;
            Campaign.Current.UniqueGameId = "weather";
            Campaign.Current.AddCampaignBehaviorManager(Mock.Of<ICampaignBehaviorManager>());
        });
    }
}
