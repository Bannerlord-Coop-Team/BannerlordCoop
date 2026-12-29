using Common.Network;
using GameInterface.Services.Weather.Messages;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.Library;
using static TaleWorlds.CampaignSystem.ComponentInterfaces.MapWeatherModel;

namespace GameInterface.Services.Weather;

/// <summary>Reads the campaign weather cache, broadcasts changes and applies them to map visuals and party speed.</summary>
public interface IWeatherGrid : IGameAbstraction
{
    byte[] Capture();
    int GetCellIndex(Vec2 position);
    void Apply(NetworkWeatherUpdate update);
    void SetCell(int index, WeatherEvent weather);
    void BroadcastCell(int index, WeatherEvent weather);
}

/// <inheritdoc cref="IWeatherGrid"/>
internal sealed class WeatherGrid : IWeatherGrid
{
    private readonly INetwork network;

    public WeatherGrid(INetwork network)
    {
        this.network = network;
    }

    // War Sails wraps the default model and delegates cache updates to it.
    private DefaultMapWeatherModel Model
    {
        get
        {
            var active = Campaign.Current.Models.MapWeatherModel;
            for (var model = active; model != null; model = model.BaseModel)
            {
                if (model is DefaultMapWeatherModel weather) return weather;
            }

            throw new InvalidOperationException(
                $"Weather model {active?.GetType().FullName ?? "null"} has no DefaultMapWeatherModel cache.");
        }
    }

    public int GetCellIndex(Vec2 position)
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

            // Vanilla party speed checks this cell itself, so only the map node needs marking dirty.
            cache[index] = weather;
            // The cache is [y, x], but MapWeatherCampaignBehavior stores nodes as [x, y].
            int x = index % dimension;
            int y = index / dimension;
            int nodeIndex = (x * dimension) + y;
            nodes?[nodeIndex]?.SetVisualDirty();
        }
    }

    public void SetCell(int index, WeatherEvent weather)
    {
        var cache = Model._weatherDataCache;
        if (cache[index] == weather) return;

        cache[index] = weather;
        BroadcastCell(index, weather);
    }

    public void BroadcastCell(int index, WeatherEvent weather)
    {
        network.SendAll(new NetworkWeatherUpdate(index, new[] { (byte)weather }));
    }
}
