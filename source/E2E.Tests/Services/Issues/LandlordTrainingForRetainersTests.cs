using Common.Logging;
using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Registry.Messages;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using GameInterface.Services.Villages.Interfaces;
using GameInterface.Tests.Utils;
using HarmonyLib;
using Helpers;
using Serilog.Events;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>
/// The server lends the troops and grain and decides every ending; the owner's client runs the quest, its journal and its popup.
/// </summary>
public class LandlordTrainingForRetainersTests : IDisposable
{
    private const float Difficulty = 0.5f;
    // Vanilla lends 3 + ceiling(17 * difficulty) troops
    private const int BorrowedTroops = 12;
    private const int Grain = 3;

    // Vanilla's text names the giver's settlement, which the scenario's giver doesn't have
    private static readonly MethodBase[] StartLogText =
    {
        AccessTools.PropertyGetter(typeof(Quest), nameof(Quest.QuestStartLog)),
    };

    private readonly StubIssuePreconditions preconditions = new(typeof(Issue));
    private readonly QuestScenario scenario;
    private readonly string recruitId;
    private readonly string veteranId;

    private E2ETestEnvironment TestEnvironment { get; }
    private EnvironmentInstance Server => TestEnvironment.Server;
    private EnvironmentInstance Owner => scenario.ClientA;

    public LandlordTrainingForRetainersTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
        scenario = new QuestScenario(TestEnvironment, giver => new Issue(giver));
        recruitId = RegisterTroop("borrowed_troop");
        veteranId = RegisterTroop("veteran_borrowed_troop");

