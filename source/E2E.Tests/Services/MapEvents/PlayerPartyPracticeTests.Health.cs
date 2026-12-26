using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Network.Messages;
using Common.Serialization;
using Coop.Api.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.CoopSessionData;
using GameInterface.CoopSessionData.Save.Data;
using GameInterface.Policies;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.Players.Messages;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using LiteNetLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;

namespace E2E.Tests.Services.MapEvents;

// Everyone leaves a practice battle with the health it joined with, whichever way it ends for them.
public partial class PlayerPartyPracticeTests
{
    private static readonly PartyHealth Before = new(HeroHitPoints: 80, WoundedTroops: 1);
    private static readonly PartyHealth Beaten = new(HeroHitPoints: 5, WoundedTroops: 4);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeaderWhoEndsTheBattle_AndTheOpponent_GetTheirHealthBack_OnlyAfterPractice(bool practice)
    {
        var players = CreateBattlePlayers("Health");
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = practice ? StartPracticeBattle(players) : StartOrdinaryBattle(players);
        Wound(troopId, players.InitiatorId, players.ResponderId);

        LeaveAsLeader(mapEventId);

        AssertBattleEnded(mapEventId);
        AssertHealthEverywhere(practice ? Before : Beaten, troopId, players.InitiatorId, players.ResponderId);
    }

