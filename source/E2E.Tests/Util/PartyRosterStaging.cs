using GameInterface.Services.MapEvents.Extensions;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace E2E.Tests.Util;

/// <summary>Stages a party's troops for a battle test, in the calling instance's scope.</summary>
internal static class PartyRosterStaging
{
    /// <summary>Replaces the party's troops with one troop type, also in the battle the party is in.</summary>
    /// <param name="wounded">How many of <paramref name="count"/> are wounded.</param>
    public static void SetTroops(PartyBase party, CharacterObject troop, int count, int wounded = 0)
    {
        party.MemberRoster.Clear();
        party.MemberRoster.AddToCounts(troop, count, woundedCount: wounded);
        party.MapEvent?.FindMapEventParty(party)?.Update();
    }
}