        LeaveRoomFor(BorrowedTroops, scenario.OwnerPartyId);
    }

    public void Dispose()
    {
        TestEnvironment.Dispose();
        preconditions.Dispose();
    }

    [Fact]
    public void FromTheAcceptToSendingEveryVeteranBack_TheServerRewardsTheOwnerAndTheQuestEndsOnEveryMachine()
    {
        RequestAccept(Owner, Difficulty);
        var quest = StartOnOwner();
        var serverQuest = scenario.QuestOf(Server);
        var before = OwnerGoldAndRenown();
        Train(BorrowedTroops);
        using var inquiries = new InquiryRecorder();

        TickOwner();
        Owner.Call(() => Assert.Single(inquiries.Shown).AffirmativeAction(), CharacterLinks);
        TestEnvironment.PumpAndFlush();

        Assert.Equal((byte)LandlordTrainingForRetainersBranch.TroopsSentBack,
            Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>()).Proof);
        Assert.Equal(IssueOutcome.QuestSuccess, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal(5, serverQuest.RelationshipChangeWithQuestGiver);
        Assert.Equal((before.Gold + serverQuest.RewardGold, before.Renown + 2), OwnerGoldAndRenown());
        Assert.Equal(0, TroopsIn(Server, veteranId, scenario.OwnerPartyId));
        Assert.Equal(0, TroopsIn(Owner, veteranId, scenario.OwnerPartyId));
        Assert.True(quest.IsFinalized);
        AssertIssueEndedOnEveryMachine();
    }

    [Theory]
    [InlineData(true, 5, 10)]
    [InlineData(false, -5, -10)]
    public void SendingACompanionInstead_TheServerSettlesItForTheOwner(bool success, int relation, int power)
    {
        const int casualties = 3;
        var (companionId, troopId) = SendCompanion();
        var goldBefore = OwnerGoldAndRenown().Gold;

        Server.Call(() =>
        {
            // Vanilla's listener that turns the issue's relation change into the real one
            new IssuesCampaignBehavior().RegisterEvents();
            var owner = Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            var giver = Server.GetRegisteredObject<Hero>(scenario.NotableId);
            var issue = (Issue)giver.Issue;
            var powerBefore = giver.Power;
            var relationBefore = giver.GetRelation(owner);
            // Below or above every roll vanilla compares it with
            issue._failureChance = success ? -1f : 1f;
            issue._alternativeSolutionCasualtyCount = casualties;

            issue.CompleteIssueWithAlternativeSolution();

            Assert.Equal(relationBefore + relation, giver.GetRelation(owner));
            Assert.Equal(powerBefore + power, giver.Power);
            Assert.Equal(goldBefore + (success ? issue.RewardGold : 0), owner.Gold);
            var roster = Server.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId).MemberRoster;
            Assert.Equal(1, roster.GetTroopCount(Server.GetRegisteredObject<Hero>(companionId).CharacterObject));
            Assert.Equal(CompanionTroops - casualties, roster.GetTroopCount(Server.GetRegisteredObject<CharacterObject>(troopId)));
        }, CompanionTexts);

        Assert.Equal(IssueOutcome.AlternativeSolution, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        AssertIssueEndedOnEveryMachine();
    }

    // As many as vanilla asks for at this difficulty, 8 + ceiling(19 * difficulty)
    private const int CompanionTroops = 18;

    // The owner's client sends a companion with those troops
    private (string CompanionId, string TroopId) SendCompanion()
    {
        var companionId = TestEnvironment.CreateRegisteredObject<Hero>();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        foreach (var instance in new[] { Server, Owner, scenario.ClientB })
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    // Vanilla only accepts tier 2 or higher
                    instance.GetRegisteredObject<CharacterObject>(troopId).Level = 16;
                    instance.GetRegisteredObject<CharacterObject>(troopId).UpgradeTargets = Array.Empty<CharacterObject>();
                }
            });
        }

        Server.Call(() =>
        {
            var roster = Server.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId).MemberRoster;
            roster.AddToCounts(Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId).CharacterObject, 1);
            roster.AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), CompanionTroops);
        });
        TestEnvironment.FlushCoalescer();

        Owner.Call(() =>
        {
            var issue = Owner.GetRegisteredObject<Hero>(scenario.NotableId).Issue;
            var party = Owner.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId);

            using (new AllowedThread())
            {
                Campaign.Current.MainParty = party;
                issue.AlternativeSolutionSentTroops.AddToCounts(Owner.GetRegisteredObject<Hero>(companionId).CharacterObject, 1);
            }

            using (new IssueDifficultyOverride(Difficulty))
            {
                AlternativeSolutionPickerDriver.Commit(Owner, issue, Owner.GetRegisteredObject<Hero>(scenario.OwnerHeroId), party,
                    Owner.GetRegisteredObject<CharacterObject>(troopId), CompanionTroops);
                issue.StartIssueWithAlternativeSolution();
            }
        }, CompanionTexts);
        TestEnvironment.FlushCoalescer();

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAlternativeSolutionAccepted>());
        Assert.Equal(QuestScenario.ControllerA, scenario.OwnerOnServer());

        foreach (var instance in new[] { Server, Owner, scenario.ClientB })
        {
            instance.Call(() => Assert.True(instance.GetRegisteredObject<Hero>(scenario.NotableId).Issue.IsSolvingWithAlternative));
        }

        return (companionId, troopId);
    }

    private void AssertIssueEndedOnEveryMachine()
    {
        foreach (var instance in new[] { Server, Owner, scenario.ClientB })
        {
            instance.Call(() => Assert.Null(instance.GetRegisteredObject<Hero>(scenario.NotableId).Issue));
        }
    }

    [Fact]
    public void Accept_WithRoomForExactlyTheBorrowedTroops_TheServerGivesThemAndTheGrain()
    {
        var serverGrain = GrainIn(Server, scenario.OwnerPartyId);
        var ownerGrain = GrainIn(Owner, scenario.OwnerPartyId);
        var otherGrain = GrainIn(Server, scenario.OtherPartyId);
        Assert.NotEqual(BorrowedTroops, TroopsByServersOwnDifficulty());

        RequestAccept(Owner, Difficulty);

        Assert.Equal(QuestScenario.ControllerA, scenario.OwnerOnServer());
        Assert.Equal(BorrowedTroops, ((Quest)scenario.QuestOf(Server))._borrowedTroopCount);
        Assert.Equal(BorrowedTroops, TroopsIn(Server, recruitId, scenario.OwnerPartyId));
        Assert.Equal(BorrowedTroops, TroopsIn(Owner, recruitId, scenario.OwnerPartyId));
        Assert.Equal(serverGrain + Grain, GrainIn(Server, scenario.OwnerPartyId));
        Assert.Equal(ownerGrain + Grain, GrainIn(Owner, scenario.OwnerPartyId));
        Assert.Equal(0, TroopsIn(Server, recruitId, scenario.OtherPartyId));
        Assert.Equal(otherGrain, GrainIn(Server, scenario.OtherPartyId));
    }

    [Fact]
    public void Accept_WithoutRoomForTheBorrowedTroops_IsRefusedUntilThereIsRoom()
    {
        LeaveRoomFor(BorrowedTroops - 1, scenario.OwnerPartyId);
        var serverGrain = GrainIn(Server, scenario.OwnerPartyId);
        Assert.NotEqual(BorrowedTroops, TroopsByServersOwnDifficulty());

        Assert.Equal(0, IssueErrorsDuring(() => RequestAccept(Owner, Difficulty)));
        AssertRefusedAndStillOffered();
        Assert.Equal(serverGrain, GrainIn(Server, scenario.OwnerPartyId));

        LeaveRoomFor(BorrowedTroops, scenario.OwnerPartyId);
        RequestAccept(Owner, Difficulty);

        Assert.Equal(QuestScenario.ControllerA, scenario.OwnerOnServer());
        Assert.Equal(BorrowedTroops, TroopsIn(Server, recruitId, scenario.OwnerPartyId));
    }

    [Fact]
    public void Accept_FromAPlayerCapturedBeforeTheRequestArrives_IsRefused()
    {
        Server.Call(() => QuestScenario.CaptureOwner(Server, Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId),
            Server.GetRegisteredObject<MobileParty>(scenario.OtherPartyId), partyRegistered: true));

        Assert.Equal(0, IssueErrorsDuring(() => RequestAccept(Owner, Difficulty)));
        AssertRefusedAndStillOffered();
    }

    [Fact]
    public void Accept_AfterAnotherPlayersStartFailed_ChecksRoomForThisPlayersTroops()
    {
        // 3 + ceiling(17 * 0.25), fewer than the first player would borrow
        const float otherDifficulty = 0.25f;
        const int otherTroops = 8;
        LeaveRoomFor(otherTroops, scenario.OtherPartyId);

        // Any listener to this event, another mod's too, can throw once the first player's quest is made
        Server.Call(() =>
        {
            using (new ThrowingMethodsScope(AccessTools.Method(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnIssueUpdated))))
            {
                RequestAccept(Owner, Difficulty);
            }
        });
        AssertRefusedAndStillOffered();

        RequestAccept(scenario.ClientB, otherDifficulty);

        Assert.Equal(QuestScenario.ControllerB, scenario.OwnerOnServer());
        Assert.Equal(otherTroops, TroopsIn(Server, recruitId, scenario.OtherPartyId));
    }

    [Fact]
    public void Accept_OnTheOwnersClient_KeepsVanillasStepsWithoutGivingAgain()
    {
        // With the recruits already in the party, progress read from the wrong troop type would not be zero
        RequestAccept(Owner, Difficulty);
        var ownerGrain = GrainIn(Owner, scenario.OwnerPartyId);
        var quest = (Quest)scenario.AttachQuest(Owner, NewQuest);

        var lockErrors = CountLogs(LogEventLevel.Verbose, () => AcceptOnOwner(quest), message =>
            message.Contains("Client updated managed") && message.Contains(nameof(CharacterObject._characterRestrictionFlags)));

        Owner.Call(() =>
        {
            var recruit = Owner.GetRegisteredObject<CharacterObject>(recruitId);
            var veteran = Owner.GetRegisteredObject<CharacterObject>(veteranId);

            Assert.Single(Campaign.Current.QuestManager.Quests, other => other == quest);
            Assert.Same(recruit, quest._questGivenChar);
            Assert.Same(veteran, quest._questTargetChar);
            Assert.Same(quest._playerStartsQuestLog, Assert.Single(quest.JournalEntries));
            Assert.Equal(0, quest._playerStartsQuestLog.CurrentProgress);
            Assert.Equal(BorrowedTroops, quest._playerStartsQuestLog.Range);
            Assert.True(recruit.IsNotTransferableInPartyScreen);
            Assert.True(veteran.IsNotTransferableInPartyScreen);
        });
        Assert.Equal(0, lockErrors);
        Assert.Equal(BorrowedTroops, TroopsIn(Owner, recruitId, scenario.OwnerPartyId));
        Assert.Equal(ownerGrain, GrainIn(Owner, scenario.OwnerPartyId));
    }

    private void AcceptOnOwner(Quest quest)
    {
        Owner.Call(() =>
        {
            Campaign.Current.MainParty = Owner.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId);
            quest.QuestAcceptedConsequences();
        }, StartLogText);
    }

    // The request a client sends when its player accepts
    private void RequestAccept(EnvironmentInstance client, float difficulty)
    {
        Server.SimulateMessage(client.NetPeer,
            new RequestQuestSolutionAccept(scenario.NotableId, QuestScenario.IssueId, difficulty, Array.Empty<byte>()));
        TestEnvironment.FlushCoalescer();
    }

    // An accept that throws ends in a refusal too, but logs an error naming the issue
    private static int IssueErrorsDuring(Action action) =>
        CountLogs(LogEventLevel.Error, action, message => message.Contains(QuestScenario.IssueId));

    private static int CountLogs(LogEventLevel minimumLevel, Action action, Func<string, bool> matches)
    {
        var count = 0;
        Action<string> countMatches = message =>
        {
            if (matches(message))
                Interlocked.Increment(ref count);
        };
        OutputSinkManager.AddLogCallback(countMatches, minimumLevel);

        try
        {
            action();
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(countMatches);
        }

        return Volatile.Read(ref count);
    }

    private void AssertRefusedAndStillOffered()
    {
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>());
        Assert.Equal(0, TroopsIn(Server, recruitId, scenario.OwnerPartyId));
        Server.Call(() =>
        {
            var issue = Server.GetRegisteredObject<Hero>(scenario.NotableId).Issue;

            Assert.False(Server.Resolve<IIssueOwnershipRegistry>().TryGetOwner(scenario.NotableId, QuestScenario.IssueId, out _));
            Assert.True(issue.IsOngoingWithoutQuest);
            Assert.Null(issue.IssueQuest);
        });
    }

    // Set where vanilla caches the limit, which it keeps until the roster changes
    private void LeaveRoomFor(int troops, string partyId)
    {
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(partyId).Party;
            party._cachedPartyMemberSizeLimit = party.MemberRoster.TotalManCount + troops;
            party._partyMemberSizeLastCheckVersion = party.MemberRoster.VersionNo;
        });
    }

    // What the room check would count if it didn't use the requesting player's difficulty
    private int TroopsByServersOwnDifficulty()
    {
        var count = 0;

        Server.Call(() => count = ((Issue)Server.GetRegisteredObject<Hero>(scenario.NotableId).Issue).BorrowedTroopCount);

        return count;
    }

    private int TroopsIn(EnvironmentInstance instance, string troopId, string partyId)
    {
        var count = 0;

        instance.Call(() => count = instance.GetRegisteredObject<MobileParty>(partyId).MemberRoster
            .GetTroopCount(instance.GetRegisteredObject<CharacterObject>(troopId)));

        return count;
    }

    private int GrainIn(EnvironmentInstance instance, string partyId)
    {
        var count = 0;

        instance.Call(() => count = instance.GetRegisteredObject<MobileParty>(partyId).ItemRoster
            .GetItemNumber(DefaultItems.Grain));

        return count;
    }

    // Registers the troop under the id vanilla looks it up by
    private string RegisterTroop(string stringId)
    {
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        foreach (var instance in new[] { Server, Owner })
        {
            instance.Call(() =>
            {
                var troop = instance.GetRegisteredObject<CharacterObject>(troopId);

                using (new AllowedThread())
                {
                    troop.StringId = stringId;
                }

                MBObjectManager.Instance.RegisterObject(troop);
            });
        }

        return troopId;
    }

    private static QuestBase NewQuest(Hero giver)
    {
        var quest = ObjectHelper.SkipConstructor<Quest>();
        quest.QuestGiver = giver;
        AccessTools.Field(typeof(Quest), nameof(Quest._difficultyMultiplier)).SetValue(quest, Difficulty);
        AccessTools.Field(typeof(QuestBase), nameof(QuestBase._journalEntries)).SetValue(quest, new MBList<JournalLog>());
        return quest;
    }

    // The owner's three choices about the borrowed troops: send the veterans back, keep them, or lose every troop

    private static readonly MethodBase[] CharacterLinks = AccessTools.GetDeclaredMethods(typeof(StringHelpers))
        .Where(method => method.Name == nameof(StringHelpers.SetCharacterProperties))
        .ToArray<MethodBase>();

    // The journal texts of the companion solution name the giver's settlement, which a test giver does not have
    private static readonly MethodBase[] CompanionTexts = CharacterLinks
        .Append(AccessTools.PropertyGetter(typeof(Issue), nameof(Issue.AlternativeSolutionStartLog)))
        .Append(AccessTools.PropertyGetter(typeof(Issue), nameof(Issue.IssueAlternativeSolutionSuccessLog)))
        .Append(AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.GetCharacterProperties)))
        .ToArray();

    [Theory]
    [InlineData(12, 5, 2)]
    [InlineData(7, 3, 1)]
    [InlineData(6, 1, 1)]
    public void SendingTheVeteransBack_RewardsTheOwnerByHowManyReturn(int veterans, int relation, int renown)
    {
        RequestAccept(Owner, Difficulty);
        Train(veterans);
        var quest = scenario.QuestOf(Server);
        var before = OwnerGoldAndRenown();
        using var endings = RecordEndings();

        RequestChoice(LandlordTrainingForRetainersBranch.TroopsSentBack);
        TestEnvironment.FlushCoalescer();

        Assert.Equal(new[] { nameof(QuestBase.CompleteQuestWithSuccess) }, endings.CallsFor(Server));
        Assert.Equal(relation, quest.RelationshipChangeWithQuestGiver);
        Assert.Equal((before.Gold + quest.RewardGold, before.Renown + renown), OwnerGoldAndRenown());
        Assert.Equal(0, TroopsIn(Server, veteranId, scenario.OwnerPartyId));
        Assert.Equal(0, TroopsIn(Server, recruitId, scenario.OwnerPartyId));
        Assert.Equal(0, TroopsIn(Owner, veteranId, scenario.OwnerPartyId));
    }

    [Fact]
    public void KeepingTheVeterans_FailsTheQuestAndLeavesThemWithTheOwner()
    {
        RequestAccept(Owner, Difficulty);
        Train(5);
        using var endings = RecordEndings();

        RequestChoice(LandlordTrainingForRetainersBranch.TroopsKept);

        Assert.Equal(new[] { nameof(QuestBase.CompleteQuestWithFail) }, endings.CallsFor(Server));
        Assert.Equal(-10, scenario.QuestOf(Server).RelationshipChangeWithQuestGiver);
        Assert.Equal(5, TroopsIn(Server, veteranId, scenario.OwnerPartyId));
    }

    [Fact]
    public void LosingEveryBorrowedTroop_FailsTheQuest()
    {
        RequestAccept(Owner, Difficulty);
        ChangeOwnerTroops(recruitId, -BorrowedTroops);
        using var endings = RecordEndings();

        RequestChoice(LandlordTrainingForRetainersBranch.TroopsLost);

        Assert.Equal(new[] { nameof(QuestBase.CompleteQuestWithFail) }, endings.CallsFor(Server));
        Assert.Equal(-5, scenario.QuestOf(Server).RelationshipChangeWithQuestGiver);
    }

    [Theory]
    [InlineData((int)LandlordTrainingForRetainersBranch.TroopsSentBack)]
    [InlineData((int)LandlordTrainingForRetainersBranch.TroopsKept)]
    [InlineData((int)LandlordTrainingForRetainersBranch.TroopsLost)]
    public void AChoiceTheServersOwnTroopCountDoesNotAllow_IsRefused(int branch)
    {
        // Right after the accept the owner has every recruit and no veteran, which rules out all three choices
        RequestAccept(Owner, Difficulty);
        using var endings = RecordEndings();

        RequestChoice((LandlordTrainingForRetainersBranch)branch);

        Assert.Empty(endings.CallsFor(Server));
        Assert.Equal(BorrowedTroops, TroopsIn(Server, recruitId, scenario.OwnerPartyId));
    }

    [Fact]
    public void LosingEveryBorrowedTroop_WhileAVeteranRemains_IsRefused()
    {
        RequestAccept(Owner, Difficulty);
        Train(BorrowedTroops);
        using var endings = RecordEndings();

        RequestChoice(LandlordTrainingForRetainersBranch.TroopsLost);

        Assert.Empty(endings.CallsFor(Server));
    }

    [Fact]
    public void AChoiceWhileTheOwnersPartyIsInABattle_IsRefused()
    {
        RequestAccept(Owner, Difficulty);
        Train(BorrowedTroops);
        SetOwnerInBattle(Server, true);
        using var endings = RecordEndings();

        RequestChoice(LandlordTrainingForRetainersBranch.TroopsSentBack);

        Assert.Empty(endings.CallsFor(Server));
        Assert.Equal(BorrowedTroops, TroopsIn(Server, veteranId, scenario.OwnerPartyId));
    }

    [Theory]
    [InlineData((int)LandlordTrainingForRetainersBranch.TroopsSentBack, nameof(QuestBase.CompleteQuestWithSuccess))]
    [InlineData((int)LandlordTrainingForRetainersBranch.TroopsKept, nameof(QuestBase.CompleteQuestWithFail))]
    public void AChoiceInThePopupOnTheOwnersClient_IsRunByTheServerOnly(int branch, string ending)
    {
        RequestAccept(Owner, Difficulty);
        Train(4);
        var quest = StartOnOwner();
        using var endings = RecordEndings();

        Owner.Call(() =>
        {
            switch ((LandlordTrainingForRetainersBranch)branch)
            {
                case LandlordTrainingForRetainersBranch.TroopsSentBack:
                    quest.CompleteQuestSuccessfully();
                    break;
                case LandlordTrainingForRetainersBranch.TroopsKept:
                    quest.EpicFail();
                    break;
            }
        }, CharacterLinks);

        var request = Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal((byte)branch, request.Proof);
        Assert.Equal(new[] { ending }, endings.CallsFor(Server));
        Assert.Equal(0, quest.RelationshipChangeWithQuestGiver);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASettlementLeaveAppliedOnTheOwnersClient_NeitherFailsTheQuestThereNorOpensThePopup(bool onlyVeteransLeft)
    {
        // Otherwise the borrowed troops have not reached the owner's client yet
        if (onlyVeteransLeft)
        {
            RequestAccept(Owner, Difficulty);
            Train(BorrowedTroops);
        }

        var quest = StartOnOwner();
        using var inquiries = new InquiryRecorder();

        Owner.Call(() =>
        {
            // A client applies the server's settlement leaves under AllowedThread, and vanilla's listener checks the troops on each
            using (new AllowedThread())
            {
                quest.OnSettlementLeft(null, null);
            }
        }, CharacterLinks);

        Assert.Empty(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal(0, quest.RelationshipChangeWithQuestGiver);
        Assert.Empty(inquiries.Shown);
    }

    // Vanilla's endings are recorded and skipped, so a test sees what the choice decided without the quest's cleanup
    private static MethodCallRecorder RecordEndings() => new(
        AccessTools.Method(typeof(QuestBase), nameof(QuestBase.CompleteQuestWithSuccess)),
        AccessTools.Method(typeof(QuestBase), nameof(QuestBase.CompleteQuestWithFail)));

    // The request the owner's client sends for its choice
    private void RequestChoice(LandlordTrainingForRetainersBranch branch)
    {
        Server.Call(() => Server.SimulateMessage(Owner.NetPeer,
            new RequestQuestBranch(scenario.NotableId, QuestScenario.IssueId, (byte)branch)), CharacterLinks);
    }

    private void Train(int veterans)
    {
        ChangeOwnerTroops(recruitId, -veterans);
        ChangeOwnerTroops(veteranId, veterans);
    }

    // Changes the server's count, which the owner's client then mirrors
    private void ChangeOwnerTroops(string troopId, int change)
    {
        Server.Call(() => Server.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId).MemberRoster
            .AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), change));
        TestEnvironment.FlushCoalescer();
    }

    private (int Gold, float Renown) OwnerGoldAndRenown()
    {
        (int, float) rewards = default;

        Server.Call(() =>
        {
            var owner = Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            rewards = (owner.Gold, owner.Clan.Renown);
        });

        return rewards;
    }

    // What a quest leaves behind when it ends

    [Fact]
    public void AQuestEnding_TurnsItsOwnBorrowedTroopsIntoNormalOnes_AndLeavesAnotherOwnersAlone()
    {
        var normalTroopId = GiveTheGiversCultureATroop();
        var otherNotableId = scenario.AddIssue();
        LeaveRoomFor(BorrowedTroops, scenario.OtherPartyId);
        RequestAccept(Owner, Difficulty);
        Server.SimulateMessage(scenario.ClientB.NetPeer, new RequestQuestSolutionAccept(
            otherNotableId, $"{QuestScenario.IssueId}_{otherNotableId}", Difficulty, Array.Empty<byte>()));
        Train(5);

        RequestChoice(LandlordTrainingForRetainersBranch.TroopsKept);

        Assert.Equal(BorrowedTroops, TroopsIn(Server, normalTroopId, scenario.OwnerPartyId));
        Assert.Equal(BorrowedTroops, TroopsIn(Server, recruitId, scenario.OtherPartyId));
    }

    [Fact]
    public void ARefusedAccept_CancellingTheStrayQuestOnThatClient_LeavesTheWinnersBorrowedTroops()
    {
        LeaveRoomFor(BorrowedTroops, scenario.OtherPartyId);
        RequestAccept(scenario.ClientB, Difficulty);
        var quest = StartOnOwner();

        RequestAccept(Owner, Difficulty);

        Assert.True(quest.IsFinalized);
        Assert.Equal(BorrowedTroops, TroopsIn(Owner, recruitId, scenario.OtherPartyId));
    }

    [Fact]
    public void DismissingAQuestNobodyOwns_TakesTheBorrowedTroopsBack()
    {
        RequestAccept(Owner, Difficulty);

        EndQuest(Dismissal);

        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal(0, TroopsIn(Server, recruitId, scenario.OwnerPartyId));
    }

    [Theory]
    [InlineData(true, 0)]
    // Without a party to take them back from, they are only turned into normal ones
    [InlineData(false, BorrowedTroops)]
    public void CancellingTheQuest_WhileItsOwnerIsHeldPrisoner_StillEndsItAndLeavesNoBorrowedTroops(bool partyRegistered, int normalTroops)
    {
        var normalTroopId = GiveTheGiversCultureATroop();
        RequestAccept(Owner, Difficulty);
        MobileParty ownerParty = null!;
        Server.Call(() =>
        {
            var owner = Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            ownerParty = owner.PartyBelongedTo;
            QuestScenario.CaptureOwner(Server, owner, Server.GetRegisteredObject<MobileParty>(scenario.OtherPartyId), partyRegistered);
        });

        EndQuest(nameof(QuestBase.CompleteQuestWithCancel));

        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Server.Call(() =>
        {
            Assert.Equal(0, ownerParty.MemberRoster.GetTroopCount(Server.GetRegisteredObject<CharacterObject>(recruitId)));
            Assert.Equal(normalTroops, ownerParty.MemberRoster.GetTroopCount(Server.GetRegisteredObject<CharacterObject>(normalTroopId)));
        });
    }

    [Theory]
    [InlineData(nameof(QuestBase.CompleteQuestWithCancel), 0)]
    [InlineData(nameof(QuestBase.CompleteQuestWithFail), BorrowedTroops)]
    [InlineData(Dismissal, 0)]
    public void AQuestEndingDuringItsOwnersBattle_LeavesTheBorrowedTroopsInPlaceUntilTheBattleIsOver(string ending, int troopsKept)
    {
        var normalTroopId = GiveTheGiversCultureATroop();
        RequestAccept(Owner, Difficulty);
        var battle = StartBattle(normalTroopId);

        EndQuest(ending);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Assert.Equal(BorrowedTroops, TroopsIn(Server, recruitId, scenario.OwnerPartyId));

        EndBattle(battle, prisonerId: recruitId);

        Assert.Equal(0, TroopsIn(Server, recruitId, scenario.OwnerPartyId));
        Assert.Equal(troopsKept, TroopsIn(Server, normalTroopId, scenario.OwnerPartyId));
    }

    [Theory]
    [InlineData(null, nameof(QuestBase.CompleteQuestWithCancel), 0)]
    [InlineData(Dismissal, nameof(QuestBase.CompleteQuestWithFail), BorrowedTroops)]
    public void TwoOwnersQuestsEndingInOneBattle_EachDecideOnlyAboutTheirOwnOwnersTroops(string? otherEnding, string ending, int troopsKept)
    {
        var otherNotableId = scenario.AddIssue();
        var normalTroopId = GiveTheGiversCultureATroop(scenario.NotableId, otherNotableId);
        LeaveRoomFor(BorrowedTroops, scenario.OtherPartyId);
        RequestAccept(Owner, Difficulty);
        Server.SimulateMessage(scenario.ClientB.NetPeer, new RequestQuestSolutionAccept(
            otherNotableId, $"{QuestScenario.IssueId}_{otherNotableId}", Difficulty, Array.Empty<byte>()));
        var battle = StartBattle(normalTroopId, scenario.OtherPartyId);

        if (otherEnding != null) EndQuest(otherEnding, otherNotableId);
        // Ends every quest that still has an owner
        EndQuest(ending);
        EndBattle(battle);

        Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>().Count());
        Assert.Equal(0, TroopsIn(Server, recruitId, scenario.OwnerPartyId));
        Assert.Equal(troopsKept, TroopsIn(Server, normalTroopId, scenario.OwnerPartyId));
        Assert.Equal(0, TroopsIn(Server, recruitId, scenario.OtherPartyId));
        Assert.Equal(0, TroopsIn(Server, normalTroopId, scenario.OtherPartyId));
    }

    // The owner's party, and an ally's, against a party of one
    private MapEvent StartBattle(string enemyTroopId, string? allyPartyId = null)
    {
        var enemyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        MapEvent battle = null!;

        Server.Call(() =>
        {
            var enemy = Server.GetRegisteredObject<MobileParty>(enemyPartyId);
            enemy.MemberRoster.AddToCounts(Server.GetRegisteredObject<CharacterObject>(enemyTroopId), 1);
            battle = MapEventBattleFactory.CreateMapEvent(
                Server.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId).Party, enemy.Party, default);
            if (allyPartyId != null)
            {
                Server.GetRegisteredObject<MobileParty>(allyPartyId).Party.MapEventSide = battle.AttackerSide;
            }
        });

        return battle;
    }

    // Ends the battle, after which no prisoner the enemy took in it is a borrowed troop any more
    private void EndBattle(MapEvent battle, string? prisonerId = null)
    {
        Server.Call(() =>
        {
            var enemy = battle.DefenderSide.LeaderParty;
            var prisoner = prisonerId == null ? null : Server.GetRegisteredObject<CharacterObject>(prisonerId);
            if (prisoner != null) enemy.PrisonRoster.AddToCounts(prisoner, 1);

            battle.FinalizeEvent();

            if (prisoner != null) Assert.Equal(0, enemy.PrisonRoster.GetTroopCount(prisoner));
        }, new[] { AccessTools.Method(typeof(MapEvent), nameof(MapEvent.MovePartyToSuitablePositionOnMapEventFinalize)) });
    }

    private const string Dismissal = "dismissal";

    // Ends the quest on the server, as its owner or, for a dismissal, with nobody owning it
    private void EndQuest(string ending, string? dismissedNotableId = null)
    {
        Server.Call(() =>
        {
            switch (ending)
            {
                case nameof(QuestBase.CompleteQuestWithCancel):
                    Server.Resolve<IOutcomeDispatcher>().RunAsOwners<Quest>(quest => quest.CompleteQuestWithCancel());
                    break;
                case nameof(QuestBase.CompleteQuestWithFail):
                    Server.Resolve<IOutcomeDispatcher>().RunAsOwners<Quest>(quest => quest.CompleteQuestWithFail());
                    break;
                case Dismissal:
                    // A restarted server no longer knows who owned the quest, and dismisses it
                    Server.Resolve<IIssueOwnershipRegistry>().Remove(dismissedNotableId ?? scenario.NotableId);
                    Server.Resolve<IMessageBroker>().Publish(this, new AllGameObjectsRegistered());
                    break;
            }
        }, CharacterLinks);
    }

    // Vanilla turns what a quest leaves behind into the troops of the giver's culture, and a test giver's culture has none
    private string GiveTheGiversCultureATroop(params string[] notableIds)
    {
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        Server.Call(() =>
        {
            foreach (var notableId in notableIds.DefaultIfEmpty(scenario.NotableId))
            {
                var culture = Server.GetRegisteredObject<Hero>(notableId).Culture;
                using (new AllowedThread())
                {
                    culture.BasicTroop = culture.EliteBasicTroop = Server.GetRegisteredObject<CharacterObject>(troopId);
                }
            }
        });

        return troopId;
    }

    // The world events the server ends the quest on as its owner

    [Theory]
    [InlineData(QuestScenario.ControllerA, IssueOutcome.QuestFail, BorrowedTroops)]
    [InlineData(QuestScenario.ControllerB, IssueOutcome.QuestCancel, 0)]
    public void AWarWithTheGiversFaction_FailsTheQuestOnlyForThePlayerWhoCausedIt(string instigator, IssueOutcome outcome, int troopsKept)
    {
        var normalTroopId = GiveTheGiversCultureATroop();
        RequestAccept(Owner, Difficulty);

        DeclareWarOnTheGiver(instigator);

        Assert.Equal(outcome, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal(0, TroopsIn(Server, recruitId, scenario.OwnerPartyId));
        Assert.Equal(troopsKept, TroopsIn(Server, normalTroopId, scenario.OwnerPartyId));
    }

    [Fact]
    public void AKingdomChangeThatPutsTheOwnerAtWarWithTheGiver_CancelsTheQuest()
    {
        SettleTheGiver();
        RequestAccept(Owner, Difficulty);

        Server.Call(() => CampaignEventDispatcher.Instance.OnClanChangedKingdom(PutTheOwnerAtWarWithTheGiver(Server), null, null,
            ChangeKingdomAction.ChangeKingdomActionDetail.JoinKingdom, false), CharacterLinks);

        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWarOrAKingdomChange_SeenByTheQuestOnTheOwnersClient_IsLeftToTheServer(bool kingdomChange)
    {
        SettleTheGiver();
        var quest = StartOnOwner();
        // First, because the framework's own patch on a client skips what comes after it
        using var endings = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(QuestBase), nameof(QuestBase.CompleteQuestWithCancel)));

        Owner.Call(() =>
        {
            var ownerClan = PutTheOwnerAtWarWithTheGiver(Owner);
            Game.Current.PlayerTroop = Owner.GetRegisteredObject<Hero>(scenario.OwnerHeroId).CharacterObject;
            Campaign.Current.PlayerDefaultFaction = ownerClan;

            if (kingdomChange)
            {
                quest.OnClanChangedKingdom(ownerClan, null, null, ChangeKingdomAction.ChangeKingdomActionDetail.JoinKingdom, false);
            }
            else
            {
                quest.OnWarDeclared(ownerClan.MapFaction, quest.QuestGiver.MapFaction, DeclareWarAction.DeclareWarDetail.Default);
            }
        }, CharacterLinks);

        Assert.Equal(0, endings.CountFor(Owner));
    }

    [Theory]
    [InlineData(MapEvent.BattleTypes.Raid, QuestScenario.ControllerA, 1)]
    [InlineData(MapEvent.BattleTypes.Raid, QuestScenario.ControllerB, 0)]
    [InlineData(MapEvent.BattleTypes.IsForcingSupplies, QuestScenario.ControllerA, 1)]
    [InlineData(MapEvent.BattleTypes.IsForcingVolunteers, QuestScenario.ControllerA, 1)]
    public void AHostileActOnTheGiversVillage_FailsTheQuestOnlyWhenItsOwnerDoesIt(MapEvent.BattleTypes act, string attacker, int failures)
    {
        var villageId = SettleTheGiver();
        RequestAccept(Owner, Difficulty);
        using var endings = RecordEndings();

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(attacker, out var player));
            CampaignEventDispatcher.Instance.OnMapEventStarted(HostileActOn(Server, villageId, act),
                Server.GetRegisteredObject<MobileParty>(player.MobilePartyId).Party, null);
        }, CharacterLinks);

        Assert.Equal(failures, endings.CountFor(Server));
    }

    [Fact]
    public void ARaidOnTheGiversVillage_SeenByTheQuestOnTheOwnersClient_IsLeftToTheServer()
    {
        var villageId = SettleTheGiver();
        var quest = StartOnOwner();

        Owner.Call(() => quest.OnMapEventStarted(HostileActOn(Owner, villageId, MapEvent.BattleTypes.Raid), PartyBase.MainParty, null),
            CharacterLinks);

        Assert.Equal(0, quest.RelationshipChangeWithQuestGiver);
    }

    // The server learns of a war between the owner's clan and the giver's while it runs that player's action
    private void DeclareWarOnTheGiver(string instigator)
    {
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(instigator, out var player));
            var instigatorHero = Server.GetRegisteredObject<Hero>(player.HeroId);
            var ownerClan = PutTheOwnerAtWarWithTheGiver(Server);

            using (new MainHeroSubstitutionScope(instigatorHero, instigatorHero.PartyBelongedTo))
            {
                CampaignEventDispatcher.Instance.OnWarDeclared(ownerClan.MapFaction,
                    Server.GetRegisteredObject<Hero>(scenario.NotableId).MapFaction, DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility);
            }
        }, CharacterLinks);
    }

    // Runs inside the instance's Call, tells no listener and returns the owner's clan
    private Clan PutTheOwnerAtWarWithTheGiver(EnvironmentInstance instance)
    {
        var owner = instance.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
        var giver = instance.GetRegisteredObject<Hero>(scenario.NotableId);

        using (new AllowedThread())
        {
            owner.Clan.Id = new MBGUID(1);
            giver.Clan.Id = new MBGUID(2);
        }
        VillageHostileFactionStanceHelper.ApplyWarStance(owner.MapFaction, giver.MapFaction);

        return owner.Clan;
    }

    // Puts the giver in a village bound to a town of the giver's clan, so the village has a faction
    private string SettleTheGiver()
    {
        var villageId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var boundId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();

        foreach (var instance in new[] { Server, Owner })
        {
            instance.Call(() =>
            {
                var giver = instance.GetRegisteredObject<Hero>(scenario.NotableId);
                var village = instance.GetRegisteredObject<Settlement>(villageId);
                var bound = instance.GetRegisteredObject<Settlement>(boundId);

                using (new AllowedThread())
                {
                    bound.SetSettlementComponent(instance.GetRegisteredObject<Town>(townId));
                    bound.Town.OwnerClan = giver.Clan;
                    village.SetSettlementComponent(new Village());
                    village.Village.Bound = bound;
                    giver.StayingInSettlement = village;
                }
            });
        }

        return villageId;
    }

    private static MapEvent HostileActOn(EnvironmentInstance instance, string villageId, MapEvent.BattleTypes act)
    {
        using (new AllowedThread())
        {
            var mapEvent = new MapEvent();
            mapEvent.SetBattleType(act);
            mapEvent.SetMapEventSettlement(instance.GetRegisteredObject<Settlement>(villageId));

            return mapEvent;
        }
    }

    // The hours of the owner's client, and a timeout, which the server decides as the owner

    [Fact]
    public void AnHourOnTheOwnersClient_ShowsTheVeteransInItsPartyAsProgress()
    {
        RequestAccept(Owner, Difficulty);
        var quest = StartOnOwner();
        Train(4);
        using var inquiries = new InquiryRecorder();

        TickOwner();
        Assert.Equal(4, quest._playerStartsQuestLog.CurrentProgress);

        ChangeOwnerTroops(veteranId, -1);
        TickOwner();
        Assert.Equal(3, quest._playerStartsQuestLog.CurrentProgress);
        // Recruits are left to train, so there is no choice to offer yet
        Assert.Empty(inquiries.Shown);
    }

    [Fact]
    public void AnHourBeforeTheBorrowedTroopsArrive_LeavesTheQuestRunning()
    {
        // The accept reaches the owner's client at once, and the troops with the server's next roster update
        Server.SimulateMessage(Owner.NetPeer,
            new RequestQuestSolutionAccept(scenario.NotableId, QuestScenario.IssueId, Difficulty, Array.Empty<byte>()));
        var quest = StartOnOwner();
        Assert.Equal(0, TroopsIn(Owner, recruitId, scenario.OwnerPartyId));

        TickOwner();

        // The server lent the troops with the accept, so its own count refuses the request
        Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.True(scenario.QuestOf(Server).IsOngoing);
        Assert.True(quest.IsOngoing);
        Assert.Equal(BorrowedTroops, TroopsIn(Owner, recruitId, scenario.OwnerPartyId));
    }

    [Theory]
    [InlineData("battle")]
    [InlineData("captivity")]
    [InlineData("party screen")]
    public void LosingEveryBorrowedTroop_IsReportedOnce_AfterTheOwnersBattleCaptivityOrPartyScreen(string occupation)
    {
        RequestAccept(Owner, Difficulty);
        var quest = StartOnOwner();
        ChangeOwnerTroops(recruitId, -BorrowedTroops);
        using var endings = RecordEndings();
        SetOwnerOccupied(occupation, true);

        TickOwner();

        Assert.Empty(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());

        SetOwnerOccupied(occupation, false);
        TickOwner();

        var request = Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal((byte)LandlordTrainingForRetainersBranch.TroopsLost, request.Proof);
        Assert.Equal(new[] { nameof(QuestBase.CompleteQuestWithFail) }, endings.CallsFor(Server));
        Assert.Equal(0, quest.RelationshipChangeWithQuestGiver);
    }

    [Fact]
    public void WithOnlyVeteransLeft_TheOwnerIsOfferedTheChoiceOnce_AndAgainAfterTheServerRefusedIt()
    {
        RequestAccept(Owner, Difficulty);
        Train(BorrowedTroops);
        StartOnOwner();
        using var inquiries = new InquiryRecorder();

        TickOwner();
        TickOwner();
        TickOwner();

        var popup = Assert.Single(inquiries.Shown);

        // The server already has the owner's party in a battle
        SetOwnerInBattle(Server, true);
        Owner.Call(() =>
        {
            popup.AffirmativeAction();
            InformationManager.HideInquiry();
        }, CharacterLinks);
        SetOwnerInBattle(Server, false);
        TickOwner();
        TickOwner();

        Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.True(scenario.QuestOf(Server).IsOngoing);
        Assert.Equal(2, inquiries.Shown.Count);
    }

    [Fact]
    public void WithOnlyVeteransLeft_TheChoiceWaitsForTheConversationAndTheOpenScreenToEnd()
    {
        RequestAccept(Owner, Difficulty);
        Train(BorrowedTroops);
        StartOnOwner();
        using var inquiries = new InquiryRecorder();

        Owner.Call(() => Campaign.Current.ConversationManager.IsConversationInProgress = true);
        TickOwner();
        Owner.Call(() => Campaign.Current.ConversationManager.IsConversationInProgress = false);
        SetScreenOpen<InventoryState>(true);
        TickOwner();

        Assert.Empty(inquiries.Shown);

        SetScreenOpen<InventoryState>(false);
        TickOwner();

        Assert.Single(inquiries.Shown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWarOrALostConnection_TakesTheQuestsPopupOffTheOwnersScreen_AndLeavesOtherPopupsAlone(bool connectionLost)
    {
        var urgent = new InquiryData("Urgent", "", true, false, "", "", null, null);
        var waiting = new InquiryData("Waiting", "", true, false, "", "", null, null);
        RequestAccept(Owner, Difficulty);
        Train(BorrowedTroops);
        var quest = StartOnOwner();
        using var inquiries = new InquiryRecorder();
        TickOwner();
        var popup = Assert.Single(inquiries.Shown);

        inquiries.TickManager(Owner, popup);
        Assert.True(inquiries.OnScreen);

        if (connectionLost)
        {
            inquiries.OnMainMenu = true;
            inquiries.TickManager(Owner, popup);
            Assert.False(inquiries.OnScreen);
            inquiries.OnMainMenu = false;

            // The next campaign doesn't have the quest, and nothing ended it
            Owner.Call(() => Campaign.Current.QuestManager.OnQuestFinalized(quest));
            Assert.True(quest.IsOngoing);
        }
        else
        {
            DeclareWarOnTheGiver(QuestScenario.ControllerB);
        }

        // An urgent popup had pushed the quest's own back into the queue
        Assert.Same(waiting, Assert.Single(inquiries.TickManager(Owner, urgent, popup, waiting)));
        Assert.True(inquiries.OnScreen);

        inquiries.TickManager(Owner, popup);
        Assert.False(inquiries.OnScreen);
    }

    [Fact]
    public void WhenTimeIsUp_WithAVeteranInTheParty_OnlyTheOwnersClientOffersTheChoice_AndTheQuestStaysOpenUntilItIsGone()
    {
        RequestAccept(Owner, Difficulty);
        Train(1);
        StartOnOwner(overdue: true);
        using var inquiries = new InquiryRecorder();

        TickOwner();

        Assert.Single(inquiries.Shown);
        Assert.Equal(IssueOutcome.QuestTimeOut, Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestOutcome>()).Outcome);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Assert.Equal(BorrowedTroops - 1, TroopsIn(Server, recruitId, scenario.OwnerPartyId));

        ChangeOwnerTroops(veteranId, -1);
        TickOwner();

        Assert.Equal(IssueOutcome.QuestTimeOut, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Fact]
    public void WhenTimeIsUp_WithoutAVeteran_TheServerRunsTheTimeout_AndTheOwnersClientOnlyEndsItsQuest()
    {
        var normalTroopId = GiveTheGiversCultureATroop();
        RequestAccept(Owner, Difficulty);
        Train(1);
        var quest = StartOnOwner(overdue: true);
        var serverQuest = scenario.QuestOf(Server);
        var power = 0f;
        Server.Call(() =>
        {
            power = serverQuest.QuestGiver.Power;
            // Lost since the last roster update the owner's client got
            Server.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId).MemberRoster
                .AddToCounts(Server.GetRegisteredObject<CharacterObject>(veteranId), -1);
        });

        Owner.Call(() => Campaign.Current.QuestManager.HourlyTick(), CharacterLinks);

        // Vanilla would keep the quest open for the veteran this client still shows
        Assert.Equal(1, TroopsIn(Owner, veteranId, scenario.OwnerPartyId));
        Assert.True(quest.IsFinalized);
        Assert.Equal(0, quest.RelationshipChangeWithQuestGiver);
        Assert.Equal(IssueOutcome.QuestTimeOut, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal(-5, serverQuest.RelationshipChangeWithQuestGiver);
        Server.Call(() => Assert.Equal(power - 10f, Server.GetRegisteredObject<Hero>(scenario.NotableId).Power));
        // Taken back, not turned into normal troops
        Assert.Equal(0, TroopsIn(Server, recruitId, scenario.OwnerPartyId));
        Assert.Equal(0, TroopsIn(Server, normalTroopId, scenario.OwnerPartyId));
    }

    [Fact]
    public void WhenTimeIsUp_WhileTheOwnersPartyIsInABattle_TheServerWaitsForTheBattleToEnd()
    {
        RequestAccept(Owner, Difficulty);
        StartOnOwner(overdue: true);
        SetOwnerInBattle(Server, true);
        using var inquiries = new InquiryRecorder();

        TickOwner();

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        // Without a veteran there is nothing to send back or keep
        Assert.Empty(inquiries.Shown);

        SetOwnerInBattle(Server, false);
        TickOwner();

        Assert.Equal(IssueOutcome.QuestTimeOut, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    // The quest the owner's client started when its player accepted, on the map, due as given instead of at the test quest's zero
    private Quest StartOnOwner(bool overdue = false)
    {
        var quest = (Quest)scenario.AttachQuest(Owner, NewQuest);
        quest._taskList = new MBList<QuestTaskBase>();
        AcceptOnOwner(quest);
        Owner.Call(() =>
        {
            using (new AllowedThread())
            {
                quest.QuestDueTime = overdue ? CampaignTime.Now - CampaignTime.Hours(1) : CampaignTime.Never;
            }
        });
        SetScreenOpen<MapState>(true);

        return quest;
    }

    // An hour passing on the owner's client
    private void TickOwner()
    {
        Owner.Call(() => Campaign.Current.QuestManager.HourlyTick(), CharacterLinks);
        TestEnvironment.PumpAndFlush();
    }

    private void SetOwnerInBattle(EnvironmentInstance instance, bool inBattle)
    {
        instance.Call(() =>
        {
            var side = ObjectHelper.SkipConstructor<MapEventSide>();
            AccessTools.Field(typeof(MapEventSide), nameof(MapEventSide._mapEvent)).SetValue(side, ObjectHelper.SkipConstructor<MapEvent>());

            using (new AllowedThread())
            {
                instance.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId).Party._mapEventSide = inBattle ? side : null;
            }
        });
    }

    private void SetOwnerOccupied(string occupation, bool occupied)
    {
        switch (occupation)
        {
            case "battle":
                SetOwnerInBattle(Owner, occupied);
                break;
            case "captivity":
                Owner.Call(() => Hero.MainHero._heroState = occupied ? Hero.CharacterStates.Prisoner : Hero.CharacterStates.Active);
                break;
            case "party screen":
                SetScreenOpen<PartyState>(occupied);
                break;
        }
    }

    // Puts a game state on top of the owner's client's others, or takes the top one away, without loading its screen
    private void SetScreenOpen<T>(bool open) where T : TaleWorlds.Core.GameState, new()
    {
        Owner.Call(() =>
        {
            var states = Game.Current.GameStateManager._gameStates;
            if (open) states.Add(Game.Current.GameStateManager.CreateState<T>());
            else states.RemoveAt(states.Count - 1);
        });
    }
}
