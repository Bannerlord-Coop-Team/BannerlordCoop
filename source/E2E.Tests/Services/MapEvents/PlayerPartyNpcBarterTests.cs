using Common.Network;
using Coop.Core.Server.Services.SiegeEvents.Messages;
using Coop.Core.Server.Services.Stances.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.CoopSessionData;
using GameInterface.Services.Bandits.Messages;
using GameInterface.Services.Barters.Messages;
using GameInterface.Services.Barters.Patches;
using GameInterface.Services.Entity;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.Locations.Conversations;
using GameInterface.Services.Locations.Messages.Conversation;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MobileParties.Interfaces;
using GameInterface.Services.MobilePartyAIs.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.TroopRosters.Data;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CampaignBehaviors.BarterBehaviors;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Checks peace deals with lords and safe passage agreements with bandits.</summary>
public class PlayerPartyNpcBarterTests : PlayerPartyInteractionTestBase
{
    public PlayerPartyNpcBarterTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NpcPeaceBarter_ActiveHostileEncounter_AppliesPaymentPeaceAndHandlesConversationHold(
        bool serverHoldsConversation)
    {
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 40;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, targetMobilePartyId, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, targetHero.MapFaction));
            Assert.True(targetParty.IsActive);
            Assert.Equal(targetHero, targetParty.LeaderHero);
            if (serverHoldsConversation)
            {
                targetParty.SetMoveEngageParty(playerParty, MobileParty.NavigationType.Default);
                Assert.True(ConversationPartyHold.TryEngage(
                    Server.Resolve<ConversationPartyTracker>(),
                    client.NetPeer,
                    playerPartyId,
                    targetParty,
                    targetPartyId,
                    engagerIsDefender: true));
            }
            else
            {
                Assert.False(Server.Resolve<ConversationPartyTracker>().TryGetEngagement(client.NetPeer, out _));
            }
        });
        TestEnvironment.FlushCoalescer();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, targetHero.MapFaction));
        });

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            PeaceConversationContext.MapParty,
            targetPartyId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId: "map-peace-success")));

        var result = Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>().Single();
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(targetPartyId, result.ContextId);
        Assert.Equal("map-peace-success", result.RequestId);
        Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);

        foreach (var environmentClient in Clients)
        {
            environmentClient.Call(() =>
            {
                Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            });
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));
            Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            Assert.Equal(initialTargetGold + offeredGold, targetHero.Gold);

            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.False(tracker.TryGetEngagement(client.NetPeer, out _));
            Assert.False(targetParty.Ai.IsDisabled);
        });

        var peaceMade = Server.NetworkSentMessages.GetMessages<NetworkMakePeace>().Single();
        Assert.Equal(playerClanId, peaceMade.Faction1Id);
        Assert.Equal(targetClanId, peaceMade.Faction2Id);
        AssertPeaceMade(Server, playerClanId, targetClanId);
        foreach (var environmentClient in Clients)
            AssertPeaceMade(environmentClient, playerClanId, targetClanId);

        Server.PumpGameThread();
    }

    /// <summary>
    /// Vanilla lists the lord's gold even when the lord has none, capped at 0, so clicking it offers
    /// 0 gold. That term moves nothing, so the peace offer is still sent without it and accepted.
    /// </summary>
    [Fact]
    public void NpcPeaceBarter_LordGoldOfferedAtZero_IsSentWithoutItAndAccepted()
    {
        const int initialPlayerGold = 1_000_000;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, targetMobilePartyId, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        MakePartiesHostile(playerPartyId, targetPartyId);
        var tracker = Server.Resolve<ConversationPartyTracker>();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = 0;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(ConversationPartyHold.TryEngage(
                tracker, client.NetPeer, playerPartyId, targetParty, targetPartyId, engagerIsDefender: true));
        });
        TestEnvironment.FlushCoalescer();
        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();

        try
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));

                var barter = new BarterData(playerHero, targetHero, playerParty.Party, targetParty.Party, null);
                var peace = new PeaceBarterable(targetHero, playerHero.MapFaction, targetHero.MapFaction, CampaignTime.Years(1f));
                peace.SetIsOffered(true);
                barter.AddBarterable<OtherBarterGroup>(peace, isContextDependent: true);
                // CurrentAmount = 1 is what BarterItemVM sets on every listed barterable.
                var playerGold = new GoldBarterable(playerHero, targetHero, playerParty.Party, targetParty.Party, initialPlayerGold) { CurrentAmount = offeredGold };
                var lordGold = new GoldBarterable(targetHero, playerHero, targetParty.Party, playerParty.Party, 0) { CurrentAmount = 1 };
                Assert.Equal(0, lordGold.CurrentAmount);
                foreach (var gold in new[] { playerGold, lordGold })
                {
                    gold.SetIsOffered(true);
                    barter.AddBarterable<GoldBarterGroup>(gold);
                }

                BarterManager.Instance.ApplyAndFinalizePlayerBarter(playerHero, targetHero, barter);
            });
            TestEnvironment.FlushCoalescer();

            var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestPeaceBarter>());
            var term = Assert.Single(request.Terms);
            Assert.Equal((int)PeaceBarterTermType.Gold, term.Type);
            Assert.Equal(playerHeroId, term.OwnerHeroId);
            Assert.Equal(offeredGold, term.Amount);
            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>());
            Assert.True(result.Accepted, result.Reason);
            Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
        }
        finally
        {
            client.Call(PeaceBarterPatch.ClearPendingRequest);
            Server.Call(() => ConversationPartyHold.EndEngagement(tracker, client.NetPeer));
        }

        Server.PumpGameThread();
    }

    /// <summary>Vanilla offers peace with no prisoner check on the party screen's Talk with a held lord (#4712).</summary>
    [Fact]
    public void NpcPeaceBarter_PrisonerHeldByPlayerParty_AppliesPaymentAndPeace()
    {
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 40;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, _, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            // A leaderless test party cannot be priced for peace.
            targetHero.PartyBelongedTo = null;
            TakePrisonerAction.Apply(playerParty.Party, targetHero);
            Assert.Null(playerParty.CurrentSettlement);
            Assert.Null(targetHero.PartyBelongedTo);
        });

        TestEnvironment.FlushCoalescer();
        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            PeaceConversationContext.PlayerPartyPrisoner,
            playerPartyId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId: "prisoner-peace")));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>());
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(playerPartyId, result.ContextId);
        Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.Equal(initialTargetGold + offeredGold, targetHero.Gold);
        });
        foreach (var environmentClient in Clients)
        {
            environmentClient.Call(() =>
            {
                Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            });
        }

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMakePeace>());
        AssertPeaceMade(Server, playerClanId, targetClanId);
        foreach (var environmentClient in Clients)
            AssertPeaceMade(environmentClient, playerClanId, targetClanId);

        Server.PumpGameThread();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NpcPeaceBarter_BesiegerOrDefender_EndsSiegeWithoutOpeningServerMenu(bool playerBesieges)
    {
        const int initialPlayerGold = 1_000_000;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, targetMobilePartyId, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (_, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);
        var siege = CreateSyncedSiege(playerBesieges ? playerMobilePartyId : targetMobilePartyId);
        var townId = TestEnvironment.CreateRegisteredObject<Town>();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(siege.SettlementId, out var settlement));

            var playerParty = Server.GetRegisteredObject<MobileParty>(playerMobilePartyId);
            var ownerParty = playerBesieges ? targetParty : playerParty;
            SetupFief(settlement, Server.GetRegisteredObject<Town>(townId), ownerParty.Party);
            if (!playerBesieges)
            {
                // The player broke into the town before parleying with the besieger.
                playerParty._currentSettlement = settlement;
                settlement._partiesCache.Add(playerParty);
                targetParty.SetShortTermBehavior(AiBehavior.AssaultSettlement, settlement.Party);
            }

            // Enable vanilla's diplomacy teardown and map menu path in the test campaign.
            Campaign.Current.SiegeEventManager._siegeEvents.Add(settlement.SiegeEvent);
            Campaign.Current.Models.PartyImpairmentModel = new DefaultPartyImpairmentModel();
            Campaign.Current.Models.PartyNavigationModel = new DefaultPartyNavigationModel();
            new PartyDiplomaticHandlerCampaignBehavior().RegisterEvents();
            var states = Game.Current.GameStateManager;
            states._gameStates.Add(states.CreateState<MapState>());

            playerHero.Gold = initialPlayerGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(ConversationPartyHold.TryEngage(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer,
                playerPartyId,
                targetParty,
                targetPartyId,
                engagerIsDefender: !playerBesieges));

            if (!playerBesieges)
            {
                // The queued assault must leave the defender's encounter open until submission.
                Assert.Equal(AiBehavior.AssaultSettlement, targetParty.ShortTermBehavior);
                Assert.False(InvokeEncounterPrefix("Prefix", targetParty, settlement));
                Assert.Null(targetParty.MapEvent);
                Assert.Null(settlement.Party.MapEvent);
            }
        });

        using var menus = new MethodCallRecorder(
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu)),
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)));
        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            PeaceConversationContext.MapParty,
            targetPartyId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId: "besieger-peace-success")));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>());
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal("besieger-peace-success", result.RequestId);

        Server.PumpGameThread();
        var prompt = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeEnded>());
        Assert.Equal(siege.SettlementId, prompt.SettlementId);
        if (playerBesieges)
        {
            Server.Call(() => Assert.Null(Server.GetRegisteredObject<MobileParty>(playerMobilePartyId).BesiegerCamp));
            var left = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPromptSiegeLeftByDiplomacy>());
            Assert.Equal(playerMobilePartyId, left.PartyId);
            Assert.Equal(targetClanId, left.FactionId);
        }
        else
        {
            Assert.Equal(new[] { playerMobilePartyId }, prompt.DefenderPartyIds);
        }
        Assert.Empty(menus.CallsFor(Server));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void NpcPeaceBarter_StationarySettlementConversation_ReturnsAcceptedAfterMutation(
        bool failDuringPeaceDispatch,
        bool failAfterMutation)
    {
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 40;
        const int offeredGold = 500_000;
        const string requestId = "settlement-peace-success";

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, targetMobilePartyId, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var harmony = new Harmony($"e2e.settlement-peace.{Guid.NewGuid():N}");

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(targetMobilePartyId, out var targetParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            playerParty.CurrentSettlement = settlement;
            targetHero.PartyBelongedTo = null;
            targetHero.StayingInSettlement = settlement;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.Equal(settlement, playerHero.CurrentSettlement);
            Assert.Equal(settlement, targetHero.CurrentSettlement);
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, targetHero.MapFaction));
        });
        TestEnvironment.FlushCoalescer();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, targetHero.MapFaction));
        });

        if (failDuringPeaceDispatch)
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(CampaignEventDispatcher),
                    nameof(CampaignEventDispatcher.OnMakePeace)),
                prefix: new HarmonyMethod(
                    typeof(PlayerPartyNpcBarterTests),
                    nameof(ThrowDuringMakePeaceDispatch)));
        }
        else if (failAfterMutation)
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(CampaignEventDispatcher),
                    nameof(CampaignEventDispatcher.OnBarterAccepted)),
                postfix: new HarmonyMethod(
                    typeof(PlayerPartyNpcBarterTests),
                    nameof(ThrowAfterBarterAccepted)));
        }

        try
        {
            Server.NetworkSentMessages.Clear();
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
                targetHeroId,
                PeaceConversationContext.Settlement,
                settlementId,
                new[]
                {
                    new PeaceBarterTerm(
                        PeaceBarterTermType.Gold,
                        playerHeroId,
                        objectId: null,
                        itemModifierId: null,
                        itemModifierNull: true,
                        amount: offeredGold),
                },
                requestId)));
            TestEnvironment.FlushCoalescer();

            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>());
            Assert.True(result.Accepted, result.Reason);
            Assert.Equal(requestId, result.RequestId);
            var expectedPlayerGold = failDuringPeaceDispatch
                ? initialPlayerGold
                : initialPlayerGold - offeredGold;
            var expectedTargetGold = failDuringPeaceDispatch
                ? initialTargetGold
                : initialTargetGold + offeredGold;
            Assert.Equal(expectedPlayerGold, result.PlayerGold);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
                Assert.Equal(expectedPlayerGold, playerHero.Gold);
                Assert.Equal(expectedTargetGold, targetHero.Gold);
            });
            AssertPeaceMade(Server, playerClanId, targetClanId);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }

        Server.PumpGameThread();
    }

    [Fact]
    public void NpcPeaceBarter_DifferentEngagedParty_RejectsWithoutEffects()
    {
        const int initialPlayerGold = 1_000_000;
        const int initialRequestedTargetGold = 40;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (_, activeTargetMobilePartyId, activeTargetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (requestedTargetHeroId, requestedTargetMobilePartyId, requestedTargetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, _) = MakePartiesHostile(playerPartyId, activeTargetPartyId);
        var requestedTargetClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Clan>(playerClanId, out var playerClan));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(requestedTargetClanId, out var requestedTargetClan));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(requestedTargetHeroId, out var requestedTargetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(activeTargetMobilePartyId, out var activeTargetParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(requestedTargetMobilePartyId, out var requestedTargetParty));

            requestedTargetHero.Clan = requestedTargetClan;
            requestedTargetClan.SetLeader(requestedTargetHero);
            requestedTargetParty.ActualClan = requestedTargetClan;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerClan, requestedTargetClan);
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, requestedTargetHero.MapFaction));

            playerHero.Gold = initialPlayerGold;
            requestedTargetHero.Gold = initialRequestedTargetGold;
            activeTargetParty.SetMoveEngageParty(playerParty, MobileParty.NavigationType.Default);
            EncounterManager.StartPartyEncounter(activeTargetParty.Party, playerParty.Party);
        });
        TestEnvironment.FlushCoalescer();

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(activeTargetPartyId, allowed.AttackerId);
        Assert.Equal(playerPartyId, allowed.DefenderId);

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            requestedTargetHeroId,
            PeaceConversationContext.MapParty,
            requestedTargetPartyId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId: "map-peace-mismatch")));

        var result = Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>().Single();
        Assert.False(result.Accepted);
        Assert.Equal(requestedTargetPartyId, result.ContextId);
        Assert.Equal("map-peace-mismatch", result.RequestId);
        Assert.Equal(initialPlayerGold, result.PlayerGold);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMakePeace>());

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(requestedTargetHeroId, out var requestedTargetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(activeTargetMobilePartyId, out var activeTargetParty));
            Assert.Equal(initialPlayerGold, playerHero.Gold);
            Assert.Equal(initialRequestedTargetGold, requestedTargetHero.Gold);

            var tracker = Server.Resolve<ConversationPartyTracker>();
            Assert.True(tracker.TryGetEngagement(client.NetPeer, out var engagement));
            Assert.Equal(activeTargetPartyId, engagement.PartyId);
            Assert.True(activeTargetParty.Ai.IsDisabled);
        });
        AssertWarDeclared(Server, playerClanId, requestedTargetClanId);

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));

        Server.PumpGameThread();
    }

    [Fact]
    public void NpcPeaceBarter_ActiveLocationConversation_AppliesPaymentAndPeace()
    {
        const string locationId = "e2e_peace_location";
        const string requestId = "location-peace-success";
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 40;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, _, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetId(playerHero.CharacterObject, out var playerCharacterId));
            Assert.True(Server.ObjectManager.TryGetId(targetHero.CharacterObject, out var targetCharacterId));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(FactionManager.IsAtWarAgainstFaction(playerHero.MapFaction, targetHero.MapFaction));
            Assert.True(Server.Resolve<LocationConversationTracker>().TryBeginEngagement(
                client.NetPeer,
                LocationConversationTracker.ComposeKey(locationId, playerCharacterId),
                LocationConversationTracker.ComposeKey(locationId, targetCharacterId)));
        });
        TestEnvironment.FlushCoalescer();

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            PeaceConversationContext.Location,
            locationId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId)));

        var result = Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>().Single();
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(locationId, result.ContextId);
        Assert.Equal(requestId, result.RequestId);
        Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            Assert.Equal(initialTargetGold + offeredGold, targetHero.Gold);
            Assert.True(Server.Resolve<LocationConversationTracker>().TryGetEngagement(client.NetPeer, out var npcKey));
            Assert.StartsWith(locationId + "|", npcKey);
        });

        var peaceMade = Server.NetworkSentMessages.GetMessages<NetworkMakePeace>().Single();
        Assert.Equal(playerClanId, peaceMade.Faction1Id);
        Assert.Equal(targetClanId, peaceMade.Faction2Id);
        AssertPeaceMade(Server, playerClanId, targetClanId);
        foreach (var environmentClient in Clients)
        {
            environmentClient.Call(() =>
            {
                Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            });
            AssertPeaceMade(environmentClient, playerClanId, targetClanId);
        }

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkLocationConversationEnded()));

        Server.PumpGameThread();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NpcPeaceBarter_LordCapturedDuringConversation_RejectsStaleContext(bool inLocation)
    {
        const string locationId = "e2e_peace_location";
        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, _, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        MakePartiesHostile(playerPartyId, targetPartyId);
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var context = inLocation ? PeaceConversationContext.Location : PeaceConversationContext.Settlement;
        var contextId = inLocation ? locationId : settlementId;

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            playerHero.Gold = 1_000_000;
            targetHero.PartyBelongedTo = null;
            playerParty.CurrentSettlement = settlement;
            targetHero.StayingInSettlement = settlement;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);

            if (inLocation)
            {
                Assert.True(Server.ObjectManager.TryGetId(playerHero.CharacterObject, out var playerCharacterId));
                Assert.True(Server.ObjectManager.TryGetId(targetHero.CharacterObject, out var targetCharacterId));
                Assert.True(Server.Resolve<LocationConversationTracker>().TryBeginEngagement(
                    client.NetPeer,
                    LocationConversationTracker.ComposeKey(locationId, playerCharacterId),
                    LocationConversationTracker.ComposeKey(locationId, targetCharacterId)));
            }

            // The request still identifies the conversation that was open before the lord was captured.
            TakePrisonerAction.Apply(playerParty.Party, targetHero);
            Assert.True(targetHero.IsPrisoner);
            Assert.Equal(playerParty.Party, targetHero.PartyBelongedToAsPrisoner);
            Assert.Equal(settlement, targetHero.CurrentSettlement);
        });
        TestEnvironment.FlushCoalescer();

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            context,
            contextId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: 500_000),
            },
            requestId: "peace-before-capture")));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>());
        Assert.False(result.Accepted);
        Assert.Equal("That lord cannot negotiate this peace agreement.", result.Reason);
    }

    [Fact]
    public void NpcPeaceBarter_DifferentLocation_RejectsWithoutEffects()
    {
        const string activeLocationId = "e2e_active_peace_location";
        const string requestedLocationId = "e2e_wrong_peace_location";
        const string requestId = "location-peace-mismatch";
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 40;
        const int offeredGold = 500_000;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var (targetHeroId, _, targetPartyId) = CreateAiPartyWithRegisteredLeader();
        var (playerClanId, targetClanId) = MakePartiesHostile(playerPartyId, targetPartyId);

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetId(playerHero.CharacterObject, out var playerCharacterId));
            Assert.True(Server.ObjectManager.TryGetId(targetHero.CharacterObject, out var targetCharacterId));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(playerHero.MapFaction, targetHero.MapFaction);
            Assert.True(Server.Resolve<LocationConversationTracker>().TryBeginEngagement(
                client.NetPeer,
                LocationConversationTracker.ComposeKey(activeLocationId, playerCharacterId),
                LocationConversationTracker.ComposeKey(activeLocationId, targetCharacterId)));
        });
        TestEnvironment.FlushCoalescer();

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestPeaceBarter(
            targetHeroId,
            PeaceConversationContext.Location,
            requestedLocationId,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    playerHeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId)));

        var result = Server.NetworkSentMessages.GetMessages<NetworkPeaceBarterResult>().Single();
        Assert.False(result.Accepted);
        Assert.Equal(requestedLocationId, result.ContextId);
        Assert.Equal(requestId, result.RequestId);
        Assert.Equal(initialPlayerGold, result.PlayerGold);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMakePeace>());

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.Equal(initialPlayerGold, playerHero.Gold);
            Assert.Equal(initialTargetGold, targetHero.Gold);
            Assert.True(Server.Resolve<LocationConversationTracker>().TryGetEngagement(client.NetPeer, out var npcKey));
            Assert.StartsWith(activeLocationId + "|", npcKey);
        });
        AssertWarListsContainEachOther(Server, playerClanId, targetClanId);

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkLocationConversationEnded()));

        Server.PumpGameThread();
    }

    [Fact]
    public void BanditSafePassage_ActiveEncounter_AppliesPaymentAndSurvivesConversationRelease()
    {
        const int initialPlayerGold = 1000;
        const int initialBanditGold = 40;
        const int offeredGold = 250;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var banditMobilePartyId = CreateBanditParty();
        var joiningBanditMobilePartyId = CreateBanditParty("E2EBanditSafePassageJoiner");

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joiningBanditMobilePartyId, out var joiningBanditParty));

            Server.Resolve<ISessionInteractionsPlayerDataInterface>().AddPlayerKeys(playerHeroId);
            playerHero.Gold = initialPlayerGold;
            banditParty.PartyTradeGold = initialBanditGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(
                banditParty.MapFaction,
                playerParty.MapFaction);
            VillageHostileFactionStanceHelper.ApplyWarStance(
                joiningBanditParty.MapFaction,
                playerParty.MapFaction);
            Assert.True(joiningBanditParty.MapFaction.IsAtWarWith(playerParty.MapFaction));
            Assert.False(joiningBanditParty.MapFaction.IsAtWarWith(banditParty.MapFaction));
            joiningBanditParty.AttachedTo = banditParty;
            Assert.Same(banditParty, joiningBanditParty.AttachedTo);
            Assert.Contains(joiningBanditParty, banditParty.AttachedParties);
            banditParty.SetMoveEngageParty(playerParty, MobileParty.NavigationType.Default);
            joiningBanditParty.SetMoveEngageParty(playerParty, MobileParty.NavigationType.Default);

            Assert.False(banditParty.Ai.IsDisabled);
            EncounterManager.StartPartyEncounter(banditParty.Party, playerParty.Party);
        });
        TestEnvironment.FlushCoalescer();

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(GetPartyBaseId(Server, banditMobilePartyId), allowed.AttackerId);
        Assert.Equal(playerPartyId, allowed.DefenderId);

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestBanditBarter(
            banditMobilePartyId,
            offeredGold,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            "bandit-payment")));

        var result = Server.NetworkSentMessages.GetMessages<NetworkBanditBarterResult>().Single();
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(banditMobilePartyId, result.BanditPartyId);
        Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);

        foreach (var environmentClient in Clients)
        {
            environmentClient.Call(() =>
            {
                Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
            });
        }

        TestEnvironment.FlushCoalescer();
        AssertBanditBarterGold(Server, playerHeroId, banditMobilePartyId, initialPlayerGold - offeredGold, initialBanditGold + offeredGold);
        foreach (var environmentClient in Clients)
            AssertBanditBarterGold(environmentClient, playerHeroId, banditMobilePartyId, initialPlayerGold - offeredGold, initialBanditGold + offeredGold);

        Server.Call(() =>
        {
            var interactions = Server.Resolve<ICoopSessionProvider>().CoopSession.InteractionsPlayerData;
            Assert.Equal(
                (int)BanditInteractionsCampaignBehavior.PlayerInteraction.PaidOffParty,
                interactions.PlayerInteractedBandits[playerHeroId][banditMobilePartyId]);

            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joiningBanditMobilePartyId, out var joiningBanditParty));
            Assert.True(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                banditParty.Ai,
                out var disabledAttackTimes));
            Assert.True(disabledAttackTimes.ContainsKey(playerParty));
            Assert.True(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                joiningBanditParty.Ai,
                out var joiningBanditDisabledAttackTimes));
            Assert.True(joiningBanditDisabledAttackTimes.ContainsKey(playerParty));
            Assert.Equal(AiBehavior.Hold, joiningBanditParty.DefaultBehavior);
            Assert.Null(joiningBanditParty.TargetParty);

            // HoursFromNow is stubbed to Zero by the E2E bootstrap; use a future deadline for the release assertion.
            DefaultMobilePartyAIModelPatches.PreventAttacksUntil(
                banditParty,
                playerParty,
                Campaign.Current.MapTimeTracker.Now + CampaignTime.Hours(32));
            DefaultMobilePartyAIModelPatches.PreventAttacksUntil(
                joiningBanditParty,
                playerParty,
                Campaign.Current.MapTimeTracker.Now + CampaignTime.Hours(32));
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));

        try
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joiningBanditMobilePartyId, out var joiningBanditParty));

                Assert.False(ConversationPartyHold.IsInPlayerConversation(banditParty));
                Assert.False(banditParty.Ai.IsDisabled);
                Assert.True(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                    banditParty.Ai,
                    out var disabledAttackTimes));
                Assert.True(disabledAttackTimes.ContainsKey(playerParty));
                Assert.False(disabledAttackTimes[playerParty].IsPast);
                Assert.True(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                    joiningBanditParty.Ai,
                    out var joiningBanditDisabledAttackTimes));
                Assert.True(joiningBanditDisabledAttackTimes.ContainsKey(playerParty));
                Assert.False(joiningBanditDisabledAttackTimes[playerParty].IsPast);
            });
        }
        finally
        {
            Server.Call(() =>
            {
                if (Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty))
                    DefaultMobilePartyAIModelPatches.RemoveAttackProtectionsForParty(banditParty);
                if (Server.ObjectManager.TryGetObject<MobileParty>(joiningBanditMobilePartyId, out var joiningBanditParty))
                    DefaultMobilePartyAIModelPatches.RemoveAttackProtectionsForParty(joiningBanditParty);
            });
        }

        Server.PumpGameThread();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void BanditSafePassage_Failure_CommitsAfterSafePassageIsInstalled(
        bool failBeforeSafePassageIsInstalled,
        bool failDuringGoldDispatch)
    {
        const int initialPlayerGold = 1000;
        const int initialBanditGold = 40;
        const int offeredGold = 250;
        const string requestId = "bandit-post-apply-failure";

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var banditMobilePartyId = CreateBanditParty("E2EBanditPostApplyFailure");
        var banditPartyId = GetPartyBaseId(Server, banditMobilePartyId);
        var harmony = new Harmony($"e2e.bandit-post-apply.{Guid.NewGuid():N}");

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));

            Server.Resolve<ISessionInteractionsPlayerDataInterface>().AddPlayerKeys(playerHeroId);
            playerHero.Gold = initialPlayerGold;
            banditParty.PartyTradeGold = initialBanditGold;
            VillageHostileFactionStanceHelper.ApplyWarStance(banditParty.MapFaction, playerParty.MapFaction);
            Assert.True(ConversationPartyHold.TryEngage(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer,
                playerPartyId,
                banditParty,
                banditPartyId,
                engagerIsDefender: true));
        });
        TestEnvironment.FlushCoalescer();

        if (failBeforeSafePassageIsInstalled)
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(DefaultMobilePartyAIModelPatches),
                    nameof(DefaultMobilePartyAIModelPatches.PreventAttacksUntil)),
                prefix: new HarmonyMethod(
                    typeof(PlayerPartyNpcBarterTests),
                    nameof(ThrowBeforeBanditSafePassageMutation)));
        }
        else if (failDuringGoldDispatch)
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(CampaignEventDispatcher),
                    nameof(CampaignEventDispatcher.OnHeroOrPartyTradedGold)),
                prefix: new HarmonyMethod(
                    typeof(PlayerPartyNpcBarterTests),
                    nameof(ThrowDuringBanditGoldDispatch)));
        }
        else
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(ConversationPartyHold),
                    nameof(ConversationPartyHold.EndEngagement),
                    new[] { typeof(ConversationPartyTracker), typeof(object) }),
                prefix: new HarmonyMethod(
                    typeof(PlayerPartyNpcBarterTests),
                    nameof(ThrowAfterBanditBarterMutation)));
        }

        try
        {
            Server.NetworkSentMessages.Clear();
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestBanditBarter(
                banditMobilePartyId,
                offeredGold,
                Array.Empty<ItemRosterElementData>(),
                Array.Empty<TroopRosterElementData>(),
                requestId)));
            if (!failDuringGoldDispatch)
                TestEnvironment.FlushCoalescer();

            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBanditBarterResult>());
            Assert.Equal(!failBeforeSafePassageIsInstalled, result.Accepted);
            Assert.Equal(requestId, result.RequestId);
            var expectedPlayerGold = failBeforeSafePassageIsInstalled
                ? initialPlayerGold
                : initialPlayerGold - offeredGold;
            var expectedBanditGold = failBeforeSafePassageIsInstalled
                ? initialBanditGold
                : initialBanditGold + offeredGold;
            Assert.Equal(expectedPlayerGold, result.PlayerGold);
            AssertBanditBarterGold(
                Server,
                playerHeroId,
                banditMobilePartyId,
                expectedPlayerGold,
                expectedBanditGold);

            if (failDuringGoldDispatch)
            {
                foreach (var environmentClient in Clients)
                {
                    environmentClient.Call(() =>
                    {
                        Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                        Assert.Equal(expectedPlayerGold, playerHero.Gold);
                    });
                }

                Server.Call(() =>
                {
                    Assert.False(Server.Resolve<ConversationPartyTracker>().TryGetEngagement(client.NetPeer, out _));
                    Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
                    Assert.False(banditParty.Ai.IsDisabled);
                });
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            Server.Call(() =>
            {
                ConversationPartyHold.EndEngagement(Server.Resolve<ConversationPartyTracker>(), client.NetPeer);
                if (Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty))
                    DefaultMobilePartyAIModelPatches.RemoveAttackProtectionsForParty(banditParty);
            });
        }

        Server.PumpGameThread();
    }

    [Fact]
    public void BanditSafePassage_Underpayment_IsRejectedWithoutEffects()
    {
        const int initialPlayerGold = 1000;
        const int initialBanditGold = 40;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var banditMobilePartyId = CreateBanditParty();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));

            Server.Resolve<ISessionInteractionsPlayerDataInterface>().AddPlayerKeys(playerHeroId);
            playerHero.Gold = initialPlayerGold;
            banditParty.PartyTradeGold = initialBanditGold;
            banditParty.SetMoveEngageParty(playerParty, MobileParty.NavigationType.Default);
            EncounterManager.StartPartyEncounter(banditParty.Party, playerParty.Party);
        });
        TestEnvironment.FlushCoalescer();

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(GetPartyBaseId(Server, banditMobilePartyId), allowed.AttackerId);
        Assert.Equal(playerPartyId, allowed.DefenderId);

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestBanditBarter(
            banditMobilePartyId,
            playerGold: 1,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            "bandit-underpayment")));

        var result = Server.NetworkSentMessages.GetMessages<NetworkBanditBarterResult>().Single();
        Assert.False(result.Accepted);
        Assert.Equal("bandit-underpayment", result.RequestId);
        Assert.Equal(initialPlayerGold, result.PlayerGold);

        TestEnvironment.FlushCoalescer();
        AssertBanditBarterGold(Server, playerHeroId, banditMobilePartyId, initialPlayerGold, initialBanditGold);
        foreach (var environmentClient in Clients)
            AssertBanditBarterGold(environmentClient, playerHeroId, banditMobilePartyId, initialPlayerGold, initialBanditGold);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
            var interactions = Server.Resolve<ICoopSessionProvider>().CoopSession.InteractionsPlayerData;

            Assert.DoesNotContain(banditMobilePartyId, interactions.PlayerInteractedBandits[playerHeroId].Keys);
            Assert.True(Server.Resolve<ConversationPartyTracker>().TryGetEngagement(client.NetPeer, out var engagement));
            Assert.Equal(GetPartyBaseId(Server, banditMobilePartyId), engagement.PartyId);
            Assert.True(banditParty.Ai.IsDisabled);
            Assert.False(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                banditParty.Ai,
                out var disabledAttackTimes) && disabledAttackTimes.ContainsKey(playerParty));
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
    }

    [Fact]
    public void BanditSafePassage_PlayerAttackedBandit_IsRejectedWithoutEffects()
    {
        const int initialPlayerGold = 1000;
        const int initialBanditGold = 40;

        var client = Clients.First();
        client.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        var (playerHeroId, playerMobilePartyId) = CreatePlayerPartyWithRegisteredLeader("PlayerOne");
        var playerPartyId = GetPartyBaseId(Server, playerMobilePartyId);
        var banditMobilePartyId = CreateBanditParty();

        Server.Resolve<IPlayerManager>().BindRegisteredPeer("PlayerOne", client.NetPeer);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));

            Server.Resolve<ISessionInteractionsPlayerDataInterface>().AddPlayerKeys(playerHeroId);
            playerHero.Gold = initialPlayerGold;
            banditParty.PartyTradeGold = initialBanditGold;
            playerParty.SetMoveEngageParty(banditParty, MobileParty.NavigationType.Default);
            EncounterManager.StartPartyEncounter(playerParty.Party, banditParty.Party);
        });
        TestEnvironment.FlushCoalescer();

        var allowed = Server.NetworkSentMessages.GetMessages<NetworkAllowConversation>().Single();
        Assert.Equal(playerPartyId, allowed.AttackerId);
        Assert.Equal(GetPartyBaseId(Server, banditMobilePartyId), allowed.DefenderId);

        Server.NetworkSentMessages.Clear();
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestBanditBarter(
            banditMobilePartyId,
            playerGold: 250,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            "bandit-wrong-side")));

        var result = Server.NetworkSentMessages.GetMessages<NetworkBanditBarterResult>().Single();
        Assert.False(result.Accepted);

        TestEnvironment.FlushCoalescer();
        AssertBanditBarterGold(Server, playerHeroId, banditMobilePartyId, initialPlayerGold, initialBanditGold);
        foreach (var environmentClient in Clients)
            AssertBanditBarterGold(environmentClient, playerHeroId, banditMobilePartyId, initialPlayerGold, initialBanditGold);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(banditMobilePartyId, out var banditParty));
            var interactions = Server.Resolve<ICoopSessionProvider>().CoopSession.InteractionsPlayerData;

            Assert.DoesNotContain(banditMobilePartyId, interactions.PlayerInteractedBandits[playerHeroId].Keys);
            Assert.False(DefaultMobilePartyAIModelPatches.DisablePlayerAttackTimes.TryGetValue(
                banditParty.Ai,
                out var disabledAttackTimes) && disabledAttackTimes.ContainsKey(playerParty));
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkConversationEnded()));
    }
    private (string heroId, string mobilePartyId) CreatePlayerPartyWithRegisteredLeader(string controllerId)
    {
        var mobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string? heroId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.NotNull(party.LeaderHero);
            Assert.True(Server.ObjectManager.TryGetId(party.LeaderHero, out heroId));
        });

        Assert.NotNull(heroId);
        RegisterAsPlayerParty(controllerId, heroId!, mobilePartyId);
        return (heroId!, mobilePartyId);
    }

    private string CreateBanditParty(string stringId = "E2EBanditSafePassage")
    {
        string? banditPartyId = null;

        Server.Call(() =>
        {
            var clan = GameObjectCreator.CreateInitializedObject<Clan>();
            var hideout = GameObjectCreator.CreateInitializedObject<Hideout>();
            var banditParty = BanditPartyComponent.CreateBanditParty(
                stringId,
                clan,
                hideout,
                isBossParty: false,
                pt: null,
                new CampaignVec2(Vec2.Zero, true));

            Assert.True(Server.ObjectManager.TryGetId(banditParty, out banditPartyId));
            Assert.True(banditParty.IsBandit);
        });

        Assert.NotNull(banditPartyId);
        return banditPartyId!;
    }

    private static void AssertBanditBarterGold(
        EnvironmentInstance instance,
        string playerHeroId,
        string banditPartyId,
        int expectedPlayerGold,
        int expectedBanditGold)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(banditPartyId, out var banditParty));
            Assert.Equal(expectedPlayerGold, playerHero.Gold);
            Assert.Equal(expectedBanditGold, banditParty.PartyTradeGold);
        });
    }

    private static void ThrowAfterBarterAccepted()
        => throw new InvalidOperationException("Post-acceptance barter work failed.");

    private static void ThrowDuringMakePeaceDispatch()
        => throw new InvalidOperationException("Peace event dispatch failed after the factions became neutral.");

    private static void ThrowBeforeBanditSafePassageMutation()
        => throw new InvalidOperationException("Bandit safe-passage installation failed.");

    private static void ThrowDuringBanditGoldDispatch()
        => throw new InvalidOperationException("Bandit gold dispatch failed after payment.");

    private static void ThrowAfterBanditBarterMutation()
        => throw new InvalidOperationException("Post-apply bandit barter work failed.");

    private static void AssertWarListsContainEachOther(
        EnvironmentInstance instance,
        string initiatorFactionId,
        string responderFactionId)
    {
        instance.Call(() =>
        {
            Assert.True(TryGetFaction(instance, initiatorFactionId, out var initiatorFaction));
            Assert.True(TryGetFaction(instance, responderFactionId, out var responderFaction));
            Assert.Contains(responderFaction!.MapFaction, initiatorFaction!.MapFaction.FactionsAtWarWith);
            Assert.Contains(initiatorFaction.MapFaction, responderFaction.MapFaction.FactionsAtWarWith);
        });
    }
}
