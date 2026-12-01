using Common.Messaging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Participation;
using HarmonyLib;
using Helpers;
using SandBox.GauntletUI.Map;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using Xunit.Abstractions;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace E2E.Tests.Services.Issues;

public class GangLeaderNeedsToOffloadStolenGoodsTests : IDisposable
{
    private const int Price = 100;
    private const int StartingGold = 1000;

    private static readonly MethodBase[] MapEventDisabledMethods =
    {
        AccessTools.Method(typeof(GauntletMapEventVisual), nameof(GauntletMapEventVisual.Initialize)),
    };

    // The quest's texts read encyclopedia links the test heroes don't have
    private static readonly MethodBase[] TextDisabledMethods =
    {
        AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.GetCharacterProperties)),
    };

    private readonly StubIssueQuestGenerator quests = new();
    private readonly StubIssuePreconditions preconditions = new(QuestScenario.IssueType);
    private readonly QuestScenario scenario;
    private readonly string hideoutId;
    private readonly Quest serverQuest;
    private readonly Quest clientQuest;

    // The branch bodies need a whole quest, so only their calls are counted
    private readonly MethodCallRecorder handIns = new(Priority.Last,
        AccessTools.Method(typeof(Quest), nameof(Quest.SucceedQuestByPayingAndKeepingTheGoods)),
        AccessTools.Method(typeof(Quest), nameof(Quest.FailQuestByKeepingTheGoods)));
    private readonly MethodCallRecorder losses = new(Priority.Last,
        AccessTools.Method(typeof(Quest), nameof(Quest.FailQuestByLosingHideoutBattle)));

    private E2ETestEnvironment TestEnvironment { get; }
    private EnvironmentInstance Server => scenario.Server;
    private EnvironmentInstance Owner => scenario.ClientA;

    public GangLeaderNeedsToOffloadStolenGoodsTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
        scenario = new QuestScenario(TestEnvironment);
        scenario.Accept(Owner);

        hideoutId = CreateHideout();
        serverQuest = AttachQuest(Server);
        clientQuest = AttachQuest(Owner);
    }

    public void Dispose()
    {
        losses.Dispose();
        handIns.Dispose();
        TestEnvironment.Dispose();
        quests.Dispose();
        preconditions.Dispose();
    }

    [Fact]
    public void PayingTheHideoutLeaderChargesTheOwnerOnceAndAllowsThePaidHandIn()
    {
        PutOwnerInHideout();

        ChooseDealLine(GangLeaderDeal.Pay);
        ChooseDealLine(GangLeaderDeal.Pay);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(scenario.OwnerHeroId, out var owner));
            Assert.Equal(StartingGold - Price, owner.Gold);
            Assert.True(serverQuest._isPayingForGoods);
            Assert.True(serverQuest._playerHasTheGoods);
        });
        Owner.Call(() =>
        {
            Assert.True(clientQuest._isPayingForGoods);
            Assert.True(clientQuest._playerHasTheGoods);
        });

        Owner.Call(() => clientQuest.SucceedQuestByPayingAndKeepingTheGoods());

        Assert.Equal(new[] { nameof(Quest.SucceedQuestByPayingAndKeepingTheGoods) }, handIns.CallsFor(Server));
    }

    [Fact]
    public void RefusingToPayRecordsTheFightOnTheServerWithoutCharging()
    {
        PutOwnerInHideout();

        ChooseDealLine(GangLeaderDeal.Fight);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(scenario.OwnerHeroId, out var owner));
            Assert.Equal(StartingGold, owner.Gold);
            Assert.True(serverQuest._isFightingForGoods);
            Assert.False(serverQuest._playerHasTheGoods);
        });
        Owner.Call(() => Assert.True(clientQuest._isFightingForGoods));
    }

    [Fact]
    public void WinningARaidTheOwnerStartedGivesTheGoodsThroughFinalization()
    {
        var battle = StartHideoutBattle(scenario.OwnerHeroId, scenario.OwnerPartyId);
        FinalizeVictoriousHideout(battle);

        AssertOwnerCanHandInGoodsTakenByForce();
    }

    [Fact]
    public void AnOwnerWhoJoinsARaidLateGetsTheGoodsWhenItIsWon()
    {
        var battle = StartHideoutBattle(scenario.OtherHeroId, scenario.OtherPartyId);
        JoinHideoutBattle(battle, scenario.OwnerPartyId);
        CompleteHideoutBattle(battle, BattleSideEnum.Attacker);

        AssertOwnerCanHandInGoodsTakenByForce();
    }

    private void AssertOwnerCanHandInGoodsTakenByForce()
    {
        Server.Call(() =>
        {
            Assert.True(serverQuest._isFightingForGoods);
            Assert.True(serverQuest._playerHasTheGoods);
        });
        Owner.Call(() => Assert.True(clientQuest._playerHasTheGoods));

        Owner.Call(() => clientQuest.FailQuestByKeepingTheGoods());

        Assert.Equal(new[] { nameof(Quest.FailQuestByKeepingTheGoods) }, handIns.CallsFor(Server));
        Assert.Equal(0, losses.CountFor(Server));
    }

    [Fact]
    public void AnOwnerWhoRetreatedFromARaidOthersWonFailsTheQuest()
    {
        var battle = StartHideoutBattle(scenario.OtherHeroId, scenario.OtherPartyId);
        JoinHideoutBattle(battle, scenario.OwnerPartyId);

        // A retreated party stays on its side until the battle is finalized, like vanilla's retreat from the hideout
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(scenario.OwnerPartyId, out var party));
            Server.Resolve<IRetreatedMapEventPartyTracker>().MarkRetreated(battle, party.Party);
        });
        CompleteHideoutBattle(battle, BattleSideEnum.Attacker);

        Assert.Equal(1, losses.CountFor(Server));
        Server.Call(() => Assert.False(serverQuest._playerHasTheGoods));
        Owner.Call(() => Assert.False(clientQuest._playerHasTheGoods));
    }

    [Fact]
    public void WinningAtAnotherHideoutDoesNotGiveTheGoods()
    {
        var otherHideoutId = CreateHideout();
        var battle = StartHideoutBattle(scenario.OwnerHeroId, scenario.OwnerPartyId, otherHideoutId);

        CompleteHideoutBattle(battle, BattleSideEnum.Attacker);

        Server.Call(() =>
        {
            Assert.False(serverQuest._isFightingForGoods);
            Assert.False(serverQuest._playerHasTheGoods);
        });
        Owner.Call(() => Assert.False(clientQuest._playerHasTheGoods));
        Assert.Equal(0, losses.CountFor(Server));
    }

    [Theory]
    // The owner fought and lost
    [InlineData(true, true, 1)]
    // Another player fought and lost
    [InlineData(false, true, 0)]
    // Another player lost while the owner, a prisoner, has no party
    [InlineData(false, false, 0)]
    public void LosingAHideoutBattleFailsOnlyTheQuestOfTheOwnerWhoFoughtIt(bool ownerFights, bool ownerHasParty, int failures)
    {
        if (!ownerHasParty)
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(scenario.OwnerHeroId, out var owner));
                using (new AllowedThread()) owner._partyBelongedTo = null;
            });
        }

        string heroId;
        string partyId;
        if (ownerFights)
        {
            heroId = scenario.OwnerHeroId;
            partyId = scenario.OwnerPartyId;
        }
        else
        {
            heroId = scenario.OtherHeroId;
            partyId = scenario.OtherPartyId;
        }

        var battle = StartHideoutBattle(heroId, partyId);

        // A defeat can take the loser's party out of the battle before it completes
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            using (new AllowedThread()) party.Party.MapEventSide = null;
        });
        CompleteHideoutBattle(battle, BattleSideEnum.Defender);

        Assert.Equal(failures, losses.CountFor(Server));
        Server.Call(() => Assert.False(serverQuest._playerHasTheGoods));
    }

    private void ChooseDealLine(GangLeaderDeal deal)
    {
        var lineId = GangLeaderDealHandler.DealLines.Single(line => line.Value == deal).Key;
        DialogFlow flow = null!;
        Owner.Call(() => flow = clientQuest.GetHideoutLeaderDialogFlow(), TextDisabledMethods);
        Owner.Call(() => flow.Lines.Single(line => line.Text?.GetID() == lineId).ConsequenceDelegate(), TextDisabledMethods);
    }

    private void PutOwnerInHideout() => Server.Call(() =>
    {
        Assert.True(Server.ObjectManager.TryGetObject<Settlement>(hideoutId, out var hideout));
        Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(scenario.OwnerPartyId, out var party));
        Assert.True(Server.ObjectManager.TryGetObject<Hero>(scenario.OwnerHeroId, out var owner));

        using (new AllowedThread())
        {
            party.CurrentSettlement = hideout;
            owner.ChangeHeroGold(StartingGold - owner.Gold);
        }
    });

    // The raid admission starts the battle as the attacking player, so the server's MainParty is theirs
    private MapEvent StartHideoutBattle(string attackerHeroId, string attackerPartyId, string? settlementId = null)
    {
        MapEvent battle = null!;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId ?? hideoutId, out var hideout));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(attackerHeroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(attackerPartyId, out var attacker));

            using (new MainHeroSubstitutionScope(hero, attacker))
            {
                battle = GameObjectCreator.CreateInitializedObject<MapEvent>();
                battle.MapEventVisual = ObjectHelper.SkipConstructor<GauntletMapEventVisual>();
                battle.Initialize(attacker.Party, hideout.Party, new HideoutEventComponent(battle, false));
                battle.MapEventVisual = null;
            }
        }, MapEventDisabledMethods);

        return battle;
    }

    private void JoinHideoutBattle(MapEvent battle, string partyId) => Server.Call(() =>
    {
        Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
        party.Party.MapEventSide = battle.AttackerSide;
    });

    private void FinalizeVictoriousHideout(MapEvent battle) => Server.Call(() =>
    {
        Assert.True(Server.ObjectManager.TryGetId(battle, out var battleId));
        battle._battleState = BattleState.AttackerVictory;
        battle._mapEventResultsApplied = true;

        var broker = Server.Resolve<IMessageBroker>();
        broker.Publish(this, new CommitMapEventResults(battle));
        broker.Publish(this, new MapEventFinalizeAttempted(battle));

        Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(battleId, out _));
    });

    private void CompleteHideoutBattle(MapEvent battle, BattleSideEnum winner) => Server.Call(() =>
    {
        var state = winner == BattleSideEnum.Attacker
            ? HideoutEventComponent.HideoutBattleEndState.Victory
            : HideoutEventComponent.HideoutBattleEndState.Defeated;
        CampaignEventDispatcher.Instance.OnHideoutBattleCompleted(winner, (HideoutEventComponent)battle.Component, state);
    });

    private string CreateHideout()
    {
        string id = null!;

        Server.Call(() =>
        {
            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement.SetSettlementComponent(GameObjectCreator.CreateInitializedObject<Hideout>());
            settlement.Hideout.OnInit();
            Assert.True(Server.ObjectManager.TryGetId(settlement, out id));
        });

        return id;
    }

    // The quest's constructor needs the giver's town, so its fields are set like the constructor does
    private Quest AttachQuest(EnvironmentInstance instance)
    {
        var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(scenario.NotableId, out var giver));
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(hideoutId, out var hideout), $"Missing test hideout {hideoutId}");
            var goods = new ItemObject("test_stolen_goods") { Name = new TextObject("stolen goods") };

            quest.QuestGiver = giver;
            AccessTools.Field(typeof(Quest), nameof(Quest._questHideout)).SetValue(quest, hideout);
            AccessTools.Field(typeof(Quest), nameof(Quest._stolenTradeGoodPrice)).SetValue(quest, Price);
            AccessTools.Field(typeof(Quest), nameof(Quest._stolenTradeGood)).SetValue(quest, goods);
            AccessTools.Field(typeof(Quest), nameof(Quest._stolenTradeGoodAmount)).SetValue(quest, 5);
            AccessTools.Field(typeof(QuestBase), nameof(QuestBase._journalEntries)).SetValue(quest, new MBList<JournalLog>());

            using (new AllowedThread()) giver.Issue.IssueQuest = quest;
        });

        return quest;
    }
}
