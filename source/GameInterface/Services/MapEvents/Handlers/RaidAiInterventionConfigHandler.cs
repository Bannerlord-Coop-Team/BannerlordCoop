using Common;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents.Messages;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.Handlers;

internal class RaidAiInterventionConfigHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;

    private static TextObject EnabledText => new TextObject("{=str_coop_mapevent_raid_ai_intervention_enabled}Raid AI intervention is enabled");
    private static TextObject DisabledText => new TextObject("{=str_coop_mapevent_raid_ai_intervention_disabled}Raid AI intervention is disabled");

    // Unrendered: the network handlers run on the poller, and the message handler renders on the game thread.
    internal static TextObject StatusText => MapEventConfig.AllowRaidAiIntervention ? EnabledText : DisabledText;

    public RaidAiInterventionConfigHandler(IMessageBroker messageBroker, INetwork network)
    {
        this.messageBroker = messageBroker;
        this.network = network;

        messageBroker.Subscribe<NetworkRequestRaidAiInterventionConfigChange>(Handle_NetworkRequestRaidAiInterventionConfigChange);
        messageBroker.Subscribe<NetworkRaidAiInterventionConfigChanged>(Handle_NetworkRaidAiInterventionConfigChanged);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkRequestRaidAiInterventionConfigChange>(Handle_NetworkRequestRaidAiInterventionConfigChange);
        messageBroker.Unsubscribe<NetworkRaidAiInterventionConfigChanged>(Handle_NetworkRaidAiInterventionConfigChanged);
    }

    private void Handle_NetworkRequestRaidAiInterventionConfigChange(MessagePayload<NetworkRequestRaidAiInterventionConfigChange> payload)
    {
        if (ModInformation.IsClient)
            return;

        SetAndBroadcast(payload.What.Allow);
    }

    private void Handle_NetworkRaidAiInterventionConfigChanged(MessagePayload<NetworkRaidAiInterventionConfigChanged> payload)
    {
        if (ModInformation.IsServer)
            return;

        MapEventConfig.AllowRaidAiIntervention = payload.What.Allow;
        messageBroker.Publish(this, new ShowLocalizedInformation(StatusText));
    }

    internal void SetAndBroadcast(bool allow)
    {
        MapEventConfig.AllowRaidAiIntervention = allow;
        network.SendAll(new NetworkRaidAiInterventionConfigChanged(allow));
        messageBroker.Publish(this, new ShowLocalizedInformation(StatusText));
    }
}
