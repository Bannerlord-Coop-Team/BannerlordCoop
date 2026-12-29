using Common;
using Coop.Api.Messaging;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.Issues.Framework.Interface;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Issues.Quests.ProdigalSon;

/// <summary>Release saved Prodigal Son reservations when the quest patches are off.</summary>
internal sealed class ProdigalSonLoadHandler : IHandler
{
    private readonly IMessageBroker broker;
    private readonly IQuestFeatureFlag quests;

    public ProdigalSonLoadHandler(IMessageBroker broker, IQuestFeatureFlag quests)
    {
        this.broker = broker;
        this.quests = quests;
        broker.Subscribe<CampaignReady>(OnCampaignReady);
    }

    public void Dispose() => broker.Unsubscribe<CampaignReady>(OnCampaignReady);

    private void OnCampaignReady(MessagePayload<CampaignReady> payload)
    {
        if (quests.IsEnabled || ModInformation.IsClient) return;

        // The purge releases the son but may already have removed the issue. The localized name is saved on the house.
        foreach (var town in Town.AllTowns)
        {
            var complex = town.Settlement?.LocationComplex;
            if (complex == null) continue;
            foreach (var location in complex.GetListOfLocations())
            {
                if (location.IsReserved && location.Name?.GetID() == "EZ19JOGj")
                    location.RemoveReservation();
            }
        }
    }
}
