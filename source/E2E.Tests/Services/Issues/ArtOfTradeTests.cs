using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.ArtOfTrade;
using GameInterface.Services.Players;
using GameInterface.Tests.Utils;
using HarmonyLib;
using Helpers;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace E2E.Tests.Services.Issues;

public class ArtOfTradeTests : IDisposable
{
    private static readonly MethodBase[] NativePresentation =
    {
        AccessTools.Method(typeof(Quest), nameof(Quest.SetDialogs)),
        AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.SetCharacterProperties)),
        AccessTools.PropertyGetter(typeof(Settlement), nameof(Settlement.EncyclopediaLink)),
        AccessTools.Method(typeof(MBInformationManager), nameof(MBInformationManager.AddQuickInformation)),
        AccessTools.Method(typeof(Town), nameof(Town.GetItemPrice), new[] { typeof(ItemObject), typeof(MobileParty), typeof(bool) }),
    };

    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly string settlementId;
    private readonly string villageId;
    private readonly string boundSettlementId;
    private readonly string boundTownId;
    private readonly string itemId;
    private readonly string giverClanId;
    private readonly string kingdomId;
    private readonly string playerClanId;
    private EnvironmentInstance Server => scenario.Server;
    private EnvironmentInstance Owner => scenario.ClientA;
    private EnvironmentInstance Other => scenario.ClientB;
    private EnvironmentInstance[] Instances => new[] { Server, Owner, Other };

    public ArtOfTradeTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        scenario = new QuestScenario(environment);
        settlementId = environment.CreateRegisteredObject<Settlement>();
        villageId = environment.CreateRegisteredObject<Village>();
        boundSettlementId = environment.CreateRegisteredObject<Settlement>();
        boundTownId = environment.CreateRegisteredObject<Town>();
        itemId = environment.CreateRegisteredObject<ItemObject>();
        giverClanId = environment.CreateRegisteredObject<Clan>();
        kingdomId = environment.CreateRegisteredObject<Kingdom>();
        playerClanId = environment.CreateRegisteredObject<Clan>();

        foreach (var instance in Instances) Configure(instance);
    }

    public void Dispose() => environment.Dispose();

    [Fact]
    public void CreationCaptureRebuildsTheProductionAndRewardClock()
    {
        byte[] captured = null!;
        Server.Call(() => captured = Descriptor(Server).CreationCaptureStrategy.Capture(IssueOf(Server)));
        Owner.Call(() =>
        {
            using var allowed = new AllowedThread();
            var issue = (Issue)Descriptor(Owner).CreationCaptureStrategy.CreateIssue(Giver(Owner), captured);
            Assert.Same(Item(Owner), issue._selectedItemObject);
            Assert.Equal(IssueOf(Owner).IssueCreationTime, issue.IssueCreationTime);
        });
    }

    [Fact]
    public void AcceptanceUsesTheOwnersQuoteAndLeavesOtherClientsWithoutAQuest()
    {
        Accept();
        Assert.Equal(QuestScenario.ControllerA, scenario.OwnerOnServer());
        Server.Call(() => Assert.Equal(QuestOf(Owner)._selectedItemObjectCount, QuestOf(Server)._selectedItemObjectCount));
        Other.Call(() => Assert.Null(IssueOf(Other).IssueQuest));
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>());
    }

    [Fact]
    public void CommissionLoansTheGoodsOnceAndKeepsTheOwnersJournalOnTheServer()
    {
        Accept();
        using var start = new MethodCallRecorder(Priority.Last, AccessTools.Method(typeof(QuestBase), nameof(QuestBase.StartQuest)));
        Commission();
        var amount = QuestOf(Owner)._selectedItemObjectCount;
        WithPlayer(Server, () => Assert.Equal(amount, MobileParty.MainParty.ItemRoster.GetItemNumber(Item(Server))));
        environment.FlushCoalescer();
        WithPlayer(Owner, () => Assert.Equal(amount, MobileParty.MainParty.ItemRoster.GetItemNumber(Item(Owner))));
        Assert.Equal(1, start.CountFor(Owner));
        Assert.Equal(0, start.CountFor(Server));
        var serverQuest = QuestOf(Server);
        Assert.Equal(QuestOf(Owner).JournalEntries.Select(log => log.LogText.Value), serverQuest.JournalEntries.Select(log => log.LogText.Value));
        Assert.Contains(serverQuest._soldItemAmountLog, serverQuest.JournalEntries);
        Other.Call(() => Assert.Null(IssueOf(Other).IssueQuest));
    }

    [Theory]
    [InlineData(true, IssueOutcome.QuestSuccess)]
    [InlineData(false, IssueOutcome.QuestCancel)]
    public void BuyingChecksTheOwnersGoldBeforeGrantingGoods(bool canPay, IssueOutcome expected)
    {
        Accept();
        var quest = QuestOf(Owner);
        var price = quest._targetDenarsToAchieve;
        SetGold(canPay ? price + 10 : price - 1);
        WithPlayer(Owner, () =>
        {
            quest.StartQuest();
            quest.QuestFinishedPlayerBoughtTheGoods();
        });
        AssertFinished(expected);
        WithPlayer(Server, () => Assert.Equal(canPay ? 10 : price - 1, Hero.MainHero.Gold));
        AssertEverywhere("owner renown", instance => Get<Clan>(instance, playerClanId).Renown, canPay ? 1f : 0f);
        WithPlayer(Owner, () => Assert.Equal(canPay ? quest._selectedItemObjectCount : 0, MobileParty.MainParty.ItemRoster.GetItemNumber(Item(Owner))));
        var log = canPay ? "{=rYt43AWk}" : "{=str_coop_art_of_trade_purchase_refused}";
        Assert.Single(quest.JournalEntries, entry => entry.LogText.Value.StartsWith(log));
    }

    [Fact]
    public void ProfitableReturnKeepsVanillasCappedPaymentAfterTheOwnerSpendsProceeds()
    {
        Accept();
        Commission();
        var quest = QuestOf(Owner);
        WithPlayer(Owner, () => quest.OnPlayerInventoryExchange(new(), new()
        {
            (new ItemRosterElement(Item(Owner), 1), quest._targetDenarsToAchieve),
        }, true));
        Assert.True(quest.ItemCountLeftToSell > 0);
        SetGold(10);
        WithPlayer(Owner, () => quest.QuestSuccessPlayerSoldTheProducts());
        AssertFinished(IssueOutcome.QuestSuccess);
        WithPlayer(Server, () => Assert.Equal(0, Hero.MainHero.Gold));
    }

    [Fact]
    public void ZeroProceedsCanBreakTheAgreementWithoutAPayment()
    {
        Accept();
        Commission();
        Sell(0);
        SetGold(0);
        WithPlayer(Owner, () => QuestOf(Owner).QuestFailedPlayerBrokeTheAgreement());
        AssertFinished(IssueOutcome.QuestFail);
        WithPlayer(Server, () => Assert.Equal(0, Hero.MainHero.Gold));
    }

    [Fact]
    public void CompensationCanBeRetriedAfterTheOwnerRaisesEnoughGold()
    {
        Accept();
        Commission();
        Sell(10);
        SetGold(0);
        WithPlayer(Owner, () => QuestOf(Owner).PlayerPaidAgreedDenarsQuestSuccess());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        SetGold(QuestOf(Owner)._targetDenarsToAchieve);
        WithPlayer(Owner, () => QuestOf(Owner).PlayerPaidAgreedDenarsQuestSuccess());
        AssertFinished(IssueOutcome.QuestSuccess);
    }

    [Theory]
    [InlineData((byte)ArtOfTradeBranch.PaySaleProceeds, true, IssueOutcome.QuestSuccess)]
    [InlineData((byte)ArtOfTradeBranch.PayAgreedSum, false, IssueOutcome.QuestSuccess)]
    [InlineData((byte)ArtOfTradeBranch.BreakAgreement, false, IssueOutcome.QuestFail)]
    public void SaleChoicesRunConsequencesOnTheServerAndReturnTheFinalJournal(byte branch, bool profitable, IssueOutcome expected)
    {
        Accept();
        Commission();
        var price = QuestOf(Owner)._targetDenarsToAchieve;
        SetGold(price + 100);
        Sell(profitable ? price + 25 : price / 2);
        var ownerQuest = QuestOf(Owner);
        var serverQuest = QuestOf(Server);
        WithPlayer(Owner, () => RunChoice(ownerQuest, (ArtOfTradeBranch)branch));

        AssertFinished(expected);
        var payment = profitable || (ArtOfTradeBranch)branch == ArtOfTradeBranch.PayAgreedSum ? price : price / 2;
        WithPlayer(Server, () => Assert.Equal(price + 100 - payment, Hero.MainHero.Gold));
        Assert.Equal(serverQuest.JournalEntries.Last().LogText.Value, ownerQuest.JournalEntries.Last().LogText.Value);
        Assert.Equal(expected == IssueOutcome.QuestSuccess ? 5 : -10 - ((price - payment) / 10), serverQuest.RelationshipChangeWithQuestGiver);
        Other.Call(() => Assert.Empty(Campaign.Current.QuestManager.Quests.OfType<Quest>()));
        AssertGiverPower(expected == IssueOutcome.QuestFail ? -5f : 0f);
        AssertEverywhere("owner renown", instance => Get<Clan>(instance, playerClanId).Renown, expected == IssueOutcome.QuestSuccess ? 1f : 0f);
    }

    [Fact]
    public void PartialSalesAndLostGoodsKeepTheOwnersProgressAndAllowReturningLater()
    {
        Accept();
        Commission();
        var quest = QuestOf(Owner);
        var serverQuest = QuestOf(Server);
        WithPlayer(Owner, () => quest.OnPlayerInventoryExchange(new(), new()
        {
            (new ItemRosterElement(Item(Owner), 1), 10),
        }, true));
        Assert.Equal(1, quest._soldItemAmountLog.CurrentProgress);
        Assert.Equal(10, quest._gatheredDenarsLog.CurrentProgress);
        environment.FlushCoalescer();
        Assert.Equal(1, serverQuest._soldItemAmountLog.CurrentProgress);
        WithPlayer(Server, () =>
        {
            using var allowed = new AllowedThread();
            MobileParty.MainParty.ItemRoster.Clear();
        });
        WithPlayer(Owner, () =>
        {
            using (new AllowedThread()) MobileParty.MainParty.ItemRoster.Clear();
            quest.HourlyTick();
        });
        Assert.True(quest._underSoldLogAdded);
        Assert.Equal(1, quest._daysPassed);
        SetGold(quest._targetDenarsToAchieve);
        WithPlayer(Owner, () => quest.PlayerPaidAgreedDenarsQuestSuccess());
        AssertFinished(IssueOutcome.QuestSuccess);
        Assert.Equal((1, 10, 1), (serverQuest._soldCount, serverQuest._gatheredDenars, serverQuest._daysPassed));
        Assert.Single(quest.JournalEntries, log => log.LogText?.Value?.StartsWith("{=IfPnl0B6}") == true);
        Assert.Equal(1, Assert.Single(quest.JournalEntries, log => log.TaskName?.Value?.StartsWith("{=GaXEmoFy}") == true).CurrentProgress);
    }

    [Fact]
    public void TimeoutIsReplayedWithTheOwnersFinalJournal()
    {
        Accept();
        Commission();
        var quest = QuestOf(Owner);
        WithPlayer(Owner, () => quest.CompleteQuestWithTimeOut());
        AssertFinished(IssueOutcome.QuestTimeOut);
        Assert.Single(quest.JournalEntries, log => log.LogText?.Value?.StartsWith("{=PQt8lfTX}") == true);
    }

    [Fact]
    public void ServerRaidCancelsEveryCopy()
    {
        Accept();
        Commission();
        Server.Call(() => CampaignEventDispatcher.Instance.OnVillageBeingRaided(Get<Village>(Server, villageId)), NativePresentation);
        AssertFinished(IssueOutcome.QuestCancel);
    }

    [Theory]
    [InlineData(DeclareWarAction.DeclareWarDetail.CausedByRebellion, IssueOutcome.QuestCancel)]
    [InlineData(DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility, IssueOutcome.QuestFail)]
    public void WarRunsTheVanillaFailureOrCancellationAsTheOwner(DeclareWarAction.DeclareWarDetail detail, IssueOutcome expected)
    {
        Accept();
        Commission();
        Server.Call(() => DeclareWarAction.ApplyInternal(Get<Kingdom>(Server, kingdomId), Get<Clan>(Server, playerClanId), detail), NativePresentation);
        AssertFinished(expected);
        Assert.Empty(Owner.NetworkSentMessages.GetMessages<RequestQuestOutcome>());
    }

    [Fact]
    public void KingdomChangeIntoWarCancelsTheOwnersQuest()
    {
        Accept();
        Commission();
        Server.Call(() =>
        {
            var kingdom = Get<Kingdom>(Server, kingdomId);
            var clan = Get<Clan>(Server, playerClanId);
            using (new AllowedThread()) FactionManager.DeclareWar(kingdom, clan);
            CampaignEventDispatcher.Instance.OnClanChangedKingdom(clan, null, kingdom,
                ChangeKingdomAction.ChangeKingdomActionDetail.JoinKingdom, false);
        }, NativePresentation);
        AssertFinished(IssueOutcome.QuestCancel);
    }

    [Theory]
    [InlineData(MapEvent.BattleTypes.IsForcingSupplies, true)]
    [InlineData(MapEvent.BattleTypes.IsForcingVolunteers, true)]
    [InlineData(MapEvent.BattleTypes.IsForcingSupplies, false)]
    public void CoercionOfTheGiversVillageFailsOnlyForTheQuestOwner(MapEvent.BattleTypes kind, bool ownerAttacks)
    {
        Accept();
        Commission();
        var battleId = environment.CreateRegisteredObject<MapEvent>();
        Server.Call(() =>
        {
            var village = Get<Settlement>(Server, settlementId);
            var battle = Get<MapEvent>(Server, battleId);
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(ownerAttacks ? QuestScenario.ControllerA : QuestScenario.ControllerB, out var attacker));
            var party = Get<MobileParty>(Server, attacker.MobilePartyId).Party;
            using (new AllowedThread())
            {
                village._notablesCache.Add(Giver(Server));
                village.Village.Bound.Town._ownerClan = Get<Clan>(Server, giverClanId);
                battle.SetBattleType(kind);
                battle.SetMapEventSettlement(village);
            }
            CampaignEventDispatcher.Instance.OnMapEventStarted(battle, party, village.Party);
        }, NativePresentation);
        if (ownerAttacks) AssertFinished(IssueOutcome.QuestFail);
        else
        {
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
            Assert.True(QuestOf(Owner).IsOngoing);
        }
        AssertGiverPower(ownerAttacks ? -10f : 0f);
    }

    private void Accept() => WithPlayer(Owner, () => IssueOf(Owner).StartIssueWithQuest());
    private void Commission() => WithPlayer(Owner, () => QuestOf(Owner).QuestAcceptedConsequences());

    private void Sell(int proceeds)
    {
        WithPlayer(Owner, () =>
        {
            var quest = QuestOf(Owner);
            quest.OnPlayerInventoryExchange(new(), new()
            {
                (new ItemRosterElement(Item(Owner), quest._selectedItemObjectCount), proceeds),
            }, true);
        });
    }

    private void SetGold(int gold)
    {
        foreach (var instance in new[] { Server, Owner }) WithPlayer(instance, () => Hero.MainHero.Gold = gold);
    }

    private void AssertFinished(IssueOutcome expected)
    {
        Assert.Equal(expected, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        foreach (var instance in Instances) instance.Call(() => Assert.Null(Giver(instance).Issue));
    }

    private void AssertGiverPower(float power) => AssertEverywhere("giver power", instance => Giver(instance).Power, power);

    private void AssertEverywhere(string what, Func<EnvironmentInstance, float> read, float expected)
    {
        environment.FlushCoalescer();
        foreach (var instance in Instances)
        {
            var name = instance == Server ? "server" : instance == Owner ? "owner" : "other";
            instance.Call(() => Assert.True(read(instance) == expected, $"{name} {what} was {read(instance)}"));
        }
    }

    private void WithPlayer(EnvironmentInstance instance, Action action, string controllerId = QuestScenario.ControllerA)
    {
        instance.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(controllerId, out var player));
            var hero = Get<Hero>(instance, player.HeroId);
            using var scope = new MainHeroSubstitutionScope(hero, Get<MobileParty>(instance, player.MobilePartyId));
            action();
        }, NativePresentation);
    }

    private void Configure(EnvironmentInstance instance)
    {
        instance.Call(() =>
        {
            using var allowed = new AllowedThread();
            var giver = Giver(instance);
            var settlement = Get<Settlement>(instance, settlementId);
            var village = Get<Village>(instance, villageId);
            settlement.SetSettlementComponent(village);
            var bound = Get<Settlement>(instance, boundSettlementId);
            var town = Get<Town>(instance, boundTownId);
            bound.SetSettlementComponent(town);
            village.Bound = bound;
            var production = (VillageType)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(VillageType));
            production._productions = new() { (Item(instance), 1f) };
            village.VillageType = production;
            Item(instance).Value = 100;
            giver.StayingInSettlement = settlement;
            giver.Occupation = Occupation.RuralNotable;
            var clan = Get<Clan>(instance, giverClanId);
            town._ownerClan = clan;
            town.IsOwnerUnassigned = false;
            clan._kingdom = Get<Kingdom>(instance, kingdomId);
            giver.Clan = clan;
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(QuestScenario.ControllerA, out var owner));
            Get<Hero>(instance, owner.HeroId).Clan = Get<Clan>(instance, playerClanId);
            Get<Hero>(instance, owner.HeroId).PartyBelongedTo = Get<MobileParty>(instance, owner.MobilePartyId);
            var issue = new Issue(giver, Item(instance)) { StringId = QuestScenario.IssueId };
            issue._issueState = IssueBase.IssueState.Ongoing;
            Campaign.Current.IssueManager._issues[giver] = issue;
            giver.OnIssueCreatedForHero(issue);
        });
    }

    private static void RunChoice(Quest quest, ArtOfTradeBranch branch)
    {
        switch (branch)
        {
            case ArtOfTradeBranch.PaySaleProceeds: quest.QuestSuccessPlayerSoldTheProducts(); break;
            case ArtOfTradeBranch.PayAgreedSum: quest.PlayerPaidAgreedDenarsQuestSuccess(); break;
            case ArtOfTradeBranch.BreakAgreement: quest.QuestFailedPlayerBrokeTheAgreement(); break;
        }
    }

    private Hero Giver(EnvironmentInstance instance) => Get<Hero>(instance, scenario.NotableId);
    private Issue IssueOf(EnvironmentInstance instance) => Assert.IsType<Issue>(Giver(instance).Issue);
    private Quest QuestOf(EnvironmentInstance instance) => Assert.IsType<Quest>(IssueOf(instance).IssueQuest);
    private ItemObject Item(EnvironmentInstance instance) => Get<ItemObject>(instance, itemId);
    private static T Get<T>(EnvironmentInstance instance, string id) where T : class
    {
        Assert.True(instance.ObjectManager.TryGetObject<T>(id, out var value));
        return value;
    }

    private static IQuestTypeDescriptor Descriptor(EnvironmentInstance instance)
    {
        Assert.True(instance.Resolve<IQuestTypeRegistry>().TryGet(typeof(Issue), out var descriptor));
        return descriptor;
    }
}
