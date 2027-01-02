using Common;
using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.ObjectSystem;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers;

/// <summary>
/// The server gives the owner's party the borrowed troops and grain, and refuses a player without room for them.
/// </summary>
internal class LandlordTrainingForRetainersQuestSolutionAcceptStrategy : IQuestSolutionAcceptStrategy, IQuestSolutionAcceptPrecondition
{
    private readonly IIssueOwnerResolver ownerResolver;

    public LandlordTrainingForRetainersQuestSolutionAcceptStrategy(IIssueOwnerResolver ownerResolver)
    {
        this.ownerResolver = ownerResolver;
    }

    // The shared accept check runs vanilla's party size check but ignores its result, so this one decides.
    // The caller applies the player's difficulty
    public bool CanAccept(IssueBase issue, Hero playerHero)
    {
        var party = playerHero.PartyBelongedTo;

        return party != null &&
            party.MemberRoster.TotalManCount + ((Issue)issue).BorrowedTroopCount <= party.Party.PartySizeLimit;
    }

    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public void Apply(IssueBase issue, byte[] captured)
    {
        if (ModInformation.IsClient || !(issue.IssueQuest is Quest quest))
        {
            return;
        }

        if (!ownerResolver.TryResolveOwnerHero(issue, out var ownerHero))
        {
            throw new InvalidOperationException($"{issue.StringId} was accepted without an owner to give the borrowed troops to");
        }

        var ownerParty = ownerHero.PartyBelongedTo;

        // The server's quest never ran QuestAcceptedConsequences, so its _questGivenChar is still null
        var recruit = MBObjectManager.Instance.GetObject<CharacterObject>(LandlordTrainingForRetainersTroopIds.Recruit);
        ownerParty.MemberRoster.AddToCounts(recruit, quest._borrowedTroopCount);
        ownerParty.ItemRoster.AddToCounts(DefaultItems.Grain, 3);
    }
}
