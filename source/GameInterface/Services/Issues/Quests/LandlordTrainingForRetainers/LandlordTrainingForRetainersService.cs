using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers;

/// <summary>
/// The server's side of the borrowed troops a Train Troops quest leaves in parties when it or its issue ends.
/// </summary>
internal interface ILandlordTrainingForRetainersService
{
    // Server: vanilla's OnCanceled for the owner's party
    void TakeTroopsBack(Quest quest, MobileParty ownerParty);

    // Server: vanilla's OnFinalize, without the parties of the other players who are still training troops
    void FinalizeTroops(Quest quest);

    // Server: takes the borrowed troops back when the issue is dismissed while its quest still runs
    void DismissTroops(IssueBase issue);

    // Server: runs the cleanups that waited for a battle
    void CleanAfterBattle();
}

internal class LandlordTrainingForRetainersService : ILandlordTrainingForRetainersService
{
    private static readonly ILogger Logger = LogManager.GetLogger<LandlordTrainingForRetainersService>();

    private readonly IIssueOwnerResolver ownerResolver;
    private readonly LandlordTrainingForRetainersFinalizationProofStrategy proof;
    // The fighting parties that still hold an ended quest's borrowed troops, and whether that quest takes them back
    private readonly Dictionary<MobileParty, (Quest Quest, bool TakeBack)> waitingParties = new();

    public LandlordTrainingForRetainersService(IIssueOwnerResolver ownerResolver, LandlordTrainingForRetainersFinalizationProofStrategy proof)
    {
        this.ownerResolver = ownerResolver;
        this.proof = proof;
    }

    public void TakeTroopsBack(Quest quest, MobileParty ownerParty) =>
        Clean(quest, PartiesToClean(quest).Where(party => party == ownerParty), takeBack: true);

    public void FinalizeTroops(Quest quest) => Clean(quest, PartiesToClean(quest), takeBack: false);

    public void DismissTroops(IssueBase issue)
    {
        if (!(issue.IssueQuest is Quest quest) || !quest.IsOngoing)
        {
            return;
        }

        // Nobody ends the quest as its owner here, so what vanilla's cancel takes from the owner's party is taken from every party
        Clean(quest, PartiesToClean(quest), takeBack: true);
    }

    public void CleanAfterBattle()
    {
        foreach (var waiting in waitingParties.Where(waiting => waiting.Key.MapEvent == null).ToList())
        {
            var (quest, takeBack) = waiting.Value;
            waitingParties.Remove(waiting.Key);

            // One failed cleanup must not keep the others from running
            try
            {
                Clean(quest, PartiesToClean(quest).Where(party => party == waiting.Key), takeBack);
                // The battle can have moved some of them into another party, as prisoners
                FinalizeTroops(quest);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Could not clean {party} after its battle", waiting.Key.StringId);
            }
        }
    }

    // A battle keeps its own list of the troops in it and fails on one that left the party, so a fighting party is cleaned after it
    private void Clean(Quest quest, IEnumerable<MobileParty> parties, bool takeBack)
    {
        proof.SetTroopTypes(quest);

        foreach (var party in parties)
        {
            if (waitingParties.ContainsKey(party))
            {
                continue;
            }

            if (party.MapEvent != null && HasBorrowedTroops(quest, party))
            {
                waitingParties.Add(party, (quest, takeBack));
                continue;
            }

            if (takeBack)
            {
                quest.RemoveBorrowedTroopsFromParty(party.Party);
            }
            quest.TurnRemainingQuestTroopsIntoNormalTroops(party.Party);
        }
    }

    private static bool HasBorrowedTroops(Quest quest, MobileParty party) =>
        party.MemberRoster.GetTroopCount(quest._questGivenChar) + party.MemberRoster.GetTroopCount(quest._questTargetChar) > 0;

    // Every Train Troops quest lends the same two troop types, so the owner of another running quest keeps theirs,
    // and a party that waits for its battle is left to the quest it waits for
    private List<MobileParty> PartiesToClean(Quest quest)
    {
        var otherOwnerParties = new HashSet<MobileParty>(waitingParties.Where(waiting => waiting.Value.Quest != quest).Select(waiting => waiting.Key));

        foreach (var issue in Campaign.Current.IssueManager.Issues.Values)
        {
            if (issue.IssueQuest is Quest other && other != quest && other.IsOngoing &&
                ownerResolver.TryResolveOwnerParty(issue, out var ownerParty))
            {
                otherOwnerParties.Add(ownerParty);
            }
        }

        return MobileParty.All.Where(party => !party.IsMilitia && !otherOwnerParties.Contains(party)).ToList();
    }
}
