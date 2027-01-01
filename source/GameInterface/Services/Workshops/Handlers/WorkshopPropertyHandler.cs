using Common;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Workshops.Messages;
using GameInterface.Services.Workshops.Patches;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Workshops;

namespace GameInterface.Services.Workshops.Handlers
{
    public class WorkshopPropertyHandler : IHandler
    {
        private readonly IMessageBroker messageBroker;
        private readonly IObjectManager objectManager;
        private readonly INetwork network;

        public WorkshopPropertyHandler(IMessageBroker messageBroker, INetwork network, IObjectManager objectManager)
        {
            this.messageBroker = messageBroker;
            this.objectManager = objectManager;
            this.network = network;
            messageBroker.Subscribe<WorkshopPropertyChanged>(Handle_PropertyChanged);
            messageBroker.Subscribe<NetworkWorkshopChangeProperty>(Handle_ChangeProperty);
        }

        private void Handle_PropertyChanged(MessagePayload<WorkshopPropertyChanged> payload)
        {
            var data = payload.What;

            if (!objectManager.TryGetIdWithLogging(data.workshop, out string workshopId)) return;

            NetworkWorkshopChangeProperty message = new(data._propertyType, workshopId, data.mainData, data.extraData);
            network.SendAll(message);
        }

        private void Handle_ChangeProperty(MessagePayload<NetworkWorkshopChangeProperty> payload)
        {
            var data = payload.What;

            GameThread.RunSafe(() =>
            {
                if (!objectManager.TryGetObjectWithLogging<Workshop>(data.workshopId, out var instance)) return;

                using (new AllowedThread())
                {
                    HandleDataChanged(instance, data);
                }
            });
        }

        private void HandleDataChanged(Workshop instance, NetworkWorkshopChangeProperty data)
        {
            switch (data._propertyType)
            {
                case PropertyType.Capital:
                    instance.Capital = int.Parse(data.mainData);
                    break;

                case PropertyType.LastRunCampaignTime:
                    instance.LastRunCampaignTime = new CampaignTime(long.Parse(data.mainData));
                    break;

                case PropertyType.WorkshopType:
                    if (!objectManager.TryGetObjectWithLogging<WorkshopType>(data.mainData, out var type)) return;
                    instance.WorkshopType = type;
                    break;

                case PropertyType.InitialCapital:
                    instance.InitialCapital = int.Parse(data.mainData);
                    break;
            }
        }

        public void Dispose()
        {
            messageBroker.Unsubscribe<WorkshopPropertyChanged>(Handle_PropertyChanged);
            messageBroker.Unsubscribe<NetworkWorkshopChangeProperty>(Handle_ChangeProperty);
        }
    }
}
