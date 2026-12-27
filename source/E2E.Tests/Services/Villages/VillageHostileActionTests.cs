using Common;
using Common.Commands;
using Coop.Api.Commands;
using Common.Messaging;
using Coop.Api.Messaging;
using Common.Logging;
using Common.Network;
using Coop.Core.Client.Services.MobileParties.Messages;
using System.Collections.Generic;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Instances.Handlers;
using Coop.Core.Server.Services.ItemRosters.Messages;
using Coop.Core.Server.Services.Stances.Messages;
using Coop.Core.Server.Services.Settlements.Messages;
using Coop.Core.Server.Services.Time.Messages;
using Common.Util;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.MobileParties.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Tests.Utils;
using GameInterface.Configuration;
using GameInterface.Policies;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Entity;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RaidAnEnemyTerritory;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.MapEventComponents.Messages;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Logging;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.SiegeEvents;
using GameInterface.Services.Settlements.Interfaces;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.UI.Notifications.Messages;
using GameInterface.Services.TroopRosters.Messages;
using GameInterface.Services.UI.Notifications.Patches;
using GameInterface.Services.Villages.Commands;
using GameInterface.Services.Villages.Data;
using GameInterface.Services.Villages.Interfaces;
using GameInterface.Services.Villages.Messages;
using GameInterface.Services.Villages;
using HarmonyLib;
using Helpers;
using Missions.Messages;
using Moq;
using SandBox.CampaignBehaviors;
using System.Net;
using System.Runtime.CompilerServices;
using Serilog.Events;
using System.Threading;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.RaidAnEnemyTerritoryIssueBehavior.RaidAnEnemyTerritoryIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.RaidAnEnemyTerritoryIssueBehavior.RaidAnEnemyTerritoryQuest;

namespace E2E.Tests.Services.Villages;

public class VillageHostileActionTests : MapEventTestBase
{
    private const string ForceSuppliesMenuId = "force_supplies_village";
    private const string ForceVolunteersMenuId = "force_volunteers_village";
    private const int MaxAdvancesToFinish = 200;
    // One update per after battle encounter state, from capturing heroes through the loot screens to the end.
    private const int MaxResultScreenSteps = 6;
    private static int peerPortCounter;

    public VillageHostileActionTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void ClientRequestRaid_ForControlledVillage_StartsAndApprovesMapEvent()
    {
        var client = Clients.First();
        RegisterPeer(client, "PlayerOne");
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();

        Server.NetworkSentMessages.Clear();

        RequestHostileAction(client, VillageHostileAction.Raid, mobilePartyId, target.SettlementId);

        var started = Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionStarted>().Single();
        Assert.Equal(VillageHostileAction.Raid, started.Action);
        Assert.Equal(mobilePartyId, started.MobilePartyId);
        Assert.Equal(target.SettlementId, started.SettlementId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionDenied>());

        var result = ConsumeApprovedMapEventStart(mobilePartyId, target.SettlementPartyId, RaidFlags());
        Assert.True(result.Approved);
        Assert.Equal(VillageHostileActionDeniedReason.Invalid, result.Reason);
    }

