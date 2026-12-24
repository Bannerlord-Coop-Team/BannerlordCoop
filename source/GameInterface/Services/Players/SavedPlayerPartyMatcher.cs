using Common;
using Coop.Api.Messaging;
using GameInterface.CoopSessionData;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.Players.Messages;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using RegistryIds = GameInterface.Services.ObjectManager.ObjectManager;

namespace GameInterface.Services.Players;

/// <summary>Matches a party to a saved owner while player registrations are pending.</summary>
internal interface ISavedPlayerPartyMatcher
{
    bool IsSavedPlayerParty(MobileParty party);
}

/// <inheritdoc/>
internal class SavedPlayerPartyMatcher : ISavedPlayerPartyMatcher, IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly ICoopSessionProvider coopSessionProvider;

    private bool registrationsPending;

    public SavedPlayerPartyMatcher(IMessageBroker messageBroker, ICoopSessionProvider coopSessionProvider)
    {
        this.messageBroker = messageBroker;
        this.coopSessionProvider = coopSessionProvider;

        messageBroker.Subscribe<GameLoaded>(Handle_GameLoaded);
        messageBroker.Subscribe<SavedPlayerRegistrationsRestored>(Handle_SavedPlayerRegistrationsRestored);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<GameLoaded>(Handle_GameLoaded);
        messageBroker.Unsubscribe<SavedPlayerRegistrationsRestored>(Handle_SavedPlayerRegistrationsRestored);
    }

    private void Handle_GameLoaded(MessagePayload<GameLoaded> payload)
    {
        // Clients load the join save too, but only the server restores registrations and ends this.
        registrationsPending = ModInformation.IsServer;
    }

    public bool IsSavedPlayerParty(MobileParty party)
    {
        if (!registrationsPending) return false;

        var players = coopSessionProvider.CoopSession?.Players;
        if (players == null) return false;

        var owner = party.LordPartyComponent?.Owner;
        if (owner == null) return false;

        // The saved party id can be stale. The owner's Hero_ id and short id both compact to its StringId.
        return players.Any(player => player != null &&
            RegistryIds.Compact(player.HeroId, typeof(Hero)) == owner.StringId);
    }

    private void Handle_SavedPlayerRegistrationsRestored(MessagePayload<SavedPlayerRegistrationsRestored> payload)
    {
        // From here only the player registry protects a party, even if a saved row was refused.
        registrationsPending = false;
    }
}
