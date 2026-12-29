using System.Collections.Generic;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade;

/// <summary>Whether the goods were loaned on commission, and on the owner's side whether the server's loan arrived yet.</summary>
internal interface IArtOfTradeLoanTracker
{
    bool IsCommissioned(Quest quest);

    void Await(Quest quest);

    bool IsAwaiting(Quest quest);

    void RemoveArrived();
}

internal class ArtOfTradeLoanTracker : IArtOfTradeLoanTracker
{
    private readonly List<Quest> awaiting = new List<Quest>();

    // The sold log tells a commission from an open offer: vanilla sets it on the owner, the commission branch binds it on the server
    public bool IsCommissioned(Quest quest) => quest._soldItemAmountLog != null;

    public void Await(Quest quest)
    {
        if (!awaiting.Contains(quest)) awaiting.Add(quest);
    }

    public bool IsAwaiting(Quest quest) => awaiting.Contains(quest);

    public void RemoveArrived() => awaiting.RemoveAll(quest => !quest.IsOngoing || !quest.CheckIfPlayerLostItem());
}
