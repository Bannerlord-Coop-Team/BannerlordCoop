using Common;
using Common.Messaging;
using Common.Util;
using Coop.Core.Client.Services.SiegeEvents.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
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

/// <summary>Exercises a join whose server attachment finishes after the deadline reply.</summary>
public class BattleJoinRecoveryTests : MapEventTestBase
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    // Native default menu callbacks need scene and culture data. The behavior's actual campaign callbacks still run.
    private static readonly MethodBase[] SceneMethods =
    {
        AccessTools.Method(typeof(DefaultEncounter), "game_menu_join_encounter_on_init"),
        AccessTools.Method(typeof(DefaultEncounter), "game_menu_encounter_on_init"),
        AccessTools.Method(typeof(DefaultEncounter), "game_menu_join_siege_event_on_init"),
    };

    public BattleJoinRecoveryTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(MapEvent.BattleTypes.FieldBattle, BattleSideEnum.Defender)]
    [InlineData(MapEvent.BattleTypes.Siege, BattleSideEnum.Attacker)]
    [InlineData(MapEvent.BattleTypes.SallyOut, BattleSideEnum.Defender)]
    public void Join_DeadlineRejectionFollowedByAttachAndSnapshot_ReopensUsableEncounter(
        MapEvent.BattleTypes battleType, BattleSideEnum joiningSide)
    {
        var join = BeginJoin(battleType, joiningSide);

        AttachAfterDeadline(join);

        join.Client.Call(() =>
        {
            var mapEvent = join.Client.GetRegisteredObject<MapEvent>(join.Request.MapEventId);
            Assert.Same(mapEvent.GetMapEventSide(joiningSide), PartyBase.MainParty.MapEventSide);
            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.True(PlayerEncounter.Current.IsJoinedBattle);
            Assert.Equal(PlayerEncounterState.Wait, PlayerEncounter.Current.EncounterState);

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
    public void Join_LeavesRejectedEncounterBeforeAttachment_DepartsOnlyTheLateMembership()
    {
        var join = BeginJoin(MapEvent.BattleTypes.FieldBattle, BattleSideEnum.Defender);

        var add = AttachAfterDeadline(join, afterRejection: () =>
        {
            var context = Campaign.Current.CurrentMenuContext;
            context.StringId = "late_join_menu_context";
            var option = Campaign.Current.GameMenuManager.GetLeaveMenuOption(context);
            Assert.NotNull(option);
            Assert.Equal("join_encounter_leave", option.IdString);
            option.RunConsequence(context);
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(Campaign.Current.CurrentMenuContext);
            Assert.Empty(join.Client.NetworkSentMessages.GetMessages<NetworkRequestLeaveBattle>());
        });

        var departure = Assert.Single(join.Client.NetworkSentMessages.GetMessages<NetworkRequestLeaveBattle>());
        Assert.Equal(join.Request.PartyId, departure.PartyId);
        Assert.Equal(add.MapEventPartyId, departure.ExpectedMapEventPartyId);
        Assert.False(departure.FinishLocalMenus);
        Server.SimulateMessage(join.Client.NetPeer, departure);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>());
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var party = instance.GetRegisteredObject<MobileParty>(join.MobilePartyId).Party;
                var battle = instance.GetRegisteredObject<MapEvent>(join.Request.MapEventId);
                Assert.Null(party.MapEventSide);
                Assert.Null(battle.FindMapEventParty(party));
                Assert.False(battle.IsFinalized);
            });
        }

        join.Client.Call(() =>
        {
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(Campaign.Current.CurrentMenuContext);
        });
    }

    private PendingJoin BeginJoin(MapEvent.BattleTypes battleType, BattleSideEnum joiningSide)
    {
        var client = Clients.First();
        var (mapEventId, settlementId) = battleType == MapEvent.BattleTypes.FieldBattle
            ? (CreateServerMapEvent().MapEventId, null)
            : CreateSiegeJoinBattle(battleType);
        var (heroId, partyId) = CreatePlayerHeroParty("PlayerOne");
        RegisterAsPlayerParty("PlayerOne", heroId, partyId);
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
                encounter.EncounterSettlementAux = client.GetRegisteredObject<Settlement>(settlementId!);
            Campaign.Current.PlayerEncounter = encounter;
            RegisterMenus();

            var mapState = Game.Current.GameStateManager.CreateState<MapState>();
            mapState._menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            mapState._menuContext.GameMenu = new GameMenu("battle_join_fixture");
            Game.Current.GameStateManager._gameStates.Add(mapState);

            if (battleType == MapEvent.BattleTypes.Siege)
            {
                GameMenu.ActivateGameMenu("join_siege_event");
                var menuContext = Campaign.Current.CurrentMenuContext;
                Assert.Single(menuContext.GameMenu.MenuOptions).RunConsequence(menuContext);
            }
            else
            {
                GameMenu.ActivateGameMenu("join_encounter");
                PlayerEncounter.JoinBattle(joiningSide);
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
        var vanillaLeave = vanillaMenus.GetGameMenu("join_encounter").MenuOptions.Single(o => o.IdString == "join_encounter_leave");

        var starter = new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager);
        starter.AddGameMenu("join_encounter", "Join encounter", _ => { });
        starter.AddGameMenuOption("join_encounter", "join_encounter_leave", "Don't get involved.",
            vanillaLeave.OnCondition, vanillaLeave.OnConsequence, isLeave: true);
        starter.AddGameMenu("join_siege_event", "Join siege", _ => { });
        starter.AddGameMenuOption("join_siege_event", "join_siege_event", "Join siege",
            _ => true, behavior.game_menu_join_siege_event_on_consequence);
        starter.AddGameMenu("encounter", "Encounter", behavior.game_menu_encounter_on_init);
        starter.AddGameMenuOption("encounter", "leave", "Leave",
            behavior.game_menu_encounter_leave_on_condition, behavior.game_menu_encounter_leave_on_consequence, isLeave: true);
    }

    private NetworkAddBattleParty AttachAfterDeadline(PendingJoin join, Action? afterRejection = null)
    {
        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            using var deadline = GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200));
            var broker = Server.Resolve<IMessageBroker>();
            var party = Server.GetRegisteredObject<MobileParty>(join.MobilePartyId).Party;
            Thread? poller = null;
            Exception? failure = null;
            using var hold = new BeforeBattlePartyAttachScope(party, () =>
            {
                Assert.True(poller!.Join(TestTimeout), "join did not time out while attachment was held");
                var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>());
                Assert.Equal(join.Request.RequestId, reply.RequestId);
                Assert.False(reply.Accepted);
                Assert.True(reply.MayAttach);
                Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAddBattleParty>());

                join.Client.Call(() =>
                {
                    join.Client.PumpGameThread();
                    Assert.Equal("join_encounter", Campaign.Current.CurrentMenuContext.GameMenu.StringId);
                    Assert.Null(PlayerEncounter.Battle);
                    Assert.False(PlayerEncounter.Current.IsJoinedBattle);
                    afterRejection?.Invoke();
                }, SceneMethods);
            });

            poller = new Thread(() =>
            {
                try { broker.Publish(join.Client.NetPeer, join.Request); }
                catch (Exception exception) { failure = exception; }
            }) { IsBackground = true };
            poller.Start();

            Assert.True(SpinWait.SpinUntil(() => GameThread.Instance.QueueLength == 1, TestTimeout));
            GameThread.Instance.Update(TimeSpan.Zero);
            Assert.True(poller.Join(TestTimeout));
            Assert.IsType<TimeoutException>(failure?.GetBaseException());
        }, SceneMethods);

        // The server finishes the original attach before we forward any automatic departure back to it.
        join.Client.Call(() => join.Client.PumpGameThread(),
            WithoutNetworkDelivery().Concat(SceneMethods).ToArray());
        var messages = Server.NetworkSentMessages.ToList();
        var add = Assert.Single(messages.OfType<NetworkAddBattleParty>());
        var snapshot = Assert.Single(messages.OfType<NetworkAddInvolvedParties>());
        Assert.Equal(join.Request.RequestId, add.JoinRequestId);
        Assert.True(messages.IndexOf(add) < messages.IndexOf(snapshot));
        Assert.Single(messages.OfType<NetworkJoinBattleReply>());
        return add;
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
