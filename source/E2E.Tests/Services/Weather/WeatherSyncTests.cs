using E2E.Tests.Util;
using GameInterface.Services.Weather.Messages;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.Library;
using Xunit.Abstractions;
using static TaleWorlds.CampaignSystem.ComponentInterfaces.MapWeatherModel;

namespace E2E.Tests.Services.Weather;

/// <summary>Exercises both weather patches through the same update vanilla runs for each node.</summary>
public class WeatherSyncTests : SyncTestBase
{
    public WeatherSyncTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void ServerWeatherReachesClientsAndClientsNeverReroll()
    {
        var position = new CampaignVec2(new Vec2(658.7773f, 277.16354f), isOnLand: true);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var scene = new Mock<IMapScene>();
                scene.Setup(s => s.GetTerrainSize()).Returns(new Vec2(848f, 848f));
                scene.Setup(s => s.GetSnowAmountAtPosition(It.IsAny<Vec2>())).Returns(255f);
                Campaign.Current._mapSceneWrapper = scene.Object;
                Campaign.Current.UniqueGameId = "weather";
                Campaign.Current.AddCampaignBehaviorManager(Mock.Of<ICampaignBehaviorManager>());
            });
        }

        // Danustica is in cell (24, 10) on the land map.
        int index = (10 * Server.GameInstance.Campaign.DefaultWeatherNodeDimension) + 24;
        var weather = WeatherEvent.Clear;
        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            var model = (DefaultMapWeatherModel)Campaign.Current.Models.MapWeatherModel;
            weather = model.UpdateWeatherForPosition(position, CampaignTime.Zero);
            Assert.True(weather is WeatherEvent.Snowy or WeatherEvent.Blizzard);
            Assert.Equal(weather, model._weatherDataCache[index]);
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
                model.UpdateWeatherForPosition(position, CampaignTime.Zero);
                Assert.Equal(WeatherEvent.Clear, model._weatherDataCache[index]);
            });
        }
    }
}
