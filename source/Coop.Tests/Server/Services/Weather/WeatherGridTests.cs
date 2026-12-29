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
using System.Linq;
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
public class WeatherGridTests
{
    [Fact]
    public void JoiningPartyGetsTheSnapshotThenTheLiveChangeBeforeWorldReady()
    {
        var previous = Campaign.Current;
        try
        {
            var broker = new TestMessageBroker();
            var network = new TestNetwork();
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

            var scene = new Mock<IMapScene>();
            scene.Setup(s => s.GetTerrainSize()).Returns(new Vec2(848f, 848f));
            var campaign = ObjectHelper.SkipConstructor<Campaign>();
            campaign.DefaultWeatherNodeDimension = 32;
            campaign._mapSceneWrapper = scene.Object;
            campaign._gameModels = ObjectHelper.SkipConstructor<GameModels>();
            Campaign.Current = campaign;
            var model = ObjectHelper.SkipConstructor<DefaultMapWeatherModel>();
            campaign.Models.MapWeatherModel = model;
            model.InitializeCaches();
            var grid = new WeatherGrid(network);
            using var sender = new WeatherSnapshotHandler(broker, network, grid);

            // The joining player is at Danustica. Keep snow in a second cell only the snapshot can supply.
            var position = new CampaignVec2(new Vec2(658.7773f, 277.16354f), isOnLand: true);
            int index = grid.Index(position.ToVec2());
            model._weatherDataCache[index + 1] = WeatherEvent.Snowy;
            broker.Publish(this, new PlayerCampaignEntered(peer));
            grid.Set(index, WeatherEvent.HeavyRain);
            grid.Set(index, WeatherEvent.HeavyRain);
            queue.OpenWithTailBatch(peer, new NetworkJoinSync(JoinSyncSignal.WorldReady), () => true);
            Assert.Equal(3, network.ImmediateSends.Count);
            Assert.IsType<NetworkJoinSync>(network.ImmediateSends[2].Payload);

            // Start with a fresh client cache and the same party on the same face.
            model.InitializeCaches();
            var behavior = ObjectHelper.SkipConstructor<MapWeatherCampaignBehavior>();
            behavior._weatherNodes = new WeatherNode[1024];
            var node = new WeatherNode(position);
            behavior._weatherNodes[(24 * 32) + 10] = node;
            var manager = new Mock<ICampaignBehaviorManager>();
            manager.Setup(m => m.GetBehavior<MapWeatherCampaignBehavior>()).Returns(behavior);
            campaign.AddCampaignBehaviorManager(manager.Object);
            var party = ObjectHelper.SkipConstructor<MobileParty>();
            party._position = position;
            party.Party = ObjectHelper.SkipConstructor<PartyBase>();
            party.Party.ItemRoster = ObjectHelper.SkipConstructor<ItemRoster>();
            party._partyPureSpeedLastCheckVersion = party.GetVersionNoForBaseSpeedCalculation();
            var updates = network.ImmediateSends.Take(2).Select(send =>
                serializer.Deserialize<NetworkWeatherUpdate>(Assert.IsType<MessagePacket>(send.Payload).Data)).ToArray();

            grid.Apply(updates[0]);
            Assert.Equal(WeatherEvent.Snowy, model._weatherDataCache[index + 1]);
            Assert.False(party.IsBaseSpeedCacheInvalid());
            grid.Apply(updates[1]);
            Assert.Equal(WeatherEvent.HeavyRain, model.GetWeatherEventInPosition(position.ToVec2()));
            Assert.True(party.IsBaseSpeedCacheInvalid());
            Assert.True(node.IsVisuallyDirty);
        }
        finally
        {
            Campaign.Current = previous;
        }
    }
}
