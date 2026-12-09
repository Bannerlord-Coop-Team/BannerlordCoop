using Autofac;
using Common.Messaging;
using Common.Network;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;
using GameInterface.Services.MapEventParties;
using GameInterface.Services.Party.Data;
using GameInterface.Services.Party.Messages;
using GameInterface.Services.TroopRosters.Data;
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
    private const int StartingRewardGold = 2000;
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
        });

        scenario.ClientA.Call(() =>
        {
            ownerQuest._questState = QuestBase.QuestStates.Ongoing;
            ownerQuest._requestedRecruitCount = 10;
            ownerQuest._questProgressLogTest = new JournalLog(CampaignTime.Now, TextObject.GetEmpty(), new TextObject("Delivered Recruits"), 0, 10);
            var handedIn = TroopRoster.CreateDummyTroopRoster();
            handedIn.AddToCounts(Get<CharacterObject>(scenario.ClientA, recruitId), 2);
            handedIn.AddToCounts(Get<CharacterObject>(scenario.ClientA, veteranId), 1);
            Assert.True(ownerQuest.DoneClicked(handedIn, null, null, null, null, null, false, null, null));
        });

        Assert.Single(scenario.ClientA.NetworkSentMessages.GetMessages<RequestGangRecruitsHandIn>());

        scenario.Server.Call(() =>
        {
            var recruit = Get<CharacterObject>(scenario.Server, recruitId);
            var veteran = Get<CharacterObject>(scenario.Server, veteranId);
            Assert.True(recruit.Tier <= 1);
            Assert.InRange(veteran.Tier, 2, 3);
            Assert.True(scenario.Server.ObjectManager.TryGetHandle(recruit, out var recruitHandle));
            Assert.True(scenario.Server.ObjectManager.TryGetHandle(veteran, out var veteranHandle));
            var delta = new TroopRosterData(new[]
            {
                new TroopRosterElementData(recruitHandle, 2, 0, 0),
                new TroopRosterElementData(veteranHandle, 1, 0, 0),
            });
            scenario.Server.Resolve<IMessageBroker>().Publish(this, new PartyDoneLogicApplied(scenario.ClientA.NetPeer,
                PartyScreenHelper.PartyScreenMode.TroopsManage, delta, scenario.OwnerHeroId));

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
    public void ACommitWithoutAHandInRequestCountsNothing()
    {
        scenario.Accept(scenario.ClientA);
        var serverQuest = (Quest)scenario.QuestOf(scenario.Server);
        scenario.Server.Call(() =>
        {
            serverQuest._questState = QuestBase.QuestStates.Ongoing;
            Assert.True(scenario.Server.ObjectManager.TryGetHandle(Get<CharacterObject>(scenario.Server, recruitId), out var handle));
            scenario.Server.Resolve<IMessageBroker>().Publish(this, new PartyDoneLogicApplied(scenario.ClientA.NetPeer,
                PartyScreenHelper.PartyScreenMode.TroopsManage,
                new TroopRosterData(new[] { new TroopRosterElementData(handle, 2, 0, 0) }), scenario.OwnerHeroId));

            Assert.Equal(0, serverQuest._deliveredRecruitCount);
            Assert.Equal(StartingRewardGold, serverQuest._rewardGold);
        });

        Assert.Empty(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>());
    }

    [Fact]
    public void ARefusedCommitSendsTheServerCountBackAndClearsTheHandIn()
    {
        scenario.Accept(scenario.ClientA);
        var serverQuest = (Quest)scenario.QuestOf(scenario.Server);
        var ownerQuest = (Quest)scenario.QuestOf(scenario.ClientA);
        scenario.Server.Call(() => serverQuest._questState = QuestBase.QuestStates.Ongoing);
        scenario.ClientA.Call(() =>
        {
            ownerQuest._deliveredRecruitCount = 2;
            scenario.ClientA.Resolve<IGangRecruitsHandInRequester>().RequestHandIn(ownerQuest);
        });

        scenario.Server.Call(() =>
        {
            var broker = scenario.Server.Resolve<IMessageBroker>();
            broker.Publish(this, new PartyDoneLogicRejected(scenario.ClientA.NetPeer));
            Assert.True(scenario.Server.ObjectManager.TryGetHandle(Get<CharacterObject>(scenario.Server, recruitId), out var handle));
            broker.Publish(this, new PartyDoneLogicApplied(scenario.ClientA.NetPeer,
                PartyScreenHelper.PartyScreenMode.TroopsManage,
                new TroopRosterData(new[] { new TroopRosterElementData(handle, 2, 0, 0) }), scenario.OwnerHeroId));

            Assert.Equal(0, serverQuest._deliveredRecruitCount);
        });

        Assert.Equal(0, Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>()).Delivered);
        scenario.ClientA.Call(() => Assert.Equal(0, ownerQuest._deliveredRecruitCount));
    }

    [Fact]
    public void ARefusedOwnerCommitSendsTheServerCountOnceAndALaterCommitCountsNothing()
    {
        scenario.Accept(scenario.ClientA);
        var serverQuest = (Quest)scenario.QuestOf(scenario.Server);
        var ownerQuest = (Quest)scenario.QuestOf(scenario.ClientA);
        uint recruitHandle = 0;
        scenario.Server.Call(() =>
        {
            serverQuest._questState = QuestBase.QuestStates.Ongoing;
            Assert.True(scenario.Server.ObjectManager.TryGetHandle(Get<CharacterObject>(scenario.Server, recruitId), out recruitHandle));
        });
        scenario.ClientA.Call(() => scenario.ClientA.Resolve<IGangRecruitsHandInRequester>().RequestHandIn(ownerQuest));

        SendHandOverCommit(recruitHandle, 2);

        Assert.Equal(0, Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>()).Delivered);

        scenario.Server.Call(() =>
        {
            using (new AllowedThread())
            {
                Get<MobileParty>(scenario.Server, scenario.OwnerPartyId).MemberRoster.AddToCounts(Get<CharacterObject>(scenario.Server, recruitId), 2);
            }
        });

        SendHandOverCommit(recruitHandle, 2);

        scenario.Server.Call(() =>
        {
            Assert.Equal(0, Get<MobileParty>(scenario.Server, scenario.OwnerPartyId).MemberRoster.GetTroopCount(Get<CharacterObject>(scenario.Server, recruitId)));
            Assert.Equal(0, serverQuest._deliveredRecruitCount);
        });
        Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>());
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, RewardForTwoRecruitsAndAVeteran)]
    public void PaymentPaysTheServerRewardOnlyWhenTheServerCountedTheRequestedRecruits(bool reached, int expectedGold)
    {
        scenario.Accept(scenario.ClientA);
        var serverQuest = (Quest)scenario.QuestOf(scenario.Server);
        var goldBefore = 0;
        var goldAfter = 0;
        scenario.Server.Call(() =>
        {
            serverQuest._questState = QuestBase.QuestStates.Ongoing;
            serverQuest._requestedRecruitCount = 3;
            serverQuest._deliveredRecruitCount = reached ? 3 : 2;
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

        Assert.Equal(expectedGold, goldAfter - goldBefore);
        if (reached)
        {
            Assert.Equal(IssueOutcome.QuestSuccess, Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
            Assert.Empty(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>());
        }
        else
        {
            Assert.Empty(scenario.Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
            Assert.Single(scenario.Server.NetworkSentMessages.GetMessages<NetworkGangRecruitsProgress>());
        }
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

    private void SendHandOverCommit(uint troopHandle, int count)
    {
        var empty = new TroopRosterData(Array.Empty<TroopRosterElementData>());
        var message = new NetworkCompleteDoneLogic(
            scenario.OwnerHeroId,
            Array.Empty<FlattenedTroop>(),
            Array.Empty<FlattenedTroop>(),
            Array.Empty<FlattenedTroop>(),
            new TroopRosterData(new[] { new TroopRosterElementData(troopHandle, count, 0, 0) }),
            empty,
            new TroopRosterData(new[] { new TroopRosterElementData(troopHandle, -count, 0, 0) }),
            empty,
            Array.Empty<ItemRosterElement>(),
            new UpgradedTroopHistoryData(new List<UpgradedTroopHistoryElementData>()),
            leftPartyId: null,
            leftPrisonerRosterId: null,
            partyGoldChangeAmount: 0,
            partyInfluenceChangeAmount: 0,
            partyMoraleChangeAmount: 0,
            doNotApplyGoldTransactions: true,
            default,
            PartyScreenHelper.PartyScreenMode.TroopsManage,
            new TroopRosterOrderData(new()));
        scenario.ClientA.Call(() => scenario.ClientA.Resolve<INetwork>().SendAll(message));
        testEnvironment.FlushCoalescer();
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
