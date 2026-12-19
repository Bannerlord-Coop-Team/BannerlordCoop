using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Bandits.Messages;
using GameInterface.Services.Bandits.Patches;
using GameInterface.Services.Barters;
using GameInterface.Services.Barters.Messages;
using GameInterface.Services.Barters.Patches;
using GameInterface.Services.Entity;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Barters;

public class BarterClientCompletionTests : MapEventTestBase
{
    private static bool barterCloseObserved;
    private static bool barterClosedObserved;
    private static bool finishObserved;
    private static bool finishForcedPlayerOut;
    private static MobileParty? conversationPartyOverride;

    public BarterClientCompletionTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void PeaceBarter_AcceptedResult_ClosesUiBeforePresentationFailure()
    {
        const string contextId = "stale-settlement";
        const string requestId = "peace-client-completion";
        var client = Clients.First();
        var (playerHeroId, playerPartyId, targetHeroId, targetPartyId) = CreateBarterParties(client);

        client.Call(() =>
        {
            var barter = CreateBarter(client, playerHeroId, playerPartyId, targetHeroId, targetPartyId);
            SetStaticField(typeof(PeaceBarterPatch), "pendingBarter", barter);
            SetStaticField(typeof(PeaceBarterPatch), "pendingUiActive", true);
            SetStaticField(typeof(PeaceBarterPatch), "pendingRequestId", requestId);
            SetStaticField(typeof(PeaceBarterPatch), "pendingContext", PeaceConversationContext.Settlement);
            SetStaticField(typeof(PeaceBarterPatch), "pendingContextId", contextId);

            AssertResultClosesUi(
                () => PeaceBarterPatch.CompleteRequest(
                    new NetworkPeaceBarterResult(
                        contextId,
                        accepted: true,
                        playerGold: 500,
                        requestId: requestId),
                    new ThrowingBarterClientPresentation()),
                expectedAccepted: true);
        });
    }

    [Fact]
    public void PeaceBarter_RejectedResult_ClosesUi()
    {
        const string contextId = "stale-party";
        const string requestId = "peace-client-rejection";
        var client = Clients.First();
        var (playerHeroId, playerPartyId, targetHeroId, targetPartyId) = CreateBarterParties(client);
        SetMockPlayerEncounter(client, targetPartyId);

        client.Call(() =>
        {
            var barter = CreateBarter(client, playerHeroId, playerPartyId, targetHeroId, targetPartyId);
            SetStaticField(typeof(PeaceBarterPatch), "pendingBarter", barter);
            SetStaticField(typeof(PeaceBarterPatch), "pendingUiActive", true);
            SetStaticField(typeof(PeaceBarterPatch), "pendingRequestId", requestId);
            SetStaticField(typeof(PeaceBarterPatch), "pendingContext", PeaceConversationContext.MapParty);
            SetStaticField(typeof(PeaceBarterPatch), "pendingContextId", contextId);

            AssertResultClosesUi(
                () => PeaceBarterPatch.CompleteRequest(
                    new NetworkPeaceBarterResult(
                        contextId,
                        accepted: false,
                        playerGold: 500,
                        reason: NetworkPeaceBarterResult.InactiveEncounterReason,
                        requestId: requestId),
                    new ThrowingBarterClientPresentation()),
                expectedAccepted: false,
                conversationParty: barter.OtherParty.MobileParty,
                expectLeaveEncounter: true);
        });
    }

    [Fact]
    public void PeaceBarter_RejectedResult_DoesNotLeaveMapEvent()
    {
        const string contextId = "party-in-map-event";
        const string requestId = "peace-client-map-event-rejection";
        var client = Clients.First();
        var (playerHeroId, playerPartyId, targetHeroId, targetPartyId) = CreateBarterParties(client);
        var mapEventId = TestEnvironment.CreateRegisteredObject<MapEvent>();
        SetMockPlayerEncounter(client, targetPartyId, mapEventId);

        client.Call(() =>
        {
            var barter = CreateBarter(client, playerHeroId, playerPartyId, targetHeroId, targetPartyId);
            SetStaticField(typeof(PeaceBarterPatch), "pendingBarter", barter);
            SetStaticField(typeof(PeaceBarterPatch), "pendingUiActive", true);
            SetStaticField(typeof(PeaceBarterPatch), "pendingRequestId", requestId);
            SetStaticField(typeof(PeaceBarterPatch), "pendingContext", PeaceConversationContext.MapParty);
            SetStaticField(typeof(PeaceBarterPatch), "pendingContextId", contextId);

            AssertResultClosesUi(
                () => PeaceBarterPatch.CompleteRequest(
                    new NetworkPeaceBarterResult(
                        contextId,
                        accepted: false,
                        playerGold: 500,
                        reason: NetworkPeaceBarterResult.InactiveEncounterReason,
                        requestId: requestId),
                    new ThrowingBarterClientPresentation()),
                expectedAccepted: false,
                conversationParty: barter.OtherParty.MobileParty,
                expectLeaveEncounter: false);
        });
    }

