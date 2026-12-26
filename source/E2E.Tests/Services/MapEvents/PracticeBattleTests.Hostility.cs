using Common.Util;
using GameInterface.Services.MapEvents.Handlers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace E2E.Tests.Services.MapEvents;

/// <summary>No hostility: a practice battle starts no war and adds nothing to one.</summary>
public partial class PracticeBattleTests
{
    [Fact]
    public void KnockoutsInPracticeBattle_AreNoCasualtiesOfAWarThatStartedMeanwhile()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);

        int WarCasualtiesAfter(MapEventContext battle)
        {
            var casualties = 0;
            Server.Call(() =>
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
                var attackers = mapEvent.AttackerSide.LeaderParty.MapFaction;
                var defenders = mapEvent.DefenderSide.LeaderParty.MapFaction;
                mapEvent.AttackerSide.TroopCasualties = 3;
                FactionManager.DeclareWar(attackers, defenders);

                ObjectHelper.SkipConstructor<CampaignWarManagerBehavior>().MapEventEnded(mapEvent);

                var war = attackers.GetStanceWith(defenders);
                casualties = war.TroopCasualties1 + war.TroopCasualties2;
            }, MapEventDisabledMethods);
            return casualties;
        }

        Assert.Equal(3, WarCasualtiesAfter(ordinary));
        Assert.Equal(0, WarCasualtiesAfter(practice));
    }

    [Fact]
    public void AttackInPracticeBattle_StartsNoWar()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);

        Server.Call(() =>
        {
            EnsureEncounterModel();
            // Each battle's two parties lead their own neutral clans, so an ordinary attack turns them hostile.
            (bool AtWar, int Relation) Attack(string mapEventId)
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
                var attacker = mapEvent.AttackerSide.LeaderParty;
                var defenderFaction = mapEvent.DefenderSide.LeaderParty.MapFaction;
                Assert.False(attacker.MapFaction.IsAtWarWith(defenderFaction));
                var relationBefore = attacker.LeaderHero.GetRelation(defenderFaction.Leader);

                MapEventHostileActionConsequences.Apply(mapEvent, attacker, "practice test attack");

                return (attacker.MapFaction.IsAtWarWith(defenderFaction),
                    attacker.LeaderHero.GetRelation(defenderFaction.Leader) - relationBefore);
            }

            Assert.Equal((true, -10), Attack(ordinary.MapEventId));
            Assert.Equal((false, 0), Attack(practice.MapEventId));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void PartiesInOrJoiningThePracticeBattle_AreExemptFromHostileActions()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);
        var joinerId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Server.Call(() =>
        {
            EnsureEncounterModel();
            // The battle menu asks the same model whether to warn that fighting the other party will cause a war.
            var model = Campaign.Current.Models.EncounterModel;
            var ordinaryBattle = Server.GetRegisteredObject<MapEvent>(ordinary.MapEventId);
            var practiceBattle = Server.GetRegisteredObject<MapEvent>(practice.MapEventId);
            var practiceAttacker = practiceBattle.AttackerSide.LeaderParty;
            var practiceDefender = practiceBattle.DefenderSide.LeaderParty;

            Assert.False(model.IsEncounterExemptFromHostileActions(
                ordinaryBattle.AttackerSide.LeaderParty, ordinaryBattle.DefenderSide.LeaderParty));
            Assert.True(model.IsEncounterExemptFromHostileActions(practiceAttacker, practiceDefender));
            Assert.True(model.IsEncounterExemptFromHostileActions(practiceDefender, practiceAttacker));
            Assert.False(model.IsEncounterExemptFromHostileActions(ordinaryBattle.AttackerSide.LeaderParty, practiceDefender));
            Assert.False(model.IsEncounterExemptFromHostileActions(practiceDefender, ordinaryBattle.AttackerSide.LeaderParty));

            // Its menu opens before the server's answer puts the joiner on a side.
            var joiner = Server.GetRegisteredObject<MobileParty>(joinerId).Party;
            Assert.True(model.IsEncounterExemptFromHostileActions(joiner, practiceDefender));
            Assert.False(model.IsEncounterExemptFromHostileActions(joiner, ordinaryBattle.DefenderSide.LeaderParty));
        }, MapEventDisabledMethods);
    }
}
