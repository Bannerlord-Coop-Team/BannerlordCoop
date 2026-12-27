using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Network.Messages;
using Common.Serialization;
using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.CoopSessionData;
using GameInterface.CoopSessionData.Save.Data;
using GameInterface.Policies;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Messages;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using LiteNetLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;

namespace E2E.Tests.Services.MapEvents;

// Everyone leaves a practice battle with the health it joined with, whichever way it ends for them.
public partial class PlayerPartyPracticeTests
{
    private const string HealthPlayers = "Health";
    private const string HealthInitiator = HealthPlayers + "Initiator";
    private const string HealthResponder = HealthPlayers + "Responder";

    private static readonly PartyHealth Before = new(HeroHitPoints: 80, WoundedTroops: 1);
    private static readonly PartyHealth Beaten = new(HeroHitPoints: 5, WoundedTroops: 4);

    [Theory]
    [InlineData(true, HealthInitiator)]
    [InlineData(true, HealthResponder)]
    [InlineData(false, HealthInitiator)]
    public void LeaderWhoEndsTheBattle_AndTheOpponent_GetTheirHealthBack_OnlyAfterPractice(bool practice, string leader)
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = practice ? StartPracticeBattle(players) : StartOrdinaryBattle(players);
        Wound(troopId, players.InitiatorId, players.ResponderId);

        LeaveAsLeader(mapEventId, player: leader);

