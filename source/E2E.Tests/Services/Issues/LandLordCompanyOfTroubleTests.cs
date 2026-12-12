using Autofac;
using Common.Messaging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.LandLordCompanyOfTrouble;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using Helpers;
using Moq;
using SandBox.GauntletUI.Map;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.LandLordCompanyOfTroubleIssueBehavior.LandLordCompanyOfTroubleIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordCompanyOfTroubleIssueBehavior.LandLordCompanyOfTroubleIssueQuest;

namespace E2E.Tests.Services.Issues;

public class LandLordCompanyOfTroubleTests : IDisposable
{
    private const string IssueName = "LandLordCompanyOfTroubleIssue";
    private const string IssueId = "issue_company_of_trouble";
    private const string OwnerControllerId = "player-A";
    private const string OtherIssueId = "issue_company_of_trouble_2";
    private const string OtherControllerId = "player-B";
    private const int RewardGold = 500;

    private static readonly MethodBase[] CharacterLinks = AccessTools.GetDeclaredMethods(typeof(StringHelpers))
        .Where(method => method.Name == nameof(StringHelpers.SetCharacterProperties))
        .ToArray<MethodBase>();

    private static readonly MethodBase[] MapEventVisuals =
    {
        AccessTools.Method(typeof(GauntletMapEventVisual), nameof(GauntletMapEventVisual.Initialize)),
    };

    private readonly MethodCallRecorder questEndings;
    private readonly string lordId;
    private readonly string troopId;
    private readonly string ownerHeroId;
    private readonly string ownerPartyId;

    private E2ETestEnvironment TestEnvironment { get; }
    private EnvironmentInstance Server => TestEnvironment.Server;
    private EnvironmentInstance Owner => TestEnvironment.Clients.First();

    public LandLordCompanyOfTroubleTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
        questEndings = new MethodCallRecorder(
            AccessTools.Method(typeof(QuestBase), nameof(QuestBase.CompleteQuestWithSuccess)),
            AccessTools.Method(typeof(QuestBase), nameof(QuestBase.CompleteQuestWithFail)));

