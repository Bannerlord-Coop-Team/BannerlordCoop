using Common.Network;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Messages;
using GameInterface.Services.TroopRosters.Data;
using HarmonyLib;
using Helpers;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssueQuest;

namespace E2E.Tests.Services.Issues;

public class LandLordNeedsManualLaborersTests : IDisposable
{
    private const int StartingGold = 10000;
    private const int RansomValue = 20;
    // Vanilla pays five times each prisoner's ransom value
    private const int PrisonerPrice = RansomValue * 5;

    private static readonly MethodBase[] Texts =
    {
        AccessTools.Method(typeof(Quest), nameof(Quest.SetDialogs)),
        AccessTools.Method(typeof(LogEntry), nameof(LogEntry.AddLogEntry), new[] { typeof(LogEntry) }),
        // Vanilla's delivery screen returns to the conversation, which the tests don't open
        AccessTools.Method(typeof(ConversationManager), nameof(ConversationManager.ContinueConversation)),
    };

    private readonly E2ETestEnvironment environment;
    private readonly Harmony textHarmony = new($"laborers-text-{Guid.NewGuid()}");
    private readonly QuestScenario scenario;
    private readonly string villageSettlementId;
    private readonly string villageId;
    private readonly string townSettlementId;
    private readonly string townId;
    private readonly string kingdomId;
    private readonly string giverClanId;
    private readonly string playerClanId;
    private readonly string otherPlayerClanId;
    private readonly string headmanId;
    private readonly string banditId;

    private EnvironmentInstance Server => scenario.Server;
    private EnvironmentInstance ClientA => scenario.ClientA;
    private EnvironmentInstance ClientB => scenario.ClientB;
    private EnvironmentInstance[] Instances => new[] { Server, ClientA, ClientB };

    public LandLordNeedsManualLaborersTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        textHarmony.Patch(AccessTools.PropertyGetter(typeof(Hero), nameof(Hero.EncyclopediaLink)),
            prefix: new HarmonyMethod(typeof(LandLordNeedsManualLaborersTests), nameof(HeroLinkPrefix)));
        textHarmony.Patch(AccessTools.PropertyGetter(typeof(Settlement), nameof(Settlement.EncyclopediaLink)),
            prefix: new HarmonyMethod(typeof(LandLordNeedsManualLaborersTests), nameof(SettlementLinkPrefix)));
        villageSettlementId = environment.CreateRegisteredObject<Settlement>();
        villageId = environment.CreateRegisteredObject<Village>();
        townSettlementId = environment.CreateRegisteredObject<Settlement>();
        townId = environment.CreateRegisteredObject<Town>();
        kingdomId = environment.CreateRegisteredObject<Kingdom>();
        giverClanId = environment.CreateRegisteredObject<Clan>();
        playerClanId = environment.CreateRegisteredObject<Clan>();
        otherPlayerClanId = environment.CreateRegisteredObject<Clan>();
        headmanId = environment.CreateRegisteredObject<Hero>();
        banditId = environment.CreateRegisteredObject<CharacterObject>();
        scenario = new QuestScenario(environment, (instance, hero) =>
        {
            ConfigureVillage(instance, hero);
            return new Issue(hero);
        });

        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    Campaign.Current.PlayerTraitDeveloper = new PropertyOwner<PropertyObject>();
                    Campaign.Current.Models.RansomValueCalculationModel = new FixedRansomModel();
                    Get<CharacterObject>(instance, banditId)._occupation = Occupation.Bandit;
                    foreach (var player in new[] { scenario.PlayerA, scenario.PlayerB })
                    {
                        var hero = Get<Hero>(instance, player.HeroId);
                        hero._partyBelongedTo = Get<MobileParty>(instance, player.MobilePartyId);
                        hero.Clan = Get<Clan>(instance, player.HeroId == scenario.PlayerA.HeroId ? playerClanId : otherPlayerClanId);
                        hero.Clan.SetLeader(hero);
                        hero.Clan.Renown = 0;
                        hero.Gold = StartingGold;
                    }

