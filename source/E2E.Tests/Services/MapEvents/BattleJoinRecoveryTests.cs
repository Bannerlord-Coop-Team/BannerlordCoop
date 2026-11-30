using Common;
using Common.Logging;
using Common.Messaging;
using Common.Util;
using Coop.Core.Client.Services.SiegeEvents.Messages;
using Coop.Core.Server.Services.MobileParties.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Registry.Auto;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using HarmonyLib;
using Serilog.Events;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameMenus.GameMenuInitializationHandlers;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Exercises client menus and replies when a committed join stalls or fails in the native setter.</summary>
public class BattleJoinRecoveryTests : MapEventTestBase
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    // Native default menu callbacks need scene and culture data. The behavior's actual campaign callbacks still run.
    private static readonly MethodBase[] SceneMethods =
    {
        AccessTools.Method(typeof(DefaultEncounter), nameof(DefaultEncounter.game_menu_join_encounter_on_init)),
        AccessTools.Method(typeof(DefaultEncounter), nameof(DefaultEncounter.game_menu_encounter_on_init)),
        AccessTools.Method(typeof(DefaultEncounter), nameof(DefaultEncounter.game_menu_join_siege_event_on_init)),
    };

    public BattleJoinRecoveryTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(MapEvent.BattleTypes.FieldBattle, BattleSideEnum.Defender)]
    [InlineData(MapEvent.BattleTypes.Siege, BattleSideEnum.Attacker)]
    [InlineData(MapEvent.BattleTypes.SallyOut, BattleSideEnum.Defender)]
    public void Join_DeadlineDuringCommittedAttach_AcceptsAndOpensUsableEncounter(
        MapEvent.BattleTypes battleType, BattleSideEnum joiningSide)
    {
        var join = BeginJoin(battleType, joiningSide);

        RunJoin(join, beforeAttach: waitForDeadline => waitForDeadline());

        var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>());
        Assert.True(reply.Accepted);
        Assert.True(reply.AwaitingAttachment);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAddBattleParty>());

        AssertEncounterCanLeave(join, battleType, joiningSide);
    }

    [Fact]
    public void SiegeJoin_WhileCommittedAttachmentIsPending_BlocksJoinAndLeave()
    {
        var join = BeginJoin(MapEvent.BattleTypes.Siege, BattleSideEnum.Attacker);
        Exception? menuFailure = null;
        RunJoin(join, beforeAttach: waitForDeadline =>
        {
            waitForDeadline();
            join.Client.PumpGameThread();
            menuFailure = Record.Exception(() => join.Client.Call(() =>
            {
                var original = PlayerEncounter.Current;
                var context = Campaign.Current.CurrentMenuContext;
                Assert.Equal("join_siege_event", context.GameMenu.StringId);
                Assert.Null(PartyBase.MainParty.MapEventSide);
                var options = context.GameMenu.MenuOptions;
                var siegeJoin = options.Single(option => option.IdString == "join_siege_event");
                var args = new MenuCallbackArgs(context, siegeJoin.Text);
                siegeJoin.OnCondition(args);
                Assert.False(args.IsEnabled);
                Assert.Null(Campaign.Current.GameMenuManager.GetLeaveMenuOption(context));
                Assert.Same(original, PlayerEncounter.Current);
                Assert.Same(context, Campaign.Current.CurrentMenuContext);
                Assert.Single(join.Client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>());
                Assert.Empty(join.Client.NetworkSentMessages.GetMessages<NetworkRequestLeaveBattle>());
                Assert.Empty(join.Client.NetworkSentMessages.GetMessages<NetworkRequestBreakSiege>());
                Assert.Empty(join.Client.NetworkSentMessages.GetMessages<NetworkRequestEndSettlementEncounter>());
            }, WithoutNetworkDelivery()));
        });

        Assert.Null(menuFailure);
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);
        AssertEncounterCanLeave(join, MapEvent.BattleTypes.Siege, BattleSideEnum.Attacker);
    }

    [Fact]
    public void SiegeJoin_NativeListenerThrowsAfterMembershipAdd_AttachesFollowerAndOpensUsableEncounter()
    {
        var join = BeginJoin(MapEvent.BattleTypes.Siege, BattleSideEnum.Attacker);
        var listener = new object();
        bool addPublishedBeforeFault = false;
        string followerId = null!;
        Server.Call(() =>
        {
            var leader = Server.GetRegisteredObject<MobileParty>(join.MobilePartyId);
            var follower = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var kingdom = GameObjectCreator.CreateInitializedObject<Kingdom>();
            follower.Army = new Army(kingdom, leader, Army.ArmyTypes.Raider);
            follower.AttachedTo = leader;
            Assert.True(Server.ObjectManager.TryGetId(follower, out followerId));
            Assert.Null(follower.MapEvent);
            var party = leader.Party;
            // Vanilla dispatches this after the side inserts and replicates membership, before the snapshot postfix.
            CampaignEvents.OnPartyAddedToMapEventEvent.AddNonSerializedListener(listener, added =>
            {
                if (!ReferenceEquals(added, party)) return;
                addPublishedBeforeFault = Server.NetworkSentMessages.GetMessages<NetworkAddBattleParty>().Count() == 1 &&
                    !Server.NetworkSentMessages.GetMessages<NetworkAddInvolvedParties>().Any();
                throw new InvalidOperationException("Injected party-added listener failure");
            });
        });

        try
        {
            RunJoin(join, beforeAttach: _ => { });
        }
        finally
        {
            Server.Call(() => Campaign.Current.CampaignEvents.RemoveListeners(listener));
        }

        Assert.True(addPublishedBeforeFault);
        Server.Call(() =>
        {
            var battle = Server.GetRegisteredObject<MapEvent>(join.Request.MapEventId);
            var follower = Server.GetRegisteredObject<MobileParty>(followerId).Party;
            Assert.Same(battle.AttackerSide, follower.MapEventSide);
            Assert.NotNull(battle.FindMapEventParty(follower));
        });
        Assert.Contains(Server.NetworkSentMessages.GetMessages<NetworkAddBattleParty>(),
            message => message.PartyId == join.Request.PartyId);
        Assert.NotEmpty(Server.NetworkSentMessages.GetMessages<NetworkAddInvolvedParties>());
        var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>());
        Assert.True(reply.Accepted);
        Assert.False(reply.AwaitingAttachment);
        AssertEncounterCanLeave(join, MapEvent.BattleTypes.Siege, BattleSideEnum.Attacker);
    }

    private void AssertEncounterCanLeave(PendingJoin join, MapEvent.BattleTypes battleType, BattleSideEnum joiningSide)
    {
        join.Client.Call(() =>
        {
            var mapEvent = join.Client.GetRegisteredObject<MapEvent>(join.Request.MapEventId);
            Assert.Same(mapEvent.GetMapEventSide(joiningSide), PartyBase.MainParty.MapEventSide);
            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.True(PlayerEncounter.Current.IsJoinedBattle);
            Assert.False(join.Client.Resolve<IBattleJoinRequestTracker>().IsWaiting(PartyBase.MainParty));

            var context = Campaign.Current.CurrentMenuContext;
            Assert.Equal("encounter", context.GameMenu.StringId);
            var leave = Campaign.Current.GameMenuManager.GetLeaveMenuOption(context);
            Assert.NotNull(leave);
            Assert.Equal("leave", leave.IdString);
            leave.RunConsequence(context);
        }, WithoutNetworkDelivery());

        if (battleType == MapEvent.BattleTypes.Siege)
            Assert.Equal(join.MobilePartyId, Assert.Single(join.Client.NetworkSentMessages.GetMessages<NetworkRequestBreakSiege>()).PartyId);
        else
            Assert.Equal(join.Request.PartyId, Assert.Single(join.Client.NetworkSentMessages.GetMessages<NetworkRequestLeaveBattle>()).PartyId);
    }

    [Fact]
    public void ProvisionalJoin_WhenItsBattleEnds_ReleasesTheRequestAsEncounterCloses()
    {
        var join = BeginJoin(MapEvent.BattleTypes.FieldBattle, BattleSideEnum.Defender);
        var other = CreateServerMapEvent();
        join.Client.SimulateMessage(Server.NetPeer, new NetworkJoinBattleReply(
            join.Request.RequestId, join.Request.MapEventId, join.Request.PartyId, accepted: true, awaitingAttachment: true));
        join.Client.PumpGameThread();

        DestroyBattleReplica(other.MapEventId);
        join.Client.Call(() =>
            Assert.True(join.Client.Resolve<IBattleJoinRequestTracker>().IsWaiting(PartyBase.MainParty)));

        DestroyBattleReplica(join.Request.MapEventId);
        join.Client.Call(() =>
        {
            Assert.False(join.Client.Resolve<IBattleJoinRequestTracker>().IsWaiting(PartyBase.MainParty));
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(Campaign.Current.CurrentMenuContext);
        }, SceneMethods);
    }

    private void DestroyBattleReplica(string mapEventId)
    {
        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            Server.Resolve<IMessageBroker>().Publish(this, new InstanceDestroyed<MapEvent>(mapEvent));
        }, MapEventDisabledMethods);
    }

    [Theory]
    [InlineData(false, false, false, false, false, "join_encounter")]
    [InlineData(true, false, true, false, true, "encounter")]
    [InlineData(false, true, true, true, false, "join_encounter")]
    public void Join_NativeAttachThrows_AnswersForTheMembershipAndCorrectsAnEarlierAcceptance(
        bool throwAfterAttachment, bool holdThroughDeadline, bool acceptedReply, bool correctedReply,
        bool membershipExpected, string expectedMenuId)
    {
        var join = BeginJoin(MapEvent.BattleTypes.FieldBattle, BattleSideEnum.Defender);
        var errors = new List<string>();
        void CaptureError(string message)
        {
            if (message.Contains("Native battle join failed")) errors.Add(message);
        }

        // A native exception can escape before the membership is added or after the setter replicated it.
        static void ThrowNativeFailure() => throw new InvalidOperationException("Injected native join failure");

        OutputSinkManager.AddLogCallback(CaptureError, LogEventLevel.Error);
        try
        {
            RunJoin(join, beforeAttach: waitForDeadline =>
            {
                if (holdThroughDeadline) waitForDeadline();
                if (!throwAfterAttachment) ThrowNativeFailure();
            }, afterAttach: throwAfterAttachment ? ThrowNativeFailure : null);
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(CaptureError);
        }

        Assert.Single(errors);
        var replies = Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>().ToArray();
        if (correctedReply)
        {
            Assert.Collection(replies,
                reply =>
                {
                    Assert.Equal(join.Request.RequestId, reply.RequestId);
                    Assert.Equal(acceptedReply, reply.Accepted);
                    Assert.True(reply.AwaitingAttachment);
                },
                reply =>
                {
                    Assert.Equal(join.Request.RequestId, reply.RequestId);
                    Assert.False(reply.Accepted);
                    Assert.False(reply.AwaitingAttachment);
                });
        }
        else
        {
            var reply = Assert.Single(replies);
            Assert.Equal(join.Request.RequestId, reply.RequestId);
            Assert.Equal(acceptedReply, reply.Accepted);
            Assert.False(reply.AwaitingAttachment);
        }

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var party = instance.GetRegisteredObject<MobileParty>(join.MobilePartyId).Party;
                var battle = instance.GetRegisteredObject<MapEvent>(join.Request.MapEventId);
                var expectedSide = membershipExpected ? battle.DefenderSide : null;
                Assert.Same(expectedSide, party.MapEventSide);
                Assert.Equal(membershipExpected, battle.FindMapEventParty(party) != null);
            });
        }

        join.Client.Call(() =>
        {
            Assert.Equal(membershipExpected, PlayerEncounter.Current.IsJoinedBattle);
            Assert.Equal(membershipExpected, PlayerEncounter.Battle != null);
            var menu = Campaign.Current.CurrentMenuContext;
            Assert.Equal(expectedMenuId, menu.GameMenu.StringId);
            Assert.NotNull(Campaign.Current.GameMenuManager.GetLeaveMenuOption(menu));
        }, SceneMethods);
    }

    private PendingJoin BeginJoin(MapEvent.BattleTypes battleType, BattleSideEnum joiningSide)
    {
        var client = Clients.First();
        var (mapEventId, settlementId) = battleType == MapEvent.BattleTypes.FieldBattle
            ? (CreateServerMapEvent().MapEventId, null)
            : CreateSiegeJoinBattle(battleType);
        var (_, partyId) = CreatePlayerHeroParty("PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId);
            Campaign.Current.MapStateData ??= new MapStateData();
            var mapEvent = client.GetRegisteredObject<MapEvent>(mapEventId);
            Assert.Equal(battleType, mapEvent.EventType);

            var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            encounter._encounteredParty = mapEvent.DefenderSide.LeaderParty;
            if (battleType == MapEvent.BattleTypes.Siege)
            {
                var settlement = client.GetRegisteredObject<Settlement>(settlementId!);
                encounter.EncounterSettlementAux = settlement;
                // The native Join condition reads the town's faction before checking which side is eligible.
                using var allowed = new AllowedThread();
                var town = new Town();
                town._ownerClan = mapEvent.AttackerSide.LeaderParty.MobileParty.ActualClan;
                settlement.SetSettlementComponent(town);
            }
            Campaign.Current.PlayerEncounter = encounter;
            RegisterMenus();

            var mapState = Game.Current.GameStateManager.CreateState<MapState>();
            mapState._menuContext = Game.Current.ObjectManager.CreateObject<MenuContext>();
            mapState._menuContext.GameMenu = new GameMenu("battle_join_fixture");
            Game.Current.GameStateManager._gameStates.Add(mapState);

            if (battleType == MapEvent.BattleTypes.Siege)
            {
                GameMenu.ActivateGameMenu("join_siege_event");
                var menuContext = Campaign.Current.CurrentMenuContext;
                var joinSiege = menuContext.GameMenu.MenuOptions.Single(o => o.IdString == "join_siege_event");
                joinSiege.RunConsequence(menuContext);
            }
            else
            {
                GameMenu.ActivateGameMenu("join_encounter");
                var menuContext = Campaign.Current.CurrentMenuContext;
                var helpDefenders = menuContext.GameMenu.MenuOptions.Single(o => o.IdString == "join_encounter_help_defenders");
                helpDefenders.RunConsequence(menuContext);
            }

            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.True(encounter.IsJoinedBattle);
            Assert.Null(PartyBase.MainParty.MapEvent);
        }, WithoutNetworkDelivery().Concat(SceneMethods).ToArray());

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>());
        Assert.Equal(joiningSide, request.Side);
        return new PendingJoin(client, partyId, request);
    }

    private static void RegisterMenus()
    {
        var behavior = new EncounterGameMenuBehavior();
        var vanillaMenus = new GameMenuManager();
        behavior.AddGameMenus(new CampaignGameStarter(vanillaMenus, Campaign.Current.ConversationManager));
        var joinOptions = vanillaMenus.GetGameMenu("join_encounter").MenuOptions;
        var vanillaLeave = joinOptions.Single(o => o.IdString == "join_encounter_leave");
        var vanillaHelp = joinOptions.Single(o => o.IdString == "join_encounter_help_defenders");
        var siegeOptions = vanillaMenus.GetGameMenu("join_siege_event").MenuOptions;
        var vanillaJoinSiege = siegeOptions.Single(o => o.IdString == "join_siege_event");
        var vanillaLeaveSiege = siegeOptions.Single(o => o.IdString == "join_encounter_leave");

        var starter = new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager);
        starter.AddGameMenu("join_encounter", "Join encounter", _ => { });
        starter.AddGameMenuOption("join_encounter", "join_encounter_leave", "Don't get involved.",
            vanillaLeave.OnCondition, vanillaLeave.OnConsequence, isLeave: true);
        starter.AddGameMenuOption("join_encounter", vanillaHelp.IdString, "Help defenders",
            vanillaHelp.OnCondition, vanillaHelp.OnConsequence);
        starter.AddGameMenu("join_siege_event", "Join siege", _ => { });
        starter.AddGameMenuOption("join_siege_event", vanillaJoinSiege.IdString, "Join siege",
            vanillaJoinSiege.OnCondition, vanillaJoinSiege.OnConsequence);
        starter.AddGameMenuOption("join_siege_event", vanillaLeaveSiege.IdString, "Don't get involved.",
            vanillaLeaveSiege.OnCondition, vanillaLeaveSiege.OnConsequence, isLeave: true);
        starter.AddGameMenu("encounter", "Encounter", behavior.game_menu_encounter_on_init);
        starter.AddGameMenuOption("encounter", "leave", "Leave",
            behavior.game_menu_encounter_leave_on_condition, behavior.game_menu_encounter_leave_on_consequence, isLeave: true);
    }

    private void RunJoin(PendingJoin join, Action<Action> beforeAttach, Action? afterAttach = null)
    {
        Server.NetworkSentMessages.Clear();
        ServerPoller? poller = null;
        bool deadlineReachedInsideSetter = false;
        Server.Call(() =>
        {
            using var deadline = ServerPoller.LimitDeadline();
            var party = Server.GetRegisteredObject<MobileParty>(join.MobilePartyId).Party;

            void WaitForDeadline() => deadlineReachedInsideSetter = poller!.TryJoin(TestTimeout);
            using var scope = new BattlePartyAttachScope(party, () => beforeAttach(WaitForDeadline), afterAttach);

            poller = ServerPoller.Receive(Server, join.Client.NetPeer, join.Request);
            ServerPoller.DrainNext(Server);
        }, SceneMethods);

        if (deadlineReachedInsideSetter)
            poller!.AssertTimedOut();
        else
            poller!.AssertReturned();

        join.Client.Call(() => join.Client.PumpGameThread(),
            WithoutNetworkDelivery().Concat(SceneMethods).ToArray());
    }

    /// <summary>The client's pending request and the corresponding campaign objects.</summary>
    private sealed record PendingJoin(EnvironmentInstance Client, string MobilePartyId, NetworkRequestJoinBattle Request);

    private (string MapEventId, string SettlementId) CreateSiegeJoinBattle(MapEvent.BattleTypes battleType)
    {
        // Start the native battle with its leaders. The harness has no campaign to search for other siege parties.
        var componentType = battleType == MapEvent.BattleTypes.Siege
            ? typeof(SiegeAssaultEventComponent)
            : typeof(SiegeSallyOutEventComponent);
        var disabledMethods = MapEventDisabledMethods
            .Concat(SiegeCreationDisabledMethods)
            .Append(AccessTools.Method(componentType, nameof(SiegeAssaultEventComponent.AddMapEventParties)))
            .Append(AccessTools.Method(componentType, nameof(SiegeAssaultEventComponent.AddInsideSettlementParties)))
            .ToArray();
        string? mapEventId = null;
        string? settlementId = null;
        Server.Call(() =>
        {
            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            var besieger = GameObjectCreator.CreateInitializedObject<MobileParty>();
            CreateReplicableSiegeEvent(settlement, besieger);
            besieger._besiegerCamp = settlement.SiegeEvent.BesiegerCamp;
            MapEvent mapEvent;
            if (battleType == MapEvent.BattleTypes.Siege)
            {
                mapEvent = SiegeAssaultEventComponent.CreateSiegeAssaultMapEvent(besieger.Party, settlement.Party).MapEvent;
            }
            else
            {
                // The sally-out component checks the server's main party as each leader is attached.
                Campaign.Current.MainParty ??= GameObjectCreator.CreateInitializedObject<MobileParty>();
                var sallyingParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
                sallyingParty._currentSettlement = settlement;
                mapEvent = SiegeSallyOutEventComponent.CreateSiegeSallyOutEvent(sallyingParty.Party, besieger.Party).MapEvent;
            }
            Assert.Equal(battleType, mapEvent.EventType);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            Assert.True(Server.ObjectManager.TryGetId(settlement, out settlementId));
        }, disabledMethods);

        return (Assert.IsType<string>(mapEventId), Assert.IsType<string>(settlementId));
    }
}
