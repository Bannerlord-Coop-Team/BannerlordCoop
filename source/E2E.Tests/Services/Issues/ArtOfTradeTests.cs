using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Crime;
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

    // The setup's goods are 5 loads worth 100, so the giver asks 275 for them
    private const int GoodsCount = 5;
    private const int GoodsPrice = 275;
    private const int LowSaleProceeds = GoodsPrice / 2;
    // Vanilla applies a base -10 relation and another point per 10 denars still owed.
    private const int BrokenAgreementRelation = -10 - ((GoodsPrice - LowSaleProceeds) / 10);
    private const string UnderSoldLog = "{=IfPnl0B6}";
    private const string SoldAmountTask = "{=GaXEmoFy}";
    private const string BoughtGoodsLog = "{=rYt43AWk}";
    private const string SoldProductsLog = "{=EsNDadiR}";
    private const string PaidAgreedSumLog = "{=4bDHBIr1}";
    private const string BrokeAgreementLog = "{=1q2dxlol}";
    private const string TimedOutLog = "{=PQt8lfTX}";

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
        settlementId = environment.CreateRegisteredObject<Settlement>();
        villageId = environment.CreateRegisteredObject<Village>();
        boundSettlementId = environment.CreateRegisteredObject<Settlement>();
        boundTownId = environment.CreateRegisteredObject<Town>();
        itemId = environment.CreateRegisteredObject<ItemObject>();
        giverClanId = environment.CreateRegisteredObject<Clan>();
        kingdomId = environment.CreateRegisteredObject<Kingdom>();
        playerClanId = environment.CreateRegisteredObject<Clan>();
        scenario = new QuestScenario(environment, (instance, giver) =>
        {
            ConfigureGiver(instance, giver);
            return new Issue(giver, Item(instance));
        });

        foreach (var instance in Instances) ConfigureOwner(instance);
    }

    public void Dispose() => environment.Dispose();

    [Fact]
    public void CreationCaptureRebuildsTheProductionAndRewardClock()
    {
        byte[] captured = null!;
        Server.Call(() =>
        {
            IssueOf(Server).IssueCreationTime = CampaignTime.Days(6f);
            captured = Descriptor(Server).CreationCaptureStrategy.Capture(IssueOf(Server));
        });
        Owner.Call(() =>
        {
            using var allowed = new AllowedThread();
            var issue = (Issue)Descriptor(Owner).CreationCaptureStrategy.CreateIssue(Giver(Owner), captured);
            Assert.Same(Item(Owner), issue._selectedItemObject);
            Assert.Equal(CampaignTime.Days(6f), issue.IssueCreationTime);
        });
    }

    [Fact]
    public void CommissionLoansTheGoodsOnceAndKeepsTheOwnersJournalOnTheServer()
    {
        Accept();
        using var start = new MethodCallRecorder(Priority.Last, AccessTools.Method(typeof(QuestBase), nameof(QuestBase.StartQuest)));
        Commission();
        var ownerQuest = QuestOf(Owner);
        var amount = ownerQuest._selectedItemObjectCount;
        WithPlayer(Server, () => Assert.Equal(amount, MobileParty.MainParty.ItemRoster.GetItemNumber(Item(Server))));
        Assert.Equal(1, start.CountFor(Owner));
        Assert.Equal(0, start.CountFor(Server));
        var serverQuest = QuestOf(Server);
        Assert.Equal(ownerQuest.JournalEntries.Select(log => log.LogText.Value),
            serverQuest.JournalEntries.Select(log => log.LogText.Value));
        Assert.Contains(serverQuest._soldItemAmountLog, serverQuest.JournalEntries);
        Other.Call(() => Assert.Null(IssueOf(Other).IssueQuest));
    }

    [Fact]
    public void LostGoodsCheckWaitsUntilTheServersLoanReachesTheOwner()
    {
        Accept();
        Commission();
        var quest = QuestOf(Owner);
        WithPlayer(Owner, () =>
        {
            Assert.True(quest.IsOngoing);
            Assert.Equal(0, MobileParty.MainParty.ItemRoster.GetItemNumber(Item(Owner)));
            Assert.True(quest.CheckIfPlayerLostItem());
            quest.HourlyTick();
        });
        Assert.False(quest._underSoldLogAdded);
        Assert.Equal(0, quest._daysPassed);

        environment.FlushCoalescer();
        WithPlayer(Owner, () => Assert.Equal(quest._selectedItemObjectCount,
            MobileParty.MainParty.ItemRoster.GetItemNumber(Item(Owner))));
    }

    [Fact]
    public void BuyingPaysTheGiverAndGrantsTheGoods()
    {
        Accept();
        var quest = QuestOf(Owner);
        var initialGiverGold = 0;
        Server.Call(() => initialGiverGold = Giver(Server).Gold);
        SetGold(GoodsPrice + 10);
        Buy(quest);
        AssertFinished(IssueOutcome.QuestSuccess);
        WithPlayer(Server, () => Assert.Equal(10, Hero.MainHero.Gold));
        Server.Call(() => Assert.Equal(initialGiverGold + GoodsPrice, Giver(Server).Gold));
        AssertEverywhere("owner renown", instance => Get<Clan>(instance, playerClanId).Renown, 1f);
        WithPlayer(Owner, () => Assert.Equal(GoodsCount, MobileParty.MainParty.ItemRoster.GetItemNumber(Item(Owner))));
        Assert.Single(quest.JournalEntries, entry => entry.LogText.Value.StartsWith(BoughtGoodsLog));
    }

    [Fact]
    public void BuyingIsCalledOffWhenTheOwnerNoLongerHasTheGold()
    {
        Accept();
        var quest = QuestOf(Owner);
        SetGold(GoodsPrice - 1);
        Buy(quest);
        AssertFinished(IssueOutcome.QuestCancel);
        WithPlayer(Server, () => Assert.Equal(GoodsPrice - 1, Hero.MainHero.Gold));
        AssertEverywhere("owner renown", instance => Get<Clan>(instance, playerClanId).Renown, 0f);
        WithPlayer(Owner, () => Assert.Equal(0, MobileParty.MainParty.ItemRoster.GetItemNumber(Item(Owner))));
        Assert.Single(quest.JournalEntries, entry => entry.LogText.Value.StartsWith("{=str_coop_art_of_trade_purchase_refused}"));
    }

    [Fact]
    public void SaleProceedsSettleWithGoodsLeftOnceTheTargetIsMet()
    {
        const int goldBeforeSettlement = 1000;
        Accept();
        Commission();
        var quest = QuestOf(Owner);
        var initialGiverGold = Giver(Server).Gold;
        SetGold(goldBeforeSettlement);
        Sell(1, GoodsPrice);
        Assert.True(quest.ItemCountLeftToSell > 0);
        WithPlayer(Owner, () => quest.QuestSuccessPlayerSoldTheProducts());
        AssertFinished(IssueOutcome.QuestSuccess);
        WithPlayer(Server, () => Assert.Equal(goldBeforeSettlement - GoodsPrice, Hero.MainHero.Gold));
        Assert.Equal(initialGiverGold + GoodsPrice, Giver(Server).Gold);
    }

    [Theory]
    [InlineData((byte)ArtOfTradeBranch.PaySaleProceeds, GoodsPrice + 25, IssueOutcome.QuestSuccess, GoodsPrice, 5, 0f, 1f, SoldProductsLog)]
    [InlineData((byte)ArtOfTradeBranch.PayAgreedSum, LowSaleProceeds, IssueOutcome.QuestSuccess, GoodsPrice, 5, 0f, 1f, PaidAgreedSumLog)]
    [InlineData((byte)ArtOfTradeBranch.BreakAgreement, LowSaleProceeds, IssueOutcome.QuestFail, LowSaleProceeds, BrokenAgreementRelation, -5f, 0f, BrokeAgreementLog)]
    public void SaleChoicesRunConsequencesOnTheServerAndReturnTheFinalJournal(byte branch, int proceeds, IssueOutcome expected,
        int payment, int relation, float giverPower, float renown, string endingLog)
    {
        const int goldBeforeSettlement = 1000;
        Accept();
        Commission();
        Assert.Equal(GoodsPrice, QuestOf(Owner)._targetDenarsToAchieve);
        SetGold(goldBeforeSettlement);
        Sell(GoodsCount, proceeds);
        var ownerQuest = QuestOf(Owner);
        var serverQuest = QuestOf(Server);
        WithPlayer(Owner, () => RunChoice(ownerQuest, (ArtOfTradeBranch)branch));

        AssertFinished(expected);
        WithPlayer(Server, () => Assert.Equal(goldBeforeSettlement - payment, Hero.MainHero.Gold));
        Assert.Single(ownerQuest.JournalEntries, log => log.LogText?.Value?.StartsWith(endingLog) == true);
        Assert.Equal(relation, serverQuest.RelationshipChangeWithQuestGiver);
        Other.Call(() => Assert.Empty(Campaign.Current.QuestManager.Quests.OfType<Quest>()));
        AssertGiverPower(giverPower);
        AssertEverywhere("owner renown", instance => Get<Clan>(instance, playerClanId).Renown, renown);
    }

    [Fact]
    public void PartialSalesAndLostGoodsKeepTheOwnersProgressAndAllowReturningLater()
    {
        Accept();
        Commission();
        var quest = QuestOf(Owner);
        var serverQuest = QuestOf(Server);
        Sell(1, 10);
        Assert.Equal(1, quest._soldItemAmountLog.CurrentProgress);
        Assert.Equal(10, quest._gatheredDenarsLog.CurrentProgress);
        environment.FlushCoalescer();
        Assert.Equal(1, serverQuest._soldItemAmountLog.CurrentProgress);
        Assert.Equal(10, serverQuest._gatheredDenarsLog.CurrentProgress);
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
        Assert.Single(quest.JournalEntries, log => log.LogText?.Value?.StartsWith(UnderSoldLog, StringComparison.Ordinal) == true);
        Assert.Equal(1, Assert.Single(quest.JournalEntries, log => log.TaskName?.Value?.StartsWith(SoldAmountTask, StringComparison.Ordinal) == true).CurrentProgress);
    }

    [Fact]
    public void TimeoutIsReplayedWithTheOwnersFinalJournal()
    {
        Accept();
        Commission();
        var quest = QuestOf(Owner);
        scenario.ExpireQuest(Owner);
        WithPlayer(Owner, () => quest.CompleteQuestWithTimeOut());
        AssertFinished(IssueOutcome.QuestTimeOut);
        Assert.Single(quest.JournalEntries, log => log.LogText?.Value?.StartsWith(TimedOutLog) == true);
        // The server applies the timeout's crime as the owner, the owner's replay must not ask for it again
        var crime = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCrimeRatingChanged>());
        Assert.Equal(QuestScenario.ControllerA, crime.ControllerId);
        Assert.Equal(5f, crime.Rating);
        Assert.Empty(Owner.NetworkSentMessages.GetMessages<RequestCrimeRatingChange>());
    }

    [Fact]
    public void ServerRaidCancelsEveryCopy()
    {
        Accept();
        Commission();
        Server.Call(() => CampaignEventDispatcher.Instance.OnVillageBeingRaided(Get<Village>(Server, villageId)), NativePresentation);
        AssertFinished(IssueOutcome.QuestCancel);
    }

    [Fact]
    public void WarCausedByTheOwnerFailsTheirQuestAsTheOwner()
    {
        Accept();
        Commission();
        Server.Call(() => DeclareWarAction.ApplyInternal(Get<Kingdom>(Server, kingdomId), Get<Clan>(Server, playerClanId),
            DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility), NativePresentation);
        AssertFinished(IssueOutcome.QuestFail);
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

    [Fact]
    public void OwnersCoercionOfTheGiversVillageFailsTheQuest()
    {
        Accept();
        Commission();
        var battleId = environment.CreateRegisteredObject<MapEvent>();
        Server.Call(() =>
        {
            var village = Get<Settlement>(Server, settlementId);
            var battle = Get<MapEvent>(Server, battleId);
            var party = Get<MobileParty>(Server, scenario.PlayerA.MobilePartyId).Party;
            using (new AllowedThread())
            {
                village._notablesCache.Add(Giver(Server));
                village.Village.Bound.Town._ownerClan = Get<Clan>(Server, giverClanId);
                battle.SetBattleType(MapEvent.BattleTypes.IsForcingSupplies);
                battle.SetMapEventSettlement(village);
            }
            CampaignEventDispatcher.Instance.OnMapEventStarted(battle, party, village.Party);
        }, NativePresentation);
        AssertFinished(IssueOutcome.QuestFail);
        AssertGiverPower(-10f);
    }

    private void Accept() => WithPlayer(Owner, () => IssueOf(Owner).StartIssueWithQuest());
    private void Commission() => WithPlayer(Owner, () => QuestOf(Owner).QuestAcceptedConsequences());

    // The buy option's consequence starts the quest, then buys
    private void Buy(Quest quest) => WithPlayer(Owner, () =>
    {
        quest.StartQuest();
        quest.QuestFinishedPlayerBoughtTheGoods();
    });

    private void Sell(int count, int proceeds)
    {
        environment.FlushCoalescer();
        WithPlayer(Server, () => MobileParty.MainParty.ItemRoster.AddToCounts(Item(Server), -count));
        environment.FlushCoalescer();
        WithPlayer(Owner, () => CampaignEventDispatcher.Instance.OnPlayerInventoryExchange(new(), new()
        {
            (new ItemRosterElement(Item(Owner), count), proceeds),
        }, isTrading: true));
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
        foreach (var (instance, name) in new[] { (Server, "server"), (Owner, "owner"), (Other, "other") })
            instance.Call(() => Assert.True(read(instance) == expected, $"{name} {what} was {read(instance)}"));
    }

    private void WithPlayer(EnvironmentInstance instance, Action action)
    {
        instance.Call(() =>
        {
            var hero = Get<Hero>(instance, scenario.PlayerA.HeroId);
            using var scope = new MainHeroSubstitutionScope(hero, Get<MobileParty>(instance, scenario.PlayerA.MobilePartyId));
            action();
        }, NativePresentation);
    }

    // Runs inside the scenario's issue setup, before the giver's issue is built
    private void ConfigureGiver(EnvironmentInstance instance, Hero giver)
    {
        var settlement = Get<Settlement>(instance, settlementId);
        var village = Get<Village>(instance, villageId);
        settlement.SetSettlementComponent(village);
        var bound = Get<Settlement>(instance, boundSettlementId);
        var town = Get<Town>(instance, boundTownId);
        bound.SetSettlementComponent(town);
        village.Bound = bound;
        var production = ObjectHelper.SkipConstructor<VillageType>();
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
    }

    private void ConfigureOwner(EnvironmentInstance instance)
    {
        instance.Call(() =>
        {
            using var allowed = new AllowedThread();
            var owner = scenario.PlayerA;
            Get<Hero>(instance, owner.HeroId).Clan = Get<Clan>(instance, playerClanId);
            Get<Hero>(instance, owner.HeroId).PartyBelongedTo = Get<MobileParty>(instance, owner.MobilePartyId);
            // The owner's own party is its main party, received roster updates for it arrive outside any substitution
            if (instance == Owner) Campaign.Current.MainParty = Get<MobileParty>(instance, owner.MobilePartyId);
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
    private Quest QuestOf(EnvironmentInstance instance) => Assert.IsType<Quest>(scenario.QuestOf(instance));
    private ItemObject Item(EnvironmentInstance instance) => Get<ItemObject>(instance, itemId);
    private static T Get<T>(EnvironmentInstance instance, string id) where T : class => instance.GetRegisteredObject<T>(id);

    private static IQuestTypeDescriptor Descriptor(EnvironmentInstance instance)
    {
        Assert.True(instance.Resolve<IQuestTypeRegistry>().TryGet(typeof(Issue), out var descriptor));
        return descriptor;
    }
}
