using GameInterface.Services.MobileParties.Extensions;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.MapEvents;

internal static class RaidAiInterventionSuppression
{
    public static bool ShouldSuppressParty(MapEventSide side, PartyBase party)
    {
        var mobileParty = party?.MobileParty;
        if (!IsSuppressibleAiParty(mobileParty))
            return false;

        return side?.MapEvent?.IsRaidAiInterventionSuppressed() == true;
    }

    public static bool ShouldSuppressEncounter(PartyBase attackerParty, PartyBase defenderParty)
    {
        return TrySuppressPartyAgainstTarget(attackerParty?.MobileParty, defenderParty) ||
               TrySuppressPartyAgainstTarget(defenderParty?.MobileParty, attackerParty);
    }

    public static bool ShouldSuppressSettlementEncounter(MobileParty party, Settlement settlement)
    {
        if (!IsSuppressibleAiParty(party))
            return false;

        if (!IsSuppressedRaidTarget(settlement))
            return false;

        BattleJoinRefusal.Hold(party);
        return true;
    }

    public static bool ShouldSuppressMobilePartyEncounter(MobileParty party)
    {
        if (!IsSuppressibleAiParty(party))
            return false;

        if (IsSuppressedRaidTarget(party.ShortTermTargetParty?.Party) ||
            IsSuppressedRaidTarget(party.ShortTermTargetSettlement))
        {
            BattleJoinRefusal.Hold(party);
            return true;
        }

        var interactable = party.Ai?.AiBehaviorInteractable;
        if (interactable is PartyBase targetParty && IsSuppressedRaidTarget(targetParty))
        {
            BattleJoinRefusal.Hold(party);
            return true;
        }

        return false;
    }

    public static void SuppressJoinedDefenders(MapEvent mapEvent)
    {
        if (!mapEvent.IsRaidAiInterventionSuppressed())
            return;

        var defenderSide = mapEvent.DefenderSide;
        if (defenderSide == null)
            return;

        var joinedDefenders = defenderSide.Parties.ToArray();
        foreach (var mapEventParty in joinedDefenders)
        {
            var party = mapEventParty?.Party;
            if (!defenderSide._battleParties.Contains(mapEventParty) ||
                !ShouldSuppressParty(defenderSide, party))
                continue;

            defenderSide.RemovePartyInternal(party);
            BattleJoinRefusal.Release(defenderSide, party);
        }
    }

    private static bool TrySuppressPartyAgainstTarget(MobileParty party, PartyBase target)
    {
        if (!IsSuppressibleAiParty(party))
            return false;

        if (!IsSuppressedRaidTarget(target))
            return false;

        BattleJoinRefusal.Hold(party);
        return true;
    }

    private static bool IsSuppressibleAiParty(MobileParty party)
    {
        return !MapEventConfig.AllowRaidAiIntervention &&
               party != null &&
               !party.IsPlayerParty();
    }

    private static bool IsSuppressedRaidTarget(PartyBase party)
    {
        if (party == null)
            return false;

        if (party.MapEvent?.IsRaidAiInterventionSuppressed() == true)
            return true;

        if (party.MobileParty?.MapEvent?.IsRaidAiInterventionSuppressed() == true)
            return true;

        return IsSuppressedRaidTarget(party.Settlement);
    }

    private static bool IsSuppressedRaidTarget(Settlement settlement)
    {
        return settlement?.Party?.MapEvent?.IsRaidAiInterventionSuppressed() == true;
    }
}
