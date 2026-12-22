using Autofac;
using Common.Logging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers;
using HarmonyLib;
using Helpers;
using SandBox.GauntletUI.Map;
using Serilog.Events;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>
/// The server lends the recruits and grain and runs the owner's choices; the owner's client starts the quest, locks both troop types and logs progress.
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
        TestEnvironment = new E2ETestEnvironment(output, configureDependencies: builder =>
            builder.RegisterType<StandInDescriptor>().As<IQuestTypeDescriptor>().SingleInstance());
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
        var enemyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        RequestAccept(Owner, Difficulty);
        Train(BorrowedTroops);
        Server.Call(() =>
        {
            var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
            mapEvent.MapEventVisual = ObjectHelper.SkipConstructor<GauntletMapEventVisual>();
            mapEvent.Initialize(Server.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId).Party,
                Server.GetRegisteredObject<MobileParty>(enemyPartyId).Party, new FieldBattleEventComponent(mapEvent));
            mapEvent.MapEventVisual = null;
        }, new[] { AccessTools.Method(typeof(GauntletMapEventVisual), nameof(GauntletMapEventVisual.Initialize)) });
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
        var quest = (Quest)scenario.AttachQuest(Owner, NewQuest);
        AcceptOnOwner(quest);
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

    [Fact]
    public void TheOwnersClientFindingEveryBorrowedTroopGone_HasTheServerFailTheQuest()
    {
        RequestAccept(Owner, Difficulty);
        ChangeOwnerTroops(recruitId, -BorrowedTroops);
        var quest = (Quest)scenario.AttachQuest(Owner, NewQuest);
        AcceptOnOwner(quest);
        using var endings = RecordEndings();

        Owner.Call(() => quest.HourlyTick(), CharacterLinks);

        var request = Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal((byte)LandlordTrainingForRetainersBranch.TroopsLost, request.Proof);
        Assert.Equal(new[] { nameof(QuestBase.CompleteQuestWithFail) }, endings.CallsFor(Server));
        Assert.Equal(0, quest.RelationshipChangeWithQuestGiver);
    }

    [Fact]
    public void ASettlementLeaveAppliedOnTheOwnersClient_BeforeItsTroopsArrive_DoesNotFailTheQuestThere()
    {
        var quest = (Quest)scenario.AttachQuest(Owner, NewQuest);
        AcceptOnOwner(quest);

        Owner.Call(() =>
        {
            // A client applies the server's settlement leaves under AllowedThread, and vanilla's listener looks for lost troops on each
            using (new AllowedThread())
            {
                quest.OnSettlementLeft(null, null);
            }
        }, CharacterLinks);

        Assert.Empty(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal(0, quest.RelationshipChangeWithQuestGiver);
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

    // Stands in for the quest's own descriptor, which would turn the quest on in game
    private class StandInDescriptor : IQuestTypeDescriptor
    {
        public Type IssueType => typeof(Issue);
        public ICreationCaptureStrategy CreationCaptureStrategy { get; }
        public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
        public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy => null!;
        public IFinalizationProofStrategy FinalizationProofStrategy { get; }

        public StandInDescriptor(
            LandlordTrainingForRetainersCreationCaptureStrategy creationCaptureStrategy,
            LandlordTrainingForRetainersQuestSolutionAcceptStrategy questSolutionAcceptStrategy,
            LandlordTrainingForRetainersFinalizationProofStrategy finalizationProofStrategy)
        {
            CreationCaptureStrategy = creationCaptureStrategy;
            QuestSolutionAcceptStrategy = questSolutionAcceptStrategy;
            FinalizationProofStrategy = finalizationProofStrategy;
        }
    }
}
