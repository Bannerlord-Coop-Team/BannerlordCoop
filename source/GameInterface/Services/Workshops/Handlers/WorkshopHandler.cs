using Common;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Workshops.Messages;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;


namespace GameInterface.Services.Workshops.Handlers
{
    /// <summary>
    /// Handles all changes to Workshops on client.
    /// </summary>
    public class WorkshopHandler : IHandler
    {
        private readonly IMessageBroker messageBroker;
        private readonly IObjectManager objectManager;
        private readonly INetwork network;

        public WorkshopHandler(IMessageBroker messageBroker, IObjectManager objectManager, INetwork network)
        {
            this.messageBroker = messageBroker;
            this.objectManager = objectManager;
            this.network = network;
            messageBroker.Subscribe<WorkshopCreated>(Handle);
            messageBroker.Subscribe<NetworkCreateWorkshop>(Handle);
        }

        public void Dispose()
        {
            messageBroker.Unsubscribe<WorkshopCreated>(Handle);
            messageBroker.Unsubscribe<NetworkCreateWorkshop>(Handle);
        }

        private void Handle(MessagePayload<WorkshopCreated> payload)
        {
            NetworkCreateWorkshop message = new(payload.What.Data);
            network.SendAll(message);
        }

        private void Handle(MessagePayload<NetworkCreateWorkshop> obj)
        {
            var payload = obj.What.Data;

            GameThread.RunSafe(() =>
            {
                if (!objectManager.TryGetObjectWithLogging<Settlement>(payload.SettlementHandle, out var settlement)) return;

                using (new AllowedThread())
                {
                    var workshop = new Workshop(settlement, payload.Tag);
                    objectManager.AddExisting(payload.WorkshopId, workshop, payload.WorkshopHandle);
                }
            });
        }
    }
}
