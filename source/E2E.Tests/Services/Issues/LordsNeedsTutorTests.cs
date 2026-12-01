using Common.Messaging;
using Common.Network.Messages;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using HarmonyLib;
using GameInterface.Services.Entity;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.CreationCapture;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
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
    private EnvironmentInstance Server => environment.Server;
    private EnvironmentInstance Owner => environment.Clients.First();
    private EnvironmentInstance Observer => environment.Clients.Last();
    private IEnumerable<EnvironmentInstance> Instances => environment.Clients.Prepend(Server);

    public LordsNeedsTutorTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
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
        ConfirmAcceptance();
        Owner.Call(() => QuestOf(Owner).QuestAcceptedConsequences());
        environment.FlushCoalescer();
    }

    private void ConfirmAcceptance()
    {
        QuestScenario.AcceptIssue(Owner, giverId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>());
    }

    [Fact]
    public void CreationUsesTheServersPupil()
    {
        foreach (var instance in Instances)
            instance.Call(() => Assert.Same(Get<Hero>(instance, pupilId), Assert.IsType<Issue>(Get<Hero>(instance, giverId).Issue)._youngHero));
    }

    [Fact]
    public void CreationDoesNotSendACaptureForAnUnregisteredPupil()
    {
        var secondGiverId = environment.CreateRegisteredObject<Hero>();
        var otherPupilId = environment.CreateRegisteredObject<Hero>();
        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            var giver = Get<Hero>(Server, secondGiverId);
            var pupil = Get<Hero>(Server, otherPupilId);
            using (new AllowedThread()) SetUpTutorHeroes(giver, pupil, Get<Settlement>(Server, settlementId));
            Assert.True(Server.ObjectManager.Remove(pupil));
            // The test broker propagates the exception through its reflective subscriber call.
            var error = Record.Exception(() => CreateIssue(giver, pupil));
            Assert.IsType<InvalidDataException>(error?.GetBaseException());
        });
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueCreated>());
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
                Server.Call(() => CampaignEventDispatcher.Instance.OnClanLeaderChanged(Get<Hero>(Server, giverId), Get<Hero>(Server, pupilId)));
                break;
            case "timeout":
                Server.Call(() =>
                {
                    QuestOf(Server).ChangeQuestDueTime(CampaignTime.DaysFromNow(-1));
                    CampaignEventDispatcher.Instance.HourlyTick();
                });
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
    public void CancellationBeforeTheServerStartsTrainingStillSendsTheEndingJournal()
    {
        // Leave the server's quest attached to its issue, before the acceptance consequence grants the pupil.
        using (var start = new MethodCallRecorder(AccessTools.Method(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))))
        {
            ConfirmAcceptance();
            Assert.Equal(1, start.CountFor(Server));
        }
        Quest ownerQuest = null!;
        Owner.Call(() =>
        {
            ownerQuest = QuestOf(Owner);
            using (new AllowedThread()) ownerQuest.StartQuest();
        });

        var endingLog = new TextObject("{=tutor_test_early_cancel}The agreement ended before training began.");
        Server.Call(() =>
        {
            var quest = QuestOf(Server);
            Assert.Null(quest._startQuestLog);
            using var owner = new MainHeroSubstitutionScope(Get<Hero>(Server, heroIds[0]), Get<MobileParty>(Server, partyIds[0]));
            quest.CompleteQuestWithCancel(endingLog);
        });
        environment.FlushCoalescer();

        AssertQuestEnded(IssueOutcome.QuestCancel, endingLog.GetID());
        Owner.Call(() => Assert.Null(ownerQuest._startQuestLog));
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
        var finalJournal = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkTutorJournal>(),
            message => message.Entries.Any(entry => entry.Text.GetID() == endingLogId));
        Assert.Equal(outcome == IssueOutcome.QuestTimeOut, finalJournal.Failed);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueJournal>());
        Assert.Single(Owner.InternalMessages.GetMessages<NetworkTutorJournal>(),
            message => message.Entries.Any(entry => entry.Text.GetID() == endingLogId));
        Assert.Empty(Observer.InternalMessages.GetMessages<NetworkTutorJournal>());
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                var pupil = Get<Hero>(instance, pupilId);
                Assert.Null(Get<Hero>(instance, giverId).Issue);
                Assert.Null(pupil.CompanionOf);
                foreach (var skill in Skills.All) Assert.Equal(originalFocus[skill.StringId], pupil.HeroDeveloper.GetFocus(skill));
                Assert.Equal(0, Get<MobileParty>(instance, partyIds[0]).MemberRoster.GetTroopCount(pupil.CharacterObject));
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
    public void ServerMirrorKeepsThePupilRestrictionsWithoutStartingQuestListeners()
    {
        Accept();
        Server.Call(() =>
        {
            Assert.DoesNotContain(QuestOf(Server), Campaign.Current.QuestManager._quests);
            var pupil = Get<Hero>(Server, pupilId);
            var result = true;
            Campaign.Current.QuestManager.CanHeroLeadParty(pupil, ref result);
            Assert.False(result);
            result = true;
            Campaign.Current.QuestManager.CanHeroMarry(pupil, ref result);
            Assert.False(result);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DismissalCleansUpThePupilWhenOwnerOrServerLeaves(bool serverRestart)
    {
        Accept();
        Server.Call(() =>
        {
            if (serverRestart)
            {
                Server.Resolve<IIssueOwnershipRegistry>().Remove(giverId);
                Server.Resolve<IMessageBroker>().Publish(this, new GameInterface.Registry.Messages.AllGameObjectsRegistered());
            }
            else
            {
                Server.Resolve<IPlayerManager>().ClearPeer(Owner.NetPeer);
                Server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(Owner.NetPeer, default));
            }
        });
        environment.FlushCoalescer();
        foreach (var instance in Instances.Where(instance => serverRestart || instance != Owner))
            instance.Call(() =>
            {
                var pupil = Get<Hero>(instance, pupilId);
                if (instance == Server) Assert.Null(Get<Hero>(instance, giverId).Issue);
                Assert.Null(pupil.CompanionOf);
                foreach (var skill in Skills.All) Assert.Equal(originalFocus[skill.StringId], pupil.HeroDeveloper.GetFocus(skill));
                Assert.Equal(0, Get<MobileParty>(instance, partyIds[0]).MemberRoster.GetTroopCount(pupil.CharacterObject));
            });
    }

    [Fact]
    public void PupilDeathFailsTheQuestWithoutAReward()
    {
        Accept();
        KillPupil();
        Assert.Equal(IssueOutcome.QuestFail, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Owner.Call(() => Assert.Empty(Campaign.Current.QuestManager.Quests));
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
            using (new AllowedThread()) Get<Hero>(Server, heroIds[0]).ChangeState(Hero.CharacterStates.Prisoner);
        });
        Owner.Call(() => QuestOf(Owner).FirstConversationEndConsequence());
        environment.FlushCoalescer();
        Server.Call(() => Assert.False(QuestOf(Server)._firstConversationInitialized));
        Owner.Call(() => Assert.False(QuestOf(Owner)._firstConversationInitialized));
    }

}
