using Common.Messaging;
using Common.Network.Messages;
using Common.Util;
using Coop.Core.Client.Services.SiegeEvents.Messages;
using Coop.Core.Server.Services.SiegeEvents.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Tests.Utils;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.SiegeEvents.Interfaces;
using GameInterface.Services.SiegeEvents.Messages;
using GameInterface.Services.SiegeEvents.Patches;
using HarmonyLib;
using Helpers;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.SiegeEvents;

public class SiegeDisconnectTests : SiegeTestBase
{
    public SiegeDisconnectTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void SiegeLeaderDisconnects_PreservesAttachedFollowerAndLaterSnapshot()
    {
        var disconnectedClient = Clients.First();
        var (_, disconnectedPartyId) = CreatePlayerHeroParty("SiegeLeader");
        var (_, remainingPartyId) = CreatePlayerHeroParty("SiegeMember");
        var siege = SetupSiege(disconnectedPartyId, remainingPartyId);
        AttachFollower(disconnectedPartyId, remainingPartyId);

        DisconnectPlayer(disconnectedClient, "SiegeLeader");

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(disconnectedPartyId, out var disconnectedParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(remainingPartyId, out var remainingParty));
            Assert.True(Server.ObjectManager.TryGetObject<BesiegerCamp>(siege.CampId, out var camp));

            Assert.Null(disconnectedParty.BesiegerCamp);
            Assert.False(disconnectedParty.IsActive);
            Assert.Same(camp, remainingParty.BesiegerCamp);
            Assert.Same(remainingParty, camp.LeaderParty);
            Assert.Equal(new[] { remainingParty }, camp._besiegerParties);
            Assert.True(Server.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out _));
        });

        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(disconnectedPartyId, out var disconnectedParty));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(remainingPartyId, out var remainingParty));
                Assert.True(client.ObjectManager.TryGetObject<BesiegerCamp>(siege.CampId, out var camp));

                Assert.Null(disconnectedParty.BesiegerCamp);
                Assert.Same(camp, remainingParty.BesiegerCamp);
                Assert.Same(remainingParty, camp.LeaderParty);
                Assert.Equal(new[] { remainingParty }, camp._besiegerParties);
            });
        }

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeEnded>());

        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            Campaign.Current.MainParty = null;
            Assert.Null(MobileParty.MainParty);
            Assert.True(Server.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out var siegeEvent));
            siegeEvent.FinalizeSiegeEvent();
        });

        var prompt = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeEnded>());
        Assert.Equal(remainingPartyId, prompt.LeaderPartyId);
        Assert.Equal(new[] { remainingPartyId }, prompt.AttackerPartyIds);
        Assert.Empty(prompt.DefenderPartyIds);

        Server.PumpGameThread();
    }

    [Fact]
    public void SoleSiegeLeaderDisconnects_FinalizesEmptyCampWithLeaderRoleSnapshot()
    {
        var disconnectedClient = Clients.First();
        var (_, disconnectedPartyId) = CreatePlayerHeroParty("SoleSiegeLeader");
        var siege = SetupSiege(disconnectedPartyId);

        Server.Call(() =>
        {
            Campaign.Current.MainParty = null;
            Assert.Null(MobileParty.MainParty);
        });
        DisconnectPlayer(disconnectedClient, "SoleSiegeLeader");

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(disconnectedPartyId, out var party));
            Assert.Null(party.BesiegerCamp);
            Assert.False(party.IsActive);
            Assert.False(Server.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out _));
        });

        foreach (var client in Clients)
        {
            AssertBesiegerCamp(client, disconnectedPartyId, expectCamp: false);
            Assert.False(client.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out _));
        }

        var prompt = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeEnded>());
        Assert.Equal(disconnectedPartyId, prompt.LeaderPartyId);
        Assert.Empty(prompt.AttackerPartyIds);
        Assert.Empty(prompt.DefenderPartyIds);

        Server.PumpGameThread();
    }

    [Fact]
    public void SiegePlayerDisconnectsDuringBattle_ClearsCampWhenBattleFinalizesBeforeParking()
    {
        var disconnectedClient = Clients.First();
        var (_, disconnectedPartyId) = CreatePlayerHeroParty("SiegeBattlePlayer");
        var siege = SetupSiege(disconnectedPartyId);
        var mapEvent = CreateServerMapEvent();

        JoinPartyToMapEvent(disconnectedPartyId, mapEvent.MapEventId);
        DisconnectPlayer(disconnectedClient, "SiegeBattlePlayer");

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(disconnectedPartyId, out var party));
            Assert.NotNull(party.MapEvent);
            Assert.NotNull(party.BesiegerCamp);
            Assert.True(party.IsActive);
        });

        DestroyServerMapEvent(mapEvent.MapEventId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(disconnectedPartyId, out var party));
            Assert.Null(party.MapEvent);
            Assert.Null(party.BesiegerCamp);
            Assert.False(party.IsActive);
            Assert.False(Server.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out _));
        });

        foreach (var client in Clients)
        {
            AssertBesiegerCamp(client, disconnectedPartyId, expectCamp: false);
            Assert.False(client.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out _));
        }

        Server.PumpGameThread();
    }

    [Fact]
    public void SiegeLeaderAloneOnBattleSideDisconnects_HandsCampToRemainingPartyWhenItsRemovalEndsTheBattle()
    {
        var disconnectedClient = Clients.First();
        var mapEvent = CreateServerMapEvent();
        var disconnectedPartyId = mapEvent.AttackerPartyId;
        RegisterAsPlayerParty("SiegeBattleLeader", TestEnvironment.CreateRegisteredObject<Hero>(), disconnectedPartyId);
        var (_, remainingPartyId) = CreatePlayerHeroParty("SiegeMember");
        var siege = SetupSiege(disconnectedPartyId, remainingPartyId);
        Server.Call(() => Server.GetRegisteredObject<MobileParty>(disconnectedPartyId).IsActive = true);

        DisconnectPlayer(disconnectedClient, "SiegeBattleLeader");

        // The leader is alone on its battle side, so its own removal finalizes the battle
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(disconnectedPartyId);
            Assert.True(party.IsActive);
            party.Party.MapEventSide = null;
        }, MapEventDisabledMethods);
        Server.PumpGameThread();
        foreach (var client in Clients)
            client.PumpGameThread();

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                var name = instance == Server ? "server" : "client";
                var disconnectedParty = instance.GetRegisteredObject<MobileParty>(disconnectedPartyId);
                var remainingParty = instance.GetRegisteredObject<MobileParty>(remainingPartyId);
                var camp = instance.GetRegisteredObject<BesiegerCamp>(siege.CampId);

                Assert.True(camp.LeaderParty == remainingParty, $"{name}: camp led by {camp.LeaderParty?.StringId}");
                Assert.Equal(new[] { remainingParty }, camp._besiegerParties);
                Assert.Null(disconnectedParty.BesiegerCamp);
                Assert.False(disconnectedParty.IsActive, $"{name}: disconnected party still active");
            });
        }
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 1)]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 0)]
    public void BreakSiegeRequest_WithNoCampDuringAssault_LeavesBattleAndHonorsMenuContinuation(
        bool finishLocalMenus,
        bool hasPlayerEncounter,
        int expectedCleanupCalls)
    {
        var requestingClient = Clients.First();
        var (_, partyId) = CreatePlayerHeroParty("SiegeAssaultPlayer");
        var mapEvent = CreateServerMapEvent();

        JoinPartyToMapEvent(partyId, mapEvent.MapEventId);
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(mapEvent.MapEventId, out var activeMapEvent));
                activeMapEvent.SetBattleType(MapEvent.BattleTypes.Siege);
            });
        }
        ConfigureStaleSiegeMenu(
            requestingClient,
            partyId,
            mapEvent.MapEventId,
            hasPlayerEncounter);

        using var menuExit = new MethodCallRecorder(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)));
        using var menuSwitch = new MethodCallRecorder(
            AccessTools.Method(typeof(MenuContext), nameof(MenuContext.SwitchToMenu), new[] { typeof(string) }));
        using var siegeDeactivation = new MethodCallRecorder(
            AccessTools.Method(typeof(MapState), nameof(MapState.OnPlayerSiegeDeactivated)));
        Server.SimulateMessage(
            requestingClient.NetPeer,
            new NetworkRequestBreakSiege(partyId, finishLocalMenus));

        var approval = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBreakSiegeApproved>());
        Assert.Equal(SiegeBreakOutcome.Applied, approval.Outcome);
        Assert.Equal(finishLocalMenus, approval.FinishLocalMenus);
        Assert.True(approval.BattleLeaveApplied);
        Assert.Equal(expectedCleanupCalls, menuExit.CountFor(requestingClient));
        Assert.Equal(expectedCleanupCalls, siegeDeactivation.CountFor(requestingClient));
        Assert.Equal(0, menuExit.CountFor(Clients.Last()));
        Assert.Equal(0, siegeDeactivation.CountFor(Clients.Last()));

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                Assert.Null(party.MapEvent);
            });
        }

        requestingClient.Call(() =>
            Assert.Equal(
                hasPlayerEncounter && !finishLocalMenus,
                PlayerEncounter.Current != null));
        Clients.Last().Call(() => Assert.Null(PlayerEncounter.Current));
    }

    [Fact]
    public void NetworkPartyLeftBattle_FieldBattleWithoutEncounter_PreservesLocalMenuState()
    {
        const string fieldBattleMenuId = "field_battle_menu";
        var client = Clients.First();
        var (_, partyId) = CreatePlayerHeroParty("FieldBattlePlayer");
        var mapEvent = CreateServerMapEvent();
        string? partyBaseId = null;

        JoinPartyToMapEvent(partyId, mapEvent.MapEventId);
        EnableHeadlessEncounterFinish(client);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(client.ObjectManager.TryGetId(party.Party, out partyBaseId));
            Assert.NotNull(party.MapEvent);
            Assert.True(party.MapEvent.IsFieldBattle);

            Campaign.Current.MainParty = party;
            Campaign.Current.PlayerEncounter = null;
            Campaign.Current.MapStateData.GameMenuId = fieldBattleMenuId;

            var mapState = Game.Current.GameStateManager.CreateState<MapState>();
            Game.Current.GameStateManager._gameStates.Add(mapState);

            Assert.Null(PlayerEncounter.Current);
            Assert.Null(Campaign.Current.CurrentMenuContext);
        });
        Assert.NotNull(partyBaseId);

        using var menuExit = new MethodCallRecorder(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)));
        using var menuSwitch = new MethodCallRecorder(
            AccessTools.Method(typeof(MenuContext), nameof(MenuContext.SwitchToMenu), new[] { typeof(string) }));
        using var siegeDeactivation = new MethodCallRecorder(
            AccessTools.Method(typeof(MapState), nameof(MapState.OnPlayerSiegeDeactivated)));
        var leave = new NetworkPartyLeftBattle(partyBaseId!);
        Assert.True(leave.FinishLocalMenus);
        client.SimulateMessage(this, leave);

        Assert.Equal(0, menuExit.CountFor(client));
        Assert.Equal(0, siegeDeactivation.CountFor(client));
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.Null(party.MapEvent);
            Assert.Null(PlayerEncounter.Current);
            Assert.Equal(fieldBattleMenuId, Campaign.Current.MapStateData.GameMenuId);
        });
    }

    [Fact]
    public void SiegeTerminationSnapshot_BroadcastsLeaderMemberAndDefenderRoles()
    {
        var (_, leaderPartyId) = CreatePlayerHeroParty("TerminationLeader");
        var (_, memberPartyId) = CreatePlayerHeroParty("TerminationMember");
        var (_, defenderPartyId) = CreatePlayerHeroParty("TerminationDefender");
        var siege = SetupSiege(leaderPartyId, memberPartyId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out var siegeEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leader));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(memberPartyId, out var member));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(defenderPartyId, out var defender));

            Server.Resolve<IMessageBroker>().Publish(
                this,
                new SiegeEndedWithoutBattle(
                    siegeEvent.BesiegedSettlement,
                    besiegerDefeated: false,
                    leader,
                    new[] { leader, member },
                    new[] { defender },
                    interruptedActiveAssault: true));
        });

        var prompt = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeEnded>());
        Assert.Equal(leaderPartyId, prompt.LeaderPartyId);
        Assert.Equal(new[] { leaderPartyId, memberPartyId }, prompt.AttackerPartyIds);
        Assert.Equal(new[] { defenderPartyId }, prompt.DefenderPartyIds);
        Assert.True(prompt.InterruptedActiveAssault);
    }

    [Fact]
    public void SiegeLeaderRemovedDuringActiveAssault_SnapshotsMapEventParticipants()
    {
        var (_, leaderPartyId) = CreatePlayerHeroParty("AssaultLeader");
        var (_, memberPartyId) = CreatePlayerHeroParty("AssaultMember");
        var (_, defenderPartyId) = CreatePlayerHeroParty("AssaultDefender");
        var (_, bystanderPartyId) = CreatePlayerHeroParty("AssaultBystander");
        var siege = SetupSiege(leaderPartyId);
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(PartyBaseHelper), nameof(PartyBaseHelper.HasFeat)))
            .ToList();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out var siegeEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leader));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(memberPartyId, out var member));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(defenderPartyId, out var defender));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(bystanderPartyId, out var bystander));

            var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
            mapEvent.SetBattleType(MapEvent.BattleTypes.Siege);
            mapEvent.SetMapEventSettlement(siegeEvent.BesiegedSettlement);

            var defenderSide = new MapEventSide(
                mapEvent,
                BattleSideEnum.Defender,
                siegeEvent.BesiegedSettlement.Party);
            var attackerSide = new MapEventSide(
                mapEvent,
                BattleSideEnum.Attacker,
                leader.Party);
            mapEvent._sides[(int)BattleSideEnum.Defender] = defenderSide;
            mapEvent._sides[(int)BattleSideEnum.Attacker] = attackerSide;
            MessageBroker.Instance.Publish(
                mapEvent,
                new MapEventSideAssigned(mapEvent, defenderSide, BattleSideEnum.Defender));
            MessageBroker.Instance.Publish(
                mapEvent,
                new MapEventSideAssigned(mapEvent, attackerSide, BattleSideEnum.Attacker));

            leader.Party.MapEventSide = attackerSide;
            member.Party.MapEventSide = attackerSide;
            defender._currentSettlement = siegeEvent.BesiegedSettlement;
            siegeEvent.BesiegedSettlement._partiesCache.Add(defender);
            defender.Party.MapEventSide = defenderSide;
            bystander._currentSettlement = siegeEvent.BesiegedSettlement;
            siegeEvent.BesiegedSettlement._partiesCache.Add(bystander);
            siegeEvent.BesiegedSettlement.Party.MapEventSide = defenderSide;
            Assert.True(mapEvent.IsSiegeAssault);
            Assert.False(mapEvent.HasWinner);

            Assert.Single(siegeEvent.BesiegerCamp.GetInvolvedPartiesForEventType());
            siegeEvent.BesiegerCamp._besiegerParties.Clear();
            leader._besiegerCamp = null;

            var prefix = AccessTools.Method(
                typeof(SiegePreparationPromptPatches),
                "FinalizeSiegeEventPrefix");
            var finalizer = AccessTools.Method(
                typeof(SiegePreparationPromptPatches),
                "FinalizeSiegeEventFinalizer");
            var prefixArguments = new object[] { siegeEvent, null };
            prefix.Invoke(null, prefixArguments);
            var finalizerArguments = new[] { siegeEvent, prefixArguments[1], null };
            Assert.Null(finalizer.Invoke(null, finalizerArguments));
        }, disabledMethods);

        var prompt = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeEnded>());
        Assert.Equal(leaderPartyId, prompt.LeaderPartyId);
        Assert.Equal(
            new[] { leaderPartyId, memberPartyId }.OrderBy(id => id),
            prompt.AttackerPartyIds.OrderBy(id => id));
        Assert.Equal(new[] { defenderPartyId }, prompt.DefenderPartyIds);
        Assert.True(prompt.InterruptedActiveAssault);
    }

    [Fact]
    public void SiegeFinalizesDuringPreparation_BroadcastsOneCompleteParticipantSnapshot()
    {
        var (_, leaderPartyId) = CreatePlayerHeroParty("PeaceLeader");
        var (_, memberPartyId) = CreatePlayerHeroParty("PeaceMember");
        var siege = SetupSiege(leaderPartyId, memberPartyId);

        Server.Call(() =>
        {
            Campaign.Current.MainParty = null;
            Assert.Null(MobileParty.MainParty);
            Assert.True(Server.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out var siegeEvent));
            siegeEvent.FinalizeSiegeEvent();
        });

        var prompt = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeEnded>());
        Assert.Equal(leaderPartyId, prompt.LeaderPartyId);
        Assert.Equal(new[] { leaderPartyId, memberPartyId }, prompt.AttackerPartyIds);
        Assert.Empty(prompt.DefenderPartyIds);
        Assert.False(prompt.InterruptedActiveAssault);

        foreach (var instance in Clients.Append(Server))
        {
            AssertBesiegerCamp(instance, leaderPartyId, expectCamp: false);
            AssertBesiegerCamp(instance, memberPartyId, expectCamp: false);
            Assert.False(instance.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out _));
        }
    }

    [Fact]
    public void SiegeFinalizesAfterPeace_ShowsSiegeEndedMenuToDefenderOnParleySubmenu()
    {
        const string parleyMenu = "request_meeting_with_besiegers";
        const string siegeEndedMenu = "siege_attacker_left";
        var client = Clients.First();
        var (_, leaderPartyId) = CreatePlayerHeroParty("PeaceAttacker");
        var (_, defenderPartyId) = CreatePlayerHeroParty("PeaceDefender");
        var factionId = TestEnvironment.CreateRegisteredObject<Clan>();
        var siege = SetupSiege(leaderPartyId);

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out var siegeEvent));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leader));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(defenderPartyId, out var defender));
                Assert.True(instance.ObjectManager.TryGetObject<Clan>(factionId, out var faction));

                leader.ActualClan = faction;
                defender.ActualClan = faction;
                defender._currentSettlement = siegeEvent.BesiegedSettlement;
                siegeEvent.BesiegedSettlement._partiesCache.Add(defender);
                siegeEvent.BesiegerCamp._faction = faction;
            });
        }

        Server.Call(() =>
        {
            Campaign.Current.MainParty = null;
            Assert.Null(MobileParty.MainParty);
            Assert.True(Server.ObjectManager.TryGetObject<SiegeEvent>(siege.SiegeEventId, out var siegeEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(defenderPartyId, out var defender));

            Assert.False(defender.MapFaction.IsAtWarWith(siegeEvent.BesiegerCamp.MapFaction));

            siegeEvent.FinalizeSiegeEvent();
        });

        var prompt = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeEnded>());
        Assert.Equal(leaderPartyId, prompt.LeaderPartyId);
        Assert.Equal(new[] { leaderPartyId }, prompt.AttackerPartyIds);
        Assert.Equal(new[] { defenderPartyId }, prompt.DefenderPartyIds);
        Assert.False(prompt.InterruptedActiveAssault);

        // Replay the prompt with the defender still on the stale menu after teardown.
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(defenderPartyId, out var defender));
            Assert.Null(defender.CurrentSettlement.SiegeEvent);
            Campaign.Current.MainParty = defender;
            var starter = new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager);
            starter.AddGameMenu(parleyMenu, "{=!}" + parleyMenu, null);
            starter.AddGameMenu(siegeEndedMenu, "{=!}" + siegeEndedMenu, null);

            var menuContext = Game.Current.ObjectManager.CreateObject<MenuContext>();
            var gameStateManager = Game.Current.GameStateManager;
            var mapState = gameStateManager.CreateState<MapState>();
            mapState._menuContext = menuContext;
            gameStateManager._gameStates.Add(mapState);
            menuContext.SwitchToMenu(parleyMenu);
            Assert.Equal(parleyMenu, Campaign.Current.CurrentMenuContext?.GameMenu?.StringId);
        });

        client.SimulateMessage(Server.NetPeer, prompt, markGameThread: false);
        client.PumpGameThread();
        client.Call(() => Assert.Equal(siegeEndedMenu, Campaign.Current.CurrentMenuContext?.GameMenu?.StringId));
    }

    [Theory]
    [InlineData(SiegeTerminationRole.AttackerLeader, null, true)]
    [InlineData(SiegeTerminationRole.AttackerMember, "army_wait", false)]
    [InlineData(SiegeTerminationRole.Defender, "siege_attacker_left", false)]
    public void SiegeTerminationPrompt_UsesRoleAppropriateMenuDisposition(
        SiegeTerminationRole role,
        string? expectedMenu,
        bool expectExit)
    {
        var client = Clients.First();
        var (_, mainPartyId) = CreatePlayerHeroParty("TerminationClient");
        var leaderPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();

        ConfigureTerminationClient(client, mainPartyId, leaderPartyId, settlementId, role);

        using var menuExit = new MethodCallRecorder(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)));
        using var menuSwitch = new MethodCallRecorder(
            AccessTools.Method(typeof(MenuContext), nameof(MenuContext.SwitchToMenu), new[] { typeof(string) }));
        using var siegeDeactivation = new MethodCallRecorder(
            AccessTools.Method(typeof(MapState), nameof(MapState.OnPlayerSiegeDeactivated)));
        client.SimulateMessage(
            this,
            new NetworkPromptSiegeEnded(
                settlementId,
                besiegerDefeated: false,
                role == SiegeTerminationRole.AttackerLeader ? mainPartyId : leaderPartyId,
                role == SiegeTerminationRole.AttackerMember
                    ? new[] { mainPartyId }
                    : Array.Empty<string>(),
                role == SiegeTerminationRole.Defender
                    ? new[] { mainPartyId }
                    : Array.Empty<string>()));

        Assert.Equal(expectExit ? 1 : 0, menuExit.CountFor(client));
        if (expectedMenu == null)
            Assert.Empty(menuSwitch.MenusFor(client));
        else
            Assert.Equal(new[] { expectedMenu }, menuSwitch.MenusFor(client));
    }

    [Fact]
    public void InterruptedActiveAssaultPrompt_EndsMissionThenFinishesEncounterOnce()
    {
        var client = Clients.First();
        var (_, mainPartyId) = CreatePlayerHeroParty("InterruptedAssaultClient");
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();

        ConfigureTerminationClient(
            client,
            mainPartyId,
            mainPartyId,
            settlementId,
            SiegeTerminationRole.AttackerLeader);
        SetMockPlayerEncounter(client);

        MockMission mission = null;
        using var menuExit = new MethodCallRecorder(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)));
        using var menuSwitch = new MethodCallRecorder(
            AccessTools.Method(typeof(MenuContext), nameof(MenuContext.SwitchToMenu), new[] { typeof(string) }));
        using var siegeDeactivation = new MethodCallRecorder(
            AccessTools.Method(typeof(MapState), nameof(MapState.OnPlayerSiegeDeactivated)));
        using (var fixture = new MissionEngineFixture())
        {
            client.Call(() =>
            {
                mission = fixture.CreateMission(client);
                MobileParty.MainParty.Party._mapEventSide = ObjectHelper.SkipConstructor<MapEventSide>();
            });

            client.SimulateMessage(
                this,
                new NetworkPromptSiegeEnded(
                    settlementId,
                    besiegerDefeated: false,
                    mainPartyId,
                    new[] { mainPartyId },
                    Array.Empty<string>(),
                    interruptedActiveAssault: true));

            client.Call(() =>
            {
                Assert.True(mission.EndMissionCalled);
                Assert.NotNull(PlayerEncounter.Current);

                client.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
                Assert.NotNull(PlayerEncounter.Current);
            });
        }

        client.Call(() =>
        {
            client.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(MobileParty.MainParty.Party.MapEventSide);
        });

        Assert.Equal(1, menuExit.CountFor(client));
        Assert.Equal(1, siegeDeactivation.CountFor(client));

        client.Call(() => client.Resolve<IMessageBroker>().Publish(this, new CampaignTick()));
        Assert.Equal(1, menuExit.CountFor(client));
        Assert.Equal(1, siegeDeactivation.CountFor(client));
    }

    [Fact]
    public void InterruptedActiveAssaultPrompt_ForNonparticipantPreservesMission()
    {
        var client = Clients.First();
        var (_, mainPartyId) = CreatePlayerHeroParty("UnrelatedMissionClient");
        var leaderPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();

        ConfigureTerminationClient(
            client,
            mainPartyId,
            leaderPartyId,
            settlementId,
            SiegeTerminationRole.None);

        using var fixture = new MissionEngineFixture();
        MockMission mission = null;
        client.Call(() => mission = fixture.CreateMission(client));

        client.SimulateMessage(
            this,
            new NetworkPromptSiegeEnded(
                settlementId,
                besiegerDefeated: false,
                leaderPartyId,
                Array.Empty<string>(),
                Array.Empty<string>(),
                interruptedActiveAssault: true));

        client.Call(() => Assert.False(mission.EndMissionCalled));
    }

    private void JoinPartyToMapEvent(string partyId, string mapEventId)
    {
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(PartyBaseHelper), nameof(PartyBaseHelper.HasFeat)))
            .ToList();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            party.Party.MapEventSide = mapEvent.AttackerSide;
        }, disabledMethods);
    }

    private static void ConfigureTerminationClient(
        EnvironmentInstance client,
        string mainPartyId,
        string leaderPartyId,
        string settlementId,
        SiegeTerminationRole role)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mainPartyId, out var mainParty));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leaderParty));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            Campaign.Current.MainParty = mainParty;
            if (role == SiegeTerminationRole.Defender)
                mainParty._currentSettlement = settlement;

            if (role == SiegeTerminationRole.AttackerMember)
            {
                var army = ObjectHelper.SkipConstructor<Army>();
                army.LeaderParty = leaderParty;
                mainParty._army = army;
            }

            var gameStateManager = Game.Current.GameStateManager;
            var mapState = gameStateManager.CreateState<MapState>();
            var menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            menuContext.GameMenu = new GameMenu("menu_siege_strategies");
            mapState._menuContext = menuContext;
            gameStateManager._gameStates.Add(mapState);
        });
    }

    private void AttachFollower(string leaderPartyId, string followerPartyId)
    {
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leader));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(followerPartyId, out var follower));

                leader._attachedParties.Add(follower);
                follower._attachedTo = leader;
            });
        }
    }

    private static void ConfigureStaleSiegeMenu(
        EnvironmentInstance client,
        string mainPartyId,
        string mapEventId,
        bool hasPlayerEncounter)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mainPartyId, out var mainParty));
            Campaign.Current.MainParty = mainParty;
            Campaign.Current.PlayerEncounter = null;
            if (hasPlayerEncounter)
            {
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
                PlayerEncounter.Start();
                PlayerEncounter.Current._mapEvent = mapEvent;
            }

            var gameStateManager = Game.Current.GameStateManager;
            var mapState = gameStateManager.CreateState<MapState>();
            var menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            menuContext.GameMenu = new GameMenu("menu_siege_strategies");
            mapState._menuContext = menuContext;
            gameStateManager._gameStates.Add(mapState);
        });
    }

    private static void AssertBesiegerCamp(
        EnvironmentInstance instance,
        string partyId,
        bool expectCamp)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Assert.Equal(expectCamp, party.BesiegerCamp != null);
        });
    }
}
