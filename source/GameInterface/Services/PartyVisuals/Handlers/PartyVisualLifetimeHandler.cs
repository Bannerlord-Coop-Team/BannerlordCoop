using Common;
using Coop.Api.Messaging;
using Common.Util;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PartyVisuals.Extensions;
using GameInterface.Services.PartyVisuals.Interfaces;
using GameInterface.Services.PartyVisuals.Messages;
using GameInterface.Services.UI.Messages;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.PartyVisuals.Handlers;

/// <summary>Applies replicated party visuals, forwards headless party destruction and keeps map nameplates in step.</summary>
public class PartyVisualLifetimeHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IPartyVisualInterface partyVisuals;

    public PartyVisualLifetimeHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IPartyVisualInterface partyVisuals)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.partyVisuals = partyVisuals;
        messageBroker.Subscribe<NetworkCreatePartyVisual>(Handle);
        messageBroker.Subscribe<MobilePartyDestroyed>(Handle);
        messageBroker.Subscribe<NetworkDestroyPartyVisual>(Handle);
        messageBroker.Subscribe<SwitchedPlayer>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkCreatePartyVisual>(Handle);
        messageBroker.Unsubscribe<MobilePartyDestroyed>(Handle);
        messageBroker.Unsubscribe<NetworkDestroyPartyVisual>(Handle);
        messageBroker.Unsubscribe<SwitchedPlayer>(Handle);
    }

    private void Handle(MessagePayload<NetworkCreatePartyVisual> payload)
    {
        // Resolve the handle behind party registration on the same game-thread queue.
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<MobileParty>(payload.What.MobilePartyHandle, out var mobileParty))
                return;

            using (new AllowedThread())
            {
                // A recreated model needs a refresh even if the previous model cleared the dirty flag.
                mobileParty.Party.SetVisualAsDirty();
                mobileParty.CreateNewPartyVisual();
                // A naval visual only builds its ship while the party is marked dirty, which the party's old visual already cleared
                mobileParty.SetNavalVisualAsDirty();
            }

            // A party coming back can miss the visibility event its nameplate is built from
            partyVisuals.RefreshNameplate(mobileParty);
        }, context: $"create party visual {payload.What.MobilePartyHandle}");
    }

    private void Handle(MessagePayload<SwitchedPlayer> payload)
    {
        GameThread.RunSafe(partyVisuals.ResetNameplates, context: "reset party nameplates");
    }

    private void Handle(MessagePayload<MobilePartyDestroyed> payload)
    {
        // The registry publishes this before it removes the party's handle.
        partyVisuals.OnPartyDestroyed(payload.What.MobileParty);
    }

    private void Handle(MessagePayload<NetworkDestroyPartyVisual> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<MobileParty>(payload.What.MobilePartyHandle, out var mobileParty))
                return;

            using (new AllowedThread())
            {
                mobileParty.RemovePartyVisual();
            }
        }, context: $"destroy party visual {payload.What.MobilePartyHandle}");
    }
}
