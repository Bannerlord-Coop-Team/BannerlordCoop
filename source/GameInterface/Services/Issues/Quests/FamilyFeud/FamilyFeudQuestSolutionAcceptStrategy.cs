using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Locations.Conversations.Handlers;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud;

/// <summary>The accept coordinator supplies the server's culprit, difficulty and deadline before the offer runs.</summary>
internal sealed class FamilyFeudQuestSolutionAcceptStrategy : IQuestHeroAcceptStrategy, ILocationConversationRestriction, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<FamilyFeudQuestSolutionAcceptStrategy>();
    private readonly IMessageBroker broker;
    private readonly IIssueOwnerResolver owners;

    public FamilyFeudQuestSolutionAcceptStrategy(IMessageBroker broker, IQuestFeatureFlag feature, IIssueOwnerResolver owners)
    {
        this.broker = broker;
        this.owners = owners;
        // The purger needs the registry, which constructs the descriptors before the purger subscribes.
        if (!feature.IsEnabled) broker.Subscribe<CampaignReady>(BeforePurge);
    }

    public void Dispose() => broker.Unsubscribe<CampaignReady>(BeforePurge);

    public bool Allows(Hero target, string controllerId)
    {
        // Until pickup, the ordinary wanderer dialogue would let a visitor hire the culprit.
        if (!target.IsWanderer) return true;
        foreach (var issue in Campaign.Current.IssueManager.Issues.Values)
        {
            if (issue.IssueQuest is Quest quest && !quest._culpritJoinedPlayerParty && quest._culprit == target)
                return owners.TryGetOwnerControllerId(issue, out var owner) && owner == controllerId;
        }
        return true;
    }

    public Hero[] GetCreatedHeroes(QuestBase quest) => new[] { ((Quest)quest)._culprit };

    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public void Apply(IssueBase issue, byte[] captured) { }

    private void BeforePurge(MessagePayload<CampaignReady> payload)
    {
        if (ModInformation.IsClient || Campaign.Current?.IssueManager == null) return;

        // With quest patches off, IssueFinalized drops the saved quest without calling OnFinalize.
        foreach (var issue in Campaign.Current.IssueManager.Issues.Values.ToArray())
        {
            if (issue.IssueQuest is not Quest quest) continue;
            try
            {
                quest._questState = QuestBase.QuestStates.Finalized;
                RemoveCulprit(quest);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Removing the culprit of {quest} before dismissal failed", quest.StringId);
            }
        }
    }

    internal static void RemoveCulprit(Quest quest)
    {
        // The player registration may already be gone. Use the saved companion's actual clan and party.
        var culprit = quest._culprit;
        if (culprit.IsPrisoner) EndCaptivityAction.ApplyByEscape(culprit, null, showNotification: false);
        if (culprit.CompanionOf != null) RemoveCompanionAction.ApplyAfterQuest(culprit.CompanionOf, culprit);
        if (!culprit.IsAlive) return;
        culprit.Clan = null;
        KillCharacterAction.ApplyByRemove(culprit);
    }
}
