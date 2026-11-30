using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Heroes.Patches;
using HarmonyLib;
using Helpers;
using SandBox.GauntletUI.Map;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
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
    // Vanilla's text ids of the hideout leader's answers to paying and to refusing to pay
    private const string PaidLineId = "21Y4tWE9";
    private const string FightLineId = "M8j6J8aN";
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

        ChooseDealLine(PaidLineId);
        ChooseDealLine(PaidLineId);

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

        Assert.Equal(1, handIns.CountFor(Server));
    }

    [Fact]
    public void RefusingToPayRecordsTheFightOnTheServer()
    {
        PutOwnerInHideout();

        ChooseDealLine(FightLineId);

        Server.Call(() =>
        {
            Assert.True(serverQuest._isFightingForGoods);
            Assert.False(serverQuest._playerHasTheGoods);
        });
        Owner.Call(() => Assert.True(clientQuest._isFightingForGoods));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WinningTheFightAtTheHideoutGivesTheOwnerTheGoods(bool ownerStarts)
    {
        var battle = ownerStarts
            ? StartHideoutBattle(scenario.OwnerHeroId, scenario.OwnerPartyId)
            : StartHideoutBattle(scenario.OtherHeroId, scenario.OtherPartyId);
        if (!ownerStarts) JoinHideoutBattle(battle, scenario.OwnerPartyId);

        CompleteHideoutBattle(battle, BattleSideEnum.Attacker);

        Server.Call(() =>
        {
            Assert.True(serverQuest._isFightingForGoods);
            Assert.True(serverQuest._playerHasTheGoods);
        });
        Owner.Call(() => Assert.True(clientQuest._playerHasTheGoods));

        Owner.Call(() => clientQuest.FailQuestByKeepingTheGoods());

        Assert.Equal(1, handIns.CountFor(Server));
        Assert.Equal(0, losses.CountFor(Server));
    }

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(false, true, 0)]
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

        var partyId = ownerFights ? scenario.OwnerPartyId : scenario.OtherPartyId;
        var battle = StartHideoutBattle(ownerFights ? scenario.OwnerHeroId : scenario.OtherHeroId, partyId);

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

    [Fact]
    public void LeavingTheHideoutRunsTheOwnersSettlementLeftListener()
    {
        // The listener opens vanilla's merchant meeting, which needs a map screen, so only its call is counted
        using var listener = new MethodCallRecorder(AccessTools.Method(typeof(Quest), nameof(Quest.OnSettlementLeft)));

        Owner.Call(() =>
        {
            Assert.True(Owner.ObjectManager.TryGetObject<Settlement>(hideoutId, out var hideout));
            Assert.True(Owner.ObjectManager.TryGetObject<MobileParty>(scenario.OwnerPartyId, out var party));
            var previousMainParty = Campaign.Current.MainParty;

            using (new AllowedThread())
            {
                party.CurrentSettlement = hideout;
                Campaign.Current.MainParty = party;
                Campaign.Current.QuestManager._quests.Add(clientQuest);
            }

            try
            {
                // The hideout menu's Leave, which co-op sends to the server instead of leaving here
                new HideoutCampaignBehavior().game_menu_hideout_leave_on_consequence(null!);
            }
            finally
            {
                using (new AllowedThread()) Campaign.Current.MainParty = previousMainParty;
            }
        });

        Assert.Equal(1, listener.CountFor(Owner));
    }

    private void ChooseDealLine(string lineId)
    {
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
    private MapEvent StartHideoutBattle(string attackerHeroId, string attackerPartyId)
    {
        MapEvent battle = null!;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(hideoutId, out var hideout));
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
            instance.ObjectManager.TryGetObject<Settlement>(hideoutId, out var hideout);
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
