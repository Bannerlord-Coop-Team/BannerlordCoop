using Common;
using Coop.Api.Messaging;
using GameInterface.Services.Weather.Messages;

namespace GameInterface.Services.Weather.Handlers;

/// <summary>Apply snapshots and changes on the same game-thread queue as the join barriers.</summary>
internal sealed class WeatherHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly IWeatherGrid weatherGrid;

    public WeatherHandler(IMessageBroker messageBroker, IWeatherGrid weatherGrid)
    {
        this.messageBroker = messageBroker;
        this.weatherGrid = weatherGrid;
        if (ModInformation.IsClient)
            messageBroker.Subscribe<NetworkWeatherUpdate>(Handle);
    }

    public void Dispose() => messageBroker.Unsubscribe<NetworkWeatherUpdate>(Handle);

    private void Handle(MessagePayload<NetworkWeatherUpdate> payload)
    {
        GameThread.RunSafe(() => weatherGrid.Apply(payload.What));
    }
}
