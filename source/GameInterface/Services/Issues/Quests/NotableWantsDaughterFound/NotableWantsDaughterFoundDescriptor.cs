using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Issue = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssue;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;

/// <summary>Registers both solutions and releases the saved pair when quest patches are disabled.</summary>
internal sealed class NotableWantsDaughterFoundDescriptor : IQuestTypeDescriptor, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<NotableWantsDaughterFoundDescriptor>();
    private readonly IMessageBroker broker;

    public Type IssueType => typeof(Issue);
    public ICreationCaptureStrategy CreationCaptureStrategy { get; }
    public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
    public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy { get; }
    public IFinalizationProofStrategy FinalizationProofStrategy { get; }

    public NotableWantsDaughterFoundDescriptor(
        NotableWantsDaughterFoundCreationCaptureStrategy creation,
        NotableWantsDaughterFoundQuestSolutionAcceptStrategy quest,
        NotableWantsDaughterFoundAlternativeSolutionAcceptStrategy alternative,
        NotableWantsDaughterFoundFinalizationProofStrategy proof,
        IMessageBroker broker,
        IQuestFeatureFlag quests)
    {
        CreationCaptureStrategy = creation;
        QuestSolutionAcceptStrategy = quest;
        AlternativeSolutionAcceptStrategy = alternative;
        FinalizationProofStrategy = proof;
        this.broker = broker;

        // The purger needs the registry, so its CampaignReady subscription follows the descriptors.
        if (!quests.IsEnabled) broker.Subscribe<CampaignReady>(BeforePurge);
    }

    public void Dispose() => broker.Unsubscribe<CampaignReady>(BeforePurge);

    private void BeforePurge(MessagePayload<CampaignReady> payload)
    {
        if (ModInformation.IsClient || Campaign.Current?.IssueManager == null) return;

        foreach (var issue in Campaign.Current.IssueManager.Issues.Values.OfType<Issue>().ToList())
            if (issue.IssueQuest is Quest quest) RemoveHeroes(quest);
    }

    internal static void RemoveHeroes(Quest quest)
    {
        Remove(quest._rogueHero);
        Remove(quest._daughterHero);
    }

    // A failing death listener must not strand the other hero or stop the rest of the purge.
    private static void Remove(Hero hero)
    {
        if (hero?.IsAlive != true) return;
        try
        {
            KillCharacterAction.ApplyByRemove(hero);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Removing quest hero {hero} failed", hero.StringId);
        }
    }
}
