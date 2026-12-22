using GameInterface.CoopSessionData;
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
internal class SavedPlayerPartyMatcher : ISavedPlayerPartyMatcher
{
    private readonly ICoopSessionProvider coopSessionProvider;

    public SavedPlayerPartyMatcher(ICoopSessionProvider coopSessionProvider)
    {
        this.coopSessionProvider = coopSessionProvider;
    }

    public bool IsSavedPlayerParty(MobileParty party)
    {
        var players = coopSessionProvider.PendingPlayerRegistrations;
        if (players == null) return false;

        var owner = party.LordPartyComponent?.Owner;
        if (owner == null) return false;

        // The saved party id can be stale. The owner's Hero_ id and short id both compact to its StringId.
        return players.Any(player => player != null &&
            RegistryIds.Compact(player.HeroId, typeof(Hero)) == owner.StringId);
    }
}
