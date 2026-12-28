using GameInterface.Services.MobileParties.Extensions;
using SandBox.View.Map.Managers;
using SandBox.View.Map.Visuals;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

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

    /// <summary>Whether leaving this battle also removes the party from the siege camp.</summary>
    public static bool IsBesiegerLeavingBattle(this PartyBase party, bool breakSiege)
    {
        var battle = party.MapEvent;
        if (battle == null) return false;
        if (battle.IsSiegeAssault) return party.Side == BattleSideEnum.Attacker;

        // An assault can also report SiegeOutside when relief arrives, but its besiegers still attack.
        return breakSiege && party.Side == BattleSideEnum.Defender &&
            (battle.IsSallyOut || battle.Component is SiegeOutsideEventComponent);
    }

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
