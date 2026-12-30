using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Issues;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Issues;

/// <summary>Stages a due alternative mission and checks that its failed outcome ends exactly once.</summary>
internal sealed class DueTroopMission : IDisposable
{
    internal static readonly MethodBase TroopReturnMethod =
        AccessTools.Method(typeof(IssueManager), nameof(IssueManager.MakeAlternativeTroopsReturn));

    private readonly List<IssueBase.IssueUpdateDetails> updates = new();
    private bool listeningForUpdates;

    internal E2ETestEnvironment Environment { get; }
    internal QuestScenario Scenario { get; }
    internal string CompanionId { get; }
    internal string TroopId { get; }
    internal IReadOnlyList<IssueBase.IssueUpdateDetails> Updates => updates;

    private IEnumerable<EnvironmentInstance> Instances => Environment.Clients.Prepend(Environment.Server);

    public DueTroopMission(ITestOutputHelper output)
    {
        Environment = new E2ETestEnvironment(output);
        Scenario = new QuestScenario(Environment);
        CompanionId = Environment.CreateRegisteredObject<Hero>();
        TroopId = Environment.CreateRegisteredObject<CharacterObject>();
        Scenario.SendTroops(CompanionId, TroopId);
        Scenario.Server.Call(() =>
        {
            // Set to fail and due back already, only the server's daily tick reads these
            var issue = Scenario.Server.GetRegisteredObject<Hero>(Scenario.NotableId).Issue;
            issue._failureChance = 1f;
            issue.AlternativeSolutionReturnTimeForTroops = CampaignTime.DaysFromNow(-1f);
        });
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
                    Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
                }
            });
        }
    }

    public void Dispose() => Environment.Dispose();

    // Register after any test-specific listeners so the update is recorded before a listener throws.
    internal void ListenForUpdates()
    {
        if (listeningForUpdates) return;

        CampaignEvents.OnIssueUpdatedEvent.AddNonSerializedListener(this, (_, detail, _) => updates.Add(detail));
        listeningForUpdates = true;
    }

    internal void AssertEndedOnce()
    {
        Assert.Equal(IssueBase.IssueUpdateDetails.SentTroopsFailedQuest, Assert.Single(updates));
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                Assert.Null(instance.GetRegisteredObject<Hero>(Scenario.NotableId).Issue);
                Assert.False(instance.Resolve<IIssueOwnershipRegistry>().TryGetOwner(Scenario.NotableId, QuestScenario.IssueId, out _));
            });
        }
        Assert.Equal(IssueOutcome.AlternativeSolution,
            Assert.Single(Scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal(IssueBase.IssueUpdateDetails.SentTroopsFailedQuest,
            Assert.Single(Scenario.Server.NetworkSentMessages.GetMessages<NetworkAlternativeSolutionJournal>()).Ending);
    }
}
