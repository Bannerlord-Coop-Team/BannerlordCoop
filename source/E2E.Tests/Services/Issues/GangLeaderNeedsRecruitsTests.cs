using Autofac;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;
using GameInterface.Services.Party;
using GameInterface.Services.Party.Messages;
using Helpers;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace E2E.Tests.Services.Issues;

public class GangLeaderNeedsRecruitsTests : IDisposable
{
    private const int RewardForTwoRecruitsAndAVeteran = 2350;

    private readonly E2ETestEnvironment testEnvironment;
    private readonly QuestScenario scenario;
    private readonly string recruitId;
    private readonly string veteranId;

    public GangLeaderNeedsRecruitsTests(ITestOutputHelper output)
    {
        testEnvironment = new E2ETestEnvironment(output);
        recruitId = testEnvironment.CreateRegisteredObject<CharacterObject>();
        veteranId = testEnvironment.CreateRegisteredObject<CharacterObject>();
        scenario = new QuestScenario(testEnvironment, giver => new Issue(giver));

        foreach (var instance in testEnvironment.Clients.Prepend(testEnvironment.Server))
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
                    Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
                    Get<Hero>(instance, scenario.NotableId).CharacterObject._basicName = new TextObject("Gang leader");
                    var recruit = Get<CharacterObject>(instance, recruitId);
                    recruit.UpgradeTargets = Array.Empty<CharacterObject>();
                    recruit.Level = 1;
                    var veteran = Get<CharacterObject>(instance, veteranId);
                    veteran.UpgradeTargets = Array.Empty<CharacterObject>();
                    veteran.Level = 15;
                    Get<Hero>(instance, scenario.OwnerHeroId)._partyBelongedTo = Get<MobileParty>(instance, scenario.OwnerPartyId);
                }
            });
        }
    }

    public void Dispose() => testEnvironment.Dispose();

    [Fact]
    public void AcceptCaptureForcesTheRequestedCountAndDueTime()
    {
        testEnvironment.Server.Call(() =>
        {
            var accepting = Uninitialized<Quest>();
            accepting._requestedRecruitCount = 14;
            accepting.QuestDueTime = CampaignTime.DaysFromNow(29f);
            var stale = Uninitialized<Quest>();
            stale._requestedRecruitCount = 1;
            stale.QuestDueTime = CampaignTime.Zero;
            var acceptingIssue = Uninitialized<Issue>();
            acceptingIssue.IssueQuest = accepting;
            var staleIssue = Uninitialized<Issue>();
            staleIssue.IssueQuest = stale;

            var strategy = Descriptor(testEnvironment.Server).QuestSolutionAcceptStrategy;
            strategy.Apply(staleIssue, strategy.Capture(acceptingIssue));

            Assert.Equal(14, stale._requestedRecruitCount);
            Assert.Equal(accepting.QuestDueTime, stale.QuestDueTime);
        });
    }

    [Fact]
    public void HandInCountsWhatTheServerCommitTookAndSendsTheServerCountToTheOwner()
    {
        scenario.Accept(scenario.ClientA);
        var serverQuest = (Quest)scenario.QuestOf(scenario.Server);
        var ownerQuest = (Quest)scenario.QuestOf(scenario.ClientA);
        scenario.Server.Call(() =>
        {
            serverQuest._questState = QuestBase.QuestStates.Ongoing;
            serverQuest._requestedRecruitCount = 3;
            var recruit = Get<CharacterObject>(scenario.Server, recruitId);
            var veteran = Get<CharacterObject>(scenario.Server, veteranId);
            Assert.True(recruit.Tier <= 1);
            Assert.InRange(veteran.Tier, 2, 3);
        });
        GiveServerOwnerRecruits((recruitId, 2), (veteranId, 1));

        scenario.ClientA.Call(() =>
        {
            ownerQuest._questState = QuestBase.QuestStates.Ongoing;
            ownerQuest._requestedRecruitCount = 10;
            ownerQuest._questProgressLogTest = new JournalLog(CampaignTime.Now, TextObject.GetEmpty(), new TextObject("Delivered Recruits"), 0, 10);
        });

        SendHandOverCommit(ownerQuest, (recruitId, 2), (veteranId, 1));

        scenario.Server.Call(() =>
        {
            var roster = Get<MobileParty>(scenario.Server, scenario.OwnerPartyId).MemberRoster;
            Assert.Equal(0, roster.GetTroopCount(Get<CharacterObject>(scenario.Server, recruitId)));
            Assert.Equal(0, roster.GetTroopCount(Get<CharacterObject>(scenario.Server, veteranId)));
            Assert.Equal(3, serverQuest._deliveredRecruitCount);
            Assert.Equal(RewardForTwoRecruitsAndAVeteran, serverQuest._rewardGold);
            Assert.True(serverQuest._playerReachedRequestedAmount);
        });

        var progress = Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>());
        Assert.Equal(3, progress.Delivered);
        scenario.ClientA.Call(() =>
        {
            Assert.Equal(3, ownerQuest._deliveredRecruitCount);
            Assert.Equal(RewardForTwoRecruitsAndAVeteran, ownerQuest._rewardGold);
            Assert.True(ownerQuest._playerReachedRequestedAmount);
            Assert.Equal(3, ownerQuest._questProgressLogTest.CurrentProgress);
        });
    }

    [Fact]
    public void ARefusedOwnerCommitSendsTheServerCountOnceAndALaterCommitCountsNothing()
    {
        scenario.Accept(scenario.ClientA);
        var serverQuest = (Quest)scenario.QuestOf(scenario.Server);
        var ownerQuest = (Quest)scenario.QuestOf(scenario.ClientA);
        scenario.Server.Call(() => serverQuest._questState = QuestBase.QuestStates.Ongoing);
        scenario.ClientA.Call(() =>
        {
            ownerQuest._questState = QuestBase.QuestStates.Ongoing;
            ownerQuest._requestedRecruitCount = 10;
            ownerQuest._questProgressLogTest = new JournalLog(CampaignTime.Now, TextObject.GetEmpty(), new TextObject("Delivered Recruits"), 0, 10);
        });

        Assert.Equal(0, ServerOwnerTroopCount(recruitId));

        SendHandOverCommit(ownerQuest, (recruitId, 2));

        Assert.Equal(0, Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>()).Delivered);
        scenario.ClientA.Call(() => Assert.Equal(0, ownerQuest._deliveredRecruitCount));

        GiveServerOwnerRecruits((recruitId, 2));

        SendHandOverCommit(doneClickedQuest: null, (recruitId, 2));

        Assert.Equal(0, ServerOwnerTroopCount(recruitId));
        scenario.Server.Call(() => Assert.Equal(0, serverQuest._deliveredRecruitCount));
        Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>());
    }

    [Fact]
    public void PaymentPaysTheServerRewardAndSucceedsWhenTheServerCountedTheRequestedRecruits()
    {
        scenario.Accept(scenario.ClientA);

        var goldGained = RunPaidBranch((Quest)scenario.QuestOf(scenario.Server), delivered: 3, reached: true);

        Assert.Equal(RewardForTwoRecruitsAndAVeteran, goldGained);
        Assert.Equal(IssueOutcome.QuestSuccess, Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Empty(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>());
    }

    [Fact]
    public void ARefusedPaymentPaysNothingAndSendsTheServerCount()
    {
        scenario.Accept(scenario.ClientA);

        var goldGained = RunPaidBranch((Quest)scenario.QuestOf(scenario.Server), delivered: 2, reached: false);

        Assert.Equal(0, goldGained);
        Assert.Empty(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        var progress = Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>());
        Assert.Equal(2, progress.Delivered);
        Assert.False(progress.ReachedRequestedAmount);
    }

    [Theory]
    [InlineData(3, IssueOutcome.QuestSuccess, RewardForTwoRecruitsAndAVeteran)]
    [InlineData(2, IssueOutcome.QuestTimeOut, 0)]
    public void TimeoutSucceedsOnlyWhenTheServerCountedTheRequestedRecruits(int delivered, IssueOutcome expected, int expectedGold)
    {
        scenario.Accept(scenario.ClientA);
        var serverQuest = (Quest)scenario.QuestOf(scenario.Server);
        var goldBefore = 0;
        var goldAfter = 0;
        scenario.Server.Call(() =>
        {
            serverQuest._questState = QuestBase.QuestStates.Ongoing;
            serverQuest._requestedRecruitCount = 3;
            serverQuest._deliveredRecruitCount = delivered;
            serverQuest._rewardGold = RewardForTwoRecruitsAndAVeteran;
            var owner = Get<Hero>(scenario.Server, scenario.OwnerHeroId);
            goldBefore = owner.Gold;
            using (new MainHeroSubstitutionScope(owner, owner.PartyBelongedTo))
            {
                serverQuest.CompleteQuestWithTimeOut();
            }
            goldAfter = owner.Gold;
        });
        testEnvironment.FlushCoalescer();

        Assert.Equal(expectedGold, goldAfter - goldBefore);
        Assert.Equal(expected, Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    private void SendHandOverCommit(Quest? doneClickedQuest, params (string TroopId, int Count)[] troops)
    {
        scenario.ClientA.Call(() =>
        {
            var handedIn = TroopRoster.CreateDummyTroopRoster();
            var leftAfter = TroopRoster.CreateDummyTroopRoster();
            var rightBefore = TroopRoster.CreateDummyTroopRoster();
            foreach (var (troopId, count) in troops)
            {
                var troop = Get<CharacterObject>(scenario.ClientA, troopId);
                handedIn.AddToCounts(troop, count);
                leftAfter.AddToCounts(troop, count);
                rightBefore.AddToCounts(troop, count);
            }

            if (doneClickedQuest != null)
            {
                Assert.True(doneClickedQuest.DoneClicked(handedIn, leftPrisonRoster: null, rightMemberRoster: null,
                    rightPrisonRoster: null, takenPrisonerRoster: null, releasedPrisonerRoster: null, isForced: false,
                    leftParty: null, rightParty: null));
            }

            scenario.ClientA.Container.Resolve<IPartyCommitHandIn>().Take(out var handInIssueOwnerId, out var handInIssueId);
            var owner = Get<Hero>(scenario.ClientA, scenario.OwnerHeroId);
            scenario.ClientA.SimulateMessage(this, new PartyDoneLogicAttempted(
                owner,
                new FlattenedTroopRoster(4),
                new FlattenedTroopRoster(4),
                new FlattenedTroopRoster(4),
                leftAfter,
                TroopRoster.CreateDummyTroopRoster(),
                TroopRoster.CreateDummyTroopRoster(),
                TroopRoster.CreateDummyTroopRoster(),
                TroopRoster.CreateDummyTroopRoster(),
                TroopRoster.CreateDummyTroopRoster(),
                rightBefore,
                TroopRoster.CreateDummyTroopRoster(),
                Get<MobileParty>(scenario.ClientA, scenario.OwnerPartyId).ItemRoster,
                new List<Tuple<CharacterObject, CharacterObject, int>>(),
                leftParty: null,
                partyGoldChangeAmount: 0,
                partyInfluenceChangeAmount: 0,
                partyMoraleChangeAmount: 0,
                doNotApplyGoldTransactions: true,
                PartyScreenHelper.PartyScreenMode.TroopsManage,
                handInIssueOwnerId: handInIssueOwnerId,
                handInIssueId: handInIssueId));
        });
        testEnvironment.FlushCoalescer();
    }

    private void GiveServerOwnerRecruits(params (string TroopId, int Count)[] troops)
    {
        scenario.Server.Call(() =>
        {
            using (new AllowedThread())
            {
                var roster = Get<MobileParty>(scenario.Server, scenario.OwnerPartyId).MemberRoster;
                foreach (var (troopId, count) in troops)
                {
                    roster.AddToCounts(Get<CharacterObject>(scenario.Server, troopId), count);
                }
            }
        });
    }

    private int ServerOwnerTroopCount(string troopId)
    {
        var count = 0;
        scenario.Server.Call(() => count = Get<MobileParty>(scenario.Server, scenario.OwnerPartyId).MemberRoster.GetTroopCount(Get<CharacterObject>(scenario.Server, troopId)));
        return count;
    }

    private int RunPaidBranch(Quest serverQuest, int delivered, bool reached)
    {
        var goldBefore = 0;
        var goldAfter = 0;
        scenario.Server.Call(() =>
        {
            serverQuest._questState = QuestBase.QuestStates.Ongoing;
            serverQuest._requestedRecruitCount = 3;
            serverQuest._deliveredRecruitCount = delivered;
            serverQuest._rewardGold = RewardForTwoRecruitsAndAVeteran;
            serverQuest._playerReachedRequestedAmount = reached;
            var owner = Get<Hero>(scenario.Server, scenario.OwnerHeroId);
            goldBefore = owner.Gold;
            using (new MainHeroSubstitutionScope(owner, owner.PartyBelongedTo))
            {
                Assert.True(Descriptor(scenario.Server).FinalizationProofStrategy.TryRunBranch(serverQuest, (byte)GangLeaderNeedsRecruitsBranch.Paid));
            }
            goldAfter = owner.Gold;
        });
        testEnvironment.FlushCoalescer();
        return goldAfter - goldBefore;
    }

    private static IQuestTypeDescriptor Descriptor(EnvironmentInstance instance)
    {
        IQuestTypeDescriptor descriptor = null!;
        instance.Call(() => Assert.True(instance.Container.Resolve<IQuestTypeRegistry>().TryGetByName("GangLeaderNeedsRecruitsIssue", out descriptor)));
        return descriptor;
    }

    private static T Uninitialized<T>() where T : class =>
        (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static T Get<T>(EnvironmentInstance instance, string id) where T : class =>
        instance.GetRegisteredObject<T>(id);
}
