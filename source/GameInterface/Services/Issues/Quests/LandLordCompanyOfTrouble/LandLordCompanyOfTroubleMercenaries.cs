using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordCompanyOfTroubleIssueBehavior.LandLordCompanyOfTroubleIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandLordCompanyOfTrouble;

/// <summary>
/// Finds the Company of Trouble mercenaries in the local main party and outside it.
/// </summary>
internal interface ILandLordCompanyOfTroubleMercenaries
{
    // Whether a party other than the local main party carries company mercenaries, a hostile company or another player's
    bool CarriesCompanyMercenaries(MobileParty party);

    // Whether the quest's mercenaries are still in the local main party
    bool MainPartyHasMercenaries(Quest quest);
}

internal class LandLordCompanyOfTroubleMercenaries : ILandLordCompanyOfTroubleMercenaries
{
    public bool MainPartyHasMercenaries(Quest quest)
    {
        return MobileParty.MainParty.MemberRoster.Contains(quest._troubleCharacterObject);
    }

    public bool CarriesCompanyMercenaries(MobileParty party)
    {
        if (party == null || party == MobileParty.MainParty)
        {
            return false;
        }

        foreach (var element in party.MemberRoster.GetTroopRoster())
        {
            if (element.Character.StringId == Quest.TroubleCharacterObjectStringId)
            {
                return true;
            }
        }

        return false;
    }
}
