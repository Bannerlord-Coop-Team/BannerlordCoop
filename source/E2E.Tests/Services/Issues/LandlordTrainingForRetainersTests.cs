using Autofac;
using Common.Logging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers;
using HarmonyLib;
using Serilog.Events;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>
/// The server lends the recruits and grain; the owner's client starts the quest, locks both troop types and logs progress.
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
            builder.RegisterType<AcceptOnlyDescriptor>().As<IQuestTypeDescriptor>().SingleInstance());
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

    // Stands in for the quest's own descriptor, which would turn the quest on in game
    private class AcceptOnlyDescriptor : IQuestTypeDescriptor
    {
        public Type IssueType => typeof(Issue);
        public ICreationCaptureStrategy CreationCaptureStrategy { get; }
        public IQuestSolutionAcceptStrategy QuestSolutionAcceptStrategy { get; }
        public IAlternativeSolutionAcceptStrategy AlternativeSolutionAcceptStrategy => null!;
        public IFinalizationProofStrategy FinalizationProofStrategy => null!;

        public AcceptOnlyDescriptor(
            LandlordTrainingForRetainersCreationCaptureStrategy creationCaptureStrategy,
            LandlordTrainingForRetainersQuestSolutionAcceptStrategy questSolutionAcceptStrategy)
        {
            CreationCaptureStrategy = creationCaptureStrategy;
            QuestSolutionAcceptStrategy = questSolutionAcceptStrategy;
        }
    }
}