    [Fact]
    public void PeaceBarter_RejectedResult_DoesNotLeavePendingMainPartyMapEvent()
    {
        const string contextId = "party-in-pending-map-event";
        const string requestId = "peace-client-pending-map-event-rejection";
        var client = Clients.First();
        var (playerHeroId, playerPartyId, targetHeroId, targetPartyId) = CreateBarterParties(client);
        var mapEvent = CreateServerMapEvent();
        SetMockPlayerEncounter(client, targetPartyId);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(mapEvent.MapEventId, out var activeMapEvent));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            var previousMainParty = Campaign.Current.MainParty;
            var previousMapEventSide = playerParty.Party._mapEventSide;
            Campaign.Current.MainParty = playerParty;
            playerParty.Party._mapEventSide = activeMapEvent.AttackerSide;

            try
            {
                Assert.Null(PlayerEncounter.Current._mapEvent);
                Assert.Same(activeMapEvent, MobileParty.MainParty.MapEvent);
                var barter = CreateBarter(client, playerHeroId, playerPartyId, targetHeroId, targetPartyId);
                SetStaticField(typeof(PeaceBarterPatch), "pendingBarter", barter);
                SetStaticField(typeof(PeaceBarterPatch), "pendingUiActive", true);
                SetStaticField(typeof(PeaceBarterPatch), "pendingRequestId", requestId);
                SetStaticField(typeof(PeaceBarterPatch), "pendingContext", PeaceConversationContext.MapParty);
                SetStaticField(typeof(PeaceBarterPatch), "pendingContextId", contextId);

                AssertResultClosesUi(
                    () => PeaceBarterPatch.CompleteRequest(
                        new NetworkPeaceBarterResult(
                            contextId,
                            accepted: false,
                            playerGold: 500,
                            reason: NetworkPeaceBarterResult.InactiveEncounterReason,
                            requestId: requestId),
                        new ThrowingBarterClientPresentation()),
                    expectedAccepted: false,
                    conversationParty: barter.OtherParty.MobileParty,
                    expectLeaveEncounter: false);
            }
            finally
            {
                playerParty.Party._mapEventSide = previousMapEventSide;
                Campaign.Current.MainParty = previousMainParty;
            }
        });
    }

    [Fact]
    public void BanditBarter_AcceptedResult_ClosesUiBeforePresentationFailure()
    {
        const string banditPartyId = "stale-bandit-party";
        const string requestId = "bandit-client-completion";
        var client = Clients.First();
        var (playerHeroId, playerPartyId, targetHeroId, targetPartyId) = CreateBarterParties(client);

        client.Call(() =>
        {
            var barter = CreateBarter(client, playerHeroId, playerPartyId, targetHeroId, targetPartyId);
            SetStaticField(typeof(BanditBarterPatch), "pendingBarter", barter);
            SetStaticField(typeof(BanditBarterPatch), "pendingBanditPartyId", banditPartyId);
            SetStaticField(typeof(BanditBarterPatch), "pendingRequestId", requestId);
            SetStaticField(typeof(BanditBarterPatch), "pendingUiActive", true);

            AssertResultClosesUi(
                () => BanditBarterPatch.CompleteRequest(
                    new NetworkBanditBarterResult(
                        banditPartyId,
                        accepted: true,
                        playerGold: 500,
                        requestId: requestId),
                    new ThrowingBarterClientPresentation()),
                expectedAccepted: true);
        });
    }

    [Fact]
    public void BanditBarter_AcceptedResult_InsideSettlement_FinishesWithoutLeavingSettlement()
    {
        const string banditPartyId = "settlement-bandit-party";
        const string requestId = "bandit-settlement-completion";
        var client = Clients.First();
        var (playerHeroId, playerPartyId, targetHeroId, targetPartyId) = CreateBarterParties(client);
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        SetMockPlayerEncounter(client, targetPartyId);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(targetPartyId, out var targetParty));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            var previousMainParty = Campaign.Current.MainParty;
            var previousSettlement = playerParty._currentSettlement;
            Campaign.Current.MainParty = playerParty;
            playerParty.IsActive = true;
            playerParty._currentSettlement = settlement;

            var harmony = new Harmony($"e2e.barter-client-settlement.{Guid.NewGuid():N}");
            harmony.Patch(
                AccessTools.Method(typeof(PlayerEncounter), nameof(PlayerEncounter.Finish)),
                prefix: new HarmonyMethod(
                    typeof(BarterClientCompletionTests),
                    nameof(CaptureFinishWithoutRunningOriginal)));
            try
            {
                finishObserved = false;
                finishForcedPlayerOut = true;
                var barter = CreateBarter(client, playerHeroId, playerPartyId, targetHeroId, targetPartyId);
                SetStaticField(typeof(BanditBarterPatch), "pendingBarter", barter);
                SetStaticField(typeof(BanditBarterPatch), "pendingBanditPartyId", banditPartyId);
                SetStaticField(typeof(BanditBarterPatch), "pendingRequestId", requestId);
                SetStaticField(typeof(BanditBarterPatch), "pendingUiActive", true);

                AssertResultClosesUi(
                    () => BanditBarterPatch.CompleteRequest(
                        new NetworkBanditBarterResult(
                            banditPartyId,
                            accepted: true,
                            playerGold: 500,
                            requestId: requestId),
                        new ThrowingBarterClientPresentation()),
                    expectedAccepted: true,
                    conversationParty: targetParty,
                    expectLeaveEncounter: true);

                Assert.True(finishObserved);
                Assert.False(finishForcedPlayerOut);
            }
            finally
            {
                harmony.UnpatchAll(harmony.Id);
                playerParty._currentSettlement = previousSettlement;
                Campaign.Current.MainParty = previousMainParty;
            }
        });
    }

    private (string playerHeroId, string playerPartyId, string targetHeroId, string targetPartyId)
        CreateBarterParties(EnvironmentInstance client)
    {
        const string controllerId = "PlayerOne";
        var playerPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var targetPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string? playerHeroId = null;
        string? targetHeroId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetPartyId, out var targetParty));
            Assert.True(Server.ObjectManager.TryGetId(playerParty.LeaderHero, out playerHeroId));
            Assert.True(Server.ObjectManager.TryGetId(targetParty.LeaderHero, out targetHeroId));
        });

        Assert.NotNull(playerHeroId);
        Assert.NotNull(targetHeroId);
        client.Resolve<IControllerIdProvider>().SetControllerId(controllerId);
        RegisterAsPlayerParty(controllerId, playerHeroId!, playerPartyId);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId!, out var playerHero));
            Game.Current.PlayerTroop = playerHero.CharacterObject;
            Assert.Same(playerHero, Hero.MainHero);
        });

        return (playerHeroId!, playerPartyId, targetHeroId!, targetPartyId);
    }

    private static BarterData CreateBarter(
        EnvironmentInstance client,
        string playerHeroId,
        string playerPartyId,
        string targetHeroId,
        string targetPartyId)
    {
        Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
        Assert.True(client.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
        Assert.True(client.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
        Assert.True(client.ObjectManager.TryGetObject<MobileParty>(targetPartyId, out var targetParty));
        return new BarterData(playerHero, targetHero, playerParty.Party, targetParty.Party, null);
    }

    private static void AssertResultClosesUi(
        Action completeRequest,
        bool expectedAccepted,
        MobileParty? conversationParty = null,
        bool expectLeaveEncounter = false)
    {
        var harmony = new Harmony($"e2e.barter-client-completion.{Guid.NewGuid():N}");
        barterCloseObserved = false;
        barterClosedObserved = false;
        if (conversationParty != null)
            PlayerEncounter.LeaveEncounter = false;
        BarterManager.Instance.LastBarterIsAccepted = false;
        BarterManager.Instance.Closed += CaptureBarterClosed;
        conversationPartyOverride = conversationParty;
        harmony.Patch(
            AccessTools.Method(typeof(BarterManager), nameof(BarterManager.Close)),
            prefix: new HarmonyMethod(
                typeof(BarterClientCompletionTests),
                nameof(CaptureBarterClose)));
        if (conversationParty != null)
        {
            harmony.Patch(
                AccessTools.PropertyGetter(typeof(MobileParty), nameof(MobileParty.ConversationParty)),
                prefix: new HarmonyMethod(
                    typeof(BarterClientCompletionTests),
                    nameof(GetConversationParty)));
        }

        try
        {
            completeRequest();
            Assert.True(barterCloseObserved);
            Assert.True(barterClosedObserved);
            Assert.Equal(expectedAccepted, BarterManager.Instance.LastBarterIsAccepted);
            if (conversationParty != null)
                Assert.Equal(expectLeaveEncounter, PlayerEncounter.LeaveEncounter);
        }
        finally
        {
            PeaceBarterPatch.ClearPendingRequest();
            BanditBarterPatch.ClearPendingRequest();
            BarterManager.Instance.LastBarterIsAccepted = false;
            BarterManager.Instance.Closed -= CaptureBarterClosed;
            conversationPartyOverride = null;
            if (conversationParty != null)
            {
                PlayerEncounter.LeaveEncounter = false;
                Campaign.Current.PlayerEncounter = null;
            }
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static void CaptureBarterClose() => barterCloseObserved = true;

    private static void CaptureBarterClosed() => barterClosedObserved = true;

    private static bool GetConversationParty(ref MobileParty __result)
    {
        __result = conversationPartyOverride!;
        return false;
    }

    private static bool CaptureFinishWithoutRunningOriginal(bool forcePlayerOutFromSettlement)
    {
        finishObserved = true;
        finishForcedPlayerOut = forcePlayerOutFromSettlement;
        return false;
    }

    private static void SetStaticField(Type type, string fieldName, object? value)
        => AccessTools.Field(type, fieldName).SetValue(null, value);

    private sealed class ThrowingBarterClientPresentation : IBarterClientPresentation
    {
        public void SynchronizeMainHeroGold(int gold)
            => throw new InvalidOperationException("The client presentation failed after acceptance.");
    }
}
