using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using Common.Util;
using Coop.Core.Server.Services.Instances.Handlers;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Settlements.Messages;
using GameInterface.Services.SiegeEvents.Handlers;
using GameInterface.Services.SiegeEvents.Patches;
using GameInterface.Tests.Utils;
using HarmonyLib;
using Helpers;
using Missions.Messages;
using Moq;
using Serilog.Events;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>
/// Exercises the shared simulation teardown instead of substituting direct map-event finalization.
/// </summary>
public class BattleSimulationCompletionTests : MapEventTestBase
{
    private const int MaxAdvancesToFinish = 200;

    public BattleSimulationCompletionTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void AcceptedSimulation_ReplyHeldPastTimeout_ReturnsSpectatorToEncounterWithoutRetreating()
    {
        var context = CreateServerMapEvent();
        var (client, spectator) = (Clients.First(), Clients.Last());
        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), context.AttackerPartyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("1", client.NetPeer);
        var mapEvent = Server.GetRegisteredObject<MapEvent>(context.MapEventId);
        var previousObserver = mapEvent.BattleObserver;
        SetClientEncounters(context.MapEventId, context.AttackerPartyId, context.DefenderPartyId);
        spectator.Call(() =>
        {
            var states = Game.Current.GameStateManager;
            states._gameStates.Add(states.CreateState<MapState>());
        });

        // Hold only the reply path so the spectator can receive both the open and the cancellation.
        var router = client.Resolve<TestNetworkRouter>();
        router.PauseLink(Server.NetPeer, client.NetPeer);
        client.Call(() =>
        {
            UseBattleStartCoordinatorOf(client).RequestTimeout = TimeSpan.Zero;
            new EncounterGameMenuBehavior().game_menu_encounter_order_attack_on_consequence(null);
        }, MapEventDisabledMethods.Append(AccessTools.Method(typeof(BattleSimulation), nameof(BattleSimulation.ResetSimulation))));

