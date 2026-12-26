using Common.Util;
using E2E.Tests.Util;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace E2E.Tests.Services.MapEvents;

/// <summary>No XP: hits, surgery and the end of a practice battle teach nothing.</summary>
public partial class PracticeBattleTests
{
    // The server can't tell a late report of a practice hit from an ordinary one once the attacker's party has left.
    [Fact]
    public void HitInPracticeMission_IsNotReportedToTheServer_WhileInAnOrdinaryMissionItIs()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        MarkPracticeBattle(client, practice.MapEventId);

        int HitsReportedFrom(MapEventContext battle)
        {
            EnterMission(client, battle.MapEventId);
            client.NetworkSentMessages.Clear();
            client.Call(() =>
            {
                var troop = client.GetRegisteredObject<CharacterObject>(troopId);
                var party = client.GetRegisteredObject<MapEvent>(battle.MapEventId).AttackerSide.Parties[0].Party;
                IAgentOriginBase attacker = new CoopAgentOrigin(troop, party, 0, null, default);
                attacker.OnScoreHit(troop, null, damage: 30, isFatal: true, isTeamKill: false, attackerWeapon: null);
            }, MapEventDisabledMethods);
            return client.NetworkSentMessages.GetMessageCount<NetworkTroopScoreHit>();
        }

        Assert.Equal(0, HitsReportedFrom(practice));
        Assert.Equal(1, HitsReportedFrom(ordinary));
    }

    [Fact]
    public void HitInPracticeBattle_EarnsNoTroopXpOrContribution_WhileInAnOrdinaryBattleItDoes()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        (int TroopXp, int Contribution) EarnedBy(MapEventContext battle)
        {
            (int, int) earned = default;
            Server.Call(() =>
            {
                Server.UseModels(new FixedHitXpModel());
                var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
                var attacker = Server.GetRegisteredObject<MapEvent>(battle.MapEventId).AttackerSide.Parties[0];
                attacker.Party.MemberRoster.AddToCounts(troop, 1);
                attacker.Update();
                var descriptor = attacker.Troops.First(element => element.Troop == troop).Descriptor;
                var contributionBefore = attacker.ContributionToBattle;

                attacker.OnTroopScoreHit(descriptor, troop, 30,
                    isFatal: true, isTeamKill: false, attackerWeapon: null, isSimulatedHit: false, captain: null);

                earned = (attacker.Troops[descriptor].XpGained, attacker.ContributionToBattle - contributionBefore);
            }, MapEventDisabledMethods);
            return earned;
        }

        Assert.Equal((40, 40), EarnedBy(ordinary));
        Assert.Equal((0, 0), EarnedBy(practice));
    }

    [Fact]
    public void HitsAndSurgeryInPracticeBattle_TeachNothing_WhileInAnOrdinaryBattleTheyDo()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        using var lessons = new MethodCallRecorder(
            AccessTools.Method(typeof(SkillLevelingManager), nameof(SkillLevelingManager.OnCombatHit)),
            AccessTools.Method(typeof(SkillLevelingManager), nameof(SkillLevelingManager.OnSurgeryApplied)));

        string[] LessonsFrom(MapEventContext battle)
        {
            lessons.Clear();
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetId(Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId).Party, out var partyBaseId));
                var peer = Clients.First().NetPeer;
                Server.SimulateMessage(peer, new NetworkBattleHitReward(battle.MapEventId, troopId, troopId, captainId: null, heroId: null,
                    BattleSideEnum.Defender, BattleSideEnum.Attacker, isAgentMounted: false, lastSpeedBonus: 0f, lastShotDifficulty: 0f,
                    isSiegeEngineHit: false, lastAttackerWeapon: null, AgentAttackType.Standard, hitpointRatio: 0.5f, damageAmount: 20f,
                    partyBaseId, isSneakAttack: false, affectedAgentHealth: 0f, isAffectorUnderCommand: false));
                Server.SimulateMessage(peer, new NetworkBattleSurgeryReward(battle.AttackerPartyId, battle.MapEventId, true, 3));
            });
            Server.PumpGameThread();
            return lessons.CallsFor(Server);
        }

        Assert.Equal(new[] { nameof(SkillLevelingManager.OnCombatHit), nameof(SkillLevelingManager.OnSurgeryApplied) }, LessonsFrom(ordinary));
        Assert.Empty(LessonsFrom(practice));
    }

    [Fact]
    public void EndOfPracticeBattle_GivesNoPerkXpOrHealingAndUpgradesNobody()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);
        var recovery = AccessTools.Method(typeof(CampaignBattleRecoveryBehavior), nameof(CampaignBattleRecoveryBehavior.CheckRecoveryForMapEventSide));
        var upgrade = AccessTools.Method(typeof(PartyUpgraderCampaignBehavior), nameof(PartyUpgraderCampaignBehavior.UpgradeReadyTroops));
        using var calls = new MethodCallRecorder(Priority.First, recovery, upgrade);
        // Recorded last, so only healing that the practice rule lets through counts.
        using var healing = new MethodCallRecorder(Priority.Last,
            AccessTools.Method(typeof(PartyHealCampaignBehavior), nameof(PartyHealCampaignBehavior.OnBattleEndCheckPerkEffects)));

        string[] CallsAfter(MapEventContext battle)
        {
            calls.Clear();
            healing.Clear();
            Server.Call(() =>
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
                ObjectHelper.SkipConstructor<PartyHealCampaignBehavior>().OnBattleEndCheckPerkEffects(mapEvent);
                ObjectHelper.SkipConstructor<CampaignBattleRecoveryBehavior>().OnMapEventEnded(mapEvent);
                ObjectHelper.SkipConstructor<PartyUpgraderCampaignBehavior>().MapEventEnded(mapEvent);
            }, MapEventDisabledMethods);
            return calls.CallsFor(Server);
        }

        Assert.Equal(new[] { recovery.Name, recovery.Name, upgrade.Name, upgrade.Name }, CallsAfter(ordinary));
        Assert.Equal(1, healing.CountFor(Server));
        Assert.Empty(CallsAfter(practice));
        Assert.Equal(0, healing.CountFor(Server));
    }

    /// <summary>Every hit is worth the same XP, without reading the troops' power or perks.</summary>
    private sealed class FixedHitXpModel : DefaultCombatXpModel
    {
        public override ExplainedNumber GetXpFromHit(CharacterObject attackerTroop, CharacterObject captain, CharacterObject attackedTroop,
            PartyBase attackerParty, int damage, bool isFatal, MissionTypeEnum missionType) => new(40f);
    }
}
