using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Tests.Utils;
using GameInterface.Policies;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.Players;
using GameInterface.Services.TroopRosters.Data;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>
/// Section 9 (Battle Results) distribution rules: the authoritative final result is attributed to the correct
/// participating party (BR-081) and reaches every participating player (BR-082). The result is packed keyed by the
/// stable <see cref="MapEventParty"/> coop id (<see cref="MapEventResultsInterface"/>), sent to each participant
/// with that receiver's authoritative party id, and each client's <c>MapEventResultsHandler</c> stages ONLY its own
/// party's loot onto its <see cref="PlayerEncounter"/> — so loot never cross-attributes between two winners on the
/// same side. Actual loot <em>content</em> production needs the live <c>BattleRewardModel</c> (GameModels), so
/// these tests feed the per-party loot payload directly to exercise the keying/attribution/delivery path headless.
/// </summary>
public class BattleResultDistributionTests : MapEventTestBase
{
    public BattleResultDistributionTests(ITestOutputHelper output) : base(output) { }

    /// <summary>
    /// BR-081 (unit-level): the loot package round-trips keyed by the stable <see cref="MapEventParty"/> coop id.
    /// Two winning parties each carry distinct looted members and prisoners; after Pack -> wire -> Unpack each
    /// party gets back exactly its own troops and never the other party's — proving the keying does not
    /// cross-attribute.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-081")]
    public void PackUnpackPlayerLootData_RoundTripsEachPartysLoot_KeyedByStablePartyId_NoCrossAttribution()
    {
        // Two independent participating parties and two distinct troop characters, registered on every instance.
        var partyAId = TestEnvironment.CreateRegisteredObject<MapEventParty>();
        var partyBId = TestEnvironment.CreateRegisteredObject<MapEventParty>();
        var troopAId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var troopBId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEventParty>(partyAId, out var partyA));
            Assert.True(Server.ObjectManager.TryGetObject<MapEventParty>(partyBId, out var partyB));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(troopAId, out var troopA));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(troopBId, out var troopB));

            var results = Server.Resolve<IMapEventResultsInterface>();

            var lootedMembers = new Dictionary<MapEventParty, TroopRoster>();
            var lootedPrisoners = new Dictionary<MapEventParty, TroopRoster>();
            using (new AllowedThread())
            {
                // Party A: 2 of troop A as freed members, 1 of troop B as prisoners.
                lootedMembers[partyA] = BuildRoster(troopA, 2);
                lootedPrisoners[partyA] = BuildRoster(troopB, 1);

                // Party B: 3 of troop B as freed members, 1 of troop A as prisoners.
                lootedMembers[partyB] = BuildRoster(troopB, 3);
                lootedPrisoners[partyB] = BuildRoster(troopA, 1);
            }

            var original = new PlayerLootData(
                new Dictionary<MapEventParty, ItemRoster>(),
                lootedMembers,
                lootedPrisoners);

            // Pack to the wire form (keyed by coop id) and unpack it back.
            NetworkPlayerLootData packed = results.PackPlayerLootData(original);
            PlayerLootData unpacked = results.UnpackPlayerLootData(packed);

            // Each party's members came back attributed to itself — and not to the other party.
            AssertRosterHolds(unpacked.LootedMembers, partyA, troopA, 2, notContaining: troopB);
            AssertRosterHolds(unpacked.LootedMembers, partyB, troopB, 3, notContaining: troopA);

            // Prisoners likewise stay on the party that captured them.
            AssertRosterHolds(unpacked.LootedPrisoners, partyA, troopB, 1, notContaining: troopA);
            AssertRosterHolds(unpacked.LootedPrisoners, partyB, troopA, 1, notContaining: troopB);
        }, MapEventDisabledMethods);
    }

    // Naval loot: each winning party's looted ships cross the wire by ship id and come back to that party only.
    [Fact]
    public void PackUnpackPlayerLootData_RoundTripsEachPartysLootedShipsOverTheWire()
    {
        var partyAId = TestEnvironment.CreateRegisteredObject<MapEventParty>();
        var partyBId = TestEnvironment.CreateRegisteredObject<MapEventParty>();
        var shipA1Id = TestEnvironment.CreateRegisteredObject<Ship>();
        var shipA2Id = TestEnvironment.CreateRegisteredObject<Ship>();
        var shipBId = TestEnvironment.CreateRegisteredObject<Ship>();

        NetworkPlayerLootData packed = default;
        Server.Call(() =>
        {
            var lootedShips = new Dictionary<MapEventParty, List<Ship>>
            {
                [Server.GetRegisteredObject<MapEventParty>(partyAId)] = new() { Server.GetRegisteredObject<Ship>(shipA1Id), Server.GetRegisteredObject<Ship>(shipA2Id) },
                [Server.GetRegisteredObject<MapEventParty>(partyBId)] = new() { Server.GetRegisteredObject<Ship>(shipBId) },
            };
            var original = new PlayerLootData(new(), new(), new(), lootedShips);
            packed = Server.EnsureSerializable(Server.Resolve<IMapEventResultsInterface>().PackPlayerLootData(original));
        }, MapEventDisabledMethods);

        var client = Clients.First();
        client.Call(() =>
        {
            var unpacked = client.Resolve<IMapEventResultsInterface>().UnpackPlayerLootData(packed);

            Assert.Equal(
                new[] { client.GetRegisteredObject<Ship>(shipA1Id), client.GetRegisteredObject<Ship>(shipA2Id) },
                unpacked.LootedShips[client.GetRegisteredObject<MapEventParty>(partyAId)]);
            Assert.Equal(
                new[] { client.GetRegisteredObject<Ship>(shipBId) },
                unpacked.LootedShips[client.GetRegisteredObject<MapEventParty>(partyBId)]);
        }, MapEventDisabledMethods);
    }

    // A client stages only its own party's ships onto its encounter, skipping a ship it doesn't know.
    [Fact]
    public void UnpackPlayerLootDataForParty_ReturnsOnlyThatPartysKnownShips()
    {
        var shipAId = TestEnvironment.CreateRegisteredObject<Ship>();
        var shipBId = TestEnvironment.CreateRegisteredObject<Ship>();
        var packed = Server.EnsureSerializable(new NetworkPlayerLootData(new(), new(), new(), new()
        {
            ["MapEventParty_A"] = new LootedShipsData(new[] { shipAId, "Ship_Unknown" }),
            ["MapEventParty_B"] = new LootedShipsData(new[] { shipBId }),
        }));

        var client = Clients.First();
        client.Call(() =>
        {
            client.Resolve<IMapEventResultsInterface>().UnpackPlayerLootDataForParty(
                packed, "MapEventParty_A", out _, out _, out _, out var lootedShips);

            Assert.Equal(new[] { client.GetRegisteredObject<Ship>(shipAId) }, lootedShips);
        }, MapEventDisabledMethods);
    }

    // An empty ship list arrives as null after protobuf, and a party with no ship entry gets none.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnpackPlayerLootDataForParty_NoShips_ReturnsAnEmptyList(bool hasEmptyEntry)
    {
        var lootedShips = hasEmptyEntry
            ? new Dictionary<string, LootedShipsData> { ["MapEventParty_A"] = new LootedShipsData(Array.Empty<string>()) }
            : null;
        var packed = Server.EnsureSerializable(new NetworkPlayerLootData(new(), new(), new(), lootedShips));

        var client = Clients.First();
        client.Call(() =>
        {
            client.Resolve<IMapEventResultsInterface>().UnpackPlayerLootDataForParty(
                packed, "MapEventParty_A", out _, out _, out _, out var unpackedShips);

            Assert.NotNull(unpackedShips);
            Assert.Empty(unpackedShips);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void SerializedEmptyLoot_PlayerDefeatEndsEncounterWithoutUnpackError()
    {
        var ctx = CreateServerMapEvent();
        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), ctx.AttackerPartyId);

        var client = Clients.First();
        SetMainPartyInBattle(client, ctx.AttackerPartyId);
        SetMockPlayerEncounter(client, mapEventId: ctx.MapEventId);

        string playerMapEventPartyId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
            playerMapEventPartyId = ResolveMapEventPartyId(mapEvent.AttackerSide, ctx.AttackerPartyId);
        }, MapEventDisabledMethods);

        var wireMessage = Server.EnsureSerializable(new NetworkCommitMapEventResults(
            ctx.MapEventId,
            BattleSideEnum.Defender,
            BattleSideEnum.Attacker,
            playerMapEventPartyId,
            new NetworkPlayerLootData(new(), new(), new())));

        Assert.Null(wireMessage.PlayerLootData.LootedItems);
        Assert.Null(wireMessage.PlayerLootData.LootedMembers);
        Assert.Null(wireMessage.PlayerLootData.LootedPrisoners);
        Assert.Equal(playerMapEventPartyId, wireMessage.PlayerMapEventPartyId);
        Assert.Equal(BattleSideEnum.Attacker, wireMessage.PlayerSide);

        var unpackErrors = new List<string>();
        void CaptureUnpackError(string message)
        {
            if (message.Contains(nameof(MapEventResultsInterface.UnpackPlayerLootData)))
                unpackErrors.Add(message);
        }

        OutputSinkManager.AddLogCallback(CaptureUnpackError);
        try
        {
            client.SimulateMessage(Server.NetPeer, wireMessage);
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(CaptureUnpackError);
        }

        Assert.Empty(unpackErrors);
        AssertPlayerEncounterState(client, PlayerEncounterState.End);
    }

    /// <summary>
    /// BR-081 checks that each allied winner receives only its own loot and prisoners.
    /// When loot is present, the first winner's initial stack cannot be resolved on the client.
    /// Both winners must still reach CaptureHeroes with their remaining loot and prisoners.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [Trait("Requirement", "BR-081")]
    public void CommittedResults_EachWinnerReceivesOnlyItsOwnLootAndPrisoners(bool replayHideoutResults, bool emptyLoot)
    {
        var (ctx, player2PartyId) = SetupTwoAlliedPlayersOnAttackerSide();

        if (replayHideoutResults)
        {
            foreach (var instance in Clients.Prepend(Server))
                instance.Call(() =>
                {
                    Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
                    mapEvent.SetBattleType(MapEvent.BattleTypes.Hideout);
                });
        }

        // Distinct prisoners for each winner — the loot content the result messages carry.
        var troopForP1 = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var troopForP2 = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var lootItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        foreach (var instance in Clients.Prepend(Server))
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<ItemObject>(lootItemId, out var item));
                item.StringId = "hideout_result_loot";
                // Loot packets resolve authored items through the native catalog, as a loaded campaign does.
                MBObjectManager.Instance.RegisterObject(item);
            });

        // Each winner sits in its own post-battle encounter to receive its loot.
        foreach (var client in Clients)
        {
            var encounter = SetMockPlayerEncounter(client, mapEventId: ctx.MapEventId);
            // The result handler adds looted ships to this list even after a land battle.
            encounter._alternativeReceivedLootShips = new();
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));

            var mep1Id = ResolveMapEventPartyId(mapEvent.AttackerSide, ctx.AttackerPartyId);
            var mep2Id = ResolveMapEventPartyId(mapEvent.AttackerSide, player2PartyId);
            Assert.NotEqual(mep1Id, mep2Id);
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(lootItemId, out var lootItem));

            var lootedPrisoners = new Dictionary<string, TroopRosterData>
            {
                { mep1Id, new TroopRosterData(new[] { new TroopRosterElementData(Server.GetHandle<CharacterObject>(troopForP1), 1, 0, 0) }) },
                { mep2Id, new TroopRosterData(new[] { new TroopRosterElementData(Server.GetHandle<CharacterObject>(troopForP2), 1, 0, 0) }) },
            };
            if (emptyLoot) lootedPrisoners.Clear();

            // The first stack cannot resolve in the client's catalog. The following stack must still arrive.
            var missing = Server.CreateRegisteredObject<ItemObject>("ItemObject_server_only_loot");
            // Allow the patched StringId setter so the client receives an ID it cannot resolve.
            using (CallOriginalPolicy.AllowOriginalsForCurrentOperation())
                missing.StringId = "server_only_loot";

            var payload = new NetworkPlayerLootData(
                emptyLoot ? new Dictionary<string, ItemRosterElement[]>() : new Dictionary<string, ItemRosterElement[]>
                {
                    { mep1Id, new[] { new ItemRosterElement(missing, 1), new ItemRosterElement(lootItem, 2) } },
                    { mep2Id, new[] { new ItemRosterElement(lootItem, 3) } },
                },
                new Dictionary<string, TroopRosterData>(),
                lootedPrisoners);

            // The authoritative server addresses each result with the receiver's stable map-event party id.
            var network = Server.Resolve<INetwork>();
            for (var send = 0; send < (replayHideoutResults ? 2 : 1); send++)
            {
                network.Send(
                    Clients.First().NetPeer,
                    new NetworkCommitMapEventResults(
                        ctx.MapEventId,
                        BattleSideEnum.Attacker,
                        BattleSideEnum.Attacker,
                        mep1Id,
                        payload));
                network.Send(
                    Clients.Last().NetPeer,
                    new NetworkCommitMapEventResults(
                        ctx.MapEventId,
                        BattleSideEnum.Attacker,
                        BattleSideEnum.Attacker,
                        mep2Id,
                        payload));
            }
        }, MapEventDisabledMethods);

        if (replayHideoutResults)
        {
            foreach (var client in Clients)
                client.Call(() =>
                {
                    Assert.True(client.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
                    var previousMission = MissionState.Current;
                    MissionState.Current = ObjectHelper.SkipConstructor<MissionState>();
                    try
                    {
                        client.Resolve<MapEventRegistry>().OnClientDestroyed(mapEvent, ctx.MapEventId);
                        Assert.NotNull(PlayerEncounter.Current);
                        Assert.Same(mapEvent, MobileParty.MainParty.MapEvent);
                    }
                    finally { MissionState.Current = previousMission; }
                }, MapEventDisabledMethods);
        }

        // Player 1's encounter received only player 1's prisoner; player 2's received only player 2's.
        if (!emptyLoot)
        {
            AssertEncounterPrisoners(Clients.First(), ownTroopId: troopForP1, foreignTroopId: troopForP2);
            AssertEncounterPrisoners(Clients.Last(), ownTroopId: troopForP2, foreignTroopId: troopForP1);
        }
        foreach (var client in Clients)
            client.Call(() =>
            {
                Assert.Equal(PlayerEncounterState.CaptureHeroes, PlayerEncounter.Current.EncounterState);
                Assert.Equal(emptyLoot ? 0 : client == Clients.First() ? 2 : 3,
                    PlayerEncounter.Current.RosterToReceiveLootItems.Sum(item => item.Amount));
            });

        if (replayHideoutResults)
            foreach (var client in Clients.Reverse())
                CollectHideoutResultsFromMap(client, hasWaitingMenu: client == Clients.Last(), hasLoot: !emptyLoot);
    }

    [Fact]
    [Trait("Requirement", "BR-081")]
    public void CommittedResults_UseServerAddressedPartyAndSide_WhenClientMapEventOmitsParty()
    {
        var (ctx, player2PartyId) = SetupTwoAlliedPlayersOnAttackerSide();
        var troopForP1 = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var troopForP2 = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        SetMockPlayerEncounter(Clients.First(), mapEventId: ctx.MapEventId);
        SetMockPlayerEncounter(Clients.Last(), mapEventId: ctx.MapEventId);

        // Reproduce a late-join replica mismatch: MainParty points at another PartyBase in the same map event,
        // while the player registry still identifies the authoritative party that owns this client's rewards.
        SetMainPartyInBattle(Clients.First(), ctx.DefenderPartyId);
        SetMainPartyInBattle(Clients.Last(), ctx.DefenderPartyId);

        string mep1Id = null;
        string mep2Id = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));

            mep1Id = ResolveMapEventPartyId(mapEvent.AttackerSide, ctx.AttackerPartyId);
            mep2Id = ResolveMapEventPartyId(mapEvent.AttackerSide, player2PartyId);
        }, MapEventDisabledMethods);

        // Late-join clients can retain the authoritative MapEventParty id without that same object appearing in
        // their partial MapEvent side. Result attribution must use the server-addressed id and side directly.
        RemoveMapEventPartyFromClientSide(Clients.First(), ctx.MapEventId, mep1Id);
        RemoveMapEventPartyFromClientSide(Clients.Last(), ctx.MapEventId, mep2Id);

        Server.Call(() =>
        {
            var payload = new NetworkPlayerLootData(
                new Dictionary<string, ItemRosterElement[]>(),
                new Dictionary<string, TroopRosterData>(),
                new Dictionary<string, TroopRosterData>
                {
                    { mep1Id, new TroopRosterData(new[] { new TroopRosterElementData(Server.GetHandle<CharacterObject>(troopForP1), 1, 0, 0) }) },
                    { mep2Id, new TroopRosterData(new[] { new TroopRosterElementData(Server.GetHandle<CharacterObject>(troopForP2), 1, 0, 0) }) },
                });

            var network = Server.Resolve<INetwork>();
            network.Send(
                Clients.First().NetPeer,
                new NetworkCommitMapEventResults(
                    ctx.MapEventId,
                    BattleSideEnum.Attacker,
                    BattleSideEnum.Attacker,
                    mep1Id,
                    payload));
            network.Send(
                Clients.Last().NetPeer,
                new NetworkCommitMapEventResults(
                    ctx.MapEventId,
                    BattleSideEnum.Attacker,
                    BattleSideEnum.Attacker,
                    mep2Id,
                    payload));
        }, MapEventDisabledMethods);

        AssertEncounterPrisoners(Clients.First(), ownTroopId: troopForP1, foreignTroopId: troopForP2);
        AssertEncounterPrisoners(Clients.Last(), ownTroopId: troopForP2, foreignTroopId: troopForP1);
        AssertPlayerEncounterState(Clients.First(), PlayerEncounterState.CaptureHeroes);
        AssertPlayerEncounterState(Clients.Last(), PlayerEncounterState.CaptureHeroes);
    }

    [Fact]
    [Trait("Requirement", "BR-081")]
    public void CommittedResults_DoNotStageAnUnrelatedCurrentEncounter()
    {
        var ctx = CreateServerMapEvent();
        var unrelated = CreateServerMapEvent();
        var client = Clients.First();
        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), ctx.AttackerPartyId);
        SetMainPartyInBattle(client, ctx.AttackerPartyId);
        SetMockPlayerEncounter(client, mapEventId: unrelated.MapEventId);

        var troop = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
            var playerMapEventPartyId = ResolveMapEventPartyId(mapEvent.AttackerSide, ctx.AttackerPartyId);
            var payload = new NetworkPlayerLootData(
                new Dictionary<string, ItemRosterElement[]>(),
                new Dictionary<string, TroopRosterData>(),
                new Dictionary<string, TroopRosterData>
                {
                    {
                        playerMapEventPartyId,
                        new TroopRosterData(new[] { new TroopRosterElementData(Server.GetHandle<CharacterObject>(troop), 1, 0, 0) })
                    },
                });

            Server.Resolve<INetwork>().Send(
                client.NetPeer,
                new NetworkCommitMapEventResults(
                    ctx.MapEventId,
                    BattleSideEnum.Attacker,
                    BattleSideEnum.Attacker,
                    playerMapEventPartyId,
                    payload));
        }, MapEventDisabledMethods);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(unrelated.MapEventId, out var unrelatedMapEvent));
            Assert.Same(unrelatedMapEvent, PlayerEncounter.Battle);
            Assert.Equal(0, PlayerEncounter.Current.RosterToReceiveLootPrisoners.TotalManCount);
            Assert.NotEqual(PlayerEncounterState.CaptureHeroes, PlayerEncounter.Current.EncounterState);
        });
    }

    /// <summary>
    /// BR-082: every participating player receives the authoritative final result. The battle concludes as an
    /// allied player victory after one client commits the <see cref="BattleState"/>. Both allies must receive
    /// the server's authoritative winning side and their own player side, including the ally that never saw the
    /// local state change, and both stage their encounter for the results pass. Loot <em>content</em> needs live
    /// GameModels; here we assert delivery, receiver attribution, and result staging, which are drivable headless.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-082")]
    public void ConcludedPlayerVictory_SendsAuthoritativeResult_ToEveryParticipatingAlly()
    {
        var (ctx, player2PartyId) = SetupTwoAlliedPlayersOnAttackerSide();

        SetMockPlayerEncounter(Clients.First(), mapEventId: ctx.MapEventId);
        SetMockPlayerEncounter(Clients.Last(), mapEventId: ctx.MapEventId);

        string player1MapEventPartyId = null, player2MapEventPartyId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
            player1MapEventPartyId = ResolveMapEventPartyId(mapEvent.AttackerSide, ctx.AttackerPartyId);
            player2MapEventPartyId = ResolveMapEventPartyId(mapEvent.AttackerSide, player2PartyId);
        }, MapEventDisabledMethods);

        // Every participating client watches for its authoritative result.
        BattleSideEnum? winningSideOnClient1 = null, winningSideOnClient2 = null;
        BattleSideEnum? playerSideOnClient1 = null, playerSideOnClient2 = null;
        string receivingPartyOnClient1 = null, receivingPartyOnClient2 = null;
        int commitsOnClient1 = 0, commitsOnClient2 = 0;
        Clients.First().Resolve<IMessageBroker>().Subscribe<NetworkCommitMapEventResults>(p =>
        {
            commitsOnClient1++;
            winningSideOnClient1 = p.What.WinningSide;
            playerSideOnClient1 = p.What.PlayerSide;
            receivingPartyOnClient1 = p.What.PlayerMapEventPartyId;
        });
        Clients.Last().Resolve<IMessageBroker>().Subscribe<NetworkCommitMapEventResults>(p =>
        {
            commitsOnClient2++;
            winningSideOnClient2 = p.What.WinningSide;
            playerSideOnClient2 = p.What.PlayerSide;
            receivingPartyOnClient2 = p.What.PlayerMapEventPartyId;
        });

        // Conclude the battle: the allied attackers win. One client commits the victory BattleState, the server
        // applies it (OnBattleWon) and sends the results. The world-dependent loot/capture steps need a live
        // campaign, so disable them — the test asserts only result delivery, not loot content.
        var client1 = Clients.First();
        client1.Call(() =>
        {
            Assert.True(client1.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
            mapEvent.BattleState = BattleState.AttackerVictory;
        }, ConcludeVictoryDisabledMethods());

        // Both allied winners received a result exactly once, carrying the server's authoritative winning
        // side — even the ally that never set the BattleState locally.
        Assert.Equal(1, commitsOnClient1);
        Assert.Equal(1, commitsOnClient2);
        Assert.Equal(BattleSideEnum.Attacker, winningSideOnClient1);
        Assert.Equal(BattleSideEnum.Attacker, winningSideOnClient2);
        Assert.Equal(BattleSideEnum.Attacker, playerSideOnClient1);
        Assert.Equal(BattleSideEnum.Attacker, playerSideOnClient2);
        Assert.Equal(player1MapEventPartyId, receivingPartyOnClient1);
        Assert.Equal(player2MapEventPartyId, receivingPartyOnClient2);

        // ...and each staged its own encounter for the battle-results pass.
        AssertPlayerEncounterState(Clients.First(), PlayerEncounterState.CaptureHeroes);
        AssertPlayerEncounterState(Clients.Last(), PlayerEncounterState.CaptureHeroes);
    }

    [Fact]
    public void HideoutResults_WaitForServerWithoutGeneratingLocalLoot()
    {
        var (ctx, _) = SetupTwoAlliedPlayersOnAttackerSide();
        var client = Clients.Last();
        SetMockPlayerEncounter(client, mapEventId: ctx.MapEventId);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
            mapEvent.SetBattleType(MapEvent.BattleTypes.Hideout);
            mapEvent._battleState = BattleState.AttackerVictory;
            var encounter = PlayerEncounter.Current;
            encounter.EncounterState = PlayerEncounterState.ApplyResults;
            encounter._stateHandled = false;

            encounter.DoApplyMapEventResults();

            Assert.Equal(PlayerEncounterState.ApplyResults, encounter.EncounterState);
            Assert.True(encounter._stateHandled);
            Assert.False(mapEvent._mapEventResultsApplied);
            Assert.Empty(encounter.RosterToReceiveLootItems);
        }, MapEventDisabledMethods.Append(AccessTools.Method(typeof(CampaignEventDispatcher),
            nameof(CampaignEventDispatcher.OnPlayerBattleEnd))).ToArray());
    }

    // #4860: a naval member back on the map before the server concluded (the kept host) ran native results locally, and
    // the battle's teardown closed its encounter, so the server's loot and ships never reached it.
    [Fact]
    public void NavalResults_WaitForServerOnTheMap_AndKeepTheStagedLootThroughTheTeardown()
    {
        var (ctx, _) = SetupTwoAlliedPlayersOnAttackerSide();
        var client = Clients.First();
        var shipId = TestEnvironment.CreateRegisteredObject<Ship>();
        Server.Call(() =>
        {
            // An off-land position makes the battle naval, which syncs to the client.
            Server.GetRegisteredObject<MapEvent>(ctx.MapEventId).Position = new CampaignVec2(default, isOnLand: false);
        }, MapEventDisabledMethods);
        SetMockPlayerEncounter(client, mapEventId: ctx.MapEventId);
        client.Call(() =>
        {
            var mapEvent = client.GetRegisteredObject<MapEvent>(ctx.MapEventId);
            Assert.True(mapEvent.IsNavalMapEvent);
            mapEvent._battleState = BattleState.AttackerVictory;
            var encounter = PlayerEncounter.Current;
            encounter._alternativeReceivedLootShips = new List<Ship>();
            encounter.EncounterState = PlayerEncounterState.ApplyResults;
            encounter._stateHandled = false;

            encounter.DoApplyMapEventResults();

            Assert.Equal(PlayerEncounterState.ApplyResults, encounter.EncounterState);
            Assert.True(encounter._stateHandled);
            Assert.False(mapEvent._mapEventResultsApplied);
        }, MapEventDisabledMethods.Append(AccessTools.Method(typeof(CampaignEventDispatcher),
            nameof(CampaignEventDispatcher.OnPlayerBattleEnd))).ToArray());

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(ctx.MapEventId);
            var mapEventPartyId = ResolveMapEventPartyId(mapEvent.AttackerSide, ctx.AttackerPartyId);
            var loot = new NetworkPlayerLootData(new(), new(), new(), new()
            {
                [mapEventPartyId] = new LootedShipsData(new[] { shipId }),
            });
            Server.Resolve<INetwork>().Send(client.NetPeer, new NetworkCommitMapEventResults(
                ctx.MapEventId, BattleSideEnum.Attacker, BattleSideEnum.Attacker, mapEventPartyId, loot));
        }, MapEventDisabledMethods);

        client.Call(() =>
        {
            var mapEvent = client.GetRegisteredObject<MapEvent>(ctx.MapEventId);
            client.Resolve<MapEventRegistry>().OnClientDestroyed(mapEvent, ctx.MapEventId);

            var encounter = PlayerEncounter.Current;
            Assert.NotNull(encounter);
            Assert.Equal(PlayerEncounterState.CaptureHeroes, encounter.EncounterState);
            Assert.Equal(new[] { client.GetRegisteredObject<Ship>(shipId) }, encounter.ReceivedLootShips);
        }, MapEventDisabledMethods);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HideoutLoot_SharesTheExistingPoolEvenWithZeroJoiningContribution_LeavesFieldBattlesUnchanged(bool hideout)
    {
        var (ctx, _) = SetupTwoAlliedPlayersOnAttackerSide();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
            mapEvent.SetBattleType(hideout ? MapEvent.BattleTypes.Hideout : MapEvent.BattleTypes.FieldBattle);
            mapEvent._battleState = BattleState.AttackerVictory;
            var parties = mapEvent.AttackerSide.Parties.ToArray();
            Assert.Equal(2, parties.Length);
            parties[0]._contributionToBattle = 100;
            parties[1]._contributionToBattle = 0;
            parties[0].PlunderedGold = 101;
            parties[1].PlunderedGold = 0;

            var valuable = GameObjectCreator.CreateInitializedObject<ItemObject>();
            valuable.Value = 300;
            var common = GameObjectCreator.CreateInitializedObject<ItemObject>();
            common.Value = 100;
            var troop = GameObjectCreator.CreateInitializedObject<CharacterObject>();
            var loot = new PlayerLootData(
                parties.ToDictionary(party => party, _ => new ItemRoster()),
                parties.ToDictionary(party => party, _ => TroopRoster.CreateDummyTroopRoster()),
                parties.ToDictionary(party => party, _ => TroopRoster.CreateDummyTroopRoster()));
            loot.LootedItems[parties[0]].AddToCounts(valuable, 1);
            loot.LootedItems[parties[0]].AddToCounts(common, 3);
            loot.LootedMembers[parties[0]].AddToCounts(troop, 3);
            loot.LootedPrisoners[parties[0]].AddToCounts(troop, 5, false, 2, 7);

            var results = (MapEventResultsInterface)Server.Resolve<IMapEventResultsInterface>();
            results.SplitHideoutLoot(mapEvent, loot);

            Assert.Equal(101, parties.Sum(party => party.PlunderedGold));
            Assert.Equal(4, loot.LootedItems.Values.Sum(roster => roster.Sum(item => item.Amount)));
            Assert.Equal(1, loot.LootedItems.Values.Sum(roster => roster.GetItemNumber(valuable)));
            Assert.Equal(3, loot.LootedItems.Values.Sum(roster => roster.GetItemNumber(common)));
            Assert.Equal(3, loot.LootedMembers.Values.Sum(roster => roster.TotalManCount));
            Assert.Equal(5, loot.LootedPrisoners.Values.Sum(roster => roster.TotalManCount));
            Assert.Equal(2, loot.LootedPrisoners.Values.Sum(roster => roster.TotalWounded));
            Assert.Equal(7, loot.LootedPrisoners.Values.Sum(roster => roster.GetTroopRoster().Sum(entry => entry.Xp)));
            Assert.Equal(hideout ? 51 : 101, parties[0].PlunderedGold);
            Assert.Equal(hideout ? 50 : 0, parties[1].PlunderedGold);
            Assert.Equal(hideout ? 300 : 0, loot.LootedItems[parties[1]].Sum(item => item.Amount * item.EquipmentElement.ItemValue));
            Assert.Equal(hideout ? 1 : 0, loot.LootedMembers[parties[1]].TotalManCount);
            Assert.Equal(hideout ? 2 : 0, loot.LootedPrisoners[parties[1]].TotalManCount);
            Assert.Equal(100, parties[0].ContributionToBattle);
            Assert.Equal(0, parties[1].ContributionToBattle);
        }, MapEventDisabledMethods);
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    /// <summary>The disabled-methods set for concluding a player victory headless (mirrors the world-dependent
    /// loot/capture/finalize steps that need a live map scene + GameModels).</summary>
    private IReadOnlyList<MethodBase> ConcludeVictoryDisabledMethods()
        => MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(DefaultBattleRewardModel), nameof(DefaultBattleRewardModel.GetCaptureMemberChancesForWinnerParties)))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyCasualties"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyItems"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyPrisoners"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyShips"))
            .Append(AccessTools.Method(typeof(MapEvent), "CalculateMapEventResults"))
            .Append(AccessTools.Method(typeof(MapEvent), "CommitCalculatedMapEventResults"))
            .Append(AccessTools.Method(typeof(MapEvent), "CaptureDefeatedPartyMembers"))
            .Append(AccessTools.Method(typeof(MapEvent), "MovePartyToSuitablePositionOnMapEventFinalize"))
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)))
            .Append(AccessTools.Method(typeof(MapEventRegistry), "CloseDestroyedMapEventEncounterIfNeeded"))
            .ToList();

    /// <summary>
    /// Builds a shared field battle with two allied player parties on the attacker side (the original attacker and
    /// one reinforcing party), registers both as players, and makes each client's <see cref="MobileParty.MainParty"/>
    /// its own party in the battle. Returns the map-event context and the second player's MobileParty id.
    /// </summary>
    private (MapEventContext ctx, string player2PartyId) SetupTwoAlliedPlayersOnAttackerSide()
    {
        var ctx = CreateServerMapEvent();

        string attackerSideId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var me));
            Assert.True(Server.ObjectManager.TryGetId(me.AttackerSide, out attackerSideId));
        }, MapEventDisabledMethods);

        var joinedMapEventPartyId = JoinPartyToSide(attackerSideId);

        string player2PartyId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEventParty>(joinedMapEventPartyId, out var mep));
            Assert.True(Server.ObjectManager.TryGetId(mep.Party.MobileParty, out player2PartyId));
        }, MapEventDisabledMethods);

        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), ctx.AttackerPartyId);
        RegisterAsPlayerParty("2", TestEnvironment.CreateRegisteredObject<Hero>(), player2PartyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("1", Clients.First().NetPeer);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("2", Clients.Last().NetPeer);

        SetMainPartyInBattle(Clients.First(), ctx.AttackerPartyId);
        SetMainPartyInBattle(Clients.Last(), player2PartyId);
        EnableHeadlessEncounterFinish(Clients.First());
        EnableHeadlessEncounterFinish(Clients.Last());

        return (ctx, player2PartyId);
    }

    /// <summary>Makes <paramref name="partyId"/> the client's <see cref="MobileParty.MainParty"/> and asserts it is
    /// currently in the battle (runs in the client's static scope, where <c>Campaign.Current</c> is that client).</summary>
    private void SetMainPartyInBattle(EnvironmentInstance client, string partyId)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Campaign.Current.MainParty = party;
            Assert.Same(party, MobileParty.MainParty);
            Assert.NotNull(MobileParty.MainParty.Party.MapEventSide);
        }, MapEventDisabledMethods);
    }

    /// <summary>Resolves the coop id of the <see cref="MapEventParty"/> on <paramref name="side"/> whose mobile
    /// party has coop id <paramref name="mobilePartyId"/>.</summary>
    private string ResolveMapEventPartyId(MapEventSide side, string mobilePartyId)
    {
        foreach (var mapEventParty in side.Parties)
        {
            if (!Server.ObjectManager.TryGetId(mapEventParty.Party?.MobileParty, out var id)) continue;
            if (id != mobilePartyId) continue;

            Assert.True(Server.ObjectManager.TryGetId(mapEventParty, out var mapEventPartyId));
            return mapEventPartyId;
        }

        Assert.Fail($"No MapEventParty on the side wraps mobile party {mobilePartyId}");
        return null;
    }

    private void RemoveMapEventPartyFromClientSide(
        EnvironmentInstance client,
        string mapEventId,
        string mapEventPartyId)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(client.ObjectManager.TryGetObject<MapEventParty>(mapEventPartyId, out var mapEventParty));

            var side = mapEvent.AttackerSide.Parties.Contains(mapEventParty)
                ? mapEvent.AttackerSide
                : mapEvent.DefenderSide;
            Assert.Contains(mapEventParty, side.Parties);
            side._battleParties.Remove(mapEventParty);
            Assert.DoesNotContain(mapEventParty, side.Parties);
            Assert.True(client.ObjectManager.TryGetObject<MapEventParty>(mapEventPartyId, out _));
        }, MapEventDisabledMethods);
    }

    private static TroopRoster BuildRoster(CharacterObject character, int count)
    {
        var roster = new TroopRoster();
        roster.AddToCounts(character, count);
        return roster;
    }

    private static void AssertRosterHolds(
        Dictionary<MapEventParty, TroopRoster> rosters,
        MapEventParty party,
        CharacterObject expectedTroop,
        int expectedCount,
        CharacterObject notContaining)
    {
        Assert.True(rosters.TryGetValue(party, out var roster), "party lost its loot entry through the round-trip");
        Assert.True(roster.Contains(expectedTroop), "party's own troop is missing after the round-trip");
        Assert.False(roster.Contains(notContaining), "another party's troop cross-attributed into this party's loot");
        Assert.Equal(expectedCount, roster.TotalManCount);
    }

    private void AssertEncounterPrisoners(EnvironmentInstance client, string ownTroopId, string foreignTroopId)
    {
        client.Call(() =>
        {
            Assert.NotNull(PlayerEncounter.Current);
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(ownTroopId, out var ownTroop));
            Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(foreignTroopId, out var foreignTroop));

            var prisoners = PlayerEncounter.Current.RosterToReceiveLootPrisoners;
            Assert.True(prisoners.Contains(ownTroop), "winner did not receive its own party's prisoner");
            Assert.False(prisoners.Contains(foreignTroop), "winner received another party's prisoner (cross-attribution)");
            Assert.Equal(1, prisoners.TotalManCount);
        });
    }

    private static void AssertPlayerEncounterState(EnvironmentInstance client, PlayerEncounterState expected)
    {
        client.Call(() =>
        {
            Assert.NotNull(PlayerEncounter.Current);
            Assert.Equal(expected, PlayerEncounter.Current.EncounterState);
        });
    }
}
