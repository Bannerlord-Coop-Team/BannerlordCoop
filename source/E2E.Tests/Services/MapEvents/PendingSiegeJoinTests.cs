using Common.Util;
using Coop.Core.Client.Services.SiegeEvents.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Registry.Auto;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEventSides.Messages;
using HarmonyLib;
using Missions.Battles;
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
public class PendingSiegeJoinTests : MapEventTestBase
{
    // Native default menu callbacks need scene and culture data. The behavior's actual campaign callbacks still run.
    private static readonly MethodBase[] SceneMethods =
    {
        AccessTools.Method(typeof(DefaultEncounter), nameof(DefaultEncounter.game_menu_encounter_on_init)),
        AccessTools.Method(typeof(DefaultEncounter), nameof(DefaultEncounter.game_menu_join_siege_event_on_init)),
    };

    public PendingSiegeJoinTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void SiegeJoin_WhileAttachmentIsPending_BlocksJoinAndLeaveUntilTheServerAddsTheParty()
    {
        var join = BeginJoin();

        join.Client.Call(() =>
        {
            var context = Campaign.Current.CurrentMenuContext;
            Assert.Equal("join_siege_event", context.GameMenu.StringId);
            Assert.Null(PartyBase.MainParty.MapEventSide);
            var siegeJoin = context.GameMenu.MenuOptions.Single(option => option.IdString == "join_siege_event");
            var args = new MenuCallbackArgs(context, siegeJoin.Text);
            siegeJoin.OnCondition(args);

            Assert.False(args.IsEnabled);
            Assert.Equal(JoinEncounterConditionPatch.PendingJoinTooltip.ToString(), args.Tooltip?.ToString());
            Assert.Null(Campaign.Current.GameMenuManager.GetLeaveMenuOption(context));
        });

        Approve(join);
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
    public void SiegeJoin_BeforeTheFirstMission_RefusedExteriorRetryKeepsTheBesiegerInTheCamp()
    {
        var join = BeginJoin();
        Approve(join);

        join.Client.Call(() =>
        {
            var controller = join.Client.Resolve<CoopBattleController>();
            var id = join.Request.MapEventId;
            Assert.True(controller.Session.TryBegin(id));
            var defenders = new CoopTroopSupplier(id, BattleSideEnum.Defender, join.Client.ObjectManager, null!);
            var attackers = new CoopTroopSupplier(id, BattleSideEnum.Attacker, join.Client.ObjectManager, null!);
            var relief = new SiegeReliefDeployment(defenders, attackers, BattleSideEnum.Attacker, isLateJoin: false,
                controller.PendingAttackerPositions);
            void SetReserve(bool outside)
            {
                var party = new PartyReserve(join.MobilePartyId, 0, Array.Empty<TroopReserveEntry>(),
                    isReceiverPlayerParty: true, deployOutside: outside);
                attackers.SetReserve(new[] { party }, 0, 1, 100);
            }

            SetReserve(false);
            Assert.Equal(SiegeEntryResult.Entered, controller.SiegeDeployment.TryEnter(relief, deadlinePassed: false));
            SetReserve(true);
            Assert.True(relief.EnterOutside);
            controller.SiegeDeployment.ReportRefused(relief);
        });
        Assert.Equal(new[] { true, false }, join.Client.NetworkSentMessages
            .GetMessages<NetworkSiegeDeploymentResult>().Select(result => result.Accepted));
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(join.MobilePartyId);
            var battle = Server.GetRegisteredObject<MapEvent>(join.Request.MapEventId);
            Assert.Same(battle.AttackerSide, party.Party.MapEventSide);
            Assert.Same(battle.MapEventSettlement.SiegeEvent.BesiegerCamp, party.BesiegerCamp);
        });
    }

    private void Approve(PendingJoin join)
    {
        Server.NetworkSentMessages.Clear();
        Server.Call(() => Server.SimulateMessage(join.Client.NetPeer, join.Request), SceneMethods);
        join.Client.Call(() => join.Client.PumpGameThread(), WithoutNetworkDelivery().Concat(SceneMethods).ToArray());

        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);
    }

    [Fact]
    public void SiegeJoin_DeadlineBeforeAttach_LeavesTheAttackerInsideTheSettlement()
    {
        var join = BeginJoin();

        Server.NetworkSentMessages.Clear();
        Server.InternalMessages.Clear();
        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(join.Request.MapEventId);
            var party = Server.GetRegisteredObject<MobileParty>(join.MobilePartyId);
            var settlement = Assert.IsType<Settlement>(mapEvent.MapEventSettlement);
            party.CurrentSettlement = settlement;
            Assert.Same(settlement, party.CurrentSettlement);

            // Stall validation so the poller rejects before the siege exit and attach.
            ServerPoller.ReceiveHeldOn<NetworkRequestJoinBattle, BattleJoinAccepted>(
                Server, join.Client.NetPeer, join.Request).AssertTimedOut();

            Assert.Same(settlement, party.CurrentSettlement);
            Assert.Null(party.MapEvent);
        }, SceneMethods);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAddBattleParty>());
        var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>());
        Assert.Equal(join.Request.RequestId, reply.RequestId);
        Assert.False(reply.Accepted);
        // The reservation taken before the deadline won must be released.
        var reserved = Assert.Single(Server.InternalMessages.GetMessages<BattleJoinAccepted>());
        var released = Assert.Single(Server.InternalMessages.GetMessages<BattleJoinCancelled>());
        Assert.Equal(reserved.ReservationId, released.ReservationId);
    }

    [Fact]
    public void JoinContinuingSiege_AfterAiReliefAttacksTheCamp_StillJoinsTheBesiegers()
    {
        var join = BeginJoin(withAiRelief: true);
        Server.Call(() => Server.SimulateMessage(join.Client.NetPeer, join.Request), SceneMethods);
        join.Client.Call(() =>
        {
            join.Client.PumpGameThread();
            var battle = join.Client.GetRegisteredObject<MapEvent>(join.Request.MapEventId);
            Assert.Same(battle.AttackerSide, PartyBase.MainParty.MapEventSide);
            Assert.Same(battle.MapEventSettlement.SiegeEvent.BesiegerCamp, MobileParty.MainParty.BesiegerCamp);
            Assert.Equal("encounter", Campaign.Current.CurrentMenuContext.GameMenu.StringId);
        }, WithoutNetworkDelivery().Concat(SceneMethods).ToArray());
    }

    private PendingJoin BeginJoin(bool withAiRelief = false)
    {
        var client = Clients.First();
        var (mapEventId, settlementId) = CreateSiegeJoinBattle(withAiRelief);
        var (_, partyId) = CreatePlayerHeroParty("PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId);
            Campaign.Current.MapStateData ??= new MapStateData();
            var mapEvent = client.GetRegisteredObject<MapEvent>(mapEventId);
            Assert.Equal(withAiRelief ? MapEvent.BattleTypes.SiegeOutside : MapEvent.BattleTypes.Siege, mapEvent.EventType);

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
        var starter = AddVanillaMenu(behavior, "join_siege_event",
            ("join_siege_event", "Join siege", false),
            ("join_encounter_leave", "Don't get involved.", true));
        starter.AddGameMenu("encounter", "Encounter", behavior.game_menu_encounter_on_init);
        starter.AddGameMenuOption("encounter", "leave", "Leave",
            behavior.game_menu_encounter_leave_on_condition, behavior.game_menu_encounter_leave_on_consequence, isLeave: true);
    }

    /// <summary>The client's pending request and the corresponding campaign objects.</summary>
    private sealed record PendingJoin(EnvironmentInstance Client, string MobilePartyId, NetworkRequestJoinBattle Request);

    private (string MapEventId, string SettlementId) CreateSiegeJoinBattle(bool withAiRelief)
    {
        // Start the native battle with its leaders. The harness has no campaign to search for other siege parties.
        var componentType = typeof(SiegeAssaultEventComponent);
        var disabledMethods = MapEventDisabledMethods
            .Concat(SiegeCreationDisabledMethods)
            .Append(AccessTools.Method(typeof(CultureObject), nameof(CultureObject.HasFeat)))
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
            if (withAiRelief)
            {
                GameObjectCreator.CreateInitializedObject<MobileParty>().Party.MapEventSide = mapEvent.DefenderSide;
                Assert.Equal(MapEvent.BattleTypes.SiegeOutside, mapEvent.EventType);
            }
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            Assert.True(Server.ObjectManager.TryGetId(settlement, out settlementId));
        }, disabledMethods);

        return (Assert.IsType<string>(mapEventId), Assert.IsType<string>(settlementId));
    }
}