    [Fact]
    public void PlayerWhoLosesTheConnectionDuringPractice_GetsTheirHealthBack()
    {
        var players = CreateBattlePlayers("Health");
        var client = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, "HealthInitiator");
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartPracticeBattle(players);
        Wound(troopId, players.InitiatorId, players.ResponderId);

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(client.NetPeer, default(DisconnectInfo))),
            JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();
        // The other player was never connected, so nobody is left online and the battle ends once the grace period is over.
        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            MapEventPatches.SetAllPlayersOfflineSince(mapEvent, DateTime.UtcNow - MapEventConfig.OfflinePlayerGracePeriod - TimeSpan.FromMinutes(1));
            mapEvent.Update();
        }, JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();

        AssertBattleEnded(mapEventId);
        AssertHealthEverywhere(Before, troopId, players.InitiatorId, players.ResponderId);
    }

    [Fact]
    public void PlayerWhoJoinedLater_LeavesWithTheirHealthBack_WhileTheOthersFightOn()
    {
        var players = CreateBattlePlayers("Health");
        var (_, joinerId) = CreatePlayerHeroParty(JoinerId);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), JoinerId);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId, joinerId);
        var mapEventId = StartPracticeBattle(players);
        Assert.True(RequestJoin(Clients.First(), mapEventId, joinerId, BattleSideEnum.Defender));
        Wound(troopId, players.InitiatorId, players.ResponderId, joinerId);

        LeaveBattle(joinerId);

        AssertHealthEverywhere(Before, troopId, joinerId);
        AssertHealthEverywhere(Beaten, troopId, players.InitiatorId, players.ResponderId);
        Server.Call(() =>
        {
            Assert.Null(Server.GetRegisteredObject<MobileParty>(joinerId).MapEvent);
            Assert.Same(Server.GetRegisteredObject<MapEvent>(mapEventId), Server.GetRegisteredObject<MobileParty>(players.ResponderId).MapEvent);
        });

        // Each record goes with its party, so a later load gives nobody old health back.
        AssertHealthRecords(players.InitiatorId, players.ResponderId);
        LeaveAsLeader(mapEventId);
        AssertHealthRecords();
    }

    // A war between the two sides changes nothing for those already fighting: it stays practice to its end.
    [Fact]
    public void WarStartingDuringPractice_LetsItFinishAsPractice_ButNoNewOneStarts()
    {
        var players = CreateBattlePlayers("Health");
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartPracticeBattle(players);

        Server.Call(() =>
        {
            var initiator = Server.GetRegisteredObject<MobileParty>(players.InitiatorId);
            var responder = Server.GetRegisteredObject<MobileParty>(players.ResponderId);
            VillageHostileFactionStanceHelper.ApplyWarStance(initiator.MapFaction, responder.MapFaction);
        }, JoinDisabledMethods);
        Wound(troopId, players.InitiatorId, players.ResponderId);
        LeaveAsLeader(mapEventId);

        AssertBattleEnded(mapEventId);
        AssertHealthEverywhere(Before, troopId, players.InitiatorId, players.ResponderId);
        Server.Call(() => Assert.Equal(PracticeBattleRefusal.AtWar, Server.Resolve<IPracticeBattleService>().GetStartRefusal(
            Server.GetRegisteredObject<MobileParty>(players.InitiatorId).Party, Server.GetRegisteredObject<MobileParty>(players.ResponderId).Party)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HealthReportedByTheClosingPracticeMission_AfterTheBattleEnded_IsDropped(bool isInTheNextOne)
    {
        var players = CreateBattlePlayers("Health");
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartPracticeBattle(players);
        var client = Clients.First();
        EnterMission(client, mapEventId);
        try
        {
            ReportHitPoints(client, players.InitiatorId, 40);
            Assert.Equal(40, HealthOn(Server, players.InitiatorId, troopId).HeroHitPoints);

            LeaveAsLeader(mapEventId);
            if (isInTheNextOne) StartPracticeBattle(players);
            ReportHitPoints(client, players.InitiatorId, 5);
            AssertHealthEverywhere(Before, troopId, players.InitiatorId);
        }
        finally
        {
            client.Call(BattleSpawnGate.EndBattle);
        }

        // Once that mission is closed, the player's other health changes count again.
        ReportHitPoints(client, players.InitiatorId, 60);
        Assert.Equal(60, HealthOn(Server, players.InitiatorId, troopId).HeroHitPoints);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveMadeDuringPractice_GivesEveryoneTheirHealthBackAfterTheLoad(bool oneCountIsDamaged)
    {
        var players = CreateBattlePlayers("Health");
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        // A loaded battle has no practice mark, so an ordinary battle whose parties were recorded stands in for it.
        var mapEventId = StartOrdinaryBattle(players);

        Server.Call(() =>
        {
            var health = Server.Resolve<IPracticeBattleHealth>();
            foreach (var partyId in new[] { players.InitiatorId, players.ResponderId })
                health.Remember(Server.GetRegisteredObject<MobileParty>(partyId).Party);

            var sessions = Server.Resolve<ICoopSessionProvider>();
            var options = new JsonFileIO().JsonOptions;
            var file = JsonNode.Parse(JsonSerializer.Serialize((CoopSession)sessions.CoopSession, options))!;
            if (oneCountIsDamaged)
            {
                var record = file["PracticeBattleData"]!["PartyHealth"]![Server.GetRegisteredObject<MobileParty>(players.InitiatorId).StringId]!;
                record["WoundedTroops"]![Server.GetRegisteredObject<CharacterObject>(troopId).StringId] = -1;
            }
            sessions.CoopSession = file.Deserialize<CoopSession>(options)!;
        });
        Wound(troopId, players.InitiatorId, players.ResponderId);

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            Server.Resolve<IMessageBroker>().Publish(this, new SavedPlayerRegistrationsRestored());

            Server.Resolve<IMapEventLoadCleaner>().CleanUpLoadedMapEvents();

            // The mark is back before the load ends the battle, so the end follows the practice rules.
            Assert.True(PracticeBattles.IsPractice(mapEvent));
            Assert.Empty(Server.Resolve<ICoopSessionProvider>().CoopSession.PracticeBattleData.PartyHealth);
        }, JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();

        AssertBattleEnded(mapEventId);
        AssertHealthEverywhere(oneCountIsDamaged ? Before with { WoundedTroops = Beaten.WoundedTroops } : Before, troopId, players.InitiatorId);
        AssertHealthEverywhere(Before, troopId, players.ResponderId);
    }

    [Fact]
    public void HealthGivenBackBeforeTheServerRuns_AlsoLowersTheWoundedTotal()
    {
        var (partyId, _) = CreateBattlePlayers("Health");
        var troopId = SeedHealth(partyId);
        Server.Call(() => Server.Resolve<IPracticeBattleHealth>().Remember(Server.GetRegisteredObject<MobileParty>(partyId).Party));
        Wound(troopId, partyId);

        Server.Call(() =>
        {
            var roster = Server.GetRegisteredObject<MobileParty>(partyId).MemberRoster;
            Assert.Equal(Beaten.WoundedTroops, roster.TotalWoundedRegulars);

            // A load is repaired before the server runs, and until then the policy lets every original through.
            var policy = (TestPolicy)Server.Resolve<ISyncPolicy>();
            policy.AllowOriginals = true;
            try
            {
                Server.Resolve<IPracticeBattleHealth>().GiveBack(Server.GetRegisteredObject<MobileParty>(partyId).Party);
            }
            finally
            {
                policy.AllowOriginals = false;
            }

            Assert.Equal(Before.WoundedTroops, roster.TotalWoundedRegulars);
        });
    }

    [Fact]
    public void HealthRecordThatCannotBeGivenBack_StopsNeitherTheLoadNorTheOthersHealth()
    {
        var (brokenId, otherId) = CreateBattlePlayers("Health");
        var troopId = SeedHealth(brokenId, otherId);
        Server.Call(() =>
        {
            foreach (var partyId in new[] { brokenId, otherId })
                Server.Resolve<IPracticeBattleHealth>().Remember(Server.GetRegisteredObject<MobileParty>(partyId).Party);
        });
        Wound(troopId, brokenId, otherId);

        using (FailTroopRecovery(brokenId))
            Server.Call(() => Server.Resolve<IMapEventLoadCleaner>().CleanUpLoadedMapEvents(), JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();

        AssertHealthEverywhere(OnlyLeaderRecovered, troopId, brokenId);
        AssertHealthEverywhere(Before, troopId, otherId);
        AssertHealthRecords();
    }

    [Fact]
    public void HealthThatCannotBeGivenBack_KeepsNobodyInAnEndingPracticeBattle()
    {
        var players = CreateBattlePlayers("Health");
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartPracticeBattle(players);
        Wound(troopId, players.InitiatorId, players.ResponderId);

        using (FailTroopRecovery(players.InitiatorId))
            LeaveAsLeader(mapEventId);

        AssertBattleEnded(mapEventId);
        Server.Call(() =>
        {
            Assert.Null(Server.GetRegisteredObject<MobileParty>(players.InitiatorId).MapEvent);
            Assert.Null(Server.GetRegisteredObject<MobileParty>(players.ResponderId).MapEvent);
        });
        AssertHealthEverywhere(OnlyLeaderRecovered, troopId, players.InitiatorId);
        AssertHealthEverywhere(Before, troopId, players.ResponderId);
        AssertHealthRecords();
    }

    // The server's cleanup of a battle that broke while it ended, also behind the unstuck command.
    [Fact]
    public void PartyItsEndedPracticeBattleNoLongerLists_GetsItsHealthBackWhenReleased()
    {
        var players = CreateBattlePlayers("Health");
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartPracticeBattle(players);
        Wound(troopId, players.InitiatorId, players.ResponderId);

        Server.Call(() =>
        {
            var responder = Server.GetRegisteredObject<MobileParty>(players.ResponderId).Party;
            Assert.Equal(1, responder.MapEventSide._battleParties.RemoveAll(entry => entry.Party == responder));
            Server.GetRegisteredObject<MapEvent>(mapEventId).State = MapEventState.WaitingRemoval;

            var (releasedParties, failedMapEventIds) = Server.Resolve<IMapEventLoadCleaner>().ReleaseEndedMapEventLinks();

            Assert.Contains(responder, releasedParties);
            Assert.Empty(failedMapEventIds);
        }, JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();

        AssertHealthEverywhere(Before, troopId, players.InitiatorId, players.ResponderId);
        AssertHealthRecords();
    }

    [Fact]
    public void JoinerWhoseHealthCannotBeRecorded_StaysOutside_AndCanJoinTheNextTime()
    {
        var mapEventId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var (_, joinerId) = CreatePlayerHeroParty(JoinerId);

        Server.Call(() =>
        {
            var joiner = Server.GetRegisteredObject<MobileParty>(joinerId).Party;
            using (new FailingCall(AccessTools.Method(typeof(PracticeBattleHealth), nameof(PracticeBattleHealth.Remember)), joiner))
                Assert.Throws<InvalidOperationException>(() => JoinDefenders(mapEventId, joinerId));
            Assert.Null(joiner.MapEventSide);
            Assert.DoesNotContain(joiner, Server.GetRegisteredObject<MapEvent>(mapEventId).InvolvedParties);

            Assert.Equal((true, true), JoinDefenders(mapEventId, joinerId));
        }, JoinDisabledMethods);
    }

    [Fact]
    public void FollowerWhoseHealthCannotBeRecorded_StaysOutside_WhileTheRestOfTheArmyJoins()
    {
        var mapEventId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var (_, leaderId) = CreatePlayerHeroParty(JoinerId);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), JoinerId);
        var failingId = AttachAiFollower(leaderId);
        var otherId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        PartyBase failing = null!;
        Server.Call(() =>
        {
            failing = Server.GetRegisteredObject<MobileParty>(failingId).Party;
            var leader = Server.GetRegisteredObject<MobileParty>(leaderId);
            var other = Server.GetRegisteredObject<MobileParty>(otherId);
            other.ActualClan = leader.ActualClan;
            other.Army = leader.Army;
            other.AttachedTo = leader;
            // The failing one comes first, so the other shows that the join goes on after it.
            Assert.True(leader.AttachedParties.IndexOf(failing.MobileParty) < leader.AttachedParties.IndexOf(other));
        }, JoinDisabledMethods);

        using (new FailingCall(AccessTools.Method(typeof(PracticeBattleHealth), nameof(PracticeBattleHealth.Remember)), failing))
            Assert.True(RequestJoin(Clients.First(), mapEventId, leaderId, BattleSideEnum.Defender));

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                var defenders = instance.GetRegisteredObject<MapEvent>(mapEventId).DefenderSide;
                foreach (var joinedId in new[] { leaderId, otherId })
                {
                    var joined = instance.GetRegisteredObject<MobileParty>(joinedId).Party;
                    Assert.Same(defenders, joined.MapEventSide);
                    Assert.Single(defenders.Parties, party => party.Party == joined);
                }

                var left = instance.GetRegisteredObject<MobileParty>(failingId).Party;
                Assert.Null(left.MapEventSide);
                Assert.DoesNotContain(defenders.Parties, party => party.Party == left);
            });
        }
    }

    // A party's leader comes first in its roster, so only its troops stay wounded.
    private static PartyHealth OnlyLeaderRecovered => Beaten with { HeroHitPoints = Before.HeroHitPoints };

    private FailingCall FailTroopRecovery(string partyId)
    {
        TroopRoster roster = null!;
        Server.Call(() => roster = Server.GetRegisteredObject<MobileParty>(partyId).MemberRoster);
        return new FailingCall(AccessTools.Method(typeof(TroopRoster), nameof(TroopRoster.SetElementWoundedNumber)), roster);
    }

    /// <summary>Makes the method throw when it is called on, or with, the target.</summary>
    private sealed class FailingCall : IDisposable
    {
        private static object? failingTarget;

        private readonly Harmony harmony = new($"failing-call-{Guid.NewGuid()}");

        public FailingCall(MethodInfo method, object target)
        {
            failingTarget = target;
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(FailingCall), nameof(Fail)) { priority = Priority.First });
        }

        public void Dispose() => harmony.UnpatchAll(harmony.Id);

        private static void Fail(object __instance, object[] __args)
        {
            if (__args.Append(__instance).Any(value => ReferenceEquals(value, failingTarget)))
                throw new InvalidOperationException("Test failure while health is recorded or given back.");
        }
    }

    /// <summary>The health of a party's leader and how many of its test troops are wounded.</summary>
    private readonly record struct PartyHealth(int HeroHitPoints, int WoundedTroops);

    // Gives each party's leader and five troops, one of them wounded, the health they have before the battle.
    private string SeedHealth(params string[] partyIds)
    {
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        Server.Call(() =>
        {
            foreach (var partyId in partyIds)
            {
                var party = Server.GetRegisteredObject<MobileParty>(partyId);
                var roster = party.MemberRoster;
                if (roster.FindIndexOfTroop(party.LeaderHero.CharacterObject) < 0)
                    roster.AddToCounts(party.LeaderHero.CharacterObject, 1);
                roster.AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), 5);
            }
        });
        SetHealth(Before, troopId, partyIds);
        return troopId;
    }

    private void Wound(string troopId, params string[] partyIds)
    {
        SetHealth(Beaten, troopId, partyIds);
        AssertHealthEverywhere(Beaten, troopId, partyIds);
    }

    private void SetHealth(PartyHealth health, string troopId, string[] partyIds)
    {
        Server.Call(() =>
        {
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            foreach (var partyId in partyIds)
            {
                var party = Server.GetRegisteredObject<MobileParty>(partyId);
                party.LeaderHero.HitPoints = health.HeroHitPoints;
                party.MemberRoster.SetElementWoundedNumber(party.MemberRoster.FindIndexOfTroop(troop), health.WoundedTroops);
            }
        });
        TestEnvironment.PumpAndFlush();
    }

    private static PartyHealth HealthOn(EnvironmentInstance instance, string partyId, string troopId)
    {
        PartyHealth health = default;
        instance.Call(() =>
        {
            var party = instance.GetRegisteredObject<MobileParty>(partyId);
            var troopIndex = party.MemberRoster.FindIndexOfTroop(instance.GetRegisteredObject<CharacterObject>(troopId));
            health = new PartyHealth(party.LeaderHero.HitPoints, party.MemberRoster.GetElementWoundedNumber(troopIndex));
        });
        return health;
    }

    private void AssertHealthEverywhere(PartyHealth expected, string troopId, params string[] partyIds)
    {
        foreach (var instance in Clients.Prepend(Server))
            foreach (var partyId in partyIds)
                Assert.Equal(expected, HealthOn(instance, partyId, troopId));
    }

    // A side leader's Leave asks the server to end the battle.
    private void LeaveAsLeader(string mapEventId)
    {
        Server.Call(() => Server.SimulateMessage(Clients.First().NetPeer, new NetworkMapEventFinalizeAttempted(mapEventId)), JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();
    }

    // The leave request of a player who joined later.
    private void LeaveBattle(string partyId)
    {
        var request = new NetworkRequestLeaveBattle(GetPartyBaseId(Server, partyId));
        Server.Call(() => Server.SimulateMessage(Clients.First().NetPeer, request), JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();
    }

    // Exactly these parties are still to get their health back.
    private void AssertHealthRecords(params string[] partyIds) => Server.Call(() => Assert.Equal(
        partyIds.Select(partyId => Server.GetRegisteredObject<MobileParty>(partyId).StringId).OrderBy(id => id),
        Server.Resolve<ICoopSessionProvider>().CoopSession.PracticeBattleData.PartyHealth.Keys.OrderBy(id => id)));

    private void AssertBattleEnded(string mapEventId)
        => Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));

    private void ReportHitPoints(EnvironmentInstance client, string partyId, int hitPoints)
    {
        client.Call(() => client.Resolve<IMessageBroker>().Publish(this,
            new HeroHitPointsChangeRequested(client.GetRegisteredObject<MobileParty>(partyId).LeaderHero, hitPoints)));
        TestEnvironment.PumpAndFlush();
    }
}