    [Fact]
    public void ApplyHostileAction_WhileAtPeace_DeclaresWarOnAllInstances()
    {
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();

        Server.NetworkSentMessages.Clear();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.False(FactionManager.IsAtWarAgainstFaction(mobileParty.MapFaction, settlement.MapFaction));

            Server.Resolve<IVillageHostileActionInterface>().ApplyHostileAction(mobileParty, settlement, VillageHostileAction.Raid);
        }, new[] { AccessTools.Method(typeof(BeHostileAction), nameof(BeHostileAction.ApplyEncounterHostileAction)) });

        var warDeclared = Server.NetworkSentMessages.GetMessages<NetworkDeclareWar>().Single();
        Assert.Equal(GetMobilePartyMapFactionId(Server, mobilePartyId), warDeclared.Faction1Id);
        Assert.Equal(target.OwnerFactionId, warDeclared.Faction2Id);

        AssertWarDeclared(Server, mobilePartyId, target.OwnerFactionId);
        foreach (var client in Clients)
        {
            AssertWarDeclared(client, mobilePartyId, target.OwnerFactionId);
        }
    }

    [Theory]
    [InlineData(VillageHostileAction.ForceVolunteers)]
    [InlineData(VillageHostileAction.ForceSupplies)]
    public void ClientRequestForceAction_ForControlledVillage_StartsAndApprovesMapEvent(VillageHostileAction action)
    {
        var client = Clients.First();
        RegisterPeer(client, "PlayerOne");
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        using var resists = new VillageResistsScope();

        Server.NetworkSentMessages.Clear();

        RequestHostileAction(client, action, mobilePartyId, target.SettlementId);

        var started = Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionStarted>().Single();
        Assert.Equal(action, started.Action);
        Assert.Equal(mobilePartyId, started.MobilePartyId);
        Assert.Equal(target.SettlementId, started.SettlementId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionDenied>());

        var result = ConsumeApprovedMapEventStart(mobilePartyId, target.SettlementPartyId, HostileActionFlags(action));
        Assert.True(result.Approved);
        Assert.Equal(VillageHostileActionDeniedReason.Invalid, result.Reason);
    }

    // v1.5: a village with no defenders gives in. Vanilla applies a coercion (crime and relations, no war)
    // and the outcome a won battle gives, so the server does the same without a map event (#4587).
    [Theory]
    [InlineData(VillageHostileAction.ForceVolunteers)]
    [InlineData(VillageHostileAction.ForceSupplies)]
    public void ClientRequestForceAction_VillageWithoutDefenders_GivesInWithoutWarOrBattle(VillageHostileAction action)
    {
        var client = Clients.First();
        RegisterPeer(client, "PlayerOne");
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            mobileParty.LeaderHero.Gold = 0;
            settlement.SettlementHitPoints = 1f;
        });

        var expectedCoercion = action == VillageHostileAction.ForceSupplies
            ? nameof(BeHostileAction.ApplyMinorCoercionHostileAction)
            : nameof(BeHostileAction.ApplyMajorCoercionHostileAction);
        using var coercion = new MethodCallRecorder(AccessTools.Method(typeof(BeHostileAction), expectedCoercion));
        using var encounter = new MethodCallRecorder(
            AccessTools.Method(typeof(BeHostileAction), nameof(BeHostileAction.ApplyEncounterHostileAction)));
        using var skills = new MethodCallRecorder(
            AccessTools.Method(typeof(SkillLevelingManager), nameof(SkillLevelingManager.OnForceSupplies)),
            AccessTools.Method(typeof(SkillLevelingManager), nameof(SkillLevelingManager.OnForceVolunteers)));

        Server.NetworkSentMessages.Clear();

        RequestHostileAction(client, action, mobilePartyId, target.SettlementId);

        var started = Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionStarted>().Single();
        Assert.Equal(action, started.Action);
        Assert.True(started.Unresisted);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionDenied>());
        Assert.Equal(1, coercion.CountFor(Server));
        Assert.Equal(0, encounter.CountFor(Server));
        Assert.Equal(1, skills.CountFor(Server));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkDeclareWar>());
        AssertCooldownBroadcast(target.SettlementId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.Equal(0.2f, settlement.SettlementHitPoints, 3);
        });
        if (action == VillageHostileAction.ForceSupplies)
            AssertForceSuppliesGoldAndHitPointsOutcome(Server, mobilePartyId, target.SettlementId);

        Assert.False(ConsumeApprovedMapEventStart(mobilePartyId, target.SettlementPartyId, HostileActionFlags(action)).Approved);
    }

    // With healthy militia vanilla's check compares the village with MobileParty.MainParty, which the server
    // does not have of its own, so the check runs as the requesting party (#4587).
    [Fact]
    public void ClientRequestForceAction_VillageWithHealthyMilitia_RunsTheRealCheckAndStartsABattle()
    {
        var client = Clients.First();
        RegisterPeer(client, "PlayerOne");
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        var militiaPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var militiaTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(militiaPartyId, out var militia));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(militiaTroopId, out var troop));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            using (new AllowedThread())
            {
                MilitiaPartyComponent.ConvertPartyToMilitiaParty(militia, settlement);
                militia.MemberRoster.AddToCounts(troop, 50);
            }

            Assert.Same(militia, settlement.MilitiaPartyComponent?.MobileParty);
            Campaign.Current.MainParty = null;
        });

        Server.NetworkSentMessages.Clear();

        RequestHostileAction(client, VillageHostileAction.ForceVolunteers, mobilePartyId, target.SettlementId);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionDenied>());
        var started = Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionStarted>().Single();
        Assert.False(started.Unresisted);
        var result = ConsumeApprovedMapEventStart(
            mobilePartyId, target.SettlementPartyId, HostileActionFlags(VillageHostileAction.ForceVolunteers));
        Assert.True(result.Approved);
        Server.Call(() => Assert.Null(MobileParty.MainParty));
    }

    // The test village has no militia, which vanilla's check reads as no resistance.
    private sealed class VillageResistsScope : IDisposable
    {
        private readonly Harmony harmony = new($"e2e.village-resists.{Guid.NewGuid():N}");

        public VillageResistsScope()
        {
            harmony.Patch(
                AccessTools.Method(typeof(VillageHostileActionCampaignBehavior), nameof(VillageHostileActionCampaignBehavior.WillVillageResistHostileAction)),
                prefix: new HarmonyMethod(typeof(VillageResistsScope), nameof(Resists)));
        }

        public void Dispose() => harmony.UnpatchAll(harmony.Id);

        private static bool Resists(ref bool __result)
        {
            __result = true;
            return false;
        }
    }

    [Fact]
    public void ClientRequestRaid_ApprovalIsSentOnlyToRequester()
    {
        var requester = Clients.First();
        var otherClient = Clients.Skip(1).First();
        RegisterPeer(requester, "PlayerOne");
        RegisterPeer(otherClient, "PlayerTwo");
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();

        requester.InternalMessages.Clear();
        otherClient.InternalMessages.Clear();

        RequestHostileAction(requester, VillageHostileAction.Raid, mobilePartyId, target.SettlementId);

        var started = requester.InternalMessages.GetMessages<NetworkVillageHostileActionStarted>().Single();
        Assert.Equal(VillageHostileAction.Raid, started.Action);
        Assert.Equal(mobilePartyId, started.MobilePartyId);
        Assert.Equal(target.SettlementId, started.SettlementId);
        Assert.Empty(otherClient.InternalMessages.GetMessages<NetworkVillageHostileActionStarted>());
    }

    [Fact]
    public void ClientRequestRaid_KicksOtherPlayersOutOfVillageBeforeStarting()
    {
        var requester = Clients.First();
        var otherClient = Clients.Skip(1).First();
        RegisterPeer(requester, "PlayerOne");
        RegisterPeer(otherClient, "PlayerTwo");
        var (_, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (_, otherMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        var target = CreateVillageTarget();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(otherMobilePartyId, out var otherParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            EnterSettlementAction.ApplyForParty(raiderParty, settlement);
            EnterSettlementAction.ApplyForParty(otherParty, settlement);

            Assert.Same(settlement, raiderParty.CurrentSettlement);
            Assert.Same(settlement, otherParty.CurrentSettlement);
        });

        otherClient.Call(() =>
        {
            Assert.True(otherClient.ObjectManager.TryGetObject<MobileParty>(otherMobilePartyId, out var otherParty));
            Assert.True(otherClient.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            using (new AllowedThread())
            {
                Campaign.Current.MainParty = otherParty;
                EnterSettlementAction.ApplyForParty(otherParty, settlement);
            }

            Assert.Same(otherParty, MobileParty.MainParty);
            Assert.Same(settlement, otherParty.CurrentSettlement);
        });
        SetMockPlayerEncounter(otherClient);
        EnableHeadlessEncounterFinish(otherClient);

        requester.InternalMessages.Clear();
        otherClient.InternalMessages.Clear();
        Server.NetworkSentMessages.Clear();

        RequestHostileAction(requester, VillageHostileAction.Raid, raiderMobilePartyId, target.SettlementId);

        Assert.All(
            requester.InternalMessages.GetMessages<NetworkSettlementEncounterLeaveResult>(),
            message =>
            {
                Assert.Equal(Server.GetHandle<MobileParty>(otherMobilePartyId), message.PartyId);
                Assert.Equal(SettlementEncounterLeaveOutcome.Applied, message.Outcome);
            });
        var leaveResult = Assert.Single(
            otherClient.InternalMessages.GetMessages<NetworkSettlementEncounterLeaveResult>());
        Assert.Equal(Server.GetHandle<MobileParty>(otherMobilePartyId), leaveResult.PartyId);
        Assert.Equal(SettlementEncounterLeaveOutcome.Applied, leaveResult.Outcome);
        var compactOtherMobilePartyId = Server.GetHandle<MobileParty>(otherMobilePartyId);
        Assert.All(
            Server.NetworkSentMessages.GetMessages<NetworkPartyLeaveSettlement>(),
            message => Assert.Equal(compactOtherMobilePartyId, message.PartyId));
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionStarted>());

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(otherMobilePartyId, out var otherParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            Assert.Same(settlement, raiderParty.CurrentSettlement);
            Assert.Null(otherParty.CurrentSettlement);
        });
        AssertHasPlayerEncounter(otherClient, expected: false);
        otherClient.Call(() =>
        {
            Assert.True(otherClient.ObjectManager.TryGetObject<MobileParty>(otherMobilePartyId, out var otherParty));

            Assert.Null(otherParty.CurrentSettlement);
        });
    }

    // Runs every single-party denial against its own village on one environment.
    [Fact]
    public void ClientRequestHostileAction_WithInvalidPrecondition_IsRejected()
    {
        var client = Clients.First();
        RegisterPeer(client, "PlayerOne");
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");

        var zeroHearth = CreateVillageTarget();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(zeroHearth.SettlementId, out var settlement));
            using (new AllowedThread())
            {
                settlement.Village.Hearth = 0;
            }
        });
        AssertHostileActionDenied(client, VillageHostileAction.ForceVolunteers, mobilePartyId, zeroHearth.SettlementId,
            VillageHostileActionDeniedReason.HearthTooLow);

        var onCooldown = CreateVillageTarget();
        AddServerCooldown(onCooldown.SettlementId);
        AssertHostileActionDenied(client, VillageHostileAction.ForceSupplies, mobilePartyId, onCooldown.SettlementId,
            VillageHostileActionDeniedReason.Cooldown);

        var nonVillageId = TestEnvironment.CreateRegisteredObject<Settlement>();
        AssertHostileActionDenied(client, VillageHostileAction.Raid, mobilePartyId, nonVillageId,
            VillageHostileActionDeniedReason.NonVillageSettlement);

        var looted = CreateVillageTarget();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Village>(looted.VillageId, out var village));
            using (new AllowedThread())
            {
                village.VillageState = Village.VillageStates.Looted;
            }
        });
        AssertHostileActionDenied(client, VillageHostileAction.Raid, mobilePartyId, looted.SettlementId,
            VillageHostileActionDeniedReason.InvalidVillageState);

        // Changes the requester's faction, so it runs after the checks that need a hostile requester.
        var ownFaction = CreateVillageTarget();
        var clanId = TestEnvironment.CreateRegisteredObject<Clan>();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(ownFaction.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(clanId, out var clan));

            var boundSettlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            var boundTown = GameObjectCreator.CreateInitializedObject<Town>();

            using (new AllowedThread())
            {
                mobileParty.ActualClan = clan;
                boundSettlement.SetSettlementComponent(boundTown);
                boundTown.OwnerClan = clan;
                settlement.Village.Bound = boundSettlement;
            }

            Assert.Equal(clan, mobileParty.MapFaction);
            Assert.Equal(clan, settlement.MapFaction);
        });
        AssertHostileActionDenied(client, VillageHostileAction.Raid, mobilePartyId, ownFaction.SettlementId,
            VillageHostileActionDeniedReason.OwnFaction);

        var inactiveTarget = CreateVillageTarget();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            using (new AllowedThread())
            {
                mobileParty.IsActive = false;
            }
        });
        AssertHostileActionDenied(client, VillageHostileAction.Raid, mobilePartyId, inactiveTarget.SettlementId,
            VillageHostileActionDeniedReason.InvalidRequester);
    }

    // Sends one hostile action request and asserts the server denied it with the given reason.
    private void AssertHostileActionDenied(
        EnvironmentInstance client,
        VillageHostileAction action,
        string mobilePartyId,
        string settlementId,
        VillageHostileActionDeniedReason expectedReason)
    {
        Server.NetworkSentMessages.Clear();

        RequestHostileAction(client, action, mobilePartyId, settlementId);

        var denied = Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionDenied>().Single();
        Assert.Equal(expectedReason, denied.Reason);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionStarted>());
    }

    [Fact]
    public void ClientHostileActionDenied_FinishesPendingEncounter()
    {
        var client = Clients.First();
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        EnableHeadlessEncounterFinish(client);
        SetMockPlayerEncounter(client);
        var router = client.Resolve<TestNetworkRouter>();
        // Hold the server's reply so the continuation parks while the first request is still pending.
        router.AutoDrainReady = false;
        router.PauseLink(Server.NetPeer, client.NetPeer);
        try
        {
            client.Call(() =>
            {
                Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(mobilePartyId);
                var mobileParty = Campaign.Current.MainParty;
                var settlement = client.GetRegisteredObject<Settlement>(target.SettlementId);
                mobileParty._currentSettlement = settlement;
                Campaign.Current.MapStateData.GameMenuId = "village";
                client.Resolve<IMessageBroker>().Publish(this, new VillageHostileActionAttempted(
                    VillageHostileAction.Raid,
                    mobileParty,
                    settlement));
            }, MapEventDisabledMethods);

            Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestVillageHostileAction>());
            Assert.Equal(1, router.DrainReady());
            Assert.Single(Server.NetworkSentMessages.Messages.Where(message =>
                message is NetworkVillageHostileActionStarted or NetworkVillageHostileActionDenied));
            Assert.Empty(client.InternalMessages.GetMessages<NetworkVillageHostileActionStarted>());
            Assert.Empty(client.InternalMessages.GetMessages<NetworkVillageHostileActionDenied>());

            var continuationEncounter = SetMockPlayerEncounter(client);
            client.Call(() =>
            {
                Campaign.Current.MapStateData.GameMenuId = "encounter";
                continuationEncounter.EncounterState = PlayerEncounterState.End;
                var settlement = client.GetRegisteredObject<Settlement>(target.SettlementId);
                client.Resolve<IClientVillageHostileActionTracker>().ParkRaidContinuation(settlement);
                client.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
            }, MapEventDisabledMethods);
            Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestVillageHostileAction>());

            // Deliver the first denial through the queued game-thread path so the pending latch is released before the tick.
            client.SimulateMessage(Server.NetPeer,
                new NetworkVillageHostileActionDenied(VillageHostileActionDeniedReason.AlreadyInMapEvent),
                markGameThread: false);
            client.PumpGameThread();

            client.Call(() =>
            {
                Assert.Same(continuationEncounter, PlayerEncounter.Current);
                Assert.Equal("encounter", Campaign.Current.MapStateData.GameMenuId);
                client.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
            }, MapEventDisabledMethods);

            Assert.Equal(2, client.NetworkSentMessages.GetMessages<NetworkRequestVillageHostileAction>().Count());
            client.SimulateMessage(Server.NetPeer,
                new NetworkVillageHostileActionDenied(VillageHostileActionDeniedReason.AlreadyInMapEvent));

            client.Call(() => Assert.Null(PlayerEncounter.Current),
                MapEventDisabledMethods);
        }
        finally
        {
            router.ResumeLink(Server.NetPeer, client.NetPeer);
            router.AutoDrainReady = true;
        }
    }

    [Fact]
    public void ClientRequestRaid_WithPendingRaidApprovalForSameVillage_IsRejected()
    {
        var firstClient = Clients.First();
        var secondClient = Clients.Skip(1).First();
        RegisterPeer(firstClient, "PlayerOne");
        RegisterPeer(secondClient, "PlayerTwo");
        var (_, firstMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (_, secondMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        var target = CreateVillageTarget();

        Server.NetworkSentMessages.Clear();
        RequestHostileAction(firstClient, VillageHostileAction.Raid, firstMobilePartyId, target.SettlementId);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionStarted>());

        Server.NetworkSentMessages.Clear();

        RequestHostileAction(secondClient, VillageHostileAction.Raid, secondMobilePartyId, target.SettlementId);

        var denied = Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionDenied>().Single();
        Assert.Equal(VillageHostileActionDeniedReason.AlreadyInMapEvent, denied.Reason);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionStarted>());
    }

    [Fact]
    public void ForceVolunteersOutcome_AttackerVictory_AppliesRewardsAndSyncs()
    {
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var cultureId = TestEnvironment.CreateRegisteredObject<CultureObject>();

        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(SkillLevelingManager), nameof(SkillLevelingManager.OnForceVolunteers)))
            .ToList();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
            Assert.True(Server.ObjectManager.TryGetObject<CultureObject>(cultureId, out var culture));

            culture.BasicTroop = troop;
            settlement.Culture = culture;
            settlement.SettlementHitPoints = 1f;
            settlement.Village.Hearth = 90f;

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.ForceVolunteers);
            mapEvent._battleState = BattleState.AttackerVictory;

            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out var _));

            Server.NetworkSentMessages.Clear();

            Server.Resolve<IVillageHostileActionInterface>().ApplyForceActionOutcome(
                mapEvent,
                VillageHostileAction.ForceVolunteers);
            Server.Resolve<IVillageHostileActionInterface>().ApplyForceActionOutcome(
                mapEvent,
                VillageHostileAction.ForceVolunteers);
        }, disabledMethods);

        AssertCooldownBroadcast(target.SettlementId);
        AssertForceVolunteersOutcome(Server, mobilePartyId, target.SettlementId, target.VillageId, troopId);
        AssertCooldownSynced(Server, target.SettlementId);
        foreach (var client in Clients)
        {
            AssertForceVolunteersOutcome(client, mobilePartyId, target.SettlementId, target.VillageId, troopId);
            AssertCooldownSynced(client, target.SettlementId);
        }
    }

    [Fact]
    public void ForceSuppliesOutcome_WithoutProductions_AppliesGoldAndCooldown()
    {
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();

        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(SkillLevelingManager), nameof(SkillLevelingManager.OnForceSupplies)))
            .ToList();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<Village>(target.VillageId, out var village));

            village.VillageType = null!;
            village.Hearth = 90f;
            settlement.SettlementHitPoints = 1f;
            mobileParty.LeaderHero.Gold = 0;

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.ForceSupplies);
            mapEvent._battleState = BattleState.AttackerVictory;

            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out var _));

            Server.NetworkSentMessages.Clear();

            Server.Resolve<IVillageHostileActionInterface>().ApplyForceActionOutcome(
                mapEvent,
                VillageHostileAction.ForceSupplies);
            Server.Resolve<IVillageHostileActionInterface>().ApplyForceActionOutcome(
                mapEvent,
                VillageHostileAction.ForceSupplies);
        }, disabledMethods);

        AssertCooldownBroadcast(target.SettlementId);
        AssertForceSuppliesGoldAndHitPointsOutcome(Server, mobilePartyId, target.SettlementId);
        AssertCooldownSynced(Server, target.SettlementId);
        foreach (var client in Clients)
        {
            AssertForceSuppliesGoldAndHitPointsOutcome(client, mobilePartyId, target.SettlementId);
            AssertCooldownSynced(client, target.SettlementId);
        }
    }

    [Fact]
    public void HostileMapEventCreation_WithoutApproval_IsRejected()
    {
        var client = Clients.First();
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        var attackerPartyId = GetPartyBaseId(mobilePartyId);

        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestCreateMapEvent(
            "RaidRequest",
            attackerPartyId,
            target.SettlementPartyId,
            RaidFlags(),
            null)));

        Assert.Null(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>()).MapEventId);
    }

    [Fact]
    public void FieldMapEventCreation_OverlappingRequest_JoinsActiveBattleAndRejectsStaleBattleId()
    {
        var firstClient = Clients.First();
        var secondClient = Clients.Skip(1).First();
        var (_, firstPlayerId) = CreatePlayerHeroParty("PlayerOne");
        var (_, secondPlayerId) = CreatePlayerHeroParty("PlayerTwo");
        var aiId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        firstClient.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        secondClient.Resolve<IControllerIdProvider>().SetControllerId("PlayerTwo");
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", firstClient.NetPeer);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerTwo", secondClient.NetPeer);
        var firstPartyId = GetPartyBaseId(firstPlayerId);
        var secondPartyId = GetPartyBaseId(secondPlayerId);
        var aiPartyId = GetPartyBaseId(aiId);
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var aiClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(firstPlayerId, out var firstPlayer));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(secondPlayerId, out var secondPlayer));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(aiId, out var ai));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(playerClanId, out var playerClan));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(aiClanId, out var aiClan));
            firstPlayer.ActualClan = secondPlayer.ActualClan = playerClan;
            ai.ActualClan = aiClan;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerClan, aiClan);
        });
        Server.NetworkSentMessages.Clear();

        RequestConversation(firstClient, firstPartyId, aiPartyId);
        RequestConversation(secondClient, secondPartyId, aiPartyId);
        Server.NetworkSentMessages.Clear();

        firstClient.Call(() => firstClient.Resolve<INetwork>().SendAll(
            new NetworkRequestCreateMapEvent("FirstBattle", firstPartyId, aiPartyId, default, null)), MapEventDisabledMethods);
        var firstReply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>());
        Server.NetworkSentMessages.Clear();
        bool? reservationPrecededJoinCommit = null;
        Server.Resolve<IMessageBroker>().Subscribe<BattleJoinAccepted>(payload =>
        {
            if (payload.What.ControllerId != "PlayerTwo" || reservationPrecededJoinCommit != null)
                return;

            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(secondPartyId, out var secondParty));
            reservationPrecededJoinCommit = secondParty.MapEventSide == null;
        });

        secondClient.Call(() => secondClient.Resolve<INetwork>().SendAll(
            new NetworkRequestCreateMapEvent(
                "OverlappingBattle",
                secondPartyId,
                aiPartyId,
                default,
                firstReply.MapEventId)), MapEventDisabledMethods);
        Assert.True(reservationPrecededJoinCommit);
        var secondReply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>());
        var pending = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventPartyPending>());
        Assert.Equal(firstReply.MapEventId, pending.MapEventId);
        Assert.Equal(secondPartyId, pending.PartyId);
        var overlapMessages = Server.NetworkSentMessages.Messages.ToList();
        var pendingIndex = overlapMessages.FindIndex(message => message is NetworkMapEventPartyPending);
        Assert.True(pendingIndex < overlapMessages.FindIndex(message => message is NetworkAddBattleParty) &&
            pendingIndex < overlapMessages.FindIndex(message => message is NetworkMapEventCreated));
        Assert.Equal(firstReply.MapEventId, secondReply.MapEventId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(firstReply.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(secondPlayerId, out var secondPlayer));
            Assert.Same(mapEvent, secondPlayer.MapEvent);
            Assert.Same(mapEvent.AttackerSide, secondPlayer.MapEventSide);
        });

        DestroyServerMapEvent(firstReply.MapEventId);
        RequestConversation(secondClient, secondPartyId, aiPartyId);
        Server.NetworkSentMessages.Clear();

        secondClient.Call(() => secondClient.Resolve<INetwork>().SendAll(
            new NetworkRequestCreateMapEvent(
                "StaleBattle",
                secondPartyId,
                aiPartyId,
                default,
                firstReply.MapEventId)), MapEventDisabledMethods);

        Assert.Null(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>()).MapEventId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(secondPlayerId, out var secondPlayer));
            Assert.Null(secondPlayer.MapEvent);
        });
    }

    [Theory]
    [InlineData(VillageHostileAction.Raid, true, false, false)]
    [InlineData(VillageHostileAction.ForceVolunteers, false, true, false)]
    [InlineData(VillageHostileAction.ForceSupplies, false, false, true)]
    public void BeginHostileActionPresentation_RequestsAuthoritativeMapEvent(
        VillageHostileAction action,
        bool expectedForceRaid,
        bool expectedForceVolunteers,
        bool expectedForceSupplies)
    {
        var client = Clients.First();
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        var attackerPartyId = GetPartyBaseId(mobilePartyId);
        SetMapEventCreationTimeout(client, TimeSpan.FromMilliseconds(1));

        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu), new[] { typeof(string) }))
            .Append(AccessTools.Method(
                typeof(E2E.Tests.Environment.TestNetworkRouter),
                nameof(E2E.Tests.Environment.TestNetworkRouter.SendReliablePayload),
                new[] { typeof(LiteNetLib.NetPeer), typeof(LiteNetLib.NetPeer), typeof(byte[]) }))
            .ToList();

        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            encounter._attackerParty = mobileParty.Party;
            encounter._defenderParty = settlement.Party;
            Campaign.Current.PlayerEncounter = encounter;

            client.Resolve<IVillageHostileActionInterface>().BeginHostileActionPresentation(action);
        }, disabledMethods);

        var request = client.NetworkSentMessages.GetMessages<NetworkRequestCreateMapEvent>().Single();
        Assert.Equal(attackerPartyId, request.AttackerId);
        Assert.Equal(target.SettlementPartyId, request.DefenderId);
        Assert.Equal(expectedForceRaid, request.ForceRaid);
        Assert.Equal(expectedForceVolunteers, request.ForceVolunteers);
        Assert.Equal(expectedForceSupplies, request.ForceSupplies);
    }

    // The client sets up the visit after the server put its party in the village, so vanilla reads it as defending.
    // A won naval raid reports the encounter's side as the winner, so that side has to be the attacker.
    [Fact]
    public void BeginHostileActionPresentation_VisitSetUpInsideTheVillage_PlayerAttacks()
    {
        var client = Clients.First();
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)))
            .ToList();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            using (new AllowedThread())
            {
                Campaign.Current.MainParty = party;
                party._currentSettlement = settlement;
                client.Resolve<ISettlementInterface>().StartSettlementEncounter(party, settlement);
                Assert.Equal(BattleSideEnum.Defender, PlayerEncounter.Current.PlayerSide);

                PlayerEncounter.Current._mapEvent = CreateHostileActionMapEvent(party.Party, settlement.Party, VillageHostileAction.Raid);
            }

            client.Resolve<IVillageHostileActionInterface>().BeginHostileActionPresentation(VillageHostileAction.Raid);

            Assert.Equal(BattleSideEnum.Attacker, PlayerEncounter.Current.PlayerSide);
            Assert.Equal(BattleSideEnum.Defender, PlayerEncounter.Current.OpponentSide);
        }, disabledMethods);
    }

    [Fact]
    public void HostileMapEventCreation_WithMultipleHostileFlags_IsRejectedEvenWhenApproved()
    {
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();

        ApproveMapEventStart(mobilePartyId, target.SettlementId, VillageHostileAction.Raid);

        var flags = new BattleCreationFlags(
            forceRaid: true,
            forceSallyOut: false,
            forceVolunteers: true,
            forceSupplies: false,
            isSallyOutAmbush: false,
            forceBlockadeAttack: false,
            forceBlockadeSallyOutAttack: false,
            forceHideoutSendTroops: false);

        var result = ConsumeApprovedMapEventStart(mobilePartyId, target.SettlementPartyId, flags);
        Assert.False(result.Approved);
        Assert.Equal(VillageHostileActionDeniedReason.Invalid, result.Reason);

        var retry = ConsumeApprovedMapEventStart(mobilePartyId, target.SettlementPartyId, RaidFlags());
        Assert.False(retry.Approved);
        Assert.Equal(VillageHostileActionDeniedReason.NotApproved, retry.Reason);
        AssertCanStartHostileAction(mobilePartyId, target.SettlementId, VillageHostileAction.Raid);
    }

    [Theory]
    [InlineData(VillageHostileAction.Raid, Village.VillageStates.BeingRaided, typeof(RaidEventComponent))]
    [InlineData(VillageHostileAction.ForceVolunteers, Village.VillageStates.ForcedForVolunteers, typeof(ForceVolunteersEventComponent))]
    [InlineData(VillageHostileAction.ForceSupplies, Village.VillageStates.ForcedForSupplies, typeof(ForceSuppliesEventComponent))]
    public void ServerCreatesHostileActionMapEvent_ClientsReceiveComponentAndVillageState(
        VillageHostileAction action,
        Village.VillageStates expectedVillageState,
        Type expectedComponentType)
    {
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        string? mapEventId = null;
        string? componentId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, action);

            Assert.NotNull(mapEvent);
            Assert.NotNull(mapEvent.Component);
            Assert.IsType(expectedComponentType, mapEvent.Component);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            Assert.True(Server.ObjectManager.TryGetId(mapEvent.Component, out componentId));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        Assert.NotNull(componentId);
        AssertHostileActionMapEvent(Server, mapEventId!, componentId!, expectedComponentType, target.VillageId, expectedVillageState);
        foreach (var client in Clients)
        {
            AssertHostileActionMapEvent(client, mapEventId!, componentId!, expectedComponentType, target.VillageId, expectedVillageState);
        }
    }

    [Fact]
    public void RaidEventUpdate_LootingPhase_AppliesProgressAndSyncs()
    {
        var (heroId, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        var nativeItemStringId = "grain";
        string? itemId = null;
        RemoveNativeItemObjectFromObjectManagers(nativeItemStringId);
        var villageTypeId = TestEnvironment.CreateRegisteredObject<VillageType>();
        string? mapEventId = null;
        string? componentId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<Village>(target.VillageId, out var village));
            var item = GetNativeItemObject(nativeItemStringId);
            Assert.NotNull(item);
            Assert.False(Server.ObjectManager.TryGetId(item, out _));
            Assert.True(Server.ObjectManager.TryGetObject<VillageType>(villageTypeId, out var villageType));

            using (new AllowedThread())
            {
                mobileParty.MemberRoster.AddToCounts(hero.CharacterObject, 100);
                hero.PartyBelongedTo = mobileParty;
                hero.Gold = 0;
                settlement.ItemRoster.AddToCounts(new EquipmentElement(item), 3);
                villageType._productions = new MBList<(ItemObject, float)>
                {
                    (item, 120f),
                };
                village.VillageType = villageType;
                settlement.SettlementHitPoints = 1f;
                settlement.Village.Hearth = 100f;
                Campaign.Current.MapTimeTracker._deltaTimeInTicks = CampaignTime.Hours(10f).NumTicks;
            }

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);
            Assert.NotNull(mapEvent);
            Assert.IsType<RaidEventComponent>(mapEvent.Component);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            Assert.True(Server.ObjectManager.TryGetId(mapEvent.Component, out componentId));

            var component = (RaidEventComponent)mapEvent.Component;
            var wasFinished = false;
            for (int i = 0; i < 25 && component.RaidDamage <= 0; i++)
            {
                component.Update(ref wasFinished);
            }

            component._raidProductionRewards[item] = 1f;
            MessageBroker.Instance.Publish(component, new RaidProductionRewardsUpdated(component));
            Assert.True(Server.ObjectManager.TryGetId(item, out itemId));

            Assert.True(mapEvent.WasEverInLootingPhase);
            Assert.True(component.RaidDamage > 0);
            Assert.True(settlement.SettlementHitPoints < 1f);
            Assert.True(settlement.Village.Hearth < 100f);
            Assert.True(GetItemAmount(component._raidProductionRewards, item) > 0);
        }, MapEventDisabledMethods);

        TestEnvironment.FlushCoalescer();

        Assert.NotNull(mapEventId);
        Assert.NotNull(componentId);
        Assert.NotNull(itemId);
        AssertRaidProgressOutcome(Server, mapEventId!, componentId!, mobilePartyId, target.SettlementId, target.VillageId, itemId);
        foreach (var client in Clients)
        {
            AssertRaidProgressOutcome(client, mapEventId!, componentId!, mobilePartyId, target.SettlementId, target.VillageId, itemId);
        }
    }

    [Fact]
    public void RaidLootedItems_DefaultNotificationSync_DoesNotDuplicateDedicatedRaidNotification()
    {
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        var itemId = TestEnvironment.CreateRegisteredObject<ItemObject>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(itemId, out var item));
            Assert.NotNull(CreateHostileActionMapEvent(
                mobileParty.Party,
                settlement.Party,
                VillageHostileAction.Raid));

            var lootedItems = new ItemRoster();
            lootedItems.AddToCounts(new EquipmentElement(item), 2);
            DefaultNotificationsCampaignBehavior notificationsBehavior = null;

            DefaultNotificationsCampaignBehaviorPatches.OnItemsLootedPostfix(
                ref notificationsBehavior,
                mobileParty,
                lootedItems);
        }, MapEventDisabledMethods);

        Assert.Empty(Server.InternalMessages.GetMessages<NotifyItemsLooted>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkNotifyItemsLooted>());
    }

    [Fact]
    public void RaidLootedItemsUpdated_ClientRaisesItemsLootedForVanillaPlunderUi()
    {
        var client = Clients.First();
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var itemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var listenerOwner = new object();
        var capturedAmount = 0;

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(client.ObjectManager.TryGetObject<ItemObject>(itemId, out var item));

            CampaignEvents.ItemsLooted.AddNonSerializedListener(listenerOwner, (MobileParty party, ItemRoster lootedItems) =>
            {
                if (party != mobileParty)
                    return;

                capturedAmount = GetItemAmount(lootedItems, item);
            });
        });

        Server.NetworkSentMessages.Clear();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(itemId, out var item));

            var lootedItems = new ItemRoster();
            lootedItems.AddToCounts(new EquipmentElement(item), 2);
            MessageBroker.Instance.Publish(this, new RaidLootedItemsUpdated(mobileParty, lootedItems));
        });

        client.Call(() => CampaignEvents.ItemsLooted.ClearListeners(listenerOwner));

        var message = Server.NetworkSentMessages.GetMessages<NetworkRaidLootedItemsUpdated>().Single();
        Assert.Equal(mobilePartyId, message.PartyId);
        Assert.Contains(itemId, message.ItemIds);
        Assert.Contains(2, message.Amounts);
        Assert.Equal(2, capturedAmount);
    }

    [Theory]
    [InlineData(0f, Village.VillageStates.Looted)]
    [InlineData(0.5f, Village.VillageStates.Normal)]
    public void RaidFinalization_SyncsVillageStateAndDestroysMapEvent(
        float settlementHitPoints,
        Village.VillageStates expectedVillageState)
    {
        var (heroId, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            using (new AllowedThread())
            {
                mobileParty.MemberRoster.AddToCounts(hero.CharacterObject, 1);
                hero.PartyBelongedTo = mobileParty;
            }

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);
            Assert.NotNull(mapEvent);
            mapEvent.MapEventVisual = MockMapEventVisual();
            settlement.SettlementHitPoints = settlementHitPoints;
            mapEvent.BattleState = expectedVillageState == Village.VillageStates.Looted
                ? BattleState.AttackerVictory
                : BattleState.DefenderVictory;

            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            mapEvent.FinalizeEvent();
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        AssertRaidFinalizedOutcome(Server, mapEventId!, target.SettlementId, target.VillageId, expectedVillageState, settlementHitPoints);
        foreach (var client in Clients)
        {
            AssertRaidFinalizedOutcome(client, mapEventId!, target.SettlementId, target.VillageId, expectedVillageState, settlementHitPoints);
        }
    }

    [Theory]
    [InlineData(BattleSideEnum.Defender, true)]
    [InlineData(BattleSideEnum.Defender, false)]
    [InlineData(BattleSideEnum.Attacker, true)]
    public void RaidSettlementLeave_DetachesOnlyARequestingDefender(BattleSideEnum side, bool requested)
    {
        var client = Clients.First();
        var (heroId, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        var aiPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var aiTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        string? mapEventId = null;
        var detaches = requested && side == BattleSideEnum.Defender;
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)))
            .ToList();

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(client.NetPeer, out var player));
            Assert.Equal(mobilePartyId, player.MobilePartyId);
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(aiPartyId, out var ai));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(aiTroopId, out var troop));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            party.MemberRoster.AddToCounts(hero.CharacterObject, 1);
            hero.PartyBelongedTo = party;
            ai.MemberRoster.AddToCounts(troop, 1);
            EnterSettlementAction.ApplyForParty(party, settlement);
            settlement.SettlementHitPoints = 1f;
            var mapEvent = CreateHostileActionMapEvent(ai.Party, settlement.Party, VillageHostileAction.Raid);
            party.Party.MapEventSide = side == BattleSideEnum.Defender ? mapEvent.DefenderSide : mapEvent.AttackerSide;
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, disabledMethods);

        EnableHeadlessEncounterFinish(client);
        var encounter = SetMockPlayerEncounter(client);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(client.ObjectManager.TryGetObject<Village>(target.VillageId, out var village));
            using (new AllowedThread())
            {
                settlement.SetSettlementComponent(village);
                Campaign.Current.MainParty = party;
                party._currentSettlement = settlement;
            }
            encounter.EncounterSettlementAux = settlement;
            // Only the attacker owns a raid battle; village defenders keep their pre-raid encounter.
            if (side == BattleSideEnum.Attacker)
            {
                encounter._mapEvent = party.MapEvent;
                Assert.Same(party.MapEvent, PlayerEncounter.Battle);
            }
            else
                Assert.Null(PlayerEncounter.Battle);
            Assert.Equal(side, party.Party.Side);
            Assert.NotNull(party.MapEvent);
            Campaign.Current.MapStateData.GameMenuId = side == BattleSideEnum.Defender ? "village" : "raiding_village";
        });

        Server.NetworkSentMessages.Clear();
        client.NetworkSentMessages.Clear();
        if (requested)
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
                client.Resolve<IMessageBroker>().Publish(this, new EndSettlementEncounterAttempted(party));
            }, disabledMethods);
            Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestEndSettlementEncounter>());
            Assert.Equal(SettlementEncounterLeaveOutcome.Applied,
                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkSettlementEncounterLeaveResult>()).Outcome);
        }
        else
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
                LeaveSettlementAction.ApplyForParty(party);
            }, disabledMethods);
        }

        var departures = Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>();
        if (detaches)
        {
            var departure = Assert.Single(departures);
            Assert.Equal(GetPartyBaseId(mobilePartyId), departure.PartyId);
            Assert.False(departure.FinishLocalMenus);
        }
        else
            Assert.Empty(departures);
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkMapEventFinalizeAttempted>());

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(aiPartyId, out var ai));
                Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out var mapEvent));
                Assert.Null(party.CurrentSettlement);
                Assert.Equal(detaches, party.MapEvent == null);
                Assert.Same(mapEvent, ai.MapEvent);
                Assert.False(mapEvent.IsFinalized);
                Assert.Equal(BattleSideEnum.None, mapEvent.WinningSide);
            }, disabledMethods);
        }
        client.Call(() =>
        {
            if (side == BattleSideEnum.Defender)
            {
                Assert.Null(PlayerEncounter.Current);
                Assert.Null(Campaign.Current.MapStateData.GameMenuId);
            }
            else
            {
                Assert.Same(encounter, PlayerEncounter.Current);
                Assert.Equal("raiding_village", Campaign.Current.MapStateData.GameMenuId);
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RaidFinalization_LateReplyPreservesVillageEncounter(bool repeatFinalizeRequest)
    {
        var owner = Clients.First();
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        EnableHeadlessEncounterFinish(owner);
        var encounter = SetMockPlayerEncounter(owner);
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)))
            .ToList();

        owner.Call(() =>
        {
            Assert.True(owner.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.True(owner.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(owner.ObjectManager.TryGetObject<Village>(target.VillageId, out var village));
            using (new AllowedThread())
            {
                settlement.SetSettlementComponent(village);
                Campaign.Current.MainParty = party;
                party._currentSettlement = settlement;
            }
            encounter.EncounterSettlementAux = settlement;
            Campaign.Current.MapStateData.GameMenuId = "village";
            Assert.True(settlement.IsVillage);
            Assert.Null(PlayerEncounter.Battle);
            Assert.Null(party.MapEvent);
        }, disabledMethods);

        // The reset has already opened a new village encounter when an old reply reaches this client.
        using var finish = new MethodCallRecorder(AccessTools.Method(typeof(PlayerEncounter), nameof(PlayerEncounter.Finish)));
        using var menuExit = new MethodCallRecorder(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)));
        Server.NetworkSentMessages.Clear();
        owner.Call(() =>
        {
            if (repeatFinalizeRequest)
                owner.Resolve<INetwork>().SendAll(new NetworkMapEventFinalizeAttempted("already-finalized-raid"));
            else
                owner.SimulateMessage(Server.NetPeer, new NetworkMapEventFinalized("already-finalized-raid"));

            Assert.Same(encounter, PlayerEncounter.Current);
            Assert.True(owner.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.Same(encounter.EncounterSettlementAux, party.CurrentSettlement);
            Assert.Null(party.MapEvent);
            Assert.Equal("village", Campaign.Current.MapStateData.GameMenuId);
        }, disabledMethods);
        Assert.Equal(0, finish.Count);
        Assert.Equal(0, menuExit.Count);
        if (repeatFinalizeRequest)
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventFinalized>());
    }

    [Fact]
    public void CompletedRaidSimulation_ReinforcedRaid_ResumesRaidingAgain()
    {
        using var result = CompleteRaidSimulationAndLoot();
        var client = result.Client;
        var context = result.Context;
        AssertRaidContinuationPresented(result);

        var reopenedEventId = ReopenRaidWithReinforcement(result);
        Server.NetworkSentMessages.Clear();
        StartBattleSimulation(client, new RaidMapEventContext(reopenedEventId,
            context.AttackerMobilePartyId, context.AttackerPartyId, context.SettlementId, context.OwnerFactionId));
        Server.Call(() =>
        {
            var raid = Server.GetRegisteredObject<MapEvent>(reopenedEventId);
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(client.NetPeer, new NetworkAdvanceBattleSimulation(reopenedEventId, 1));
            raid.BattleState = BattleState.AttackerVictory;
            AdvanceSimulationUntilFinished(client, reopenedEventId);
            Assert.True(raid.IsFinalized);
            Assert.Equal(2, result.Ended.Count);
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(reopenedEventId, out _));
        }, MapEventDisabledMethods);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptRaidContinuation>());
        WalkReopenedResultScreens(result);
        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestVillageHostileAction>());
        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestCreateMapEvent>());
        client.Call(() =>
        {
            Assert.NotNull(MobileParty.MainParty.MapEvent);
            Assert.NotEqual(reopenedEventId, MobileParty.MainParty.MapEvent.StringId);
            Assert.False(MobileParty.MainParty.MapEvent.IsFinalized);
            Assert.Equal(BattleSideEnum.Attacker, MobileParty.MainParty.Party.Side);
            Assert.True(client.ObjectManager.TryGetId(MobileParty.MainParty.MapEvent, out _));
        }, MapEventDisabledMethods);
        Server.Call(() =>
        {
            var raid = Server.GetRegisteredObject<MobileParty>(context.AttackerMobilePartyId).MapEvent;
            Assert.NotNull(raid);
            Assert.True(raid.IsRaid);
            Assert.False(raid.IsFinalized);
            Assert.True(Server.ObjectManager.TryGetId(raid, out var id));
            Assert.NotEqual(reopenedEventId, id);
            Assert.Equal(2, result.Ended.Count);
        }, MapEventDisabledMethods);
    }

    private string ReopenRaidWithReinforcement(CompletedRaidSimulation result)
    {
        var client = result.Client;
        var context = result.Context;
        string reopenedEventId = null;
        Server.Call(() =>
        {
            var raid = Server.GetRegisteredObject<MobileParty>(context.AttackerMobilePartyId).MapEvent;
            var reinforcement = GameObjectCreator.CreateInitializedObject<MobileParty>();
            reinforcement.MemberRoster.AddToCounts(Server.GetRegisteredObject<CharacterObject>(result.TroopId), 1);
            AddSyntheticMapEventParty(raid.DefenderSide, reinforcement.Party);
            Assert.True(Server.ObjectManager.TryGetId(raid, out reopenedEventId));
        }, MapEventDisabledMethods);
        client.Call(() =>
        {
            var reopened = PlayerEncounter.Current;
            reopened._mapEvent = MobileParty.MainParty.MapEvent;
            reopened.EncounterState = PlayerEncounterState.Wait;
            reopened.BattleSimulation = new BattleSimulation(null, null);
            reopened._alternativeReceivedLootShips = new List<TaleWorlds.CampaignSystem.Naval.Ship>();
            var mapState = Game.Current.GameStateManager.GameStates.OfType<MapState>().Single();
            mapState._battleSimulation = reopened.BattleSimulation;
        }, MapEventDisabledMethods);
        return reopenedEventId;
    }

    private void WalkReopenedResultScreens(CompletedRaidSimulation result)
    {
        var client = result.Client;
        client.Call(() =>
        {
            var reopened = PlayerEncounter.Current;
            var states = Game.Current.GameStateManager;
            var mapState = states.GameStates.OfType<MapState>().Single();
            using (new AllowedThread())
            {
                reopened.RosterToReceiveLootMembers.AddToCounts(client.GetRegisteredObject<CharacterObject>(result.TroopId), 1);
                reopened.RosterToReceiveLootItems.AddToCounts(client.GetRegisteredObject<ItemObject>(result.ItemId), 1);
            }
            Assert.Equal(PlayerEncounterState.CaptureHeroes, reopened.EncounterState);
            mapState.OnMapModeTick(0.1f);
            Assert.Equal(PlayerEncounterState.CaptureHeroes, reopened.EncounterState);
            mapState.EndBattleSimulation();
            reopened.BattleSimulation.OnFinished();
            mapState.OnMapModeTick(0.1f);
            Assert.IsType<PartyState>(states.ActiveState);
            reopened.OnPlayerLootMembersAndPrisonerEnd(null, null, null, null, null, null, false);
            CloseTopGameState(states);
            mapState.OnMapModeTick(0.1f);
            Assert.IsType<InventoryState>(states.ActiveState);
            Assert.Same(reopened, PlayerEncounter.Current);
            CloseTopGameState(states);
            client.NetworkSentMessages.Clear();
            mapState.OnMapModeTick(0.1f);
            client.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
            Assert.NotSame(reopened, PlayerEncounter.Current);
        }, MapEventDisabledMethods.Concat(new[]
        {
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)),
            AccessTools.Method(typeof(Campaign), nameof(Campaign.RealTick)),
            AccessTools.Method(typeof(Campaign), nameof(Campaign.Tick)),
        }).ToArray());
    }

    // Arranges a raid simulation, completes it with an attacker victory, walks the native party
    // and loot screens on the client, then requests approval for the continuation. The patches
    // and recorders stay installed until the result is disposed.
    private CompletedRaidSimulation CompleteRaidSimulationAndLoot()
    {
        var client = Clients.First();
        var context = CreateHostileActionWithOnePlayerParty(VillageHostileAction.Raid);
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        client.Call(() => client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne"));
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var itemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        EnableHeadlessEncounterFinish(client);
        var encounter = SetMockPlayerEncounter(client, mapEventId: context.MapEventId);
        client.Call(() =>
        {
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(context.AttackerMobilePartyId);
            var mapEvent = encounter._mapEvent;
            encounter._attackerParty = MobileParty.MainParty.Party;
            encounter._defenderParty = mapEvent.MapEventSettlement.Party;
            encounter._encounteredParty = encounter._defenderParty;
            encounter.PlayerSide = BattleSideEnum.Attacker;
            encounter.ForceRaid = true;
            encounter.BattleSimulation = new BattleSimulation(null, null);
            encounter._alternativeReceivedLootShips = new List<TaleWorlds.CampaignSystem.Naval.Ship>();
            var mapState = Game.Current.GameStateManager.CreateState<MapState>();
            mapState._battleSimulation = encounter.BattleSimulation;
            Game.Current.GameStateManager._gameStates.Add(mapState);
        }, MapEventDisabledMethods);

        InstallResultScreenPatches(out var harmony, out var menus);
        var result = new CompletedRaidSimulation(client, context, encounter, troopId, itemId, this, harmony, menus);
        try
        {
            Server.Call(() => CampaignEvents.MapEventEnded.AddNonSerializedListener(this, result.Ended.Add));
            StartBattleSimulation(client, context);
            Server.Call(() =>
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(context.MapEventId);
                Server.Resolve<IMessageBroker>().Publish(client.NetPeer,
                    new NetworkAdvanceBattleSimulation(context.MapEventId, 1));
                mapEvent.BattleState = BattleState.AttackerVictory;
                AdvanceSimulationUntilFinished(client, context.MapEventId);
                Assert.True(mapEvent.IsFinalized);
                Assert.Single(result.Ended);
                Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _));
            }, MapEventDisabledMethods);
            // The completion finalized through BattleFinalizeHandler, which told the leader's client
            // to request the continuation once the result screens are done.
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionDenied>());
            var started = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptRaidContinuation>());
            Assert.Equal(context.SettlementId, started.SettlementId);

            WalkInitialResultScreens(result);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private void WalkInitialResultScreens(CompletedRaidSimulation result)
    {
        var client = result.Client;
        var encounter = result.Encounter;
        client.Call(() =>
        {
            Assert.Equal(PlayerEncounterState.CaptureHeroes, encounter.EncounterState);
            using (new AllowedThread())
            {
                encounter.RosterToReceiveLootMembers.AddToCounts(client.GetRegisteredObject<CharacterObject>(result.TroopId), 1);
                encounter.RosterToReceiveLootItems.AddToCounts(client.GetRegisteredObject<ItemObject>(result.ItemId), 1);
            }
            var states = Game.Current.GameStateManager;
            var mapState = states.GameStates.OfType<MapState>().Single();
            var starter = new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager);
            starter.AddGameMenu("encounter", "Encounter", _ => { });
            starter.AddGameMenu("raiding_village", "Raiding village", _ => { });
            mapState._menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            mapState._menuContext.GameMenu = Campaign.Current.GameMenuManager.GetGameMenu("encounter");
            result.Simulation = encounter.BattleSimulation;
            mapState.EndBattleSimulation();
            result.Simulation.OnFinished();
            PlayerEncounter.Update();
            Assert.IsType<PartyState>(states.ActiveState);
            Assert.Same(encounter, PlayerEncounter.Current);
            Assert.DoesNotContain("raiding_village", result.Menus.MenusFor(client));
            client.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
            Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestVillageHostileAction>());

            encounter.OnPlayerLootMembersAndPrisonerEnd(null, null, null, null, null, null, false);
            CloseTopGameState(states);
            PlayerEncounter.Update();
            Assert.IsType<InventoryState>(states.ActiveState);
            Assert.Same(encounter, PlayerEncounter.Current);
            Assert.DoesNotContain("raiding_village", result.Menus.MenusFor(client));
            client.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
            Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestVillageHostileAction>());

            CloseTopGameState(states);
            client.NetworkSentMessages.Clear();
            Server.NetworkSentMessages.Clear();
            client.Resolve<IPlayerEncounterInterface>().UpdateInternalAfterBattle(encounter);
            client.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
        }, MapEventDisabledMethods.Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast))));
    }

    private static void InstallResultScreenPatches(
        out Harmony lootScreens,
        out MethodCallRecorder menus)
    {
        lootScreens = new Harmony($"raid-result-ui.{Guid.NewGuid()}");
        lootScreens.Patch(AccessTools.Method(typeof(PartyScreenHelper), nameof(PartyScreenHelper.OpenScreenAsLoot)),
            prefix: new HarmonyMethod(typeof(MapEventTestBase), nameof(OpenLootPartyScreen)));
        lootScreens.Patch(AccessTools.Method(typeof(InventoryScreenHelper), nameof(InventoryScreenHelper.OpenScreenAsLoot)),
            prefix: new HarmonyMethod(typeof(MapEventTestBase), nameof(OpenLootInventoryScreen)));
        menus = RecordMenuSwitches();
    }

    // Records, and skips, every menu the client opens.
    private static MethodCallRecorder RecordMenuSwitches() => new MethodCallRecorder(Priority.First,
        AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)),
        AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu)));

    private void AdvanceSimulationUntilFinished(EnvironmentInstance pacer, string mapEventId)
    {
        var broker = Server.Resolve<IMessageBroker>();
        for (var advance = 0; advance < MaxAdvancesToFinish &&
             !Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>().Any(); advance++)
            broker.Publish(pacer.NetPeer, new NetworkAdvanceBattleSimulation(mapEventId, 1));

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
    }

    private static void CloseTopGameState(GameStateManager states) =>
        states._gameStates.RemoveAt(states._gameStates.Count - 1);

    private void AssertRaidContinuationPresented(CompletedRaidSimulation result)
    {
        var client = result.Client;
        var context = result.Context;
        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestVillageHostileAction>());
        var createRequests = client.NetworkSentMessages.GetMessages<NetworkRequestCreateMapEvent>();
        Assert.Single(createRequests);
        var createdReplies = Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>().ToList();
        Assert.Single(createdReplies);
        Assert.Equal(MapEventCreationOutcome.Created, createdReplies[0].Outcome);

        client.Call(() =>
        {
            Assert.NotNull(PlayerEncounter.Current);
            Assert.NotSame(result.Encounter, PlayerEncounter.Current);
            Assert.NotNull(MobileParty.MainParty.MapEvent);
            Assert.NotSame(result.Simulation.MapEvent, MobileParty.MainParty.MapEvent);
            Assert.True(MobileParty.MainParty.MapEvent.IsRaid);
            Assert.False(MobileParty.MainParty.MapEvent.HasWinner);
        }, MapEventDisabledMethods);
        Server.Call(() =>
        {
            Assert.Single(result.Ended);
            var raid = Server.GetRegisteredObject<MobileParty>(context.AttackerMobilePartyId).MapEvent;
            Assert.NotNull(raid);
            Assert.True(raid.IsRaid);
            Assert.False(raid.HasWinner);
            Assert.Equal(Village.VillageStates.BeingRaided, raid.MapEventSettlement.Village.VillageState);
        }, MapEventDisabledMethods);
    }

    private sealed class CompletedRaidSimulation : IDisposable
    {
        private readonly VillageHostileActionTests test;
        private Harmony lootScreens;
        private MethodCallRecorder menus;

        public CompletedRaidSimulation(
            EnvironmentInstance client,
            RaidMapEventContext context,
            PlayerEncounter encounter,
            string troopId,
            string itemId,
            VillageHostileActionTests test,
            Harmony lootScreens,
            MethodCallRecorder menus)
        {
            Client = client;
            Context = context;
            Encounter = encounter;
            TroopId = troopId;
            ItemId = itemId;
            this.test = test;
            this.lootScreens = lootScreens;
            this.menus = menus;
        }

        public EnvironmentInstance Client { get; }
        public RaidMapEventContext Context { get; }
        public PlayerEncounter Encounter { get; }
        public string TroopId { get; }
        public string ItemId { get; }
        public BattleSimulation Simulation { get; set; }
        public List<MapEvent> Ended { get; } = new List<MapEvent>();
        public MethodCallRecorder Menus => menus;

        public void Dispose()
        {
            lootScreens?.UnpatchAll(lootScreens.Id);
            menus?.Dispose();
            test.Server.Call(() => CampaignEvents.MapEventEnded.ClearListeners(test));
        }
    }

    [Fact]
    public void RaidSimulationResult_WithLiveMapEvent_UsesCoopEncounterFinish()
    {
        var client = Clients.First();
        var (heroId, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            using (new AllowedThread())
            {
                mobileParty.MemberRoster.AddToCounts(hero.CharacterObject, 1);
                hero.PartyBelongedTo = mobileParty;
                settlement.Party.MemberRoster.AddToCounts(defenderTroop, 1);
                settlement.SettlementHitPoints = 0.5f;
            }

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);
            mapEvent._battleState = BattleState.AttackerVictory;

            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        EnableHeadlessEncounterFinish(client);
        var encounter = SetMockPlayerEncounter(client, mapEventId: mapEventId);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out var mapEvent));

            using (new AllowedThread())
            {
                Campaign.Current.MainParty = mobileParty;
            }

            // The server fixture writes the backing field, so seed the completed result on this replica too.
            mapEvent._battleState = BattleState.AttackerVictory;
            Assert.True(mapEvent.HasWinner);

            encounter.ForceRaid = true;
            encounter.EncounterState = PlayerEncounterState.Wait;

            Assert.Same(mapEvent, MapEvent.PlayerMapEvent);
            Assert.True(PlayerEncounterPatches.UpdatePrefix());

            encounter.EncounterState = PlayerEncounterState.End;
        }, MapEventDisabledMethods);

        Server.NetworkSentMessages.Clear();
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)))
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)))
            .ToList();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        client.Call(() => Assert.False(PlayerEncounterPatches.UpdatePrefix()), disabledMethods);

        var started = Server.NetworkSentMessages.GetMessages<NetworkPromptRaidContinuation>().Single();
        Assert.Equal(target.SettlementId, started.SettlementId);

        Server.Call(() =>
        {
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out _));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            Assert.Null(mobileParty.MapEvent);
            Assert.Equal(Village.VillageStates.Normal, settlement.Village.VillageState);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void ForceSuppliesSimulationResult_WithLiveMapEvent_UsesVanillaEncounterEnd()
    {
        var client = Clients.First();
        var (heroId, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            using (new AllowedThread())
            {
                mobileParty.MemberRoster.AddToCounts(hero.CharacterObject, 1);
                hero.PartyBelongedTo = mobileParty;
            }

            var mapEvent = CreateHostileActionMapEvent(
                mobileParty.Party,
                settlement.Party,
                VillageHostileAction.ForceSupplies);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        var encounter = SetMockPlayerEncounter(client, mapEventId: mapEventId);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out var mapEvent));

            using (new AllowedThread())
            {
                Campaign.Current.MainParty = mobileParty;
            }

            encounter.ForceSupplies = true;
            encounter.EncounterState = PlayerEncounterState.End;

            Assert.Same(mapEvent, MapEvent.PlayerMapEvent);
            Assert.True(PlayerEncounterPatches.UpdatePrefix());
        }, MapEventDisabledMethods);
    }

    // #2619: the client can't take its party out of the village it forced, so after the result screens the leader
    // goes back in like vanilla and leaves from the village menu, instead of staying inside with no menu.
    [Fact]
    public void ForceSuppliesBattleWon_LeaderReentersTheVillageAndLeaves()
    {
        var client = Clients.First();
        var (context, encounter) = ArrangeForcedVillageEncounter(client, VillageHostileAction.ForceSupplies);
        client.Call(() =>
        {
            encounter.BattleSimulation = new BattleSimulation(null, null);
            encounter._alternativeReceivedLootShips = new List<TaleWorlds.CampaignSystem.Naval.Ship>();
            var mapState = Game.Current.GameStateManager.CreateState<MapState>();
            mapState._battleSimulation = encounter.BattleSimulation;
            Game.Current.GameStateManager._gameStates.Add(mapState);
        }, MapEventDisabledMethods);

        InstallResultScreenPatches(out var lootScreens, out var menus);
        try
        {
            StartBattleSimulation(client, context);
            Server.Call(() =>
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(context.MapEventId);
                // The harness cant simulate a combat round, so the attackers win outright and the next advance
                // finishes the simulation the way a won auto resolve does.
                mapEvent.BattleState = BattleState.AttackerVictory;
                AdvanceSimulationUntilFinished(client, context.MapEventId);
                Assert.True(mapEvent.IsFinalized);
            }, MapEventDisabledMethods);

            client.NetworkSentMessages.Clear();
            client.Call(() =>
            {
                var states = Game.Current.GameStateManager;
                var simulation = encounter.BattleSimulation;
                states.GameStates.OfType<MapState>().Single().EndBattleSimulation();
                simulation.OnFinished();
                // The simulation decides whether there are prisoners, so close whichever result screens open.
                for (var step = 0; step < MaxResultScreenSteps && PlayerEncounter.Current != null; step++)
                {
                    PlayerEncounter.Update();
                    if (states.ActiveState is PartyState or InventoryState)
                        CloseTopGameState(states);
                }
                Assert.Null(PlayerEncounter.Current);
            }, MapEventDisabledMethods.Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast))));

            Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestStartSettlementEncounter>());
            client.Call(() =>
            {
                Assert.NotNull(PlayerEncounter.Current);
                Assert.Same(client.GetRegisteredObject<Settlement>(context.SettlementId),
                    PlayerEncounter.Current.EncounterSettlementAux);
                Assert.Null(MobileParty.MainParty.MapEvent);
            }, MapEventDisabledMethods);
            // Vanilla's village_outside init switches to the village menu.
            Assert.Equal("village_outside", menus.MenusFor(client).Last());

            LeaveVillageFromMenu(client, context.AttackerMobilePartyId);
        }
        finally
        {
            lootScreens.UnpatchAll(lootScreens.Id);
            menus.Dispose();
        }
    }

    // #2619: when the village gives in as the encounter opens, the client shows the force supplies menu and reports the
    // win. The server's finalize closes that menu, so the leader goes back into the village and leaves from there.
    [Fact]
    public void ForceSuppliesGiveIn_FinalizeSendsTheLeaderBackIntoTheVillage()
    {
        var client = Clients.First();
        var (context, encounter) = ArrangeForcedVillageEncounter(client, VillageHostileAction.ForceSupplies);
        StageMenuContext(client, ForceSuppliesMenuId);
        using var menus = RecordMenuSwitches();
        client.NetworkSentMessages.Clear();

        // Vanilla's give in (UpdateVillageHostileActionEncounter) sets this winner as it opens the menu.
        client.Call(() => MobileParty.MainParty.MapEvent.SetOverrideWinner(BattleSideEnum.Attacker),
            MapEventDisabledMethods);

        Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _)));
        AssertLeaderReenteredVillage(client, menus, encounter, context.SettlementId);

        LeaveVillageFromMenu(client, context.AttackerMobilePartyId);
    }

    [Theory]
    [InlineData(VillageHostileAction.ForceSupplies, ForceSuppliesMenuId)]
    [InlineData(VillageHostileAction.ForceVolunteers, ForceVolunteersMenuId)]
    public void UndefendedForceActionContinue_ConcludesAndSendsLeaderBackIntoVillage(
        VillageHostileAction action,
        string menuId)
    {
        var client = Clients.First();
        var (context, encounter) = ArrangeForcedVillageEncounter(client, action);
        WoundAllDefenders(context.MapEventId);
        RegisterRealVillageHostileActionMenus(client);
        StageMenuContext(client, menuId);
        using var menus = RecordMenuSwitches();
        client.NetworkSentMessages.Clear();

        InvokeRegisteredForceActionContinueOption(client, menuId);

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConcludeForceAction>());
        Assert.Equal(context.MapEventId, request.MapEventId);
        AssertServerForceActionConcluded(context);
        AssertLeaderReenteredVillage(client, menus, encounter, context.SettlementId);

        LeaveVillageFromMenu(client, context.AttackerMobilePartyId);
    }

    [Fact]
    public void ForceSuppliesContinue_WithHelpAttackerJoiner_LeaderReentersVillageAndJoinerCloses()
    {
        var clients = Clients.ToArray();
        var leader = clients[0];
        var joiner = clients[1];
        var context = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.ForceSupplies);
        leader.Call(() => leader.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne"));
        joiner.Call(() => joiner.Resolve<IControllerIdProvider>().SetControllerId("PlayerTwo"));

        string joinerMobilePartyId = null!;
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("PlayerTwo", out var player));
            joinerMobilePartyId = player.MobilePartyId;
        }, MapEventDisabledMethods);

        PlaceAttackerInVillage(context);
        var leaderEncounter = SetupForceActionEncounter(leader, context, VillageHostileAction.ForceSupplies);

        using var menus = RecordMenuSwitches();
        JoinForceActionAsHelpAttacker(joiner, context, joinerMobilePartyId);

        // Vanilla Help Attackers opens siege strategies for an undefended non-raid join.
        Assert.Equal(new[] { "menu_siege_strategies" }, menus.MenusFor(joiner));
        menus.Clear();
        // The recorder skipped that switch, so leave the joiner in the menu vanilla opened, not join_encounter.
        StageMenuContext(joiner, "menu_siege_strategies");
        RegisterRealVillageHostileActionMenus(leader);
        StageMenuContext(leader, ForceSuppliesMenuId);
        leader.NetworkSentMessages.Clear();
        joiner.NetworkSentMessages.Clear();

        InvokeRegisteredForceActionContinueOption(leader, ForceSuppliesMenuId);

        var request = Assert.Single(leader.NetworkSentMessages.GetMessages<NetworkRequestConcludeForceAction>());
        Assert.Equal(context.MapEventId, request.MapEventId);
        AssertServerForceActionConcluded(context);
        Assert.Empty(joiner.NetworkSentMessages.GetMessages<NetworkRequestStartSettlementEncounter>());
        Assert.Empty(menus.MenusFor(joiner));
        joiner.Call(() =>
        {
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(MobileParty.MainParty.MapEvent);
        }, MapEventDisabledMethods);

        AssertLeaderReenteredVillage(leader, menus, leaderEncounter, context.SettlementId);
        LeaveVillageFromMenu(leader, context.AttackerMobilePartyId);
    }

    [Theory]
    [InlineData(VillageHostileAction.ForceSupplies, ForceSuppliesMenuId)]
    [InlineData(VillageHostileAction.ForceVolunteers, ForceVolunteersMenuId)]
    public void ForceActionContinue_StaleClientWhenServerHasHealthyDefenders_DeniesAndReturnsToEncounter(
        VillageHostileAction action, string menuId)
    {
        var client = Clients.First();
        var (context, _) = ArrangeForcedVillageEncounter(client, action);
        // Simulate a stale client roster where a defender joined on the server before replication reached the client.
        ClearDefenderRosters(context.MapEventId, client);
        ArrangeForceActionDenialMenu(client, menuId);
        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();

        InvokeRegisteredForceActionContinueOption(client, menuId);

        AssertDeniedToEncounter(client, context.MapEventId);
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkChangeBattleState>());
        client.Call(() =>
        {
            var mapEvent = client.GetRegisteredObject<MapEvent>(context.MapEventId);
            Assert.Equal(BattleState.None, mapEvent.BattleState);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void ForceSuppliesContinue_ActiveBattleClaim_DeniesThenAllowsRetryAfterClaimReleases()
    {
        var client = Clients.First();
        var (context, encounter) = ArrangeForcedVillageEncounter(client, VillageHostileAction.ForceSupplies);
        WoundAllDefenders(context.MapEventId);
        ArrangeForceActionDenialMenu(client, ForceSuppliesMenuId);
        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();

        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(context.MapEventId)),
            MapEventDisabledMethods);
        try
        {
            InvokeRegisteredForceActionContinueOption(client, ForceSuppliesMenuId);
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(context.MapEventId), MapEventDisabledMethods);
        }

        AssertDeniedToEncounter(client, context.MapEventId);

        // The denial suppression ended when that return switch finished, so a subsequent encounter menu init on the
        // same map event once the claim is released runs vanilla's undefended check again and lets Continue conclude.
        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            GameMenu.SwitchToMenu("encounter");
            Assert.Equal(ForceSuppliesMenuId, Campaign.Current.CurrentMenuContext?.GameMenu?.StringId);
        }, MapEventDisabledMethods);

        using var menus = RecordMenuSwitches();
        InvokeRegisteredForceActionContinueOption(client, ForceSuppliesMenuId);

        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConcludeForceAction>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConcludeForceActionDenied>());
        AssertServerForceActionConcluded(context);
        AssertLeaderReenteredVillage(client, menus, encounter, context.SettlementId);
    }

    [Fact]
    public void ForceSuppliesContinue_FromJoinedNonLeaderAttacker_ServerConcludesAtCurrentHostEpoch()
    {
        var requester = Clients.Last();
        var context = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.ForceSupplies);

        const int HostEpoch = 7;
        // A host assignment can remain after the battle mode claim has cleared.
        Server.Call(() => Server.Resolve<IBattleHostRegistry>().Set(
            context.MapEventId, new BattleHostAssignment("PlayerOne", Array.Empty<string>(), HostEpoch)));

        Server.InternalMessages.Clear();
        Server.NetworkSentMessages.Clear();
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(requester.NetPeer,
            new NetworkRequestConcludeForceAction(context.MapEventId)), MapEventDisabledMethods);

        AssertServerForceActionConcluded(context);
        var conclusion = Assert.Single(Server.InternalMessages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Equal(context.MapEventId, conclusion.MapEventId);
        Assert.Equal(HostEpoch, conclusion.HostEpoch);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConcludeForceActionDenied>());
    }

    [Fact]
    public void ForceSuppliesContinue_TwoClicksBeforeServerReply_ConcludesOnceWithoutErrors()
    {
        var client = Clients.First();
        var (context, encounter) = ArrangeForcedVillageEncounter(client, VillageHostileAction.ForceSupplies);
        WoundAllDefenders(context.MapEventId);
        RegisterRealVillageHostileActionMenus(client);
        StageMenuContext(client, ForceSuppliesMenuId);
        using var menus = RecordMenuSwitches();
        client.NetworkSentMessages.Clear();
        Server.InternalMessages.Clear();

        using var errors = new ForceActionErrorCapture();
        var router = client.Resolve<TestNetworkRouter>();
        router.PauseLink(Server.NetPeer, client.NetPeer);
        try
        {
            InvokeRegisteredForceActionContinueOption(client, ForceSuppliesMenuId);
            InvokeRegisteredForceActionContinueOption(client, ForceSuppliesMenuId);

            Assert.Equal(2, client.NetworkSentMessages.GetMessages<NetworkRequestConcludeForceAction>().Count());
        }
        finally
        {
            router.ResumeLink(Server.NetPeer, client.NetPeer);
        }

        client.Call(() => router.RunUntilIdle(), MapEventDisabledMethods);

        Assert.Empty(errors.Lines);
        Assert.Single(Server.InternalMessages.GetMessages<AuthoritativeBattleConclusionRequested>());
        AssertServerForceActionConcluded(context);
        AssertLeaderReenteredVillage(client, menus, encounter, context.SettlementId);
    }

    /// <summary>
    /// Captures errors from a second Continue, including failures to apply the battle result, on this test's thread.
    /// </summary>
    private sealed class ForceActionErrorCapture : IDisposable
    {
        private static readonly string[] Fragments =
        {
            "Failed to get", // a registry lookup for a battle or party the first Continue already removed
            "ForceAction", // an error from the force-action handlers
            nameof(NetworkChangeBattleState), // a failure applying the battle result
        };
        private readonly int threadId = System.Environment.CurrentManagedThreadId;

        public ForceActionErrorCapture() =>
            OutputSinkManager.AddLogCallback(Record, LogEventLevel.Error);

        public List<string> Lines { get; } = new List<string>();

        private void Record(string message)
        {
            if (System.Environment.CurrentManagedThreadId != threadId) return;
            if (!Fragments.Any(message.Contains)) return;

            Lines.Add(message);
        }

        public void Dispose() => OutputSinkManager.RemoveLogCallback(Record);
    }

    private void AssertServerBattleStillOpen(string mapEventId)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.Equal(BattleState.None, mapEvent.BattleState);
        }, MapEventDisabledMethods);
    }

    private void AssertServerForceActionConcluded(RaidMapEventContext context)
    {
        Server.Call(() =>
        {
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _));
            var settlement = Server.GetRegisteredObject<Settlement>(context.SettlementId);
            Assert.Equal(Village.VillageStates.Normal, settlement.Village.VillageState);
            Assert.True(Server.Resolve<IVillageHostileActionInterface>().TryGetForceActionCooldown(settlement, out _));
        }, MapEventDisabledMethods);
    }

    private void AssertLeaderReenteredVillage(
        EnvironmentInstance client, MethodCallRecorder menus, PlayerEncounter previousEncounter, string settlementId)
    {
        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestStartSettlementEncounter>());
        Assert.Equal(new[] { "village_outside" }, menus.MenusFor(client));
        client.Call(() =>
        {
            Assert.NotNull(PlayerEncounter.Current);
            Assert.NotSame(previousEncounter, PlayerEncounter.Current);
            Assert.Same(client.GetRegisteredObject<Settlement>(settlementId),
                PlayerEncounter.Current.EncounterSettlementAux);
        }, MapEventDisabledMethods);
    }

    private void ArrangeForceActionDenialMenu(EnvironmentInstance client, string menuId)
    {
        // Encounter menu initialization needs the state vanilla sets before opening it.
        client.Call(() => PlayerEncounter.Current.EncounterState = PlayerEncounterState.Wait);
        RegisterRealEncounterMenu(client);
        RegisterRealVillageHostileActionMenus(client);
        StageMenuContext(client, menuId);
    }

    private void AssertDeniedToEncounter(EnvironmentInstance client, string mapEventId)
    {
        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestConcludeForceAction>());
        var denied = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkConcludeForceActionDenied>());
        Assert.Equal(mapEventId, denied.MapEventId);
        client.Call(() => Assert.Equal("encounter", Campaign.Current.CurrentMenuContext?.GameMenu?.StringId),
            MapEventDisabledMethods);
        AssertServerBattleStillOpen(mapEventId);
    }

    private void WoundAllDefenders(string mapEventId)
    {
        var woundedTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var mapEvent = instance.GetRegisteredObject<MapEvent>(mapEventId);
                using (new AllowedThread())
                {
                    var woundedTroop = instance.GetRegisteredObject<CharacterObject>(woundedTroopId);
                    Assert.False(woundedTroop.IsHero);
                    // Client copies of a test troop arrive without skills, and vanilla's village surrender check reads them.
                    woundedTroop.DefaultCharacterSkills ??= new MBCharacterSkills();
                    foreach (var defender in mapEvent.PartiesOnSide(BattleSideEnum.Defender))
                        ReplaceWithOneWoundedRegular(defender.Party, woundedTroop);
                }
            }, MapEventDisabledMethods);
        }
    }

    private static void ReplaceWithOneWoundedRegular(PartyBase party, CharacterObject woundedTroop)
    {
        var roster = party.MemberRoster;
        roster.Clear();
        roster.AddToCounts(woundedTroop, 1, woundedCount: 1);
        Assert.True(roster.TotalManCount > 0);
        Assert.Equal(0, party.NumberOfHealthyMembers);
    }

    private void ClearDefenderRosters(string mapEventId, EnvironmentInstance instance)
    {
        instance.Call(() =>
        {
            var mapEvent = instance.GetRegisteredObject<MapEvent>(mapEventId);
            using (new AllowedThread())
            {
                foreach (var party in mapEvent.PartiesOnSide(BattleSideEnum.Defender))
                {
                    party.Party.MemberRoster.Clear();
                    Assert.Equal(0, party.Party.NumberOfHealthyMembers);
                }
            }
        }, MapEventDisabledMethods);
    }

    private void RegisterRealEncounterMenu(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            var gameMenus = Campaign.Current.GameMenuManager;
            if (gameMenus.GetGameMenu("encounter") == null)
            {
                new EncounterGameMenuBehavior().OnSessionLaunched(
                    new CampaignGameStarter(gameMenus, Campaign.Current.ConversationManager));
            }
        }, MapEventDisabledMethods);
    }

    private void JoinForceActionAsHelpAttacker(EnvironmentInstance joiner, RaidMapEventContext context, string joinerMobilePartyId)
    {
        var joinerEncounter = SetMockPlayerEncounter(joiner, encounteredPartyId: context.AttackerMobilePartyId);
        EnableHeadlessEncounterFinish(joiner);
        RegisterRealEncounterMenu(joiner);
        StageMenuContext(joiner, "join_encounter");
        joiner.Call(() =>
        {
            var joinerParty = joiner.GetRegisteredObject<MobileParty>(joinerMobilePartyId);
            Campaign.Current.MainParty = joinerParty;
            joinerEncounter._alternativeReceivedLootShips = new List<TaleWorlds.CampaignSystem.Naval.Ship>();
            var mapEvent = joiner.GetRegisteredObject<MapEvent>(context.MapEventId);
            Assert.Same(mapEvent, PlayerEncounter.EncounteredBattle);
            Assert.False(joinerEncounter.IsJoinedBattle);

            var menuContext = Campaign.Current.CurrentMenuContext;
            var helpAttackers = menuContext.GameMenu.MenuOptions.Single(option => option.IdString == "join_encounter_help_attackers");
            helpAttackers.RunConsequence(menuContext);
            Assert.True(joinerEncounter.IsJoinedBattle);
            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.Equal(BattleSideEnum.Attacker, joinerEncounter.PlayerSide);

            // Make the joiner look like a promoted leader inside the village, so only IsJoinedBattle keeps it from re-entering.
            using (new AllowedThread())
            {
                mapEvent.AttackerSide.LeaderParty = joinerParty.Party;
                joinerParty.CurrentSettlement = joiner.GetRegisteredObject<Settlement>(context.SettlementId);
            }
        }, MapEventDisabledMethods);
    }

    private PlayerEncounter SetupForceActionEncounter(
        EnvironmentInstance client,
        RaidMapEventContext context,
        VillageHostileAction action)
    {
        EnableHeadlessEncounterFinish(client);
        var encounter = SetMockPlayerEncounter(client, mapEventId: context.MapEventId);
        client.Call(() =>
        {
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(context.AttackerMobilePartyId);
            var village = client.GetRegisteredObject<Settlement>(context.SettlementId);
            encounter._attackerParty = MobileParty.MainParty.Party;
            encounter._defenderParty = village.Party;
            encounter._encounteredParty = village.Party;
            encounter.EncounterSettlementAux = village;
            encounter.PlayerSide = BattleSideEnum.Attacker;
            encounter.ForceSupplies = action == VillageHostileAction.ForceSupplies;
            encounter.ForceVolunteers = action == VillageHostileAction.ForceVolunteers;
            encounter._alternativeReceivedLootShips = new List<TaleWorlds.CampaignSystem.Naval.Ship>();
        }, MapEventDisabledMethods);
        return encounter;
    }

    private void RegisterRealVillageHostileActionMenus(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            var gameMenus = Campaign.Current.GameMenuManager;
            if (gameMenus.GetGameMenu(ForceSuppliesMenuId) == null ||
                gameMenus.GetGameMenu(ForceVolunteersMenuId) == null)
            {
                using (new AllowedThread())
                {
                    new VillageHostileActionCampaignBehavior().AddGameMenus(
                        new CampaignGameStarter(gameMenus, Campaign.Current.ConversationManager));
                }
            }
        }, MapEventDisabledMethods);
    }

    private void InvokeRegisteredForceActionContinueOption(EnvironmentInstance client, string menuId)
    {
        client.Call(() =>
        {
            var menuContext = Game.Current.GameStateManager.GameStates.OfType<MapState>().Single()._menuContext;
            Assert.Equal(menuId, menuContext.GameMenu.StringId);
            Campaign.Current.GameMenuManager.RefreshMenuOptionConditions(menuContext);
            // Vanilla reuses the supplies Continue option ID on the volunteers menu.
            var continueOption = menuContext.GameMenu.MenuOptions.Single(o => o.IdString == "force_supplies_village_continue");
            Assert.True(continueOption.OnCondition(new MenuCallbackArgs(menuContext, continueOption.Text)));
            Assert.True(continueOption.IsEnabled);
            continueOption.RunConsequence(menuContext);
        }, MapEventDisabledMethods);
    }

    private void StageMenuContext(EnvironmentInstance client, string menuId)
    {
        client.Call(() =>
        {
            var states = Game.Current.GameStateManager;
            var mapState = states.GameStates.OfType<MapState>().FirstOrDefault();
            if (mapState == null)
            {
                mapState = states.CreateState<MapState>();
                states._gameStates.Add(mapState);
            }
            var gameMenus = Campaign.Current.GameMenuManager;
            if (gameMenus.GetGameMenu(menuId) == null)
            {
                new CampaignGameStarter(gameMenus, Campaign.Current.ConversationManager)
                    .AddGameMenu(menuId, "", _ => { });
            }
            mapState._menuContext = Game.Current.ObjectManager.CreateObject<MenuContext>();
            mapState._menuContext.GameMenu = gameMenus.GetGameMenu(menuId);
        }, MapEventDisabledMethods);
    }

    // The client's encounter for a force action it leads from inside the village, which it stays in through the battle.
    private (RaidMapEventContext Context, PlayerEncounter Encounter) ArrangeForcedVillageEncounter(
        EnvironmentInstance client,
        VillageHostileAction action)
    {
        var context = CreateHostileActionWithOnePlayerParty(action);
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        client.Call(() => client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne"));
        PlaceAttackerInVillage(context);
        return (context, SetupForceActionEncounter(client, context, action));
    }

    private void PlaceAttackerInVillage(RaidMapEventContext context)
    {
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    instance.GetRegisteredObject<MobileParty>(context.AttackerMobilePartyId).CurrentSettlement =
                        instance.GetRegisteredObject<Settlement>(context.SettlementId);
                }
            }, MapEventDisabledMethods);
        }
    }

    // Clicks Leave on the village menu and checks the party ends up outside with no encounter everywhere.
    private void LeaveVillageFromMenu(EnvironmentInstance client, string partyId)
    {
        client.Call(() => PlayerTownVisitCampaignBehavior.game_menu_settlement_leave_on_consequence(
                new MenuCallbackArgs((MenuContext)null, TextObject.GetEmpty())),
            MapEventDisabledMethods.Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast))));

        client.Call(() => Assert.Null(PlayerEncounter.Current), MapEventDisabledMethods);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var party = instance.GetRegisteredObject<MobileParty>(partyId);
                Assert.Null(party.CurrentSettlement);
                Assert.Null(party.MapEvent);
            }, MapEventDisabledMethods);
        }
    }

    [Theory]
    [InlineData(VillageHostileAction.ForceSupplies)]
    [InlineData(VillageHostileAction.ForceVolunteers)]
    public void ClientLeavesForcedVillage_RequestsFinalizeAndReentryWithoutSimulating(VillageHostileAction action)
    {
        var client = Clients.First();
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        RegisterPeer(client, "PlayerOne");
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        string? mapEventId = null;

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
                Assert.True(instance.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
                using (new AllowedThread())
                {
                    party.MemberRoster.AddToCounts(troop, 2);
                    settlement.Party.MemberRoster.AddToCounts(troop, 2);
                    party.CurrentSettlement = settlement;
                    party.Position = new CampaignVec2(default, isOnLand: true);
                }
            });
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            var mapEvent = CreateHostileActionMapEvent(party.Party, settlement.Party, action);
            mapEvent.Position = new CampaignVec2(default, isOnLand: true);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        TestEnvironment.FlushCoalescer();
        EnableHeadlessEncounterFinish(client);
        var encounter = SetMockPlayerEncounter(client, mapEventId: mapEventId);
        var model = new SimulationRoundProbe();
        var router = client.Resolve<TestNetworkRouter>();
        using var settlementStarts = new MethodCallRecorder(Priority.First, true,
            AccessTools.Method(typeof(EncounterManager), nameof(EncounterManager.StartSettlementEncounter)));
        client.NetworkSentMessages.Clear();
        router.AutoDrainReady = false;
        try
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
                Assert.True(client.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out var mapEvent));
                using (new AllowedThread())
                {
                    Campaign.Current.MainParty = party;
                }
                encounter._encounteredParty = settlement.Party;
                encounter.EncounterSettlementAux = settlement;
                InstallSimulationModels(client, model);

                Assert.False(CallOriginalPolicy.IsOriginalAllowed());
                Assert.Same(party.Party, mapEvent.AttackerSide.LeaderParty);
                Assert.Single(mapEvent.AttackerSide.Parties);
                var attackerHealthy = party.Party.NumberOfHealthyMembers;
                var defenderHealthy = settlement.Party.NumberOfHealthyMembers;
                Assert.True(attackerHealthy >= 2);
                Assert.True(defenderHealthy >= 2);
                Assert.Equal(attackerHealthy, mapEvent.GetNumberOfInvolvedMen(BattleSideEnum.Attacker));
                Assert.Equal(BattleState.None, mapEvent.BattleState);
                Assert.False(mapEvent.IsRaid);
                Assert.False(mapEvent.IsNavalMapEvent);
                Assert.False(party.IsCurrentlyAtSea);
                Assert.False(mapEvent.IsFinalized);
                var behavior = new EncounterGameMenuBehavior();
                var args = new MenuCallbackArgs((MenuContext)null, TextObject.GetEmpty());
                Assert.True(behavior.game_menu_encounter_leave_on_condition(args));

                // Keep the real finalization request pending while native Leave finishes locally.
                behavior.game_menu_encounter_leave_on_consequence(args);

                Assert.Equal(2, model.ParticipatingCountCalls);
                Assert.Equal(0, model.RoundCalls);
                Assert.Equal(BattleState.None, mapEvent.BattleState);
                Assert.False(mapEvent.IsFinalized);
                Assert.Equal(attackerHealthy, party.Party.NumberOfHealthyMembers);
                Assert.Equal(defenderHealthy, settlement.Party.NumberOfHealthyMembers);
                Assert.Same(settlement, party.CurrentSettlement);
                Assert.Null(PlayerEncounter.Current);
                Assert.True(client.ObjectManager.TryGetHandle(party, out var partyHandle));
                Assert.True(client.ObjectManager.TryGetHandle(settlement, out var settlementHandle));
                var finalize = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkMapEventFinalizeAttempted>());
                var reentry = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestStartSettlementEncounter>());
                // Only vanilla's Leave asks for the village again, the Finish patch leaves an undecided fight alone.
                Assert.Equal(1, settlementStarts.CountFor(client));
                Assert.Equal(mapEventId, finalize.MapEventId);
                Assert.Equal(partyHandle, reentry.PartyId);
                Assert.Equal(settlementHandle, reentry.SettlementId);
                var requests = client.NetworkSentMessages.Messages.ToList();
                Assert.True(requests.FindIndex(message => message is NetworkMapEventFinalizeAttempted)
                    < requests.FindIndex(message => message is NetworkRequestStartSettlementEncounter));
                Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkTroopKilled>());
                Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkTroopWounded>());
                Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkTroopScoreHit>());
            }, MapEventDisabledMethods.Append(
                // The headless test uses the default spawn setting without loading BannerlordConfig.
                AccessTools.PropertyGetter(typeof(MBGameManager), nameof(MBGameManager.UnitSpawnPrioritization))));
        }
        finally
        {
            router.AutoDrainReady = true;
        }
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, true)]
    public void NativeSimulationRound_PreservesServerAndAllowedOriginalExecution(
        bool isServer, bool allowedThread, bool allowNonSync, bool internalCaller)
    {
        var context = CreateServerMapEvent();
        var instance = isServer ? Server : Clients.First();
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out var mapEvent));
            var model = new SimulationRoundProbe();
            InstallSimulationModels(instance, model);
            var policy = (TestPolicy)instance.Resolve<ISyncPolicy>();
            var previous = policy.AllowOriginals;
            policy.AllowOriginals = allowNonSync;
            try
            {
                using var originalScope = allowedThread ? new AllowedThread() : null;
                Action simulate = internalCaller
                    ? mapEvent.SimulateBattleRoundInternal
                    : () => mapEvent.SimulateBattleRound(1, 0);
                if (isServer || allowedThread || allowNonSync)
                {
                    var error = Assert.Throws<InvalidOperationException>(simulate);
                    Assert.Equal(SimulationRoundProbe.RoundEntered, error.Message);
                    Assert.Equal(1, model.RoundCalls);
                }
                else
                {
                    simulate();
                    Assert.Equal(0, model.RoundCalls);
                }
            }
            finally
            {
                policy.AllowOriginals = previous;
            }
        }, MapEventDisabledMethods);
    }

    private static void InstallSimulationModels(EnvironmentInstance instance, SimulationRoundProbe model)
    {
        // Existing models take precedence over these fallbacks.
        var models = new List<GameModel>
        {
            new DefaultTroopSupplierProbabilityModel(),
            new DefaultCharacterStatsModel(),
        };
        models.AddRange(Campaign.Current.Models.GetGameModels());
        models.Add(model);
        var gameModels = new GameModels(models);
        instance.GameInstance.Game._gameModelManagers[typeof(GameModels)] = gameModels;
        Campaign.Current._gameModels = gameModels;
    }

    private sealed class SimulationRoundProbe : DefaultCombatSimulationModel
    {
        public const string RoundEntered = "native simulation round reached";
        public int RoundCalls { get; private set; }
        public int ParticipatingCountCalls { get; private set; }

        public override int GetParticipatingTroopCount(MapEventSide side)
        {
            ParticipatingCountCalls++;
            return base.GetParticipatingTroopCount(side);
        }

        public override (int defenderRounds, int attackerRounds) GetSimulationTicksForBattleRound(MapEvent mapEvent) => (1, 0);

        public override void GetBattleAdvantage(MapEvent mapEvent, out ExplainedNumber defenderAdvantage, out ExplainedNumber attackerAdvantage)
        {
            RoundCalls++;
            throw new InvalidOperationException(RoundEntered);
        }
    }

    [Fact]
    public void RaidAttackerVictoryFinalizeRequest_ContinuesRaidAndPreservesProgress()
    {
        const float remainingRaidHitPoints = 0.5f;
        var client = Clients.First();
        var (heroId, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var attackerPartyId = GetPartyBaseId(mobilePartyId);
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            using (new AllowedThread())
            {
                mobileParty.MemberRoster.AddToCounts(hero.CharacterObject, 1);
                hero.PartyBelongedTo = mobileParty;
                settlement.Party.MemberRoster.AddToCounts(defenderTroop, 1);
                settlement.SettlementHitPoints = remainingRaidHitPoints;
            }

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);
            mapEvent._battleState = BattleState.AttackerVictory;

            Assert.True(mapEvent.HasWinner);
            Assert.True(mapEvent.DefenderSide.TroopCount > 0);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        Server.NetworkSentMessages.Clear();
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkMapEventFinalizeAttempted(mapEventId!)), MapEventDisabledMethods);

        var started = Server.NetworkSentMessages.GetMessages<NetworkPromptRaidContinuation>().Single();
        Assert.Equal(target.SettlementId, started.SettlementId);
        var close = Server.NetworkSentMessages.GetMessages<NetworkClosePvpEncounter>().Single();
        Assert.Contains(attackerPartyId, close.PartyIds);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMapEventFinalized>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkChangeBattleState>());

        Server.Call(() =>
        {
            Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out var _));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<Village>(target.VillageId, out var village));

            Assert.Null(mobileParty.Party.MapEventSide);
            Assert.Null(mobileParty.CurrentSettlement);
            Assert.Equal(Village.VillageStates.Normal, village.VillageState);
            Assert.Equal(remainingRaidHitPoints, settlement.SettlementHitPoints, 3);
        }, MapEventDisabledMethods);

        client.Call(() => client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne"));
        RequestHostileAction(client, VillageHostileAction.Raid, mobilePartyId, target.SettlementId);
        Server.Call(() =>
        {
            var mobileParty = Server.GetRegisteredObject<MobileParty>(mobilePartyId);
            var settlement = Server.GetRegisteredObject<Settlement>(target.SettlementId);
            Assert.True(Server.Resolve<IVillageHostileActionInterface>().TryConsumeApprovedMapEventStart(
                mobileParty.Party, settlement.Party,
                new BattleCreationFlags(true, false, false, false, false, false, false, false), out _));

            var restartedMapEvent = CreateHostileActionMapEvent(
                mobileParty.Party,
                settlement.Party,
                VillageHostileAction.Raid);

            Assert.IsType<RaidEventComponent>(restartedMapEvent.Component);
            Assert.Equal(remainingRaidHitPoints, settlement.SettlementHitPoints, 3);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void RaidAttackerVictoryFinalizeRequest_ContinuesRaidAndMovesJoiningAttackerToGate()
    {
        var leaderClient = Clients.First();
        var joinerClient = Clients.Skip(1).First();
        var context = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);
        string joinerMobilePartyId = null!;
        var gatePosition = new CampaignVec2(new Vec2(42f, 24f), true);
        var leaderPosition = new CampaignVec2(new Vec2(40f, 24f), true);
        var joinerPosition = new CampaignVec2(new Vec2(41f, 24f), true);

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("PlayerTwo", out var joiner));
            joinerMobilePartyId = joiner.MobilePartyId;
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(context.AttackerMobilePartyId, out var leaderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(context.SettlementId, out var settlement));
            var mapEvent = Server.GetRegisteredObject<MapEvent>(context.MapEventId);
            mapEvent.AttackerSide.LeaderParty = leaderParty.Party;
            using (new AllowedThread())
            {
                settlement.GatePosition = gatePosition;
                leaderParty.CurrentSettlement = settlement;
                joinerParty.CurrentSettlement = settlement;
                leaderParty.Position = leaderPosition;
                joinerParty.Position = joinerPosition;
            }
            Assert.Contains(leaderParty, settlement.Parties);
            Assert.Contains(joinerParty, settlement.Parties);
            Assert.Equal(leaderPosition, leaderParty.Position);
            Assert.Equal(joinerPosition, joinerParty.Position);
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", leaderClient.NetPeer);
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerTwo", joinerClient.NetPeer);
            mapEvent._battleState = BattleState.AttackerVictory;
        });

        Server.NetworkSentMessages.Clear();
        leaderClient.Call(() => leaderClient.Resolve<INetwork>().SendAll(
            new NetworkMapEventFinalizeAttempted(context.MapEventId)), MapEventDisabledMethods);

        var prompt = Server.NetworkSentMessages.GetMessages<NetworkPromptRaidContinuation>().Single();
        Assert.Equal(context.SettlementId, prompt.SettlementId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joiner));
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("PlayerOne", out var leaderPlayer));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderPlayer.MobilePartyId, out var leader));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(context.SettlementId, out var settlement));
            Assert.Null(joiner.Party.MapEventSide);
            Assert.Null(joiner.CurrentSettlement);
            Assert.Equal(gatePosition, joiner.Position);
            Assert.Equal(leaderPosition, leader.Position);
            Assert.Same(settlement, leader.CurrentSettlement);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void RaidFinalizeRequest_EndingSlowRaidMovesRaiderToVillageGate()
    {
        AssertSlowRaidExit(naturalCompletion: false, lateFinalizeRequest: false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RaidMapEventUpdate_NaturalCompletionMovesRaiderToVillageGate(bool lateFinalizeRequest)
    {
        AssertSlowRaidExit(naturalCompletion: true, lateFinalizeRequest);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RaidMapEventUpdate_OnlyCreditsTheQuestOwnersParty(bool ownerIsRaider)
    {
        EnvironmentInstance ownerClient;
        string ownerController;
        (string heroId, string partyId)? nonRaidingOwner;
        int expectedCount;
        if (ownerIsRaider)
        {
            ownerClient = Clients.First();
            ownerController = "PlayerOne";
            nonRaidingOwner = null;
            expectedCount = 1;
        }
        else
        {
            ownerClient = Clients.Last();
            ownerController = "PlayerTwo";
            nonRaidingOwner = CreatePlayerHeroParty(ownerController);
            expectedCount = 0;
        }
        var giverId = TestEnvironment.CreateRegisteredObject<Hero>();

        AssertSlowRaidExit(naturalCompletion: true, lateFinalizeRequest: false,
            beforeRaid: (raider, target) =>
            {
                var (heroId, partyId) = nonRaidingOwner ?? raider;
                TestEnvironment.ConnectRegisteredPlayer(ownerClient, ownerController);
                ownerClient.Resolve<IControllerIdProvider>().SetControllerId(ownerController);
                AttachRaidQuest(Server, giverId, heroId, partyId, ownerController, target.OwnerFactionId);
                AttachRaidQuest(ownerClient, giverId, heroId, partyId, ownerController, target.OwnerFactionId);
            },
            afterRaid: target =>
            {
                Server.Call(() => AssertRaidQuestProgress(Server, giverId, target.SettlementId, expectedCount));
                ownerClient.Call(() => AssertRaidQuestProgress(ownerClient, giverId, target.SettlementId, expectedCount));
                var otherClient = Clients.Single(client => client != ownerClient);
                Assert.Equal(expectedCount, Server.NetworkSentMessages.GetMessages<NetworkRaidAnEnemyTerritoryProgress>().Count());
                Assert.Equal(expectedCount, ownerClient.InternalMessages.GetMessages<NetworkRaidAnEnemyTerritoryProgress>().Count());
                Assert.Empty(otherClient.InternalMessages.GetMessages<NetworkRaidAnEnemyTerritoryProgress>());
            });
    }

    private void AssertSlowRaidExit(bool naturalCompletion, bool lateFinalizeRequest,
        Action<(string heroId, string partyId), VillageTarget>? beforeRaid = null,
        Action<VillageTarget>? afterRaid = null)
    {
        var client = Clients.First();
        var (ownerHeroId, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();
        beforeRaid?.Invoke((ownerHeroId, mobilePartyId), target);
        var gatePosition = new CampaignVec2(new Vec2(42f, 24f), true);
        var insidePosition = new CampaignVec2(new Vec2(40f, 24f), true);
        string? mapEventId = null;

        void PlaceRaiderInsideVillage(EnvironmentInstance instance)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

                using (new AllowedThread())
                {
                    settlement.GatePosition = gatePosition;
                    mobileParty.Position = insidePosition;
                    mobileParty.CurrentSettlement = settlement;
                    mobileParty.ResetNavigationToHold();
                    mobileParty.PartyMoveMode = MoveModeType.Point;
                }
                Assert.NotEqual(MoveModeType.Hold, mobileParty.PartyMoveMode);
                Assert.Contains(mobileParty, settlement.Parties);
            });
        }

        PlaceRaiderInsideVillage(Server);
        foreach (var syncedClient in Clients)
        {
            PlaceRaiderInsideVillage(syncedClient);
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);
            Assert.True(mapEvent.IsActiveSlowVillageRaid());
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        EnableHeadlessEncounterFinish(client);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out var mapEvent));

            using (new AllowedThread())
            {
                Campaign.Current.MainParty = mobileParty;
            }

            var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            encounter._mapEvent = mapEvent;
            encounter.ForceRaid = true;
            Campaign.Current.PlayerEncounter = encounter;
        }, MapEventDisabledMethods);

        Server.NetworkSentMessages.Clear();
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)))
            .ToList();

        var raidCompletedCount = 0;
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        if (naturalCompletion)
        {
            var villageTypeId = TestEnvironment.CreateRegisteredObject<VillageType>();
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out var mapEvent));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
                Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
                Assert.True(Server.ObjectManager.TryGetObject<VillageType>(villageTypeId, out var villageType));
                villageType._productions = new MBList<(ItemObject, float)>();
                settlement.Village.VillageType = villageType;
                // Synthetic factions need distinct ids for vanilla's ordered stance lookup.
                mobileParty.ActualClan.Id = new MBGUID(1);
                ((Kingdom)settlement.MapFaction).Id = new MBGUID(2);
                VillageHostileFactionStanceHelper.ApplyWarStance(mobileParty.MapFaction, settlement.MapFaction);
                Assert.True(mapEvent.AttackerSide.LeaderParty.MapFaction.IsAtWarWith(mapEvent.DefenderSide.LeaderParty.MapFaction));
                Assert.True(mapEvent.DefenderSide.LeaderParty.MapFaction.IsAtWarWith(mapEvent.AttackerSide.LeaderParty.MapFaction));
                Assert.False(mapEvent.DiplomaticallyFinished);
                Assert.Equal(0, mapEvent.DefenderSide.TroopCount);
                CampaignEvents.RaidCompletedEvent.AddNonSerializedListener(this, (winner, component) =>
                {
                    Assert.True(GameThread.Instance.IsGameThread);
                    Assert.False(AllowedThread.IsThisThreadAllowed());
                    Assert.True(mapEvent._isFinishCalled);
                    Assert.True(Server.ObjectManager.TryGetId(mapEvent, out var completingMapEventId));
                    Assert.Equal(mapEventId, completingMapEventId);
                    Assert.Equal(BattleSideEnum.Attacker, winner);
                    Assert.Same(mapEvent.Component, component);
                    raidCompletedCount++;
                });

                // Seed accumulated damage, but let the real update decide when the raid finishes.
                var raid = Assert.IsType<RaidEventComponent>(mapEvent.Component);
                settlement.SettlementHitPoints = 1f;
                raid._nextSettlementDamage = 0.06f;
                mapEvent.Update();
                Assert.False(mapEvent.IsFinalized);
                Assert.True(mapEvent.WasEverInLootingPhase);
                Assert.True(settlement.SettlementHitPoints < 1f);
                Assert.Same(settlement, mobileParty.CurrentSettlement);
                Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkClosePvpEncounter>());

                settlement.SettlementHitPoints = 0.01f;
                raid._nextSettlementDamage = 0.06f;
                mapEvent.Update();
                Assert.True(mapEvent.IsFinalized);
                Assert.True(mapEvent._isFinishCalled);
                Assert.Equal(BattleState.AttackerVictory, mapEvent.BattleState);
                Assert.Equal(1, raidCompletedCount);
                mapEvent.Update();
                Assert.Equal(1, raidCompletedCount);
            }, disabledMethods);

            afterRaid?.Invoke(target);

            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
                Assert.Equal(0f, settlement.SettlementHitPoints);
            });
            foreach (var instance in Clients.Append(Server))
            {
                instance.Call(() =>
                {
                    Assert.False(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out _));
                    Assert.True(instance.ObjectManager.TryGetObject<Village>(target.VillageId, out var village));
                    Assert.Equal(Village.VillageStates.Looted, village.VillageState);
                });
            }
        }
        else
        {
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkMapEventFinalizeAttempted(mapEventId!)), disabledMethods);
        }

        if (lateFinalizeRequest)
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkMapEventFinalizeAttempted(mapEventId!)), disabledMethods);

        AssertRaidPartyMovedToVillageGate(Server, mobilePartyId, target.SettlementId);
        foreach (var syncedClient in Clients)
        {
            AssertRaidPartyMovedToVillageGate(syncedClient, mobilePartyId, target.SettlementId);
        }

        var close = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkClosePvpEncounter>());
        Assert.Contains(GetPartyBaseId(mobilePartyId), close.PartyIds);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPartyLeaveSettlement>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPromptRaidContinuation>());
        AssertHasPlayerEncounter(client, expected: false);
        if (naturalCompletion)
        {
            Assert.Equal(1, raidCompletedCount);
            Assert.Single(Server.InternalMessages.GetMessages<MapEventFinalizeAttempted>());
        }
        if (lateFinalizeRequest)
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventFinalized>());
        else
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMapEventFinalized>());
    }

    [Fact]
    public void RaidFinalizeRequest_ForAlreadyDestroyedMapEvent_StillClosesRequesterMenu()
    {
        var client = Clients.First();
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        EnableHeadlessEncounterFinish(client);
        var mapEventId = TestEnvironment.CreateRegisteredObject<MapEvent>();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.Remove(mapEvent));
        });
        SetMockPlayerEncounter(client, mapEventId: mapEventId);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            var battle = PlayerEncounter.Battle;
            using (new AllowedThread())
            {
                Campaign.Current.MainParty = party;
                battle.Component = new RaidEventComponent(battle);
                battle.State = MapEventState.WaitingRemoval;
            }
            battle._battleState = BattleState.AttackerVictory;
            Assert.Null(party.CurrentSettlement);
            Assert.Null(party.MapEvent);
            Campaign.Current.MapStateData.GameMenuId = "encounter";
        });
        using var menuExit = new MethodCallRecorder(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)));
        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkMapEventFinalizeAttempted(mapEventId)));

        Assert.Equal(mapEventId, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventFinalized>()).MapEventId);
        Assert.Equal(1, menuExit.CountFor(client));
        client.Call(() =>
        {
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(Campaign.Current.MapStateData.GameMenuId);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinalizedReply_ClosesOnlyTheMatchingBattleEncounter(bool matchingReply)
    {
        var client = Clients.First();
        var (_, partyId) = CreatePlayerHeroParty("PlayerOne");
        var mapEventId = TestEnvironment.CreateRegisteredObject<MapEvent>();
        EnableHeadlessEncounterFinish(client);
        var encounter = SetMockPlayerEncounter(client, mapEventId: mapEventId);
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)))
            .ToList();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            var battle = PlayerEncounter.Battle;
            using (new AllowedThread())
            {
                Campaign.Current.MainParty = party;
                battle.Component = new FieldBattleEventComponent(battle);
                battle.State = MapEventState.WaitingRemoval;
            }
            Campaign.Current.MapStateData.GameMenuId = "encounter";
            BattleModeRegistry.Begin(mapEventId, BattleStartMode.Mission);
        }, disabledMethods);

        try
        {
            client.Call(() =>
            {
                client.SimulateMessage(Server.NetPeer, new NetworkMapEventFinalized(
                    matchingReply ? mapEventId : "previous-battle"));
                if (matchingReply)
                {
                    Assert.Null(PlayerEncounter.Current);
                    Assert.Null(Campaign.Current.MapStateData.GameMenuId);
                    Assert.False(BattleModeRegistry.IsMission(mapEventId));
                }
                else
                {
                    Assert.Same(encounter, PlayerEncounter.Current);
                    Assert.Equal("encounter", Campaign.Current.MapStateData.GameMenuId);
                    Assert.True(BattleModeRegistry.IsMission(mapEventId));
                }
            }, disabledMethods);
        }
        finally
        {
            client.Call(BattleModeRegistry.End);
        }
    }

    [Fact]
    public void AiLedRaidWithPlayerAttackerJoin_FinalizeRequestUsesNormalFinalize()
    {
        var client = Clients.First();
        var (heroId, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var aiPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var aiTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(aiPartyId, out var aiParty));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(aiTroopId, out var aiTroop));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            using (new AllowedThread())
            {
                playerParty.MemberRoster.AddToCounts(hero.CharacterObject, 1);
                hero.PartyBelongedTo = playerParty;
                aiParty.MemberRoster.AddToCounts(aiTroop, 1);
                settlement.SettlementHitPoints = 0.5f;
            }

            var mapEvent = CreateHostileActionMapEvent(aiParty.Party, settlement.Party, VillageHostileAction.Raid);
            AddSyntheticMapEventParty(mapEvent.AttackerSide, playerParty.Party);
            mapEvent.BattleState = BattleState.AttackerVictory;
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkMapEventFinalizeAttempted(mapEventId!)),
            MapEventDisabledMethods);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPromptRaidContinuation>());
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkClosePvpEncounter>());
        Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out _)));
    }

    [Fact]
    public void VillageRecovery_DailyTickSettlement_HealsLootedVillageAndSyncs()
    {
        var target = CreateVillageTarget();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            settlement.Village.VillageState = Village.VillageStates.Looted;
            settlement.SettlementHitPoints = 0.99f;
        });

        AssertVillageStateAndHitPoints(Server, target.SettlementId, target.VillageId, Village.VillageStates.Looted, 0.99f);
        foreach (var client in Clients)
        {
            AssertVillageStateAndHitPoints(client, target.SettlementId, target.VillageId, Village.VillageStates.Looted, 0.99f);
        }

        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(Settlement), "TransferReadyMilitiasToMilitiaParty"))
            .Append(AccessTools.Method(typeof(Settlement), "AddMilitiasToParty"))
            .Where(method => method != null)
            .ToList();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            InvokeVillageHealDailyTick(settlement);
        }, disabledMethods);

        AssertVillageStateAndHitPoints(Server, target.SettlementId, target.VillageId, Village.VillageStates.Normal, 1f);
        foreach (var client in Clients)
        {
            AssertVillageStateAndHitPoints(client, target.SettlementId, target.VillageId, Village.VillageStates.Normal, 1f);
        }
    }

    [Fact]
    public void PlayerEnteringCampaign_ReceivesActiveForceActionCooldownSnapshot()
    {
        var client = Clients.First();
        var target = CreateVillageTarget();
        AddServerCooldown(target.SettlementId);

        Server.NetworkSentMessages.Clear();

        Server.SimulateMessage(this, new PlayerCampaignEntered(client.NetPeer));

        var cooldowns = Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionCooldowns>().Single();
        Assert.Contains(cooldowns.Cooldowns, c => c.SettlementId == target.SettlementId);
        AssertCooldownSynced(client, target.SettlementId);
    }

    [Fact]
    public void PlayerEnteringCampaign_ReceivesRaidAiInterventionConfigSnapshot()
    {
        var client = Clients.First();
        using var raidAiIntervention = new RaidAiInterventionScope(allow: false);
        client.InternalMessages.Clear();
        // Every machine in the test shares the raid AI setting, so hold the server's update until this client is checked.
        Server.Resolve<TestNetworkRouter>().PauseLink(Server.NetPeer, client.NetPeer);

        Server.SimulateMessage(this, new PlayerCampaignEntered(client.NetPeer));

        ResumeLinkAndAssertRaidAiInterventionOff(client);
    }

    [Fact]
    public void ActiveSlowRaid_WithPlayerInDeployment_ServerUpdateIsBlockedUntilMissionExit()
    {
        var client = Clients.First();
        var (playerHeroId, playerMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");
        var aiRaiderMobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var aiRaiderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        MapEvent? mapEvent = null;
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(aiRaiderMobilePartyId, out var aiRaiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(aiRaiderTroopId, out var aiRaiderTroop));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            using (new AllowedThread())
            {
                playerParty.MemberRoster.AddToCounts(playerHero.CharacterObject, 1);
                playerHero.PartyBelongedTo = playerParty;
                aiRaiderParty.MemberRoster.AddToCounts(aiRaiderTroop, 1);
            }

            mapEvent = CreateHostileActionMapEvent(aiRaiderParty.Party, settlement.Party, VillageHostileAction.Raid);
            Assert.True(mapEvent.IsActiveSlowVillageRaid());
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            Assert.True(InvokeMapEventUpdatePrefix(mapEvent));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        var playerPartyId = GetPartyBaseId(playerMobilePartyId);

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestJoinBattle(
            System.Guid.NewGuid().ToString(),
            mapEventId!,
            playerPartyId,
            BattleSideEnum.Attacker)), MapEventDisabledMethods);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.Same(mapEvent, playerParty.MapEvent);
            Assert.True(mapEvent!.IsActiveSlowVillageRaid());
        }, MapEventDisabledMethods);

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
            Guid.NewGuid().ToString(),
            (int)BattleStartMode.Mission,
            mapEventId!,
            playerMobilePartyId)), MapEventDisabledMethods);

        Assert.Equal(mapEventId, Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Single().MapEventId);

        Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer));
        Server.SimulateMessage(client.NetPeer, new NetworkMissionEntered("PlayerOne", mapEventId!, 0));

        Server.Call(() => Assert.False(InvokeMapEventUpdatePrefix(mapEvent!)), MapEventDisabledMethods);

        Server.SimulateMessage(client.NetPeer, new NetworkMissionLeft("PlayerOne", mapEventId!));

        Server.Call(() => Assert.True(InvokeMapEventUpdatePrefix(mapEvent!)), MapEventDisabledMethods);
        ServerBattleModeArbiter.Release(mapEventId!);
    }

    // A raid's update goes past the early return that keeps other player battles from the empty side repair (#5306).
    [Fact]
    public void RaidWithNoRaidersLeft_WhileItsDefenderIsInTheMission_ServerUpdateKeepsIt()
    {
        var (_, defenderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var raiderMobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var target = CreateVillageTarget();
        var peer = Clients.First().NetPeer;

        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", peer);
            var raiderParty = Server.GetRegisteredObject<MobileParty>(raiderMobilePartyId);
            var settlement = Server.GetRegisteredObject<Settlement>(target.SettlementId);
            var raid = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, VillageHostileAction.Raid);
            AddSyntheticMapEventParty(raid.DefenderSide, Server.GetRegisteredObject<MobileParty>(defenderMobilePartyId).Party);
            Assert.True(Server.ObjectManager.TryGetId(raid, out var raidId));
            Assert.True(ServerBattleModeArbiter.TryClaimMission(raidId));
            Assert.True(Server.Resolve<IMissionManager>().TryEnterMission(peer, "PlayerOne", raidId, out _));

            raiderParty.Party.MapEventSide = null;
            Assert.Empty(raid.AttackerSide.Parties);
            Assert.False(raid.IsFinalized);
            raid.Update();

            Assert.False(raid.IsFinalized);
            ServerBattleModeArbiter.Release(raidId);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void SlowRaidMapEvent_WithDefenderTroopsAfterLootingPhase_ServerUpdateIsBlocked()
    {
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        // an offline raider's battle is resolved by the server (#3864), so the raider stays connected here
        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", Clients.First().NetPeer);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);
            mapEvent.WasEverInLootingPhase = true;

            var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);
            AddSyntheticMapEventParty(mapEvent.DefenderSide, defenderParty.Party);

            Assert.False(mapEvent.IsActiveSlowVillageRaid());
            Assert.False(InvokeMapEventUpdatePrefix(mapEvent));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void SlowRaidMapEvent_WithDefenderTroopsAndAiInterventionDisabled_ServerUpdateIsAllowed()
    {
        using var raidAiIntervention = new RaidAiInterventionScope(allow: false);
        var (heroId, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var raidItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var villageTypeId = TestEnvironment.CreateRegisteredObject<VillageType>();
        var target = CreateVillageTarget();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(raidItemId, out var raidItem));
            Assert.True(Server.ObjectManager.TryGetObject<VillageType>(villageTypeId, out var villageType));

            using (new AllowedThread())
            {
                mobileParty.MemberRoster.AddToCounts(hero.CharacterObject, 100);
                hero.PartyBelongedTo = mobileParty;
                settlement.ItemRoster.AddToCounts(new EquipmentElement(raidItem), 3);
                villageType._productions = new MBList<(ItemObject, float)>
                {
                    (raidItem, 120f),
                };
                settlement.Village.VillageType = villageType;
                settlement.SettlementHitPoints = 1f;
                settlement.Village.Hearth = 100f;
                Campaign.Current.MapTimeTracker._deltaTimeInTicks = CampaignTime.Hours(10f).NumTicks;
            }

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);
            var component = Assert.IsType<RaidEventComponent>(mapEvent.Component);

            var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);
            AddSyntheticMapEventParty(mapEvent.DefenderSide, defenderParty.Party);
            mapEvent.DefenderSide.LeaderParty = defenderParty.Party;

            Assert.True(mapEvent.IsActiveSlowVillageRaid());
            Assert.True(mapEvent.DefenderSide.TroopCount > 0);
            Assert.True(InvokeMapEventUpdatePrefix(mapEvent));

            Assert.Null(defenderParty.Party.MapEventSide);
            Assert.DoesNotContain(mapEvent.DefenderSide.Parties, party => party.Party == defenderParty.Party);
            Assert.Same(settlement.Party, mapEvent.DefenderSide.LeaderParty);
            Assert.Equal(0, mapEvent.DefenderSide.TroopCount);

            var wasFinished = false;
            for (int i = 0; i < 25 && component.RaidDamage <= 0; i++)
            {
                component.Update(ref wasFinished);
            }

            Assert.True(component.RaidDamage > 0);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void SlowRaidMapEvent_WithAiInterventionEnabled_AllowsAiDefenderJoin()
    {
        using var raidAiIntervention = new RaidAiInterventionScope(allow: true);
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);

            var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);

            Assert.True(mapEvent.IsActiveSlowVillageRaid());
            Assert.True(InvokeCanPartyJoinBattlePostfix(mapEvent, defenderParty.Party, initialResult: true));

            defenderParty.Party.MapEventSide = mapEvent.DefenderSide;

            Assert.Same(mapEvent.DefenderSide, defenderParty.Party.MapEventSide);
            Assert.Contains(mapEvent.DefenderSide.Parties, party => party.Party == defenderParty.Party);
            Assert.False(mapEvent.IsActiveSlowVillageRaid());
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void AiDefenderJoiningRaidLootingPhaseAfterWindow_IsSentToClients()
    {
        using var raidAiIntervention = new RaidAiInterventionScope(allow: true);
        var previousOptions = ModConfigProvider.ModOptions;
        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData { PlayerBattleAiJoinWindowHours = 0 });
        try
        {
            var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
            var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
            var target = CreateVillageTarget();

            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
                Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
                Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

                var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);

                var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
                defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);

                Assert.False(InteractionPatches.IsWithinAiJoinWindow(mapEvent));

                var broker = Server.Resolve<IMessageBroker>();
                var defenderJoinBroadcasts = new List<MapEventInvolvedPartiesAdded>();
                void CaptureDefenderJoinBroadcast(MessagePayload<MapEventInvolvedPartiesAdded> payload)
                {
                    if (ReferenceEquals(payload.What.MapEvent, mapEvent) &&
                        payload.What.AddedParties.Any(party => party.Party == defenderParty.Party))
                    {
                        defenderJoinBroadcasts.Add(payload.What);
                    }
                }

                broker.Subscribe<MapEventInvolvedPartiesAdded>(CaptureDefenderJoinBroadcast);
                try
                {
                    defenderParty.Party.MapEventSide = mapEvent.DefenderSide;
                }
                finally
                {
                    broker.Unsubscribe<MapEventInvolvedPartiesAdded>(CaptureDefenderJoinBroadcast);
                }

                Assert.Same(mapEvent.DefenderSide, defenderParty.Party.MapEventSide);
                Assert.Single(defenderJoinBroadcasts);
            }, MapEventDisabledMethods);
        }
        finally
        {
            ModConfigProvider.ModOptions = previousOptions;
        }
    }

    [Fact]
    public void AiDefenderJoiningOpposedRaidAfterWindow_IsBlocked()
    {
        using var raidAiIntervention = new RaidAiInterventionScope(allow: true);
        var previousOptions = ModConfigProvider.ModOptions;
        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData { PlayerBattleAiJoinWindowHours = 0 });
        try
        {
            var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
            var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
            var target = CreateVillageTarget();

            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
                Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
                Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

                var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);

                var firstDefender = GameObjectCreator.CreateInitializedObject<MobileParty>();
                firstDefender.MemberRoster.AddToCounts(defenderTroop, 1);
                AddSyntheticMapEventParty(mapEvent.DefenderSide, firstDefender.Party);

                var lateDefender = GameObjectCreator.CreateInitializedObject<MobileParty>();
                lateDefender.MemberRoster.AddToCounts(defenderTroop, 1);

                Assert.False(mapEvent.IsUnopposedVillageRaid());
                Assert.False(InteractionPatches.IsWithinAiJoinWindow(mapEvent));

                lateDefender.Party.MapEventSide = mapEvent.DefenderSide;

                Assert.Null(lateDefender.Party.MapEventSide);
                Assert.DoesNotContain(mapEvent.DefenderSide.Parties, party => party.Party == lateDefender.Party);
            }, MapEventDisabledMethods);
        }
        finally
        {
            ModConfigProvider.ModOptions = previousOptions;
        }
    }

    [Fact]
    public void SlowRaidMapEvent_WithAiInterventionDisabled_BlocksAiDefenderJoin()
    {
        using var raidAiIntervention = new RaidAiInterventionScope(allow: false);
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);

            var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);
            defenderParty.Party.MapEventSide = mapEvent.DefenderSide;

            Assert.Null(defenderParty.Party.MapEventSide);
            Assert.DoesNotContain(mapEvent.DefenderSide.Parties, party => party.Party == defenderParty.Party);
            Assert.True(mapEvent.IsActiveSlowVillageRaid());
            Assert.True(InvokeMapEventUpdatePrefix(mapEvent));
        }, MapEventDisabledMethods);
    }

    /// <summary>
    /// With AI intervention off, a player who joins an AI lord's raid closes it to other AI parties. The raiding lord stays.
    /// </summary>
    [Fact]
    public void PlayerInAiRaid_WithAiInterventionDisabled_AcceptsTheCurrentRaiderAndRefusesAnotherAiParty()
    {
        using var raidAiIntervention = new RaidAiInterventionScope(allow: false);
        var (_, playerPartyId) = CreatePlayerHeroParty("PlayerOne");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));
            // The menu lets a player help the raiders only while the village has defenders, so give it one.
            using (new AllowedThread())
            {
                settlement.Party.MemberRoster.AddToCounts(defenderTroop, 1);
            }

            var raider = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var outsider = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var mapEvent = CreateHostileActionMapEvent(raider.Party, settlement.Party, VillageHostileAction.Raid);
            var raiderKingdom = KingdomTestSetup.PutInNewKingdomAndActivate(raider, outsider, playerParty);
            FactionManager.DeclareWar(raiderKingdom, settlement.MapFaction);
            Assert.True(mapEvent.CanPartyJoinBattle(raider.Party, BattleSideEnum.Attacker));
            Assert.True(mapEvent.CanPartyJoinBattle(outsider.Party, BattleSideEnum.Attacker));

            Assert.True(mapEvent.HasDefenderTroops());
            playerParty.Party.MapEventSide = mapEvent.AttackerSide;

            // The join opened the AI join window, so only the raid rule can refuse the outsider.
            Assert.False(InteractionPatches.IsClosedToAiJoins(mapEvent));
            Assert.True(mapEvent.IsRaidAiInterventionSuppressed());
            Assert.True(mapEvent.CanPartyJoinBattle(raider.Party, BattleSideEnum.Attacker));
            Assert.False(mapEvent.CanPartyJoinBattle(outsider.Party, BattleSideEnum.Attacker));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void SlowRaidMapEvent_WithAiInterventionDisabled_BlocksAiEncounterStarts()
    {
        using var raidAiIntervention = new RaidAiInterventionScope(allow: false);
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

            var mapEvent = CreateHostileActionMapEvent(mobileParty.Party, settlement.Party, VillageHostileAction.Raid);
            AddSyntheticMapEventParty(mapEvent.DefenderSide, settlement.Party);

            var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);

            Assert.True(mapEvent.IsActiveSlowVillageRaid());
            Assert.True(settlement.Party.MapEvent.IsRaidAiInterventionSuppressed());
            Assert.False(InvokeStartSettlementEncounterPrefix(defenderParty, settlement));
            Assert.False(InvokeStartPartyEncounterPrefix(defenderParty.Party, mobileParty.Party));
            Assert.False(InvokeRestartPlayerEncounterPrefix(defenderParty.Party, mobileParty.Party));
            Assert.True(InvokeMapEventUpdatePrefix(mapEvent));
            Assert.Null(defenderParty.Party.MapEventSide);
            Assert.Null(defenderParty.Party.MapEvent);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void RaidAiInterventionDebugCommand_ClientRequestUpdatesServerAndClients()
    {
        var client = Clients.First();
        using var raidAiIntervention = new RaidAiInterventionScope(allow: true);
        var router = Server.Resolve<TestNetworkRouter>();
        // Every machine in the test shares the raid AI setting. Hold the request and the updates, so the server and each
        // client can be checked one at a time.
        router.PauseLink(client.NetPeer, Server.NetPeer);
        foreach (var syncedClient in Clients)
        {
            router.PauseLink(Server.NetPeer, syncedClient.NetPeer);
        }
        Server.NetworkSentMessages.Clear();
        client.NetworkSentMessages.Clear();

        client.Call(() =>
        {
            var command = new RaidDebugCommands.AllowRaidAiInterventionCoopCommand();
            CoopCommandResult result = command.ProcessCommand(
                new CoopCommandArgsFactory().FromValues(new[] { "off" }));
            Assert.True(result.Succeeded);
            Assert.Contains("server update requested", result.Output);
        });

        var request = client.NetworkSentMessages.GetMessages<NetworkRequestRaidAiInterventionConfigChange>().Single();
        Assert.False(request.Allow);

        // The command already turned the setting off on the client, so set it back: only the server can turn it off now.
        MapEventConfig.AllowRaidAiIntervention = true;
        router.ResumeLink(client.NetPeer, Server.NetPeer);
        router.DrainReady();
        var update = Server.NetworkSentMessages.GetMessages<NetworkRaidAiInterventionConfigChanged>().Single();
        Assert.False(update.Allow);
        Server.Call(() => Assert.False(MapEventConfig.AllowRaidAiIntervention));

        foreach (var syncedClient in Clients)
        {
            ResumeLinkAndAssertRaidAiInterventionOff(syncedClient);
        }
    }

    [Fact]
    public void SlowRaidMapEvent_DoesNotBlockFastForward()
    {
        var (_, mobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var target = CreateVillageTarget();

        // Simulate atleast one connected player so that unPause policy in ITimeControl for no connected players is not triggered
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), "PlayerOne");

        Server.Call(() => Server.Resolve<ITimeControlInterface>().ServerSetTimeControl(TimeControlEnum.Play_2x));
        Server.NetworkSentMessages.Clear();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
            mapEvent.MapEventVisual = MockMapEventVisual();
            mapEvent.Initialize(
                mobileParty.Party,
                settlement.Party,
                new RaidEventComponent(mapEvent));

            Assert.True(mapEvent.IsUnopposedVillageRaid());
            Assert.Equal(TimeControlEnum.Play_2x, Server.Resolve<ITimeControlInterface>().GetTimeControl());
        }, MapEventDisabledMethods);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMapEventLockChanged>());
    }

    [Theory]
    [InlineData(0.5f, Village.VillageStates.Normal, false)]
    [InlineData(0f, Village.VillageStates.Looted, false)]
    [InlineData(0.5f, Village.VillageStates.Normal, true)]
    public void CleanUpLoadedMapEvents_EndedAiRaid_ResetsVillageState(float hitPoints, Village.VillageStates expectedState, bool savedOnV148)
    {
        // a save where an AI raid already left the map event manager but still links its parties
        var aiRaiderMobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var target = CreateVillageTarget();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(aiRaiderMobilePartyId, out var aiRaiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            settlement.SettlementHitPoints = hitPoints;

            var mapEvent = CreateHostileActionMapEvent(aiRaiderParty.Party, settlement.Party, VillageHostileAction.Raid);
            Campaign.Current.MapEventManager._mapEvents.Remove(mapEvent);
            Assert.Equal(Village.VillageStates.BeingRaided, settlement.Village.VillageState);

            if (savedOnV148)
            {
                // A v1.4.8 save has no component settlement, and an unlisted event also gets no back-reference,
                // because AfterLoad only refills them for listed events
                mapEvent.Component.MapEvent = null!;
                mapEvent.SetMapEventSettlement(null!);
            }

            Server.Resolve<IMapEventLoadCleaner>().CleanUpLoadedMapEvents();

            Assert.True(mapEvent.IsFinalized);
            Assert.Null(aiRaiderParty.Party.MapEventSide);
            Assert.False(settlement.IsUnderRaid);
        }, MapEventDisabledMethods);

        foreach (var instance in Clients.Append(Server))
        {
            AssertVillageStateAndHitPoints(instance, target.SettlementId, target.VillageId, expectedState, hitPoints);
        }
    }

    [Theory]
    [InlineData(VillageHostileAction.ForceSupplies, Village.VillageStates.ForcedForSupplies)]
    [InlineData(VillageHostileAction.ForceVolunteers, Village.VillageStates.ForcedForVolunteers)]
    public void CleanUpLoadedMapEvents_EndedAiForceEvent_ResetsVillageState(
        VillageHostileAction action,
        Village.VillageStates forcedState)
    {
        // a save where an AI force event already left the map event manager but still links its parties
        var aiAttackerMobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var target = CreateVillageTarget();
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(aiAttackerMobilePartyId, out var aiAttackerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            settlement.SettlementHitPoints = 1f;

            var mapEvent = CreateHostileActionMapEvent(aiAttackerParty.Party, settlement.Party, action);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
            Campaign.Current.MapEventManager._mapEvents.Remove(mapEvent);
            Assert.Equal(forcedState, settlement.Village.VillageState);

            Server.Resolve<IMapEventLoadCleaner>().CleanUpLoadedMapEvents();

            Assert.True(mapEvent.IsFinalized);
            Assert.Null(aiAttackerParty.Party.MapEventSide);
            Assert.Empty(mapEvent.AttackerSide.Parties);
            Assert.Empty(mapEvent.DefenderSide.Parties);
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        foreach (var instance in Clients.Append(Server))
        {
            AssertVillageStateAndHitPoints(instance, target.SettlementId, target.VillageId, Village.VillageStates.Normal, 1f);
            instance.Call(() => Assert.False(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out _)));
        }
    }

    [Fact]
    public void ActiveSlowRaidMapEvent_SecondPlayerConversationIsAllowed()
    {
        var client = Clients.First();
        var (_, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (_, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        var target = CreateVillageTarget();
        var raiderPartyId = GetPartyBaseId(raiderMobilePartyId);
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            var mapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, VillageHostileAction.Raid);

            Assert.True(mapEvent.IsActiveSlowVillageRaid());
        }, MapEventDisabledMethods);

        Server.NetworkSentMessages.Clear();

        RequestConversation(client, joinerPartyId, raiderPartyId);

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(raiderPartyId, allowed.DefenderId);
        Assert.Equal(joinerPartyId, allowed.AttackerId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkConversationDenied>());
    }

    [Fact]
    public void ActiveSlowRaidMapEvent_StartSettlementEncounterRequestsJoinConversation()
    {
        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerTwo");
        var (_, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (_, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        var target = CreateVillageTarget();
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            var mapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, VillageHostileAction.Raid);

            Assert.True(mapEvent.IsActiveSlowVillageRaid());
        }, MapEventDisabledMethods);

        client.NetworkSentMessages.Clear();

        client.Call(() =>
        {
            client.Resolve<IControllerIdProvider>().SetControllerId("PlayerTwo");
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(client.ObjectManager.TryGetObject<Village>(target.VillageId, out var village));
            if (!client.ObjectManager.TryGetObject<PartyBase>(target.SettlementPartyId, out var settlementParty))
            {
                settlementParty = new PartyBase(settlement);
                Assert.True(client.ObjectManager.AddExisting(target.SettlementPartyId, settlementParty));
            }

            using (new AllowedThread())
            {
                settlement.Village = village;
                settlement.SetSettlementComponent(village);
                settlement.Party = settlementParty;
            }

            Assert.True(joinerParty.IsControlledByThisInstance());
            Assert.True(village.VillageState == Village.VillageStates.BeingRaided || settlement.Party.MapEvent?.IsActiveSlowVillageRaid() == true);
            var patchType = AccessTools.TypeByName("GameInterface.Services.MapEvents.Patches.EncounterManagerPatches");
            var prefix = AccessTools.Method(patchType, "Prefix");
            Assert.NotNull(prefix);

            var runOriginal = (bool)prefix.Invoke(null, new object[] { joinerParty, settlement })!;

            Assert.False(runOriginal);
        });

        var request = client.NetworkSentMessages.GetMessages<NetworkRequestConversation>().Single();
        Assert.Equal(target.SettlementPartyId, request.DefenderId);
        Assert.Equal(joinerPartyId, request.AttackerId);
        Assert.Equal(ConversationRestartSource.EncounterManager, request.Source);
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestStartSettlementEncounter>());
    }

    [Fact]
    public void RaidDefenderJoin_WithResistancePhase_UsesNormalBattleJoinReplication()
    {
        var client = Clients.First();
        var (raiderHeroId, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (joinerHeroId, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerTwo");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);
        string? raidMapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(raiderHeroId, out var raiderHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(joinerHeroId, out var joinerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

            using (new AllowedThread())
            {
                raiderParty.MemberRoster.AddToCounts(raiderHero.CharacterObject, 1);
                joinerParty.MemberRoster.AddToCounts(joinerHero.CharacterObject, 1);
                raiderHero.PartyBelongedTo = raiderParty;
                joinerHero.PartyBelongedTo = joinerParty;
            }

            var raidMapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, VillageHostileAction.Raid);
            Assert.NotNull(raidMapEvent);
            raidMapEvent.MapEventVisual = MockMapEventVisual();

            var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);
            AddSyntheticMapEventParty(raidMapEvent.DefenderSide, defenderParty.Party);

            Assert.False(raidMapEvent.IsActiveSlowVillageRaid());
            Assert.True(Server.ObjectManager.TryGetId(raidMapEvent, out raidMapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(raidMapEventId);

        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));

            joinerParty.Party.MapEventSide = mapEvent.DefenderSide;
        }, MapEventDisabledMethods);

        var request = client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>().Single();
        var reply = Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>().Single();
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.True(reply.Accepted);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
            Assert.Same(mapEvent, joinerParty.MapEvent);
            Assert.Same(mapEvent, raiderParty.MapEvent);
            Assert.True(mapEvent.IsRaid);
            Assert.IsType<RaidEventComponent>(mapEvent.Component);
            Assert.Same(joinerParty.Party.MapEventSide, mapEvent.DefenderSide);
            Assert.Same(raiderParty.Party.MapEventSide, mapEvent.AttackerSide);
        }, MapEventDisabledMethods);

        foreach (var instance in Clients)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
                Assert.Same(mapEvent, joinerParty.MapEvent);
                Assert.Same(mapEvent, raiderParty.MapEvent);
                Assert.True(mapEvent.IsRaid);
                Assert.IsType<RaidEventComponent>(mapEvent.Component);
                Assert.Same(joinerParty.Party.MapEventSide, mapEvent.DefenderSide);
                Assert.Same(raiderParty.Party.MapEventSide, mapEvent.AttackerSide);
            });
        }

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));

            joinerParty.Party.MapEventSide = mapEvent.DefenderSide;
            Assert.Same(mapEvent, joinerParty.MapEvent);
            Assert.Single(mapEvent.DefenderSide.Parties, party => party.Party == joinerParty.Party);
        }, MapEventDisabledMethods);
        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>());
    }

    [Fact]
    public void RaidJoinEncounter_RejectedJoinRestoresEncounterAndAllowsRetry()
    {
        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerTwo");
        var (raiderHeroId, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (joinerHeroId, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);
        string? raidMapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(raiderHeroId, out var raiderHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(joinerHeroId, out var joinerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

            using (new AllowedThread())
            {
                raiderParty.MemberRoster.AddToCounts(raiderHero.CharacterObject, 1);
                joinerParty.MemberRoster.AddToCounts(joinerHero.CharacterObject, 1);
                raiderHero.PartyBelongedTo = raiderParty;
                joinerHero.PartyBelongedTo = joinerParty;
            }

            var mapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, VillageHostileAction.Raid);
            var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);
            AddSyntheticMapEventParty(mapEvent.DefenderSide, defenderParty.Party);

            Assert.False(mapEvent.IsActiveSlowVillageRaid());
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out raidMapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(raidMapEventId);

        client.NetworkSentMessages.Clear();
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu), new[] { typeof(string) }))
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu), new[] { typeof(string) }))
            // The E2E router delivers reliable payloads synchronously. Keep the outgoing request recorded, but avoid
            // server-side map-event mutation while native JoinBattleInternal is still building local state.
            .Append(AccessTools.Method(
                typeof(E2E.Tests.Environment.TestNetworkRouter),
                nameof(E2E.Tests.Environment.TestNetworkRouter.SendReliablePayload),
                new[] { typeof(LiteNetLib.NetPeer), typeof(LiteNetLib.NetPeer), typeof(byte[]) }))
            .ToList();

        client.Call(() =>
        {
            client.Resolve<IControllerIdProvider>().SetControllerId("PlayerTwo");
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(joinerHeroId, out var joinerHero));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));

            using (new AllowedThread())
            {
                Campaign.Current.MainParty = joinerParty;
                joinerHero.PartyBelongedTo = joinerParty;
                Game.Current.PlayerTroop = joinerHero.CharacterObject;
            }

            var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            encounter._mapEvent = mapEvent;
            encounter._encounteredParty = mapEvent.AttackerSide.LeaderParty;
            Campaign.Current.PlayerEncounter = encounter;

            Assert.Same(joinerParty, MobileParty.MainParty);
            Assert.Same(mapEvent, PlayerEncounter.EncounteredBattle);
            Assert.True(mapEvent.IsRaidHostileAction());

            ClickHelpWithoutMenu(BattleSideEnum.Attacker);

            Assert.NotNull(PlayerEncounter.Current);
            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.Null(MobileParty.MainParty.MapEvent);
            Assert.Null(MobileParty.MainParty.Party.MapEventSide);
            Assert.DoesNotContain(mapEvent.AttackerSide.Parties, party => party.Party == joinerParty.Party);

            // Vanilla can retry the setter while the encounter menu is rebuilding. Keep the first request pending
            // and do not create a local back-reference or another wire request until the server replies.
            joinerParty.Party.MapEventSide = mapEvent.AttackerSide;
            Assert.Null(joinerParty.MapEvent);
            Assert.Null(joinerParty.Party.MapEventSide);
        }, disabledMethods);

        var request = client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>().Single();
        Assert.False(string.IsNullOrWhiteSpace(request.RequestId));
        Assert.Equal(raidMapEventId, request.MapEventId);
        Assert.Equal(joinerPartyId, request.PartyId);
        Assert.Equal(BattleSideEnum.Attacker, request.Side);

        client.Call(() =>
        {
            var gameStateManager = Game.Current.GameStateManager;
            var mapState = gameStateManager.CreateState<MapState>();
            mapState._menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            gameStateManager._gameStates.Add(mapState);
        });

        using var menuSwitchRecorder = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu), new[] { typeof(string) }));

        client.SimulateMessage(Server.NetPeer, new NetworkJoinBattleReply(
            request.RequestId,
            request.MapEventId,
            request.PartyId,
            accepted: false));

        Assert.Equal(new[] { "join_encounter" }, menuSwitchRecorder.MenusFor(client));
        menuSwitchRecorder.Clear();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));

            Assert.NotNull(PlayerEncounter.Current);
            Assert.False(PlayerEncounter.Current.IsJoinedBattle);
            Assert.Null(PlayerEncounter.Battle);
            Assert.Same(mapEvent, PlayerEncounter.EncounteredBattle);
            Assert.Null(joinerParty.MapEvent);
            Assert.Null(joinerParty.Party.MapEventSide);

            ClickHelpWithoutMenu(BattleSideEnum.Attacker);
            Assert.True(PlayerEncounter.Current.IsJoinedBattle);
            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.Null(joinerParty.MapEvent);
            Assert.Null(joinerParty.Party.MapEventSide);
        }, disabledMethods);

        Assert.Equal(new[] { "encounter" }, menuSwitchRecorder.MenusFor(client));
        menuSwitchRecorder.Clear();

        var requests = client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>().ToArray();
        Assert.Equal(2, requests.Length);
        Assert.False(string.IsNullOrWhiteSpace(requests[1].RequestId));
        Assert.NotEqual(requests[0].RequestId, requests[1].RequestId);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));

            using (new AllowedThread())
            {
                joinerParty.Party.MapEventSide = mapEvent.AttackerSide;
            }

            Assert.Same(mapEvent, joinerParty.MapEvent);
            Assert.Contains(mapEvent.AttackerSide.Parties, party => party.Party == joinerParty.Party);
        }, MapEventDisabledMethods);

        client.SimulateMessage(Server.NetPeer, new NetworkJoinBattleReply(
            requests[1].RequestId,
            requests[1].MapEventId,
            requests[1].PartyId,
            accepted: false));

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));

            Assert.True(PlayerEncounter.Current.IsJoinedBattle);
            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.Same(mapEvent, joinerParty.MapEvent);
            Assert.Contains(mapEvent.AttackerSide.Parties, party => party.Party == joinerParty.Party);
        }, MapEventDisabledMethods);

        Assert.Empty(menuSwitchRecorder.MenusFor(client));
    }

    [Fact]
    public void RaidResistance_MissionClaimedBeforeAttackerJoin_ReplaysModeAndAcceptsMissionEntry()
    {
        var client = Clients.First();
        var (raiderHeroId, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (joinerHeroId, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerTwo");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);
        string? raidMapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(raiderHeroId, out var raiderHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(joinerHeroId, out var joinerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

            using (new AllowedThread())
            {
                raiderParty.MemberRoster.AddToCounts(raiderHero.CharacterObject, 1);
                joinerParty.MemberRoster.AddToCounts(joinerHero.CharacterObject, 1);
                raiderHero.PartyBelongedTo = raiderParty;
                joinerHero.PartyBelongedTo = joinerParty;
            }

            var mapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, VillageHostileAction.Raid);
            var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);
            AddSyntheticMapEventParty(mapEvent.DefenderSide, defenderParty.Party);

            Assert.False(mapEvent.IsActiveSlowVillageRaid());
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out raidMapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(raidMapEventId);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(joinerHeroId, out var joinerHero));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));

            using (new AllowedThread())
            {
                Campaign.Current.MainParty = joinerParty;
                joinerHero.PartyBelongedTo = joinerParty;
                Game.Current.PlayerTroop = joinerHero.CharacterObject;
            }

            Assert.False(BattleModeRegistry.IsMission(raidMapEventId!));
        });

        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(raidMapEventId!)));

        try
        {
            Server.NetworkSentMessages.Clear();

            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestJoinBattle(
                System.Guid.NewGuid().ToString(),
                raidMapEventId!,
                joinerPartyId,
                BattleSideEnum.Attacker)), MapEventDisabledMethods);

            var replayedMode = Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>().Single();
            Assert.Equal(raidMapEventId, replayedMode.MapEventId);
            Assert.Equal((int)BattleStartMode.Mission, replayedMode.Mode);

            client.Call(() => Assert.True(BattleModeRegistry.IsMission(raidMapEventId!)));
            AssertHostileActionJoinerPresent(Server, raidMapEventId!, joinerPartyId);
            foreach (var instance in Clients)
            {
                AssertHostileActionJoinerPresent(instance, raidMapEventId!, joinerPartyId);
            }

            Server.NetworkSentMessages.Clear();

            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
                Guid.NewGuid().ToString(),
                (int)BattleStartMode.Mission,
                raidMapEventId!,
                joinerMobilePartyId)), MapEventDisabledMethods);

            Assert.True(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>().Single().Accepted);
            Assert.Equal(raidMapEventId, Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Single().MapEventId);

            foreach (var instance in Clients)
                instance.PumpGameThread();
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(raidMapEventId!));
            client.Call(BattleModeRegistry.End);
        }
    }

    [Fact]
    public void SlowRaidMapEvent_AttackerJoinRequest_AddsJoiner()
    {
        var client = Clients.First();
        var (_, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (_, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerTwo");
        var target = CreateVillageTarget();
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);
        string? raidMapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            var mapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, VillageHostileAction.Raid);

            Assert.True(mapEvent.IsActiveSlowVillageRaid());
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out raidMapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(raidMapEventId);

        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestJoinBattle(
            System.Guid.NewGuid().ToString(),
            raidMapEventId!,
            joinerPartyId,
            BattleSideEnum.Attacker)), MapEventDisabledMethods);

        Assert.Contains(
            Server.NetworkSentMessages.GetMessages<NetworkAddInvolvedParties>(),
            message => message.MapEventId == raidMapEventId && message.MapEventPartyIds.Length > 0);
        Assert.Contains(
            Server.NetworkSentMessages.GetMessages<NetworkHidePvpPopup>(),
            message => message.PartyIds.Contains(joinerPartyId));
        AssertHostileActionJoinerPresent(Server, raidMapEventId!, joinerPartyId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
            Assert.True(mapEvent.IsActiveSlowVillageRaid());
        }, MapEventDisabledMethods);

        foreach (var instance in Clients)
        {
            AssertHostileActionJoinerPresent(instance, raidMapEventId!, joinerPartyId);
        }
    }

    [Fact]
    public void SlowRaidMapEvent_DefenderJoin_UsesCanonicalSideAndContestsRaidBeforeMissionStart()
    {
        var client = Clients.First();
        var (raiderHeroId, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (joinerHeroId, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerTwo");
        var target = CreateVillageTarget();
        var raiderPartyId = GetPartyBaseId(raiderMobilePartyId);
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);
        string? raidMapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(raiderHeroId, out var raiderHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(joinerHeroId, out var joinerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            using (new AllowedThread())
            {
                raiderParty.MemberRoster.AddToCounts(raiderHero.CharacterObject, 1);
                joinerParty.MemberRoster.AddToCounts(joinerHero.CharacterObject, 1);
                raiderHero.PartyBelongedTo = raiderParty;
                joinerHero.PartyBelongedTo = joinerParty;
            }

            var mapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, VillageHostileAction.Raid);

            Assert.True(mapEvent.IsActiveSlowVillageRaid());
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out raidMapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(raidMapEventId);

        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu), new[] { typeof(string) }))
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu), new[] { typeof(string) }))
            .Append(AccessTools.Method(
                typeof(E2E.Tests.Environment.TestNetworkRouter),
                nameof(E2E.Tests.Environment.TestNetworkRouter.SendReliablePayload),
                new[] { typeof(LiteNetLib.NetPeer), typeof(LiteNetLib.NetPeer), typeof(byte[]) }))
            .ToList();

        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(joinerHeroId, out var joinerHero));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));

            using (new AllowedThread())
            {
                Campaign.Current.MainParty = joinerParty;
                joinerHero.PartyBelongedTo = joinerParty;
                Game.Current.PlayerTroop = joinerHero.CharacterObject;

                // A newly replicated defender side can still hold the enum default when the player joins.
                mapEvent.DefenderSide.MissionSide = BattleSideEnum.Attacker;
            }

            Assert.Equal(BattleSideEnum.Attacker, mapEvent.DefenderSide.MissionSide);

            var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
            encounter._mapEvent = mapEvent;
            encounter._encounteredParty = mapEvent.AttackerSide.LeaderParty;
            Campaign.Current.PlayerEncounter = encounter;

            var (defenderShown, defenderArgs) = InvokeRaidJoinEncounterConditionPostfix(
                "game_menu_join_encounter_help_defenders_on_condition");
            Assert.True(defenderShown);
            Assert.True(defenderArgs.IsEnabled);

            var (attackerShown, attackerArgs) = InvokeRaidJoinEncounterConditionPostfix(
                "game_menu_join_encounter_help_attackers_on_condition");
            Assert.False(attackerShown);
            Assert.False(attackerArgs.IsEnabled);

            ClickHelpWithoutMenu(BattleSideEnum.Defender);
            Assert.True(PlayerEncounter.Current.IsJoinedBattle);
            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.Null(joinerParty.MapEvent);
            Assert.Null(joinerParty.Party.MapEventSide);
        }, disabledMethods);

        var request = client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>().Single();
        Assert.Equal(raidMapEventId, request.MapEventId);
        Assert.Equal(joinerPartyId, request.PartyId);
        Assert.Equal(BattleSideEnum.Defender, request.Side);

        Server.NetworkSentMessages.Clear();
        Server.SimulateMessage(client.NetPeer, new NetworkRequestJoinBattle(
            Guid.NewGuid().ToString(),
            raidMapEventId!,
            raiderPartyId,
            BattleSideEnum.Defender));

        Assert.False(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>().Single().Accepted);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAddBattleParty>());
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
            Assert.True(mapEvent.IsActiveSlowVillageRaid());
        }, MapEventDisabledMethods);

        Server.Call(() => Assert.True(ServerBattleModeArbiter.TryClaimMission(raidMapEventId!)));
        try
        {
            Server.NetworkSentMessages.Clear();
            Server.SimulateMessage(client.NetPeer, request);

            Assert.True(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>().Single().Accepted);
            var joinMessages = Server.NetworkSentMessages.Messages.ToList();
            var addIndex = joinMessages.FindIndex(message => message is NetworkAddBattleParty);
            var modeIndex = joinMessages.FindIndex(message => message is NetworkBattleModeSet);
            Assert.True(addIndex >= 0);
            Assert.True(modeIndex > addIndex);

            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
                Assert.Same(mapEvent.DefenderSide, joinerParty.Party.MapEventSide);
                Assert.Single(mapEvent.DefenderSide.Parties, party => party.Party == joinerParty.Party);
                Assert.False(mapEvent.IsActiveSlowVillageRaid());
            }, MapEventDisabledMethods);

            foreach (var instance in Clients)
            {
                instance.Call(() =>
                {
                    Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
                    Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
                    Assert.Same(mapEvent.DefenderSide, joinerParty.Party.MapEventSide);
                    Assert.Single(mapEvent.DefenderSide.Parties, party => party.Party == joinerParty.Party);
                    Assert.False(mapEvent.IsActiveSlowVillageRaid());
                });
            }

            Server.NetworkSentMessages.Clear();
            Server.SimulateMessage(client.NetPeer, request);

            Assert.False(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>().Single().Accepted);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAddBattleParty>());
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(raidMapEventId!, out var mapEvent));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
                Assert.Single(mapEvent.DefenderSide.Parties, party => party.Party == joinerParty.Party);
                Assert.False(mapEvent.IsActiveSlowVillageRaid());
            }, MapEventDisabledMethods);

            Server.NetworkSentMessages.Clear();
            Server.SimulateMessage(client.NetPeer, new NetworkRequestJoinBattle(
                Guid.NewGuid().ToString(),
                "stale-map-event",
                joinerPartyId,
                BattleSideEnum.Defender));

            Assert.False(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>().Single().Accepted);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkAddBattleParty>());

            Server.NetworkSentMessages.Clear();
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
                Guid.NewGuid().ToString(),
                (int)BattleStartMode.Mission,
                raidMapEventId!,
                joinerMobilePartyId)), MapEventDisabledMethods);

            Assert.True(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>().Single().Accepted);
            Assert.Equal(
                raidMapEventId,
                Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Single().MapEventId);

            foreach (var instance in Clients)
                instance.PumpGameThread();
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(raidMapEventId!));
            client.Call(BattleModeRegistry.End);
        }
    }

    // Encounter menu init reads the joiner's side, which stays None until the server adds the joiner.
    // The raid row needs no defenders, otherwise the existing raid check skips vanilla before it reads the side.
    // With defenders, vanilla would open the encounter menu at once for an attacker.
    [Theory]
    [InlineData(VillageHostileAction.Raid, false, BattleSideEnum.Defender)]
    [InlineData(VillageHostileAction.ForceSupplies, false, BattleSideEnum.Defender)]
    [InlineData(VillageHostileAction.ForceSupplies, true, BattleSideEnum.Attacker)]
    public void VillageEncounterMenu_PendingJoin_OpensEncounterAfterServerAddAndAllowsLeaving(
        VillageHostileAction action,
        bool defended,
        BattleSideEnum side)
    {
        var join = OpenVillageJoinEncounter(action, defended);
        var client = join.Client;
        var disabledMethods = WithoutNetworkDelivery();

        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            var menuContext = Campaign.Current.CurrentMenuContext;
            Campaign.Current.GameMenuManager.RefreshMenuOptionConditions(menuContext);
            var helpId = side == BattleSideEnum.Defender ? "join_encounter_help_defenders" : "join_encounter_help_attackers";
            var help = menuContext.GameMenu.MenuOptions.Single(o => o.IdString == helpId);
            Assert.True(help.IsEnabled);
            ClickHelp(join.Behavior, side, new MenuCallbackArgs(menuContext, help.Text));
            AssertJoinerWaitsInJoinEncounter(join);
        }, disabledMethods);

        var request = client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>().Single();
        Assert.Equal(join.MapEventId, request.MapEventId);
        Assert.Equal(side, request.Side);

        Server.NetworkSentMessages.Clear();
        Server.Call(() => Server.SimulateMessage(client.NetPeer, request), disabledMethods);
        var reply = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>());
        Assert.Equal(request.RequestId, reply.RequestId);
        Assert.True(reply.Accepted);

        // Deliver the server's changes in wire order, stopping before the join reply.
        var beforeReply = Server.NetworkSentMessages.Messages.TakeWhile(message => message is not NetworkJoinBattleReply).ToArray();
        Assert.Single(beforeReply.OfType<NetworkAddBattleParty>());
        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            foreach (var message in beforeReply)
                client.SimulateMessage(Server.NetPeer, Server.SerializeForWire(message));
            client.PumpGameThread();
            var mapEvent = client.GetRegisteredObject<MapEvent>(join.MapEventId);
            var joinerParty = client.GetRegisteredObject<MobileParty>(join.JoinerMobilePartyId);
            Assert.Same(mapEvent.GetMapEventSide(side), joinerParty.Party.MapEventSide);
            Assert.Same(mapEvent, PlayerEncounter.Battle);
            Assert.True(PlayerEncounter.Current.IsJoinedBattle);
            var requests = client.Resolve<IBattleJoinRequestTracker>();
            Assert.True(requests.TryGetPendingJoin(PartyBase.MainParty, out _));
            Assert.Equal("encounter", Campaign.Current.CurrentMenuContext.GameMenu.StringId);
            Assert.Equal(1, join.EncounterInits);

            client.SimulateMessage(Server.NetPeer, Server.SerializeForWire<IMessage>(reply));
            client.PumpGameThread();

            Assert.False(requests.TryGetPendingJoin(PartyBase.MainParty, out _));
            var menuContext = Campaign.Current.CurrentMenuContext;
            Assert.Equal("encounter", menuContext.GameMenu.StringId);
            Assert.Equal(1, join.EncounterInits);
            var leaveOption = menuContext.GameMenu.MenuOptions.Single();
            Assert.True(leaveOption.IsEnabled);
            Assert.True(Campaign.Current.GameMenuManager.GetVirtualMenuOptionConditionsHold(menuContext, 0));
            leaveOption.OnConsequence(new MenuCallbackArgs(menuContext, leaveOption.Text));
        }, disabledMethods);

        var leave = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestLeaveBattle>());
        Assert.Equal(GetPartyBaseId(join.JoinerMobilePartyId), leave.PartyId);
    }

    // Another player's add reaches every client, so a player still deciding in join_encounter must stay there.
    [Fact]
    public void VillageJoinEncounter_AnotherPartyJoins_KeepsTheUndecidedPlayerInJoinEncounter()
    {
        var join = OpenVillageJoinEncounter(VillageHostileAction.ForceSupplies, defended: false);
        var client = join.Client;
        var (_, otherMobilePartyId) = CreatePlayerHeroParty("PlayerThree");
        var disabledMethods = WithoutNetworkDelivery();

        Server.NetworkSentMessages.Clear();
        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(join.MapEventId);
            var otherParty = Server.GetRegisteredObject<MobileParty>(otherMobilePartyId);
            otherParty.Party.MapEventSide = mapEvent.DefenderSide;
            Assert.Same(mapEvent.DefenderSide, otherParty.Party.MapEventSide);
        }, disabledMethods);

        var serverChanges = Server.NetworkSentMessages.Messages.ToArray();
        Assert.Single(serverChanges.OfType<NetworkAddBattleParty>());
        client.Call(() =>
        {
            foreach (var message in serverChanges)
                client.SimulateMessage(Server.NetPeer, Server.SerializeForWire(message));
            client.PumpGameThread();

            var mapEvent = client.GetRegisteredObject<MapEvent>(join.MapEventId);
            var otherParty = client.GetRegisteredObject<MobileParty>(otherMobilePartyId);
            Assert.Same(mapEvent.DefenderSide, otherParty.Party.MapEventSide);
            Assert.Equal("join_encounter", Campaign.Current.CurrentMenuContext.GameMenu.StringId);
            Assert.Equal(0, join.EncounterInits);
            Assert.Null(MobileParty.MainParty.Party.MapEventSide);
        }, disabledMethods);
    }

    public enum ArmyRole
    {
        None,
        Member,
        Leader,
    }

    // Vanilla sends an undefended attacker outside an army to menu_siege_strategies and an army member to army_wait, neither of which reads its side.
    // An army leader goes to the encounter menu instead, so it waits in join_encounter for the server's add.
    [Theory]
    [InlineData(VillageHostileAction.ForceSupplies, ArmyRole.None, "menu_siege_strategies")]
    [InlineData(VillageHostileAction.ForceVolunteers, ArmyRole.Member, "army_wait")]
    [InlineData(VillageHostileAction.ForceSupplies, ArmyRole.Leader, "join_encounter")]
    public void VillageJoinEncounter_UndefendedAttacker_OpensTheMenuForItsArmyRole(
        VillageHostileAction action,
        ArmyRole armyRole,
        string expectedMenu)
    {
        var join = OpenVillageJoinEncounter(action, defended: false);
        var client = join.Client;
        var armyId = TestEnvironment.CreateRegisteredObject<Army>();
        // The army_wait background reads the hero's culture, which the harness hero lacks.
        var disabledMethods = WithoutNetworkDelivery()
            .Append(AccessTools.Method(typeof(PlayerArmyWaitBehavior), nameof(PlayerArmyWaitBehavior.game_menu_army_wait_on_init)))
            .ToList();

        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            var army = client.GetRegisteredObject<Army>(armyId);
            using (new AllowedThread())
            {
                if (armyRole != ArmyRole.None) MobileParty.MainParty.Army = army;
                if (armyRole == ArmyRole.Leader) army.LeaderParty = MobileParty.MainParty;
            }

            ClickHelp(join.Behavior, BattleSideEnum.Attacker, new MenuCallbackArgs((MenuContext)null, null));
            Assert.Equal(expectedMenu, Campaign.Current.CurrentMenuContext.GameMenu.StringId);
            Assert.Equal(0, join.EncounterInits);
        }, disabledMethods);

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>());
        Assert.Equal(BattleSideEnum.Attacker, request.Side);
    }

    // The active slow raid already refuses Help attackers with no tooltip, so only force supplies shows the pending one.
    [Theory]
    [InlineData(VillageHostileAction.Raid, false)]
    [InlineData(VillageHostileAction.ForceSupplies, true)]
    public void VillageJoinEncounter_WhileJoinPending_DisablesHelpAndHidesLeaveUntilRejection(
        VillageHostileAction action,
        bool helpAttackersEnabledNormally)
    {
        var pendingHelpAttackersTooltip = helpAttackersEnabledNormally ? JoinEncounterConditionPatch.PendingJoinTooltip.ToString() : "";
        var join = OpenVillageJoinEncounter(action, defended: false);
        var client = join.Client;
        var handlerMock = new Mock<IMenuContextHandler>();
        handlerMock.Setup(handler => handler.OnMenuRefresh()).Callback(() =>
            Campaign.Current.GameMenuManager.RefreshMenuOptionConditions(Campaign.Current.CurrentMenuContext));

        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            var menuContext = Campaign.Current.CurrentMenuContext;
            menuContext.Handler = handlerMock.Object;
            Campaign.Current.GameMenuManager.RefreshMenuOptionConditions(menuContext);
            var helpAttackers = JoinOption(menuContext, "join_encounter_help_attackers");
            var helpDefenders = JoinOption(menuContext, "join_encounter_help_defenders");
            var leaveOption = JoinOption(menuContext, "join_encounter_leave");
            Assert.Equal(helpAttackersEnabledNormally, helpAttackers.IsEnabled);
            Assert.True(helpDefenders.IsEnabled);
            Assert.True(leaveOption.GetConditionsHold(Game.Current, menuContext));

            // Help waits in the same menu with its exit hidden until the server replies.
            join.Behavior.game_menu_join_encounter_help_defenders_on_consequence(new MenuCallbackArgs(menuContext, helpDefenders.Text));
            AssertJoinerWaitsInJoinEncounter(join);
            Assert.False(helpAttackers.IsEnabled);
            Assert.Equal(pendingHelpAttackersTooltip, helpAttackers.Tooltip.ToString());
            Assert.False(helpDefenders.IsEnabled);
            Assert.Equal(JoinEncounterConditionPatch.PendingJoinTooltip.ToString(), helpDefenders.Tooltip.ToString());
            Assert.False(leaveOption.GetConditionsHold(Game.Current, menuContext));
        }, WithoutNetworkDelivery());

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>());
        Assert.Equal(BattleSideEnum.Defender, request.Side);

        client.NetworkSentMessages.Clear();
        client.SimulateMessage(Server.NetPeer, new NetworkJoinBattleReply(
            request.RequestId, request.MapEventId, request.PartyId, accepted: false));

        client.Call(() =>
        {
            Assert.Null(PlayerEncounter.Battle);
            Assert.False(PlayerEncounter.Current.IsJoinedBattle);
            Assert.False(client.Resolve<IBattleJoinRequestTracker>().TryGetPendingJoin(PartyBase.MainParty, out _));
            var menuContext = Campaign.Current.CurrentMenuContext;
            var helpAttackers = JoinOption(menuContext, "join_encounter_help_attackers");
            var helpDefenders = JoinOption(menuContext, "join_encounter_help_defenders");
            var leaveOption = JoinOption(menuContext, "join_encounter_leave");
            Assert.Equal(helpAttackersEnabledNormally, helpAttackers.IsEnabled);
            Assert.True(helpDefenders.IsEnabled);
            Assert.True(leaveOption.GetConditionsHold(Game.Current, menuContext));

            // Now Leave exits cleanly without finalizing the raid.
            ClickDontGetInvolved();
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(Campaign.Current.CurrentMenuContext);
        }, WithoutNetworkDelivery());
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkMapEventFinalizeAttempted>());
    }

    // Clicks vanilla's "Don't get involved" in join_encounter.
    private static void ClickDontGetInvolved()
    {
        var menuContext = Campaign.Current.CurrentMenuContext;
        // Finish exits the menu, which unregisters its context by id.
        menuContext.StringId = "village_join_menu_context";
        var leaveOption = JoinOption(menuContext, "join_encounter_leave");
        leaveOption.OnConsequence(new MenuCallbackArgs(menuContext, leaveOption.Text));
    }

    private static GameMenuOption JoinOption(MenuContext menuContext, string optionId) =>
        menuContext.GameMenu.MenuOptions.Single(option => option.IdString == optionId);

    // Runs vanilla's Help consequence for one side with no menu open.
    private static void ClickHelpWithoutMenu(BattleSideEnum side) =>
        ClickHelp(ObjectHelper.SkipConstructor<EncounterGameMenuBehavior>(), side, new MenuCallbackArgs((MenuContext)null, null));

    private static void ClickHelp(EncounterGameMenuBehavior behavior, BattleSideEnum side, MenuCallbackArgs args)
    {
        if (side == BattleSideEnum.Attacker)
            behavior.game_menu_join_encounter_help_attackers_on_consequence(args);
        else
            behavior.game_menu_join_encounter_help_defenders_on_consequence(args);
    }

    /// <summary>PlayerTwo's client in join_encounter on PlayerOne's village action.</summary>
    private sealed class VillageJoinEncounter
    {
        public EnvironmentInstance Client { get; init; } = null!;
        public string MapEventId { get; init; } = null!;
        public string JoinerMobilePartyId { get; init; } = null!;
        public EncounterGameMenuBehavior Behavior { get; init; } = null!;

        /// <summary>How many times the encounter menu's init ran.</summary>
        public int EncounterInits { get; set; }
    }

    // The encounter menu's init runs the vanilla step that reads the joiner's side, and both Leave options run their vanilla calls.
    private VillageJoinEncounter OpenVillageJoinEncounter(VillageHostileAction action, bool defended)
    {
        var client = Clients.First();
        var (raiderHeroId, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (joinerHeroId, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerTwo");
        var target = CreateVillageTarget();
        var defenderTroopId = defended ? TestEnvironment.CreateRegisteredObject<CharacterObject>() : null;
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(raiderHeroId, out var raiderHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            using (new AllowedThread())
            {
                raiderParty.MemberRoster.AddToCounts(raiderHero.CharacterObject, 1);
                raiderHero.PartyBelongedTo = raiderParty;
            }

            var mapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, action);
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        var join = new VillageJoinEncounter
        {
            Client = client,
            MapEventId = mapEventId!,
            JoinerMobilePartyId = joinerMobilePartyId,
            Behavior = ObjectHelper.SkipConstructor<EncounterGameMenuBehavior>(),
        };

        client.Call(() =>
        {
            var mapEvent = client.GetRegisteredObject<MapEvent>(join.MapEventId);
            var joinerHero = client.GetRegisteredObject<Hero>(joinerHeroId);
            var joinerParty = client.GetRegisteredObject<MobileParty>(joinerMobilePartyId);

            using (new AllowedThread())
            {
                Campaign.Current.MainParty = joinerParty;
                joinerParty.MemberRoster.AddToCounts(joinerHero.CharacterObject, 1);
                joinerHero.PartyBelongedTo = joinerParty;
                Game.Current.PlayerTroop = joinerHero.CharacterObject;
                // Enough defenders that the encounter init doesn't take vanilla's village surrender path.
                if (defenderTroopId != null)
                    mapEvent.MapEventSettlement.Party.MemberRoster.AddToCounts(client.GetRegisteredObject<CharacterObject>(defenderTroopId), 50);
            }

            // PlayerEncounter.Finish writes the menu id, which the harness campaign doesn't have.
            Campaign.Current.MapStateData ??= new MapStateData();

            var starter = AddVanillaMenu(join.Behavior, "join_encounter",
                ("join_encounter_help_attackers", "Help attackers.", false),
                ("join_encounter_help_defenders", "Help defenders.", false),
                ("join_encounter_abandon", "Abandon army.", true),
                ("join_encounter_leave", "Don't get involved.", true));
            starter.AddGameMenu("encounter", "Encounter", initArgs =>
            {
                join.Behavior.UpdateVillageHostileActionEncounter(initArgs);
                join.EncounterInits++;
            });
            starter.AddGameMenuOption("encounter", "leave", "Leave...",
                leaveArgs => join.Behavior.game_menu_encounter_leave_on_condition(leaveArgs),
                leaveArgs => join.Behavior.game_menu_encounter_leave_on_consequence(leaveArgs), isLeave: true);
            starter.AddGameMenu("army_wait", "Army wait", _ => { });
            starter.AddGameMenu("menu_siege_strategies", "Siege strategies", _ => { });

            EnterJoinEncounter(join);

            Assert.False(Game.Current.GameStateManager.LastOrDefault<MapState>().MapConversationActive);
            Assert.True(mapEvent.DefenderSide.LeaderParty.IsSettlement);
            Assert.Equal(defended, mapEvent.DefenderSide.TroopCount > 0);
        }, MapEventDisabledMethods);

        return join;
    }

    // Opens join_encounter with a new encounter on the village action, as meeting the raider does.
    private static void EnterJoinEncounter(VillageJoinEncounter join)
    {
        var gameStateManager = Game.Current.GameStateManager;
        var mapState = gameStateManager.CreateState<MapState>();
        mapState._menuContext = ObjectHelper.SkipConstructor<MenuContext>();
        mapState._menuContext.GameMenu = Campaign.Current.GameMenuManager.GetGameMenu("join_encounter");
        gameStateManager._gameStates.Add(mapState);

        var encounter = ObjectHelper.SkipConstructor<PlayerEncounter>();
        encounter._encounteredParty = join.Client.GetRegisteredObject<MapEvent>(join.MapEventId).AttackerSide.LeaderParty;
        Campaign.Current.PlayerEncounter = encounter;
    }

    // The joiner waits in join_encounter, because opening the encounter menu with side None throws in its init.
    private static void AssertJoinerWaitsInJoinEncounter(VillageJoinEncounter join)
    {
        var mapEvent = join.Client.GetRegisteredObject<MapEvent>(join.MapEventId);
        Assert.Equal("join_encounter", Campaign.Current.CurrentMenuContext.GameMenu.StringId);
        Assert.Equal(0, join.EncounterInits);
        Assert.Same(mapEvent, PlayerEncounter.Battle);
        Assert.Null(join.Client.GetRegisteredObject<MobileParty>(join.JoinerMobilePartyId).Party.MapEventSide);
        Assert.Equal(BattleSideEnum.None, mapEvent.PlayerSide);
    }

    // Only multi-player non-raid starts are rejected, so one single-player non-raid row covers the accept path.
    [Theory]
    [InlineData(VillageHostileAction.ForceVolunteers)]
    public void SinglePlayerHostileAction_AttackMissionStart_IsAllowed(VillageHostileAction action)
    {
        var client = Clients.First();
        var hostileAction = CreateHostileActionWithOnePlayerParty(action);
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerOne");

        RequestRaidMission(hostileAction);

        var start = Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Single();
        Assert.Equal(hostileAction.MapEventId, start.MapEventId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(hostileAction.MapEventId, out var mapEvent));
            Assert.True(mapEvent.IsVillageHostileAction());
            Assert.False(mapEvent.HasMultiplePlayerParties());
        }, MapEventDisabledMethods);

        ServerBattleModeArbiter.Release(hostileAction.MapEventId);
    }

    // #2987: a naval raid opens on the accepted reply alone, so a player who never gets in must still give the battle back.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void NavalRaid_PlayerNeverGetsIntoTheMission_GivesTheBattleBack()
    {
        var raid = CreateNavalRaid();
        Server.Resolve<ServerBattleJoinHandler>().JoinReservationTimeout = TimeSpan.Zero;

        RequestRaidMission(raid);
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        Assert.True(ServerBattleModeArbiter.IsMissionClaimed(raid.MapEventId));
        Server.NetworkSentMessages.Clear();

        // The next tick drops the expired join.
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()), MapEventDisabledMethods);

        Assert.False(ServerBattleModeArbiter.IsClaimed(raid.MapEventId));
        var modeChange = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
        Assert.Equal(raid.MapEventId, modeChange.MapEventId);
        Assert.Equal((int)BattleStartMode.Unclaimed, modeChange.Mode);
    }

