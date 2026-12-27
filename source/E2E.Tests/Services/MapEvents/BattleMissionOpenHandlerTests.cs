using Common;
using Common.Messaging;
using Common.Network;
using Common.Util;
using Coop.Api.Messaging;
using GameInterface.Services.Hideouts;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.SiegeEvents;
using GameInterface.Tests.Utils;
using Moq;
using SandBox.GameComponents;
using System.Runtime.Serialization;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>How a client opens the mission of a start the server sends, or tells the server that it opens none.</summary>
public class BattleMissionOpenHandlerTests : MapEventTestBase
{
    public BattleMissionOpenHandlerTests(ITestOutputHelper output) : base(output)
    {
    }

    [Theory]
    [InlineData(BattleSideEnum.Attacker, false, false, false)]
    [InlineData(BattleSideEnum.Defender, true, false, false)]
    [InlineData(BattleSideEnum.Attacker, false, true, true)]
    [InlineData(BattleSideEnum.Attacker, true, true, false)]
    public void AttackMissionStart_NonInitiatingClientInitializesJoinedPlayerEncounter(
        BattleSideEnum localSide, bool startWithStaleBattle, bool isHideout, bool isDirectAssault)
    {
        var staleMapEvent = startWithStaleBattle ? CreateServerMapEvent() : null;
        var mapEvent = CreateServerMapEvent();
        var nonInitiatingPartyId = JoinNewServerPartyToSide(mapEvent.MapEventId, localSide);
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        SeedPartyTroopOnAll(nonInitiatingPartyId, troopId, 3);
        var client = Clients.Last();
        var battleLauncher = new Mock<ICoopFieldBattleLauncher>();
        var hideoutLauncher = new Mock<ICoopHideoutMissionLauncher>();
        MissionInitializerRecord openedInitializer = default;
        battleLauncher.Setup(l => l.OpenCoopFieldBattle(It.IsAny<MissionInitializerRecord>()))
            .Callback<MissionInitializerRecord>(initializer => openedInitializer = initializer)
            .Returns((Mission)null!);
        hideoutLauncher.Setup(l => l.OpenCoopHideoutMission(It.IsAny<MissionInitializerRecord>(), isDirectAssault))
            .Callback<MissionInitializerRecord, bool>((initializer, _) => openedInitializer = initializer)
            .Returns((Mission)null!);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEvent.MapEventId, out var clientBattle));
            if (isHideout)
                clientBattle.SetBattleType(MapEvent.BattleTypes.Hideout);
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(nonInitiatingPartyId, out var localParty));
            var previousMainParty = Campaign.Current.MainParty;
            Campaign.Current.MainParty = localParty;
            Campaign.Current.PlayerEncounter = null;

            PlayerEncounter staleEncounter = null;
            if (staleMapEvent != null)
            {
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(staleMapEvent.MapEventId, out var staleBattle));
                PlayerEncounter.Start();
                staleEncounter = PlayerEncounter.Current;
                staleEncounter._mapEvent = staleBattle;
            }

            Assert.Same(clientBattle, MobileParty.MainParty.MapEvent);
            Assert.NotSame(clientBattle, PlayerEncounter.Battle);

            using var messageBroker = new MessageBroker();
            using var handler = new BattleMissionOpenHandler(messageBroker, client.ObjectManager,
                client.Resolve<INetwork>(), client.Resolve<IPlayerEncounterInterface>(),
                getFieldLauncher: () => battleLauncher.Object, getHideoutLauncher: () => hideoutLauncher.Object);

            try
            {
                var missionInitializer = new MissionInitializerRecord("battle_terrain_030")
                {
                    TerrainType = 7,
                    RandomTerrainSeed = 1234,
                    SceneHasMapPatch = true,
                    PatchCoordinates = new Vec2(0.25f, 0.75f),
                    PatchEncounterDir = new Vec2(1f, 0f),
                };
                var reservationId = Guid.NewGuid();
                messageBroker.Publish(this, new NetworkStartAttackMission(
                    mapEvent.MapEventId, missionInitializer, mapEvent.AttackerPartyId,
                    mapEvent.AttackerPartyId, isHideout, isDirectAssault)
                {
                    ReservationId = reservationId,
                });

                GameThread.Instance.Update(TimeSpan.FromMilliseconds(16));

                // Neither launcher returned a mission, so the server hears that this start opened none.
                Assert.Equal(reservationId, Assert.Single(
                    client.NetworkSentMessages.GetMessages<NetworkBattleOpenRefused>()).ReservationId);

                Assert.Equal("battle_terrain_030", openedInitializer.SceneName);
                Assert.Equal(7, openedInitializer.TerrainType);
                Assert.Equal(1234, openedInitializer.RandomTerrainSeed);
                Assert.True(openedInitializer.SceneHasMapPatch);
                Assert.Equal(0.25f, openedInitializer.PatchCoordinates.X);
                Assert.Equal(0.75f, openedInitializer.PatchCoordinates.Y);
                Assert.Equal(1f, openedInitializer.PatchEncounterDir.X);
                Assert.Equal(0f, openedInitializer.PatchEncounterDir.Y);
                Assert.Same(clientBattle, PlayerEncounter.Battle);
                Assert.Equal(localSide, PlayerEncounter.Current.PlayerSide);
                Assert.Equal(localSide.GetOppositeSide(), PlayerEncounter.Current.OpponentSide);
                Assert.Same(localSide == BattleSideEnum.Attacker ? localParty.Party : clientBattle.AttackerSide.LeaderParty,
                    PlayerEncounter.Current._attackerParty);
                Assert.Same(localSide == BattleSideEnum.Defender ? localParty.Party : clientBattle.DefenderSide.LeaderParty,
                    PlayerEncounter.Current._defenderParty);
                Assert.Same(localSide == BattleSideEnum.Attacker ? clientBattle.DefenderSide.LeaderParty : clientBattle.AttackerSide.LeaderParty,
                    PlayerEncounter.EncounteredParty);
                Assert.Same(clientBattle.MapEventSettlement, PlayerEncounter.Current.EncounterSettlementAux);
                Assert.True(PlayerEncounter.Current.PlayerPartyInitialStrength > 0);
                Assert.True(PlayerEncounter.Current.IsJoinedBattle);
                if (staleEncounter != null)
                    Assert.NotSame(staleEncounter, PlayerEncounter.Current);
                Assert.NotNull(new SandboxBattleInitializationModel().GetAllAvailableTroopTypes());
                battleLauncher.Verify(
                    l => l.OpenCoopFieldBattle(It.IsAny<MissionInitializerRecord>()),
                    isHideout ? Times.Never() : Times.Once());
                hideoutLauncher.Verify(
                    l => l.OpenCoopHideoutMission(It.IsAny<MissionInitializerRecord>(), isDirectAssault),
                    isHideout ? Times.Once() : Times.Never());
                Assert.False(BattleSpawnGate.IsCoopBattleActive);
            }
            finally
            {
                BattleSpawnGate.EndBattle();
                Campaign.Current.MainParty = previousMainParty;
                Campaign.Current.PlayerEncounter = null;
            }
        });
    }

    /// <summary>Enemies who got away unhurt can be fought again. The new mission's result counts then, not the old win. If no
    /// mission opens, the player still waits with the win.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void AttackMissionStart_ByAWinnerWaitingForLoot_DropsTheOldWinForANewMissionOnly(bool missionOpens, bool launcherThrows)
    {
        var context = CreateServerMapEvent();
        var client = Clients.First();
        SeatPlayer(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        WinMissionAndWaitForServer(client, context.MapEventId, BattleSideEnum.Attacker);
        var launcher = new Mock<ICoopFieldBattleLauncher>();

        client.Call(() =>
        {
            var win = PlayerEncounter.Current._campaignBattleResult;
            var resultAtLaunch = win;
            launcher.Setup(l => l.OpenCoopFieldBattle(It.IsAny<MissionInitializerRecord>()))
                .Returns(() =>
                {
                    resultAtLaunch = PlayerEncounter.Current._campaignBattleResult;
                    if (launcherThrows) throw new InvalidOperationException("The mission could not be built.");
                    return missionOpens ? ObjectHelper.SkipConstructor<Mission>() : null!;
                });
            using var messageBroker = new MessageBroker();
            using var handler = new BattleMissionOpenHandler(messageBroker, client.ObjectManager,
                client.Resolve<INetwork>(), client.Resolve<IPlayerEncounterInterface>(),
                getFieldLauncher: () => launcher.Object);
            try
            {
                messageBroker.Publish(this, new NetworkStartAttackMission(context.MapEventId,
                    new MissionInitializerRecord("battle_terrain_030"), context.AttackerPartyId, context.AttackerPartyId));
                GameThread.Instance.Update(TimeSpan.FromMilliseconds(16));

                launcher.Verify(l => l.OpenCoopFieldBattle(It.IsAny<MissionInitializerRecord>()), Times.Once());
                Assert.Null(resultAtLaunch);
                Assert.Same(missionOpens ? null : win, PlayerEncounter.Current._campaignBattleResult);
                Assert.Equal(missionOpens ? PlayerEncounterState.Wait : PlayerEncounterState.ApplyResults,
                    PlayerEncounter.Current.EncounterState);
                Assert.Equal(missionOpens ? BattleState.None : BattleState.AttackerVictory, PlayerEncounter.Battle.BattleState);
            }
            finally
            {
                BattleSpawnGate.EndBattle();
            }
        }, MapEventDisabledMethods);
    }

    /// <summary>A start that comes in late must not open a raid this player has already won.</summary>
    [Fact]
    public void HideoutMissionStart_ByAWinnerWaitingForLoot_OpensNothingAndKeepsTheWin()
    {
        var context = CreateServerMapEvent();
        var client = Clients.First();
        SeatPlayer(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        client.Call(() => client.GetRegisteredObject<MapEvent>(context.MapEventId).SetBattleType(MapEvent.BattleTypes.Hideout));
        WinMissionAndWaitForServer(client, context.MapEventId, BattleSideEnum.Attacker);
        var launcher = new Mock<ICoopHideoutMissionLauncher>();

        client.Call(() =>
        {
            var win = PlayerEncounter.Current._campaignBattleResult;
            using var messageBroker = new MessageBroker();
            using var handler = new BattleMissionOpenHandler(messageBroker, client.ObjectManager,
                client.Resolve<INetwork>(), client.Resolve<IPlayerEncounterInterface>(),
                getHideoutLauncher: () => launcher.Object);
            try
            {
                messageBroker.Publish(this, new NetworkStartAttackMission(context.MapEventId,
                    new MissionInitializerRecord("battle_terrain_030"), context.AttackerPartyId, context.AttackerPartyId, isHideout: true));
                GameThread.Instance.Update(TimeSpan.FromMilliseconds(16));

                launcher.Verify(l => l.OpenCoopHideoutMission(It.IsAny<MissionInitializerRecord>(), It.IsAny<bool>()), Times.Never());
                Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBattleOpenRefused>());
                Assert.Same(win, PlayerEncounter.Current._campaignBattleResult);
                Assert.Equal(PlayerEncounterState.ApplyResults, PlayerEncounter.Current.EncounterState);
                Assert.Equal(BattleState.AttackerVictory, PlayerEncounter.Battle.BattleState);
            }
            finally
            {
                BattleSpawnGate.EndBattle();
            }
        }, MapEventDisabledMethods);
    }

    [Theory]
    [InlineData(BattleSideEnum.Defender, false, false)]
    [InlineData(BattleSideEnum.Attacker, false, false)]
    [InlineData(BattleSideEnum.Defender, true, false)]
    [InlineData(BattleSideEnum.Attacker, false, true)]
    public void SiegeMissionStart_InitializesEncounterBeforeOpeningMission(
        BattleSideEnum localSide, bool hasCurrentEncounter, bool missionOpens)
    {
        var mapEvent = CreateServerMapEvent();
        var partyId = JoinNewServerPartyToSide(mapEvent.MapEventId, localSide);
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var client = Clients.Last();
        var launcher = new Mock<ICoopSiegeBattleLauncher>();
        bool opened = false;

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEvent.MapEventId, out var battle));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            var campaign = Campaign.Current;
            var previousMainParty = campaign.MainParty;
            var previousEncounter = campaign.PlayerEncounter;
            var previousLocationModel = campaign.Models.LocationModel;
            var previousDifficultyModel = campaign.Models.DifficultyModel;
            var previousWeatherModel = campaign.Models.MapWeatherModel;
            var previousScene = campaign._mapSceneWrapper;

            try
            {
                campaign.MainParty = party;
                campaign.PlayerEncounter = null;
                campaign._mapSceneWrapper = Mock.Of<IMapScene>();
                campaign.Models.LocationModel = Mock.Of<LocationModel>();
                campaign.Models.DifficultyModel = Mock.Of<DifficultyModel>();
                campaign.Models.MapWeatherModel = Mock.Of<MapWeatherModel>();
                battle.SetBattleType(MapEvent.BattleTypes.Siege);
                battle.SetMapEventSettlement(settlement);
                settlement.LocationComplex = new LocationComplex();
                settlement.LocationComplex._locations.Add("center", new Location(
                    "center", new TextObject("castle"), new TextObject("gate"), 0, false, false,
                    "CanAlways", "CanAlways", "CanAlways", "CanAlways",
                    new[] { "empire_castle_f", "empire_castle_f", "empire_castle_f", "empire_castle_f" },
                    settlement.LocationComplex));

                if (hasCurrentEncounter)
                    client.Resolve<IPlayerEncounterInterface>().InitializePlayerEncounter(battle);
                var existingEncounter = PlayerEncounter.Current;

                launcher.Setup(l => l.OpenCoopSiegeBattle(It.IsAny<MissionInitializerRecord>(),
                        It.IsAny<float[]>(), It.IsAny<List<MissionSiegeWeapon>>(),
                        It.IsAny<List<MissionSiegeWeapon>>(), false))
                    .Returns(() =>
                    {
                        Assert.Same(battle, PlayerEncounter.Battle);
                        Assert.Equal(localSide == BattleSideEnum.Attacker, PlayerEncounter.PlayerIsAttacker);
                        Assert.Same(settlement, PlayerEncounter.Current.EncounterSettlementAux);
                        Assert.True(PlayerEncounter.Current.IsJoinedBattle);
                        if (hasCurrentEncounter) Assert.Same(existingEncounter, PlayerEncounter.Current);
                        opened = true;
                        return missionOpens ? ObjectHelper.SkipConstructor<Mission>() : null!;
                    });

                using var messageBroker = new MessageBroker();
                using var handler = new BattleMissionOpenHandler(messageBroker, client.ObjectManager,
                    client.Resolve<INetwork>(), client.Resolve<IPlayerEncounterInterface>(),
                    getSiegeLauncher: () => launcher.Object);
                messageBroker.Publish(this, new NetworkStartSiegeMission(mapEvent.MapEventId, 0,
                    new[] { 1f, 1f }, Array.Empty<SiegeEngineState>(), Array.Empty<SiegeEngineState>(),
                    settlementId, woundedEntryPartyId: mapEvent.AttackerPartyId));
                GameThread.Instance.Update(TimeSpan.FromMilliseconds(16));

                Assert.True(opened);
                Assert.Same(battle, PlayerEncounter.Battle);
                Assert.Equal(localSide == BattleSideEnum.Attacker, PlayerEncounter.PlayerIsAttacker);
                Assert.Equal(missionOpens, BattleSpawnGate.IsCoopBattleActive);
                // A player who got in is still loading, so only a start that opened nothing is answered.
                Assert.Equal(missionOpens ? 0 : 1,
                    client.NetworkSentMessages.GetMessages<NetworkBattleOpenRefused>().Count());
            }
            finally
            {
                BattleSpawnGate.EndBattle();
                campaign.MainParty = previousMainParty;
                campaign.PlayerEncounter = previousEncounter;
                campaign.Models.LocationModel = previousLocationModel;
                campaign.Models.DifficultyModel = previousDifficultyModel;
                campaign.Models.MapWeatherModel = previousWeatherModel;
                campaign._mapSceneWrapper = previousScene;
            }
        });
    }

    // The settlement can still be on its way, so the start waits for it, but not for ever.
    [Fact]
    public void SiegeMissionStart_SettlementNeverArrives_IsRefusedOnceTheWaitIsOver()
    {
        var mapEvent = CreateServerMapEvent();
        var client = Clients.First();
        var now = new DateTime(2026, 1, 1);
        var reservationId = Guid.NewGuid();

        client.Call(() =>
        {
            var previousMainParty = Campaign.Current.MainParty;
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(mapEvent.AttackerPartyId);
            try
            {
                using var messageBroker = new MessageBroker();
                using var handler = new BattleMissionOpenHandler(messageBroker, client.ObjectManager,
                    client.Resolve<INetwork>(), client.Resolve<IPlayerEncounterInterface>(),
                    getUtcNow: () => now);
                messageBroker.Publish(this, new NetworkStartSiegeMission(mapEvent.MapEventId, 0, new[] { 1f, 1f },
                    Array.Empty<SiegeEngineState>(), Array.Empty<SiegeEngineState>(), "a settlement that never arrives",
                    woundedEntryPartyId: mapEvent.AttackerPartyId)
                {
                    ReservationId = reservationId,
                });

                now = now.AddSeconds(29);
                GameThread.Instance.Update(TimeSpan.FromMilliseconds(16));
                GameThread.Instance.Update(TimeSpan.FromMilliseconds(16));
                Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkBattleOpenRefused>());

                now = now.AddSeconds(1);
                GameThread.Instance.Update(TimeSpan.FromMilliseconds(16));
                GameThread.Instance.Update(TimeSpan.FromMilliseconds(16));
                Assert.Equal(reservationId, Assert.Single(
                    client.NetworkSentMessages.GetMessages<NetworkBattleOpenRefused>()).ReservationId);
            }
            finally
            {
                Campaign.Current.MainParty = previousMainParty;
            }
        });
    }

    [Fact]
    public void InitializePlayerEncounter_CurrentBattleIsPreserved()
    {
        var mapEvent = CreateServerMapEvent();
        var client = Clients.First();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEvent.MapEventId, out var clientBattle));
            PlayerEncounter.Start();
            var existingEncounter = PlayerEncounter.Current;
            existingEncounter._mapEvent = clientBattle;
            existingEncounter.FirstInit = false;

            try
            {
                client.Resolve<IPlayerEncounterInterface>().InitializePlayerEncounter(clientBattle);

                Assert.Same(existingEncounter, PlayerEncounter.Current);
                Assert.False(PlayerEncounter.Current.FirstInit);
            }
            finally
            {
                Campaign.Current.PlayerEncounter = null;
            }
        });
    }

    [Fact]
    public void AttackMissionStart_BackReferenceWithoutMapEventParty_DoesNotOpen()
    {
        var mapEvent = CreateServerMapEvent();
        var outsiderPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var client = Clients.First();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEvent.MapEventId, out var clientBattle));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(outsiderPartyId, out var outsiderParty));
            var previousMainParty = Campaign.Current.MainParty;
            Campaign.Current.MainParty = outsiderParty;
            outsiderParty.Party._mapEventSide = clientBattle.AttackerSide;

            try
            {
                Assert.Same(clientBattle, outsiderParty.MapEvent);
                Assert.DoesNotContain(clientBattle.AttackerSide.Parties, party => party.Party == outsiderParty.Party);

                using var messageBroker = new MessageBroker();
                using var handler = new BattleMissionOpenHandler(messageBroker, client.ObjectManager,
                    client.Resolve<INetwork>(), client.Resolve<IPlayerEncounterInterface>());

                messageBroker.Publish(this, new NetworkStartAttackMission(
                    mapEvent.MapEventId,
                    new MissionInitializerRecord("battle_terrain_030") { RandomTerrainSeed = 1234 },
                    mapEvent.AttackerPartyId, woundedEntryPartyId: mapEvent.AttackerPartyId));
                GameThread.Instance.Update(TimeSpan.FromMilliseconds(16));

                Assert.Null(PlayerEncounter.Current);
                Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBattleOpenRefused>());
            }
            finally
            {
                outsiderParty.Party._mapEventSide = null;
                Campaign.Current.MainParty = previousMainParty;
                Campaign.Current.PlayerEncounter = null;
            }
        });
    }

    /// <summary>
    /// BR-104: a battle-scoped mission-start message must not affect the current mission when it carries a
    /// previous or unrelated battle's map-event id. The routing check that gates the mission open matches only
    /// the local player's current battle id, so a message stamped with any other instance id is dropped.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-104")]
    public void MissionStartRouting_ForeignOrPreviousMapEventId_DoesNotMatchCurrentBattle()
    {
        // The local player's current battle. The routing helper only reads its id via IObjectManager.
#pragma warning disable SYSLIB0050
        var currentBattle = (MapEvent)FormatterServices.GetUninitializedObject(typeof(MapEvent));
#pragma warning restore SYSLIB0050
        var objectManager = new Mock<IObjectManager>();
        string currentId = "current-battle";
        objectManager.Setup(m => m.TryGetId(currentBattle, out currentId)).Returns(true);

        // Only a message addressed to the current battle's own instance id is routed to it...
        Assert.True(BattleMissionOpenHandler.MatchesMapEventId(
            objectManager.Object, currentBattle, "current-battle"));
        // ...a message carrying a previous or unrelated battle's id is dropped, so it cannot affect this mission.
        Assert.False(BattleMissionOpenHandler.MatchesMapEventId(
            objectManager.Object, currentBattle, "previous-battle"));
        Assert.False(BattleMissionOpenHandler.MatchesMapEventId(
            objectManager.Object, currentBattle, "unrelated-battle"));
    }

    [Fact]
    public void FailedMissionOpen_ReleasesSpawnGate()
    {
        BattleSpawnGate.BeginBattle("battle-1");
        try
        {
            BattleMissionOpenHandler.UnwindSpawnGateAfterFailedOpen(spawnGateEngaged: true);

            Assert.False(BattleSpawnGate.IsCoopBattleActive);
        }
        finally
        {
            // Keep the process-global gate isolated even if the assertion exposes a regression.
            BattleSpawnGate.EndBattle();
        }
    }

    [Theory]
    [InlineData(false, "local-party", "other-party", true)]
    [InlineData(true, "local-party", "local-party", true)]
    [InlineData(true, "local-party", "other-party", false)]
    [InlineData(true, null, null, false)]
    public void MissionStart_WoundedPlayerOnlyOpensStartItRequested(
        bool isPlayerWounded, string? localPartyId, string? woundedEntryPartyId, bool expected)
    {
        Assert.Equal(expected, BattleMissionOpenHandler.ShouldOpenBattleMission(
            isPlayerWounded, localPartyId, woundedEntryPartyId));
    }
}