        lordId = TestEnvironment.CreateRegisteredObject<Hero>();
        troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        ownerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        ownerPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(new Player(OwnerControllerId, ownerHeroId, ownerPartyId, "", "")));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var ownerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(ownerPartyId, out var ownerParty));

            using (new AllowedThread())
            {
                ownerHero._partyBelongedTo = ownerParty;
            }
        });
        TestEnvironment.ConnectRegisteredPlayer(Owner, OwnerControllerId);
        Owner.Resolve<IControllerIdProvider>().SetControllerId(OwnerControllerId);

        foreach (var instance in new[] { Server, Owner })
        {
            GiveTheLordTheIssue(instance);
        }
    }

    public void Dispose()
    {
        questEndings.Dispose();
        TestEnvironment.Dispose();
    }

    [Fact]
    public void Accept_TheServerAddsTheMercenariesToTheOwnersParty()
    {
        SetOwner();

        Server.Call(() =>
        {
            var issue = AttachQuest(Server, companyTroopCount: 5);
            var strategy = Descriptor().QuestSolutionAcceptStrategy;

            strategy.Apply(issue, strategy.Capture(issue));
        });
        TestEnvironment.FlushCoalescer();

        Owner.Call(() =>
        {
            var quest = (Quest)AttachQuest(Owner, companyTroopCount: 5).IssueQuest;
            MakeTheOwnersPartyTheMainParty(Owner);

            quest.QuestAcceptedConsequences();
        }, CharacterLinks);
        TestEnvironment.FlushCoalescer();

        Assert.Equal(5, MercenariesIn(Server));
        Assert.Equal(5, MercenariesIn(Owner));
    }

    [Fact]
    public void SellingTheCompany_PaysTheOwnerFromTheServersOwnCount()
    {
        GiveMercenaries(7);
        var goldBefore = 0;
        var goldAfter = 0;
        Quest quest = null!;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var ownerHero));
            quest = (Quest)AttachQuest(Server, companyTroopCount: 2).IssueQuest;
            goldBefore = ownerHero.Gold;

            RunBranchAsOwner(ownerHero, quest, LandLordCompanyOfTroubleBranch.SuccessBySellingCompany);

            goldAfter = ownerHero.Gold;
        }, CharacterLinks);
        TestEnvironment.FlushCoalescer();

        Assert.Equal(1000 + (7 * 150), goldAfter - goldBefore);
        Assert.Equal(5, quest.RelationshipChangeWithQuestGiver);
        Assert.Equal(1, questEndings.CountFor(Server));
        Assert.Equal(0, MercenariesIn(Server));
        Assert.Equal(0, MercenariesIn(Owner));
    }

    [Fact]
    public void SellingTheCompany_AfterItTurnedHostile_DoesNotPayOrEndTheQuest()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();
        var goldBefore = GoldOfOwner();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var ownerHero));
            var quest = CompanyTurnedHostile(companyPartyId);

            RunBranchAsOwner(ownerHero, quest, LandLordCompanyOfTroubleBranch.SuccessBySellingCompany);
        }, CharacterLinks);

        Assert.Equal(goldBefore, GoldOfOwner());
        Assert.Equal(0, questEndings.Count);
    }

    [Fact]
    public void LettingTheCompanyLeave_RemovesThemAndFailsTheQuest()
    {
        GiveMercenaries(6);
        Quest quest = null!;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var ownerHero));
            quest = (Quest)AttachQuest(Server, companyTroopCount: 6).IssueQuest;

            RunBranchAsOwner(ownerHero, quest, LandLordCompanyOfTroubleBranch.FailByCompanyLeaving);
        }, CharacterLinks);
        TestEnvironment.FlushCoalescer();

        Assert.Equal(-2, quest.RelationshipChangeWithQuestGiver);
        Assert.Equal(1, questEndings.CountFor(Server));
        Assert.Equal(0, MercenariesIn(Server));
        Assert.Equal(0, MercenariesIn(Owner));
    }

    [Fact]
    public void DismissingTheQuest_AfterALoad_RemovesTheMercenariesFromTheOwnersParty()
    {
        GiveMercenaries(4);
        SetOwner();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));

            using (new AllowedThread())
            {
                troop.StringId = Quest.TroubleCharacterObjectStringId;
            }

            MBObjectManager.Instance.RegisterObject(troop);

            var issue = AttachQuest(Server, companyTroopCount: 4);
            LoseTheUnsavedTroubleCharacterLikeALoadedSave((Quest)issue.IssueQuest);

            issue.IssueFinalized();
        });
        TestEnvironment.FlushCoalescer();

        Assert.Equal(0, MercenariesIn(Server));
        Assert.Equal(0, MercenariesIn(Owner));
    }

    [Fact]
    public void FoodTheft_TheServerRemovesOneOfTheItemFromTheOwnersParty()
    {
        SetOwner();
        GiveMercenaries(4);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(ownerPartyId, out var ownerParty));
            ownerParty.ItemRoster.AddToCounts(DefaultItems.Grain, 3);
        });
        TestEnvironment.FlushCoalescer();

        var serverGrainBefore = GrainIn(Server);
        var ownerGrainBefore = GrainIn(Owner);

        Quest serverQuest = null!;
        Server.Call(() => serverQuest = (Quest)AttachQuest(Server, companyTroopCount: 4).IssueQuest);

        Owner.Call(() =>
        {
            var quest = (Quest)AttachQuest(Owner, companyTroopCount: 4).IssueQuest;
            MakeTheOwnersPartyTheMainParty(Owner);

            quest.TryToStealItemFromPlayer();
        });

        var request = Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal((byte)LandLordCompanyOfTroubleBranch.FoodStolen, request.Proof);
        Assert.Equal(ownerGrainBefore, GrainIn(Owner));

        Server.PumpGameThread();
        TestEnvironment.FlushCoalescer();

        Assert.Equal(serverGrainBefore - 1, GrainIn(Server));
        Assert.Equal(ownerGrainBefore - 1, GrainIn(Owner));
        Assert.Equal(1, serverQuest._thieveryCount);
    }

    [Fact]
    public void BeatingTheCompany_PaysTheOwnerAndSucceeds()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();
        var goldBefore = GoldOfOwner();
        Quest quest = null!;

        Server.Call(() => quest = CompanyTurnedHostile(companyPartyId));
        EndFightOnServer(companyPartyId, BattleState.AttackerVictory);
        TestEnvironment.FlushCoalescer();

        Assert.Equal(RewardGold, GoldOfOwner() - goldBefore);
        Assert.Equal(5, quest.RelationshipChangeWithQuestGiver);
        Assert.Equal(1, questEndings.Count);
    }

    [Fact]
    public void LosingToTheCompany_FailsTheQuest()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();
        Quest quest = null!;

        Server.Call(() => quest = CompanyTurnedHostile(companyPartyId));
        EndFightOnServer(companyPartyId, BattleState.DefenderVictory);

        Assert.Equal(-2, quest.RelationshipChangeWithQuestGiver);
        Assert.Equal(1, questEndings.Count);
    }

    [Fact]
    public void LosingToTheCompanyAsItsPrisoner_FailsTheQuest()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();
        Quest quest = null!;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var ownerHero));
            quest = CompanyTurnedHostile(companyPartyId);

            using (new AllowedThread())
            {
                ownerHero._partyBelongedTo = null;
                ownerHero.PartyBelongedToAsPrisoner = quest._companyOfTroubleParty.Party;
            }
        });
        EndFightOnServer(companyPartyId, BattleState.DefenderVictory);

        Assert.Equal(-2, quest.RelationshipChangeWithQuestGiver);
        Assert.Equal(1, questEndings.Count);
    }

    [Fact]
    public void LosingABattleAsAPrisoner_WithTheMercenariesGone_PaysTheOwnerAndSucceeds()
    {
        var enemyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();
        var goldBefore = GoldOfOwner();
        Quest quest = null!;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var ownerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(enemyPartyId, out var enemy));
            quest = (Quest)AttachQuest(Server, companyTroopCount: 3).IssueQuest;

            using (new AllowedThread())
            {
                ownerHero._partyBelongedTo = null;
                ownerHero.PartyBelongedToAsPrisoner = enemy.Party;
            }
        });
        EndFightOnServer(enemyPartyId, BattleState.DefenderVictory);
        TestEnvironment.FlushCoalescer();

        Assert.Equal(RewardGold, GoldOfOwner() - goldBefore);
        Assert.Equal(5, quest.RelationshipChangeWithQuestGiver);
        Assert.Equal(1, questEndings.Count);
    }

    [Fact]
    public void AnotherBattle_AfterTheCompanyTurnedHostile_DoesNotEndTheQuest()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var otherPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();
        var goldBefore = GoldOfOwner();

        Server.Call(() => CompanyTurnedHostile(companyPartyId));
        EndFightOnServer(otherPartyId, BattleState.AttackerVictory);
        TestEnvironment.FlushCoalescer();

        Assert.Equal(0, questEndings.Count);
        Assert.Equal(goldBefore, GoldOfOwner());
    }

    [Fact]
    public void EndingAnOwnedQuest_DestroysTheHostileCompanyWithoutFailingTheQuest()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();
        MobileParty company = null!;

        Server.Call(() =>
        {
            var quest = CompanyTurnedHostile(companyPartyId);
            company = quest._companyOfTroubleParty;

            quest.OnFinalize();
        });

        Assert.False(company.IsActive);
        Assert.Equal(0, questEndings.Count);
    }

    [Fact]
    public void EndingTheQuest_LeavesACompanyThatIsInABattle()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var otherPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        MobileParty company = null!;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(otherPartyId, out var other));
            var quest = CompanyTurnedHostile(companyPartyId);
            company = quest._companyOfTroubleParty;
            StartFieldBattle(other, company);

            quest.OnFinalize();
        }, MapEventVisuals);

        Assert.True(company.IsActive);
        Assert.False(company.IsCurrentlyUsedByAQuest);
    }

    [Fact]
    public void ASimulatedBattleTheOwnerIsNotIn_DoesNotEndTheQuest()
    {
        var attackerPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var defenderPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(attackerPartyId, out var attacker));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(defenderPartyId, out var defender));
            AttachQuest(Server, companyTroopCount: 0);

            var mapEvent = StartFieldBattle(attacker, defender);
            mapEvent.IsPlayerSimulation = true;
            mapEvent._battleState = BattleState.AttackerVictory;

            CampaignEventDispatcher.Instance.OnMapEventEnded(mapEvent);
        }, MapEventVisuals.Concat(CharacterLinks));

        Assert.Equal(0, questEndings.Count);
    }

    [Fact]
    public void TheCompanyDestroyedBySomeoneElse_FailsTheQuest()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var otherPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();
        Quest quest = null!;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(otherPartyId, out var other));
            quest = CompanyTurnedHostile(companyPartyId);

            CampaignEventDispatcher.Instance.OnMobilePartyDestroyed(quest._companyOfTroubleParty, other.Party);
        });

        Assert.Equal(-2, quest.RelationshipChangeWithQuestGiver);
        Assert.Equal(1, questEndings.Count);
    }

    [Fact]
    public void AnotherPartyDestroyingTheCompanyFailsTheQuestWhenTheCaptiveOwnersPartyIsMissing()
    {
        var companyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var destroyerId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var captorId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();

        Server.Call(() =>
        {
            var quest = CompanyTurnedHostile(companyId);
            var destroyer = Server.GetRegisteredObject<MobileParty>(destroyerId);
            var captor = Server.GetRegisteredObject<MobileParty>(captorId);
            QuestScenario.CaptureOwner(Server, Server.GetRegisteredObject<Hero>(ownerHeroId), captor, partyRegistered: false);
            using (new MainHeroSubstitutionScope(captor.LeaderHero, captor))
                CampaignEventDispatcher.Instance.OnMobilePartyDestroyed(quest._companyOfTroubleParty, destroyer.Party);

            Assert.Equal(-2, quest.RelationshipChangeWithQuestGiver);
            Assert.Equal(1, questEndings.Count);
        });
    }

    [Fact]
    public void TheCompanyDestroyedBySomeoneElse_IsNotDestroyedAgainWhenTheQuestEnds()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var otherPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();
        MobileParty company = null!;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(otherPartyId, out var other));
            var quest = CompanyTurnedHostile(companyPartyId);
            company = quest._companyOfTroubleParty;
            MakeTheOwnersPartyTheMainParty(Server);

            CampaignEventDispatcher.Instance.OnMobilePartyDestroyed(company, other.Party);
            quest.OnFinalize();
        });

        Assert.True(company.IsActive);
    }

    [Fact]
    public void DismissingAQuestNobodyOwns_RemovesTheMercenariesAndTheCompany()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        GiveMercenaries(4);
        MobileParty company = null!;

        Server.Call(() =>
        {
            var quest = CompanyTurnedHostile(companyPartyId);
            company = quest._companyOfTroubleParty;

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(lordId, out var lord));
            lord.Issue.IssueFinalized();
        });
        Server.PumpGameThread();
        TestEnvironment.FlushCoalescer();

        Assert.Equal(0, MercenariesIn(Server));
        Assert.Equal(0, MercenariesIn(Owner));
        Assert.False(company.IsActive);
    }

    [Fact]
    public void DismissingAQuestNobodyOwns_LeavesAnotherPlayersMercenaries()
    {
        var otherLordId = TestEnvironment.CreateRegisteredObject<Hero>();
        var otherHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var otherPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var otherCompanyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        GiveMercenaries(4);
        GiveTheLordTheIssue(Server, otherLordId, OtherIssueId);
        var otherMercenaries = 0;
        var otherCompanyMercenaries = 0;

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(new Player(OtherControllerId, otherHeroId, otherPartyId, "", "")));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(otherLordId, out var otherLord));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(otherHeroId, out var otherHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(otherPartyId, out var otherParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(otherCompanyId, out var otherCompany));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(lordId, out var lord));

            using (new AllowedThread())
            {
                otherHero._partyBelongedTo = otherParty;
            }

            otherParty.MemberRoster.AddToCounts(troop, 3);
            otherCompany.MemberRoster.AddToCounts(troop, 2);
            var otherQuest = (Quest)AttachQuest(otherLord, troop, companyTroopCount: 3).IssueQuest;
            otherQuest._companyOfTroubleParty = otherCompany;
            otherCompany.SetPartyUsedByQuest(true);
            Assert.True(Server.Resolve<IIssueOwnershipRegistry>().TrySetOwner(otherLordId, OtherIssueId, OtherControllerId));
            AttachQuest(Server, companyTroopCount: 4);

            lord.Issue.IssueFinalized();

            otherMercenaries = otherParty.MemberRoster.GetTroopCount(troop);
            otherCompanyMercenaries = otherCompany.MemberRoster.GetTroopCount(troop);
        });

        Assert.Equal(0, MercenariesIn(Server));
        Assert.Equal(3, otherMercenaries);
        Assert.Equal(2, otherCompanyMercenaries);
    }

    [Fact]
    public void AllTheMercenariesDyingInABattle_PaysTheOwnerAndSucceeds()
    {
        var enemyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        SetOwner();
        var goldBefore = GoldOfOwner();
        Quest quest = null!;

        Server.Call(() => quest = (Quest)AttachQuest(Server, companyTroopCount: 3).IssueQuest);
        EndFightOnServer(enemyPartyId, BattleState.AttackerVictory);
        TestEnvironment.FlushCoalescer();

        Assert.Equal(RewardGold, GoldOfOwner() - goldBefore);
        Assert.Equal(5, quest.RelationshipChangeWithQuestGiver);
        Assert.Equal(1, questEndings.Count);
    }

    [Theory]
    [InlineData((int)LandLordCompanyOfTroubleBranch.SuccessBySellingCompany)]
    [InlineData((int)LandLordCompanyOfTroubleBranch.FailByCompanyLeaving)]
    [InlineData((int)LandLordCompanyOfTroubleBranch.CompanyTurnedHostile)]
    public void ABranchOnTheOwnersClient_OnlyAsksTheServer(int branch)
    {
        GiveMercenaries(3);

        Owner.Call(() =>
        {
            var quest = (Quest)AttachQuest(Owner, companyTroopCount: 3).IssueQuest;
            MakeTheOwnersPartyTheMainParty(Owner);

            switch ((LandLordCompanyOfTroubleBranch)branch)
            {
                case LandLordCompanyOfTroubleBranch.SuccessBySellingCompany:
                    quest.persuasion_complete_with_company_of_trouble_on_consequence();
                    break;
                case LandLordCompanyOfTroubleBranch.FailByCompanyLeaving:
                    quest.CompanyLeftQuestFail();
                    break;
                case LandLordCompanyOfTroubleBranch.CompanyTurnedHostile:
                    quest.CreateCompanyEnemyParty();
                    break;
            }
        }, CharacterLinks);
        TestEnvironment.FlushCoalescer();

        var request = Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal((byte)branch, request.Proof);
        Assert.Equal(3, MercenariesIn(Owner));
    }

    [Fact]
    public void SoBeIt_TheServerSpawnsTheCompanyFromTheOwnersMercenaries()
    {
        var hideoutId = TestEnvironment.CreateRegisteredObject<Hideout>();
        var hideoutSettlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        SetOwner();
        GiveMercenaries(4);

        foreach (var instance in new[] { Server, Owner })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hideout>(hideoutId, out var hideout));
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(hideoutSettlementId, out var hideoutSettlement));

                using (new AllowedThread())
                {
                    hideoutSettlement.SetSettlementComponent(hideout);
                    var settlements = Campaign.Current.CampaignObjectManager.Settlements;
                    var registered = settlements == null ? new MBList<Settlement>() : new MBList<Settlement>(settlements);
                    registered.Add(hideoutSettlement);
                    Campaign.Current.CampaignObjectManager.Settlements = registered;
                }
            });
        }

        string companyId = null!;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hideout>(hideoutId, out var hideout));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(hideoutSettlementId, out var hideoutSettlement));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var ownerHero));

            var banditClan = GameObjectCreator.CreateInitializedObject<Clan>();
            banditClan.Culture = GameObjectCreator.CreateInitializedObject<CultureObject>();
            var bandits = BanditPartyComponent.CreateBanditParty("brigands_0", banditClan, hideout, false, null, new CampaignVec2(Vec2.Zero, true));
            bandits.CurrentSettlement = hideoutSettlement;

            var quest = (Quest)AttachQuest(Server, companyTroopCount: 4).IssueQuest;
            RunBranchAsOwner(ownerHero, quest, LandLordCompanyOfTroubleBranch.CompanyTurnedHostile);

            Assert.True(Server.ObjectManager.TryGetId(quest._companyOfTroubleParty, out companyId));
        }, CharacterLinks);
        TestEnvironment.FlushCoalescer();

        Assert.Equal(0, MercenariesIn(Server));
        Assert.Equal(0, MercenariesIn(Owner));

        foreach (var instance in new[] { Server, Owner })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(companyId, out var company));
                Assert.True(instance.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
                Assert.Equal(4, company.MemberRoster.GetTroopCount(troop));
            });
        }
    }

    [Fact]
    public void TheLeaveDialog_OpensForMercenariesInTheOwnersParty()
    {
        Assert.True(CompanyDialogOpens(conversationPartyId: ownerPartyId));
    }

    [Fact]
    public void TheLeaveDialog_DoesNotOpenInAnEncounterWithTheHostileCompany()
    {
        var companyPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Assert.False(CompanyDialogOpens(conversationPartyId: companyPartyId));
    }

    [Fact]
    public void TheHostileCompany_DoesNotSurrenderToTheOwner()
    {
        Assert.False(BanditsSurrender(troopStringId: Quest.TroubleCharacterObjectStringId));
    }

    [Fact]
    public void OtherBandits_StillSurrenderToTheOwner()
    {
        Assert.True(BanditsSurrender(troopStringId: "looter"));
    }

    private bool BanditsSurrender(string troopStringId)
    {
        var banditPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var surrenders = false;

        Owner.Call(() =>
        {
            Assert.True(Owner.ObjectManager.TryGetObject<MobileParty>(ownerPartyId, out var ownerParty));
            Assert.True(Owner.ObjectManager.TryGetObject<MobileParty>(banditPartyId, out var bandits));
            Assert.True(Owner.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));

            using (new AllowedThread())
            {
                troop.StringId = troopStringId;
                bandits.MemberRoster.AddToCounts(troop, 4);
                MakeVanillaSurrenderWithoutItsOwnChecks(bandits);
                Campaign.Current.MainParty = ownerParty;
                Campaign.Current.ConversationManager._conversationParty = bandits;
            }

            surrenders = Campaign.Current.GetCampaignBehavior<BanditInteractionsCampaignBehavior>().conversation_bandits_surrender_on_condition();
        });

        return surrenders;
    }

    private static void MakeVanillaSurrenderWithoutItsOwnChecks(MobileParty bandits)
    {
        bandits._isInRaftState = true;
    }

    private static void LoseTheUnsavedTroubleCharacterLikeALoadedSave(Quest quest)
    {
        quest._troubleCharacterObject = null;
    }

    private bool CompanyDialogOpens(string conversationPartyId)
    {
        var opens = false;

        Owner.Call(() =>
        {
            Assert.True(Owner.ObjectManager.TryGetObject<MobileParty>(ownerPartyId, out var ownerParty));
            Assert.True(Owner.ObjectManager.TryGetObject<MobileParty>(conversationPartyId, out var conversationParty));
            var quest = (Quest)AttachQuest(Owner, companyTroopCount: 4).IssueQuest;
            var conversation = Campaign.Current.ConversationManager;

            using (new AllowedThread())
            {
                Campaign.Current.MainParty = ownerParty;
                conversation._conversationParty = conversationParty;
                conversation._conversationAgents.Clear();
                var agent = new Mock<IAgent>();
                agent.SetupGet(candidate => candidate.Character).Returns(quest._troubleCharacterObject);
                conversation._conversationAgents.Add(agent.Object);
            }

            opens = quest.CompanyDialogFromCondition();
        }, CharacterLinks.Append(AccessTools.PropertyGetter(typeof(CharacterObject), nameof(CharacterObject.EncyclopediaLinkWithName))));

        return opens;
    }

    private Quest CompanyTurnedHostile(string companyPartyId)
    {
        Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(companyPartyId, out var company));

        var quest = (Quest)AttachQuest(Server, companyTroopCount: 0).IssueQuest;
        quest._companyOfTroubleParty = company;
        company.SetPartyUsedByQuest(true);
        return quest;
    }

    private void EndFightOnServer(string enemyPartyId, BattleState battleState)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(ownerPartyId, out var ownerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(enemyPartyId, out var enemy));

            var mapEvent = StartFieldBattle(ownerParty, enemy);
            mapEvent._battleState = battleState;

            CampaignEventDispatcher.Instance.OnMapEventEnded(mapEvent);
        }, CharacterLinks.Concat(MapEventVisuals));
    }

    private static MapEvent StartFieldBattle(MobileParty attacker, MobileParty defender)
    {
        var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
        mapEvent.MapEventVisual = ObjectHelper.SkipConstructor<GauntletMapEventVisual>();
        mapEvent.Initialize(attacker.Party, defender.Party, new FieldBattleEventComponent(mapEvent));
        mapEvent.MapEventVisual = null;
        return mapEvent;
    }

    private int GoldOfOwner()
    {
        var gold = 0;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var ownerHero));
            gold = ownerHero.Gold;
        });

        return gold;
    }

    private void RunBranchAsOwner(Hero ownerHero, Quest quest, LandLordCompanyOfTroubleBranch branch)
    {
        using (new MainHeroSubstitutionScope(ownerHero, ownerHero.PartyBelongedTo))
        {
            Assert.True(Descriptor().FinalizationProofStrategy.TryRunBranch(quest, (byte)branch));
        }
    }

    private void MakeTheOwnersPartyTheMainParty(EnvironmentInstance instance)
    {
        Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(ownerPartyId, out var ownerParty));

        using (new AllowedThread())
        {
            Campaign.Current.MainParty = ownerParty;
        }
    }

    private void SetOwner()
    {
        Server.Call(() => Assert.True(Server.Resolve<IIssueOwnershipRegistry>().TrySetOwner(lordId, IssueId, OwnerControllerId)));
    }

    private void GiveMercenaries(int count)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(ownerPartyId, out var ownerParty));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));

            ownerParty.MemberRoster.AddToCounts(troop, count);
        });
        TestEnvironment.FlushCoalescer();

        Assert.Equal(count, MercenariesIn(Owner));
    }

    private int MercenariesIn(EnvironmentInstance instance)
    {
        var count = 0;

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(ownerPartyId, out var ownerParty));
            Assert.True(instance.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));

            count = ownerParty.MemberRoster.GetTroopCount(troop);
        });

        return count;
    }

    private int GrainIn(EnvironmentInstance instance)
    {
        var count = 0;

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(ownerPartyId, out var ownerParty));

            count = ownerParty.ItemRoster.GetItemNumber(DefaultItems.Grain);
        });

        return count;
    }

    private IssueBase AttachQuest(EnvironmentInstance instance, int companyTroopCount)
    {
        Assert.True(instance.ObjectManager.TryGetObject<Hero>(lordId, out var lord));
        Assert.True(instance.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));

        return AttachQuest(lord, troop, companyTroopCount);
    }

    private static IssueBase AttachQuest(Hero lord, CharacterObject troop, int companyTroopCount)
    {
        var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
        quest.QuestGiver = lord;
        quest._troubleCharacterObject = troop;
        quest._companyTroopCount = companyTroopCount;
        quest._questState = QuestBase.QuestStates.Ongoing;
        AccessTools.Field(typeof(QuestBase), nameof(QuestBase._journalEntries)).SetValue(quest, new MBList<JournalLog>());
        AccessTools.Field(typeof(QuestBase), nameof(QuestBase.RewardGold)).SetValue(quest, RewardGold);

        lord.Issue.IssueQuest = quest;
        return lord.Issue;
    }

    private IQuestTypeDescriptor Descriptor()
    {
        Assert.True(Server.Container.Resolve<IQuestTypeRegistry>().TryGetByName(IssueName, out var descriptor));
        return descriptor;
    }

    private void GiveTheLordTheIssue(EnvironmentInstance instance) => GiveTheLordTheIssue(instance, lordId, IssueId);

    private static void GiveTheLordTheIssue(EnvironmentInstance instance, string issueLordId, string issueId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(issueLordId, out var lord));

            using (new AllowedThread())
            {
                var issue = new Issue(lord);
                issue.StringId = issueId;
                issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;

                Campaign.Current.IssueManager._issues.Add(lord, issue);
                lord.OnIssueCreatedForHero(issue);
            }
        });
    }
}