                    if (instance != Server)
                    {
                        var player = instance == ClientA ? scenario.PlayerA : scenario.PlayerB;
                        Game.Current.PlayerTroop = Get<Hero>(instance, player.HeroId).CharacterObject;
                        Campaign.Current.MainParty = Get<MobileParty>(instance, player.MobilePartyId);
                        Campaign.Current.PlayerDefaultFaction = Get<Hero>(instance, player.HeroId).Clan;
                    }
                }
                new IssuesCampaignBehavior().RegisterEvents();
            });
        }

        var traitHandles = new Dictionary<string, uint>();
        Server.Call(() =>
        {
            foreach (var trait in new[] { DefaultTraits.Mercy, DefaultTraits.Generosity, DefaultTraits.Honor })
            {
                Assert.True(Server.ObjectManager.AddExisting(trait.StringId, trait));
                Assert.True(Server.ObjectManager.TryGetHandle(trait, out var handle));
                traitHandles.Add(trait.StringId, handle);
            }
        });
        foreach (var instance in new[] { ClientA, ClientB })
            instance.Call(() =>
            {
                foreach (var trait in new[] { DefaultTraits.Mercy, DefaultTraits.Generosity, DefaultTraits.Honor })
                    Assert.True(instance.ObjectManager.AddExisting(trait.StringId, trait, traitHandles[trait.StringId]));
            });
        environment.FlushCoalescer();
    }

    public void Dispose()
    {
        environment.Dispose();
        textHarmony.UnpatchAll(textHarmony.Id);
    }

    // The managed campaign harness has no encyclopedia page catalog.
    private static bool HeroLinkPrefix(Hero __instance, ref string __result)
    {
        __result = __instance.StringId;
        return false;
    }

    private static bool SettlementLinkPrefix(Settlement __instance, ref string __result)
    {
        __result = __instance.StringId;
        return false;
    }

    [Fact]
    public void Accept_CopiesTheOwnersPrisonerCountsToTheServer()
    {
        Accept();

        Assert.Equal(QuestScenario.ControllerA, scenario.OwnerOnServer());
        var (requested, maximum) = (0, 0);
        ClientA.Call(() => (requested, maximum) = (QuestHere(ClientA)._requestedPrisonerCount, QuestHere(ClientA)._maximumPrisonerCount));
        Server.Call(() =>
        {
            Assert.Equal(requested, QuestHere(Server)._requestedPrisonerCount);
            Assert.Equal(maximum, QuestHere(Server)._maximumPrisonerCount);
        });
        ClientB.Call(() => Assert.Null(IssueHere(ClientB).IssueQuest));
    }

    [Fact]
    public void Delivery_CountsAndPaysOnTheServerForThePrisonersTheCommitTook()
    {
        Accept();
        Stage(bandits: 5);

        Deliver(3);

        Server.Call(() =>
        {
            var quest = QuestHere(Server);
            Assert.Equal(2, OwnerParty(Server).PrisonRoster.GetTroopCount(Get<CharacterObject>(Server, banditId)));
            Assert.Equal(3, quest._deliveredPrisonerCount);
            Assert.Equal(3 * PrisonerPrice, quest._rewardGold);
            Assert.False(quest._playerReachedMaximumAmount);
        });
        var progress = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLandLordLaborersProgress>());
        Assert.Equal(3, progress.Delivered);
        ClientA.Call(() =>
        {
            var quest = QuestHere(ClientA);
            Assert.Equal(3, quest._deliveredPrisonerCount);
            Assert.Equal(3 * PrisonerPrice, quest._rewardGold);
            Assert.Equal(3, quest._questProgressLogTest.CurrentProgress);
        });
    }

    [Fact]
    public void Delivery_PaysOnlyForWhatTheNextCommitTook()
    {
        Accept();
        Stage(bandits: 5);

        // Naming prisoners without handing them over pays nothing
        ClientA.Call(() =>
        {
            var handle = ClientA.GetHandle<CharacterObject>(banditId);
            ClientA.Resolve<INetwork>().SendAll(new RequestLandLordPrisonerDelivery(scenario.NotableId, IssueHere(ClientA).StringId,
                new TroopRosterData(new[] { new TroopRosterElementData(handle, 5, 0, 0) })));
        });
        environment.FlushCoalescer();
        Server.Call(() => Assert.Equal(0, QuestHere(Server)._deliveredPrisonerCount));

        Deliver(2);

        Server.Call(() =>
        {
            Assert.Equal(2, QuestHere(Server)._deliveredPrisonerCount);
            Assert.Equal(2 * PrisonerPrice, QuestHere(Server)._rewardGold);
        });
    }

    [Fact]
    public void Delivery_AwayFromTheVillageIsNotCounted()
    {
        Accept();
        Stage(bandits: 5, atVillage: false);

        Deliver(3);

        Server.Call(() => Assert.Equal(0, QuestHere(Server)._deliveredPrisonerCount));
        ClientA.Call(() =>
        {
            Assert.Equal(0, QuestHere(ClientA)._deliveredPrisonerCount);
            Assert.Equal(0, QuestHere(ClientA)._rewardGold);
        });
    }

    [Fact]
    public void Paying_CompletesOnTheServerWithTheServersReward()
    {
        Accept();
        var requested = RequestedCount();
        Stage(bandits: requested);
        Deliver(requested);

        Pay();

        // The server's gold and power changes reach every machine
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                Assert.Equal(StartingGold + requested * PrisonerPrice, Get<Hero>(instance, scenario.OwnerHeroId).Gold);
                Assert.Equal(110f, Get<Hero>(instance, scenario.NotableId).Power);
            });
        Assert.Equal(IssueOutcome.QuestSuccess, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        ClientA.Call(() => Assert.Null(IssueHere(ClientA)?.IssueQuest));
    }

    [Fact]
    public void Paying_BeforeEnoughPrisonersIsRefusedAndCorrectsTheOwner()
    {
        Accept();
        var requested = RequestedCount();
        // The owner's count ran ahead of the server's
        ClientA.Call(() =>
        {
            QuestHere(ClientA)._deliveredPrisonerCount = requested;
            QuestHere(ClientA)._rewardGold = 500;
        });
        Stage(bandits: 0);

        Pay();

        Server.Call(() =>
        {
            Assert.True(QuestHere(Server).IsOngoing);
            Assert.Equal(StartingGold, Get<Hero>(Server, scenario.OwnerHeroId).Gold);
        });
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        ClientA.Call(() =>
        {
            Assert.Equal(0, QuestHere(ClientA)._deliveredPrisonerCount);
            Assert.Equal(0, QuestHere(ClientA)._rewardGold);
        });
    }

    [Fact]
    public void RefusingTheHeadman_LowersTheRelationOnTheServerOnce()
    {
        GiveTheGiverACounterOffer();
        Accept();
        Stage(bandits: 0);

        ChooseRefusal();
        var relation = HeadmanRelation();
        ChooseRefusal();

        Assert.True(relation < 0);
        Assert.Equal(relation, HeadmanRelation());
        Server.Call(() => Assert.True(QuestHere(Server)._counterOfferGiven));
        ClientA.Call(() => Assert.True(QuestHere(ClientA)._counterOfferGiven));
    }

    [Fact]
    public void SharingTheProfit_RaisesTheHeadmanAndHalvesThePayment()
    {
        GiveTheGiverACounterOffer();
        Accept();
        var requested = RequestedCount();
        Stage(bandits: requested);

        ClientA.Call(() => QuestHere(ClientA).ShareTheProfit(), Texts);
        environment.FlushCoalescer();

        Assert.True(HeadmanRelation() > 0);
        Server.Call(() => Assert.True(QuestHere(Server)._shareProfit));
        ClientA.Call(() =>
        {
            var quest = QuestHere(ClientA);
            Assert.True(quest._shareProfit);
            Assert.True(quest._counterOfferGiven);
            Assert.Single(quest.JournalEntries, log => log.LogText.Value == quest.PlayerSharedTheProfitWithHeadManLogText.Value);
        });

        Deliver(requested);
        Pay();

        Server.Call(() =>
        {
            Assert.Equal(StartingGold + requested * PrisonerPrice / 2, Get<Hero>(Server, scenario.OwnerHeroId).Gold);
            Assert.Equal(105f, Get<Hero>(Server, headmanId).Power);
        });
        Assert.Equal(IssueOutcome.QuestSuccess, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Fact]
    public void AcceptingTheHeadmansOffer_FailsTheQuestOnTheServer()
    {
        GiveTheGiverACounterOffer();
        Accept();
        Stage(bandits: 0);

        ClientA.Call(() => QuestHere(ClientA).QuestFailPlayerAcceptedCounterOffer(), Texts);
        environment.FlushCoalescer();

        Assert.Equal(IssueOutcome.QuestFail, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.True(HeadmanRelation() > 0);
        Server.Call(() =>
        {
            Assert.Equal(110f, Get<Hero>(Server, headmanId).Power);
            Assert.Equal(90f, Get<Hero>(Server, scenario.NotableId).Power);
        });
    }

    [Fact]
    public void HeadmanChoices_WithoutACounterOfferAreRefused()
    {
        Accept();
        Stage(bandits: 0);

        ClientA.Call(() => QuestHere(ClientA).QuestFailPlayerAcceptedCounterOffer(), Texts);
        environment.FlushCoalescer();

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Server.Call(() =>
        {
            Assert.True(QuestHere(Server).IsOngoing);
            Assert.False(QuestHere(Server)._counterOfferGiven);
        });
    }

    [Theory]
    [InlineData(true, IssueOutcome.QuestSuccess)]
    [InlineData(false, IssueOutcome.QuestTimeOut)]
    public void TimingOut_PaysOnlyWhenTheServerCountedEnoughPrisoners(bool enough, IssueOutcome outcome)
    {
        Accept();
        var requested = RequestedCount();
        Stage(bandits: requested);
        if (enough) Deliver(requested);

        ClientA.Call(() => QuestHere(ClientA).CompleteQuestWithTimeOut(), Texts);
        environment.FlushCoalescer();

        Assert.Equal(outcome, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Server.Call(() =>
        {
            Assert.Equal(StartingGold + (enough ? requested * PrisonerPrice : 0), Get<Hero>(Server, scenario.OwnerHeroId).Gold);
            Assert.Equal(enough ? 110f : 90f, Get<Hero>(Server, scenario.NotableId).Power);
        });
    }

    private void Accept()
    {
        ClientA.Call(() =>
        {
            IssueHere(ClientA).StartIssueWithQuest();
            QuestHere(ClientA).QuestAcceptedConsequences();
        }, Texts);
        environment.FlushCoalescer();
    }

    private int RequestedCount()
    {
        var requested = 0;
        Server.Call(() => requested = QuestHere(Server)._requestedPrisonerCount);
        Assert.True(requested > 0);
        return requested;
    }

    // Puts the owner's party at the landowner's village, or away from it, with bandit prisoners
    private void Stage(int bandits, bool atVillage = true)
    {
        Server.Call(() =>
        {
            var party = OwnerParty(Server);
            using (new AllowedThread())
            {
                party.CurrentSettlement = atVillage ? Get<Settlement>(Server, villageSettlementId) : null;
                if (bandits > 0) party.PrisonRoster.AddToCounts(Get<CharacterObject>(Server, banditId), bandits);
            }
        });
        environment.FlushCoalescer();
        ClientA.Call(() => Assert.Equal(bandits, OwnerParty(ClientA).PrisonRoster.GetTroopCount(Get<CharacterObject>(ClientA, banditId))));
    }

    // Moves bandit prisoners to the landowner in vanilla's prisoner screen and presses done
    private void Deliver(int count)
    {
        ClientA.Call(() =>
        {
            var quest = QuestHere(ClientA);
            var party = OwnerParty(ClientA);
            var logic = new PartyScreenLogic();
            logic.Initialize(new PartyScreenLogicInitializationData
            {
                LeftMemberRoster = TroopRoster.CreateDummyTroopRoster(),
                LeftPrisonerRoster = TroopRoster.CreateDummyTroopRoster(),
                RightMemberRoster = party.MemberRoster,
                RightPrisonerRoster = party.PrisonRoster,
                RightOwnerParty = party.Party,
                PartyPresentationDoneButtonDelegate = quest.OnDoneClicked,
            });
            logic._partyScreenMode = PartyScreenHelper.PartyScreenMode.PrisonerManage;

            var transfer = new PartyScreenLogic.PartyCommand();
            transfer.FillForTransferTroop(PartyScreenLogic.PartyRosterSide.Right, PartyScreenLogic.TroopType.Prisoner,
                Get<CharacterObject>(ClientA, banditId), count, 0, -1);
            using (new AllowedThread()) logic.TransferTroop(transfer, false);

            Assert.True(logic.DoneLogic(false));
        }, Texts);
        environment.FlushCoalescer();
    }

    // Vanilla's payment line
    private void Pay()
    {
        ClientA.Call(() =>
        {
            var quest = QuestHere(ClientA);
            quest.ApplyQuestSuccessConsequences();
            quest.CompleteQuestWithSuccess();
        }, Texts);
        environment.FlushCoalescer();
    }

    private void ChooseRefusal()
    {
        ClientA.Call(() =>
        {
            var flow = QuestHere(ClientA).GetCounterOfferDialogFlow();
            flow.Lines.Single(line => line.Text?.GetID() == "tLapkQqg").ConsequenceDelegate();
        }, Texts);
        environment.FlushCoalescer();
    }

    private int HeadmanRelation()
    {
        var relation = 0;
        Server.Call(() => relation = Get<Hero>(Server, scenario.OwnerHeroId).GetRelation(Get<Hero>(Server, headmanId)));
        return relation;
    }

    // Vanilla's headman offers a deal when the landowner is merciless
    private void GiveTheGiverACounterOffer()
    {
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                using (new AllowedThread()) Get<Hero>(instance, scenario.NotableId).SetTraitLevel(DefaultTraits.Mercy, -1);
            });
        environment.FlushCoalescer();
    }

    private void ConfigureVillage(EnvironmentInstance instance, Hero giver)
    {
        var settlement = Get<Settlement>(instance, villageSettlementId);
        var village = Get<Village>(instance, villageId);
        var townSettlement = Get<Settlement>(instance, townSettlementId);
        var town = Get<Town>(instance, townId);
        townSettlement.SetSettlementComponent(town);
        settlement.SetSettlementComponent(village);
        village.Bound = townSettlement;
        var clan = Get<Clan>(instance, giverClanId);
        clan._kingdom = Get<Kingdom>(instance, kingdomId);
        town.OwnerClan = clan;
        settlement._notablesCache ??= new MBList<Hero>();

        var headman = Get<Hero>(instance, headmanId);
        foreach (var (notable, occupation) in new[] { (giver, Occupation.RuralNotable), (headman, Occupation.Headman) })
        {
            notable.StayingInSettlement = settlement;
            notable.Occupation = occupation;
            notable.Clan = null;
            notable.AddPower(100f - notable.Power);
            if (!settlement._notablesCache.Contains(notable)) settlement._notablesCache.Add(notable);
        }
    }

    private MobileParty OwnerParty(EnvironmentInstance instance) => Get<MobileParty>(instance, scenario.OwnerPartyId);
    private Issue IssueHere(EnvironmentInstance instance) => (Issue)Get<Hero>(instance, scenario.NotableId).Issue;
    private Quest QuestHere(EnvironmentInstance instance) => Assert.IsType<Quest>(IssueHere(instance).IssueQuest);
    private static T Get<T>(EnvironmentInstance instance, string id)
    {
        Assert.True(instance.ObjectManager.TryGetObject<T>(id, out var obj));
        return obj;
    }

    private sealed class FixedRansomModel : RansomValueCalculationModel
    {
        public override int PrisonerRansomValue(CharacterObject prisoner, Hero sellerHero) => RansomValue;
    }
}
