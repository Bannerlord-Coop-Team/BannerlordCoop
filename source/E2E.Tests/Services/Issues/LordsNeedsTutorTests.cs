using Autofac;
using Common.Messaging;
using Common.Network.Messages;
using Common.Util;
using Coop.Core.Server.Connections.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Registry.Messages;
using GameInterface.Services.Entity;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Registries;
using GameInterface.Services.Issues.Quests.LordsNeedsTutor;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace E2E.Tests.Services.Issues;

public sealed partial class LordsNeedsTutorTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly string giverId;
    private readonly string pupilId;
    private readonly string settlementId;
    private readonly string jewelryId;
    private readonly string[] partyIds;
    private readonly string[] heroIds;
    private readonly Dictionary<string, int> originalFocus = new();
    private readonly FarewellConversationRecorder farewell = new();
    private EnvironmentInstance Server => environment.Server;
    private EnvironmentInstance Owner => environment.Clients.First();
    private EnvironmentInstance Observer => environment.Clients.Last();
    private IEnumerable<EnvironmentInstance> Instances => environment.Clients.Prepend(Server);

    public LordsNeedsTutorTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output, configureDependencies: builder =>
            builder.RegisterInstance(farewell).As<ITutorFarewellConversation>());
        RegisterSkills();
        giverId = environment.CreateRegisteredObject<Hero>();
        pupilId = environment.CreateRegisteredObject<Hero>();
        settlementId = environment.CreateRegisteredObject<Settlement>();
        jewelryId = environment.CreateRegisteredObject<ItemObject>();
        partyIds = environment.Clients.Select(_ => environment.CreateRegisteredObject<MobileParty>()).ToArray();
        heroIds = new string[partyIds.Length];
        RegisterPlayers();
        foreach (var instance in Instances) SetUpWorld(instance);
        Server.Call(() =>
        {
            var pupil = Get<Hero>(Server, pupilId);
            foreach (var skill in Skills.All) originalFocus[skill.StringId] = pupil.HeroDeveloper.GetFocus(skill);
            CreateIssue(Get<Hero>(Server, giverId), pupil);
        });
    }

    private void RegisterSkills()
    {
        var skillHandles = new Dictionary<string, uint>();
        Server.Call(() =>
        {
            foreach (var skill in Skills.All)
            {
                Assert.True(Server.ObjectManager.AddExisting("SkillObject_" + skill.StringId, skill));
                Assert.True(Server.ObjectManager.TryGetHandle(skill, out var handle));
                skillHandles.Add(skill.StringId, handle);
            }
        });
        foreach (var client in environment.Clients)
            client.Call(() =>
            {
                foreach (var skill in Skills.All)
                    Assert.True(client.ObjectManager.AddExisting("SkillObject_" + skill.StringId, skill, skillHandles[skill.StringId]));
            });
    }

    private void RegisterPlayers()
    {
        Server.Call(() =>
        {
            for (var i = 0; i < partyIds.Length; i++)
            {
                var party = Get<MobileParty>(Server, partyIds[i]);
                Assert.True(Server.ObjectManager.TryGetId(party.LeaderHero, out heroIds[i]));
                Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(new Player(Controller(i), heroIds[i], partyIds[i], "", "")));
            }
        });
        for (var i = 0; i < partyIds.Length; i++)
        {
            var client = environment.Clients.ElementAt(i);
            environment.ConnectRegisteredPlayer(client, Controller(i));
            client.Resolve<IControllerIdProvider>().SetControllerId(Controller(i));
        }
    }

    private void SetUpWorld(EnvironmentInstance instance) => instance.Call(() =>
    {
        using var allowed = new AllowedThread();
        Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
        Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
        new JournalLogsCampaignBehavior().RegisterEvents();
        new IssuesCampaignBehavior().RegisterEvents();
        var jewelry = Get<ItemObject>(instance, jewelryId);
        jewelry.StringId = "tutor_test_jewelry";
        jewelry.Name = new TextObject("Tutor test jewelry");
        jewelry.ItemType = ItemObject.ItemTypeEnum.Goods;
        jewelry.ItemCategory = DefaultItemCategories.Jewelry;
        Game.Current.ObjectManager.RegisterObject(jewelry);
        var settlement = Get<Settlement>(instance, settlementId);
        SetUpTutorHeroes(Get<Hero>(instance, giverId), Get<Hero>(instance, pupilId), settlement);
        for (var i = 0; i < partyIds.Length; i++)
        {
            var party = Get<MobileParty>(instance, partyIds[i]);
            party.CurrentSettlement = settlement;
            party.ActualClan.Tier = 2;
            if (instance != Server)
                Assert.True(instance.Resolve<IPlayerManager>().AddPlayer(new Player(Controller(i), heroIds[i], partyIds[i], "", "")));
        }
        if (instance == Server) return;
        var index = instance == Owner ? 0 : 1;
        Game.Current.PlayerTroop = Get<Hero>(instance, heroIds[index]).CharacterObject;
        Campaign.Current.MainParty = Get<MobileParty>(instance, partyIds[index]);
        Campaign.Current.PlayerDefaultFaction = Get<Hero>(instance, heroIds[index]).Clan;
    });

    private static void SetUpTutorHeroes(Hero giver, Hero pupil, Settlement settlement)
    {
        giver.Clan.SetLeader(giver);
        pupil.Clan = giver.Clan;
        pupil.SetBirthDay(CampaignTime.YearsFromNow(-18));
        pupil.StayingInSettlement = settlement;
        giver.StayingInSettlement = settlement;
    }

    public void Dispose() => environment.Dispose();
    private static string Controller(int i) => "tutor-player-" + i;
    private Quest QuestOf(EnvironmentInstance instance, string? issueGiverId = null) =>
        (Quest)QuestScenario.QuestOf(instance, issueGiverId ?? giverId);
    private static T Get<T>(EnvironmentInstance instance, string id) where T : class
    {
        Assert.True(instance.ObjectManager.TryGetObject<T>(id, out var value));
        return value;
    }

    private static void CreateIssue(Hero giver, Hero pupil)
    {
        var potential = new PotentialIssueData((in PotentialIssueData _, Hero owner) => new Issue(owner, pupil), typeof(Issue), IssueBase.IssueFrequency.Common);
        Assert.True(Campaign.Current.IssueManager.CreateNewIssue(in potential, giver));
    }

    private void Accept()
    {
        QuestScenario.AcceptIssue(Owner, giverId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>());
        Owner.Call(() => QuestOf(Owner).QuestAcceptedConsequences());
        environment.FlushCoalescer();
    }

    [Fact]
    public void CreationUsesTheServersPupil()
    {
        foreach (var instance in Instances)
            instance.Call(() => Assert.Same(Get<Hero>(instance, pupilId), Assert.IsType<Issue>(Get<Hero>(instance, giverId).Issue)._youngHero));
    }

    [Fact]
    public void AcceptanceStartsOnlyTheOwnersJournalAndAddsThePupilOnce()
    {
        Accept();
        Owner.Call(() => QuestOf(Owner).QuestAcceptedConsequences());
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                var pupil = Get<Hero>(instance, pupilId);
                var party = Get<MobileParty>(instance, partyIds[0]);
                Assert.Same(party.ActualClan, pupil.CompanionOf);
                foreach (var skill in Skills.All)
                    Assert.True(originalFocus[skill.StringId] + 1 == pupil.HeroDeveloper.GetFocus(skill),
                        $"{(instance == Server ? "server" : "client")} {skill.StringId} focus was not granted");
                Assert.Equal(1, party.MemberRoster.GetTroopCount(pupil.CharacterObject));
                Assert.Equal(0, Get<MobileParty>(instance, partyIds[1]).MemberRoster.GetTroopCount(pupil.CharacterObject));
                var quest = Get<Hero>(instance, giverId).Issue.IssueQuest;
                if (instance == Observer) Assert.Null(quest);
                else
                {
                    Assert.Single(quest.JournalEntries);
                    Assert.Equal(instance == Owner, Campaign.Current.QuestManager.Quests.Contains(quest));
                }
            });
    }

    [Theory]
    [InlineData(Quest.TargetSkillPointDelta - 1, false)]
    [InlineData(Quest.TargetSkillPointDelta, true)]
    public void AuthoritativeSkillProgressUpdatesTheOwnersQuest(int gain, bool ready)
    {
        Accept();
        Server.Call(() => Get<Hero>(Server, pupilId).HeroDeveloper.ChangeSkillLevel(DefaultSkills.OneHanded, gain));
        environment.FlushCoalescer();
        Owner.Call(() =>
        {
            var quest = QuestOf(Owner);
            Assert.Equal(gain, quest._startQuestLog.CurrentProgress);
            Assert.Equal(ready, quest._questCompletedStartConversation);
        });
    }

    [Fact]
    public void SuccessPaysTheGiftAndRewardsOnlyTheOwner()
    {
        Accept();
        var giverRelations = ReadGiverRelations();
        (int Gift, float OwnerRenown, float ObserverRenown) before = default;
        Server.Call(() =>
        {
            before = (QuestOf(Server)._randomForQuestReward,
                Get<MobileParty>(Server, partyIds[0]).ActualClan.Renown,
                Get<MobileParty>(Server, partyIds[1]).ActualClan.Renown);
        });

        Owner.Call(() => QuestOf(Owner).FirstConversationEndConsequence());
        Server.Call(() => Get<Hero>(Server, pupilId).HeroDeveloper.ChangeSkillLevel(DefaultSkills.OneHanded, Quest.TargetSkillPointDelta));
        environment.FlushCoalescer();
        Owner.Call(() => QuestOf(Owner).QuestCompletedWithSuccessAfterConversation());
        environment.FlushCoalescer();

        AssertQuestEnded(IssueOutcome.QuestSuccess, "j0QKnNqK");
        Assert.Equal((giverRelations.Owner + 25, giverRelations.Observer), ReadGiverRelations());
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkTutorReward>());
        Assert.Single(Owner.InternalMessages.GetMessages<NetworkTutorReward>());
        Assert.Empty(Observer.InternalMessages.GetMessages<NetworkTutorReward>());
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                Assert.Equal(before.Gift, JewelryCount(Get<MobileParty>(instance, partyIds[0])));
                Assert.Equal(0, JewelryCount(Get<MobileParty>(instance, partyIds[1])));
            });
        Server.Call(() =>
        {
            var pupil = Get<Hero>(Server, pupilId);
            Assert.Equal(15, CharacterRelationManager.GetHeroRelation(Get<Hero>(Server, heroIds[0]), pupil));
            Assert.Equal(0, CharacterRelationManager.GetHeroRelation(Get<Hero>(Server, heroIds[1]), pupil));
            Assert.Equal(before.OwnerRenown + 5, Get<MobileParty>(Server, partyIds[0]).ActualClan.Renown);
            Assert.Equal(before.ObserverRenown, Get<MobileParty>(Server, partyIds[1]).ActualClan.Renown);
        });
    }

    [Theory]
    [InlineData("dismiss", IssueOutcome.QuestFail, 0, "x3f1w3Gc")]
    [InlineData("timeout", IssueOutcome.QuestTimeOut, -10, "taz5cAtw")]
    [InlineData("leader", IssueOutcome.QuestFail, 0, "JiD05yDw")]
    public void UnsuccessfulEndingsReleaseThePupilWithoutAReward(
        string ending, IssueOutcome expectedOutcome, int giverRelationChange, string endingLogId)
    {
        Accept();
        var giverRelations = ReadGiverRelations();

        switch (ending)
        {
            case "dismiss":
                Server.Call(() => RemoveCompanionAction.ApplyByFire(Get<Hero>(Server, pupilId).CompanionOf, Get<Hero>(Server, pupilId)));
                break;
            case "leader":
                Server.Call(() =>
                {
                    var giver = Get<Hero>(Server, giverId);
                    var pupil = Get<Hero>(Server, pupilId);
                    giver.Clan.SetLeader(pupil);
                    CampaignEventDispatcher.Instance.OnClanLeaderChanged(giver, pupil);
                });
                break;
            case "timeout":
                TimeOutFromOwnersHourlyTick();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(ending));
        }
        environment.FlushCoalescer();

        AssertQuestEnded(expectedOutcome, endingLogId);
        Assert.Equal((giverRelations.Owner + giverRelationChange, giverRelations.Observer), ReadGiverRelations());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkTutorReward>());
        foreach (var instance in Instances)
            instance.Call(() => Assert.Equal(0, JewelryCount(Get<MobileParty>(instance, partyIds[0]))));
    }

    [Fact]
    public void TimeoutOpensTheFarewellOnTheOwnersClient()
    {
        Accept();

        TimeOutFromOwnersHourlyTick();
        environment.FlushCoalescer();

        Assert.Equal(1, farewell.MapChecks);
        Assert.Same(Get<Hero>(Owner, pupilId), Assert.Single(farewell.OpenedWith));
    }

    [Fact]
    public void TwoOwnerHourlyTicksBeforeTheReplyApplyTheTimeoutOnce()
    {
        Accept();
        var giverRelations = ReadGiverRelations();
        var router = Server.Resolve<TestNetworkRouter>();
        router.ReceiveContext = TestNetworkReceiveContext.PollerThread;

        Owner.Call(() =>
        {
            QuestOf(Owner).ChangeQuestDueTime(CampaignTime.DaysFromNow(-1));
            Campaign.Current.QuestManager.HourlyTick();
            Campaign.Current.QuestManager.HourlyTick();
        });

        var requests = Owner.NetworkSentMessages.GetMessages<RequestQuestOutcome>().ToArray();
        Assert.Equal(2, requests.Length);
        Assert.All(requests, request => Assert.Equal(IssueOutcome.QuestTimeOut, request.Outcome));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());

        environment.PumpAndFlush();

        AssertQuestEnded(IssueOutcome.QuestTimeOut, "taz5cAtw");
        Assert.Equal((giverRelations.Owner - 10, giverRelations.Observer), ReadGiverRelations());
        Assert.Same(Get<Hero>(Owner, pupilId), Assert.Single(farewell.OpenedWith));
    }

    private void TimeOutFromOwnersHourlyTick()
    {
        Server.Call(() =>
        {
            QuestOf(Server).ChangeQuestDueTime(CampaignTime.DaysFromNow(-1));
            CampaignEventDispatcher.Instance.HourlyTick();
        });
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());

        Owner.Call(() =>
        {
            QuestOf(Owner).ChangeQuestDueTime(CampaignTime.DaysFromNow(-1));
            Campaign.Current.QuestManager.HourlyTick();
        });
        Assert.Equal(IssueOutcome.QuestTimeOut, Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestOutcome>()).Outcome);
    }

    private sealed class FarewellConversationRecorder : ITutorFarewellConversation
    {
        public int MapChecks { get; private set; }
        public List<Hero> OpenedWith { get; } = new();

        public bool CanOpen()
        {
            MapChecks++;
            return true;
        }

        public void Open(Hero pupil) => OpenedWith.Add(pupil);
    }

    private (int Owner, int Observer) ReadGiverRelations()
    {
        (int Owner, int Observer) relations = default;
        Server.Call(() =>
        {
            var giver = Get<Hero>(Server, giverId);
            relations = (CharacterRelationManager.GetHeroRelation(Get<Hero>(Server, heroIds[0]), giver),
                CharacterRelationManager.GetHeroRelation(Get<Hero>(Server, heroIds[1]), giver));
        });
        return relations;
    }

    private void AssertQuestEnded(IssueOutcome outcome, string endingLogId)
    {
        Assert.Equal(outcome, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        AssertEndingJournal(endingLogId, failed: outcome == IssueOutcome.QuestTimeOut);
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                Assert.Null(Get<Hero>(instance, giverId).Issue);
                AssertPupilReleased(instance);
            });
    }

    private void AssertPupilReleased(EnvironmentInstance instance)
    {
        var pupil = Get<Hero>(instance, pupilId);
        Assert.Null(pupil.CompanionOf);
        Assert.Equal(0, Get<MobileParty>(instance, partyIds[0]).MemberRoster.GetTroopCount(pupil.CharacterObject));
        foreach (var skill in Skills.All) Assert.Equal(originalFocus[skill.StringId], pupil.HeroDeveloper.GetFocus(skill));
    }

    private void AssertEndingJournal(string endingLogId, bool failed = false)
    {
        var finalJournal = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkTutorJournal>(),
            message => message.Entries.Any(entry => entry.Text.GetID() == endingLogId));
        Assert.Equal(failed, finalJournal.Failed);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueJournal>());
        Assert.Single(Owner.InternalMessages.GetMessages<NetworkTutorJournal>(),
            message => message.Entries.Any(entry => entry.Text.GetID() == endingLogId));
        Assert.Empty(Observer.InternalMessages.GetMessages<NetworkTutorJournal>());
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                var archive = Campaign.Current.LogEntryHistory.FindLastGameActionLog((JournalLogEntry entry) => entry.RelatedHero == Get<Hero>(instance, giverId));
                if (instance == Observer)
                {
                    Assert.Null(archive);
                    return;
                }
                Assert.NotNull(archive);
                Assert.Single(archive.GetEntries(), entry => entry.LogText.GetID() == endingLogId);
            });
    }

    [Fact]
    public void OnlyThePupilIsRestrictedOnTheServerAndObserver()
    {
        Accept();
        foreach (var instance in new[] { Server, Observer })
            instance.Call(() =>
            {
                var pupil = Get<Hero>(instance, pupilId);
                var canLeadParty = true;
                Campaign.Current.QuestManager.CanHeroLeadParty(pupil, ref canLeadParty);
                Assert.False(canLeadParty);
                var canMarry = true;
                Campaign.Current.QuestManager.CanHeroMarry(pupil, ref canMarry);
                Assert.False(canMarry);

                var giver = Get<Hero>(instance, giverId);
                canLeadParty = true;
                Campaign.Current.QuestManager.CanHeroLeadParty(giver, ref canLeadParty);
                Assert.True(canLeadParty);
                canMarry = true;
                Campaign.Current.QuestManager.CanHeroMarry(giver, ref canMarry);
                Assert.True(canMarry);
            });
    }

    [Fact]
    public void OwnerRejoiningAfterTheDeadlineDoesNotRestoreTheDismissedQuest()
    {
        Accept();
        var giverRelations = ReadGiverRelations();
        Quest ownerQuest = null!;
        Owner.Call(() =>
        {
            ownerQuest = QuestOf(Owner);
            Assert.False(ownerQuest.QuestDueTime.IsPast);
        });

        var router = Server.Resolve<TestNetworkRouter>();
        router.Disconnect(Owner.NetPeer);
        long afterDeadline = 0;
        Server.Call(() =>
        {
            var deadline = QuestOf(Server).QuestDueTime;
            Assert.False(deadline.IsPast);
            afterDeadline = deadline.NumTicks + CampaignTime.Hours(1).NumTicks;
            Server.Resolve<IPlayerManager>().ClearPeer(Owner.NetPeer);
            Server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(Owner.NetPeer, default));
        });
        environment.FlushCoalescer();

        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Empty(Owner.InternalMessages.GetMessages<NetworkIssueFinalized>());
        foreach (var instance in new[] { Server, Observer })
            instance.Call(() =>
            {
                Assert.Null(Get<Hero>(instance, giverId).Issue);
                AssertPupilReleased(instance);
            });

        Server.Call(() => Campaign.Current.MapTimeTracker._numTicks = afterDeadline);
        Owner.Call(() =>
        {
            Campaign.Current.MapTimeTracker._numTicks = afterDeadline;
            Assert.True(ownerQuest.QuestDueTime.IsPast);
            Assert.True(ownerQuest.IsOngoing);
        });

        router.Reconnect(Owner.NetPeer);
        environment.ConnectRegisteredPlayer(Owner, Controller(0));
        Server.SimulateMessage(this, new PlayerCampaignEntered(Owner.NetPeer));
        environment.PumpAndFlush();

        var snapshot = Assert.Single(Owner.InternalMessages.GetMessages<NetworkIssueOwnershipSnapshot>());
        Assert.Empty(snapshot.Owners ?? Array.Empty<IssueOwnershipData>());
        Owner.Call(() =>
        {
            Assert.True(ownerQuest.IsFinalized);
            Assert.Null(Get<Hero>(Owner, giverId).Issue);
            Campaign.Current.QuestManager.HourlyTick();
        });
        Assert.Empty(Owner.NetworkSentMessages.GetMessages<RequestQuestOutcome>());
        Assert.Empty(farewell.OpenedWith);
        Assert.Equal(giverRelations, ReadGiverRelations());
    }

    [Fact]
    public void ServerStartupDismissalReleasesThePupilEverywhere()
    {
        Accept();
        Server.Call(() =>
        {
            // Startup restores the quest from the save before the owner registry is populated.
            Server.Resolve<IIssueOwnershipRegistry>().Remove(giverId);
            Server.Resolve<IMessageBroker>().Publish(this, new AllGameObjectsRegistered());
        });
        environment.FlushCoalescer();

        Server.Call(() => Assert.Null(Get<Hero>(Server, giverId).Issue));
        foreach (var instance in Instances)
            instance.Call(() => AssertPupilReleased(instance));
    }

    [Fact]
    public void PupilDeathFailsTheQuestWithoutAReward()
    {
        Accept();
        var giverRelations = ReadGiverRelations();

        Kill(pupilId);
        environment.FlushCoalescer();

        Assert.Equal(IssueOutcome.QuestFail, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Owner.Call(() => Assert.Empty(Campaign.Current.QuestManager.Quests));
        AssertEndingJournal("abmSQFR5");
        Assert.Equal((giverRelations.Owner - 40, giverRelations.Observer), ReadGiverRelations());
        foreach (var instance in Instances)
            instance.Call(() => Assert.Equal(0, JewelryCount(Get<MobileParty>(instance, partyIds[0]))));
    }

    private static int JewelryCount(MobileParty party) => party.ItemRoster
        .Where(entry => entry.EquipmentElement.Item?.ItemCategory == DefaultItemCategories.Jewelry).Sum(entry => entry.Amount);

    [Fact]
    public void RefusedIntroductionIsOfferedAgainOnTheOwnersClient()
    {
        Accept();
        Server.Call(() =>
        {
            var party = Get<MobileParty>(Server, partyIds[0]);
            var pupil = Get<Hero>(Server, pupilId);
            party.MemberRoster.AddToCounts(pupil.CharacterObject, -1);
            using var allowed = new AllowedThread();
            pupil.StayingInSettlement = Get<Settlement>(Server, settlementId);
            party.CurrentSettlement = null;
        });
        var sentJournalCount = Server.NetworkSentMessages.GetMessages<NetworkTutorJournal>().Count();
        Owner.Call(() => QuestOf(Owner).FirstConversationEndConsequence());
        environment.FlushCoalescer();
        var request = Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal((byte)LordsNeedsTutorBranch.Introduction, request.Proof);
        var journal = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkTutorJournal>().Skip(sentJournalCount));
        Assert.False(journal.FirstConversation);
        Server.Call(() => Assert.False(QuestOf(Server)._firstConversationInitialized));
        Owner.Call(() => Assert.False(QuestOf(Owner)._firstConversationInitialized));
    }

}
