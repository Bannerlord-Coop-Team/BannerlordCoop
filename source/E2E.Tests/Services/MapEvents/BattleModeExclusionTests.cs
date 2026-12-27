using Common.Network;
using Common.Util;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using E2E.Tests.Environment;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Participation;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>
/// End-to-end coverage of the mutual exclusion between a map event's two resolution modes — a playable
/// battle mission and a player-selected auto-resolve simulation (BR-001, BR-003). Once one mode has claimed
/// an event on the server (<see cref="ServerBattleModeArbiter"/>), the opposing mode's
/// <see cref="NetworkBattleStartRequest"/> is refused end-to-end: the mode handler replies
/// <see cref="NetworkBattleStartReply"/> with <c>Accepted == false</c> and opens nothing. The two
/// directions here close the "mission-held blocks simulation" gap that the arbiter unit tests only cover
/// implicitly, and drive the handler-level rejection the existing suite never exercised. The claiming mode is
/// established through the authoritative arbiter (the exact server-side state a successful start produces),
/// then the conflicting request is driven through the real handler over the mock campaign network.
/// </summary>
public class BattleModeExclusionTests : MapEventTestBase
{
    public BattleModeExclusionTests(ITestOutputHelper output) : base(output) { }

    public enum RequesterRoster
    {
        Healthy,
        Empty,
        HeroOnly,
    }

