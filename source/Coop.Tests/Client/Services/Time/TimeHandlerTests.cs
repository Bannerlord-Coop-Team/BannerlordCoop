using Coop.Api.Messaging;
using Common.Tests.Utils;
using Coop.Core.Client.Services.Time.Handlers;
using Coop.Core.Server.Services.Time.Messages;
using Coop.Tests.Mocks;
using GameInterface.Services.AdvancedStart.Interfaces;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.MapEvents;
using Moq;
using System;
using System.Linq;
using Xunit;

namespace Coop.Tests.Client.Services.Time
{
    public class TimeHandlerTests
    {
        [Fact]
        public void Dispose_RemovesAllHandlers()
        {
            // Arrange
            var broker = new TestMessageBroker();
            var network = new TestNetwork();
            var mockTimeControlInterface = new Mock<ITimeControlInterface>();
            var handler = new TimeHandler(broker, network, mockTimeControlInterface.Object, Mock.Of<IAdvancedStartInterface>());

            Assert.True(broker.GetTotalSubscribers() > 0);

            // Act
            handler.Dispose();

            // Assert
            Assert.Equal(0, broker.GetTotalSubscribers());
        }

        [Fact]
        public void TimeSpeedChanged_Publishes_NetworkRequestTimeSpeedChange()
        {
            // Arrange
            var broker = new TestMessageBroker();
            var network = new TestNetwork();
            var mockTimeControlInterface = new Mock<ITimeControlInterface>();
            var handler = new TimeHandler(broker, network, mockTimeControlInterface.Object, CreateAdvancedStartThatRunsAtOnce());
            var payload = new TimeSpeedChangedAttempted(TimeControlEnum.Play_1x);
            var message = new MessagePayload<TimeSpeedChangedAttempted>(null, payload);

            var peer = network.CreatePeer();

            // Act
            handler.Handle_TimeSpeedChanged(message);

            // Assert
            var sentMessages = network.GetPeerMessages(peer);
            Assert.Single(sentMessages);
            Assert.IsType<NetworkRequestTimeSpeedChange>(sentMessages.First());
            var networkRequestTimeSpeedChange = (NetworkRequestTimeSpeedChange)sentMessages.First();
            Assert.Equal(message.What.NewControlMode, networkRequestTimeSpeedChange.NewControlMode);
        }

        [Fact]
        public void NetworkTimeSpeedChanged_Publishes_SetTimeControlMode()
        {
            // Arrange
            var broker = new TestMessageBroker();
            var network = new TestNetwork();
            var mockTimeControlInterface = new Mock<ITimeControlInterface>();
            var handler = new TimeHandler(broker, network, mockTimeControlInterface.Object, Mock.Of<IAdvancedStartInterface>());
            var payload = new NetworkChangeTimeControlMode(TimeControlEnum.Play_2x);
            var message = new MessagePayload<NetworkChangeTimeControlMode>(null, payload);

            // Act
            handler.Handle_NetworkTimeSpeedChanged(message);

            // Assert
            mockTimeControlInterface.Verify(m => m.ClientSetTimeControl(payload.NewControlMode), Times.Once);
        }

        [Fact]
        public void NetworkMapEventLockChanged_WhenBecomesBlocked_PublishesFastForwardDisabledMessage()
        {
            // Arrange
            var broker = new TestMessageBroker();
            var network = new TestNetwork();
            var mockTimeControlInterface = new Mock<ITimeControlInterface>();
            var handler = new TimeHandler(broker, network, mockTimeControlInterface.Object, Mock.Of<IAdvancedStartInterface>());

            // Act
            handler.Handle_NetworkMapEventLockChanged(
                new MessagePayload<NetworkMapEventLockChanged>(null, new NetworkMapEventLockChanged(1)));

            // Assert
            var message = Assert.Single(broker.GetMessagesFromType<ShowLocalizedInformation>());
            Assert.Equal(MapEventTimeControlMessages.FastForwardDisabled.ToString(), message.Text.ToString());
        }

        [Fact]
        public void NetworkMapEventLockChanged_WhenBecomesUnblocked_PublishesFastForwardEnabledMessage()
        {
            // Arrange
            var broker = new TestMessageBroker();
            var network = new TestNetwork();
            var mockTimeControlInterface = new Mock<ITimeControlInterface>();
            var handler = new TimeHandler(broker, network, mockTimeControlInterface.Object, Mock.Of<IAdvancedStartInterface>());

            handler.Handle_NetworkMapEventLockChanged(
                new MessagePayload<NetworkMapEventLockChanged>(null, new NetworkMapEventLockChanged(1)));

            // Act
            handler.Handle_NetworkMapEventLockChanged(
                new MessagePayload<NetworkMapEventLockChanged>(null, new NetworkMapEventLockChanged(0)));

            // Assert
            Assert.Single(
                broker.GetMessagesFromType<ShowLocalizedInformation>(),
                m => m.Text.ToString() == MapEventTimeControlMessages.FastForwardEnabled.ToString());
        }

