using Common;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Spawns the escort once without starting the server's quest listeners.</summary>
internal class LandlordNeedsAccessToVillageCommonsQuestSolutionAcceptStrategy : IQuestSolutionAcceptStrategy
{
    private readonly IIssueOwnerResolver owners;
    private readonly IVillageCommonsParties parties;
    private readonly QuestPartyCleanup cleanup;

    public LandlordNeedsAccessToVillageCommonsQuestSolutionAcceptStrategy(IIssueOwnerResolver owners,
        IVillageCommonsParties parties, QuestPartyCleanup cleanup)
    {
        this.owners = owners;
        this.parties = parties;
        this.cleanup = cleanup;
    }

    // GenerateIssueQuest derives both party sizes and reward gold from the shared IssueDifficultyOverride.
    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public void Apply(IssueBase issue, byte[] captured)
    {
        if (ModInformation.IsClient || !(issue.IssueQuest is Quest quest)) return;
        if (!owners.TryResolveOwnerHero(issue, out var owner) || owner.PartyBelongedTo == null)
            throw new InvalidOperationException("The escort owner has no party");

        using (new MainHeroSubstitutionScope(owner, owner.PartyBelongedTo))
        {
            // The shared check tolerates NotEnoughTroops for sent troops. A direct escort still needs ten.
            if (!issue.CanPlayerTakeQuestConditions(issue.IssueOwner, out _, out _, out _, out _))
                throw new InvalidOperationException("The owner can no longer escort the herdsmen");

            try
            {
                quest.SpawnHerdersParty();
                cleanup.Track(quest._herdersMobileParty);
                parties.Send(quest);
            }
            catch
            {
                quest.OnFinalize();
                throw;
            }
        }
    }
}
