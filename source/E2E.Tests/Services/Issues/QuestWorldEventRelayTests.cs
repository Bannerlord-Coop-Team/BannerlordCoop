using E2E.Tests.Util;
using Common.Util;
using E2E.Tests.Environment;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Dispatch;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Tests.Utils;
using HarmonyLib;
using Helpers;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Issues;

/// <summary>Checks shared world-event routing and cached absent listeners.</summary>
public class QuestWorldEventRelayTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;

    public QuestWorldEventRelayTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        scenario = new QuestScenario(environment);
    }

    public void Dispose() => environment.Dispose();

    [Theory]
    [InlineData(MapEvent.BattleTypes.IsForcingSupplies, 1)]
    [InlineData(MapEvent.BattleTypes.IsForcingVolunteers, 1)]
    [InlineData(MapEvent.BattleTypes.FieldBattle, 0)]
    [InlineData(MapEvent.BattleTypes.Raid, 0)]
    public void OnlyCoercionMapEventsReachTheQuest(MapEvent.BattleTypes battleType, int expected)
    {
        scenario.Server.Call(() =>
        {
            var quest = AttachListenerQuest();
            var mapEvent = (MapEvent)RuntimeHelpers.GetUninitializedObject(typeof(MapEvent));
            mapEvent.SetBattleType(battleType);

            // Isolate the relay from unrelated dispatcher listeners that require a fully staged battle.
            typeof(QuestWorldEventRelayPatches).GetMethod("OnMapEventStartedPostfix", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object?[] { mapEvent, null, null });

            Assert.Equal(expected, quest.MapEvents);
        });
    }

    [Fact]
    public void GiverDeathRunsTheGiversListenerBeforeCancellationAndOtherQuestsOnce()
    {
        WithTwoQuests((quest, otherQuest, deathsAtCancellation) =>
        {
            CampaignEventDispatcher.Instance.OnHeroKilled(quest.QuestGiver, null,
                KillCharacterAction.KillCharacterActionDetail.DiedInBattle, false);

            Assert.Equal(1, otherQuest.Deaths);
            Assert.Equal(1, Assert.Single(deathsAtCancellation));
            Assert.Equal(1, quest.Deaths);
        });

        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetryCancelsAfterTheDeferredGiverListenerEvenIfItThrows(bool listenerThrows)
    {
        WithTwoQuests((quest, otherQuest, deathsAtCancellation) =>
        {
            quest.ThrowOnDeath = listenerThrows;
            var issue = quest.QuestGiver.Issue;
            var owner = scenario.Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            using (new AllowedThread()) owner.PartyBelongedTo = null;

            CampaignEventDispatcher.Instance.OnHeroKilled(quest.QuestGiver, null,
                KillCharacterAction.KillCharacterActionDetail.DiedInBattle, false);

            Assert.Equal(1, otherQuest.Deaths);
            Assert.Empty(deathsAtCancellation);
            Assert.Equal(0, quest.Deaths);
            Assert.True(scenario.Server.Resolve<IIssueCancellationCoordinator>().IsPending(issue));

            using (new AllowedThread()) owner.PartyBelongedTo = scenario.Server.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId);
            CampaignEventDispatcher.Instance.HourlyTick();

            Assert.False(quest.IsOngoing);
            Assert.Null(quest.QuestGiver.Issue);

            Assert.Equal(1, otherQuest.Deaths);
            Assert.Equal(1, Assert.Single(deathsAtCancellation));
            Assert.Equal(1, quest.Deaths);
        });

        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Fact]
    public void RetryEndsTheIssueWhenTheListenerThrowsAfterStoppingTheQuest()
    {
        WithTwoQuests((quest, _, deathsAtCancellation) =>
        {
            quest.ThrowOnFinalize = true;
            var owner = scenario.Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            using (new AllowedThread()) owner.PartyBelongedTo = null;
            CampaignEventDispatcher.Instance.OnHeroKilled(quest.QuestGiver, null,
                KillCharacterAction.KillCharacterActionDetail.DiedInBattle, false);

            using (new AllowedThread()) owner.PartyBelongedTo = scenario.Server.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId);
            CampaignEventDispatcher.Instance.HourlyTick();

            Assert.Equal(1, quest.Deaths);
            Assert.False(quest.IsOngoing);
            Assert.Empty(deathsAtCancellation);
            Assert.Null(quest.QuestGiver.Issue);
        });

        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    private void WithTwoQuests(Action<ListenerQuest, ListenerQuest, List<int>> test)
    {
        var otherGiverId = scenario.AddIssue();
        scenario.Server.Call(() =>
        {
            var quest = AttachListenerQuest();
            var otherGiver = scenario.Server.GetRegisteredObject<Hero>(otherGiverId);
            var otherQuest = new ListenerQuest(otherGiver, scenario.Server.GetRegisteredObject<Hero>(scenario.OtherHeroId));
            otherGiver.Issue.IssueQuest = otherQuest;
            Assert.True(scenario.Server.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                otherGiverId, otherGiver.Issue.StringId, QuestScenario.ControllerB));

            var deathsAtCancellation = new List<int>();
            CampaignEvents.OnQuestCompletedEvent.AddNonSerializedListener(this, (_, _) => deathsAtCancellation.Add(quest.Deaths));
            test(quest, otherQuest, deathsAtCancellation);
        }, new[] { AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.GetCharacterProperties)) });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CaptureRelayUsesTheOwnersRegisteredPartyOrNoPartyAndRestoresTheCaller(bool partyRegistered)
    {
        scenario.Server.Call(() =>
        {
            var quest = AttachListenerQuest();
            var owner = scenario.Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            var ownerParty = owner.PartyBelongedTo;
            var captor = scenario.Server.GetRegisteredObject<Hero>(scenario.OtherHeroId);
            var captorParty = captor.PartyBelongedTo;
            QuestScenario.CaptureOwner(scenario.Server, owner, captorParty, partyRegistered);

            using (new MainHeroSubstitutionScope(captor, captorParty))
            {
                CampaignEventDispatcher.Instance.OnHeroPrisonerTaken(captorParty.Party, owner);

                var call = Assert.Single(quest.Captures);
                Assert.Same(owner, call.Hero);
                Assert.Same(partyRegistered ? ownerParty : null, call.Party);
                Assert.Same(captor, Hero.MainHero);
                Assert.Same(captorParty, MobileParty.MainParty);
            }
        });
    }

    [Fact]
    public void MissingListenerIsRecordedAndSkippedOnSubsequentEvents()
    {
        scenario.Server.Call(() =>
        {
            AttachListenerQuest();
            var relay = scenario.Server.Resolve<IQuestEventRelay>();
            relay.Relay("AbsentListener", Type.EmptyTypes);
            relay.Relay("AbsentListener", Type.EmptyTypes);

            var missing = (ConcurrentDictionary<(Type, string), byte>)typeof(QuestEventRelay)
                .GetField("MissingListeners", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            Assert.True(missing.ContainsKey((typeof(ListenerQuest), "AbsentListener")));
        });
    }

    [Fact]
    public void MapEventStartedKeepsSharedAndRequiredNonForcingRelays()
    {
        scenario.Server.Call(() =>
        {
            var method = AccessTools.Method(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventStarted));
            var patches = Harmony.GetPatchInfo(method);

            Assert.Contains(patches.Postfixes, patch => patch.PatchMethod.DeclaringType?.Name == "QuestWorldEventRelayPatches");
            Assert.Contains(patches.Postfixes, patch => patch.PatchMethod.DeclaringType?.Name == "LadysKnightOutEventPatches");
            Assert.Contains(patches.Postfixes, patch => patch.PatchMethod.DeclaringType?.Name == "LesserNobleRevoltWorldEventPatches");
            Assert.DoesNotContain(patches.Postfixes, patch =>
                new[] { "MerchantOutlawsEventPatches", "VillageNeedsToolsWorldEventPatches" }
                    .Contains(patch.PatchMethod.DeclaringType?.Name));
        });
    }

    private ListenerQuest AttachListenerQuest()
    {
        Assert.True(scenario.Server.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var giver));
        Assert.True(scenario.Server.ObjectManager.TryGetObject<Hero>(scenario.OwnerHeroId, out var owner));
        Assert.True(scenario.Server.ObjectManager.TryGetObject<MobileParty>(scenario.OwnerPartyId, out var party));
        using (new AllowedThread()) owner.PartyBelongedTo = party;
        var quest = new ListenerQuest(giver, owner);
        giver.Issue.IssueQuest = quest;
        Assert.True(scenario.Server.Resolve<IIssueOwnershipRegistry>().TrySetOwner(scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
        return quest;
    }

    /// <summary>Records the exact owner context in which shared listeners execute.</summary>
    private sealed class ListenerQuest : UnstartedQuest
    {
        private readonly Hero expectedOwner;
        public bool ThrowOnFinalize { get; set; }
        public bool ThrowOnDeath { get; set; }
        public int Deaths { get; private set; }
        public int MapEvents { get; private set; }
        public List<(Hero Hero, MobileParty? Party)> Captures { get; } = new();

        public ListenerQuest(Hero giver, Hero expectedOwner) : base("relay_" + giver.Issue.StringId, giver) => this.expectedOwner = expectedOwner;

        private void OnHeroPrisonerTaken(PartyBase capturer, Hero prisoner)
        {
            Captures.Add((Hero.MainHero, MobileParty.MainParty));
        }

        private void OnHeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail, bool showNotification)
        {
            Assert.Same(expectedOwner, Hero.MainHero);
            Deaths++;
            if (ThrowOnFinalize) CompleteQuestWithCancel();
            if (ThrowOnDeath) throw new InvalidOperationException("Giver death listener failed");
        }

        public override void OnFinalize()
        {
            if (ThrowOnFinalize) throw new InvalidOperationException("Quest stopped before OnQuestCompleted");
        }

        private void OnMapEventStarted(MapEvent mapEvent, PartyBase attackerParty, PartyBase defenderParty)
        {
            Assert.Same(expectedOwner.PartyBelongedTo, MobileParty.MainParty);
            MapEvents++;
        }
    }
}
