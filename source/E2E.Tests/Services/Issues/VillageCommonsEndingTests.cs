using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;
using GameInterface.Services.MapEvents.Patches;
using HarmonyLib;
using Helpers;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace E2E.Tests.Services.Issues;

public class VillageCommonsEndingTests : MapEventTestBase
{
    private const int Reward = 850;
    // The test campaign has no encyclopedia pages for links in the quest logs.
    private static readonly MethodBase[] TextLinks =
    {
        AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.GetCharacterProperties)),
        AccessTools.PropertyGetter(typeof(Settlement), nameof(Settlement.EncyclopediaLinkWithName)),
        AccessTools.PropertyGetter(typeof(Hero), nameof(Hero.EncyclopediaLinkWithName)),
    };

    private readonly QuestScenario scenario;
    private readonly Quest quest;
    private readonly Quest local;
    private readonly string troopId;
    private Hero Owner => Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);

    public VillageCommonsEndingTests(ITestOutputHelper output) : base(output)
    {
        scenario = new QuestScenario(TestEnvironment, giver => new Issue(giver));
        troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var headmanId = TestEnvironment.CreateRegisteredObject<Hero>();
        var villageId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var pastureId = TestEnvironment.CreateRegisteredObject<Settlement>();
        quest = Attach(Server);
        local = Attach(scenario.ClientA);
        scenario.ClientA.Call(() => local.StartQuest());

        Quest Attach(EnvironmentInstance instance)
        {
            // The constructor looks up the headman among a populated village's notables.
            var escort = (Quest)scenario.AttachQuest(instance, giver =>
            {
                giver.StayingInSettlement = instance.GetRegisteredObject<Settlement>(villageId);
                giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
                var target = instance.GetRegisteredObject<Settlement>(pastureId);
                ((Issue)giver.Issue)._targetSettlement = target;
                var headman = instance.GetRegisteredObject<Hero>(headmanId);
                headman.Occupation = Occupation.Headman;
                headman.StayingInSettlement = target;
                var attached = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
                attached.StringId = attached._questId = "commons_escort";
                attached.QuestGiver = giver;
                attached.QuestDueTime = CampaignTime.DaysFromNow(6f);
                attached._rewardGold = Reward;
                attached._taskList = new MBList<QuestTaskBase>();
                AccessTools.Field(typeof(QuestBase), nameof(QuestBase._journalEntries)).SetValue(attached, new MBList<JournalLog>());
                AccessTools.Field(typeof(QuestBase), nameof(QuestBase.RewardGold)).SetValue(attached, Reward);
                AccessTools.Field(typeof(Quest), nameof(Quest._targetSettlement)).SetValue(attached, target);
                AccessTools.Field(typeof(Quest), nameof(Quest._headmanNotable)).SetValue(attached, headman);
                return attached;
            });
            instance.Call(() => Assert.True(instance.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA)));
            return escort;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ConversationEndingAppliesOnceToTheOwner(bool surrender, bool alreadyFighting)
    {
        var rivalId = alreadyFighting
            ? CreateServerMapEvent(attackerId: scenario.OtherPartyId).DefenderPartyId
            : TestEnvironment.CreateRegisteredObject<MobileParty>();
        BindParties(TestEnvironment.CreateRegisteredObject<MobileParty>(), rivalId);
        SeedPartyTroopOnAll(scenario.OwnerPartyId, troopId, 15);
        var gold = 0;
        var relation = 0;
        Server.Call(() =>
        {
            gold = Owner.Gold;
            relation = Owner.GetRelation(quest._headmanNotable);
        });

        scenario.ClientA.Call(() =>
        {
            if (surrender) local.SuccessWithVillagersSurrender();
            else local.FailWithAcceptingCounterOffer();
        }, TextLinks);
        TestEnvironment.FlushCoalescer();
        Assert.Single(scenario.ClientA.NetworkSentMessages.GetMessages<RequestQuestBranch>());

        if (alreadyFighting)
        {
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
            Server.Call(() =>
            {
                Assert.True(quest.IsOngoing);
                Assert.Empty(quest.JournalEntries);
                Assert.Equal(gold, Owner.Gold);
                Assert.Equal(relation, Owner.GetRelation(quest._headmanNotable));
            });
            return;
        }

        AssertEnding(surrender ? IssueOutcome.QuestSuccess : IssueOutcome.QuestFail, surrender ? "avMQKUoJ" : "zJujFbXU");
        Server.Call(() =>
        {
            Assert.Equal(gold + (surrender ? Reward : 0), Owner.Gold);
            Assert.Equal(relation + (surrender ? -3 : 3), Owner.GetRelation(quest._headmanNotable));
        });
    }

    [Fact]
    public void HerdsmenJoinTheOwnersSideWhenTheBattleIsClosedToAiParties()
    {
        var previous = ModConfigProvider.ModOptions;
        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData { PlayerBattleAiJoinWindowHours = 0 });
        try
        {
            var battle = CreateServerMapEvent(attackerId: scenario.OtherPartyId);
            var herdersId = TestEnvironment.CreateRegisteredObject<MobileParty>();
            BindParties(herdersId, battle.DefenderPartyId);
            Server.Call(() => Assert.True(InteractionPatches.IsClosedToAiJoins(
                Server.GetRegisteredObject<MapEvent>(battle.MapEventId))));

            JoinServerPartyToSide(battle.MapEventId, scenario.OwnerPartyId, BattleSideEnum.Attacker);
            foreach (var instance in Clients.Append(Server))
            {
                instance.Call(() =>
                {
                    var side = instance.GetRegisteredObject<MapEvent>(battle.MapEventId).AttackerSide;
                    var owner = instance.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId);
                    var herders = instance.GetRegisteredObject<MobileParty>(herdersId);
                    Assert.Same(side, owner.MapEventSide);
                    Assert.Same(side, herders.MapEventSide);
                    Assert.Single(side.Parties, member => member.Party == herders.Party);
                });
            }
        }
        finally
        {
            ModConfigProvider.ModOptions = previous;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void StagedBattleFailsTheQuestOnceAfterFiveHoursUnlessAPlayerJoined(bool captive, bool joined)
    {
        var battle = StageBattle();
        if (joined) JoinServerPartyToSide(battle.MapEventId, scenario.OwnerPartyId, BattleSideEnum.Defender);
        Server.Call(() =>
        {
            var fight = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
            var other = Server.GetRegisteredObject<Hero>(scenario.OtherHeroId);
            if (captive) QuestScenario.CaptureOwner(Server, Owner, other.PartyBelongedTo, partyRegistered: false);
            using var caller = new MainHeroSubstitutionScope(other, other.PartyBelongedTo);
            Assert.Equal(!joined, fight.IsInvulnerable);
            // The bootstrap pins CampaignTime.Now to zero. ElapsedHoursUntilNow reads the map clock.
            var now = Campaign.Current.MapTimeTracker.Now;
            fight._mapEventStartTime = now - CampaignTime.Hours(5f);
            Assert.Equal(5f, fight.BattleStartTime.ElapsedHoursUntilNow);
            CampaignEventDispatcher.Instance.HourlyTick();
            Assert.True(quest.IsOngoing);
            fight._mapEventStartTime = now - CampaignTime.Hours(6f);
            Assert.Equal(6f, fight.BattleStartTime.ElapsedHoursUntilNow);
            CampaignEventDispatcher.Instance.HourlyTick();
            Assert.Equal(joined, quest.IsOngoing);
            Assert.Equal(!joined, fight.IsFinalized);
        }, MapEventDisabledMethods.Concat(TextLinks));
        Server.PumpGameThread();

        if (joined) Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        else AssertEnding(IssueOutcome.QuestFail, "117W31dZ");
    }

    [Fact]
    public void OwnerWinPaysOnceAndRemovesBothPartiesAfterTheBattle()
    {
        var battle = StageBattle();
        JoinServerPartyToSide(battle.MapEventId, scenario.OwnerPartyId, BattleSideEnum.Defender);
        var gold = 0;
        var herders = quest._herdersMobileParty;
        var rival = quest._rivalMobileParty;
        Server.Call(() =>
        {
            gold = Owner.Gold;
            var fight = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
            fight.BattleState = BattleState.DefenderVictory;
            fight.FinalizeEvent();
            Assert.True(herders.IsActive && rival.IsActive);
        }, BattleResultDisabledMethods.Concat(TextLinks));

        Server.PumpGameThread();
        AssertEnding(IssueOutcome.QuestSuccess, "YbBObxLH");
        Server.Call(() =>
        {
            Assert.Equal(gold + Reward, Owner.Gold);
            Assert.False(herders.IsActive);
            Assert.False(rival.IsActive);
        });
    }

    private MapEventContext StageBattle()
    {
        var battle = CreateServerMapEvent();
        BindParties(battle.DefenderPartyId, battle.AttackerPartyId);
        Server.Call(() =>
        {
            quest._battleStarted = true;
            Server.GetRegisteredObject<MapEvent>(battle.MapEventId).IsInvulnerable = true;
        });
        return battle;
    }

    private void BindParties(string herdersId, string rivalId)
    {
        // A party with no healthy troops would disappear on detach even if the cleanup never ran.
        SeedPartyTroopOnAll(herdersId, troopId, 5);
        SeedPartyTroopOnAll(rivalId, troopId, 10);
        Server.Call(() =>
        {
            quest._herdersMobileParty = Server.GetRegisteredObject<MobileParty>(herdersId);
            quest._rivalMobileParty = Server.GetRegisteredObject<MobileParty>(rivalId);
            quest._herdersMobileParty.SetPartyUsedByQuest(true);
            quest._rivalMobileParty.SetPartyUsedByQuest(true);
            Server.Resolve<IVillageCommonsParties>().TrackAndSend(quest);
        });
    }

    private void AssertEnding(IssueOutcome outcome, string logId)
    {
        TestEnvironment.FlushCoalescer();
        Assert.Equal(outcome, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        var journal = Assert.Single(scenario.ClientA.InternalMessages.GetMessages<NetworkIssueJournal>());
        Assert.Single(journal.Logs, entry => entry.Text.GetID() == logId);
        scenario.ClientA.Call(() => Assert.Single(local.JournalEntries, entry => entry.LogText.GetID() == logId));
        Assert.Empty(scenario.ClientB.InternalMessages.GetMessages<NetworkIssueJournal>());
    }
}
