using Common.Messaging;
using Common.Util;
using Coop.Core.Client.Services.SiegeEvents.Messages;
using Coop.Core.Server.Services.MobileParties.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Registry.Auto;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEventSides.Messages;
using HarmonyLib;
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

/// <summary>Exercises the native siege Join and Leave conditions while the server join is pending.</summary>
public class BattleJoinRecoveryTests : MapEventTestBase
{
    // Native default menu callbacks need scene and culture data. The behavior's actual campaign callbacks still run.
    private static readonly MethodBase[] SceneMethods =
    {
        AccessTools.Method(typeof(DefaultEncounter), nameof(DefaultEncounter.game_menu_encounter_on_init)),
        AccessTools.Method(typeof(DefaultEncounter), nameof(DefaultEncounter.game_menu_join_siege_event_on_init)),
    };

    public BattleJoinRecoveryTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void SiegeJoin_WhileAttachmentIsPending_BlocksJoinAndLeaveUntilTheServerAddsTheParty()
    {
        var join = BeginJoin();

        join.Client.Call(() =>
        {
            var original = PlayerEncounter.Current;
            var context = Campaign.Current.CurrentMenuContext;
            Assert.Equal("join_siege_event", context.GameMenu.StringId);
            Assert.Null(PartyBase.MainParty.MapEventSide);
            var siegeJoin = context.GameMenu.MenuOptions.Single(option => option.IdString == "join_siege_event");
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
        });

        Server.NetworkSentMessages.Clear();
        Server.Call(() => Server.SimulateMessage(join.Client.NetPeer, join.Request), SceneMethods);
        join.Client.Call(() => join.Client.PumpGameThread(), WithoutNetworkDelivery().Concat(SceneMethods).ToArray());

        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);
        join.Client.Call(() =>
        {
            var mapEvent = join.Client.GetRegisteredObject<MapEvent>(join.Request.MapEventId);
            Assert.Same(mapEvent.AttackerSide, PartyBase.MainParty.MapEventSide);
            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.True(PlayerEncounter.Current.IsJoinedBattle);
            Assert.False(join.Client.Resolve<IBattleJoinRequestTracker>().TryGetPendingJoin(PartyBase.MainParty, out _));

            var context = Campaign.Current.CurrentMenuContext;
            Assert.Equal("encounter", context.GameMenu.StringId);
            var leave = Campaign.Current.GameMenuManager.GetLeaveMenuOption(context);
            Assert.NotNull(leave);
            Assert.Equal("leave", leave.IdString);
            leave.RunConsequence(context);
        }, WithoutNetworkDelivery());

