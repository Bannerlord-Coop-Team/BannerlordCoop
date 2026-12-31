using Common.Network;
using Common.Util;
using Coop.Api.Messaging;
using Coop.Core.Client.Services.SiegeEvents.Handlers;
using Coop.Core.Client.Services.SiegeEvents.Messages;
using Coop.Core.Server.Services.SiegeEvents.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.SiegeEvents;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using LiteNetLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameMenus.GameMenuInitializationHandlers;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Checks approval and continuation of siege encounters.</summary>
public partial class PlayerPartySiegeTests : PlayerPartyInteractionTestBase
{
    public PlayerPartySiegeTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void SallyOutConsequence_ApprovedWhileSiegeLeaderPending_OpensSiegeEncounter()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var siege = CreateSyncedSiege();
        var pendingMapEventId = TestEnvironment.CreateRegisteredObject<MapEvent>(MapEventDisabledMethods);

        var capturedEncounter = PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId);
        client.NetworkSentMessages.Clear();

        var captureDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeSallyOutConsequence, captureDisabledMethods);

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        Assert.Equal(playerPartyId, request.AttackerId);
        Assert.Equal(siege.LeaderPartyId, request.DefenderId);
        Assert.Equal(ConversationRestartSource.EncounterManager, request.Source);
        client.Call(() => Assert.Same(capturedEncounter, PlayerEncounter.Current));

        MarkPartyPending(client, pendingMapEventId, siege.LeaderPartyId);

        DeliverConversationApproval(
            client,
            request.AttackerId,
            request.DefenderId,
            request.RequestId,
            request.Source,
            request.ForcePlayerOutFromSettlement,
            AccessTools.Method(
                typeof(DefaultEncounterGameMenuModel),
                nameof(DefaultEncounterGameMenuModel.GetEncounterMenu)));

        AssertApprovedSiegeEncounter(
            client,
            capturedEncounter,
            siege.SettlementId,
            siege.LeaderPartyId);
    }

    [Fact]
    public void SallyOutConsequence_PlayerBesieger_BindsBesiegerWithoutRestartingLeadersEncounter()
    {
        var (client, besiegerClient, defenderPartyId, besiegerPartyId) = CreateTwoPlayerParties();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(besiegerClient, "PlayerTwo");
        SetMainParty(besiegerClient, besiegerPartyId);
        PrepareSiegeStrategiesMenu(besiegerClient);

        var siege = CreateSyncedSiege(GetMobilePartyId(Server, besiegerPartyId));
        PrepareBreakInDefenderEligibility(defenderPartyId, siege.SettlementId, besiegerPartyId);
        var approval = ApproveSallyOut(client, defenderPartyId, siege.SettlementId);
        using var encounterFinishes = new MethodCallRecorder(Priority.First, true,
            AccessTools.Method(typeof(PlayerEncounter), nameof(PlayerEncounter.Finish)));

        // Deliver outside the mock router's flush so the blocking battle start can pump the reply.
        DeliverConversationApproval(
            client,
            approval.AttackerId,
            approval.DefenderId,
            approval.RequestId,
            approval.Source,
            approval.ForcePlayerOutFromSettlement,
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu), new[] { typeof(string) }));

        // The leader's only Finish comes from vanilla RestartPlayerEncounter. The attach callback runs while StartBattle
        // is still binding that encounter, so it must not finish it again.
        Assert.Equal(1, encounterFinishes.CountFor(client));
        var created = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>());
        Assert.Equal(MapEventCreationOutcome.Created, created.Outcome);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(created.MapEventId, out var mapEvent));
            Assert.True(mapEvent.IsSallyOut);
            Assert.NotNull(PlayerEncounter.Current);
            Assert.Same(mapEvent, PlayerEncounter.Current!._mapEvent);
        });
        besiegerClient.Call(() =>
        {
            Assert.True(besiegerClient.ObjectManager.TryGetObject<MapEvent>(created.MapEventId, out var mapEvent));
            Assert.True(mapEvent.IsSallyOut);
            Assert.Same(mapEvent, MobileParty.MainParty.MapEvent);
            Assert.NotNull(PlayerEncounter.Current);
            Assert.Same(mapEvent, PlayerEncounter.Current!._mapEvent);
            Assert.Equal("encounter", Campaign.Current.CurrentMenuContext?.GameMenu?.StringId);
        });
    }

    [Fact]
    public void AttackCamp_DuringWallsAssault_JoinsTheDefendersAndKeepsTheAssault()
    {
        var (_, reliefId, besiegerId, mapEventId) = AttackCampDuringWallsAssault();
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var battle = instance.GetRegisteredObject<MapEvent>(mapEventId);
                Assert.True(battle.IsSiegeAssault);
                Assert.Same(battle.AttackerSide, instance.GetRegisteredObject<PartyBase>(besiegerId).MapEventSide);
                Assert.Same(battle.DefenderSide, instance.GetRegisteredObject<PartyBase>(reliefId).MapEventSide);
                Assert.Null(instance.GetRegisteredObject<PartyBase>(reliefId).MobileParty.CurrentSettlement);
            });
        }
    }

    [Fact]
    public void RefusedFirstDeployment_RemovesOnlyTheRefusedParty()
    {
        var (relief, reliefId, besiegerId, mapEventId) = AttackCampDuringWallsAssault();
        Server.NetworkSentMessages.Clear();
        relief.Call(() => relief.Resolve<INetwork>().SendAll(new NetworkSiegeDeploymentResult(mapEventId, accepted: false)),
            SiegeJoinMethods.Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast))));

        Assert.Equal(reliefId, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>()).PartyId);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var battle = instance.GetRegisteredObject<MapEvent>(mapEventId);
                Assert.Same(battle.AttackerSide, instance.GetRegisteredObject<PartyBase>(besiegerId).MapEventSide);
                var defender = instance.GetRegisteredObject<PartyBase>(reliefId);
                Assert.Null(battle.FindMapEventParty(defender));
                Assert.Null(defender.MapEventSide);
            });
        }
    }

    private IEnumerable<MethodBase> SiegeJoinMethods => MapEventDisabledMethods
        .Append(AccessTools.Method(typeof(DefaultCombatSimulationModel), nameof(DefaultCombatSimulationModel.GetSettlementAdvantage)))
        .Append(AccessTools.Method(typeof(DefaultEncounter), nameof(DefaultEncounter.game_menu_encounter_on_init)));

    [Fact]
    public void SiegeOptions_DuringWallsAssault_OfferTheCampAttackAndCloseTheBreakIn()
    {
        var (relief, _, _) = PrepareWallsAssault();
        relief.Call(() =>
        {
            EnsureEncounterModel();
            Campaign.Current.Models.TroopSacrificeModel = new FixedTroopSacrificeModel(0);
            var behavior = Campaign.Current.GetCampaignBehavior<EncounterGameMenuBehavior>();
            var menu = Campaign.Current.CurrentMenuContext;
            var attack = new MenuCallbackArgs(menu, null);
            var breakIn = new MenuCallbackArgs(menu, null);
            Assert.True(behavior.attack_besieger_side_on_condition(attack));
            Assert.True(attack.IsEnabled);
            Assert.True(behavior.break_in_to_help_defender_side_on_condition(breakIn));
            Assert.False(breakIn.IsEnabled);
            Assert.Equal("str_coop_siege_relief_join", breakIn.Tooltip?.GetID());

            Settlement.CurrentSettlement.CurrentSiegeState = Settlement.SiegeState.InTheLordsHall;
            attack = new MenuCallbackArgs(menu, null);
            breakIn = new MenuCallbackArgs(menu, null);
            Assert.True(behavior.attack_besieger_side_on_condition(attack));
            Assert.False(attack.IsEnabled);
            Assert.Same(JoinEncounterConditionPatch.SiegeBusyTooltip, attack.Tooltip);
            Assert.True(behavior.break_in_to_help_defender_side_on_condition(breakIn));
            Assert.False(breakIn.IsEnabled);
            Assert.Same(JoinEncounterConditionPatch.SiegeBusyTooltip, breakIn.Tooltip);
        }, MapEventDisabledMethods);
    }

    private (EnvironmentInstance relief, string reliefId, string besiegerId) PrepareWallsAssault()
    {
        var (relief, besieger, reliefId, besiegerId) = CreateTwoPlayerParties();
        TestEnvironment.ConnectRegisteredPlayer(relief, "PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(besieger, "PlayerTwo");
        SetMainParty(besieger, besiegerId);
        var siege = CreateSyncedSiege(GetMobilePartyId(Server, besiegerId));
        PrepareBreakInDefenderEligibility(reliefId, siege.SettlementId, besiegerId, menuClient: relief);
        EnableHeadlessEncounterFinish(relief);
        var encounter = PrepareClientSiegeEncounter(relief, reliefId, siege.SettlementId, enterSettlement: false);
        PrepareSiegeStrategiesMenu(relief, "join_siege_event");
        Server.Call(() =>
        {
            var leader = Server.GetRegisteredObject<PartyBase>(besiegerId);
            var town = Server.GetRegisteredObject<Settlement>(siege.SettlementId);
            // CreateSyncedSiege skips both scene initializers. The walls commit needs their engine containers.
            town.SiegeEvent.BesiegerCamp.SiegeEngines = new SiegeEvent.SiegeEnginesContainer(BattleSideEnum.Attacker, null);
            town.SiegeEngines = new SiegeEvent.SiegeEnginesContainer(BattleSideEnum.Defender, null);
            town.SiegeEvent.BesiegerCamp._faction = leader.MapFaction;
            EnsureEncounterModel();
            Server.GetRegisteredObject<PartyBase>(reliefId).MobileParty.Position = town.GatePosition;
            SiegeAssaultEventComponent.CreateSiegeAssaultMapEvent(leader, town.Party);
        }, SiegeAssaultDisabledMethods);

        relief.Call(() =>
        {
            encounter._encounteredParty = relief.GetRegisteredObject<Settlement>(siege.SettlementId).Party;
            Assert.True(PlayerEncounter.EncounteredBattle?.IsSiegeAssault);
            Assert.True(PlayerEncounter.EncounteredBattle.ContainsPlayerParty());
        }, MapEventDisabledMethods);
        return (relief, reliefId, besiegerId);
    }

    private (EnvironmentInstance relief, string reliefId, string besiegerId, string mapEventId) AttackCampDuringWallsAssault()
    {
        var (relief, reliefId, besiegerId) = PrepareWallsAssault();
        relief.NetworkSentMessages.Clear();
        relief.Call(() =>
        {
            var behavior = Campaign.Current.GetCampaignBehavior<EncounterGameMenuBehavior>();
            behavior.game_menu_join_encounter_help_defenders_on_consequence(new MenuCallbackArgs(Campaign.Current.CurrentMenuContext, null));
            Assert.Equal("join_siege_event", Campaign.Current.CurrentMenuContext.GameMenu.StringId);
            Assert.Null(PartyBase.MainParty.MapEventSide);
        }, WithoutNetworkDelivery()
            .Append(AccessTools.Method(typeof(DefaultCombatSimulationModel), nameof(DefaultCombatSimulationModel.GetSettlementAdvantage))));

        var join = Assert.Single(relief.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>());
        Assert.Equal(BattleSideEnum.Defender, join.Side);
        Assert.Empty(relief.NetworkSentMessages.GetMessages<NetworkRequestCampAssault>());
        var methods = SiegeJoinMethods.ToArray();
        Server.Call(() => Server.SimulateMessage(relief.NetPeer, join), methods);
        relief.Call(() =>
        {
            relief.PumpGameThread();
            Assert.Equal("encounter", Campaign.Current.CurrentMenuContext.GameMenu.StringId);
            Assert.Same(PartyBase.MainParty.MapEvent, PlayerEncounter.Battle);
        }, methods);
        return (relief, reliefId, besiegerId, join.MapEventId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JoinContinuingSiege_DuringACampAssault_JoinsTheCampAsDefender(bool keepAlreadyFought)
    {
        var (relief, besieger, reliefId, besiegerId) = CreateTwoPlayerParties();
        TestEnvironment.ConnectRegisteredPlayer(relief, "PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(besieger, "PlayerTwo");
        SetMainParty(relief, reliefId);
        var (_, aiMobileId, aiId) = CreateAiPartyWithRegisteredLeader();
        var siege = CreateSyncedSiege(aiMobileId);
        PrepareBreakInDefenderEligibility(reliefId, siege.SettlementId, aiId);
        if (keepAlreadyFought)
        {
            foreach (var instance in Clients.Prepend(Server))
            {
                instance.Call(() =>
                {
                    var town = instance.GetRegisteredObject<Settlement>(siege.SettlementId);
                    town.CurrentSiegeState = Settlement.SiegeState.InTheLordsHall;
                });
            }
        }
        Server.Call(() =>
        {
            EnsureEncounterModel();
            var leader = Server.GetRegisteredObject<PartyBase>(aiId);
            var party = Server.GetRegisteredObject<PartyBase>(besiegerId);
            var town = Server.GetRegisteredObject<Settlement>(siege.SettlementId);
            party.LeaderHero.Clan = leader.LeaderHero.Clan;
            party.MobileParty.ActualClan = leader.MobileParty.ActualClan;
            party.MobileParty.Position = town.GatePosition;
            Assert.True(town.SiegeEvent.CanPartyJoinSide(party, BattleSideEnum.Attacker));
            Assert.False(town.SiegeEvent.CanPartyJoinSide(party, BattleSideEnum.Defender));
        }, MapEventDisabledMethods);

        relief.Call(() =>
        {
            var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            Campaign.Current.PlayerEncounter = encounter;
            encounter.SetupFields(PartyBase.MainParty, relief.GetRegisteredObject<PartyBase>(aiId));
            Assert.IsType<SiegeOutsideEventComponent>(PlayerEncounter.StartBattle().Component);
        }, MapEventDisabledMethods);

        var joinEncounter = PrepareClientSiegeEncounter(besieger, besiegerId, siege.SettlementId, enterSettlement: false);
        PrepareSiegeStrategiesMenu(besieger, "join_siege_event");
        besieger.NetworkSentMessages.Clear();
        besieger.Call(() =>
        {
            joinEncounter._encounteredParty = besieger.GetRegisteredObject<Settlement>(siege.SettlementId).Party;
            Assert.True(PlayerEncounter.EncounteredBattle.ContainsPlayerParty());
            if (keepAlreadyFought)
                Assert.Equal(Settlement.SiegeState.InTheLordsHall, PlayerEncounter.EncounteredBattle.MapEventSettlement.CurrentSiegeState);
            var behavior = Campaign.Current.GetCampaignBehavior<EncounterGameMenuBehavior>();
            behavior.game_menu_join_siege_event_on_consequence(new MenuCallbackArgs(Campaign.Current.CurrentMenuContext, null));
        }, WithoutNetworkDelivery());

        var join = Assert.Single(besieger.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>());
        Assert.Equal(BattleSideEnum.Defender, join.Side);
        var methods = SiegeJoinMethods.Concat(SiegeCreationDisabledMethods).ToArray();
        Server.Call(() => Server.SimulateMessage(besieger.NetPeer, join), methods);
        besieger.Call(() => besieger.PumpGameThread(), methods);

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var battle = instance.GetRegisteredObject<MapEvent>(join.MapEventId);
                var party = instance.GetRegisteredObject<PartyBase>(besiegerId);
                var camp = instance.GetRegisteredObject<SiegeEvent>(siege.SiegeEventId).BesiegerCamp;
                Assert.Same(battle.AttackerSide, instance.GetRegisteredObject<PartyBase>(reliefId).MapEventSide);
                Assert.Same(battle.DefenderSide, instance.GetRegisteredObject<PartyBase>(aiId).MapEventSide);
                Assert.Same(battle.DefenderSide, party.MapEventSide);
                Assert.Same(camp, party.MobileParty.BesiegerCamp);
            });
        }
    }

    [Theory]
    [InlineData(BattleSideEnum.Defender)]
    [InlineData(BattleSideEnum.Attacker)]
    public void StartBattle_AgainstAiAtSiegeCamp_KeepsTheStartingEncounter(BattleSideEnum playerSide)
    {
        var (client, _, playerId, _) = CreateTwoPlayerParties();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        SetMainParty(client, playerId);
        var (_, aiMobileId, aiId) = CreateAiPartyWithRegisteredLeader();
        var playerAttacks = playerSide == BattleSideEnum.Attacker;
        var reliefId = playerAttacks ? playerId : aiId;
        var siege = CreateSyncedSiege(playerAttacks ? aiMobileId : GetMobilePartyId(Server, playerId));
        PrepareBreakInDefenderEligibility(reliefId, siege.SettlementId, siege.LeaderPartyId);
        Server.Call(EnsureEncounterModel);

        using var finishes = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(PlayerEncounter), nameof(PlayerEncounter.Finish)));
        client.Call(() =>
        {
            var relief = client.GetRegisteredObject<PartyBase>(reliefId);
            var besieger = client.GetRegisteredObject<PartyBase>(siege.LeaderPartyId);
            var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            Campaign.Current.PlayerEncounter = encounter;
            encounter.SetupFields(relief, besieger);

            var battle = PlayerEncounter.StartBattle();

            Assert.Equal(0, finishes.CountFor(client));
            Assert.Same(encounter, PlayerEncounter.Current);
            Assert.NotNull(battle);
            Assert.IsType<SiegeOutsideEventComponent>(battle.Component);
            Assert.Same(relief, battle.AttackerSide.LeaderParty);
            Assert.Same(besieger, battle.DefenderSide.LeaderParty);
            Assert.Same(battle, encounter._mapEvent);
        }, MapEventDisabledMethods);

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestCreateMapEvent>());
        var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>());
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal(MapEventCreationOutcome.Created, reply.Outcome);
    }

    private (EnvironmentInstance relief, EnvironmentInstance besieger, string reliefId, string besiegerId,
        string leaderId, NetworkRequestCampAssault request) RequestCampAttack(string? secondBesieger = null, bool holdRequest = false)
    {
        var (relief, besieger, reliefId, besiegerId) = CreateTwoPlayerParties();
        TestEnvironment.ConnectRegisteredPlayer(relief, "PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(besieger, "PlayerTwo");
        SetMainParty(besieger, besiegerId);
        EnableHeadlessEncounterFinish(besieger);
        PrepareSiegeStrategiesMenu(besieger);
        var leaderId = GetMobilePartyId(Server, besiegerId);
        var siege = CreateSyncedSiege(leaderId);
        if (secondBesieger != null)
        {
            foreach (var instance in Clients.Prepend(Server))
            {
                instance.Call(() =>
                {
                    var camp = instance.GetRegisteredObject<SiegeEvent>(siege.SiegeEventId).BesiegerCamp;
                    var party = instance.GetRegisteredObject<MobileParty>(secondBesieger);
                    Assert.Null(party.AttachedTo);
                    party._besiegerCamp = camp;
                    camp._besiegerParties.Add(party);
                });
            }
        }
        PrepareBreakInDefenderEligibility(reliefId, siege.SettlementId, besiegerId);
        PrepareClientSiegeEncounter(relief, reliefId, siege.SettlementId, enterSettlement: false);
        PrepareSiegeStrategiesMenu(relief, "join_siege_event");
        Server.Call(() =>
        {
            EnsureEncounterModel();
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(siege.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(reliefId, out var party));
            party.MobileParty.Position = settlement.GatePosition;
        });

        relief.NetworkSentMessages.Clear();
        relief.Call(() =>
        {
            var behavior = Campaign.Current.GetCampaignBehavior<EncounterGameMenuBehavior>();
            var args = new MenuCallbackArgs(Campaign.Current.CurrentMenuContext, null);
            behavior.game_menu_join_encounter_help_defenders_on_consequence(args);
        }, WithoutNetworkDelivery());

        var request = Assert.Single(relief.NetworkSentMessages.GetMessages<NetworkRequestCampAssault>());
        Assert.Equal(siege.SiegeEventId, request.SiegeId);
        Server.NetworkSentMessages.Clear();
        if (!holdRequest)
        {
            Server.Call(() => Server.SimulateMessage(relief.NetPeer, request),
                MapEventDisabledMethods.Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast))));
        }
        return (relief, besieger, reliefId, besiegerId, leaderId, request);
    }

    [Fact]
    public void AttackCamp_AnotherReliefPartyAttacksFirst_RejectsThePendingRequest()
    {
        var (relief, _, reliefId, besiegerId, _, request) = RequestCampAttack(holdRequest: true);
        var otherId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        Server.Call(() =>
        {
            var player = Server.GetRegisteredObject<PartyBase>(reliefId).MobileParty;
            var other = Server.GetRegisteredObject<MobileParty>(otherId);
            other.ActualClan = player.ActualClan;
            var besieger = Server.GetRegisteredObject<PartyBase>(besiegerId);
            StartBattleAction.Apply(other.Party, besieger);

            Assert.NotNull(besieger.MapEvent);
            var settlement = Server.GetRegisteredObject<Settlement>(request.SettlementId);
            Assert.True(Server.Resolve<ISiegeBreakOut>().CanJoinDefenders(player, settlement, alreadyEntered: false));
        }, MapEventDisabledMethods.Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast))));

        Server.Call(() => Server.SimulateMessage(relief.NetPeer, request), MapEventDisabledMethods);

        var refusal = Assert.Single(relief.InternalMessages.GetMessages<NetworkCampAssaultDenied>());
        Assert.Equal(CampAssaultDeniedReason.SiegeChanged, refusal.Reason);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.Null(instance.GetRegisteredObject<PartyBase>(reliefId).MapEvent);
                var other = instance.GetRegisteredObject<MobileParty>(otherId);
                var besieger = instance.GetRegisteredObject<PartyBase>(besiegerId);
                Assert.Same(other.Party, Assert.Single(besieger.MapEvent.AttackerSide.Parties).Party);
                Assert.Same(besieger, Assert.Single(besieger.MapEvent.DefenderSide.Parties).Party);
            });
        }
    }

    [Fact]
    public void AttackCamp_WithAnotherBesieger_AddsEachBesiegerToTheDefendersOnce()
    {
        var extra = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var (_, _, reliefId, besiegerId, _, _) = RequestCampAttack(extra);
        var extraId = GetPartyBaseId(Server, extra);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAddBattleParty>(), add => add.PartyId == extraId);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var relief = instance.GetRegisteredObject<PartyBase>(reliefId);
                var battle = relief.MapEvent;
                Assert.Same(relief, Assert.Single(battle.AttackerSide.Parties).Party);
                var defenders = battle.DefenderSide.Parties.Select(p => p.Party).ToArray();
                Assert.Equal(2, defenders.Length);
                Assert.Contains(instance.GetRegisteredObject<PartyBase>(besiegerId), defenders);
                Assert.Contains(instance.GetRegisteredObject<PartyBase>(extraId), defenders);
            });
        }
    }

    [Fact]
    public void AttackCamp_SecondClickAndCompetingWallsAssault_KeepTheFirstBattle()
    {
        var (relief, besieger, reliefId, _, leaderId, request) = RequestCampAttack();
        using var assaults = new MethodCallRecorder(AccessTools.Method(typeof(StartBattleAction),
            nameof(StartBattleAction.ApplyStartAssaultAgainstWalls)));
        Server.Call(() =>
        {
            var settlement = Server.GetRegisteredObject<Settlement>(request.SettlementId);
            var camp = settlement.SiegeEvent.BesiegerCamp;
            var preparations = new SiegeEvent.SiegeEngineConstructionProgress(new SiegeEngineType(), 1f, 100f);
            camp.SiegeEngines = new SiegeEvent.SiegeEnginesContainer(BattleSideEnum.Attacker, preparations);
            Assert.True(camp.IsPreparationComplete);
            Assert.Null(settlement.Party.MapEvent);
            var battle = camp.LeaderParty.MapEvent;
            Assert.NotNull(battle);
            Server.SimulateMessage(relief.NetPeer, request);
            Server.SimulateMessage(besieger.NetPeer, new NetworkRequestSiegeAssault(leaderId, request.SettlementId));
            Assert.Same(battle, camp.LeaderParty.MapEvent);
            Assert.Same(battle, Server.GetRegisteredObject<PartyBase>(reliefId).MapEvent);
        }, MapEventDisabledMethods);
        Assert.Equal(0, assaults.CountFor(Server));

        // The second click reaches a busy camp. Only the requester gets a localized refusal.
        var refusal = Assert.Single(relief.InternalMessages.GetMessages<NetworkCampAssaultDenied>());
        Assert.Equal(CampAssaultDeniedReason.SiegeChanged, refusal.Reason);
        Assert.Single(relief.InternalMessages.GetMessages<ShowLocalizedInformation>(),
            message => message.Text.GetID() == "str_coop_siege_camp_changed");
        Assert.Empty(besieger.InternalMessages.GetMessages<NetworkCampAssaultDenied>());
    }

    [Theory]
    [InlineData(BattleState.AttackerVictory)]
    [InlineData(BattleState.DefenderVictory)]
    [InlineData(BattleState.None)]
    public void AttackCamp_BindsBothPlayersOnceAndReleasesBothEncounters(BattleState result)
    {
        var (relief, _, reliefId, besiegerId, leaderId, _) = RequestCampAttack();

        string? battleId = null;
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(reliefId, out var attacker));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(besiegerId, out var defender));
                var battle = attacker.MapEvent;
                Assert.NotNull(battle);
                Assert.IsType<SiegeOutsideEventComponent>(battle.Component);
                Assert.Equal(BattleSideEnum.Defender, battle.CampSide());
                Assert.True(instance.ObjectManager.TryGetId(battle, out var id));
                battleId ??= id;
                Assert.Equal(battleId, id);
                Assert.Same(attacker, Assert.Single(battle.AttackerSide.Parties).Party);
                Assert.Same(defender, Assert.Single(battle.DefenderSide.Parties).Party);
                Assert.Same(battle, defender.MapEvent);
                if (instance == Server) return;

                Assert.Same(battle, PlayerEncounter.Battle);
                Assert.Equal(instance == relief, PlayerEncounter.PlayerIsAttacker);
                Assert.Equal("encounter", Campaign.Current.CurrentMenuContext?.GameMenu?.StringId);
            });
        }

        // The headless campaign has no prisoner chance tables for regular troops. Heroes can still be captured.
        using var exits = new MethodCallRecorder(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)));
        relief.Call(() =>
        {
            if (result == BattleState.None)
                relief.Resolve<IMessageBroker>().Publish(this, new MapEventFinalizeAttempted(PlayerEncounter.Battle));
            else
                PlayerEncounter.Battle.BattleState = result;
        }, BattleResultDisabledMethods
            .Append(AccessTools.Method(typeof(DefaultBattleRewardModel), nameof(DefaultBattleRewardModel.CanTroopBeTakenPrisoner)))
            .Append(AccessTools.Method(typeof(CultureObject), nameof(CultureObject.HasFeat))));

        // Capturing the last besieger clears the camp on the next tick, after the result commit.
        Server.Call(() => Server.PumpGameThread(), MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(MobileParty), nameof(MobileParty.OnPartyLeftSiegeInternal))));

        var close = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkClosePvpEncounter>());
        Assert.Equal(battleId, close.MapEventId);
        Assert.Contains(reliefId, close.PartyIds);
        Assert.Contains(besiegerId, close.PartyIds);
        foreach (var client in Clients)
        {
            Assert.False(client.ObjectManager.TryGetObject<MapEvent>(battleId!, out _));
            client.Call(() =>
            {
                Assert.Null(MobileParty.MainParty.MapEvent);
                if (result == BattleState.AttackerVictory)
                    Assert.Null(client.GetRegisteredObject<MobileParty>(leaderId).BesiegerCamp);
            });
            if (result == BattleState.None)
            {
                Assert.True(exits.CountFor(client) > 0);
                continue;
            }

            var commit = Assert.Single(client.InternalMessages.GetMessages<NetworkCommitMapEventResults>());
            Assert.Equal(battleId, commit.MapEventId);
            Assert.Equal(client == relief ? BattleSideEnum.Attacker : BattleSideEnum.Defender, commit.PlayerSide);
            Assert.Equal(result == BattleState.AttackerVictory ? BattleSideEnum.Attacker : BattleSideEnum.Defender, commit.WinningSide);
            // The losing party stays on the captivity screen. Only abandonment exits both menus.
            if (commit.PlayerSide != commit.WinningSide)
                client.Call(() => Assert.True(PlayerCaptivity.IsCaptive));
        }
    }

    [Fact]
    public void SallyOutConsequence_CampLeaderLeavesAfterApproval_RejectsBattleCreation()
    {
        var (client, besiegerClient, defenderPartyId, besiegerPartyId) = CreateTwoPlayerParties();
        var besiegerMobilePartyId = GetMobilePartyId(Server, besiegerPartyId);
        var siege = CreateSyncedSiege(besiegerMobilePartyId);
        PrepareBreakInDefenderEligibility(defenderPartyId, siege.SettlementId, besiegerPartyId);
        var remainingPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var approval = ApproveSallyOut(client, defenderPartyId, siege.SettlementId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(besiegerMobilePartyId, out var besieger));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(remainingPartyId, out var remainingParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(siege.SettlementId, out var settlement));
            // A second party keeps the siege alive and takes over as camp leader when the besieger breaks off.
            var camp = besieger.BesiegerCamp;
            remainingParty.ActualClan = besieger.ActualClan;
            remainingParty.LeaderHero._partyBelongedTo = remainingParty;
            remainingParty._besiegerCamp = camp;
            camp._besiegerParties.Add(remainingParty);
            EnsureEncounterModel();

            Server.SimulateMessage(besiegerClient.NetPeer, new NetworkRequestBreakSiege(besiegerMobilePartyId));

            Assert.Null(besieger.SiegeEvent);
            Assert.NotNull(settlement.SiegeEvent);
            Assert.Same(camp.SiegeEvent, settlement.SiegeEvent);
            Assert.Same(remainingParty, camp.LeaderParty);
        },
            // Break the siege on the server only so the defender's client still requests battle against the old camp leader.
            WithoutNetworkDelivery().Concat(SiegeCreationDisabledMethods)
                // Synthetic party visibility has no live campaign feat model.
                .Append(AccessTools.Method(typeof(CultureObject), nameof(CultureObject.HasFeat))));

        // Deliver outside the mock router's flush so the blocking battle start can pump the reply.
        DeliverConversationApproval(
            client,
            approval.AttackerId,
            approval.DefenderId,
            approval.RequestId,
            approval.Source,
            approval.ForcePlayerOutFromSettlement,
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu), new[] { typeof(string) }));

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestCreateMapEvent>());
        var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>());
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.Equal(MapEventCreationOutcome.Rejected, reply.Outcome);

        client.PumpGameThread();
        client.Call(() => Assert.Null(PlayerEncounter.Current), MapEventDisabledMethods);
    }

    private NetworkAllowConversation ApproveSallyOut(EnvironmentInstance client, string defenderPartyId, string settlementId)
    {
        PrepareClientSiegeEncounter(client, defenderPartyId, settlementId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(defenderPartyId, out var defender));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            defender.MobileParty._currentSettlement = settlement;
        });

        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();
        client.Call(InvokeSallyOutConsequence, WithoutNetworkDelivery());
        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        Server.Call(() => Server.SimulateMessage(client.NetPeer, request), WithoutNetworkDelivery());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>());
        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BreakInContinuation_ServerEntryPrecedesApprovalAndOpensPendingSiegeEncounter(bool playerLed)
    {
        var (client, besieger, playerPartyId, leaderId) = CreateTwoPlayerParties();
        var playerMobilePartyId = GetMobilePartyId(Server, playerPartyId);
        if (playerLed) TestEnvironment.ConnectRegisteredPlayer(besieger, "PlayerTwo");
        var siege = CreateSyncedSiege(playerLed ? GetMobilePartyId(Server, leaderId) : null);
        var pendingMapEventId = TestEnvironment.CreateRegisteredObject<MapEvent>(MapEventDisabledMethods);
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        PrepareBreakInDefenderEligibility(
            playerPartyId,
            siege.SettlementId,
            siege.LeaderPartyId);

        var capturedEncounter = PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId,
            enterSettlement: false);
        AddRegularTroops(playerMobilePartyId, 200);
        Server.Call(() => Campaign.Current.Models.TroopSacrificeModel = new FixedTroopSacrificeModel(40));
        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();
        client.Call(() =>
            client.Resolve<ClientSiegeEntryHandler>().BreakInContinuationTimeout = TimeSpan.Zero);

        var captureRequestDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var breakInRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        Assert.Equal(playerMobilePartyId, breakInRequest.PartyId);
        Assert.Equal(siege.SettlementId, breakInRequest.SettlementId);
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        AssertPartyOutsideSettlement(Server, playerMobilePartyId);
        foreach (var syncedClient in Clients)
            AssertPartyOutsideSettlement(syncedClient, playerMobilePartyId);
        LocationEncounter? stagedLocationEncounter = null;
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(
                siege.SettlementId,
                out var settlement));
            stagedLocationEncounter = PlayerEncounter.LocationEncounter;
            Assert.NotNull(stagedLocationEncounter);
            Assert.Same(settlement, stagedLocationEncounter!.Settlement);
        });

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkBreakInContinuationApproved(
                "stale-break-in-request",
                siege.SettlementId,
                approved: true));
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        AssertPartyOutsideSettlement(client, playerMobilePartyId);
        client.Call(() => Assert.Same(stagedLocationEncounter, PlayerEncounter.LocationEncounter));

        client.NetworkSentMessages.Clear();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var firstRequestId = breakInRequest.RequestId;
        breakInRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        Assert.NotEqual(firstRequestId, breakInRequest.RequestId);
        client.Call(() =>
        {
            stagedLocationEncounter = PlayerEncounter.LocationEncounter;
            Assert.NotNull(stagedLocationEncounter);
        });

        using (new ReliableMessageDeliveryBlocker<NetworkBreakInContinuationApproved>())
        {
            Server.Call(
                () =>
                {
                    Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                        playerMobilePartyId,
                        out var playerParty));
                    Assert.True(Server.ObjectManager.TryGetObject<Settlement>(
                        siege.SettlementId,
                        out var settlement));
                    Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(
                        siege.LeaderPartyId,
                        out var siegeLeaderParty));

                    VillageHostileFactionStanceHelper.ApplyWarStance(
                        siegeLeaderParty.MapFaction,
                        playerParty.MapFaction);
                    Assert.True(playerParty.IsActive);
                    Assert.Null(playerParty.CurrentSettlement);
                    Assert.Null(playerParty.BesiegerCamp);
                    Assert.Null(playerParty.Party.MapEventSide);
                    Assert.NotNull(settlement.SiegeEvent);
                    Assert.True(settlement.SiegeEvent.CanPartyJoinSide(
                        playerParty.Party,
                        BattleSideEnum.Defender));

                    PayBreakIn(client, playerParty, settlement);
                    Server.SimulateMessage(client.NetPeer, breakInRequest);
                },
                MapEventDisabledMethods);
        }

        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBreakInResult>()).Approved);
        var settlementEntry = Assert.Single(
            Server.NetworkSentMessages.GetMessages<NetworkPartyEnterSettlement>());
        Assert.Equal(
            Server.GetHandle<MobileParty>(playerMobilePartyId),
            settlementEntry.PartyId);
        Assert.Equal(
            Server.GetHandle<Settlement>(siege.SettlementId),
            settlementEntry.SettlementId);
        var breakInApproval = Assert.Single(
            Server.NetworkSentMessages.GetMessages<NetworkBreakInContinuationApproved>());
        Assert.Equal(breakInRequest.RequestId, breakInApproval.RequestId);
        Assert.True(breakInApproval.Approved);
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        AssertPartyEnteredSettlement(Server, playerMobilePartyId, siege.SettlementId);
        foreach (var syncedClient in Clients)
            AssertPartyEnteredSettlement(syncedClient, playerMobilePartyId, siege.SettlementId);
        client.Call(() =>
        {
            Assert.Same(capturedEncounter, PlayerEncounter.Current);
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(
                siege.SettlementId,
                out var settlement));
            Assert.Same(settlement, PlayerEncounter.EncounterSettlement);
            Assert.NotNull(Campaign.Current.GetCampaignBehavior<EncounterGameMenuBehavior>());
        });

        client.NetworkSentMessages.Clear();

        var captureContinuationDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .Append(AccessTools.Method(typeof(PlayerSiege), nameof(PlayerSiege.StartSiegePreparation)))
            .ToList();
        client.Call(
            () => client.SimulateMessage(Server.NetPeer, breakInApproval),
            captureContinuationDisabledMethods);

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        Assert.Equal(siege.LeaderPartyId, request.AttackerId);
        Assert.Equal(playerPartyId, request.DefenderId);
        Assert.Equal(ConversationRestartSource.PlayerEncounter, request.Source);
        client.Call(() => Assert.Same(capturedEncounter, PlayerEncounter.Current));

        if (playerLed)
        {
            Server.Call(() => Server.SimulateMessage(client.NetPeer, request), WithoutNetworkDelivery());
            Assert.Equal(request.RequestId, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>()).RequestId);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
        }

        MarkPartyPending(client, pendingMapEventId, siege.LeaderPartyId);

        DeliverConversationApproval(
            client,
            request.AttackerId,
            request.DefenderId,
            request.RequestId,
            request.Source,
            request.ForcePlayerOutFromSettlement);

        AssertApprovedSiegeEncounter(
            client,
            capturedEncounter,
            siege.SettlementId,
            siege.LeaderPartyId);
    }

    [Fact]
    public void BreakInContinuation_PendingRequestSuppressesDuplicateAttempt()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var siege = CreateSyncedSiege();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        PrepareBreakInDefenderEligibility(
            playerPartyId,
            siege.SettlementId,
            siege.LeaderPartyId);
        PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId,
            enterSettlement: false);
        client.Call(() =>
            client.Resolve<ClientSiegeEntryHandler>().BreakInContinuationTimeout = TimeSpan.FromMinutes(1));
        client.NetworkSentMessages.Clear();

        var captureRequestDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var request = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        LocationEncounter? stagedLocationEncounter = null;
        client.Call(() => stagedLocationEncounter = PlayerEncounter.LocationEncounter);
        Assert.NotNull(stagedLocationEncounter);

        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var retainedRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        Assert.Equal(request.RequestId, retainedRequest.RequestId);
        client.Call(() => Assert.Same(stagedLocationEncounter, PlayerEncounter.LocationEncounter));
    }

    [Fact]
    public void BreakInContinuation_TimedOutRequestRetriesAndIgnoresStaleApproval()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var siege = CreateSyncedSiege();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        PrepareBreakInDefenderEligibility(
            playerPartyId,
            siege.SettlementId,
            siege.LeaderPartyId);
        PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId,
            enterSettlement: false);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(siege.LeaderPartyId, out var siegeLeaderParty));
                Assert.NotNull(playerParty.MobileParty);
                Assert.NotNull(siegeLeaderParty.MobileParty);

                using (new AllowedThread())
                {
                    playerParty.MobileParty.SetMoveEngageParty(
                        siegeLeaderParty.MobileParty,
                        MobileParty.NavigationType.Default);
                }

                Assert.Equal(AiBehavior.EngageParty, playerParty.MobileParty.DefaultBehavior);
            }, MapEventDisabledMethods);
        }
        client.Call(() =>
            client.Resolve<ClientSiegeEntryHandler>().BreakInContinuationTimeout = TimeSpan.Zero);
        client.NetworkSentMessages.Clear();
        LocationEncounter? previousLocationEncounter = null;
        client.Call(() => previousLocationEncounter = PlayerEncounter.LocationEncounter);
        Assert.Null(previousLocationEncounter);

        var captureRequestDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var firstRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        LocationEncounter? firstStagedLocationEncounter = null;
        client.Call(() => firstStagedLocationEncounter = PlayerEncounter.LocationEncounter);
        Assert.NotNull(firstStagedLocationEncounter);

        client.NetworkSentMessages.Clear();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var replacementRequest = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        Assert.NotEqual(firstRequest.RequestId, replacementRequest.RequestId);
        LocationEncounter? replacementLocationEncounter = null;
        client.Call(() => replacementLocationEncounter = PlayerEncounter.LocationEncounter);
        Assert.NotNull(replacementLocationEncounter);

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkBreakInContinuationApproved(
                firstRequest.RequestId,
                firstRequest.SettlementId,
                approved: false));
        client.Call(() => Assert.Same(replacementLocationEncounter, PlayerEncounter.LocationEncounter));

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkBreakInContinuationApproved(
                replacementRequest.RequestId,
                replacementRequest.SettlementId,
                approved: false));
        client.Call(() =>
        {
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(PlayerEncounter.LocationEncounter);
        });
        TestEnvironment.FlushCoalescer();
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));
                Assert.NotNull(playerParty.MobileParty);
                Assert.Equal(AiBehavior.Hold, playerParty.MobileParty.DefaultBehavior);
                Assert.Null(playerParty.MobileParty.TargetParty);
            });
        }
    }

    [Fact]
    public void BreakInContinuation_HandlerDisposedBeforeApproval_RestoresLocationEncounter()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var siege = CreateSyncedSiege();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        PrepareBreakInDefenderEligibility(
            playerPartyId,
            siege.SettlementId,
            siege.LeaderPartyId);
        PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId,
            enterSettlement: false);
        client.NetworkSentMessages.Clear();
        LocationEncounter? previousLocationEncounter = null;
        client.Call(() => previousLocationEncounter = PlayerEncounter.LocationEncounter);

        var captureRequestDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        client.Call(() =>
        {
            Assert.NotSame(previousLocationEncounter, PlayerEncounter.LocationEncounter);
            client.Resolve<ClientSiegeEntryHandler>().Dispose();
            Assert.Same(previousLocationEncounter, PlayerEncounter.LocationEncounter);
        });
    }

    [Fact]
    public void BreakInContinuation_ApprovedAfterEncounterChanges_PreservesEnteredLocation()
    {
        var (client, _, playerPartyId, _) = CreateTwoPlayerParties();
        var playerMobilePartyId = GetMobilePartyId(Server, playerPartyId);
        var siege = CreateSyncedSiege();
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        PrepareBreakInDefenderEligibility(
            playerPartyId,
            siege.SettlementId,
            siege.LeaderPartyId);
        PrepareClientSiegeEncounter(
            client,
            playerPartyId,
            siege.SettlementId,
            enterSettlement: false);
        client.NetworkSentMessages.Clear();

        var captureRequestDisabledMethods = MapEventDisabledMethods
            .Append(GetNetworkRoutingMethod())
            .ToList();
        client.Call(InvokeBreakInContinuation, captureRequestDisabledMethods);

        var request = Assert.Single(
            client.NetworkSentMessages.GetMessages<NetworkRequestBreakInContinuation>());
        LocationEncounter? stagedLocationEncounter = null;
        client.Call(() =>
        {
            stagedLocationEncounter = PlayerEncounter.LocationEncounter;
            Assert.NotNull(stagedLocationEncounter);
        });

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkPartyEnterSettlement(
                client.GetHandle<Settlement>(siege.SettlementId),
                client.GetHandle<MobileParty>(playerMobilePartyId)));
        AssertPartyEnteredSettlement(client, playerMobilePartyId, siege.SettlementId);

        PlayerEncounter? changedEncounter = null;
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(
                siege.SettlementId,
                out var settlement));
            changedEncounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            changedEncounter.EncounterSettlementAux = settlement;
            Campaign.Current.PlayerEncounter = changedEncounter;
        });

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkBreakInContinuationApproved(
                request.RequestId,
                request.SettlementId,
                approved: true));

        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestConversation>());
        AssertPartyEnteredSettlement(client, playerMobilePartyId, siege.SettlementId);
        client.Call(() =>
        {
            Assert.Same(changedEncounter, PlayerEncounter.Current);
            Assert.Same(stagedLocationEncounter, PlayerEncounter.LocationEncounter);
        });
    }

    private static void PrepareSiegeStrategiesMenu(EnvironmentInstance client, string menuId = "menu_siege_strategies")
    {
        client.Call(() =>
        {
            var starter = new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager);
            starter.AddGameMenu(menuId, "Siege strategies", _ => { });
            starter.AddGameMenu("encounter", "Encounter", _ => { });

            var state = Game.Current.GameStateManager.CreateState<MapState>();
            state._menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            state._menuContext.GameMenu = Campaign.Current.GameMenuManager.GetGameMenu(menuId);
            Game.Current.GameStateManager._gameStates.Add(state);
        });
    }

    private PlayerEncounter PrepareClientSiegeEncounter(
        EnvironmentInstance client,
        string playerPartyId,
        string settlementId,
        bool enterSettlement = true)
    {
        SetMainParty(client, playerPartyId);
        EnableHeadlessEncounterFinish(client);

        PlayerEncounter? encounter = null;
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.NotNull(playerParty.MobileParty);

            using (new AllowedThread())
            {
                if (enterSettlement)
                    playerParty.MobileParty._currentSettlement = settlement;
                else
                    playerParty.MobileParty._currentSettlement = null;
                Hero.MainHero._partyBelongedTo = playerParty.MobileParty;
            }

            if (Campaign.Current.GetCampaignBehavior<EncounterGameMenuBehavior>() == null)
            {
                Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(
                    new CampaignBehaviorBase[] { new EncounterGameMenuBehavior() }));
            }

            encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            encounter.EncounterSettlementAux = settlement;
            Campaign.Current.PlayerEncounter = encounter;

            if (enterSettlement)
            {
                Assert.Same(settlement, Settlement.CurrentSettlement);
                Assert.Same(settlement, Hero.MainHero.CurrentSettlement);
                Assert.Same(settlement.SiegeEvent, PlayerSiege.PlayerSiegeEvent);
            }
            else
            {
                Assert.Null(playerParty.MobileParty.CurrentSettlement);
                Assert.Null(Hero.MainHero.CurrentSettlement);
                Assert.Same(settlement, PlayerEncounter.EncounterSettlement);
            }
        }, MapEventDisabledMethods);

        Assert.NotNull(encounter);
        return encounter!;
    }

    private void PrepareBreakInDefenderEligibility(
        string playerPartyId,
        string settlementId,
        string siegeLeaderPartyId,
        EnvironmentInstance? menuClient = null)
    {
        var defenderClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var attackerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();

        void SetEligibility(EnvironmentInstance instance)
        {
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(playerPartyId, out var playerParty));
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(siegeLeaderPartyId, out var siegeLeaderParty));
            Assert.True(instance.ObjectManager.TryGetObject<Clan>(defenderClanId, out var defenderClan));
            Assert.True(instance.ObjectManager.TryGetObject<Clan>(attackerClanId, out var attackerClan));
            Assert.True(instance.ObjectManager.TryGetObject<Town>(townId, out var town));
            Assert.NotNull(playerParty.MobileParty);
            Assert.NotNull(siegeLeaderParty.MobileParty);

            // Two zero ids make the reverse lookup use a different key for the same war.
            defenderClan.Id = new MBGUID(1);
            attackerClan.Id = new MBGUID(2);
            playerParty.LeaderHero.Clan = defenderClan;
            playerParty.MobileParty.ActualClan = defenderClan;
            // CanPartyJoinSide checks the war stance of every besieger.
            foreach (var besieger in settlement.SiegeEvent.BesiegerCamp.GetInvolvedPartiesForEventType())
            {
                besieger.LeaderHero.Clan = attackerClan;
                besieger.MobileParty.ActualClan = attackerClan;
            }
            SetupFief(settlement, town, playerParty);
            VillageHostileFactionStanceHelper.ApplyWarStance(
                siegeLeaderParty.MapFaction,
                playerParty.MapFaction);

            Assert.True(settlement.SiegeEvent.CanPartyJoinSide(
                playerParty,
                BattleSideEnum.Defender));
        }

        Server.Call(() => SetEligibility(Server), MapEventDisabledMethods);

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(
                    playerPartyId,
                    out var playerParty));
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(
                    settlementId,
                    out var settlement));
                Assert.True(instance.ObjectManager.TryGetObject<Town>(
                    townId,
                    out var town));
                Assert.NotNull(playerParty.MobileParty);
                using (new AllowedThread())
                {
                    if (instance == menuClient)
                    {
                        SetEligibility(instance);
                        var camp = settlement.SiegeEvent.BesiegerCamp;
                        camp._faction = camp.LeaderParty.MapFaction;
                    }
                    else
                    {
                        settlement.Town = town;
                        settlement.SetSettlementComponent(town);
                    }
                    playerParty.MobileParty._currentSettlement = null;
                }
            });
        }
    }

    private static void AssertPartyOutsideSettlement(
        EnvironmentInstance instance,
        string playerMobilePartyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(
                playerMobilePartyId,
                out var playerParty));
            Assert.Null(playerParty.CurrentSettlement);
        });
    }

    private static void AssertPartyEnteredSettlement(
        EnvironmentInstance instance,
        string playerMobilePartyId,
        string settlementId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(
                playerMobilePartyId,
                out var playerParty));
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(
                settlementId,
                out var settlement));
            Assert.Same(settlement, playerParty.CurrentSettlement);
        });
    }

    private void MarkPartyPending(
        EnvironmentInstance client,
        string mapEventId,
        string partyId)
    {
        client.SimulateMessage(
            Server.NetPeer,
            new NetworkMapEventPartyPending(mapEventId, partyId));

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));
            Assert.True(client.Resolve<IMapEventInitializationBarrier>().IsPartyPending(party));
            Assert.False(PendingMapEventPartyMovementPatch.CanAdvancePosition(party));
        });
    }

    private static void InvokeSallyOutConsequence()
    {
        var method = AccessTools.Method(typeof(EncounterGameMenuBehavior), "sally_out_consequence");
        Assert.NotNull(method);

        var behavior = ObjectHelper.SkipConstructor<EncounterGameMenuBehavior>();
        method.Invoke(behavior, Array.Empty<object>());
    }

    private static void InvokeBreakInContinuation()
    {
        var method = AccessTools.Method(
            typeof(EncounterGameMenuBehavior),
            "break_in_debrief_continue_on_consequence");
        Assert.NotNull(method);

        var behavior = ObjectHelper.SkipConstructor<EncounterGameMenuBehavior>();
        method.Invoke(behavior, new object?[] { null });
    }

    private void AssertApprovedSiegeEncounter(
        EnvironmentInstance client,
        PlayerEncounter capturedEncounter,
        string settlementId,
        string leaderPartyId)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(leaderPartyId, out var leaderParty));

            Assert.NotSame(capturedEncounter, PlayerEncounter.Current);
            Assert.Same(leaderParty, PlayerEncounter.EncounteredParty);
            Assert.Same(settlement, PlayerEncounter.EncounterSettlement);
            Assert.False(PendingMapEventPartyMovementPatch.CanAdvancePosition(leaderParty));
        }, MapEventDisabledMethods);
    }
}
