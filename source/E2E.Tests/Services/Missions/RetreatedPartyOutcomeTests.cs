using Coop.Api.Messaging;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.Players;
using GameInterface.Utils.LocalEvents;
using HarmonyLib;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Regression coverage for issue #2939.</summary>
public class RetreatedPartyOutcomeTests : MissionTestEnvironment
{
    private const string EnemyController = "enemy";
    private const string RemainingController = "remaining";
    private const string RetreaterController = "retreater";

    public RetreatedPartyOutcomeTests(ITestOutputHelper output) : base(output, numClients: 3) { }

    [Fact]
    public void AlliedPlayerRetreats_AllyLaterLoses_RetreaterIsNotCaptured()
    {
        var setup = SetupBattle();
        EnterBattle(Clients.ElementAt(1), setup.MapEventId);
        EnterBattle(Clients.ElementAt(2), setup.MapEventId);
        DepartBattle(RetreaterController, setup.MapEventId, wasRetreat: true);

        CommitEnemyVictory(setup.MapEventId);

        AssertNotCaptive(Server, setup.RetreaterHeroId);
        AssertCaptiveOf(Server, setup.RemainingHeroId, setup.EnemyPartyId);
    }

    [Fact]
    public void AlliedPlayerRetreatsThenReenters_AllyLaterLoses_ReenteredPlayerIsCaptured()
    {
        var setup = SetupBattle();
        EnterBattle(Clients.ElementAt(1), setup.MapEventId);
        EnterBattle(Clients.ElementAt(2), setup.MapEventId);
        DepartBattle(RetreaterController, setup.MapEventId, wasRetreat: true);
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this,
            new MissionMemberEntered(RetreaterController, setup.MapEventId, isFirstMember: false)));

        CommitEnemyVictory(setup.MapEventId);

        AssertCaptiveOf(Server, setup.RetreaterHeroId, setup.EnemyPartyId);
        AssertCaptiveOf(Server, setup.RemainingHeroId, setup.EnemyPartyId);
    }

    [Fact]
    public void NetworkBattleRetreated_UsesAuthenticatedSendingPeerParty()
    {
        var (mapEventId, partyIds) = SetupCoopBattle(EnemyController, RemainingController, RetreaterController);
        var authenticatedRetreater = Clients.ElementAt(2);

        Server.Call(() => Server.Resolve<GameInterface.Services.Players.IPlayerManager>()
            .BindRegisteredPeer(RetreaterController, authenticatedRetreater.NetPeer));
        authenticatedRetreater.Call(() => authenticatedRetreater.Resolve<Common.Network.INetwork>()
            .SendAll(new NetworkBattleRetreated(mapEventId)));

        AssertRetreated(mapEventId, partyIds[2], expected: true);
        AssertRetreated(mapEventId, partyIds[1], expected: false);
    }

    [Fact]
    public void NormalMissionLeave_DoesNotMarkPartyRetreated()
    {
        var (mapEventId, partyIds) = SetupCoopBattle(EnemyController, RemainingController, RetreaterController);

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this,
            new MissionMemberDeparted(RetreaterController, mapEventId, wasRetreat: true, isInstanceEmpty: false, withdraws: true)));

        AssertRetreated(mapEventId, partyIds[2], expected: false);
    }
    
    [Fact]
    public void AlliedPlayerRetreats_AllyLaterWins_RemainingWinnerReceivesRewardsOnceAndRetreaterDoesNot()
    {
        var setup = SetupBattle();
        EnterBattle(Clients.ElementAt(1), setup.MapEventId);
        EnterBattle(Clients.ElementAt(2), setup.MapEventId);
        DepartBattle(RetreaterController, setup.MapEventId, wasRetreat: true);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(setup.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.RemainingPartyId, out var remainingParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.RetreaterPartyId, out var retreaterParty));

            MapEventParty remainingMapEventParty = mapEvent.DefenderSide.Parties.Single(party => ReferenceEquals(party.Party, remainingParty.Party));
            MapEventParty retreaterMapEventParty = mapEvent.DefenderSide.Parties.Single(party => ReferenceEquals(party.Party, retreaterParty.Party));

            float remainingRenownBefore = remainingParty.LeaderHero.Clan.Renown;
            float remainingInfluenceBefore = remainingParty.LeaderHero.Clan.Influence;
            float retreaterRenownBefore = retreaterParty.LeaderHero.Clan.Renown;
            float retreaterInfluenceBefore = retreaterParty.LeaderHero.Clan.Influence;

            var enemyParty = Server.GetRegisteredObject<MobileParty>(setup.EnemyPartyId);
            // The enemy can spawn with just its hero, so give it troops to lose before recording its strength.
            SetTroops(enemyParty, GameObjectCreator.CreateInitializedObject<CharacterObject>(), 10);
            mapEvent.RecalculateStrengthOfSides();
            enemyParty.MemberRoster.RemoveIf(troop => !troop.Character.IsHero);
            mapEvent.BattleState = BattleState.DefenderVictory;

            Assert.True(mapEvent._mapEventResultsApplied);
            Assert.True(remainingMapEventParty.GainedRenown > 0f);
            Assert.True(remainingMapEventParty.GainedInfluence > 0f);
            Assert.Equal(0f, retreaterMapEventParty.GainedRenown);
            Assert.Equal(0f, retreaterMapEventParty.GainedInfluence);

            Assert.Single(Server.InternalMessages.GetMessages<GenericEvent<Clan, float>>(),
                change => change.Instance == remainingParty.LeaderHero.Clan && change.GetType().Name == "Clan_Renown_SetLocalMessage");
            Assert.True(remainingParty.LeaderHero.Clan.Renown > remainingRenownBefore);
            Assert.True(remainingParty.LeaderHero.Clan.Influence > remainingInfluenceBefore);
            Assert.Equal(retreaterRenownBefore, retreaterParty.LeaderHero.Clan.Renown);
            Assert.Equal(retreaterInfluenceBefore, retreaterParty.LeaderHero.Clan.Influence);
        }, MapEventDisabledMethods);
    }
    
    [Fact]
    public void AlliedPlayerRetreats_AllyLaterLoses_WinnerRewardsExcludeRetreaterStrength()
    {
        var setup = SetupBattle();
        EnterBattle(Clients.ElementAt(1), setup.MapEventId);
        EnterBattle(Clients.ElementAt(2), setup.MapEventId);
        DepartBattle(RetreaterController, setup.MapEventId, wasRetreat: true);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(setup.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.EnemyPartyId, out var enemyParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.RemainingPartyId, out var remainingParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.RetreaterPartyId, out var retreaterParty));

            MapEventParty enemyMapEventParty = mapEvent.AttackerSide.Parties.Single(party => ReferenceEquals(party.Party, enemyParty.Party));

            float remainingPreBattleStrength = remainingParty.Party.GetCustomStrength(mapEvent.DefenderSide.MissionSide, mapEvent.SimulationContext);

            remainingParty.MemberRoster.Clear();

            float remainingPostBattleStrength = remainingParty.Party.GetCustomStrength(mapEvent.DefenderSide.MissionSide, mapEvent.SimulationContext);

            Assert.True(remainingPreBattleStrength > remainingPostBattleStrength);

            float retreaterStrength = retreaterParty.Party.GetCustomStrength(mapEvent.DefenderSide.MissionSide, mapEvent.SimulationContext);

            var eligibleStrengthOfSide = mapEvent.StrengthOfSide.ToArray();

            eligibleStrengthOfSide[(int)mapEvent.DefenderSide.MissionSide] -= retreaterStrength;

            float originalAttackerRenownValue = mapEvent.AttackerSide.RenownValue;
            float originalAttackerInfluenceValue = mapEvent.AttackerSide.InfluenceValue;

            mapEvent.AttackerSide.CalculateRenownAndInfluenceValuesOnPartyInvolved(eligibleStrengthOfSide);

            float expectedRenownValue = mapEvent.AttackerSide.RenownValue;
            float expectedInfluenceValue = mapEvent.AttackerSide.InfluenceValue;

            mapEvent.AttackerSide.RenownValue = originalAttackerRenownValue;
            mapEvent.AttackerSide.InfluenceValue = originalAttackerInfluenceValue;

            float eligibleDefeatedStrength = eligibleStrengthOfSide[(int)mapEvent.DefenderSide.MissionSide];
            float rewardMultiplier = eligibleDefeatedStrength == 0f ? 0f : (eligibleDefeatedStrength - remainingPostBattleStrength) / eligibleDefeatedStrength;

            Assert.True(rewardMultiplier > 0f);

            float contributionShare = (float)enemyMapEventParty.ContributionToBattle / mapEvent.AttackerSide.CalculateTotalContribution();

            var rewardModel = Campaign.Current.Models.BattleRewardModel;

            float expectedRenown = rewardModel.CalculateRenownGain(enemyParty.Party, expectedRenownValue, contributionShare, rewardMultiplier, includeDescriptions: false).ResultNumber;
            float expectedInfluence = rewardModel.CalculateInfluenceGain(enemyParty.Party, expectedInfluenceValue, contributionShare, rewardMultiplier, includeDescriptions: false).ResultNumber;

            mapEvent.BattleState = BattleState.AttackerVictory;
            mapEvent.CalculateMapEventResults();

            Assert.Equal(expectedRenown, enemyMapEventParty.GainedRenown, precision: 5);
            Assert.Equal(expectedInfluence, enemyMapEventParty.GainedInfluence, precision: 5);
        }, MapEventDisabledMethods);
    }

    // 10 and 10 leave the losing side below its remaining party (negative gains), 0 and 100 take it below 0 (NaN gains)
    [Theory]
    [InlineData(10, 10, false)]
    [InlineData(0, 100, true)]
    public void AlliedPlayerRetreatsStrongerThanAtJoin_AllyLaterLoses_WinnerRewardsAreNotNegativeOrNaN(int remainingTroops, int retreaterTroops, bool dropsBelowZero)
    {
        var setup = SetupBattle();
        Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(EnemyController, out var enemy));
        SeedHeroInParty(enemy.HeroId, setup.EnemyPartyId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(setup.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.EnemyPartyId, out var enemyParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.RemainingPartyId, out var remainingParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.RetreaterPartyId, out var retreaterParty));
            var troop = GameObjectCreator.CreateInitializedObject<CharacterObject>();
            enemyParty.MemberRoster.AddToCounts(troop, 10);
            SetTroops(remainingParty, troop, remainingTroops);
            SetTroops(retreaterParty, troop, retreaterTroops);
            enemyParty.LeaderHero.Clan.Kingdom = GameObjectCreator.CreateInitializedObject<Kingdom>();

            // Under 30 morale the retreater's troops count at 0.7 when it joins, and its morale recovers before the end
            retreaterParty.RecentEventsMorale = -100f;
            mapEvent.RecalculateStrengthOfSides();
            retreaterParty.RecentEventsMorale = 100f;
        }, MapEventDisabledMethods);

        EnterBattle(Clients.ElementAt(1), setup.MapEventId);
        EnterBattle(Clients.ElementAt(2), setup.MapEventId);
        DepartBattle(RetreaterController, setup.MapEventId, wasRetreat: true);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(setup.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.EnemyPartyId, out var enemyParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.RemainingPartyId, out var remainingParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(setup.RetreaterPartyId, out var retreaterParty));
            MapEventParty enemyMapEventParty = mapEvent.AttackerSide.Parties.Single(party => ReferenceEquals(party.Party, enemyParty.Party));

            // Without the floor, removing the retreater's current strength leaves the defenders below their remaining party
            var defender = mapEvent.DefenderSide.MissionSide;
            float retreaterStrength = retreaterParty.Party.GetCustomStrength(defender, mapEvent.SimulationContext);
            float remainingStrength = remainingParty.Party.GetCustomStrength(defender, mapEvent.SimulationContext);
            float strengthWithoutFloor = mapEvent.StrengthOfSide[(int)defender] - retreaterStrength;
            Assert.True(strengthWithoutFloor < remainingStrength);
            Assert.Equal(dropsBelowZero, strengthWithoutFloor < 0f);

            // The field, because the setter also commits the results and captures the losers before this runs
            mapEvent._battleState = BattleState.AttackerVictory;
            mapEvent.CalculateMapEventResults();

            // The remaining defender lost nothing, so renown and influence are 0. Morale gain has a base value and ignores
            // the defeated share, so it stays positive unless it is NaN
            Assert.Equal(0f, enemyMapEventParty.GainedRenown);
            Assert.Equal(0f, enemyMapEventParty.GainedInfluence);
            Assert.True(enemyMapEventParty.GainedMorale > 0f);
        }, MapEventDisabledMethods);
    }

    // Test parties start with random troops, so the theory fixes them to decide which side of 0 the losers end up on
    private static void SetTroops(MobileParty party, CharacterObject troop, int count)
    {
        party.MemberRoster.RemoveIf(element => !element.Character.IsHero);
        party.MemberRoster.AddToCounts(troop, count);
    }

    private OutcomeSetup SetupBattle()
    {
        var (mapEventId, partyIds, heroIds) = SetupCoopBattleWithHeroes(EnemyController, RemainingController, RetreaterController);
        SeedHeroInParty(heroIds[1], partyIds[1]);
        SeedHeroInParty(heroIds[2], partyIds[2]);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyIds[1], out var remainingParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyIds[2], out var retreaterParty));

            retreaterParty.Party.MapEventSide = mapEvent.DefenderSide;

            var kingdom = GameObjectCreator.CreateInitializedObject<Kingdom>();
            remainingParty.LeaderHero.Clan.Kingdom = kingdom;
            retreaterParty.LeaderHero.Clan.Kingdom = kingdom;

            mapEvent.RecalculateStrengthOfSides();

            foreach (MapEventSide side in mapEvent._sides)
            {
                side?.CalculateRenownAndInfluenceValuesOnPartyInvolved(mapEvent.StrengthOfSide);
            }
        }, MapEventDisabledMethods);

        return new OutcomeSetup(mapEventId, partyIds[0], partyIds[1], partyIds[2], heroIds[2], heroIds[1]);
    }

    private void SeedHeroInParty(string heroId, string partyId)
    {
        void Seed(EnvironmentInstance instance)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                using (new AllowedThread())
                {
                    party.MemberRoster.AddToCounts(hero.CharacterObject, 1);
                    hero.PartyBelongedTo = party;
                }
            }, MapEventDisabledMethods);
        }

        Seed(Server);
        foreach (var client in Clients) Seed(client);
    }

    private void CommitEnemyVictory(string mapEventId)
    {
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(DefaultBattleRewardModel), nameof(DefaultBattleRewardModel.GetCaptureMemberChancesForWinnerParties)))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyCasualties"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyItems"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyPrisoners"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyShips"))
            .Append(AccessTools.Method(typeof(MapEvent), "MovePartyToSuitablePositionOnMapEventFinalize")).ToList();

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new AuthoritativeBattleConclusionRequested(mapEventId, BattleState.AttackerVictory, hostEpoch: 1)), disabledMethods);
    }

    private void AssertRetreated(string mapEventId, string partyId, bool expected)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.Equal(expected,
                Server.Resolve<IRetreatedMapEventPartyTracker>().IsRetreated(mapEvent, party.Party));
        });
    }

    private static void AssertNotCaptive(EnvironmentInstance instance, string heroId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.False(hero.IsPrisoner);
            Assert.Null(hero.PartyBelongedToAsPrisoner);
        });
    }

    private static void AssertCaptiveOf(EnvironmentInstance instance, string heroId, string captorPartyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(captorPartyId, out var captor));
            Assert.True(hero.IsPrisoner);
            Assert.Same(captor.Party, hero.PartyBelongedToAsPrisoner);
        });
    }

    private readonly struct OutcomeSetup
    {
        public string MapEventId { get; }
        public string EnemyPartyId { get; }
        public string RemainingPartyId { get; }
        public string RetreaterPartyId { get; }
        public string RetreaterHeroId { get; }
        public string RemainingHeroId { get; }

        public OutcomeSetup(string mapEventId, string enemyPartyId, string remainingPartyId, string retreaterPartyId, string retreaterHeroId, string remainingHeroId)
        {
            MapEventId = mapEventId;
            EnemyPartyId = enemyPartyId;
            RemainingPartyId = remainingPartyId;
            RetreaterPartyId = retreaterPartyId;
            RetreaterHeroId = retreaterHeroId;
            RemainingHeroId = remainingHeroId;
        }
    }
}