using System.Text.Json;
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
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.Players.Messages;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using LiteNetLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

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

        // A side leader's Leave asks the server to end the battle, unlike the leave of a player who joined later.
        Server.Call(() => Server.SimulateMessage(Clients.First().NetPeer, new NetworkMapEventFinalizeAttempted(mapEventId)), JoinDisabledMethods);
        PumpServerAndClients();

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
        PumpServerAndClients();
        // The other player was never connected, so nobody is left online and the battle ends once the grace period is over.
        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            MapEventPatches.SetAllPlayersOfflineSince(mapEvent, DateTime.UtcNow - MapEventConfig.OfflinePlayerGracePeriod - TimeSpan.FromMinutes(1));
            mapEvent.Update();
        }, JoinDisabledMethods);
        PumpServerAndClients();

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
        LeaveBattle(players.InitiatorId);

        AssertBattleEnded(mapEventId);
        AssertHealthEverywhere(Before, troopId, players.InitiatorId, players.ResponderId);
        Server.Call(() => Assert.False(Server.Resolve<IPlayerPartyHostileEncounterService>().CanStartPracticeBattle(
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
        client.Call(() => BattleSpawnGate.BeginBattle(mapEventId));
        try
        {
            ReportHitPoints(client, players.InitiatorId, 40);
            Assert.Equal(40, HealthOn(Server, players.InitiatorId, troopId).HeroHitPoints);

            LeaveBattle(players.InitiatorId);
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

    // A returning player's mission can start before the marks that follow their catch-up. Without one, the health its closing
    // mission reports would count.
    [Fact]
    public void MissionStartOfAPracticeBattle_BringsTheMarkFirst()
    {
        var players = CreateBattlePlayers("Health");
        var client = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, "HealthInitiator");
        SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartOrdinaryBattle(players);
        Server.Call(() =>
        {
            Server.Resolve<IPracticeBattleRegistry>().Mark(Server.GetRegisteredObject<MapEvent>(mapEventId));
            Server.Resolve<BattleMissionStartHandler>().GetOrCreateMissionInitializerSnapshot(
                mapEventId, () => new MissionInitializerRecord("e2e_land_battle"));
        });
        Server.NetworkSentMessages.Clear();

        var disabledMethods = JoinDisabledMethods
            .Append(AccessTools.PropertyGetter(typeof(MBGameManager), nameof(MBGameManager.UnitSpawnPrioritization)))
            .ToList();
        try
        {
            Server.Call(() => Server.SimulateMessage(client.NetPeer, new NetworkBattleStartRequest(
                "practice-attack", (int)BattleStartMode.Mission, mapEventId, players.InitiatorId)), disabledMethods);

            Assert.Equal(new[] { typeof(NetworkPracticeBattleMarked), typeof(NetworkStartAttackMission) },
                Server.NetworkSentMessages.Select(message => message.GetType())
                    .Where(type => type == typeof(NetworkPracticeBattleMarked) || type == typeof(NetworkStartAttackMission)));
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(mapEventId));
        }
    }

    [Fact]
    public void SaveMadeDuringPractice_GivesEveryoneTheirHealthBackAfterTheLoad()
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
            var file = JsonSerializer.Serialize((CoopSession)sessions.CoopSession, options);
            sessions.CoopSession = JsonSerializer.Deserialize<CoopSession>(file, options);
        });
        Wound(troopId, players.InitiatorId, players.ResponderId);

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            Server.Resolve<IMessageBroker>().Publish(this, new SavedPlayerRegistrationsRestored());

            Server.Resolve<IMapEventLoadCleaner>().CleanUpLoadedMapEvents();

            // The mark is back before the load ends the battle, so the end follows the practice rules.
            Assert.True(PracticeBattles.IsPracticeBattle(mapEvent));
            Assert.Empty(Server.Resolve<ICoopSessionProvider>().CoopSession.PracticeBattleData.PartyHealth);
        }, JoinDisabledMethods);
        PumpServerAndClients();

        AssertBattleEnded(mapEventId);
        AssertHealthEverywhere(Before, troopId, players.InitiatorId, players.ResponderId);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HealthRecordThatCannotBeGivenBack_StopsNeitherTheLoadNorTheOthersHealth(bool recordIsEmpty)
    {
        var (brokenId, otherId) = CreateBattlePlayers("Health");
        var troopId = SeedHealth(brokenId, otherId);
        var brokenStringId = "";
        Server.Call(() =>
        {
            foreach (var partyId in new[] { brokenId, otherId })
                Server.Resolve<IPracticeBattleHealth>().Remember(Server.GetRegisteredObject<MobileParty>(partyId).Party);
            brokenStringId = Server.GetRegisteredObject<MobileParty>(brokenId).StringId;
            if (recordIsEmpty)
                Server.Resolve<ICoopSessionProvider>().CoopSession.PracticeBattleData.PartyHealth[brokenStringId] = null!;
        });
        Wound(troopId, brokenId, otherId);

        using (recordIsEmpty ? null : new FailingGiveBack(brokenStringId))
            Server.Call(() => Server.Resolve<IMapEventLoadCleaner>().CleanUpLoadedMapEvents(), JoinDisabledMethods);
        PumpServerAndClients();

        AssertHealthEverywhere(Beaten, troopId, brokenId);
        AssertHealthEverywhere(Before, troopId, otherId);
        Server.Call(() => Assert.Empty(Server.Resolve<ICoopSessionProvider>().CoopSession.PracticeBattleData.PartyHealth));
    }

    /// <summary>Makes giving one party its health back throw.</summary>
    private sealed class FailingGiveBack : IDisposable
    {
        private static string? failingPartyId;

        private readonly Harmony harmony = new($"failing-give-back-{Guid.NewGuid()}");

        public FailingGiveBack(string partyId)
        {
            failingPartyId = partyId;
            harmony.Patch(AccessTools.Method(typeof(PracticeBattleHealth), nameof(PracticeBattleHealth.GiveBack)),
                prefix: new HarmonyMethod(typeof(FailingGiveBack), nameof(Fail)));
        }

        public void Dispose() => harmony.UnpatchAll(harmony.Id);

        private static void Fail(PartyBase party)
        {
            if (party.MobileParty.StringId == failingPartyId) throw new InvalidOperationException("Test failure while health is given back.");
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
        PumpServerAndClients();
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

    // The player's own leave request, which ends the battle when it empties their side.
    private void LeaveBattle(string partyId)
    {
        var request = new NetworkRequestLeaveBattle(GetPartyBaseId(Server, partyId));
        Server.Call(() => Server.SimulateMessage(Clients.First().NetPeer, request), JoinDisabledMethods);
        PumpServerAndClients();
    }

    private void AssertBattleEnded(string mapEventId)
        => Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));

    private void ReportHitPoints(EnvironmentInstance client, string partyId, int hitPoints)
    {
        client.Call(() => client.Resolve<IMessageBroker>().Publish(this,
            new HeroHitPointsChangeRequested(client.GetRegisteredObject<MobileParty>(partyId).LeaderHero, hitPoints)));
        PumpServerAndClients();
    }
}
