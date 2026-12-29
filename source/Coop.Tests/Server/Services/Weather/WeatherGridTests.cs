using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Tests.Utils;
using Common.Util;
using Coop.Api.Messaging;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.Weather.Handlers;
using Coop.Tests.Mocks;
using Coop.Tests.Server.Services.MobileParties;
using GameInterface.Services.Weather;
using GameInterface.Services.Weather.Messages;
using Moq;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Library;
using Xunit;
using static TaleWorlds.CampaignSystem.ComponentInterfaces.MapWeatherModel;

namespace Coop.Tests.Server.Services.Weather;

/// <summary>Replay a join across a weather change and check the cache vanilla party speed actually reads.</summary>
[Collection(nameof(CampaignCurrentCollection))]
public class WeatherGridTests : IDisposable
{
    private const int Dimension = 32;
    private readonly Campaign previous = Campaign.Current;
    private readonly DefaultMapWeatherModel model = ObjectHelper.SkipConstructor<DefaultMapWeatherModel>();
    private readonly TestNetwork network = new TestNetwork();
    private readonly WeatherGrid grid;

    public WeatherGridTests()
    {
        var scene = new Mock<IMapScene>();
        scene.Setup(s => s.GetTerrainSize()).Returns(new Vec2(848f, 848f));
        var campaign = ObjectHelper.SkipConstructor<Campaign>();
        campaign.DefaultWeatherNodeDimension = Dimension;
        campaign._mapSceneWrapper = scene.Object;
        campaign._gameModels = ObjectHelper.SkipConstructor<GameModels>();
        campaign.Models.MapWeatherModel = model;
        Campaign.Current = campaign;
        model.InitializeCaches();
        grid = new WeatherGrid(network);
    }

    public void Dispose() => Campaign.Current = previous;

    [Fact]
    public void JoiningPartyGetsTheSnapshotThenTheLiveChangeBeforeWorldReady()
    {
        var broker = new TestMessageBroker();
        var peer = network.CreatePeer();
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        var queue = new ConnectionMessageQueue(new Lazy<INetwork>(() => network), broker, serializer);
        broker.Publish(this, new PlayerConnected(peer));
        queue.BeginQueueing(peer);
        network.OnMessageSent = (target, message) =>
        {
            if (message is NetworkWeatherUpdate)
                Assert.True(queue.TryHandleBroadcast(target, MessagePacket.Create(message, serializer)));
        };

        using var sender = new WeatherSnapshotHandler(broker, network, grid);
        // Keep snow in a second cell only the snapshot can supply.
        int index = grid.GetCellIndex(new Vec2(658.7773f, 277.16354f));
        model._weatherDataCache[index + 1] = WeatherEvent.Snowy;
        broker.Publish(this, new PlayerCampaignEntered(peer));
        grid.SetCell(index, WeatherEvent.HeavyRain);
        grid.SetCell(index, WeatherEvent.HeavyRain); // An unchanged cell must not send again.
        queue.OpenWithTailBatch(peer, new NetworkJoinSync(JoinSyncSignal.WorldReady), () => true);

        Assert.Equal(3, network.ImmediateSends.Count);
        var snapshot = ReadUpdate(0);
        Assert.Equal(0, snapshot.StartIndex);
        Assert.Equal(Dimension * Dimension, snapshot.Events.Length);
        Assert.Equal((byte)WeatherEvent.Clear, snapshot.Events[index]);
        Assert.Equal((byte)WeatherEvent.Snowy, snapshot.Events[index + 1]);
        var change = ReadUpdate(1);
        Assert.Equal(index, change.StartIndex);
        Assert.Equal((byte)WeatherEvent.HeavyRain, Assert.Single(change.Events));
        Assert.Equal(JoinSyncSignal.WorldReady, Assert.IsType<NetworkJoinSync>(network.ImmediateSends[2].Payload).Signal);

        NetworkWeatherUpdate ReadUpdate(int offset)
        {
            var packet = Assert.IsType<MessagePacket>(network.ImmediateSends[offset].Payload);
            return serializer.Deserialize<NetworkWeatherUpdate>(packet.Data);
        }
    }

    [Fact]
    public void AppliedWeatherInvalidatesPartySpeedAndMarksTheMapNodeDirty()
    {
        // Danustica is in cell (24, 10). The visual nodes use the opposite axis order to the cache.
        const int x = 24;
        const int y = 10;
        var position = new CampaignVec2(new Vec2(658.7773f, 277.16354f), isOnLand: true);
        var behavior = ObjectHelper.SkipConstructor<MapWeatherCampaignBehavior>();
        behavior._weatherNodes = new WeatherNode[Dimension * Dimension];
        var node = new WeatherNode(position);
        behavior._weatherNodes[(x * Dimension) + y] = node;
        var manager = new Mock<ICampaignBehaviorManager>();
        manager.Setup(m => m.GetBehavior<MapWeatherCampaignBehavior>()).Returns(behavior);
        Campaign.Current.AddCampaignBehaviorManager(manager.Object);
        var party = ObjectHelper.SkipConstructor<MobileParty>();
        party._position = position;
        party.Party = ObjectHelper.SkipConstructor<PartyBase>();
        party.Party.ItemRoster = ObjectHelper.SkipConstructor<ItemRoster>();
        party._partyPureSpeedLastCheckVersion = party.GetVersionNoForBaseSpeedCalculation();
        Assert.False(party.IsBaseSpeedCacheInvalid());
        Assert.False(node.IsVisuallyDirty);

        grid.Apply(new NetworkWeatherUpdate((y * Dimension) + x, new[] { (byte)WeatherEvent.HeavyRain }));

        Assert.Equal(WeatherEvent.HeavyRain, model.GetWeatherEventInPosition(position.ToVec2()));
        Assert.True(party.IsBaseSpeedCacheInvalid());
        Assert.True(node.IsVisuallyDirty);
    }
}
