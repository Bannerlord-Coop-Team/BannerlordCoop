using GameInterface.Services.MobileParties.Extensions;
using SandBox.View.Map.Managers;
using SandBox.View.Map.Visuals;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.PartyBases.Extensions;

public static class PartyBaseExtensions
{
    public static MobilePartyVisual GetPartyVisual(this PartyBase partyBase)
    {
        if (partyBase == null) return null;

        if (MobilePartyVisualManager.Current == null) return null;

        return MobilePartyVisualManager.Current._partiesAndVisuals.TryGetValue(partyBase, out var partyVisual) ? partyVisual : null;
    }

    public static bool IsPlayerParty(this PartyBase party)
    {
        if (party?.MobileParty == null) return false;

        return party.MobileParty.IsPlayerParty();
    }

    /// <summary>The mobile party and the parties attached to it, which come into its battles with it.</summary>
    public static IEnumerable<PartyBase> WithAttachedParties(this PartyBase leader)
        => leader.MobileParty.AttachedParties.Select(party => party.Party).Append(leader);

    public static string GetPartyName(this PartyBase party)
    {
        if (party == null)
            return "<null>";

        if (party.MobileParty != null)
            return party.MobileParty.StringId ?? party.MobileParty.Name?.ToString() ?? "<mobile-party>";

        if (party.Settlement != null)
            return party.Settlement.StringId ?? party.Settlement.Name?.ToString() ?? "<settlement>";

        return party.ToString();
    }
}
