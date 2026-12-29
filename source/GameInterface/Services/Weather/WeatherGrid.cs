using Common.Network;
using GameInterface.Services.Weather.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.Library;
using static TaleWorlds.CampaignSystem.ComponentInterfaces.MapWeatherModel;

namespace GameInterface.Services.Weather;

/// <summary>Reads and applies the campaign cache used by map visuals and party speed on the game thread.</summary>
public interface IWeatherGrid : IGameAbstraction
{
    byte[] Capture();
    int Index(Vec2 position);
    void Apply(NetworkWeatherUpdate update);
    void Set(int index, WeatherEvent weather);
    void Changed(int index, WeatherEvent weather);
    void BeginLaunch();
    void EndLaunch(bool succeeded);
}

/// <inheritdoc cref="IWeatherGrid"/>
internal sealed class WeatherGrid : IWeatherGrid
{
    private readonly INetwork network;
    private bool launching;
    private bool changedDuringLaunch;

    public WeatherGrid(INetwork network)
    {
        this.network = network;
    }

    // War Sails wraps the default model and delegates cache updates to it.
    private DefaultMapWeatherModel Model
    {
        get
        {
            var model = Campaign.Current.Models.MapWeatherModel;
            return model as DefaultMapWeatherModel ?? model.BaseModel as DefaultMapWeatherModel;
        }
    }

    public int Index(Vec2 position)
    {
        Model.GetNodePositionForWeather(position, out int x, out int y);
        return (y * Campaign.Current.DefaultWeatherNodeDimension) + x;
    }

    public byte[] Capture()
    {
        var cache = Model._weatherDataCache;
        var events = new byte[cache.Length];
        for (int i = 0; i < cache.Length; i++)
            events[i] = (byte)cache[i];
        return events;
    }

    public void Apply(NetworkWeatherUpdate update)
    {
        var campaign = Campaign.Current;
        var cache = Model._weatherDataCache;
        int dimension = campaign.DefaultWeatherNodeDimension;
        var nodes = campaign.GetCampaignBehavior<MapWeatherCampaignBehavior>()?.AllWeatherNodes;
        for (int i = 0; i < update.Events.Length; i++)
        {
            int index = update.StartIndex + i;
            var weather = (WeatherEvent)update.Events[i];
            if (cache[index] == weather) continue;

            cache[index] = weather;
            // The cache is [y, x], but MapWeatherCampaignBehavior stores nodes as [x, y].
            int node = ((index % dimension) * dimension) + (index / dimension);
            nodes?[node]?.SetVisualDirty();
        }
    }

    public void Set(int index, WeatherEvent weather)
    {
        if (Model._weatherDataCache[index] == weather) return;

        Model._weatherDataCache[index] = weather;
        Changed(index, weather);
    }

    public void Changed(int index, WeatherEvent weather)
    {
        if (launching)
        {
            changedDuringLaunch = true;
            return;
        }

        network.SendAll(new NetworkWeatherUpdate(index, new[] { (byte)weather }));
    }

    public void BeginLaunch()
    {
        launching = true;
        changedDuringLaunch = false;
    }

    public void EndLaunch(bool succeeded)
    {
        launching = false;
        if (succeeded && changedDuringLaunch)
            network.SendAll(new NetworkWeatherUpdate(0, Capture()));
    }
}
