using Common.Network;
using Coop.Api.Messaging;
using Coop.Core.Server.Connections.Messages;
using GameInterface.Services.Weather;
using GameInterface.Services.Weather.Messages;

namespace Coop.Core.Server.Services.Weather.Handlers;

/// <summary>Put the current grid after pending changes and before the joining peer's replay barrier.</summary>
internal sealed class WeatherSnapshotHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IWeatherGrid weatherGrid;

    public WeatherSnapshotHandler(IMessageBroker messageBroker, INetwork network, IWeatherGrid weatherGrid)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.weatherGrid = weatherGrid;
        messageBroker.Subscribe<PlayerCampaignEntered>(Handle);
    }

    public void Dispose() => messageBroker.Unsubscribe<PlayerCampaignEntered>(Handle);

    private void Handle(MessagePayload<PlayerCampaignEntered> payload)
    {
        // LoadingState publishes on the game thread before it drains the peer's queue.
        network.Send(payload.What.playerId, new NetworkWeatherUpdate(0, weatherGrid.Capture()));
    }
}