#if COOP_NAVAL
    // #2987: a raider whose game opens no mission says so and gives the battle back at once, also when the server only
    // accepted the start after they stopped waiting for it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Requirement", "BR-017")]
    public void NavalRaid_PlayerWhoseMissionDoesNotOpen_GivesTheBattleBackAtOnce(bool replyIsLate)
    {
        var raid = CreateNavalRaid();
        var client = Clients.First();
        // Through a public type of the same assembly, which may not be loaded yet.
        var patches = typeof(global::Missions.Naval.NavalShipEngine).Assembly.GetType("Missions.Naval.NavalRaidMissionPatches", throwOnError: true);
        var openRaid = AccessTools.Method(patches, "OpenNavalRaidMissionPrefix");
        var raidOpened = AccessTools.Method(patches, "OpenNavalRaidMissionFinalizer");
        Server.NetworkSentMessages.Clear();
        if (replyIsLate)
            Server.Resolve<TestNetworkRouter>().PauseLink(Server.NetPeer, client.NetPeer);

        client.Call(() =>
        {
            var coordinator = UseBattleStartCoordinatorOf(client);
            if (replyIsLate)
                coordinator.ReplyTimeout = TimeSpan.Zero;
            var previousParty = Campaign.Current.MainParty;
            try
            {
                Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(raid.AttackerMobilePartyId);
                PlayerEncounter.Start();
                PlayerEncounter.Current._mapEvent = client.GetRegisteredObject<MapEvent>(raid.MapEventId);

                var arguments = new object?[] { null, null };
                bool vanillaOpens = (bool)openRaid.Invoke(null, arguments)!;
                Assert.Equal(!replyIsLate, vanillaOpens);
                raidOpened.Invoke(null, new[] { null, arguments[1] });
            }
            finally
            {
                Campaign.Current.MainParty = previousParty;
                Campaign.Current.PlayerEncounter = null;
            }
        }, MapEventDisabledMethods);

        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBattleOpenRefused>());
        Assert.False(ServerBattleModeArbiter.IsClaimed(raid.MapEventId));
    }