        var accepted = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>());
        Assert.True(accepted.Accepted);
        var cancel = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkCancelBattleSimulation>());
        Assert.Equal(accepted.RequestId, cancel.TimedOutStartRequestId);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
        Assert.False(ServerBattleModeArbiter.IsClaimed(context.MapEventId));
        Assert.Same(previousObserver, mapEvent.BattleObserver);
        Assert.False(mapEvent.IsFinalized);
        Assert.Empty(Server.InternalMessages.GetMessages<MapEventFinalizeAttempted>());
        Assert.Empty(Server.InternalMessages.GetMessages<PlayerLeaveBattleAttempted>());
        spectator.Call(() =>
        {
            Assert.Same(spectator.GetRegisteredObject<MapEvent>(context.MapEventId), PlayerEncounter.Battle);
            Assert.Null(PlayerEncounter.CurrentBattleSimulation);
            Assert.False(Game.Current.GameStateManager.GameStates.OfType<MapState>().Single().IsSimulationActive);
            Assert.Equal("encounter", new DefaultEncounterGameMenuModel().GetGenericStateMenu());
        });

        router.ResumeLink(Server.NetPeer, client.NetPeer);
        router.DrainReady();
        Assert.Equal(accepted.RequestId, Assert.Single(client.InternalMessages.GetMessages<NetworkBattleStartReply>()).RequestId);
        Assert.False(BattleSimulationReplay.IsActiveFor(context.MapEventId));
        Assert.False(BattleModeRegistry.IsSimulation(context.MapEventId));
    }

    [Fact]
    public void TimedOutSimulation_RetryIsAccepted_WhileTheOldReplyIsInFlight()
    {
        var context = CreateServerMapEvent();
        var client = Clients.First();
        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), context.AttackerPartyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("1", client.NetPeer);
        var coordinator = client.Resolve<BattleStartCoordinator>();
        var router = client.Resolve<TestNetworkRouter>();
        router.PauseLink(Server.NetPeer, client.NetPeer);
        coordinator.RequestTimeout = TimeSpan.Zero;
        client.Call(() =>
        {
            Assert.False(coordinator.RequestBlocking(
                BattleStartMode.Simulation, context.MapEventId, context.AttackerPartyId));
            // Hold the outgoing cancellation and retry together until the retry is waiting.
            router.PauseLink(client.NetPeer, Server.NetPeer);
        }, MapEventDisabledMethods);
        var cancel = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkCancelBattleSimulation>());
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);

        Server.NetworkSentMessages.Clear();
        coordinator.RequestTimeout = TimeSpan.FromSeconds(5);
        client.Call(() =>
        {
            // Deliver during a pump so the poller's cancellation and reply must wait for the next batch.
            GameThread.EnqueueSafe(() =>
            {
                router.ReceiveContext = TestNetworkReceiveContext.PollerThread;
                router.ResumeLink(Server.NetPeer, client.NetPeer);
                router.ResumeLink(client.NetPeer, Server.NetPeer);
                router.DrainReady();
                router.FlushNetworkTick();
            });

            Assert.True(coordinator.RequestBlocking(
                BattleStartMode.Simulation, context.MapEventId, context.AttackerPartyId));
            Assert.Equal(0, client.PendingGameThreadActionCount);
        }, MapEventDisabledMethods);
        // The delivery also queued work on the other clients.
        router.ReceiveContext = TestNetworkReceiveContext.GameThread;
        foreach (var instance in Clients) instance.PumpGameThread();

        var retry = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>());
        Assert.True(retry.Accepted);
        Assert.NotEqual(cancel.TimedOutStartRequestId, retry.RequestId);
        Assert.Single(client.InternalMessages.GetMessages<NetworkBattleSimulationCancelled>());
        Assert.True(ServerBattleModeArbiter.IsClaimed(context.MapEventId));
    }

    [Fact]
    public void CompletedAdvance_SendsLootBeforeRemovingMapEvent_AndFinishesOnce()
    {
        var context = CreateServerMapEvent();
        var client = Clients.First();
        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), context.AttackerPartyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("1", client.NetPeer);
        var lootSawRegisteredEvent = new List<bool>();
        client.Resolve<IMessageBroker>().Subscribe<NetworkBattleSimulationLoot>(payload =>
            lootSawRegisteredEvent.Add(client.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _)));

        Server.Call(() =>
        {
            StartAcceptedSimulation(client, context);
            var mapEvent = Server.GetRegisteredObject<MapEvent>(context.MapEventId);
            mapEvent.BattleState = BattleState.AttackerVictory;
            var ended = new List<MapEvent>();
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this, ended.Add);
            try
            {
                Server.NetworkSentMessages.Clear();
                AdvanceSimulation(client, context.MapEventId);

                Assert.True(mapEvent.IsFinalized);
                Assert.Same(mapEvent, Assert.Single(ended));
                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationLoot>());
                Assert.Equal((int)BattleStartMode.Unclaimed,
                    Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>()).Mode);
                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
                Assert.False(ServerBattleModeArbiter.IsClaimed(context.MapEventId));
            }
            finally
            {
                CampaignEvents.MapEventEnded.ClearListeners(this);
            }
        }, MapEventDisabledMethods);

        Assert.True(Assert.Single(lootSawRegisteredEvent));

        foreach (var instance in Clients.Append(Server))
            instance.Call(() => Assert.False(instance.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _)));
    }

    [Fact]
    public void PeaceDuringSimulation_KeepsTheAttackerAndSendsTheWinnerLoot()
    {
        var (battle, _, troopId) = CreatePlayerDefendedFieldBattle();
        var client = Clients.First();
        var itemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                // Loot messages resolve items through the campaign catalog.
                var item = instance.GetRegisteredObject<ItemObject>(itemId);
                item.StringId = "field_battle_loot";
                MBObjectManager.Instance.RegisterObject(item);
            });
        }
        var encounter = SetMockPlayerEncounter(client, mapEventId: battle.MapEventId);
        encounter._alternativeReceivedLootShips = new();
        var expectedPrisoners = 0;

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
            var (attacker, defender, _) = PrepareFieldBattleAtWar(battle, troopId, battle.AttackerPartyId);
            // The party template adds a random number of regulars. The reward model captures them and the wounded troop.
            expectedPrisoners = attacker.MemberRoster.TotalRegulars;
            var lord = attacker.LeaderHero;
            attacker.ItemRoster.AddToCounts(Server.GetRegisteredObject<ItemObject>(itemId), 1);
            StartAcceptedSimulation(client, battle, battle.DefenderPartyId);

            MakePeaceAction.Apply(attacker.MapFaction, defender.MapFaction);
            Assert.False(attacker.MapFaction.IsAtWarWith(defender.MapFaction));
            Assert.Same(mapEvent, attacker.MapEvent);

            mapEvent.BattleState = BattleState.DefenderVictory;
            AdvanceSimulation(client, battle.MapEventId);

            Assert.True(mapEvent.IsFinalized);
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationLoot>());
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>());
            Assert.Null(lord.PartyBelongedToAsPrisoner);
            Assert.False(lord.IsPrisoner);
        }, BattleResultDisabledMethods
            .Append(AccessTools.Method(typeof(MobileParty), nameof(MobileParty.TeleportPartyToOutSideOfEncounterRadius))));

        client.Call(() =>
        {
            var prisoners = encounter.RosterToReceiveLootPrisoners;
            Assert.Equal(1, prisoners.GetTroopCount(client.GetRegisteredObject<CharacterObject>(troopId)));
            Assert.Equal(expectedPrisoners, prisoners.TotalManCount);
            var item = client.GetRegisteredObject<ItemObject>(itemId);
            Assert.Equal(1, Assert.Single(encounter.RosterToReceiveLootItems, stack => stack.EquipmentElement.Item == item).Amount);
        });
    }

    [Fact]
    public void RetreatedPlayerStartsSimulation_AndWins_StillReceivesWinnerLoot()
    {
        var context = CreateServerMapEvent();
        var client = Clients.First();
        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), context.AttackerPartyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("1", client.NetPeer);

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(context.MapEventId);
            var playerParty = Server.GetRegisteredObject<MobileParty>(context.AttackerPartyId).Party;
            Server.Resolve<IMessageBroker>().Publish(this, new BattlePartyRetreated("1", context.MapEventId));
            Assert.True(Server.Resolve<IRetreatedMapEventPartyTracker>().IsRetreated(mapEvent, playerParty));

            StartAcceptedSimulation(client, context);

            mapEvent.BattleState = BattleState.AttackerVictory;
            AdvanceSimulation(client, context.MapEventId);

            var results = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>());
            // Only parties kept in the winners get a loot entry, even when it's empty.
            Assert.Contains(results.PlayerMapEventPartyId, results.PlayerLootData.LootedItems.Keys);
        }, MapEventDisabledMethods);
    }

    // A side leader's refused finalize waits while a simulation owns the battle, so the expiring join does not end it
    // there. A joiner's cancel takes its own party out of the battle, and that leave applies the kept refusal (BR-017).
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void SimulationAcceptedWhileAJoinHeldTheBattle_KeepsTheRefusalUntilTheJoinerCancelsIt()
    {
        var context = CreateServerMapEvent();
        var client = Clients.First();
        var joinerPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), joinerPartyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("1", client.NetPeer);
        var expiries = new List<string>();
        void RecordExpiry(string message)
        {
            if (message.Contains("join reservation") && message.Contains(context.MapEventId))
                expiries.Add(message);
        }

        OutputSinkManager.AddLogCallback(RecordExpiry, LogEventLevel.Warning);
        try
        {
            Server.Call(() =>
            {
                var broker = Server.Resolve<IMessageBroker>();
                Server.Resolve<ServerBattleCompletionHandler>().JoinReservationTimeout = TimeSpan.Zero;
                broker.Publish(Clients.Last().NetPeer,
                    new BattleJoinAccepted(context.MapEventId, "joiner", Guid.NewGuid()));
                broker.Publish(this, new SideLeaderFinalizeRefused(context.MapEventId, Stopwatch.GetTimestamp()));
                StartAcceptedSimulation(client, context, joinerPartyId);

                broker.Publish(this, new CampaignTick());

                // This thread is the game thread here, so the tick's expiry ran inline and left nothing queued.
                Assert.Equal(0, Server.PendingGameThreadActionCount);
                Assert.Single(expiries);
                Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _),
                    "the expired join applied the refusal under the simulation");

                broker.Publish(client.NetPeer, new NetworkCancelBattleSimulation(context.MapEventId));

                Assert.Single(Server.InternalMessages.GetMessages<PlayerLeaveBattleAttempted>());
                Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _),
                    "the cancelled simulation left the refused battle open");
            }, MapEventDisabledMethods);
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(RecordExpiry);
        }
    }

    // The owner's disconnect cancels a simulation no round can decide without anyone leaving the battle, so the
    // conclusion retry applies the refused finalize the simulation held back (BR-017).
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void SimulationOwnerDisconnecting_AppliesTheRefusalTheSimulationHeldBack()
    {
        var context = CreateServerMapEvent();
        var client = Clients.First();
        var joinerPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), joinerPartyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("1", client.NetPeer);
        // The disconnect resolves the remaining rounds first; with none able to decide it, the simulation is cancelled.
        var undecidedRounds = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(MapEvent), nameof(MapEvent.SimulatePlayerEncounterBattle)))
            .ToList();

        Server.Call(() =>
        {
            var broker = Server.Resolve<IMessageBroker>();
            Server.Resolve<ServerBattleCompletionHandler>().ConclusionRetryDelay = TimeSpan.Zero;
            StartAcceptedSimulation(client, context, joinerPartyId);
            broker.Publish(this, new SideLeaderFinalizeRefused(context.MapEventId, Stopwatch.GetTimestamp()));
            broker.Publish(this, new PlayerDisconnected(client.NetPeer, default));
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
        }, undecidedRounds);
        // Other handlers queue their own disconnect cleanup; none of it applies the refusal.
        Server.PumpGameThread();
        Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _),
            "a disconnect cleanup applied the refusal");

        Server.Call(() =>
        {
            Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick());

            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _),
                "the disconnect's cancelled simulation left the refused battle open");
        }, undecidedRounds);
    }

    [Fact]
    public void SoloSiegeVictory_EntersOnServerAndGrantsGarrisonAccess()
    {
        var client = Clients.First();
        var context = CreateServerMapEvent();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        var previousOwnerId = TestEnvironment.CreateRegisteredObject<Hero>();
        const string controllerId = "solo-besieger";
        string? leaderId = null;

        Server.Call(() =>
        {
            var attacker = Server.GetRegisteredObject<MobileParty>(context.AttackerPartyId);
            Assert.True(Server.ObjectManager.TryGetId(attacker.LeaderHero, out leaderId));
        });
        Assert.NotNull(leaderId);
        RegisterAsPlayerParty(controllerId, leaderId, context.AttackerPartyId);
        TestEnvironment.ConnectRegisteredPlayer(client, controllerId);

        client.Call(() =>
        {
            using var scope = new AllowedThread();
            var leader = client.GetRegisteredObject<Hero>(leaderId);
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(context.AttackerPartyId);
            Game.Current.PlayerTroop = leader.CharacterObject;
            var settlement = client.GetRegisteredObject<Settlement>(settlementId);
            settlement.SetSettlementComponent(client.GetRegisteredObject<Town>(townId));
        });

        try
        {
            Server.Call(() =>
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(context.MapEventId);
                var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
                var town = Server.GetRegisteredObject<Town>(townId);
                var previousOwner = Server.GetRegisteredObject<Hero>(previousOwnerId);
                previousOwner.Clan.SetLeader(previousOwner);
                settlement.SetSettlementComponent(town);
                town.OwnerClan = previousOwner.Clan;

                StartAcceptedSimulation(client, context);
                mapEvent.SetBattleType(MapEvent.BattleTypes.Siege);
                mapEvent.SetMapEventSettlement(settlement);
                mapEvent.BattleState = BattleState.AttackerVictory;

                var aftermath = new SiegeAftermathCampaignBehavior();
                CampaignEvents.MapEventEnded.AddNonSerializedListener(this, aftermath.OnMapEventEnded);
                CampaignEvents.SiegeCompletedEvent.AddNonSerializedListener(this, CaptureAndAttemptEarlyEntry);
                try
                {
                    AdvanceSimulation(client, context.MapEventId);

                    Assert.True(mapEvent.IsFinalized);
                    Assert.Same(settlement, Server.GetRegisteredObject<MobileParty>(context.AttackerPartyId).CurrentSettlement);
                }
                finally
                {
                    CampaignEvents.MapEventEnded.ClearListeners(this);
                    CampaignEvents.SiegeCompletedEvent.ClearListeners(this);
                    SiegeAftermathPatches.PendingAftermaths.TryRemove(settlement, out _);
                }
            }, MapEventDisabledMethods);

            // Exercise the real managed-menu reservation and consequence up to the party-screen presentation boundary.
            using var screen = new MethodCallRecorder(Priority.First,
                AccessTools.Method(typeof(PartyScreenHelper), nameof(PartyScreenHelper.OpenScreenAsManageTroops)));
            client.Call(() =>
            {
                var menu = SeedTownKeepMenu();
                Assert.Same(client.GetRegisteredObject<Settlement>(settlementId), Hero.MainHero.CurrentSettlement);
                menu.GameMenu.RunMenuOptionConsequence(menu, 0);
            });
            Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkSettlementMenuAccess>()).Granted);
            Assert.Equal(1, screen.CountFor(client));
        }
        finally
        {
            client.Call(() =>
            {
                SiegeCaptureTransitionRetryHandler.TryTakeReady(out _, out _);
                SiegeCaptureMenuHoldPatch.Release(client.GetRegisteredObject<Settlement>(settlementId));
            });
        }
    }

    // Reproduce the capture and early entry from SiegeCompleted without the campaign's NPC army logic.
    private static void CaptureAndAttemptEarlyEntry(Settlement settlement, MobileParty capturer, bool won, MapEvent.BattleTypes _)
    {
        if (!won) return;

        ChangeOwnerOfSettlementAction.ApplyBySiege(capturer.LeaderHero, capturer.LeaderHero, settlement);
        EnterSettlementAction.ApplyForParty(capturer, settlement);
    }

    private static MenuContext SeedTownKeepMenu()
    {
        var menus = Campaign.Current.GameMenuManager;
        var starter = new CampaignGameStarter(menus, Campaign.Current.ConversationManager);
        starter.AddGameMenu("town_keep", "", _ => { });
        starter.AddGameMenuOption("town_keep", "manage_garrison", "Manage garrison", _ => true,
            PlayerTownVisitCampaignBehavior.game_menu_manage_garrison_on_consequence);
        var menu = Game.Current.ObjectManager.CreateObject<MenuContext>();
        menu.GameMenu = menus.GetGameMenu("town_keep");
        var mapState = Game.Current.GameStateManager.CreateState<MapState>();
        mapState._menuContext = menu;
        Game.Current.GameStateManager._gameStates.Add(mapState);
        return menu;
    }

    /// <summary>Sends <see cref="MaxAdvancesToFinish"/> one-round advances from the client, enough for a decided battle to finish.</summary>
    private void AdvanceSimulation(EnvironmentInstance client, string mapEventId)
    {
        for (var update = 0; update < MaxAdvancesToFinish; update++)
            Server.Resolve<IMessageBroker>().Publish(client.NetPeer, new NetworkAdvanceBattleSimulation(mapEventId, 1));
    }
}