    [Theory]
    [InlineData(false, RequesterRoster.Healthy)]
    [InlineData(false, RequesterRoster.Empty)]
    [InlineData(false, RequesterRoster.HeroOnly)]
    [InlineData(true, RequesterRoster.Healthy)]
    public void SimulationStart_OnlyAnAcceptedParticipantReleasesBattleInvulnerability(bool missionClaimed, RequesterRoster roster)
    {
        var battle = CreateServerMapEvent();
        var client = Clients.First();
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterAsPlayerParty("ambush-owner", heroId, battle.DefenderPartyId);
        TestEnvironment.ConnectRegisteredPlayer(client, "ambush-owner");
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(battle.MapEventId, out var mapEvent));
            mapEvent.IsInvulnerable = true;
            if (roster != RequesterRoster.Healthy)
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(battle.DefenderPartyId, out var requestingParty));
                requestingParty.MemberRoster.Clear();
                if (roster == RequesterRoster.HeroOnly)
                {
                    var requester = Server.GetRegisteredObject<Hero>(heroId).CharacterObject;
                    Assert.NotSame(CharacterObject.PlayerCharacter, requester);
                    Assert.True(requester.IsHero);
                    requestingParty.MemberRoster.AddToCounts(requester, 1);
                }
            }
            if (missionClaimed) Assert.True(ServerBattleModeArbiter.TryClaimMission(battle.MapEventId));
        });
        try
        {
            Server.NetworkSentMessages.Clear();
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
                Guid.NewGuid().ToString(), (int)BattleStartMode.Simulation,
                battle.MapEventId, battle.DefenderPartyId)), MapEventDisabledMethods);

            var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>());
            Assert.Equal(!missionClaimed, reply.Accepted);
            foreach (var instance in Clients.Append(Server))
            {
                instance.Call(() =>
                {
                    Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(battle.MapEventId, out var mapEvent));
                    Assert.Equal(missionClaimed || roster != RequesterRoster.Healthy, mapEvent.IsInvulnerable);
                });
            }
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(battle.MapEventId));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReceivedBattleMode_RefreshesConditionsWithoutReinitializingEncounter(bool clearMode)
    {
        var battle = CreateServerMapEvent();
        var client = Clients.First();
        int initializations = 0;
        int conditions = 0;
        bool? optionEnabled = null;
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(battle.MapEventId, out var mapEvent));
            var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            encounter._mapEvent = mapEvent;
            Campaign.Current.PlayerEncounter = encounter;
            var starter = new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager);
            starter.AddGameMenu("encounter", "Encounter", _ => initializations++);
            starter.AddGameMenuOption("encounter", "test_mode", "Attack", args =>
            {
                conditions++;
                optionEnabled = !BattleModeRegistry.IsMission(battle.MapEventId);
                args.IsEnabled = optionEnabled.Value;
                return true;
            }, _ => { });
            var state = Game.Current.GameStateManager.CreateState<MapState>();
            state._menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            state._menuContext.GameMenu = Campaign.Current.GameMenuManager.GetGameMenu("encounter");
            Game.Current.GameStateManager._gameStates.Add(state);
            if (clearMode) BattleModeRegistry.Begin(battle.MapEventId, BattleStartMode.Mission);
        });
        try
        {
            client.SimulateMessage(Server.NetPeer, new NetworkBattleModeSet(battle.MapEventId,
                (int)(clearMode ? BattleStartMode.Unclaimed : BattleStartMode.Mission)));
            client.Call(() =>
            {
                Assert.Equal(0, initializations);
                Assert.True(conditions > 0);
                Assert.Equal(clearMode, optionEnabled);
            });
        }
        finally
        {
            client.Call(() => BattleModeRegistry.End());
        }
    }

    /// <summary>
    /// BR-003 para 1 / BR-001: player simulation ("Send Troops") must not be available for a map event after a
    /// playable battle mission has been created for it. With the mission mode already claimed, a client's
    /// simulation-mode <see cref="NetworkBattleStartRequest"/> is rejected at the handler and no simulation is
    /// opened.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-001")]
    [Trait("Requirement", "BR-003")]
    public void MissionClaimedForEvent_PlayerSimulationStartRequest_IsRejectedEndToEnd()
    {
        var ctx = CreateServerMapEvent();
        var client = Clients.First();
        RegisterAsPlayerParty("attacker", TestEnvironment.CreateRegisteredObject<Hero>(), ctx.AttackerPartyId);
        TestEnvironment.ConnectRegisteredPlayer(client, "attacker");

        try
        {
            // A playable battle mission has been created for this map event (the mission handler's claim).
            Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(ctx.MapEventId)));
            Server.NetworkSentMessages.Clear();

            // A second player selects "Send Troops" (auto-resolve) for the SAME event.
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
                Guid.NewGuid().ToString(),
                (int)BattleStartMode.Simulation,
                ctx.MapEventId,
                ctx.AttackerPartyId)), MapEventDisabledMethods);

            // The auto-resolve is refused end-to-end: rejected reply, no spectator window opened, no mode claimed.
            var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>());
            Assert.False(reply.Accepted);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkOpenBattleSimulation>());
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());

            // The mission still owns the event afterwards — the failed simulation claim did not disturb it.
            Server.Call(() => Assert.False(ServerBattleModeArbiter.TryClaimSimulation(ctx.MapEventId)));
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(ctx.MapEventId));
        }
    }

    /// <summary>BR-003: a second "Send Troops" while the simulation runs is refused and leaves the first one its battle.</summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    public void SimulationRunning_SecondSimulationStartRequest_IsRefusedAndChangesNoMode()
    {
        var ctx = CreateServerMapEvent();
        var client = Clients.First();
        RegisterAsPlayerParty("attacker", TestEnvironment.CreateRegisteredObject<Hero>(), ctx.AttackerPartyId);
        TestEnvironment.ConnectRegisteredPlayer(client, "attacker");

        try
        {
            Server.Call(() => StartAcceptedSimulation(client, ctx), MapEventDisabledMethods);
            Server.NetworkSentMessages.Clear();

            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
                Guid.NewGuid().ToString(), (int)BattleStartMode.Simulation, ctx.MapEventId, ctx.AttackerPartyId)),
                MapEventDisabledMethods);

            Assert.False(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
            Server.Call(() => Assert.False(ServerBattleModeArbiter.TryClaimMission(ctx.MapEventId)));
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(ctx.MapEventId));
        }
    }

    /// <summary>BR-003: a simulation whose player stopped waiting for its accept has nobody to drive it, so it is given up at
    /// once, however late that accept is. The player leads the side and stays in the battle, and "Send Troops" works again. No
    /// round was played, so an earlier retreat still counts, and nobody counts as retreated who didn't.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Requirement", "BR-003")]
    public void SimulationAcceptedAfterItsPlayerStoppedWaiting_IsCancelledAndTheBattleGoesOn(bool hadRetreated)
    {
        var ctx = CreateServerMapEvent();
        var client = Clients.First();
        RegisterAsPlayerParty("attacker", TestEnvironment.CreateRegisteredObject<Hero>(), ctx.AttackerPartyId);
        TestEnvironment.ConnectRegisteredPlayer(client, "attacker");
        var router = Server.Resolve<TestNetworkRouter>();
        if (hadRetreated)
        {
            Server.Call(() => Server.Resolve<IRetreatedMapEventPartyTracker>().MarkRetreated(
                Server.GetRegisteredObject<MapEvent>(ctx.MapEventId),
                Server.GetRegisteredObject<MobileParty>(ctx.AttackerPartyId).Party));
        }
        Server.NetworkSentMessages.Clear();

        try
        {
            router.PauseLink(Server.NetPeer, client.NetPeer);
            client.Call(() =>
            {
                var coordinator = client.Resolve<BattleStartCoordinator>();
                coordinator.ReplyTimeout = TimeSpan.Zero;
                Assert.False(coordinator.RequestBlocking(BattleStartMode.Simulation, ctx.MapEventId, ctx.AttackerPartyId));
            }, MapEventDisabledMethods);
            Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);

            // The accept is still on its way.
            Server.Call(() =>
            {
                Assert.False(ServerBattleModeArbiter.IsClaimed(ctx.MapEventId));
                Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
                var attackerParty = Server.GetRegisteredObject<MobileParty>(ctx.AttackerPartyId);
                Assert.Same(mapEvent, attackerParty.MapEvent);
                Assert.Equal(hadRetreated, Server.Resolve<IRetreatedMapEventPartyTracker>().IsRetreated(mapEvent, attackerParty.Party));
            }, MapEventDisabledMethods);

            client.Call(() =>
            {
                router.ResumeLink(Server.NetPeer, client.NetPeer);
                router.DrainReady();
            }, MapEventDisabledMethods);
            // Only the others hear of the end, because it could close the window of this player's next try.
            Assert.Empty(client.InternalMessages.GetMessages<NetworkBattleSimulationCancelled>());
            Assert.Single(Clients.Last().InternalMessages.GetMessages<NetworkBattleSimulationCancelled>());
            Server.Call(() => StartAcceptedSimulation(client, ctx), MapEventDisabledMethods);
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(ctx.MapEventId));
        }
    }

    // A connection the player has replaced no longer speaks for them, as for a mission start.
    [Fact]
    public void SimulationStartRequest_FromAReplacedConnection_IsRefusedAndChangesNoMode()
    {
        var ctx = CreateServerMapEvent();
        var replaced = Clients.First();
        RegisterAsPlayerParty("attacker", TestEnvironment.CreateRegisteredObject<Hero>(), ctx.AttackerPartyId);
        TestEnvironment.ConnectRegisteredPlayer(replaced, "attacker");
        TestEnvironment.ConnectRegisteredPlayer(Clients.Last(), "attacker");
        Server.NetworkSentMessages.Clear();

        replaced.Call(() => replaced.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
            Guid.NewGuid().ToString(), (int)BattleStartMode.Simulation, ctx.MapEventId, ctx.AttackerPartyId)),
            MapEventDisabledMethods);

        Assert.False(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
        Assert.False(ServerBattleModeArbiter.IsClaimed(ctx.MapEventId));
    }

    /// <summary>
    /// BR-003 para 2 / BR-001: a playable battle mission must not be created for a map event after player
    /// simulation of it has begun. With the simulation mode already claimed, a client's mission-mode
    /// <see cref="NetworkBattleStartRequest"/> is rejected at the handler and no attack mission is broadcast.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-001")]
    [Trait("Requirement", "BR-003")]
    public void SimulationClaimedForEvent_MissionStartRequest_IsRejectedEndToEnd()
    {
        var ctx = CreateServerMapEvent();
        var client = Clients.First();
        var attackerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterAsPlayerParty("attacker", attackerHeroId, ctx.AttackerPartyId);
        TestEnvironment.ConnectRegisteredPlayer(client, "attacker");

        try
        {
            // Player simulation of this map event has begun (the simulation handler's claim).
            Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimSimulation(ctx.MapEventId)));
            Server.NetworkSentMessages.Clear();

            // A player now presses "Attack" (open the live mission) for the SAME event.
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
                Guid.NewGuid().ToString(),
                (int)BattleStartMode.Mission,
                ctx.MapEventId,
                ctx.AttackerPartyId)), MapEventDisabledMethods);

            // The mission start is refused end-to-end: rejected reply, no mission broadcast, no mode claimed.
            var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>());
            Assert.False(reply.Accepted);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>());
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());

            // The simulation still owns the event afterwards — the failed mission claim did not disturb it.
            Server.Call(() => Assert.False(ServerBattleModeArbiter.TryClaimMission(ctx.MapEventId)));
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(ctx.MapEventId));
        }
    }
}