#endif

    private delegate bool TryGetSenderParty(object sender, string partyId, MapEvent mapEvent, out Player player, out MobileParty party);

    // #2987: the network thread can drop the raider right after the server looked them up for the start.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void NavalRaid_PlayerDropsWhileTheServerAcceptsTheStart_GivesTheBattleBack()
    {
        var peer = Clients.First().NetPeer;
        var raid = CreateNavalRaid();
        Server.Resolve<ServerBattleJoinHandler>().JoinReservationTimeout = TimeSpan.Zero;
        var playerManager = Server.Resolve<IPlayerManager>();
        var droppingPlayerManager = new Mock<IPlayerManager>();
        droppingPlayerManager.Setup(manager => manager.TryGetSenderPartyInBattle(peer, raid.AttackerMobilePartyId,
                It.IsAny<MapEvent>(), out It.Ref<Player>.IsAny, out It.Ref<MobileParty>.IsAny))
            .Returns(new TryGetSenderParty((object sender, string partyId, MapEvent mapEvent, out Player player, out MobileParty party) =>
            {
                bool found = playerManager.TryGetSenderPartyInBattle(sender, partyId, mapEvent, out player, out party);
                playerManager.ClearPeer(peer);
                return found;
            }));
        using var handler = ReplaceMissionStartHandler(droppingPlayerManager.Object, Server.Resolve<INetwork>());

        RequestRaidMission(raid);
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        Assert.False(playerManager.TryGetPlayer(peer, out _));

        // The next tick drops the expired join.
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()), MapEventDisabledMethods);

        Assert.False(ServerBattleModeArbiter.IsClaimed(raid.MapEventId));
    }

    // #2987: a start that fails before its accepted reply takes its joins back too, or they would end a later start's claim.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void MultiPlayerRaid_AcceptedReplyFails_GivesTheBattleBackAndTheNextStartKeepsIt()
    {
        var raid = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);
        bool replyFails = true;
        using var handler = ReplaceMissionStartHandler(Server.Resolve<IPlayerManager>(),
            CreateFailingNetwork(message => replyFails && message is NetworkBattleStartReply { Accepted: true }));
        Server.InternalMessages.Clear();

        RequestRaidMission(raid);

        Assert.False(ServerBattleModeArbiter.IsClaimed(raid.MapEventId));
        Assert.False(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>());
        var accepted = Server.InternalMessages.GetMessages<BattleJoinAccepted>().Select(join => join.ReservationId).ToArray();
        Assert.Equal(2, accepted.Length);
        Assert.Equal(accepted.OrderBy(id => id),
            Server.InternalMessages.GetMessages<BattleJoinCancelled>().Select(join => join.ReservationId).OrderBy(id => id));
        Assert.False(Server.Resolve<IBattleJoinLedger>().HasJoins(raid.MapEventId));

        replyFails = false;
        WoundPlayer("PlayerTwo");
        RequestRaidMission(raid);

        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        AssertRaidBelongsToTheMission(raid);
        ServerBattleModeArbiter.Release(raid.MapEventId);
    }

    // #2987: only the player who was told to open the mission counts as loading when a later send fails.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void MultiPlayerRaid_SecondMissionStartFails_WaitsOnlyForThePlayerWhoWasTold()
    {
        var raid = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);
        int startsSent = 0;
        using var handler = ReplaceMissionStartHandler(Server.Resolve<IPlayerManager>(),
            CreateFailingNetwork(message =>
            {
                if (message is not NetworkStartAttackMission)
                    return false;
                startsSent++;
                return startsSent == 2;
            }));
        Server.InternalMessages.Clear();

        RequestRaidMission(raid);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>());
        AssertRaidBelongsToTheMission(raid);
        var told = Assert.Single(Clients, client => client.InternalMessages.GetMessages<NetworkStartAttackMission>().Any());
        var untold = told == Clients.First() ? "PlayerTwo" : "PlayerOne";
        Assert.Equal(untold, Assert.Single(Server.InternalMessages.GetMessages<BattleJoinCancelled>()).ControllerId);

        var start = Assert.Single(told.InternalMessages.GetMessages<NetworkStartAttackMission>());
        told.Call(() => told.Resolve<INetwork>().SendAll(new NetworkBattleOpenRefused(raid.MapEventId, start.ReservationId)),
            MapEventDisabledMethods);

        Assert.False(ServerBattleModeArbiter.IsClaimed(raid.MapEventId));
    }

    // #2987: an accepted start that reaches nobody is announced like any other, and then the battle is free again.
    [Fact]
    [Trait("Requirement", "BR-017")]
    public void MultiPlayerRaid_EveryMissionStartFails_GivesTheBattleBackAfterAnnouncingTheMission()
    {
        var raid = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);
        using var handler = ReplaceMissionStartHandler(Server.Resolve<IPlayerManager>(),
            CreateFailingNetwork(message => message is NetworkStartAttackMission));

        RequestRaidMission(raid);

        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
        Assert.False(ServerBattleModeArbiter.IsClaimed(raid.MapEventId));
        Assert.Equal(new[] { (int)BattleStartMode.Mission, (int)BattleStartMode.Unclaimed },
            Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>().Select(change => change.Mode));
    }

    [Fact]
    public void MultiPlayerRaid_AttackMissionStart_IsAllowed()
    {
        var hostileAction = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);

        RequestRaidMission(hostileAction);

        var starts = Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().ToArray();
        Assert.Equal(2, starts.Length);
        Assert.All(starts, start =>
        {
            Assert.Equal(hostileAction.MapEventId, start.MapEventId);
            Assert.Equal(hostileAction.AttackerMobilePartyId, start.InitiatingPartyId);
        });

        var mode = Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>().Single();
        Assert.Equal(hostileAction.MapEventId, mode.MapEventId);
        Assert.Equal((int)BattleStartMode.Mission, mode.Mode);

        var reply = Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>().Single();
        Assert.True(reply.Accepted);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(hostileAction.MapEventId, out var mapEvent));
            Assert.True(mapEvent.IsRaidHostileAction());
            Assert.True(mapEvent.HasMultiplePlayerParties());
            Assert.False(mapEvent.IsUnsupportedMultiPlayerHostileAction());
        }, MapEventDisabledMethods);

        ServerBattleModeArbiter.Release(hostileAction.MapEventId);
    }

    [Fact]
    public void MultiPlayerRaid_WoundedNonInitiator_MissionStart_LeavesBattle()
    {
        var hostileAction = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);
        string woundedPartyId = WoundPlayer("PlayerTwo");
        BattleJoinCancelled? cancelled = null;
        Server.Resolve<IMessageBroker>().Subscribe<BattleJoinCancelled>(payload => cancelled = payload.What);

        RequestRaidMission(hostileAction);

        var left = Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>().Single();
        Assert.Equal(woundedPartyId, left.PartyId);
        Assert.False(left.LeaveSiege);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>());
        Assert.True(cancelled.HasValue);
        Assert.Equal(hostileAction.MapEventId, cancelled.Value.InstanceId);
        Assert.Equal("PlayerTwo", cancelled.Value.ControllerId);

        AssertHostileActionJoinerLeft(Server, hostileAction.MapEventId, hostileAction.AttackerPartyId, woundedPartyId);
        foreach (var syncedClient in Clients)
        {
            AssertHostileActionJoinerLeft(syncedClient, hostileAction.MapEventId, hostileAction.AttackerPartyId, woundedPartyId);
        }

        // The raider is on the way into the mission, so the player taken out can't give the battle back.
        AssertRaidBelongsToTheMission(hostileAction);
        ServerBattleModeArbiter.Release(hostileAction.MapEventId);
    }

    [Fact]
    public void MultiPlayerRaid_WoundedParticipant_LateMissionJoin_KeepsExistingPlayerInBattle()
    {
        var firstClient = Clients.First();
        var secondClient = Clients.Last();
        var hostileAction = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);
        string? firstPlayerMobilePartyId = null;
        string? secondPlayerMobilePartyId = null;
        string? firstPlayerPartyId = null;
        string? secondPlayerPartyId = null;

        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            Assert.True(playerManager.TryGetPlayer("PlayerOne", out var firstPlayer));
            Assert.True(playerManager.TryGetPlayer("PlayerTwo", out var secondPlayer));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(firstPlayer.HeroId, out var firstPlayerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(firstPlayer.MobilePartyId, out var firstPlayerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(secondPlayer.MobilePartyId, out var secondPlayerParty));
            Assert.False(firstPlayerHero.IsWounded);

            firstPlayerMobilePartyId = firstPlayer.MobilePartyId;
            secondPlayerMobilePartyId = secondPlayer.MobilePartyId;
            Assert.True(Server.ObjectManager.TryGetId(firstPlayerParty.Party, out firstPlayerPartyId));
            Assert.True(Server.ObjectManager.TryGetId(secondPlayerParty.Party, out secondPlayerPartyId));
        }, MapEventDisabledMethods);

        Assert.NotNull(firstPlayerMobilePartyId);
        Assert.NotNull(secondPlayerMobilePartyId);
        Assert.NotNull(firstPlayerPartyId);
        Assert.NotNull(secondPlayerPartyId);

        try
        {
            Server.NetworkSentMessages.Clear();
            firstClient.Call(() => firstClient.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
                Guid.NewGuid().ToString(),
                (int)BattleStartMode.Mission,
                hostileAction.MapEventId,
                firstPlayerMobilePartyId!)), MapEventDisabledMethods);
            Assert.True(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>().Single().Accepted);
            Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Count());

            Server.Call(() =>
            {
                var playerManager = Server.Resolve<IPlayerManager>();
                Assert.True(playerManager.TryGetPlayer("PlayerOne", out var firstPlayer));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(firstPlayer.HeroId, out var firstPlayerHero));

                firstPlayerHero.HitPoints = 1;
                Assert.True(firstPlayerHero.IsWounded);
            }, MapEventDisabledMethods);

            Server.NetworkSentMessages.Clear();

            secondClient.Call(() => secondClient.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
                Guid.NewGuid().ToString(),
                (int)BattleStartMode.Mission,
                hostileAction.MapEventId,
                secondPlayerMobilePartyId!)), MapEventDisabledMethods);

            Assert.True(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>().Single().Accepted);
            Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Count());
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>());
            AssertHostileActionJoinerPresent(Server, hostileAction.MapEventId, firstPlayerPartyId!);
            AssertHostileActionJoinerPresent(Server, hostileAction.MapEventId, secondPlayerPartyId!);
            foreach (var syncedClient in Clients)
            {
                AssertHostileActionJoinerPresent(syncedClient, hostileAction.MapEventId, firstPlayerPartyId!);
                AssertHostileActionJoinerPresent(syncedClient, hostileAction.MapEventId, secondPlayerPartyId!);
            }
        }
        finally
        {
            ServerBattleModeArbiter.Release(hostileAction.MapEventId);
        }
    }

    [Theory]
    [InlineData(VillageHostileAction.ForceSupplies)]
    public void MultiPlayerNonRaidHostileAction_AttackMissionStart_IsRejected(VillageHostileAction action)
    {
        var hostileAction = CreateHostileActionWithTwoPlayerParties(action);

        RequestRaidMission(hostileAction);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>());

        var reply = Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>().Single();
        Assert.False(reply.Accepted);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(hostileAction.MapEventId, out var mapEvent));
            Assert.True(mapEvent.HasMultiplePlayerParties());
            Assert.True(mapEvent.IsUnsupportedMultiPlayerHostileAction());
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void MultiPlayerRaid_BattleSimulationStart_IsAllowed()
    {
        var client = Clients.First();
        var hostileAction = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);

        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
            Guid.NewGuid().ToString(),
            (int)BattleStartMode.Simulation,
            hostileAction.MapEventId,
            hostileAction.AttackerMobilePartyId)), MapEventDisabledMethods);

        var open = Server.NetworkSentMessages.GetMessages<NetworkOpenBattleSimulation>().Single();
        Assert.Equal(hostileAction.MapEventId, open.MapEventId);

        var mode = Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>().Single();
        Assert.Equal(hostileAction.MapEventId, mode.MapEventId);
        Assert.Equal((int)BattleStartMode.Simulation, mode.Mode);

        var reply = Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>().Single();
        Assert.True(reply.Accepted);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(hostileAction.MapEventId, out var mapEvent));
            Assert.True(mapEvent.IsRaid);
            Assert.True(mapEvent.HasMultiplePlayerParties());
            Assert.True(mapEvent.BattleObserver is ForwardingBattleObserver);
        }, MapEventDisabledMethods);

        ServerBattleModeArbiter.Release(hostileAction.MapEventId);
    }

    [Theory]
    [InlineData(VillageHostileAction.ForceSupplies)]
    public void MultiPlayerNonRaidHostileAction_BattleSimulationStart_IsRejected(VillageHostileAction action)
    {
        var client = Clients.First();
        var hostileAction = CreateHostileActionWithTwoPlayerParties(action);

        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
            Guid.NewGuid().ToString(),
            (int)BattleStartMode.Simulation,
            hostileAction.MapEventId,
            hostileAction.AttackerMobilePartyId)), MapEventDisabledMethods);

        var cancelled = Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>().Single();
        Assert.Equal(hostileAction.MapEventId, cancelled.MapEventId);
        Assert.Equal((int)BattleStartMode.Unclaimed,
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>()).Mode);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkOpenBattleSimulation>());
        Assert.False(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(hostileAction.MapEventId, out var mapEvent));
            Assert.True(mapEvent.HasMultiplePlayerParties());
            Assert.False(mapEvent.BattleObserver is ForwardingBattleObserver);
            Assert.False(ServerBattleModeArbiter.IsClaimed(hostileAction.MapEventId));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void MultiPlayerNonRaidHostileAction_BattleSimulationJoiner_CancelsRunningSimulation()
    {
        var pacer = Clients.First();
        var joiner = Clients.Skip(1).First();
        var hostileAction = CreateHostileActionWithOnePlayerParty(VillageHostileAction.ForceSupplies);
        var (_, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);
        TestEnvironment.ConnectRegisteredPlayer(pacer, "PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(joiner, "PlayerTwo");

        StartBattleSimulation(pacer, hostileAction);
        Server.NetworkSentMessages.Clear();

        joiner.Call(() => joiner.Resolve<INetwork>().SendAll(new NetworkRequestJoinBattle(
            Guid.NewGuid().ToString(),
            hostileAction.MapEventId,
            joinerPartyId,
            BattleSideEnum.Attacker)), MapEventDisabledMethods);

        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
        Server.Call(() => Assert.False(ServerBattleModeArbiter.IsClaimed(hostileAction.MapEventId)));
    }

    /// <summary>
    /// BR-003: the accept of a player's first simulation comes too late, after a joiner ended that simulation and left again
    /// and the player started a second one. Giving the first one up must not stop the second.
    /// </summary>
    [Fact]
    [Trait("Requirement", "BR-003")]
    public void HostileAction_LateAcceptOfAnEndedSimulation_KeepsThePlayersNextSimulation()
    {
        var pacer = Clients.First();
        var joiner = Clients.Skip(1).First();
        var hostileAction = CreateHostileActionWithOnePlayerParty(VillageHostileAction.ForceSupplies);
        var (_, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);
        TestEnvironment.ConnectRegisteredPlayer(pacer, "PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(joiner, "PlayerTwo");
        var router = Server.Resolve<TestNetworkRouter>();

        try
        {
            router.PauseLink(Server.NetPeer, pacer.NetPeer);
            pacer.Call(() =>
            {
                var coordinator = pacer.Resolve<BattleStartCoordinator>();
                coordinator.ReplyTimeout = TimeSpan.Zero;
                Assert.False(coordinator.RequestBlocking(
                    BattleStartMode.Simulation, hostileAction.MapEventId, hostileAction.AttackerMobilePartyId));
            }, MapEventDisabledMethods);

            joiner.Call(() => joiner.Resolve<INetwork>().SendAll(new NetworkRequestJoinBattle(
                Guid.NewGuid().ToString(), hostileAction.MapEventId, joinerPartyId, BattleSideEnum.Attacker)),
                MapEventDisabledMethods);
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
            joiner.Call(() => joiner.Resolve<INetwork>().SendAll(new NetworkRequestLeaveBattle(joinerPartyId)),
                MapEventDisabledMethods);
            StartBattleSimulation(pacer, hostileAction);
            Server.NetworkSentMessages.Clear();

            pacer.Call(() =>
            {
                router.ResumeLink(Server.NetPeer, pacer.NetPeer);
                router.DrainReady();
            }, MapEventDisabledMethods);

            Assert.NotNull(Assert.Single(pacer.NetworkSentMessages.GetMessages<NetworkCancelBattleSimulation>()).LateStartRequestId);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
            Server.Call(() =>
            {
                Assert.True(ServerBattleModeArbiter.IsClaimed(hostileAction.MapEventId));
                Assert.IsType<ForwardingBattleObserver>(
                    Server.GetRegisteredObject<MapEvent>(hostileAction.MapEventId).BattleObserver);
            });
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(hostileAction.MapEventId));
        }
    }

    [Fact]
    public void MultiPlayerRaid_BattleSimulationJoinerRetreat_RemovesOnlyJoinerAndKeepsEvent()
    {
        var leaderClient = Clients.First();
        var joinerClient = Clients.Skip(1).First();
        var hostileAction = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);
        string joinerMobilePartyId = null!;
        string joinerPartyId = null!;
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("PlayerTwo", out var joiner));
            joinerMobilePartyId = joiner.MobilePartyId;
            joinerPartyId = GetPartyBaseId(joinerMobilePartyId);
        });
        var ended = new List<MapEvent>();
        Server.Call(() => CampaignEvents.MapEventEnded.AddNonSerializedListener(this, ended.Add));

        try
        {
            Server.NetworkSentMessages.Clear();

            joinerClient.Call(() => joinerClient.Resolve<INetwork>().SendAll(
                new NetworkBattleStartRequest(
                    Guid.NewGuid().ToString(),
                    (int)BattleStartMode.Simulation,
                    hostileAction.MapEventId,
                    joinerMobilePartyId)),
                MapEventDisabledMethods);

            Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);

            Server.NetworkSentMessages.Clear();
            joinerClient.Call(() => joinerClient.Resolve<INetwork>().SendAll(
                new NetworkCancelBattleSimulation(hostileAction.MapEventId)),
                MapEventDisabledMethods);

            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
            Assert.Equal(joinerPartyId,
                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>()).PartyId);
            Assert.Empty(ended);

            foreach (var instance in Clients.Append(Server))
            {
                AssertHostileActionJoinerLeft(instance, hostileAction.MapEventId,
                    hostileAction.AttackerPartyId, joinerPartyId);
                instance.Call(() => Assert.False(instance.GetRegisteredObject<MapEvent>(hostileAction.MapEventId).IsFinalized));
            }
            Server.Call(() => Assert.False(ServerBattleModeArbiter.IsClaimed(hostileAction.MapEventId)));

            // The side leader can start another simulation on the still-registered battle.
            StartBattleSimulation(leaderClient, hostileAction);
            Server.Call(() =>
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(hostileAction.MapEventId);
                mapEvent._battleState = BattleState.AttackerVictory;
                Server.Resolve<IMessageBroker>().Publish(leaderClient.NetPeer,
                    new NetworkAdvanceBattleSimulation(hostileAction.MapEventId, 1));
                Assert.True(mapEvent.IsFinalized);
                Assert.Same(mapEvent, Assert.Single(ended));
                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
            }, MapEventDisabledMethods);
        }
        finally
        {
            Server.Call(() => CampaignEvents.MapEventEnded.ClearListeners(this));
            Server.Call(() => ServerBattleModeArbiter.Release(hostileAction.MapEventId));
        }
    }

    [Fact]
    public void MultiPlayerRaid_BattleSimulationCancel_ThatTimesOutBeforeItStarts_EndsTheSessionOnTheNextPump()
    {
        var client = Clients.First();
        var hostileAction = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);

        try
        {
            StartBattleSimulation(client, hostileAction);
            Server.NetworkSentMessages.Clear();

            // The cancel reaches the server's poller while nothing pumps, so its blocking teardown expires.
            Server.Call(() =>
            {
                using var shortTimeout = GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200));
                var broker = Server.Resolve<IMessageBroker>();
                Assert.Null(RunOnServerPoller(() =>
                    broker.Publish(client.NetPeer, new NetworkCancelBattleSimulation(hostileAction.MapEventId))));
                Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
                Assert.True(ServerBattleModeArbiter.IsClaimed(hostileAction.MapEventId));
            }, MapEventDisabledMethods);
            Server.PumpGameThread();

            Assert.Equal(hostileAction.MapEventId,
                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>()).MapEventId);
            Assert.Equal((int)BattleStartMode.Unclaimed,
                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>()).Mode);
            Server.Call(() =>
            {
                Assert.False(ServerBattleModeArbiter.IsClaimed(hostileAction.MapEventId));
                Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(hostileAction.MapEventId, out _));
            }, MapEventDisabledMethods);
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(hostileAction.MapEventId));
        }
    }

    [Fact]
    public void MultiPlayerRaid_BattleSimulationCancel_QueuedAfterClaimRelease_AfterWinningAdvance_IsIgnored()
    {
        var leaderClient = Clients.First();
        var joinerClient = Clients.Skip(1).First();
        var hostileAction = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);
        var ended = new List<MapEvent>();
        Thread advanceQueued = null;
        Thread cancelQueued = null;
        Exception advanceFailure = null;
        Exception cancelFailure = null;

        Server.Call(() => CampaignEvents.MapEventEnded.AddNonSerializedListener(this, ended.Add));
        try
        {
            StartBattleSimulation(leaderClient, hostileAction);
            Server.NetworkSentMessages.Clear();
            Server.Call(() =>
            {
                using var shortTimeout = GameThread.Instance.LimitFrameDrain(
                    TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));
                Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(hostileAction.MapEventId, out var mapEvent));
                mapEvent._battleState = BattleState.AttackerVictory;
                Assert.Equal(0, GameThread.Instance.QueueLength);
                advanceQueued = StartOnServerPoller(
                    () => Server.Resolve<IMessageBroker>().Publish(leaderClient.NetPeer,
                        new NetworkAdvanceBattleSimulation(hostileAction.MapEventId, 1)),
                    exception => advanceFailure = exception);
                Assert.True(SpinWait.SpinUntil(() => GameThread.Instance.QueueLength == 1, TimeSpan.FromSeconds(10)));
                cancelQueued = StartOnServerPoller(
                    () => Server.Resolve<IMessageBroker>().Publish(leaderClient.NetPeer,
                        new NetworkCancelBattleSimulation(hostileAction.MapEventId)),
                    exception => cancelFailure = exception);
                Assert.True(SpinWait.SpinUntil(() => GameThread.Instance.QueueLength == 2, TimeSpan.FromSeconds(10)));
            }, MapEventDisabledMethods);

            Server.PumpGameThread();
            Assert.True(advanceQueued.Join(TimeSpan.FromSeconds(10)), "the advance poller did not return");
            Assert.True(cancelQueued.Join(TimeSpan.FromSeconds(10)), "the cancel poller did not return");
            Assert.Null(advanceFailure);
            Assert.Null(cancelFailure);

            Server.PumpGameThread();

            Assert.Single(ended);
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
            Server.Call(() => Assert.False(ServerBattleModeArbiter.IsClaimed(hostileAction.MapEventId)), MapEventDisabledMethods);
        }
        finally
        {
            Server.Call(() => CampaignEvents.MapEventEnded.ClearListeners(this));
            Server.Call(() => ServerBattleModeArbiter.Release(hostileAction.MapEventId));
        }
    }

    [Fact]
    public void MultiPlayerRaid_BattleSimulationCancel_QueuedAfterClaimRelease_DoubleCancel_IsIgnored()
    {
        var client = Clients.First();
        var hostileAction = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);
        var ended = new List<MapEvent>();

        Server.Call(() => CampaignEvents.MapEventEnded.AddNonSerializedListener(this, ended.Add));
        try
        {
            StartBattleSimulation(client, hostileAction);
            Server.NetworkSentMessages.Clear();
            Server.Call(() =>
            {
                var broker = Server.Resolve<IMessageBroker>();
                using var shortTimeout = GameThread.Instance.LimitFrameDrain(
                    TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200));
                Assert.Null(RunOnServerPoller(() =>
                {
                    broker.Publish(client.NetPeer,
                        new NetworkCancelBattleSimulation(hostileAction.MapEventId));
                    broker.Publish(client.NetPeer,
                        new NetworkCancelBattleSimulation(hostileAction.MapEventId));
                }));
                Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
            }, MapEventDisabledMethods);

            Server.PumpGameThread();

            Assert.Single(ended);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
            Server.Call(() => Assert.False(ServerBattleModeArbiter.IsClaimed(hostileAction.MapEventId)), MapEventDisabledMethods);
        }
        finally
        {
            Server.Call(() => CampaignEvents.MapEventEnded.ClearListeners(this));
            Server.Call(() => ServerBattleModeArbiter.Release(hostileAction.MapEventId));
        }
    }

    [Fact]
    public void MultiPlayerRaid_BattleSimulationPacerDisconnect_ThatTimesOutBeforeItStarts_FinishesOnceOnTheNextPump()
    {
        var client = Clients.First();
        var hostileAction = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);
        MapEvent completedBattle = null!;

        try
        {
            StartBattleSimulation(client, hostileAction);
            Server.NetworkSentMessages.Clear();

            Server.Call(() =>
            {
                // Simulation rounds can't resolve in the test campaign, so the battle is already decided and the
                // disconnect only has to end the session.
                Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(hostileAction.MapEventId, out var mapEvent));
                completedBattle = mapEvent;
                mapEvent._battleState = BattleState.AttackerVictory;

                using var shortTimeout = GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200));
                var handler = Server.Resolve<BattleSimulationRunHandler>();
                Assert.Null(RunOnServerPoller(() => handler.Handle_PlayerDisconnected(
                    new MessagePayload<Common.Network.Messages.PlayerDisconnected>(
                        this, new Common.Network.Messages.PlayerDisconnected(client.NetPeer, default)))));
                Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
            }, MapEventDisabledMethods);
            Server.PumpGameThread();

            Assert.Equal(hostileAction.MapEventId,
                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>()).MapEventId);
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationLoot>());
            Server.Call(() =>
            {
                Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(hostileAction.MapEventId, out _));
                Assert.True(completedBattle.IsFinalized);
                Assert.False(completedBattle.BattleObserver is ForwardingBattleObserver);
                Assert.False(ServerBattleModeArbiter.IsClaimed(hostileAction.MapEventId));
            }, MapEventDisabledMethods);

            // The session was forgotten, so a late advance finds nothing to finish again.
            client.Call(() => client.Resolve<INetwork>().SendAll(
                new NetworkAdvanceBattleSimulation(hostileAction.MapEventId, 1)), MapEventDisabledMethods);
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(hostileAction.MapEventId));
        }
    }

    [Fact]
    public void MultiPlayerRaid_BattleSimulationPacerDisconnect_WithoutWinner_CancelsOnceOnTheNextPump()
    {
        var client = Clients.First();
        var hostileAction = CreateHostileActionWithTwoPlayerParties(VillageHostileAction.Raid);

        try
        {
            StartBattleSimulation(client, hostileAction);
            Server.NetworkSentMessages.Clear();
            Server.Call(() =>
            {
                using var shortTimeout = GameThread.Instance.LimitFrameDrain(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200));
                var handler = Server.Resolve<BattleSimulationRunHandler>();
                Assert.Null(RunOnServerPoller(() => handler.Handle_PlayerDisconnected(
                    new MessagePayload<Common.Network.Messages.PlayerDisconnected>(
                        this, new Common.Network.Messages.PlayerDisconnected(client.NetPeer, default)))));
                Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
            }, MapEventDisabledMethods);
            Server.PumpGameThread();

            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationCancelled>());
            Assert.Equal((int)BattleStartMode.Unclaimed,
                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>()).Mode);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleSimulationFinished>());
            Server.Call(() => Assert.False(ServerBattleModeArbiter.IsClaimed(hostileAction.MapEventId)), MapEventDisabledMethods);
        }
        finally
        {
            Server.Call(() => ServerBattleModeArbiter.Release(hostileAction.MapEventId));
        }
    }

    [Fact]
    public void RaidSimulation_WhenSecondPlayerJoins_OpensSimulationForJoiner()
    {
        var client = Clients.First();
        var (raiderHeroId, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (joinerHeroId, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerTwo");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(raiderHeroId, out var raiderHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(joinerHeroId, out var joinerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

            using (new AllowedThread())
            {
                raiderParty.MemberRoster.AddToCounts(raiderHero.CharacterObject, 1);
                joinerParty.MemberRoster.AddToCounts(joinerHero.CharacterObject, 1);
                raiderHero.PartyBelongedTo = raiderParty;
                joinerHero.PartyBelongedTo = joinerParty;
            }

            var raidMapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, VillageHostileAction.Raid);
            Assert.NotNull(raidMapEvent);
            raidMapEvent.MapEventVisual = MockMapEventVisual();
            raidMapEvent.BattleObserver = new ForwardingBattleObserver(Server.ObjectManager);

            var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);
            AddSyntheticMapEventParty(raidMapEvent.DefenderSide, defenderParty.Party);

            Assert.False(raidMapEvent.HasMultiplePlayerParties());
            Assert.True(Server.ObjectManager.TryGetId(raidMapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);

        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestJoinBattle(
            System.Guid.NewGuid().ToString(),
            mapEventId!,
            joinerPartyId,
            BattleSideEnum.Attacker)), MapEventDisabledMethods);

        var open = Server.NetworkSentMessages.GetMessages<NetworkOpenBattleSimulation>().Single();
        Assert.Equal(mapEventId, open.MapEventId);

        var warDeclared = Server.NetworkSentMessages.GetMessages<NetworkDeclareWar>().Single();
        Assert.Equal(GetMobilePartyMapFactionId(Server, joinerMobilePartyId), warDeclared.Faction1Id);
        Assert.Equal(target.OwnerFactionId, warDeclared.Faction2Id);

        AssertWarDeclared(Server, joinerMobilePartyId, target.OwnerFactionId);
        foreach (var syncedClient in Clients)
        {
            AssertWarDeclared(syncedClient, joinerMobilePartyId, target.OwnerFactionId);
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId!, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
            Assert.Same(mapEvent, joinerParty.MapEvent);
            Assert.True(mapEvent.HasMultiplePlayerParties());
            Assert.True(mapEvent.BattleObserver is ForwardingBattleObserver);
            Assert.False(mapEvent.HasWinner);
        }, MapEventDisabledMethods);
    }

    [Theory]
    [InlineData(VillageHostileAction.Raid)]
    [InlineData(VillageHostileAction.ForceVolunteers)]
    [InlineData(VillageHostileAction.ForceSupplies)]
    public void HostileActionJoinerLeave_RemovesOnlyJoinerAndKeepsEvent(VillageHostileAction action)
    {
        var client = Clients.First();
        var hostileAction = CreateHostileActionWithOnePlayerParty(action);
        var (_, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerTwo");
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);

        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestJoinBattle(
            System.Guid.NewGuid().ToString(),
            hostileAction.MapEventId,
            joinerPartyId,
            BattleSideEnum.Attacker)), MapEventDisabledMethods);

        var warDeclared = Server.NetworkSentMessages.GetMessages<NetworkDeclareWar>().Single();
        Assert.Equal(GetMobilePartyMapFactionId(Server, joinerMobilePartyId), warDeclared.Faction1Id);
        Assert.Equal(hostileAction.OwnerFactionId, warDeclared.Faction2Id);

        AssertWarDeclared(Server, joinerMobilePartyId, hostileAction.OwnerFactionId);
        foreach (var syncedClient in Clients)
        {
            AssertWarDeclared(syncedClient, joinerMobilePartyId, hostileAction.OwnerFactionId);
        }

        AssertHostileActionJoinerPresent(Server, hostileAction.MapEventId, joinerPartyId);
        foreach (var joinedClient in Clients)
        {
            AssertHostileActionJoinerPresent(joinedClient, hostileAction.MapEventId, joinerPartyId);
        }

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestLeaveBattle(
            joinerPartyId)), MapEventDisabledMethods);

        var left = Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>().Single();
        Assert.Equal(joinerPartyId, left.PartyId);
        Assert.False(left.LeaveSiege);

        AssertHostileActionJoinerLeft(Server, hostileAction.MapEventId, hostileAction.AttackerPartyId, joinerPartyId);
        foreach (var leftClient in Clients)
        {
            AssertHostileActionJoinerLeft(leftClient, hostileAction.MapEventId, hostileAction.AttackerPartyId, joinerPartyId);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RaidJoinerLeave_ReleasesItsLinkedEncounter(bool finishLocalMenus)
    {
        var client = Clients.First();
        var raid = CreateHostileActionWithOnePlayerParty(VillageHostileAction.Raid);
        var (_, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        TestEnvironment.ConnectRegisteredPlayer(client, "PlayerTwo");
        var joinerPartyId = GetPartyBaseId(joinerMobilePartyId);
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)))
            .ToList();

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestJoinBattle(
            System.Guid.NewGuid().ToString(), raid.MapEventId, joinerPartyId, BattleSideEnum.Defender)), disabledMethods);
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);

        EnableHeadlessEncounterFinish(client);
        var encounter = SetMockPlayerEncounter(client, mapEventId: raid.MapEventId);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var party));
            using (new AllowedThread())
                Campaign.Current.MainParty = party;
            Assert.Equal(BattleSideEnum.Defender, party.Party.Side);
            Assert.Same(party.MapEvent, PlayerEncounter.Battle);
            Campaign.Current.MapStateData.GameMenuId = "encounter";
        }, disabledMethods);

        Server.NetworkSentMessages.Clear();
        client.NetworkSentMessages.Clear();
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(joinerPartyId, out var party));
            client.Resolve<IMessageBroker>().Publish(this, new PlayerLeaveBattleAttempted(party, finishLocalMenus));
        }, disabledMethods);

        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestLeaveBattle>());
        var departure = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPartyLeftBattle>());
        Assert.Equal(joinerPartyId, departure.PartyId);
        Assert.Equal(finishLocalMenus, departure.FinishLocalMenus);
        client.Call(() =>
        {
            Assert.Null(PlayerEncounter.Battle);
            if (!finishLocalMenus)
            {
                Assert.Same(encounter, PlayerEncounter.Current);
                Assert.Equal("encounter", Campaign.Current.MapStateData.GameMenuId);
                client.Resolve<GameInterface.Services.Settlements.Interfaces.ISettlementInterface>().EndSettlementEncounter();
            }
            Assert.Null(PlayerEncounter.Current);
            Assert.Null(Campaign.Current.MapStateData.GameMenuId);
        }, disabledMethods);
        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkMapEventFinalizeAttempted>());

        foreach (var instance in Clients.Append(Server))
        {
            AssertHostileActionJoinerLeft(instance, raid.MapEventId, raid.AttackerPartyId, joinerPartyId);
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(raid.MapEventId, out var mapEvent));
                Assert.False(mapEvent.IsFinalized);
                Assert.Equal(BattleSideEnum.None, mapEvent.WinningSide);
            }, disabledMethods);
        }
    }

    private void AssertHostileActionJoinerPresent(
        EnvironmentInstance instance,
        string mapEventId,
        string joinerPartyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(joinerPartyId, out var joinerParty));

            Assert.Same(mapEvent, joinerParty.MapEvent);
            Assert.True(mapEvent.HasMultiplePlayerParties());
        }, MapEventDisabledMethods);
    }

    private void AssertHostileActionJoinerLeft(
        EnvironmentInstance instance,
        string mapEventId,
        string attackerPartyId,
        string joinerPartyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(attackerPartyId, out var attackerParty));
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(joinerPartyId, out var joinerParty));

            Assert.Same(mapEvent, attackerParty.MapEvent);
            Assert.Null(joinerParty.MapEventSide);
            Assert.True(mapEvent.IsVillageHostileAction());
            Assert.False(mapEvent.HasMultiplePlayerParties());
        }, MapEventDisabledMethods);
    }

    private void AssertRaidPartyMovedToVillageGate(
        EnvironmentInstance instance,
        string mobilePartyId,
        string settlementId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            Assert.Null(mobileParty.CurrentSettlement);
            Assert.DoesNotContain(mobileParty, settlement.Parties);
            Assert.Null(mobileParty.MapEvent);
            Assert.True(mobileParty.Position.Distance(settlement.GatePosition) < 0.001f);
            Assert.True(mobileParty.MoveTargetPoint.Distance(mobileParty.Position) < 0.001f);
            Assert.Equal(MoveModeType.Hold, mobileParty.PartyMoveMode);
        }, MapEventDisabledMethods);
    }

    private void AssertRaidFinalizedOutcome(
        EnvironmentInstance instance,
        string mapEventId,
        string settlementId,
        string villageId,
        Village.VillageStates expectedVillageState,
        float expectedSettlementHitPoints)
    {
        instance.Call(() =>
        {
            Assert.False(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var _));
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(instance.ObjectManager.TryGetObject<Village>(villageId, out var village));

            Assert.Equal(expectedVillageState, village.VillageState);
            Assert.Equal(expectedSettlementHitPoints, settlement.SettlementHitPoints, 3);
        });
    }

    private void AssertVillageStateAndHitPoints(
        EnvironmentInstance instance,
        string settlementId,
        string villageId,
        Village.VillageStates expectedVillageState,
        float expectedSettlementHitPoints)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(instance.ObjectManager.TryGetObject<Village>(villageId, out var village));

            Assert.Equal(expectedVillageState, village.VillageState);
            Assert.Equal(expectedSettlementHitPoints, settlement.SettlementHitPoints, 3);
        });
    }

    private void AssertHostileActionMapEvent(
        EnvironmentInstance instance,
        string mapEventId,
        string componentId,
        Type expectedComponentType,
        string villageId,
        Village.VillageStates expectedVillageState)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(instance.ObjectManager.TryGetObject<MapEventComponent>(componentId, out var component));
            Assert.True(instance.ObjectManager.TryGetObject<Village>(villageId, out var village));

            Assert.Same(component, mapEvent.Component);
            Assert.IsType(expectedComponentType, component);
            Assert.Equal(expectedVillageState, village.VillageState);
        });
    }

    private void AssertRaidProgressOutcome(
        EnvironmentInstance instance,
        string mapEventId,
        string componentId,
        string mobilePartyId,
        string settlementId,
        string villageId,
        string itemId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(instance.ObjectManager.TryGetObject<MapEventComponent>(componentId, out var component));
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(instance.ObjectManager.TryGetObject<Village>(villageId, out var village));
            Assert.True(instance.ObjectManager.TryGetObject<ItemObject>(itemId, out var item));

            var raidComponent = Assert.IsType<RaidEventComponent>(component);
            var role = ModInformation.IsServer ? "server" : "client";
            Assert.Same(component, mapEvent.Component);
            Assert.True(mapEvent.WasEverInLootingPhase);
            Assert.True(raidComponent.RaidDamage > 0);
            Assert.True(settlement.SettlementHitPoints < 1f,
                $"{role} SettlementHitPoints={settlement.SettlementHitPoints}, RaidDamage={raidComponent.RaidDamage}, " +
                $"MapEventSettlement is target={ReferenceEquals(mapEvent.MapEventSettlement, settlement)}");
            Assert.True(village.Hearth < 100f, $"{role} Hearth={village.Hearth}");
            Assert.NotNull(raidComponent._raidProductionRewards);
            Assert.True(GetItemAmount(raidComponent._raidProductionRewards, item) > 0);
            Assert.True(GetItemAmount(mobileParty.Party, item) > 0);
        });
    }

    private void AssertForceSuppliesOutcome(
        EnvironmentInstance instance,
        string mobilePartyId,
        string settlementId,
        string itemId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(instance.ObjectManager.TryGetObject<ItemObject>(itemId, out var item));

            Assert.Equal(40, GetItemAmount(mobileParty.Party, item));
            Assert.Equal(80, mobileParty.LeaderHero.Gold);
            Assert.Equal(0.2f, settlement.SettlementHitPoints, 3);
        });
    }

    private void AssertForceSuppliesGoldAndHitPointsOutcome(
        EnvironmentInstance instance,
        string mobilePartyId,
        string settlementId)
    {
        // Lord gold is coalesced; drain the buffer before reading it on a client.
        TestEnvironment.FlushCoalescer();
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            Assert.Equal(80, mobileParty.LeaderHero.Gold);
            Assert.Equal(0.2f, settlement.SettlementHitPoints, 3);
        });
    }

    private void AssertForceVolunteersOutcome(
        EnvironmentInstance instance,
        string mobilePartyId,
        string settlementId,
        string villageId,
        string troopId)
    {
        // Regular-troop roster changes are coalesced; drain the buffer before reading them on a client.
        TestEnvironment.FlushCoalescer();
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(instance.ObjectManager.TryGetObject<Village>(villageId, out var village));
            Assert.True(instance.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));

            Assert.Equal(3, mobileParty.MemberRoster.GetTroopCount(troop));
            Assert.Equal(0.2f, settlement.SettlementHitPoints, 3);
            Assert.Equal(89f, village.Hearth);
        });
    }

    private static int GetItemAmount(PartyBase party, ItemObject itemObject)
    {
        foreach (var item in party.ItemRoster)
        {
            if (item.EquipmentElement.Item == itemObject)
                return item.Amount;
        }

        return 0;
    }

    private static int GetItemAmount(ItemRoster roster, ItemObject itemObject)
    {
        foreach (var item in roster)
        {
            if (item.EquipmentElement.Item == itemObject)
                return item.Amount;
        }

        return 0;
    }

    private static int GetItemAmount(Dictionary<ItemObject, float> rewards, ItemObject itemObject)
    {
        return rewards.TryGetValue(itemObject, out var amount) ? (int)amount : 0;
    }

    private void RemoveNativeItemObjectFromObjectManagers(string stringId)
    {
        RemoveNativeItemObjectFromObjectManager(Server, stringId);

        foreach (var client in Clients)
        {
            RemoveNativeItemObjectFromObjectManager(client, stringId);
        }
    }

    private static void RemoveNativeItemObjectFromObjectManager(EnvironmentInstance instance, string stringId)
    {
        instance.Call(() =>
        {
            var item = GetNativeItemObject(stringId);
            if (item != null)
                instance.ObjectManager.Remove(item);
        });
    }

    private static ItemObject GetNativeItemObject(string stringId)
    {
        return MBObjectManager.Instance.GetObject<ItemObject>(stringId) ??
               MBObjectManager.Instance.GetObjectTypeList<ItemObject>().FirstOrDefault(item => item.StringId == stringId);
    }

    private void AddServerCooldown(string settlementId)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            Server.Resolve<IVillageHostileActionInterface>().ApplyCooldowns(new[]
            {
                new VillageHostileActionCooldownData(settlementId, CampaignTime.DaysFromNow(10).NumTicks),
            });
        });
    }

    private void AssertCooldownBroadcast(string settlementId)
    {
        var cooldowns = Server.NetworkSentMessages.GetMessages<NetworkVillageHostileActionCooldowns>().Single();
        Assert.Contains(cooldowns.Cooldowns, c => c.SettlementId == settlementId);
    }

    // Turns the shared setting on, then lets the held update through to this client only, so no other machine can turn it off.
    private void ResumeLinkAndAssertRaidAiInterventionOff(EnvironmentInstance client)
    {
        using var raidAiIntervention = new RaidAiInterventionScope(allow: true);
        var router = Server.Resolve<TestNetworkRouter>();
        router.ResumeLink(Server.NetPeer, client.NetPeer);
        router.DrainReady();

        var update = Assert.Single(client.InternalMessages.GetMessages<NetworkRaidAiInterventionConfigChanged>());
        Assert.False(update.Allow);
        client.Call(() => Assert.False(MapEventConfig.AllowRaidAiIntervention));
    }

    private void AssertCooldownSynced(EnvironmentInstance instance, string settlementId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(instance.Resolve<IVillageHostileActionInterface>().TryGetForceActionCooldown(settlement, out var cooldownUntil));
            Assert.False(cooldownUntil.IsPast);
        });
    }

    private static string GetMobilePartyMapFactionId(EnvironmentInstance instance, string mobilePartyId)
    {
        string factionId = null;
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            var mapFaction = mobileParty.MapFaction?.MapFaction;
            Assert.NotNull(mapFaction);
            Assert.True(instance.ObjectManager.TryGetId(mapFaction, out factionId));
        });

        return factionId;
    }

    private void AssertWarDeclared(EnvironmentInstance instance, string mobilePartyId, string defenderFactionId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(TryGetFaction(instance, defenderFactionId, out var defenderFaction));
            var attackerFaction = mobileParty.MapFaction?.MapFaction;
            var defenderMapFaction = defenderFaction.MapFaction;
            Assert.NotNull(attackerFaction);
            Assert.NotNull(defenderMapFaction);
            var shallowStance = Campaign.Current.Models.DiplomacyModel.GetShallowDiplomaticStance(attackerFaction, defenderMapFaction);
            var stanceLink = FactionManager.Instance.GetStanceLinkInternal(attackerFaction, defenderMapFaction);
            Assert.True(
                VillageHostileFactionStanceHelper.HasWarStance(attackerFaction, defenderMapFaction),
                $"Expected {GetFactionDebugName(instance, attackerFaction)} to be at war with {GetFactionDebugName(instance, defenderMapFaction)}. AttackerEliminated={attackerFaction.IsEliminated}, DefenderEliminated={defenderMapFaction.IsEliminated}, Shallow={shallowStance?.ToString() ?? "null"}, LinkWar={stanceLink.IsAtWar}, LinkStance={stanceLink.StanceType}, AttackerWarsContainsDefender={attackerFaction.FactionsAtWarWith?.Contains(defenderMapFaction) == true}, DefenderWarsContainsAttacker={defenderMapFaction.FactionsAtWarWith?.Contains(attackerFaction) == true}");
        });
    }

    private static string GetFactionDebugName(EnvironmentInstance instance, IFaction faction)
    {
        if (instance.ObjectManager.TryGetId(faction, out var factionId))
            return $"{faction.GetType().Name}:{factionId}";

        return faction.GetType().Name;
    }

    private static bool TryGetFaction(EnvironmentInstance instance, string factionId, out IFaction faction)
    {
        if (instance.ObjectManager.TryGetObject<Kingdom>(factionId, out var kingdom))
        {
            faction = kingdom;
            return true;
        }

        if (instance.ObjectManager.TryGetObject<Clan>(factionId, out var clan))
        {
            faction = clan;
            return true;
        }

        faction = null;
        return false;
    }

    private static bool InvokeMapEventUpdatePrefix(MapEvent mapEvent)
    {
        var patchType = AccessTools.TypeByName("GameInterface.Services.MapEvents.Patches.MapEventPatches");
        var prefix = AccessTools.Method(patchType, "PrefixUpdate");
        Assert.NotNull(prefix);

        return (bool)prefix.Invoke(null, new object[] { mapEvent })!;
    }

    private static bool InvokeCanPartyJoinBattlePostfix(MapEvent mapEvent, PartyBase party, bool initialResult)
    {
        var patchType = AccessTools.TypeByName("GameInterface.Services.MapEvents.Patches.InteractionPatches");
        var postfix = AccessTools.Method(patchType, "Postfix_CanPartyJoinBattle");
        Assert.NotNull(postfix);

        var args = new object[] { mapEvent, party, initialResult };
        postfix.Invoke(null, args);
        return (bool)args[2];
    }

    private static bool InvokeStartSettlementEncounterPrefix(MobileParty attackerParty, Settlement settlement)
    {
        var patchType = AccessTools.TypeByName("GameInterface.Services.MapEvents.Patches.EncounterManagerPatches");
        var prefix = AccessTools.Method(patchType, "Prefix");
        Assert.NotNull(prefix);

        return (bool)prefix.Invoke(null, new object[] { attackerParty, settlement })!;
    }

    private static bool InvokeStartPartyEncounterPrefix(PartyBase attackerParty, PartyBase defenderParty)
    {
        var patchType = AccessTools.TypeByName("GameInterface.Services.MapEvents.Patches.EncounterManagerPatches");
        var prefix = AccessTools.Method(patchType, "StartPartyEncounterPrefix");
        Assert.NotNull(prefix);

        return (bool)prefix.Invoke(null, new object[] { attackerParty, defenderParty })!;
    }

    private static bool InvokeRestartPlayerEncounterPrefix(PartyBase attackerParty, PartyBase defenderParty)
    {
        var patchType = AccessTools.TypeByName("GameInterface.Services.MapEvents.Patches.EncounterManagerPatches");
        var prefix = AccessTools.Method(patchType, "RestartPlayerEncounterPrefix");
        Assert.NotNull(prefix);

        return (bool)prefix.Invoke(null, new object[] { attackerParty, defenderParty })!;
    }

    private static void InvokeVillageHealDailyTick(Settlement settlement)
    {
        var behavior = new VillageHealCampaignBehavior();
        var method = AccessTools.Method(typeof(VillageHealCampaignBehavior), "DailyTickSettlement");
        Assert.NotNull(method);

        method.Invoke(behavior, new object[] { settlement });
    }

    private static (bool result, MenuCallbackArgs args) InvokeRaidJoinEncounterConditionPostfix(string methodName)
    {
        var originalMethod = AccessTools.Method(typeof(EncounterGameMenuBehavior), methodName);
        Assert.NotNull(originalMethod);

        var patchType = typeof(JoinEncounterConditionPatch);
        var postfix = AccessTools.Method(patchType, "Postfix");
        Assert.NotNull(postfix);

        var args = new MenuCallbackArgs((MenuContext)null, null)
        {
            IsEnabled = true,
        };
        var invocationArgs = new object[] { originalMethod, args, true };
        postfix.Invoke(null, invocationArgs);
        return ((bool)invocationArgs[2], args);
    }

    private void RegisterPeer(EnvironmentInstance client, string controllerId)
    {
        EnsurePeerEndpoint(client);
        client.Resolve<IControllerIdProvider>().SetControllerId(controllerId);
        Server.SimulateMessage(this, new PlayerConnected(client.NetPeer));
        Server.SimulateMessage(client.NetPeer, new NetworkClientValidate(controllerId));
    }

    private static void EnsurePeerEndpoint(EnvironmentInstance client)
    {
        var endPoint = (IPEndPoint)client.NetPeer;
        if (endPoint.Address != null)
            return;

        endPoint.Address = IPAddress.Loopback;
        endPoint.Port = 1 + (Interlocked.Increment(ref peerPortCounter) % 60000);
    }

    private void AttachRaidQuest(EnvironmentInstance instance, string giverId, string ownerHeroId,
        string ownerPartyId, string ownerController, string enemyKingdomId)
    {
        // Synthetic givers have no encyclopedia entry; acceptance and journal creation still run.
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(giverId, out var giver));
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var owner));
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(ownerPartyId, out var ownerParty));
            Assert.True(instance.ObjectManager.TryGetObject<Kingdom>(enemyKingdomId, out var enemyKingdom));
            Assert.True(instance.Resolve<IIssueOwnershipRegistry>().TrySetOwner(giverId, "raid_map_event", ownerController));

            using (new AllowedThread())
            {
                owner.PartyBelongedTo = ownerParty;
                var issue = (Issue)RuntimeHelpers.GetUninitializedObject(typeof(Issue));
                issue.IssueOwner = giver;
                issue.StringId = "raid_map_event";
                issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
                Campaign.Current.IssueManager._issues.Add(giver, issue);
                giver.OnIssueCreatedForHero(issue);
                var quest = new Quest(
                    "raid_map_event_quest", giver, CampaignTime.DaysFromNow(60), enemyKingdom);
                issue.IssueQuest = quest;
                if (instance != Server)
                {
                    quest.QuestAcceptedByPlayerConsequences();
                }
                Assert.True(quest.IsOngoing);
            }
            if (instance == Server)
            {
                var strategy = new RaidAnEnemyTerritoryQuestSolutionAcceptStrategy();
                strategy.Apply(giver.Issue, strategy.Capture(giver.Issue));
                var quest = (Quest)giver.Issue.IssueQuest;
                Assert.Same(quest._raidedVillagesTrackLog, Assert.Single(quest.JournalEntries));
                Assert.Equal(0, quest._raidedVillagesTrackLog.CurrentProgress);
            }
        }, MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.GetCharacterProperties)))
            .Append(AccessTools.Method(typeof(Quest), nameof(Quest.SetDialogs))));
    }

    private static void AssertRaidQuestProgress(EnvironmentInstance instance, string giverId, string settlementId, int count)
    {
        Assert.True(instance.ObjectManager.TryGetObject<Hero>(giverId, out var giver));
        Assert.NotNull(giver.Issue);
        var quest = Assert.IsType<Quest>(giver.Issue.IssueQuest);
        Assert.True(quest.IsOngoing);
        Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
        Assert.Equal(count == 1 ? new[] { settlement } : Array.Empty<Settlement>(), quest._raidedVillages);
        var journal = Assert.Single(quest.JournalEntries);
        Assert.Equal(count, journal.CurrentProgress);
        Assert.Same(journal, quest._raidedVillagesTrackLog);
    }

    private VillageTarget CreateVillageTarget()
    {
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var villageId = TestEnvironment.CreateRegisteredObject<Village>();
        var boundSettlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var boundTownId = TestEnvironment.CreateRegisteredObject<Town>();
        var boundOwnerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var boundOwnerKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var boundOwnerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        string? settlementPartyId = null;
        uint settlementPartyHandle = 0;
        string? ownerFactionId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<Village>(villageId, out var village));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(boundSettlementId, out var boundSettlement));
            Assert.True(Server.ObjectManager.TryGetObject<Town>(boundTownId, out var boundTown));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(boundOwnerClanId, out var boundOwnerClan));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(boundOwnerKingdomId, out var boundOwnerKingdom));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(boundOwnerHeroId, out var boundOwnerHero));

            using (new AllowedThread())
            {
                boundSettlement.SetSettlementComponent(boundTown);
                boundOwnerHero.Clan = boundOwnerClan;
                boundOwnerClan.Kingdom = boundOwnerKingdom;
                boundOwnerClan.SetLeader(boundOwnerHero);
                boundOwnerKingdom.RulingClan = boundOwnerClan;
                boundTown.OwnerClan = boundOwnerClan;
                boundTown.IsOwnerUnassigned = false;
                settlement.Village = village;
                settlement.SetSettlementComponent(village);
                settlement.Party = new PartyBase(settlement);
                village.Bound = boundSettlement;
                village.VillageState = Village.VillageStates.Normal;
                village.Hearth = 100f;
            }

            Assert.True(Server.ObjectManager.AddNewObject(settlement.Party, out settlementPartyId));
            Assert.True(Server.ObjectManager.TryGetHandle(settlement.Party, out settlementPartyHandle));
            var ownerFaction = settlement.MapFaction?.MapFaction;
            Assert.NotNull(ownerFaction);
            Assert.True(Server.ObjectManager.TryGetId(ownerFaction, out ownerFactionId));
        });

        Assert.NotNull(settlementPartyId);
        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
                Assert.True(client.ObjectManager.TryGetObject<Clan>(boundOwnerClanId, out var boundOwnerClan));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(boundOwnerHeroId, out var boundOwnerHero));
                Assert.True(client.ObjectManager.TryGetObject<Village>(villageId, out var village));
                Assert.True(client.ObjectManager.TryGetObject<Settlement>(boundSettlementId, out var boundSettlement));
                Assert.True(client.ObjectManager.TryGetObject<Town>(boundTownId, out var boundTown));
                Assert.True(client.ObjectManager.TryGetObject<Kingdom>(boundOwnerKingdomId, out var boundOwnerKingdom));

                using (new AllowedThread())
                {
                    boundOwnerHero.Clan = boundOwnerClan;
                    boundOwnerClan.SetLeader(boundOwnerHero);
                    boundSettlement.SetSettlementComponent(boundTown);
                    boundOwnerClan.Kingdom = boundOwnerKingdom;
                    boundOwnerKingdom.RulingClan = boundOwnerClan;
                    boundTown.OwnerClan = boundOwnerClan;
                    boundTown.IsOwnerUnassigned = false;
                    settlement.Village = village;
                    settlement.SetSettlementComponent(village);
                    village.Bound = boundSettlement;
                    village.VillageState = Village.VillageStates.Normal;
                    village.Hearth = 100f;
                }

                if (!client.ObjectManager.TryGetObject<PartyBase>(settlementPartyId!, out var settlementParty))
                {
                    using (new AllowedThread())
                    {
                        settlementParty = new PartyBase(settlement);
                        settlement.Party = settlementParty;
                    }

                    Assert.True(client.ObjectManager.AddExisting(
                        settlementPartyId!, settlementParty, settlementPartyHandle));
                    return;
                }

                using (new AllowedThread())
                {
                    settlement.Party = settlementParty;
                }
            });
        }

        return new VillageTarget(settlementId, villageId, settlementPartyId!, ownerFactionId!);
    }

    private void RequestConversation(EnvironmentInstance client, string attackerPartyId, string defenderPartyId)
    {
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestConversation(
            defenderPartyId,
            attackerPartyId,
            forcePlayerOutFromSettlement: false,
            ConversationRestartSource.PlayerEncounter,
            false)));
    }

    private void RequestHostileAction(
        EnvironmentInstance client,
        VillageHostileAction action,
        string mobilePartyId,
        string settlementId)
    {
        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(BeHostileAction), nameof(BeHostileAction.ApplyEncounterHostileAction)))
            .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)))
            .ToList();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestVillageHostileAction(
            action,
            mobilePartyId,
            settlementId,
            client.Resolve<IControllerIdProvider>().ControllerId)), disabledMethods);
    }

    private static void SetMapEventCreationTimeout(EnvironmentInstance instance, TimeSpan timeout)
    {
        instance.Call(() =>
        {
            var config = new Mock<INetworkConfig>();
            config.SetupGet(x => x.ObjectCreationTimeout).Returns(timeout);

            var coordinator = instance.Resolve<MapEventCreationCoordinator>();
            var configurationField = AccessTools.Field(typeof(MapEventCreationCoordinator), "configuration");
            Assert.NotNull(configurationField);
            configurationField.SetValue(coordinator, config.Object);
        });
    }

    private void AssertCanStartHostileAction(string mobilePartyId, string settlementId, VillageHostileAction action)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            Assert.True(Server.Resolve<IVillageHostileActionInterface>().CanStartHostileAction(
                mobileParty,
                settlement,
                action,
                out var reason));
            Assert.Equal(VillageHostileActionDeniedReason.Invalid, reason);
        });
    }

    private void ApproveMapEventStart(string mobilePartyId, string settlementId, VillageHostileAction action)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            Server.Resolve<IVillageHostileActionInterface>().ApproveMapEventStart(mobileParty.Party, settlement, action);
        });
    }

    private (bool Approved, VillageHostileActionDeniedReason Reason) ConsumeApprovedMapEventStart(
        string mobilePartyId,
        string settlementPartyId,
        BattleCreationFlags flags)
    {
        var approved = false;
        var reason = VillageHostileActionDeniedReason.Invalid;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(settlementPartyId, out var settlementParty));

            approved = Server.Resolve<IVillageHostileActionInterface>().TryConsumeApprovedMapEventStart(
                mobileParty.Party,
                settlementParty,
                flags,
                out reason);
        });

        return (approved, reason);
    }

    private string GetPartyBaseId(string mobilePartyId)
    {
        string? partyBaseId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.True(Server.ObjectManager.TryGetId(party.Party, out partyBaseId));
        });

        Assert.NotNull(partyBaseId);
        return partyBaseId!;
    }

    private string RegisterMobilePartyItemRoster(string mobilePartyId)
    {
        string? itemRosterId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.NotNull(mobileParty.Party?.ItemRoster);

            itemRosterId = Server.ObjectManager.TryGetId(mobileParty.Party.ItemRoster, out var existingItemRosterId)
                ? existingItemRosterId
                : $"{nameof(ItemRoster)}_{mobileParty.StringId}";
        });

        Assert.NotNull(itemRosterId);
        RegisterMobilePartyItemRoster(Server, mobilePartyId, itemRosterId!);
        foreach (var client in Clients)
        {
            RegisterMobilePartyItemRoster(client, mobilePartyId, itemRosterId!);
        }

        return itemRosterId!;
    }

    private static void RegisterMobilePartyItemRoster(
        EnvironmentInstance instance,
        string mobilePartyId,
        string itemRosterId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var mobileParty));
            Assert.NotNull(mobileParty.Party?.ItemRoster);

            var itemRoster = mobileParty.Party.ItemRoster;
            if (instance.ObjectManager.TryGetId(itemRoster, out var existingItemRosterId))
            {
                if (existingItemRosterId == itemRosterId)
                    return;

                Assert.True(instance.ObjectManager.Remove(itemRoster));
            }

            if (instance.ObjectManager.Contains(itemRosterId))
            {
                Assert.True(instance.ObjectManager.TryGetObject<ItemRoster>(itemRosterId, out var registeredItemRoster));
                if (ReferenceEquals(registeredItemRoster, itemRoster))
                    return;

                Assert.True(instance.ObjectManager.Remove(registeredItemRoster));
            }

            Assert.True(instance.ObjectManager.AddExisting(itemRosterId, itemRoster));
        });
    }

    private MapEvent CreateHostileActionMapEvent(PartyBase attacker, PartyBase defender, VillageHostileAction action)
    {
        var mapEvent = GameObjectCreator.CreateInitializedObject<MapEvent>();
        mapEvent.MapEventVisual = MockMapEventVisual();

        MapEventComponent component;
        switch (action)
        {
            case VillageHostileAction.Raid:
                component = new RaidEventComponent(mapEvent);
                break;
            case VillageHostileAction.ForceVolunteers:
                component = new ForceVolunteersEventComponent(mapEvent);
                break;
            case VillageHostileAction.ForceSupplies:
                component = new ForceSuppliesEventComponent(mapEvent);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }

        mapEvent.Initialize(attacker, defender, component);
        mapEvent.SetMapEventSettlement(defender.Settlement);
        mapEvent.Position = defender.Position;
        mapEvent.State = MapEventState.Wait;

        SetVillageStateForHostileAction(defender.Settlement, action);
        mapEvent.MapEventVisual = null;
        Campaign.Current.MapEventManager.OnMapEventCreated(mapEvent);
        return mapEvent;
    }

    private static void SetVillageStateForHostileAction(Settlement settlement, VillageHostileAction action)
    {
        switch (action)
        {
            case VillageHostileAction.Raid:
                settlement.Village.VillageState = Village.VillageStates.BeingRaided;
                break;
            case VillageHostileAction.ForceVolunteers:
                settlement.Village.VillageState = Village.VillageStates.ForcedForVolunteers;
                break;
            case VillageHostileAction.ForceSupplies:
                settlement.Village.VillageState = Village.VillageStates.ForcedForSupplies;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    private static void AddSyntheticMapEventParty(MapEventSide side, PartyBase party)
    {
        party._mapEventSide = side;
        var mapEventParty = new MapEventParty(party);
        side._battleParties.Add(mapEventParty);
        MessageBroker.Instance.Publish(side, new MapEventPartyBattlePartyAdded(side, mapEventParty));
    }

    private RaidMapEventContext CreateHostileActionWithOnePlayerParty(VillageHostileAction action)
    {
        var (raiderHeroId, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var target = CreateVillageTarget();
        var raiderPartyId = GetPartyBaseId(raiderMobilePartyId);
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(raiderHeroId, out var raiderHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));

            using (new AllowedThread())
            {
                raiderParty.MemberRoster.AddToCounts(raiderHero.CharacterObject, 1);
                raiderHero.PartyBelongedTo = raiderParty;
            }

            var mapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, action);
            Assert.NotNull(mapEvent);
            mapEvent.MapEventVisual = MockMapEventVisual();

            var defenderParty = GameObjectCreator.CreateInitializedObject<MobileParty>();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, 1);
            AddSyntheticMapEventParty(mapEvent.DefenderSide, defenderParty.Party);

            Assert.True(mapEvent.IsVillageHostileAction());
            Assert.False(mapEvent.HasMultiplePlayerParties());
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        return new RaidMapEventContext(
            mapEventId!,
            raiderMobilePartyId,
            raiderPartyId,
            target.SettlementId,
            target.OwnerFactionId);
    }

    private RaidMapEventContext CreateNavalRaid()
    {
        var raid = CreateHostileActionWithOnePlayerParty(VillageHostileAction.Raid);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), "PlayerOne");
        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(raid.MapEventId);
            foreach (var party in mapEvent.InvolvedParties.Where(party => party.IsMobile))
                party.MobileParty._isCurrentlyAtSea = true;
            Assert.True(MapEventHelper.IsNavalRaid(mapEvent));
        });
        return raid;
    }

    /// <summary>PlayerOne clicks "Attack" in a raid or another hostile action.</summary>
    private void RequestRaidMission(RaidMapEventContext raid)
    {
        var client = Clients.First();
        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
            Guid.NewGuid().ToString(), (int)BattleStartMode.Mission, raid.MapEventId, raid.AttackerMobilePartyId)), MapEventDisabledMethods);
    }

    private void AssertRaidBelongsToTheMission(RaidMapEventContext raid)
    {
        Assert.True(ServerBattleModeArbiter.IsMissionClaimed(raid.MapEventId));
        var mode = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleModeSet>());
        Assert.Equal(raid.MapEventId, mode.MapEventId);
        Assert.Equal((int)BattleStartMode.Mission, mode.Mode);
    }

    private string WoundPlayer(string controllerId)
    {
        string? partyId = null;
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(controllerId, out var player));
            var hero = Server.GetRegisteredObject<Hero>(player.HeroId);
            hero.HitPoints = 1;
            Assert.True(hero.IsWounded);
            Assert.True(Server.ObjectManager.TryGetId(Server.GetRegisteredObject<MobileParty>(player.MobilePartyId).Party, out partyId));
        }, MapEventDisabledMethods);
        return partyId!;
    }

    // Puts a start handler with the given doubles in place of the server's own.
    private BattleMissionStartHandler ReplaceMissionStartHandler(IPlayerManager playerManager, INetwork network)
    {
        Server.Resolve<BattleMissionStartHandler>().Dispose();
        return new BattleMissionStartHandler(Server.Resolve<IMessageBroker>(), Server.ObjectManager, playerManager, network,
            new BattleMissionClaim(network), Server.Resolve<IBattleJoinReservations>(),
            Server.Resolve<IMapEventLogger>(), Server.Resolve<IBattleMissionStartBuilder>(),
            Server.Resolve<IBattleTroopReserveBuilder>(), Server.Resolve<IBattleHostRetentionPolicy>(), Server.Resolve<ISiegeKeepRoster>());
    }

    // The server's network, except that a send throws when fails returns true for its message.
    private INetwork CreateFailingNetwork(Func<IMessage, bool> fails)
    {
        var serverNetwork = Server.Resolve<INetwork>();
        var network = new Mock<INetwork>();
        network.Setup(n => n.Send(It.IsAny<LiteNetLib.NetPeer>(), It.IsAny<IMessage>()))
            .Callback((LiteNetLib.NetPeer peer, IMessage message) =>
            {
                if (fails(message))
                    throw new InvalidOperationException("send failed");
                serverNetwork.Send(peer, message);
            });
        network.Setup(n => n.SendAll(It.IsAny<IMessage>())).Callback((IMessage message) => serverNetwork.SendAll(message));
        return network.Object;
    }

    private RaidMapEventContext CreateHostileActionWithTwoPlayerParties(VillageHostileAction action)
    {
        var (raiderHeroId, raiderMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (joinerHeroId, joinerMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        var clients = Clients.ToArray();
        TestEnvironment.ConnectRegisteredPlayer(clients[0], "PlayerOne");
        TestEnvironment.ConnectRegisteredPlayer(clients[1], "PlayerTwo");
        var target = CreateVillageTarget();
        var raiderPartyId = GetPartyBaseId(raiderMobilePartyId);
        string? mapEventId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(raiderHeroId, out var raiderHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(joinerHeroId, out var joinerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(raiderMobilePartyId, out var raiderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerMobilePartyId, out var joinerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(target.SettlementId, out var settlement));

            using (new AllowedThread())
            {
                raiderParty.MemberRoster.AddToCounts(raiderHero.CharacterObject, 1);
                joinerParty.MemberRoster.AddToCounts(joinerHero.CharacterObject, 1);
                raiderHero.PartyBelongedTo = raiderParty;
                joinerHero.PartyBelongedTo = joinerParty;
            }

            var mapEvent = CreateHostileActionMapEvent(raiderParty.Party, settlement.Party, action);
            Assert.NotNull(mapEvent);
            mapEvent.MapEventVisual = MockMapEventVisual();
            AddSyntheticMapEventParty(mapEvent.AttackerSide, joinerParty.Party);

            Assert.True(mapEvent.HasMultiplePlayerParties());
            Assert.True(Server.ObjectManager.TryGetId(mapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        Assert.NotNull(mapEventId);
        return new RaidMapEventContext(
            mapEventId!,
            raiderMobilePartyId,
            raiderPartyId,
            target.SettlementId,
            target.OwnerFactionId);
    }

    private void StartBattleSimulation(EnvironmentInstance client, RaidMapEventContext hostileAction)
    {
        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
                Guid.NewGuid().ToString(),
                (int)BattleStartMode.Simulation,
                hostileAction.MapEventId,
                hostileAction.AttackerMobilePartyId)),
            MapEventDisabledMethods);
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()).Accepted);
    }

    /// <summary>
    /// Runs a receive on its own thread inside the current instance scope, as the network poller does, and returns
    /// what it threw. The calling test thread is the marked game thread and waits here, so nothing pumps meanwhile.
    /// </summary>
    private static Exception? RunOnServerPoller(Action receive)
    {
        Exception? failure = null;
        var poller = new Thread(() =>
        {
            try
            {
                receive();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }) { IsBackground = true };
        poller.Start();
        Assert.True(poller.Join(TimeSpan.FromSeconds(10)), "the poller did not return");
        return failure;
    }

    private static Thread StartOnServerPoller(Action receive, Action<Exception> onFailure)
    {
        var poller = new Thread(() =>
        {
            try
            {
                receive();
            }
            catch (Exception exception)
            {
                onFailure(exception);
            }
        }) { IsBackground = true };
        poller.Start();
        return poller;
    }

    private static BattleCreationFlags RaidFlags() => HostileActionFlags(VillageHostileAction.Raid);

    private static BattleCreationFlags HostileActionFlags(VillageHostileAction action) => new BattleCreationFlags(
        forceRaid: action == VillageHostileAction.Raid,
        forceSallyOut: false,
        forceVolunteers: action == VillageHostileAction.ForceVolunteers,
        forceSupplies: action == VillageHostileAction.ForceSupplies,
        isSallyOutAmbush: false,
        forceBlockadeAttack: false,
        forceBlockadeSallyOutAttack: false,
        forceHideoutSendTroops: false);

    /// <summary>
    /// Sets <see cref="MapEventConfig.AllowRaidAiIntervention"/>, which every machine in the test shares, and puts the old
    /// value back on dispose.
    /// </summary>
    private sealed class RaidAiInterventionScope : IDisposable
    {
        private readonly bool previous = MapEventConfig.AllowRaidAiIntervention;

        public RaidAiInterventionScope(bool allow) => MapEventConfig.AllowRaidAiIntervention = allow;

        public void Dispose() => MapEventConfig.AllowRaidAiIntervention = previous;
    }

    private readonly record struct VillageTarget(string SettlementId, string VillageId, string SettlementPartyId, string OwnerFactionId);
    private readonly record struct RaidMapEventContext(
        string MapEventId,
        string AttackerMobilePartyId,
        string AttackerPartyId,
        string SettlementId,
        string OwnerFactionId);
}
