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
        giverId = environment.CreateRegisteredObject<Hero>();
        pupilId = environment.CreateRegisteredObject<Hero>();
        settlementId = environment.CreateRegisteredObject<Settlement>();
        jewelryId = environment.CreateRegisteredObject<ItemObject>();
        partyIds = environment.Clients.Select(_ => environment.CreateRegisteredObject<MobileParty>()).ToArray();
        heroIds = new string[2];
        Server.Call(() =>
        {
            for (var i = 0; i < 2; i++)
            {
                var party = Get<MobileParty>(Server, partyIds[i]);
                Assert.True(Server.ObjectManager.TryGetId(party.LeaderHero, out heroIds[i]));
                Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(new Player(Controller(i), heroIds[i], partyIds[i], "", "")));
            }
        });
        for (var i = 0; i < 2; i++)
        {
            var client = environment.Clients.ElementAt(i);
            environment.ConnectRegisteredPlayer(client, Controller(i));
            client.Resolve<IControllerIdProvider>().SetControllerId(Controller(i));
        }
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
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
                    var giver = Get<Hero>(instance, giverId);
                    var pupil = Get<Hero>(instance, pupilId);
                    var settlement = Get<Settlement>(instance, settlementId);
                    giver.Clan.SetLeader(giver);
                    pupil.Clan = giver.Clan;
                    pupil.SetBirthDay(CampaignTime.YearsFromNow(-18));
                    pupil.StayingInSettlement = settlement;
                    giver.StayingInSettlement = settlement;
                    for (var i = 0; i < 2; i++)
                    {
                        var party = Get<MobileParty>(instance, partyIds[i]);
                        party.CurrentSettlement = settlement;
                        party.ActualClan.Tier = 2;
                        if (instance != Server)
                            Assert.True(instance.Resolve<IPlayerManager>().AddPlayer(new Player(Controller(i), heroIds[i], partyIds[i], "", "")));
                    }
                    if (instance != Server)
                    {
                        var index = instance == Owner ? 0 : 1;
                        Game.Current.PlayerTroop = Get<Hero>(instance, heroIds[index]).CharacterObject;
                        Campaign.Current.MainParty = Get<MobileParty>(instance, partyIds[index]);
                        Campaign.Current.PlayerDefaultFaction = Get<Hero>(instance, heroIds[index]).Clan;
                    }
                }
            });
        Server.Call(() =>
        {
            foreach (var skill in Skills.All) originalFocus[skill.StringId] = Get<Hero>(Server, pupilId).HeroDeveloper.GetFocus(skill);
        });
        CreateIssue(giverId, pupilId);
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

    private void CreateIssue(string giver, string pupil) => Server.Call(() =>
    {
        var young = Get<Hero>(Server, pupil);
        var potential = new PotentialIssueData((in PotentialIssueData _, Hero owner) => new Issue(owner, young), typeof(Issue), IssueBase.IssueFrequency.Common);
        Assert.True(Campaign.Current.IssueManager.CreateNewIssue(in potential, Get<Hero>(Server, giver)));
    });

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
    [InlineData(15, false)]
    [InlineData(30, true)]
    public void AuthoritativeSkillProgressUpdatesOnlyTheOwnersQuest(int gain, bool ready)
    {
        Accept();
        Server.Call(() => Get<Hero>(Server, pupilId).HeroDeveloper.ChangeSkillLevel(DefaultSkills.OneHanded, gain));
        environment.FlushCoalescer();
        Owner.Call(() =>
        {
            var quest = QuestOf(Owner);
            Assert.Equal(Math.Min(gain, 30), quest._startQuestLog.CurrentProgress);
            Assert.Equal(ready, quest._questCompletedStartConversation);
        });
        Observer.Call(() => Assert.Null(Get<Hero>(Observer, giverId).Issue.IssueQuest));
    }

    [Theory]
    [InlineData("success", IssueOutcome.QuestSuccess, 25)]
    [InlineData("dismiss", IssueOutcome.QuestFail, 0)]
    [InlineData("timeout", IssueOutcome.QuestTimeOut, -10)]
    [InlineData("leader", IssueOutcome.QuestFail, 0)]
    public void TerminalFlowsEndTheOwnerQuestAndCleanUpThePupil(string ending, IssueOutcome expectedOutcome, int giverRelationChange)
    {
        Accept();
        var expectedGift = 0;
        float ownerRenown = 0, observerRenown = 0;
        int ownerGiverRelation = 0, observerGiverRelation = 0;
        string? endingLogId = null;
        Server.Call(() =>
        {
            var quest = QuestOf(Server);
            endingLogId = expectedOutcome switch
            {
                IssueOutcome.QuestSuccess => quest.SuccessQuestLogText.GetID(),
                IssueOutcome.QuestTimeOut => quest.FailTimedOutQuestLogText.GetID(),
                _ => null,
            };
            expectedGift = quest._randomForQuestReward;
            ownerRenown = Get<MobileParty>(Server, partyIds[0]).ActualClan.Renown;
            observerRenown = Get<MobileParty>(Server, partyIds[1]).ActualClan.Renown;
            var giver = Get<Hero>(Server, giverId);
            ownerGiverRelation = CharacterRelationManager.GetHeroRelation(Get<Hero>(Server, heroIds[0]), giver);
            observerGiverRelation = CharacterRelationManager.GetHeroRelation(Get<Hero>(Server, heroIds[1]), giver);
        });
        switch (ending)
        {
            case "success":
                Owner.Call(() => QuestOf(Owner).FirstConversationEndConsequence());
                Server.Call(() => Get<Hero>(Server, pupilId).HeroDeveloper.ChangeSkillLevel(DefaultSkills.OneHanded, 30));
                environment.FlushCoalescer();
                Owner.Call(() => QuestOf(Owner).QuestCompletedWithSuccessAfterConversation());
                break;
            case "dismiss":
                Server.Call(() => RemoveCompanionAction.ApplyByFire(Get<Hero>(Server, pupilId).CompanionOf, Get<Hero>(Server, pupilId)));
                break;
            case "leader":
                Server.Call(() => CampaignEventDispatcher.Instance.OnClanLeaderChanged(Get<Hero>(Server, giverId), Get<Hero>(Server, pupilId)));
                break;
            case "timeout":
                Server.Call(() =>
                {
                    ((Quest)Get<Hero>(Server, giverId).Issue.IssueQuest).ChangeQuestDueTime(CampaignTime.DaysFromNow(-1));
                    CampaignEventDispatcher.Instance.HourlyTick();
                });
                break;
        }
        environment.FlushCoalescer();
        Assert.Equal(expectedOutcome, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        var success = expectedOutcome == IssueOutcome.QuestSuccess;
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                var pupil = Get<Hero>(instance, pupilId);
                Assert.Null(Get<Hero>(instance, giverId).Issue);
                Assert.Null(pupil.CompanionOf);
                foreach (var skill in Skills.All) Assert.Equal(originalFocus[skill.StringId], pupil.HeroDeveloper.GetFocus(skill));
                Assert.Equal(0, Get<MobileParty>(instance, partyIds[0]).MemberRoster.GetTroopCount(pupil.CharacterObject));
                Assert.Equal(0, JewelryCount(Get<MobileParty>(instance, partyIds[1])));
                var jewels = JewelryCount(Get<MobileParty>(instance, partyIds[0]));
                Assert.Equal(success ? expectedGift : 0, jewels);
                var archive = Campaign.Current.LogEntryHistory.FindLastGameActionLog((JournalLogEntry entry) => entry.RelatedHero == Get<Hero>(instance, giverId));
                if (instance == Observer)
                {
                    Assert.Null(archive);
                    return;
                }
                Assert.NotNull(archive);
                if (endingLogId != null)
                    Assert.Single(archive.GetEntries(), entry => entry.LogText.GetID() == endingLogId);
            });
        var rewards = Server.NetworkSentMessages.GetMessages<NetworkTutorReward>();
        var ownerRewards = Owner.InternalMessages.GetMessages<NetworkTutorReward>();
        if (success)
        {
            Assert.Single(rewards);
            Assert.Single(ownerRewards);
        }
        else
        {
            Assert.Empty(rewards);
            Assert.Empty(ownerRewards);
        }
        Assert.Empty(Observer.InternalMessages.GetMessages<NetworkTutorReward>());
        Server.Call(() =>
        {
            var pupil = Get<Hero>(Server, pupilId);
            var giver = Get<Hero>(Server, giverId);
            var owner = Get<Hero>(Server, heroIds[0]);
            var observer = Get<Hero>(Server, heroIds[1]);
            Assert.Equal(success, CharacterRelationManager.GetHeroRelation(owner, pupil) > 0);
            Assert.Equal(0, CharacterRelationManager.GetHeroRelation(observer, pupil));
            Assert.Equal(ownerGiverRelation + giverRelationChange, CharacterRelationManager.GetHeroRelation(owner, giver));
            Assert.Equal(observerGiverRelation, CharacterRelationManager.GetHeroRelation(observer, giver));
            Assert.Equal(success, Get<MobileParty>(Server, partyIds[0]).ActualClan.Renown > ownerRenown);
            Assert.Equal(observerRenown, Get<MobileParty>(Server, partyIds[1]).ActualClan.Renown);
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
