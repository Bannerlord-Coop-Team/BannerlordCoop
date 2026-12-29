using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.MapEventSides;
using HarmonyLib;
using Helpers;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;
using Branch = GameInterface.Services.Issues.Quests.RivalGangMovingIn.RivalGangMovingInBranch;
using Issue = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssue;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace E2E.Tests.Services.Issues;

public class RivalGangEndingTests : MapEventTestBase
{
    private const int Reward = 900;
    private readonly QuestScenario scenario;
    private readonly Quest quest;
    private readonly Quest local;
    private readonly int gold;
    private readonly int giverRelation;
    private readonly int rivalRelation;
    private Hero Owner => Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);

    public RivalGangEndingTests(ITestOutputHelper output) : base(output)
    {
        var rivalId = TestEnvironment.CreateRegisteredObject<Hero>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        scenario = new QuestScenario(TestEnvironment, (instance, giver) =>
            new Issue(giver, instance.GetRegisteredObject<Hero>(rivalId)));
        quest = Attach(Server);
        local = Attach(scenario.ClientA);
        scenario.ClientA.Call(() => local.StartQuest());

        var battle = CreateServerMapEvent(commit: false, attackerId: scenario.OwnerPartyId);
        var allyId = CreateServerParty();
        Server.Call(() =>
        {
            // Vanilla applies RelationshipChangeWithQuestGiver in its quest completion listener.
            new IssuesCampaignBehavior().RegisterEvents();
            EnsureEncounterModel();
            var party = Owner.PartyBelongedTo;
            quest._rivalGangLeaderParty = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            quest._allyGangLeaderParty = Server.GetRegisteredObject<MobileParty>(allyId);
            var service = Assert.IsType<RivalGangBattleService>(Server.Resolve<IRivalGangBattleService>());
            service.TrackFight(quest, Owner, party, party.MapEvent);
            Campaign.Current.MapEventManager.OnMapEventCreated(party.MapEvent);
            var ally = quest._allyGangLeaderParty.Party;
            using (Server.Resolve<IScriptedPartyJoinScope>().Enter(ally))
                ally.MapEventSide = party.MapEvent.AttackerSide;
            Assert.Same(party.MapEvent, ally.MapEvent);
        }, MapEventDisabledMethods.Append(AccessTools.Method(typeof(CultureObject), nameof(CultureObject.HasFeat))));
        (gold, giverRelation, rivalRelation) = Balances();

        Quest Attach(EnvironmentInstance instance)
        {
            var gang = (Quest)scenario.AttachQuest(instance, giver =>
            {
                var settlement = instance.GetRegisteredObject<Settlement>(settlementId);
                settlement.SetSettlementComponent(instance.GetRegisteredObject<Town>(townId));
                giver.StayingInSettlement = settlement;
                giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
                // Vanilla names the solver, and applies the giver relation, only for an accepted issue.
                giver.Issue.IsTriedToSolveBefore = true;
                return new Quest("gang_fight", giver, instance.GetRegisteredObject<Hero>(rivalId), 8, Reward, 0.5f);
            });
            instance.Call(() => Assert.True(instance.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA)));
            return gang;
        }
    }

    [Theory]
    [InlineData(BattleState.DefenderVictory, false, IssueOutcome.QuestFail, 0, -5, 0)]
    [InlineData(BattleState.None, false, IssueOutcome.QuestFail, 0, -5, 0)]
    [InlineData(BattleState.AttackerVictory, true, IssueOutcome.QuestBetrayal, Reward * 2, -15, 5)]
    [InlineData(BattleState.DefenderVictory, true, IssueOutcome.QuestBetrayal, 0, -10, -5)]
    [InlineData(BattleState.None, true, IssueOutcome.QuestBetrayal, 0, -10, -5)]
    public void LossOrBetrayalSettlesOnceOnTheServer(BattleState result, bool betrayed, IssueOutcome outcome,
        int payment, int giverChange, int rivalChange)
    {
        Send(RivalGangMovingInFinalizationProofStrategy.BranchFor(result, betrayed));

        Assert.Equal(outcome, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal((gold + payment, giverRelation + giverChange, rivalRelation + rivalChange), Balances());
    }

    [Fact]
    public void LoyalVictoryPaysOnceAtHandIn()
    {
        Send(RivalGangMovingInFinalizationProofStrategy.BranchFor(BattleState.AttackerVictory, false));

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Assert.Equal((gold, giverRelation, rivalRelation), Balances());
        var notice = Assert.Single(scenario.ClientA.InternalMessages.GetMessages<NetworkRivalGangBattle>());
        Assert.Equal((byte)RivalGangNotice.HandIn, notice.Notice);

        Send(Branch.HandIn);

        Assert.Equal(IssueOutcome.QuestSuccess,
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal((gold + Reward, giverRelation + 5, rivalRelation - 5), Balances());
    }

    [Fact]
    public void BattleEndCountsOnlyLossesReportedDuringTheFight()
    {
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        Server.Call(() =>
        {
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            Owner.PartyBelongedTo.MemberRoster.AddToCounts(troop, 5, woundedCount: 1);
            OwnerParty().Update();
        });
        TestEnvironment.FlushCoalescer();

        var client = scenario.ClientA;
        client.Call(() =>
        {
            var party = client.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId);
            Campaign.Current.MainParty = party;
            var side = party.MapEvent.AttackerSide;
            var owner = side.Parties.Single(p => p.Party == party.Party);
            var troop = client.GetRegisteredObject<CharacterObject>(troopId);
            var fighters = owner.Troops.Where(t => t.Troop == troop && !t.IsWounded).ToArray();
            side._allocatedTroops = fighters.ToDictionary(t => t.Descriptor, _ => owner);

            side.OnTroopKilled(fighters[0].Descriptor);
            side.OnTroopKilled(fighters[1].Descriptor);
            side.OnTroopWounded(fighters[2].Descriptor);
            side.OnTroopRouted(fighters[3].Descriptor, isOrderRetreat: false);
            Assert.Equal(0, side.TroopCasualties);
            Assert.Equal(0f, side.CasualtyStrength);
        });
        TestEnvironment.FlushCoalescer();

        Server.Call(() =>
        {
            var owner = OwnerParty();
            Assert.Equal(2, owner.DiedInBattle.TotalManCount);
            Assert.Equal(1, owner.WoundedInBattle.TotalManCount);
            var totals = new List<(int, int)>();
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this,
                ended => totals.Add((ended.AttackerSide.TroopCasualties, ended.DefenderSide.TroopCasualties)));
            try
            {
                var service = Server.Resolve<IRivalGangBattleService>();
                Assert.True(service.Finish(quest, BattleState.AttackerVictory, betrayed: false));
            }
            finally
            {
                CampaignEvents.MapEventEnded.ClearListeners(this);
            }
            Assert.Equal((4, 0), Assert.Single(totals));
        }, BattleResultDisabledMethods);
    }

    [Fact]
    public void RoutMarksOnlyTheReportedFighterOnTheServer()
    {
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        SeedPartyTroopOnAll(scenario.OwnerPartyId, troopId, 3);
        Server.Call(() => OwnerParty().Update());
        TestEnvironment.FlushCoalescer();

        var client = scenario.ClientA;
        var seed = 0;
        client.Call(() =>
        {
            var party = client.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId);
            Campaign.Current.MainParty = party;
            var owner = party.MapEvent.AttackerSide.Parties.Single(p => p.Party == party.Party);
            var troop = client.GetRegisteredObject<CharacterObject>(troopId);
            var fighter = owner.Troops.Where(t => t.Troop == troop).ElementAt(1);
            seed = fighter.Descriptor.UniqueSeed;
            owner.OnTroopRouted(fighter.Descriptor);
        });
        TestEnvironment.FlushCoalescer();

        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkTroopRouted>());
        Server.Call(() =>
        {
            var owner = OwnerParty();
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            Assert.Equal(seed, Assert.Single(owner.Troops, t => t.IsRouted).Descriptor.UniqueSeed);
            Assert.Equal(1, owner.RoutedInBattle.GetTroopCount(troop));
            Assert.Equal(1, owner.Party.MapEventSide.TroopCasualties);
            Assert.Equal(2, owner.Party.MemberRoster.GetTroopCount(troop));
        });
    }

    private MapEventParty OwnerParty() => Owner.PartyBelongedTo.MapEvent.AttackerSide.Parties
        .Single(p => p.Party == Owner.PartyBelongedTo.Party);

    private void Send(Branch branch)
    {
        // The test campaign has no encyclopedia pages for the journal links.
        var disabled = BattleResultDisabledMethods.Concat(new MethodBase[]
        {
            AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.GetCharacterProperties)),
            AccessTools.PropertyGetter(typeof(Settlement), nameof(Settlement.EncyclopediaLinkWithName)),
            AccessTools.PropertyGetter(typeof(Hero), nameof(Hero.EncyclopediaLinkWithName)),
        });
        scenario.ClientA.Call(() => scenario.ClientA.Resolve<IOutcomeDispatcher>().BeforeQuestBranch(local, (byte)branch), disabled);
        TestEnvironment.FlushCoalescer();
    }

    private (int Gold, int Giver, int Rival) Balances()
    {
        (int, int, int) balances = default;
        Server.Call(() => balances = (Owner.Gold, Owner.GetRelation(quest.QuestGiver), Owner.GetRelation(quest._rivalGangLeader)));
        return balances;
    }
}
