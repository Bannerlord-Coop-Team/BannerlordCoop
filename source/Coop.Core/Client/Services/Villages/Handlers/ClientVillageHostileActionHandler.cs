using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using GameInterface.Localization;
using GameInterface.Services.Entity;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Villages.Data;
using GameInterface.Services.Villages.Interfaces;
using GameInterface.Services.Villages;
using GameInterface.Services.Villages.Messages;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Settlements;
using Serilog;
using TaleWorlds.Localization;

namespace Coop.Core.Client.Services.Villages.Handlers;

internal class ClientVillageHostileActionHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<ClientVillageHostileActionHandler>();
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly IVillageHostileActionInterface villageHostileActionInterface;
    private readonly IClientDeferredForceTransferScreenTracker deferredForceTransferScreenTracker;
    private readonly IClientVillageHostileActionTracker clientVillageHostileActionTracker;
    private readonly IClientForceActionDenialTracker forceActionDenialTracker;

    public ClientVillageHostileActionHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IControllerIdProvider controllerIdProvider,
        IVillageHostileActionInterface villageHostileActionInterface,
        IClientDeferredForceTransferScreenTracker deferredForceTransferScreenTracker,
        IClientVillageHostileActionTracker clientVillageHostileActionTracker,
        IClientForceActionDenialTracker forceActionDenialTracker)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.controllerIdProvider = controllerIdProvider;
        this.villageHostileActionInterface = villageHostileActionInterface;
        this.deferredForceTransferScreenTracker = deferredForceTransferScreenTracker;
        this.clientVillageHostileActionTracker = clientVillageHostileActionTracker;
        this.forceActionDenialTracker = forceActionDenialTracker;

        messageBroker.Subscribe<VillageHostileActionAttempted>(Handle_VillageHostileActionAttempted);
        messageBroker.Subscribe<ForceActionConclusionAttempted>(Handle_ForceActionConclusionAttempted);
        messageBroker.Subscribe<NetworkConcludeForceActionDenied>(Handle_NetworkConcludeForceActionDenied);
        messageBroker.Subscribe<NetworkVillageHostileActionStarted>(Handle_NetworkVillageHostileActionStarted);
        messageBroker.Subscribe<NetworkPromptRaidContinuation>(Handle_NetworkPromptRaidContinuation);
        messageBroker.Subscribe<NetworkVillageHostileActionDenied>(Handle_NetworkVillageHostileActionDenied);
        messageBroker.Subscribe<NetworkVillageHostileActionCooldowns>(Handle_NetworkVillageHostileActionCooldowns);
        messageBroker.Subscribe<NetworkAuthorizeForceTransfer>(Handle_NetworkAuthorizeForceTransfer);
        messageBroker.Subscribe<NetworkDenyForceTransfer>(Handle_NetworkDenyForceTransfer);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<VillageHostileActionAttempted>(Handle_VillageHostileActionAttempted);
        messageBroker.Unsubscribe<ForceActionConclusionAttempted>(Handle_ForceActionConclusionAttempted);
        messageBroker.Unsubscribe<NetworkConcludeForceActionDenied>(Handle_NetworkConcludeForceActionDenied);
        messageBroker.Unsubscribe<NetworkVillageHostileActionStarted>(Handle_NetworkVillageHostileActionStarted);
        messageBroker.Unsubscribe<NetworkPromptRaidContinuation>(Handle_NetworkPromptRaidContinuation);
        messageBroker.Unsubscribe<NetworkVillageHostileActionDenied>(Handle_NetworkVillageHostileActionDenied);
        messageBroker.Unsubscribe<NetworkVillageHostileActionCooldowns>(Handle_NetworkVillageHostileActionCooldowns);
        messageBroker.Unsubscribe<NetworkAuthorizeForceTransfer>(Handle_NetworkAuthorizeForceTransfer);
        messageBroker.Unsubscribe<NetworkDenyForceTransfer>(Handle_NetworkDenyForceTransfer);
    }

    private void Handle_VillageHostileActionAttempted(MessagePayload<VillageHostileActionAttempted> payload)
    {
        var message = payload.What;

        if (!objectManager.TryGetIdWithLogging(message.MobileParty, out var mobilePartyId)) return;
        if (!objectManager.TryGetIdWithLogging(message.Settlement, out var settlementId)) return;
        // A request is already pending, the server still resolves the first.
        if (!clientVillageHostileActionTracker.TryBeginRequest())
        {
            Logger.Information("Dropping hostile action request: one is already pending");
            return;
        }

        network.SendAll(new NetworkRequestVillageHostileAction(message.Action, mobilePartyId, settlementId, controllerIdProvider.ControllerId));
    }

    private void Handle_ForceActionConclusionAttempted(MessagePayload<ForceActionConclusionAttempted> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.MapEvent, out var mapEventId))
            return;

        network.SendAll(new NetworkRequestConcludeForceAction(mapEventId));
    }

    private void Handle_NetworkConcludeForceActionDenied(MessagePayload<NetworkConcludeForceActionDenied> payload)
    {
        var mapEventId = payload.What.MapEventId;
        GameThread.RunSafe(
            () =>
            {
                if (!objectManager.TryGetObject<MapEvent>(mapEventId, out var deniedMapEvent))
                {
                    Logger.Debug("Ignoring force-action denial for missing battle {MapEventId}", mapEventId);
                    return;
                }

                forceActionDenialTracker.ReturnFromDeniedForceAction(deniedMapEvent);
            },
            context: nameof(Handle_NetworkConcludeForceActionDenied));
    }

    private void Handle_NetworkVillageHostileActionStarted(MessagePayload<NetworkVillageHostileActionStarted> payload)
    {
        GameThread.RunSafe(
            () =>
            {
                clientVillageHostileActionTracker.Complete();
                if (payload.What.Unresisted) villageHostileActionInterface.ReturnToVillageMenu();
                else villageHostileActionInterface.BeginHostileActionPresentation(payload.What.Action);
            },
            context: nameof(Handle_NetworkVillageHostileActionStarted));
    }

    private void Handle_NetworkPromptRaidContinuation(MessagePayload<NetworkPromptRaidContinuation> payload)
    {
        GameThread.RunSafe(
            () =>
            {
                if (objectManager.TryGetObjectWithLogging<Settlement>(payload.What.SettlementId, out var settlement))
                    clientVillageHostileActionTracker.ParkRaidContinuation(settlement);
            },
            context: nameof(Handle_NetworkPromptRaidContinuation));
    }

    private void Handle_NetworkVillageHostileActionDenied(MessagePayload<NetworkVillageHostileActionDenied> payload)
    {
        var reason = payload.What.Reason;
        GameThread.RunSafe(() =>
        {
            clientVillageHostileActionTracker.CompleteDenied();
            messageBroker.Publish(this, new SendInformationMessage(GetDeniedMessage(reason)));
        }, context: nameof(Handle_NetworkVillageHostileActionDenied));
    }

    private void Handle_NetworkVillageHostileActionCooldowns(MessagePayload<NetworkVillageHostileActionCooldowns> payload)
    {
        GameThread.RunSafe(
            () => villageHostileActionInterface.ApplyCooldowns(payload.What.Cooldowns),
            context: nameof(Handle_NetworkVillageHostileActionCooldowns));
    }

    private void Handle_NetworkAuthorizeForceTransfer(MessagePayload<NetworkAuthorizeForceTransfer> payload)
    {
        var pool = payload.What.Pool;
        GameThread.RunSafe(
            () => deferredForceTransferScreenTracker.OpenForceTransferLootScreen(pool),
            context: nameof(Handle_NetworkAuthorizeForceTransfer));
    }

    private void Handle_NetworkDenyForceTransfer(MessagePayload<NetworkDenyForceTransfer> payload)
    {
        GameThread.RunSafe(
            () => messageBroker.Publish(this, new SendInformationMessage(SharedTexts.VillageNothingLeftToGive)),
            context: nameof(Handle_NetworkDenyForceTransfer));
    }

    private static string GetDeniedMessage(VillageHostileActionDeniedReason reason)
    {
        TextObject message = reason switch
        {
            VillageHostileActionDeniedReason.InvalidRequester => new TextObject("{=str_coop_village_denied_invalid_requester}Unable to start hostile action: the selected party is not controlled by you."),
            VillageHostileActionDeniedReason.NonVillageSettlement => new TextObject("{=str_coop_village_denied_not_village}Unable to start hostile action: the target is not a village."),
            VillageHostileActionDeniedReason.OwnFaction => new TextObject("{=str_coop_village_denied_own_faction}Unable to start hostile action against your own faction."),
            VillageHostileActionDeniedReason.AlreadyInMapEvent => new TextObject("{=str_coop_village_denied_in_encounter}Unable to start hostile action: the party or village is already in an encounter."),
            VillageHostileActionDeniedReason.InvalidVillageState => new TextObject("{=str_coop_village_denied_invalid_state}Unable to start hostile action: the village is not in a valid state."),
            VillageHostileActionDeniedReason.HearthTooLow => new TextObject("{=str_coop_village_denied_hearth_too_low}Unable to force volunteers: the village hearth is too low."),
            VillageHostileActionDeniedReason.Cooldown => new TextObject("{=str_coop_village_denied_cooldown}Unable to start hostile action: the village is recovering from a recent hostile action."),
            VillageHostileActionDeniedReason.NotApproved => new TextObject("{=str_coop_village_denied_not_approved}Unable to start hostile action: the server has not approved it."),
            _ => new TextObject("{=str_coop_village_denied_generic}Unable to start hostile action.")
        };
        return message.ToString();
    }
}
