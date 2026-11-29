using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade;

/// <summary>Owner side: the server loans the goods after the commission, so they only count as lost once they arrived.</summary>
internal interface IArtOfTradeLoanTracker
{
    void Await(Quest quest);

    bool IsAwaiting(Quest quest);

    void OnPartyGoodsAdded();
}

internal class ArtOfTradeLoanTracker : IArtOfTradeLoanTracker
{
    private readonly List<Quest> awaiting = new List<Quest>();

    public void Await(Quest quest)
    {
        if (!awaiting.Contains(quest)) awaiting.Add(quest);
    }

    public bool IsAwaiting(Quest quest)
    {
        OnPartyGoodsAdded();
        return awaiting.Contains(quest);
    }

    public void OnPartyGoodsAdded()
    {
        if (awaiting.Count == 0) return;
        awaiting.RemoveAll(quest => !quest.IsOngoing ||
            quest._soldCount + MobileParty.MainParty.ItemRoster.GetItemNumber(quest._selectedItemObject) >= quest._selectedItemObjectCount);
    }
}