        [Fact]
        public void NetworkMapEventLockChanged_WhenStillBlocked_DoesNotRepeatAnnouncement()
        {
            // Arrange
            var broker = new TestMessageBroker();
            var network = new TestNetwork();
            var mockTimeControlInterface = new Mock<ITimeControlInterface>();
            var handler = new TimeHandler(broker, network, mockTimeControlInterface.Object, Mock.Of<IAdvancedStartInterface>());

            // Act
            handler.Handle_NetworkMapEventLockChanged(
                new MessagePayload<NetworkMapEventLockChanged>(null, new NetworkMapEventLockChanged(1)));
            handler.Handle_NetworkMapEventLockChanged(
                new MessagePayload<NetworkMapEventLockChanged>(null, new NetworkMapEventLockChanged(2)));

            // Assert
            Assert.Single(
                broker.GetMessagesFromType<ShowLocalizedInformation>(),
                m => m.Text.ToString() == MapEventTimeControlMessages.FastForwardDisabled.ToString());
        }

        [Fact]
        public void TimeSpeedChanged_WhenFastForwardBlockedByMapEvent_ReportsCountAndDoesNotForward()
        {
            // Arrange
            var broker = new TestMessageBroker();
            var network = new TestNetwork();
            var peer = network.CreatePeer();
            var mockTimeControlInterface = new Mock<ITimeControlInterface>();
            var handler = new TimeHandler(broker, network, mockTimeControlInterface.Object, Mock.Of<IAdvancedStartInterface>());

            handler.Handle_NetworkMapEventLockChanged(
                new MessagePayload<NetworkMapEventLockChanged>(null, new NetworkMapEventLockChanged(3)));

            // Act
            handler.Handle_TimeSpeedChanged(
                new MessagePayload<TimeSpeedChangedAttempted>(null, new TimeSpeedChangedAttempted(TimeControlEnum.Play_2x)));

            // Assert
            Assert.Single(
                broker.GetMessagesFromType<ShowLocalizedInformation>(),
                m => m.Text.ToString() == MapEventTimeControlMessages.FastForwardBlocked(3).ToString());
            Assert.False(network.SentNetworkMessages.ContainsKey(peer.Id));
        }

        [Fact]
        public void TimeSpeedChanged_WhenFastForwardBlockedByMapEvent_StillAllowsNormalSpeed()
        {
            // Arrange
            var broker = new TestMessageBroker();
            var network = new TestNetwork();
            var peer = network.CreatePeer();
            var mockTimeControlInterface = new Mock<ITimeControlInterface>();
            var handler = new TimeHandler(broker, network, mockTimeControlInterface.Object, CreateAdvancedStartThatRunsAtOnce());

            handler.Handle_NetworkMapEventLockChanged(
                new MessagePayload<NetworkMapEventLockChanged>(null, new NetworkMapEventLockChanged(1)));

            // Act
            handler.Handle_TimeSpeedChanged(
                new MessagePayload<TimeSpeedChangedAttempted>(null, new TimeSpeedChangedAttempted(TimeControlEnum.Play_1x)));

            // Assert
            var sent = network.GetPeerMessages(peer);
            Assert.Single(sent);
            Assert.IsType<NetworkRequestTimeSpeedChange>(sent.First());
            Assert.Equal(TimeControlEnum.Play_1x, ((NetworkRequestTimeSpeedChange)sent.First()).NewControlMode);
        }

        [Fact]
        public void TimeSpeedChanged_FirstResumeThatLocksWorldStarts_SendsOnlyOnceConfirmed()
        {
            // Arrange
            var broker = new TestMessageBroker();
            var network = new TestNetwork();
            var peer = network.CreatePeer();
            var advancedStart = new Mock<IAdvancedStartInterface>();
            Action onStart = null;
            advancedStart.Setup(m => m.RunAfterFirstResumeConfirmed(It.IsAny<Action>())).Callback<Action>(action => onStart = action);
            var handler = new TimeHandler(broker, network, new Mock<ITimeControlInterface>().Object, advancedStart.Object);

            // Act
            handler.Handle_TimeSpeedChanged(
                new MessagePayload<TimeSpeedChangedAttempted>(null, new TimeSpeedChangedAttempted(TimeControlEnum.Play_1x)));

            // Assert
            Assert.False(network.SentNetworkMessages.ContainsKey(peer.Id));

            onStart();

            var sent = Assert.Single(network.GetPeerMessages(peer));
            Assert.Equal(TimeControlEnum.Play_1x, Assert.IsType<NetworkRequestTimeSpeedChange>(sent).NewControlMode);
        }

        private static IAdvancedStartInterface CreateAdvancedStartThatRunsAtOnce()
        {
            var advancedStart = new Mock<IAdvancedStartInterface>();
            advancedStart.Setup(m => m.RunAfterFirstResumeConfirmed(It.IsAny<Action>())).Callback<Action>(onStart => onStart());
            return advancedStart.Object;
        }
    }
}