        Assert.Equal(join.MobilePartyId, Assert.Single(join.Client.NetworkSentMessages.GetMessages<NetworkRequestBreakSiege>()).PartyId);
    }

    [Fact]
    public void SiegeJoin_DeadlineBeforeAttach_LeavesTheAttackerInsideTheSettlement()
    {
        var join = BeginJoin();

        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(join.Request.MapEventId);
            var party = Server.GetRegisteredObject<MobileParty>(join.MobilePartyId);
            var settlement = Assert.IsType<Settlement>(mapEvent.MapEventSettlement);
            using (new AllowedThread()) party.CurrentSettlement = settlement;
            Assert.Same(settlement, party.CurrentSettlement);

            using var deadline = ServerPoller.LimitDeadline();
            var setterRan = false;
            using var attach = new BattlePartyAttachScope(party.Party, beforeAttach: () => setterRan = true);
            var broker = Server.Resolve<IMessageBroker>();
            ServerPoller? poller = null;

            // A subscriber that stalls validation lets the poller reject before the siege exit and attach.
            void HoldReservation(MessagePayload<BattleJoinAccepted> _) => poller!.AssertTimedOut();

            broker.Subscribe<BattleJoinAccepted>(HoldReservation);
            try
            {
                poller = ServerPoller.Receive(Server, join.Client.NetPeer, join.Request);
                ServerPoller.DrainNext(Server);
                poller.AssertTimedOut();
            }
            finally
            {
                broker.Unsubscribe<BattleJoinAccepted>(HoldReservation);
            }

            Assert.Same(settlement, party.CurrentSettlement);
            Assert.False(setterRan);
            Assert.Null(party.MapEvent);
        }, SceneMethods);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAddBattleParty>());
        var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>());
        Assert.Equal(join.Request.RequestId, reply.RequestId);
        Assert.False(reply.Accepted);
    }

    private PendingJoin BeginJoin()
    {
        var client = Clients.First();
        var (mapEventId, settlementId) = CreateSiegeJoinBattle();
        var (_, partyId) = CreatePlayerHeroParty("PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId);
            Campaign.Current.MapStateData ??= new MapStateData();
            var mapEvent = client.GetRegisteredObject<MapEvent>(mapEventId);
            Assert.Equal(MapEvent.BattleTypes.Siege, mapEvent.EventType);

            var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            encounter._encounteredParty = mapEvent.DefenderSide.LeaderParty;
            var settlement = client.GetRegisteredObject<Settlement>(settlementId);
            encounter.EncounterSettlementAux = settlement;
            // Vanilla checks the town's faction before checking which side is eligible.
            using (new AllowedThread())
            {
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

            GameMenu.ActivateGameMenu("join_siege_event");
            var menuContext = Campaign.Current.CurrentMenuContext;
            var joinSiege = menuContext.GameMenu.MenuOptions.Single(option => option.IdString == "join_siege_event");
            joinSiege.RunConsequence(menuContext);

            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.True(encounter.IsJoinedBattle);
            Assert.Null(PartyBase.MainParty.MapEvent);
        }, WithoutNetworkDelivery().Concat(SceneMethods).ToArray());

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>());
        Assert.Equal(BattleSideEnum.Attacker, request.Side);
        return new PendingJoin(client, partyId, request);
    }

    private static void RegisterMenus()
    {
        var behavior = new EncounterGameMenuBehavior();
        var vanillaMenus = new GameMenuManager();
        behavior.AddGameMenus(new CampaignGameStarter(vanillaMenus, Campaign.Current.ConversationManager));
        var siegeOptions = vanillaMenus.GetGameMenu("join_siege_event").MenuOptions;
        var vanillaJoinSiege = siegeOptions.Single(o => o.IdString == "join_siege_event");
        var vanillaLeaveSiege = siegeOptions.Single(o => o.IdString == "join_encounter_leave");

        var starter = new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager);
        starter.AddGameMenu("join_siege_event", "Join siege", _ => { });
        starter.AddGameMenuOption("join_siege_event", vanillaJoinSiege.IdString, "Join siege",
            vanillaJoinSiege.OnCondition, vanillaJoinSiege.OnConsequence);
        starter.AddGameMenuOption("join_siege_event", vanillaLeaveSiege.IdString, "Don't get involved.",
            vanillaLeaveSiege.OnCondition, vanillaLeaveSiege.OnConsequence, isLeave: true);
        starter.AddGameMenu("encounter", "Encounter", behavior.game_menu_encounter_on_init);
        starter.AddGameMenuOption("encounter", "leave", "Leave",
            behavior.game_menu_encounter_leave_on_condition, behavior.game_menu_encounter_leave_on_consequence, isLeave: true);
    }

    /// <summary>The client's pending request and the corresponding campaign objects.</summary>
    private sealed record PendingJoin(EnvironmentInstance Client, string MobilePartyId, NetworkRequestJoinBattle Request);

    private (string MapEventId, string SettlementId) CreateSiegeJoinBattle()
    {
        // Start the native battle with its leaders. The harness has no campaign to search for other siege parties.
        var componentType = typeof(SiegeAssaultEventComponent);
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
            var mapEvent = SiegeAssaultEventComponent.CreateSiegeAssaultMapEvent(besieger.Party, settlement.Party).MapEvent;
            Assert.Equal(MapEvent.BattleTypes.Siege, mapEvent.EventType);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            Assert.True(Server.ObjectManager.TryGetId(settlement, out settlementId));
        }, disabledMethods);

        return (Assert.IsType<string>(mapEventId), Assert.IsType<string>(settlementId));
    }
}