        AssertBattleEnded(mapEventId);
        AssertHealthEverywhere(practice ? Before : Beaten, troopId, players.InitiatorId, players.ResponderId);
    }

    [Fact]
    public void PlayerWhoLosesTheConnectionDuringPractice_GetsTheirHealthBack()
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var client = Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, HealthInitiator);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartPracticeBattle(players);
        Wound(troopId, players.InitiatorId, players.ResponderId);

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(client.NetPeer, default(DisconnectInfo))),
            JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();
        // The other player was never connected, so nobody is left online and the battle ends once the grace period is over.
        UpdateAfterTheGracePeriod(mapEventId);

        AssertBattleEnded(mapEventId);
        AssertHealthEverywhere(Before, troopId, players.InitiatorId, players.ResponderId);
    }

    [Fact]
    public void AbandonedPracticeBattleThatCannotBeEnded_GoesOnUnchanged_AndEndsOnTheNextUpdate()
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartPracticeBattle(players);
        Wound(troopId, players.InitiatorId, players.ResponderId);
        MapEvent mapEvent = null!;
        Server.Call(() => mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId));

        using (ThrowingMethodsScope.OnlyFor(mapEvent, AccessTools.Method(typeof(MapEvent), nameof(MapEvent.FinalizeEventAux))))
            UpdateAfterTheGracePeriod(mapEventId);

        AssertOnSide(mapEventId, BattleSideEnum.Attacker, players.InitiatorId);
        AssertOnSide(mapEventId, BattleSideEnum.Defender, players.ResponderId);
        AssertHealthEverywhere(Beaten, troopId, players.InitiatorId, players.ResponderId);
        AssertHealthRecords(players.InitiatorId, players.ResponderId);

        UpdateAfterTheGracePeriod(mapEventId);

        AssertBattleEnded(mapEventId);
        AssertHealthEverywhere(Before, troopId, players.InitiatorId, players.ResponderId);
    }

    [Fact]
    public void PlayerWhoJoinedLater_LeavesWithTheirHealthBack_WhileTheOthersFightOn()
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var joinerId = CreateConnectedJoiner();
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId, joinerId);
        var mapEventId = StartPracticeBattle(players);
        var client = Clients.First();
        Assert.True(RequestJoin(client, mapEventId, joinerId, BattleSideEnum.Defender));
        // The load tests record the health themselves, so this shows that a real record fits its battle as well.
        Server.Call(() => Assert.All(new[] { players.InitiatorId, players.ResponderId, joinerId }, partyId =>
            Assert.True(Server.Resolve<IPracticeBattleHealth>().HasRecordFrom(
                Server.GetRegisteredObject<MobileParty>(partyId).Party, Server.GetRegisteredObject<MapEvent>(mapEventId)))));
        EnterMission(client, mapEventId);
        Wound(troopId, players.InitiatorId, players.ResponderId, joinerId);

        LeaveBattle(joinerId);
        // The joiner's battle scene can still be open, and reports the health there as it closes.
        ReportHitPoints(client, joinerId, Beaten.HeroHitPoints);

        AssertHealthEverywhere(Before, troopId, joinerId);
        AssertHealthEverywhere(Beaten, troopId, players.InitiatorId, players.ResponderId);
        Server.Call(() =>
        {
            Assert.Null(Server.GetRegisteredObject<MobileParty>(joinerId).MapEvent);
            Assert.Same(Server.GetRegisteredObject<MapEvent>(mapEventId), Server.GetRegisteredObject<MobileParty>(players.ResponderId).MapEvent);
        });

        // Each record goes with its party, so a later load gives nobody old health back.
        AssertHealthRecords(players.InitiatorId, players.ResponderId);
        LeaveAsLeader(mapEventId, Clients.Last());
        AssertHealthRecords();
    }

    [Fact]
    public void PlayerWhoComesBack_FightsOnWithTheHealthOfTheFight_AfterARetreat_ButWithTheirOwnAfterLeavingForGood()
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var joinerId = CreateConnectedJoiner();
        var troopId = SeedHealth(joinerId);
        var mapEventId = StartPracticeBattle(players);
        var client = Clients.First();
        Assert.True(RequestJoin(client, mapEventId, joinerId, BattleSideEnum.Defender));
        var fresh = EnterTheFight(mapEventId, JoinerId);
        var firstStay = FindMapEventParty(joinerId);

        KeepHealthOfTheFight(mapEventId, firstStay);
        Assert.Equal(fresh.Select(_ => (float?)HealthOfTheFight), EnterTheFight(mapEventId, JoinerId));

        KeepHealthOfTheFight(mapEventId, firstStay);
        Wound(troopId, joinerId);
        LeaveBattle(joinerId);
        // The mission's host can still answer for the player who left.
        KeepHealthOfTheFight(mapEventId, firstStay);
        Assert.True(RequestJoin(client, mapEventId, joinerId, BattleSideEnum.Defender));

        Assert.Equal(fresh, EnterTheFight(mapEventId, JoinerId));
    }

    [Fact]
    public void PlayerWhoLeavesAnOrdinaryBattleAndJoinsAgain_StillFightsWithTheHealthOfTheFight()
    {
        var players = CreateBattlePlayers("Ordinary");
        var joinerId = CreateConnectedJoinerAtWarWith(players.ResponderId);
        SeedHealth(joinerId);
        var mapEventId = StartOrdinaryBattle(players);
        var client = Clients.First();
        Assert.True(RequestJoin(client, mapEventId, joinerId, BattleSideEnum.Attacker));
        EnterTheFight(mapEventId, JoinerId);
        var firstStay = FindMapEventParty(joinerId);

        KeepHealthOfTheFight(mapEventId, firstStay);
        LeaveBattle(joinerId);
        Assert.True(RequestJoin(client, mapEventId, joinerId, BattleSideEnum.Attacker));

        Assert.NotSame(firstStay, FindMapEventParty(joinerId));
        Assert.All(EnterTheFight(mapEventId, JoinerId), health => Assert.Equal(HealthOfTheFight, health));
    }

    // A war between the two sides changes nothing for those already fighting: it stays practice to its end.
    [Fact]
    public void WarStartingDuringPractice_LetsItFinishAsPractice_ButNoNewOneStarts()
    {
        var players = CreateBattlePlayers(HealthPlayers);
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
        Server.Call(() => Assert.Equal(PracticeBattleRefusal.AtWar, Server.Resolve<IPracticeBattleRules>().GetStartRefusal(
            Server.GetRegisteredObject<MobileParty>(players.InitiatorId).Party, Server.GetRegisteredObject<MobileParty>(players.ResponderId).Party)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HealthReportedByTheClosingPracticeMission_AfterTheBattleEnded_IsDropped(bool isInTheNextOne)
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartPracticeBattle(players);
        var client = Clients.First();
        EnterMission(client, mapEventId);
        ReportHitPoints(client, players.InitiatorId, 40);
        Assert.Equal(40, HealthOn(Server, players.InitiatorId, troopId).HeroHitPoints);

        LeaveAsLeader(mapEventId);
        if (isInTheNextOne) StartPracticeBattle(players);
        ReportHitPoints(client, players.InitiatorId, 5);
        AssertHealthEverywhere(Before, troopId, players.InitiatorId);

        // Once that mission is closed, the player's other health changes count again.
        LeaveMission(client, mapEventId);
        ReportHitPoints(client, players.InitiatorId, 60);
        Assert.Equal(60, HealthOn(Server, players.InitiatorId, troopId).HeroHitPoints);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveMadeDuringPractice_GivesEveryoneTheirHealthBackAfterTheLoad(bool oneCountIsDamaged)
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        // A loaded battle has no practice mark, so an ordinary battle whose parties were recorded stands in for it.
        var mapEventId = StartOrdinaryBattle(players);

        Server.Call(() =>
        {
            RememberHealth(mapEventId, players.InitiatorId, players.ResponderId);

            var initiatorStringId = Server.GetRegisteredObject<MobileParty>(players.InitiatorId).StringId;
            var troopStringId = Server.GetRegisteredObject<CharacterObject>(troopId).StringId;
            SaveAndReloadSession(file =>
            {
                if (oneCountIsDamaged)
                    file["PracticeBattleData"]!["PartyHealth"]![initiatorStringId]!["WoundedTroops"]![troopStringId] = -1;
            });
        });
        Wound(troopId, players.InitiatorId, players.ResponderId);

        LoadSave(mapEventId);

        AssertEndedByTheLoad(mapEventId, players.InitiatorId, players.ResponderId);
        AssertHealthOnServer(oneCountIsDamaged ? Before with { WoundedTroops = Beaten.WoundedTroops } : Before, troopId, players.InitiatorId);
        AssertHealthOnServer(Before, troopId, players.ResponderId);
    }

    [Fact]
    public void LoadedPracticeBattleThatCannotBeFinalized_StillEndsForEveryone()
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartOrdinaryBattle(players);
        MapEvent mapEvent = null!;
        Server.Call(() =>
        {
            mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            RememberHealth(mapEventId, players.InitiatorId, players.ResponderId);
        });
        Wound(troopId, players.InitiatorId, players.ResponderId);

        using (ThrowingMethodsScope.OnlyFor(mapEvent, AccessTools.Method(typeof(MapEvent), nameof(MapEvent.FinalizeEventAux))))
            LoadSave(mapEventId);

        AssertEndedByTheLoad(mapEventId, players.InitiatorId, players.ResponderId);
        AssertHealthOnServer(Before, troopId, players.InitiatorId, players.ResponderId);
    }

    public enum RecordMismatch
    {
        AnotherBattle,
        BeforeTheBattle,
        AfterTheSave,
    }

    // When only one of the two files of a save was written, a load can find records from another moment: of another battle, of
    // an earlier battle with the same id, or of a party that left this battle and joined it again after the campaign was saved.
    // Then only the parties whose record fits the campaign are healed, and without one that fits, the load treats the battle like any
    // other.
    [Theory]
    [InlineData(false, RecordMismatch.AnotherBattle)]
    [InlineData(false, RecordMismatch.BeforeTheBattle)]
    [InlineData(false, RecordMismatch.AfterTheSave)]
    [InlineData(true, RecordMismatch.AnotherBattle)]
    [InlineData(true, RecordMismatch.BeforeTheBattle)]
    [InlineData(true, RecordMismatch.AfterTheSave)]
    public void SessionFileFromAnotherMoment_HealsOnlyThePartiesWhoseRecordFits(bool doesTheInitiatorsRecordFit, RecordMismatch mismatch)
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartOrdinaryBattle(players);
        Server.Call(() =>
        {
            // A record that fits is made at any time during the battle, not only at its start.
            var battleStart = CampaignTime.Now - CampaignTime.Hours(1f);
            Server.GetRegisteredObject<MapEvent>(mapEventId)._mapEventStartTime = battleStart;
            RememberHealth(mapEventId, players.InitiatorId, players.ResponderId);
            var initiatorStringId = Server.GetRegisteredObject<MobileParty>(players.InitiatorId).StringId;
            SaveAndReloadSession(file =>
            {
                foreach (var (partyId, record) in file["PracticeBattleData"]!["PartyHealth"]!.AsObject())
                {
                    if (doesTheInitiatorsRecordFit && partyId == initiatorStringId) continue;
                    if (mismatch == RecordMismatch.AnotherBattle)
                        record!["BattleId"] = "AnotherBattle";
                    else if (mismatch == RecordMismatch.BeforeTheBattle)
                        record!["RecordedAtTicks"] = battleStart.NumTicks - 1;
                    else
                        record!["RecordedAtTicks"] = CampaignTime.Now.NumTicks + CampaignTime.Hours(1f).NumTicks;
                }
            });
        });
        Wound(troopId, players.InitiatorId, players.ResponderId);

        LoadSave(mapEventId, isPractice: doesTheInitiatorsRecordFit);

        AssertHealthOnServer(doesTheInitiatorsRecordFit ? Before : Beaten, troopId, players.InitiatorId);
        AssertHealthOnServer(Beaten, troopId, players.ResponderId);
        AssertHealthRecords();
    }

    // As above, but the record is from a battle that is in the campaign, and the party only joined it after the campaign was saved.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HealthRecordOfAPartyOutsideTheLoadedBattle_IsDropped(bool isLoadedBattlePractice)
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var outsiderId = CreateConnectedJoiner();
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId, outsiderId);
        var mapEventId = StartOrdinaryBattle(players);
        Server.Call(() =>
        {
            RememberHealth(mapEventId, outsiderId);
            if (isLoadedBattlePractice) RememberHealth(mapEventId, players.InitiatorId, players.ResponderId);
        });
        Wound(troopId, players.InitiatorId, players.ResponderId, outsiderId);

        LoadSave(mapEventId, isPractice: isLoadedBattlePractice);

        AssertHealthOnServer(Beaten, troopId, outsiderId);
        AssertHealthOnServer(isLoadedBattlePractice ? Before : Beaten, troopId, players.InitiatorId, players.ResponderId);
        AssertHealthRecords();
    }

    public enum LoadDamage
    {
        None,
        OnePartyLostItsLink,
        EveryPartyLostItsLink,
        BattleLostOneParty,
    }

    // The load repairs such a battle itself, so the records and the practice mark must be there before that.
    // An unlisted battle that no party links to isn't in the save at all.
    [Theory]
    [InlineData(LoadDamage.OnePartyLostItsLink, true)]
    [InlineData(LoadDamage.EveryPartyLostItsLink, true)]
    [InlineData(LoadDamage.BattleLostOneParty, true)]
    [InlineData(LoadDamage.None, false)]
    [InlineData(LoadDamage.OnePartyLostItsLink, false)]
    [InlineData(LoadDamage.BattleLostOneParty, false)]
    public void DamagedPracticeBattleInASave_StillGivesEveryoneTheirHealthBack(LoadDamage damage, bool isListedByTheManager)
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartOrdinaryBattle(players);
        Server.Call(() => RememberHealth(mapEventId, players.InitiatorId, players.ResponderId));
        Wound(troopId, players.InitiatorId, players.ResponderId);

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            var initiator = Server.GetRegisteredObject<MobileParty>(players.InitiatorId).Party;
            var responder = Server.GetRegisteredObject<MobileParty>(players.ResponderId).Party;
            if (damage == LoadDamage.BattleLostOneParty)
                Assert.Equal(1, responder.MapEventSide._battleParties.RemoveAll(entry => entry.Party == responder));
            if (damage is LoadDamage.OnePartyLostItsLink or LoadDamage.EveryPartyLostItsLink) responder._mapEventSide = null;
            if (damage == LoadDamage.EveryPartyLostItsLink) initiator._mapEventSide = null;
            if (!isListedByTheManager) Assert.True(Campaign.Current.MapEventManager._mapEvents.Remove(mapEvent));
        });

        LoadSave(mapEventId);

        AssertEndedByTheLoad(mapEventId, players.InitiatorId, players.ResponderId);
        AssertHealthOnServer(Before, troopId, players.InitiatorId, players.ResponderId);
    }

    // What the server does with a loaded campaign until it runs, in that order. The campaign's first two ticks update the battles even
    // while time stands still, and only then come the saved players and the cleanup. Until the server runs, the policy lets every
    // original through and the clients hear nothing.
    private void LoadSave(string mapEventId, bool isPractice = true)
    {
        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            var playerManager = Server.Resolve<IPlayerManager>();
            var savedPlayers = playerManager.Players.ToArray();
            foreach (var player in savedPlayers) Assert.True(playerManager.RemovePlayer(player));

            var policy = (TestPolicy)Server.Resolve<ISyncPolicy>();
            var mainParty = Campaign.Current.MainParty;
            Campaign.Current.MainParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            policy.AllowOriginals = true;
            try
            {
                for (var tick = 0; tick < 2; tick++) Campaign.Current.MapEventManager.Tick();
                // The game ends a battle whose sides aren't at war.
                Assert.Equal(!isPractice, mapEvent.IsFinalized);

                foreach (var player in savedPlayers) Assert.True(playerManager.AddPlayer(player));
                Server.Resolve<IMessageBroker>().Publish(this, new SavedPlayerRegistrationsRestored());
                Server.Resolve<IMapEventLoadCleaner>().CleanUpLoadedMapEvents();
                // The mark is back before the load ends the battle, so the end follows the practice rules.
                Assert.Equal(isPractice, PracticeBattles.IsPractice(mapEvent));
            }
            finally
            {
                policy.AllowOriginals = false;
                Campaign.Current.MainParty = mainParty;
            }
        }, JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();
    }

    // The players are still offline, so their parties wait off the map.
    private void AssertEndedByTheLoad(string mapEventId, params string[] partyIds)
    {
        AssertBattleEnded(mapEventId);
        AssertHealthRecords();
        Server.Call(() => Assert.All(partyIds.Select(partyId => Server.GetRegisteredObject<MobileParty>(partyId)), party =>
        {
            Assert.Null(party.MapEvent);
            Assert.False(party.IsActive);
        }));
    }

    [Fact]
    public void LoadedPracticeBattle_IsAlsoKnownByAPartyItNoLongerLists()
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartOrdinaryBattle(players);
        Server.Call(() => RememberHealth(mapEventId, players.ResponderId));
        Wound(troopId, players.InitiatorId, players.ResponderId);
        Server.Call(() =>
        {
            var responder = Server.GetRegisteredObject<MobileParty>(players.ResponderId).Party;
            Assert.Equal(1, responder.MapEventSide._battleParties.RemoveAll(entry => entry.Party == responder));
        });

        LoadSave(mapEventId);

        AssertEndedByTheLoad(mapEventId, players.InitiatorId, players.ResponderId);
        AssertHealthOnServer(Beaten, troopId, players.InitiatorId);
        AssertHealthOnServer(Before, troopId, players.ResponderId);
    }

    // The game ends such a battle before the cleanup drops the records that don't fit.
    [Fact]
    public void OrdinaryBattleThatFailsWhileALoadEndsIt_LeavesTheWoundsOfAPartyWithAnotherBattlesRecord()
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var troopId = SeedHealth(players.InitiatorId, players.ResponderId);
        var mapEventId = StartOrdinaryBattle(players);
        MapEvent mapEvent = null!;
        Server.Call(() =>
        {
            mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            Server.Resolve<IPracticeBattleHealth>().Remember(
                Server.GetRegisteredObject<MobileParty>(players.InitiatorId).Party, ObjectHelper.SkipConstructor<MapEvent>());
        });
        Wound(troopId, players.InitiatorId, players.ResponderId);

        using (ThrowingMethodsScope.OnlyFor(mapEvent, AccessTools.Method(typeof(MapEvent), nameof(MapEvent.DoVisualAdjustmentsOfParties))))
            LoadSave(mapEventId, isPractice: false);

        AssertEndedByTheLoad(mapEventId, players.InitiatorId, players.ResponderId);
        AssertHealthOnServer(Beaten, troopId, players.InitiatorId, players.ResponderId);
    }

    // Records the parties' health as at the start of this battle. Call inside Server.Call.
    private void RememberHealth(string mapEventId, params string[] partyIds)
    {
        var battle = Server.GetRegisteredObject<MapEvent>(mapEventId);
        foreach (var partyId in partyIds)
            Server.Resolve<IPracticeBattleHealth>().Remember(Server.GetRegisteredObject<MobileParty>(partyId).Party, battle);
    }

    // Writes the session file and reads it back, as a save and a load do, after a change to the file. Call inside Server.Call.
    private void SaveAndReloadSession(Action<JsonNode> changeFile)
    {
        var sessions = Server.Resolve<ICoopSessionProvider>();
        var options = new JsonFileIO().JsonOptions;
        var file = JsonNode.Parse(JsonSerializer.Serialize((CoopSession)sessions.CoopSession, options))!;
        changeFile(file);
        sessions.CoopSession = file.Deserialize<CoopSession>(options)!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HealthGivenBackBeforeTheServerRuns_AlsoLowersTheWoundedTotal(bool failsAfterTheFirstTroop)
    {
        var (partyId, _) = CreateBattlePlayers(HealthPlayers);
        var firstTroopId = SeedHealth(partyId);
        var secondTroopId = SeedHealth(partyId);
        Server.Call(() => Server.Resolve<IPracticeBattleHealth>().Remember(
            Server.GetRegisteredObject<MobileParty>(partyId).Party, ObjectHelper.SkipConstructor<MapEvent>()));
        Wound(firstTroopId, partyId);
        Wound(secondTroopId, partyId);

        Server.Call(() =>
        {
            var roster = Server.GetRegisteredObject<MobileParty>(partyId).MemberRoster;
            Assert.Equal(2 * Beaten.WoundedTroops, roster.TotalWoundedRegulars);

            // A load is repaired before the server runs, and until then the policy lets every original through.
            var policy = (TestPolicy)Server.Resolve<ISyncPolicy>();
            using var failure = failsAfterTheFirstTroop
                ? ThrowingMethodsScope.After(AccessTools.Method(typeof(TroopRoster), nameof(TroopRoster.SetElementWoundedNumber)))
                : null;
            policy.AllowOriginals = true;
            try
            {
                Server.Resolve<IPracticeBattleHealth>().GiveBack(Server.GetRegisteredObject<MobileParty>(partyId).Party);
            }
            finally
            {
                policy.AllowOriginals = false;
            }

            var secondTroopsWounded = failsAfterTheFirstTroop ? Beaten.WoundedTroops : Before.WoundedTroops;
            Assert.Equal(Before.WoundedTroops + secondTroopsWounded, roster.TotalWoundedRegulars);
        });
    }

    [Fact]
    public void HealthRecordThatCannotBeGivenBack_StopsNeitherTheLoadNorTheOthersHealth()
    {
        var players = CreateBattlePlayers(HealthPlayers);
        var (brokenId, otherId) = players;
        var troopId = SeedHealth(brokenId, otherId);
        var mapEventId = StartOrdinaryBattle(players);
        Server.Call(() => RememberHealth(mapEventId, brokenId, otherId));
        Wound(troopId, brokenId, otherId);

        using (FailTroopRecovery(brokenId))
            LoadSave(mapEventId);

        AssertEndedByTheLoad(mapEventId, brokenId, otherId);
        AssertHealthOnServer(OnlyLeaderRecovered, troopId, brokenId);
        AssertHealthOnServer(Before, troopId, otherId);
    }

    [Fact]
    public void HealthThatCannotBeGivenBack_KeepsNobodyInAnEndingPracticeBattle()
    {
        var players = CreateBattlePlayers(HealthPlayers);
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
        var players = CreateBattlePlayers(HealthPlayers);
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
        var joinerId = CreateConnectedJoiner();
        PartyBase joiner = null!;
        Server.Call(() => joiner = Server.GetRegisteredObject<MobileParty>(joinerId).Party);

        using (FailHealthRecord(joiner))
            Assert.False(RequestJoin(Clients.First(), mapEventId, joinerId, BattleSideEnum.Defender));

        AssertJoinReservationReleased();
        AssertOutsideBattle(mapEventId, joinerId);

        Assert.True(RequestJoin(Clients.First(), mapEventId, joinerId, BattleSideEnum.Defender));
        AssertOnSide(mapEventId, BattleSideEnum.Defender, joinerId);
    }

    [Fact]
    public void FollowerWhoseHealthCannotBeRecorded_StaysOutside_WhileTheRestOfTheArmyJoins()
    {
        var mapEventId = StartPracticeBattle(CreateBattlePlayers("Practice"));
        var leaderId = CreateConnectedJoiner();
        var failingId = AttachAiFollower(leaderId);
        var otherId = AttachAiFollower(leaderId);
        PartyBase failing = null!;
        Server.Call(() =>
        {
            failing = Server.GetRegisteredObject<MobileParty>(failingId).Party;
            var leader = Server.GetRegisteredObject<MobileParty>(leaderId);
            var other = Server.GetRegisteredObject<MobileParty>(otherId);
            // The failing one comes first, so the other shows that the join goes on after it.
            Assert.True(leader.AttachedParties.IndexOf(failing.MobileParty) < leader.AttachedParties.IndexOf(other));
        });

        using (FailHealthRecord(failing))
            Assert.True(RequestJoin(Clients.First(), mapEventId, leaderId, BattleSideEnum.Defender));

        AssertOnSide(mapEventId, BattleSideEnum.Defender, leaderId, otherId);
        AssertOutsideBattle(mapEventId, failingId);
    }

    // A party's leader comes first in its roster, so only its troops stay wounded.
    private static PartyHealth OnlyLeaderRecovered => Beaten with { HeroHitPoints = Before.HeroHitPoints };

    private static ThrowingMethodsScope FailHealthRecord(PartyBase party)
        => ThrowingMethodsScope.OnlyFor(party, AccessTools.Method(typeof(PracticeBattleHealth), nameof(PracticeBattleHealth.Remember)));

    private ThrowingMethodsScope FailTroopRecovery(string partyId)
    {
        TroopRoster roster = null!;
        Server.Call(() => roster = Server.GetRegisteredObject<MobileParty>(partyId).MemberRoster);
        return ThrowingMethodsScope.OnlyFor(roster, AccessTools.Method(typeof(TroopRoster), nameof(TroopRoster.SetElementWoundedNumber)));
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
        AssertHealthOnServer(expected, troopId, partyIds);
        foreach (var client in Clients)
            foreach (var partyId in partyIds)
                Assert.Equal(expected, HealthOn(client, partyId, troopId));
    }

    private void AssertHealthOnServer(PartyHealth expected, string troopId, params string[] partyIds)
    {
        foreach (var partyId in partyIds)
            Assert.Equal(expected, HealthOn(Server, partyId, troopId));
    }

    // A leader's Leave asks the server to end the battle. It is the initiator of the health players, on the first client, unless
    // others are given.
    private void LeaveAsLeader(string mapEventId, EnvironmentInstance? client = null, string player = HealthInitiator)
    {
        client ??= Clients.First();
        TestEnvironment.ConnectRegisteredPlayer(client, player);
        Server.Call(() => Server.SimulateMessage(client.NetPeer, new NetworkMapEventFinalizeAttempted(mapEventId)), JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();
    }

    // The leave request of a player who joined later.
    private void LeaveBattle(string partyId)
    {
        var request = new NetworkRequestLeaveBattle(GetPartyBaseId(Server, partyId));
        Server.Call(() => Server.SimulateMessage(Clients.First().NetPeer, request), JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();
    }

    private const float HealthOfTheFight = 37f;

    // As when the party's player retreats or drops out: the server keeps what every troop has left in the mission.
    private void KeepHealthOfTheFight(string mapEventId, MapEventParty party) => Server.Call(() =>
    {
        var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
        Assert.True(Server.ObjectManager.TryGetId(party, out var partyId));
        Assert.True(Server.Resolve<IBattleTroopLedger>().TryGetReserve(mapEventId, partyId, out var troops, out _));
        Server.Resolve<IBattleTroopReserveBuilder>().RecordHealth(mapEvent, party,
            troops.ToDictionary(troop => troop.Seed, _ => HealthOfTheFight), troops.Count);
    });

    // The health each of the player's troops enters the mission with, for the first time or again; null is the one it has on the map.
    private float?[] EnterTheFight(string mapEventId, string controllerId)
    {
        float?[] health = Array.Empty<float?>();
        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            var reserves = Server.Resolve<IBattleTroopReserveBuilder>();
            reserves.ForgetController(mapEvent, controllerId);
            health = reserves.GetOwnedReserves(mapEvent, controllerId, isHost: false)
                .SelectMany(side => side.Parties).Single().Entries.Select(troop => troop.Health).ToArray();
        });
        Assert.NotEmpty(health);
        return health;
    }

    private MapEventParty FindMapEventParty(string partyId)
    {
        MapEventParty? found = null;
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(partyId).Party;
            found = party.MapEventSide.Parties.Single(mapEventParty => mapEventParty.Party == party);
        });
        return found!;
    }

    // Exactly these parties are still to get their health back.
    private void AssertHealthRecords(params string[] partyIds) => Server.Call(() => Assert.Equal(
        partyIds.Select(partyId => Server.GetRegisteredObject<MobileParty>(partyId).StringId).OrderBy(id => id),
        Server.Resolve<ICoopSessionProvider>().CoopSession.PracticeBattleData.PartyHealth.Keys.OrderBy(id => id)));

    // As if every player in the battle had been offline for longer than it waits for them.
    private void UpdateAfterTheGracePeriod(string mapEventId)
    {
        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            MapEventPatches.SetAllPlayersOfflineSince(mapEvent, DateTime.UtcNow - MapEventConfig.OfflinePlayerGracePeriod - TimeSpan.FromMinutes(1));
            mapEvent.Update();
        }, JoinDisabledMethods);
        TestEnvironment.PumpAndFlush();
    }

    private void AssertBattleEnded(string mapEventId)
        => Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));

    private void ReportHitPoints(EnvironmentInstance client, string partyId, int hitPoints)
    {
        client.Call(() => client.Resolve<IMessageBroker>().Publish(this,
            new HeroHitPointsChangeRequested(client.GetRegisteredObject<MobileParty>(partyId).LeaderHero, hitPoints)));
        TestEnvironment.PumpAndFlush();
    }
}
