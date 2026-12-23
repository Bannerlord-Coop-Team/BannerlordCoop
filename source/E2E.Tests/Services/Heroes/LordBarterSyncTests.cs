using Common.Network;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.Services.Barters;
using GameInterface.Services.Barters.Handlers;
using GameInterface.Services.Barters.Messages;
using GameInterface.Services.Barters.Patches;
using GameInterface.Services.Entity;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Locations.Conversations;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MobilePartyAIs.Patches;
using GameInterface.Services.Players;
using GameInterface.Services.UI.Notifications.Messages;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using Moq;
using SandBox.CampaignBehaviors;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CampaignBehaviors.BarterBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.SceneInformationPopupTypes;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;
using GameInterface.Tests.Utils;

namespace E2E.Tests.Services.Heroes;

public class LordBarterSyncTests : MapEventTestBase
{
    private static int observedBarterAcceptedDispatches;
    private static IFaction? safePassagePlayerFaction;
    private static IFaction? safePassageTargetFaction;
    private static IFaction? safePassageNearbyFaction;
    private static SceneNotificationData? shownJoinKingdomScene;
    private static readonly List<string> shownMessages = new();

    public LordBarterSyncTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void GenericLordBarter_RejectedRetryAndDuplicate_AppliesPaymentOnce()
    {
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 50;
        const int offeredGold = 500_000;
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var requestId = Guid.NewGuid().ToString("N");
        var harmony = new Harmony($"e2e.lord-barter-accepted.{Guid.NewGuid():N}");
        observedBarterAcceptedDispatches = 0;

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            harmony.Patch(
                AccessTools.Method(
                    typeof(CampaignEventDispatcher),
                    nameof(CampaignEventDispatcher.OnBarterAccepted)),
                prefix: new HarmonyMethod(
                    typeof(LordBarterSyncTests),
                    nameof(ObserveBarterAcceptedDispatch)));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));
            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            Assert.True(ConversationPartyHold.TryEngage(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer,
                player.PartyId,
                targetParty,
                target.PartyId,
                engagerIsDefender: true));
        });
        Server.NetworkSentMessages.Clear();

        try
        {
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
                requestId,
                target.HeroId,
                PeaceConversationContext.MapParty,
                target.PartyId,
                LordBarterKind.Generic)));
            var rejectedRequest = new NetworkRequestLordBarter(
                target.HeroId,
                PeaceConversationContext.MapParty,
                target.PartyId,
                LordBarterKind.Generic,
                new[]
                {
                    new PeaceBarterTerm(
                        PeaceBarterTermType.Gold,
                        player.HeroId,
                        null,
                        null,
                        true,
                        initialPlayerGold + 1),
                },
                requestId);
            var request = new NetworkRequestLordBarter(
                target.HeroId,
                PeaceConversationContext.MapParty,
                target.PartyId,
                LordBarterKind.Generic,
                new[]
                {
                    new PeaceBarterTerm(
                        PeaceBarterTermType.Gold,
                        player.HeroId,
                        null,
                        null,
                        true,
                        offeredGold),
                },
                requestId);

            client.Call(() => client.Resolve<INetwork>().SendAll(rejectedRequest));
            client.Call(() => client.Resolve<INetwork>().SendAll(request));
            client.Call(() => client.Resolve<INetwork>().SendAll(request));
            TestEnvironment.FlushCoalescer();

            var results = Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>().ToList();
            Assert.Equal(3, results.Count);
            Assert.False(results[0].Accepted);
            Assert.Equal(requestId, results[0].RequestId);
            Assert.All(results.Skip(1), result =>
            {
                Assert.True(result.Accepted, result.Reason);
                Assert.Equal(requestId, result.RequestId);
                Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
            });
            Assert.Equal(1, observedBarterAcceptedDispatches);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
                Assert.Equal(initialTargetGold + offeredGold, targetHero.Gold);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            observedBarterAcceptedDispatches = 0;
        }

        Server.PumpGameThread();
    }

    [Fact]
    public void StationarySettlementConversation_ClientResolversUseSettlementContext()
    {
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var targetHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();

        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            playerParty.CurrentSettlement = settlement;
            targetHero.StayingInSettlement = settlement;
        });

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.Null(targetHero.PartyBelongedTo);

            var barter = new BarterData(playerHero, targetHero, playerParty.Party, null, null);
            Assert.True(client.Resolve<IBarterConversationContextResolver>().TryGetConversationContext(
                barter,
                out var context,
                out var contextId));
            Assert.Equal(PeaceConversationContext.Settlement, context);
            Assert.Equal(settlementId, contextId);

            Assert.True(MarriageBarterPatch.TryGetConversationContext(
                barter,
                client.ObjectManager,
                out var marriageContext,
                out var marriageContextId));
            Assert.Equal(MarriageConversationContext.Settlement, marriageContext);
            Assert.Equal(settlementId, marriageContextId);
        });
    }

    /// <summary>
    /// A lord standing INSIDE a settlement still leads an active party, so the settlement must be
    /// resolved before the map party. MobileParty.IsActive is only cleared by RemoveParty, player
    /// captivity and load - entering a settlement leaves it true - so resolving the map party first
    /// classifies every settlement-menu barter as MapParty. The server then requires a conversation
    /// hold that a settlement menu never acquires, and refuses the barter after the player has
    /// already played out the conversation.
    /// </summary>
    /// <remarks>
    /// StationarySettlementConversation_ClientResolversUseSettlementContext above does NOT cover this:
    /// it asserts the target has no party at all, so the map-party branch cannot match either way.
    /// </remarks>
    [Fact]
    public void SettlementConversation_WithLordLeadingAnActiveParty_StillResolvesSettlementContext()
    {
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();

        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            playerParty.CurrentSettlement = settlement;
            targetParty.CurrentSettlement = settlement;
        });

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));

            // The premise of the bug: the lord's party is inside the settlement AND still active.
            Assert.True(targetParty.IsActive);
            Assert.Same(playerParty.CurrentSettlement, targetParty.CurrentSettlement);

            var barter = new BarterData(playerHero, targetHero, playerParty.Party, targetParty.Party, null);

            Assert.True(client.Resolve<IBarterConversationContextResolver>().TryGetConversationContext(
                barter, out var context, out var contextId));
            Assert.Equal(PeaceConversationContext.Settlement, context);
            Assert.Equal(settlementId, contextId);
        });
    }

    /// <summary>
    /// The reordering above must not steal an ordinary map conversation: on the map neither side has a
    /// CurrentSettlement, so the settlement branch cannot match and the map party still wins.
    /// </summary>
    [Fact]
    public void MapConversation_WithNeitherSideInASettlement_StillResolvesMapPartyContext()
    {
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();

        SetMainHero(player.HeroId);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));

            Assert.Null(playerParty.CurrentSettlement);
            Assert.Null(targetParty.CurrentSettlement);

            var barter = new BarterData(playerHero, targetHero, playerParty.Party, targetParty.Party, null);

            Assert.True(client.Resolve<IBarterConversationContextResolver>().TryGetConversationContext(
                barter, out var context, out _));
            Assert.Equal(PeaceConversationContext.MapParty, context);
        });
    }

    /// <summary>
    /// A settlement-menu conversation acquires no engagement, so authority comes from co-location - and
    /// co-location is NOT exclusive: every player standing in the settlement satisfies it. Without a
    /// reservation, two kingdom leaders could each authorize, each pay, and each move the same clan in
    /// turn, which is the very duplication the map-party hold exists to prevent.
    /// </summary>
    [Fact]
    public void SettlementConversation_WhenAnotherPlayerHoldsTheLord_RefusesTheSecondAuthorization()
    {
        const int initialPlayerGold = 1_000_000;
        const int offeredGold = 100_000;
        var clientOne = Clients.First();
        var clientTwo = Clients.Skip(1).First();
        var playerOne = CreatePartyWithRegisteredLeader();
        var playerTwo = CreatePartyWithRegisteredLeader();
        var targetHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var requestOne = Guid.NewGuid().ToString("N");
        var requestTwo = Guid.NewGuid().ToString("N");

        RegisterPlayer(clientOne, playerOne.HeroId, playerOne.MobilePartyId, "PlayerOne");
        RegisterPlayer(clientTwo, playerTwo.HeroId, playerTwo.MobilePartyId, "PlayerTwo");
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerOne.HeroId, out var heroOne));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerTwo.HeroId, out var heroTwo));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerOne.MobilePartyId, out var partyOne));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerTwo.MobilePartyId, out var partyTwo));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            heroOne.Gold = initialPlayerGold;
            heroTwo.Gold = initialPlayerGold;
            // Both players are standing in the same settlement as the lord, so both satisfy co-location.
            partyOne.CurrentSettlement = settlement;
            partyTwo.CurrentSettlement = settlement;
            targetHero.StayingInSettlement = settlement;
        });
        Server.NetworkSentMessages.Clear();

        clientOne.Call(() => clientOne.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
            requestOne, targetHeroId, PeaceConversationContext.Settlement, settlementId, LordBarterKind.Generic)));
        clientTwo.Call(() => clientTwo.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
            requestTwo, targetHeroId, PeaceConversationContext.Settlement, settlementId, LordBarterKind.Generic)));

        // The second player never got an authorization, so their request must be refused outright.
        clientTwo.Call(() => clientTwo.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
            targetHeroId, PeaceConversationContext.Settlement, settlementId, LordBarterKind.Generic,
            new[] { new PeaceBarterTerm(PeaceBarterTermType.Gold, playerTwo.HeroId, null, null, true, offeredGold) },
            requestTwo)));
        TestEnvironment.FlushCoalescer();

        var refused = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
        Assert.False(refused.Accepted);
        Server.NetworkSentMessages.Clear();

        // The holder is unaffected: their barter still goes through.
        clientOne.Call(() => clientOne.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
            targetHeroId, PeaceConversationContext.Settlement, settlementId, LordBarterKind.Generic,
            new[] { new PeaceBarterTerm(PeaceBarterTermType.Gold, playerOne.HeroId, null, null, true, offeredGold) },
            requestOne)));
        TestEnvironment.FlushCoalescer();

        var accepted = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
        Assert.True(accepted.Accepted);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerOne.HeroId, out var heroOne));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerTwo.HeroId, out var heroTwo));
            // Paid exactly once, by the holder.
            Assert.Equal(initialPlayerGold - offeredGold, heroOne.Gold);
            Assert.Equal(initialPlayerGold, heroTwo.Gold);
        });

        Server.PumpGameThread();
    }

    /// <summary>
    /// The reservation must not lock a lord for the rest of the session. Cancelling releases it, which is
    /// the path a player takes by backing out of the conversation; expiry uses the same released-if-not-live
    /// check in IsTargetHeldByAnotherPeer.
    /// </summary>
    [Fact]
    public void SettlementConversation_AfterTheHolderCancels_TheLordIsAvailableAgain()
    {
        var clientOne = Clients.First();
        var clientTwo = Clients.Skip(1).First();
        var playerOne = CreatePartyWithRegisteredLeader();
        var playerTwo = CreatePartyWithRegisteredLeader();
        var targetHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var requestOne = Guid.NewGuid().ToString("N");
        var requestTwo = Guid.NewGuid().ToString("N");

        RegisterPlayer(clientOne, playerOne.HeroId, playerOne.MobilePartyId, "PlayerOne");
        RegisterPlayer(clientTwo, playerTwo.HeroId, playerTwo.MobilePartyId, "PlayerTwo");
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerOne.MobilePartyId, out var partyOne));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerTwo.MobilePartyId, out var partyTwo));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            partyOne.CurrentSettlement = settlement;
            partyTwo.CurrentSettlement = settlement;
            targetHero.StayingInSettlement = settlement;
        });

        clientOne.Call(() => clientOne.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
            requestOne, targetHeroId, PeaceConversationContext.Settlement, settlementId, LordBarterKind.Generic)));
        clientOne.Call(() => clientOne.Resolve<INetwork>().SendAll(
            new NetworkCancelLordBarterAuthorization(requestOne)));

        clientTwo.Call(() => clientTwo.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
            requestTwo, targetHeroId, PeaceConversationContext.Settlement, settlementId, LordBarterKind.Generic)));
        Server.NetworkSentMessages.Clear();

        clientTwo.Call(() => clientTwo.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
            targetHeroId, PeaceConversationContext.Settlement, settlementId, LordBarterKind.Generic,
            Array.Empty<PeaceBarterTerm>(), requestTwo)));
        TestEnvironment.FlushCoalescer();

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
        Assert.True(result.Accepted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GenericLordBarter_StationarySettlementConversation_ValidatesCurrentPresence(bool targetLeaves)
    {
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 50;
        const int offeredGold = 500_000;
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var targetHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var requestId = Guid.NewGuid().ToString("N");

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            playerParty.CurrentSettlement = settlement;
            targetHero.StayingInSettlement = settlement;
            Assert.Null(targetHero.PartyBelongedTo);
        });
        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
            requestId,
            targetHeroId,
            PeaceConversationContext.Settlement,
            settlementId,
            LordBarterKind.Generic)));
        if (targetLeaves)
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
                targetHero.StayingInSettlement = null;
            });
        }

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
            targetHeroId,
            PeaceConversationContext.Settlement,
            settlementId,
            LordBarterKind.Generic,
            new[]
            {
                new PeaceBarterTerm(
                    PeaceBarterTermType.Gold,
                    player.HeroId,
                    null,
                    null,
                    true,
                    offeredGold),
            },
            requestId)));
        TestEnvironment.FlushCoalescer();

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
        Assert.Equal(!targetLeaves, result.Accepted);
        if (targetLeaves)
            Assert.Contains("settlement conversation", result.Reason);
        else
            Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(targetHeroId, out var targetHero));
            Assert.Equal(targetLeaves ? initialPlayerGold : initialPlayerGold - offeredGold, playerHero.Gold);
            Assert.Equal(targetLeaves ? initialTargetGold : initialTargetGold + offeredGold, targetHero.Gold);
        });

        Server.PumpGameThread();
    }

    [Fact]
    public void OverpayRelationBonus_UsesNativeBarterModel()
    {
        const int overpayAmount = 500_000;
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var commonKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();

        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(commonKingdomId, out var commonKingdom));
            playerHero.Clan.Kingdom = commonKingdom;
            targetHero.Clan.Kingdom = commonKingdom;
            var initialRelation = CharacterRelationManager.GetHeroRelation(targetHero, playerHero);
            var expectedBonus = Campaign.Current.Models.BarterModel
                .CalculateOverpayRelationIncreaseCosts(targetHero, overpayAmount);

            Assert.Equal(3, expectedBonus);
            LordBarterHandler.ApplyOverpayRelationBonus(playerHero, targetHero, overpayAmount);

            Assert.Equal(
                initialRelation + expectedBonus,
                CharacterRelationManager.GetHeroRelation(targetHero, playerHero));
        });
    }

    [Fact]
    public void SafePassage_WithoutPlayerEncounter_AcceptsOfferPricedOffPlayerPartyAndHero()
    {
        // At 2^25 each two-denar stack rounds away in a running float sum.
        const int initialPlayerGold = 33_554_432;
        const int tradeGoodValue = 1;
        const int tradeGoodCount = 2;
        const int tradeGoodStacks = 3;
        const int richTargetGold = 100_000_000;
        const int targetTroopCount = 1_000;
        const int targetTroopLevel = 35;
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var targetTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var requestId = Guid.NewGuid().ToString("N");
        var offeredGold = 0;

        // The lord's army makes its military value higher than the player's.
        SeedPartyTroopOnAll(target.MobilePartyId, targetTroopId, targetTroopCount);

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        try
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));
                var playerParty = Server.GetRegisteredObject<MobileParty>(player.MobilePartyId);
                var targetTroop = Server.GetRegisteredObject<CharacterObject>(targetTroopId);
                targetTroop.Level = targetTroopLevel;

                // Lord parties spawn with random troops and grain, which change the price.
                using (new AllowedThread())
                {
                    playerParty.MemberRoster.RemoveIf(troop => !troop.Character.IsHero);
                    targetParty.MemberRoster.RemoveIf(troop => !troop.Character.IsHero && troop.Character != targetTroop);
                    playerParty.ItemRoster.Clear();
                    for (var i = 0; i < tradeGoodStacks; i++)
                    {
                        var tradeGood = new ItemObject { Value = tradeGoodValue };
                        playerParty.ItemRoster.AddToCounts(tradeGood, tradeGoodCount);
                    }
                }

                new GoldBarterBehavior().RegisterEvents();
                playerHero.Gold = initialPlayerGold;
                // GetValueOfHero weighs clan leaders 4x and counts clan gold, so 100M raises the lord's value.
                Assert.Same(targetHero, targetHero.Clan.Leader);
                targetHero.Gold = richTargetGold;

                VillageHostileFactionStanceHelper.ApplyWarStance(
                    playerHero.MapFaction,
                    targetHero.MapFaction);
                var vanillaValue = VanillaSafePassageValue(playerHero, playerParty, targetHero, targetParty);
                var sides = Server.Resolve<ISafePassagePartyResolver>().Resolve(playerParty, targetParty);
                Assert.Equal(vanillaValue, LordBarterHandler.CalculateSafePassageValue(
                    playerHero, playerParty, targetHero, sides.PlayerSide, sides.OpponentSide));
                offeredGold = -vanillaValue;

                Assert.Null(PlayerEncounter.Current);
                Assert.True(FactionManager.IsAtWarAgainstFaction(
                    playerHero.MapFaction,
                    targetHero.MapFaction));
                Assert.True(ConversationPartyHold.TryEngage(
                    Server.Resolve<ConversationPartyTracker>(),
                    client.NetPeer,
                    player.PartyId,
                    targetParty,
                    target.PartyId,
                    engagerIsDefender: true));
                Assert.True(Server.Resolve<ConversationPartyTracker>()
                    .TryGetEngagement(client.NetPeer, out var engagement));
                Assert.True(engagement.EngagerIsDefender);
            });
            Server.NetworkSentMessages.Clear();

            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
                requestId,
                target.HeroId,
                PeaceConversationContext.MapParty,
                target.PartyId,
                LordBarterKind.SafePassage)));
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
                target.HeroId,
                PeaceConversationContext.MapParty,
                target.PartyId,
                LordBarterKind.SafePassage,
                new[]
                {
                    new PeaceBarterTerm(
                        PeaceBarterTermType.Gold,
                        player.HeroId,
                        null,
                        null,
                        true,
                        offeredGold),
                },
                requestId)));

            var result = Assert.Single(
                Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
            Assert.True(result.Accepted, result.Reason);
            Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
            Server.Call(() =>
            {
                Assert.Null(PlayerEncounter.Current);
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                    player.MobilePartyId,
                    out var playerParty));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                    target.MobilePartyId,
                    out var targetParty));
                var protectedAttackers = DefaultMobilePartyAIModelPatches
                    .GetPersistedAttackProtections()
                    .Where(protection => protection.TargetParty == playerParty)
                    .Select(protection => protection.AttackerParty)
                    .ToList();
                Assert.Contains(targetParty, protectedAttackers);
            });
        }
        finally
        {
            Server.Call(DefaultMobilePartyAIModelPatches.ResetPersistedAttackProtections);
        }

        Server.PumpGameThread();
    }

    // Vanilla prices safe passage only inside a PlayerEncounter with the lord's party.
    private static int VanillaSafePassageValue(
        Hero playerHero, MobileParty playerParty, Hero targetHero, MobileParty targetParty)
    {
        Assert.Null(PlayerEncounter.Current);
        using (new MainHeroSubstitutionScope(playerHero, playerParty))
        {
            PlayerEncounter.Start();
            try
            {
                PlayerEncounter.Current._encounteredParty = targetParty.Party;
                return new SafePassageBarterable(targetHero, playerHero, targetParty.Party, playerParty.Party)
                    .GetUnitValueForFaction(targetHero.Clan);
            }
            finally
            {
                Campaign.Current.PlayerEncounter = null;
            }
        }
    }

    [Fact]
    public void SafePassage_ProtectsEveryResolvedOpponentWithoutPlayerEncounter()
    {
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var nearbyOpponent = CreatePartyWithRegisteredLeader();
        var playerClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var targetClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var nearbyOpponentClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var harmony = new Harmony($"e2e.lord-safe-passage-parties.{Guid.NewGuid():N}");

        try
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                    player.MobilePartyId,
                    out var playerParty));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                    target.MobilePartyId,
                    out var targetParty));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                    nearbyOpponent.MobilePartyId,
                    out var nearbyOpponentParty));
                Assert.True(Server.ObjectManager.TryGetObject<Clan>(
                    playerClanId,
                    out var playerClan));
                Assert.True(Server.ObjectManager.TryGetObject<Clan>(
                    targetClanId,
                    out var targetClan));
                Assert.True(Server.ObjectManager.TryGetObject<Clan>(
                    nearbyOpponentClanId,
                    out var nearbyOpponentClan));

                playerParty._actualClan = playerClan;
                targetParty._actualClan = targetClan;
                nearbyOpponentParty._actualClan = nearbyOpponentClan;
                Assert.NotSame(playerParty.MapFaction, targetParty.MapFaction);
                Assert.NotSame(playerParty.MapFaction, nearbyOpponentParty.MapFaction);
                Assert.NotSame(targetParty.MapFaction, nearbyOpponentParty.MapFaction);
                safePassagePlayerFaction = playerParty.MapFaction;
                safePassageTargetFaction = targetParty.MapFaction;
                safePassageNearbyFaction = nearbyOpponentParty.MapFaction;
                harmony.Patch(
                    AccessTools.Method(
                        typeof(FactionManager),
                        nameof(FactionManager.IsAtWarAgainstFaction)),
                    prefix: new HarmonyMethod(
                        typeof(LordBarterSyncTests),
                        nameof(SupplySafePassageWarState)));
                Assert.Null(PlayerEncounter.Current);
                Assert.Null(nearbyOpponentParty.AttachedTo);
                Assert.DoesNotContain(nearbyOpponentParty, targetParty.AttachedParties);

                var safePassageParties = Server
                    .Resolve<SafePassagePartyResolver>()
                    .ResolveFromCandidates(
                        playerParty,
                        targetParty,
                        new[] { targetParty, nearbyOpponentParty });
                Assert.Contains(nearbyOpponentParty, safePassageParties.OpponentSide);
                Server.Resolve<LordBarterHandler>().ApplySafePassage(
                    targetParty,
                    playerParty,
                    safePassageParties.OpponentSide);

                var protectedAttackers = DefaultMobilePartyAIModelPatches
                    .GetPersistedAttackProtections()
                    .Where(protection => protection.TargetParty == playerParty)
                    .Select(protection => protection.AttackerParty)
                    .ToList();
                Assert.Contains(targetParty, protectedAttackers);
                Assert.Contains(nearbyOpponentParty, protectedAttackers);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            safePassagePlayerFaction = null;
            safePassageTargetFaction = null;
            safePassageNearbyFaction = null;
            Server.Call(DefaultMobilePartyAIModelPatches.ResetPersistedAttackProtections);
        }
    }

    [Fact]
    public void SafePassage_OwnFactionSiege_ChargesInfluenceOnServer()
    {
        const float initialInfluence = 100f;
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        var siegeEventId = CreateSyntheticSiegeEvent();

        try
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(
                    player.HeroId,
                    out var playerHero));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                    player.MobilePartyId,
                    out var playerParty));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                    target.MobilePartyId,
                    out var targetParty));
                Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(
                    kingdomId,
                    out var kingdom));
                Assert.True(Server.ObjectManager.TryGetObject<Town>(
                    townId,
                    out var town));
                Assert.True(Server.ObjectManager.TryGetObject<SiegeEvent>(
                    siegeEventId,
                    out var siegeEvent));

                playerHero.Clan.Kingdom = kingdom;
                kingdom.RulingClan = playerHero.Clan;
                playerHero.Clan.Influence = initialInfluence;

                var settlement = siegeEvent.BesiegedSettlement;
                settlement.SetSettlementComponent(town);
                town.OwnerClan = playerHero.Clan;
                town.IsOwnerUnassigned = false;

                var besiegerCamp = siegeEvent.BesiegerCamp;
                besiegerCamp._faction = targetParty.MapFaction;
                besiegerCamp._besiegerParties.Add(targetParty);
                targetParty._besiegerCamp = besiegerCamp;
                VillageHostileFactionStanceHelper.ApplyWarStance(
                    playerParty.MapFaction,
                    targetParty.MapFaction);
                playerParty.CurrentSettlement = settlement;

                Assert.True(besiegerCamp.HasInvolvedPartyForEventType(targetParty.Party));
                Assert.True(settlement.HasInvolvedPartyForEventType(playerParty.Party));
                Assert.Equal(playerParty.MapFaction, settlement.MapFaction);

                Server.Resolve<LordBarterHandler>().ApplySafePassage(
                    targetParty,
                    playerParty,
                    new[] { targetParty });

                Assert.Equal(initialInfluence - 10f, playerHero.Clan.Influence);
            });
        }
        finally
        {
            Server.Call(DefaultMobilePartyAIModelPatches.ResetPersistedAttackProtections);
        }
    }

    [Fact]
    public void SafePassage_Besieger_ClearsCampOnServer()
    {
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var siegeEventId = CreateSyntheticSiegeEvent();

        try
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                    player.MobilePartyId,
                    out var playerParty));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(
                    target.MobilePartyId,
                    out var targetParty));
                Assert.True(Server.ObjectManager.TryGetObject<SiegeEvent>(
                    siegeEventId,
                    out var siegeEvent));

                var besiegerCamp = siegeEvent.BesiegerCamp;
                besiegerCamp._besiegerParties.Add(playerParty);
                playerParty._besiegerCamp = besiegerCamp;
                Assert.True(besiegerCamp.HasInvolvedPartyForEventType(playerParty.Party));

                Server.Resolve<LordBarterHandler>().ApplySafePassage(
                    targetParty,
                    playerParty,
                    new[] { targetParty });

                Assert.Null(playerParty.BesiegerCamp);
            }, new[]
            {
                AccessTools.Method(
                    typeof(MobileParty),
                    nameof(MobileParty.OnPartyLeftSiegeInternal)),
            });
        }
        finally
        {
            Server.Call(DefaultMobilePartyAIModelPatches.ResetPersistedAttackProtections);
        }
    }

    [Fact]
    public void ClanChangedFactionNotification_ForDefectingClan_RestoresCulturesAndShowsJoinKingdomScene()
    {
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var harmony = new Harmony($"e2e.join-kingdom-scene.{Guid.NewGuid():N}");
        string? targetClanId = null;
        shownJoinKingdomScene = null;

        SetMainHero(player.HeroId);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            Assert.True(client.ObjectManager.TryGetObject<Kingdom>(kingdomId, out var kingdom));
            Assert.True(client.ObjectManager.TryGetId(targetHero.Clan, out targetClanId));
            Assert.NotNull(playerHero.Culture);
            Assert.NotNull(targetHero.Culture);

            using (new AllowedThread())
            {
                Campaign.Current.PlayerDefaultFaction = playerHero.Clan;
                playerHero.Clan._kingdom = kingdom;
                targetHero.Clan._kingdom = kingdom;
                kingdom._rulingClan = playerHero.Clan;
                ((BasicCharacterObject)playerHero.CharacterObject).Culture = null;
                ((BasicCharacterObject)targetHero.CharacterObject).Culture = null;
            }

            harmony.Patch(
                AccessTools.Method(
                    typeof(MBInformationManager),
                    nameof(MBInformationManager.ShowSceneNotification),
                    new[] { typeof(SceneNotificationData) }),
                prefix: new HarmonyMethod(
                    typeof(LordBarterSyncTests),
                    nameof(CaptureJoinKingdomScene)));
        });

        try
        {
            Assert.NotNull(targetClanId);
            client.SimulateMessage(
                Server.NetPeer,
                new NetworkNotifyClanChangedFaction(
                    targetClanId,
                    oldKingdomId: null,
                    newKingdomId: kingdomId,
                    detail: ChangeKingdomAction.ChangeKingdomActionDetail.JoinKingdomByDefection,
                    showNotification: true));

            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                Assert.Same(playerHero.Culture, ((BasicCharacterObject)playerHero.CharacterObject).Culture);
                Assert.Same(targetHero.Culture, ((BasicCharacterObject)targetHero.CharacterObject).Culture);
                var scene = Assert.IsType<JoinKingdomSceneNotificationItem>(shownJoinKingdomScene);
                Assert.All(
                    scene.GetSceneNotificationCharacters(),
                    character => Assert.NotNull(character.Character.Culture));
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void DefaultCutscenesBehavior_OnServer_DoesNotRegisterJoinKingdomScene()
    {
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var harmony = new Harmony($"e2e.server-join-kingdom-scene.{Guid.NewGuid():N}");
        shownJoinKingdomScene = null;

        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(kingdomId, out var kingdom));
            using (new AllowedThread())
            {
                Campaign.Current.PlayerDefaultFaction = playerHero.Clan;
                playerHero.Clan._kingdom = kingdom;
                targetHero.Clan._kingdom = kingdom;
                kingdom._rulingClan = playerHero.Clan;
            }

            harmony.Patch(
                AccessTools.Method(
                    typeof(MBInformationManager),
                    nameof(MBInformationManager.ShowSceneNotification),
                    new[] { typeof(SceneNotificationData) }),
                prefix: new HarmonyMethod(
                    typeof(LordBarterSyncTests),
                    nameof(CaptureJoinKingdomScene)));
        });

        try
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(kingdomId, out var kingdom));
                new DefaultCutscenesCampaignBehavior().RegisterEvents();
                CampaignEventDispatcher.Instance.OnClanChangedKingdom(
                    targetHero.Clan,
                    oldKingdom: null,
                    newKingdom: kingdom,
                    actionDetail: ChangeKingdomAction.ChangeKingdomActionDetail.JoinKingdomByDefection,
                    showNotification: true);
                Assert.Null(shownJoinKingdomScene);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static bool CaptureJoinKingdomScene(SceneNotificationData data)
    {
        shownJoinKingdomScene = data;
        return false;
    }

    // The destination kingdom has two clans, its ruler's and the player's.
    [Theory]
    [InlineData(0, true)]
    [InlineData(2, false)]
    public void JoinKingdomBarter_SynchronizesDestinationKingdomClanList_UnlessItHasMaxClansPerKingdom(int maxClansPerKingdom, bool accepted)
    {
        var previousOptions = ModConfigProvider.ModOptions;
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var ruler = CreatePartyWithRegisteredLeader();
        // Vanilla's CanHeroDefectToFaction never offers a kingdom's ruler, so the recruited lord serves another one.
        var originRuler = CreatePartyWithRegisteredLeader();
        var destinationKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var originalKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var requestId = Guid.NewGuid().ToString("N");
        var harmony = new Harmony($"e2e.lord-defection-membership.{Guid.NewGuid():N}");

        void ConfigureKingdoms(EnvironmentInstance instance)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(ruler.HeroId, out var rulerHero));
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(originRuler.HeroId, out var originRulerHero));
                Assert.True(instance.ObjectManager.TryGetObject<Kingdom>(destinationKingdomId, out var destinationKingdom));
                Assert.True(instance.ObjectManager.TryGetObject<Kingdom>(originalKingdomId, out var originalKingdom));

                using (new AllowedThread())
                {
                    Campaign.Current.PlayerDefaultFaction = playerHero.Clan;
                    destinationKingdom._rulingClan = rulerHero.Clan;
                    destinationKingdom._clans.Add(rulerHero.Clan);
                    destinationKingdom._clans.Add(playerHero.Clan);
                    rulerHero.Clan._kingdom = destinationKingdom;
                    playerHero.Clan._kingdom = destinationKingdom;

                    originalKingdom._rulingClan = originRulerHero.Clan;
                    originalKingdom._clans.Add(originRulerHero.Clan);
                    originRulerHero.Clan._kingdom = originalKingdom;
                    originalKingdom._clans.Add(targetHero.Clan);
                    targetHero.Clan._kingdom = originalKingdom;
                }
            });
        }

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        ConfigureKingdoms(Server);
        foreach (var instance in Clients)
            ConfigureKingdoms(instance);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));
            Assert.True(ConversationPartyHold.TryEngage(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer,
                player.PartyId,
                targetParty,
                target.PartyId,
                engagerIsDefender: true));
            harmony.Patch(
                AccessTools.Method(
                    typeof(BarterManager),
                    nameof(BarterManager.GetOfferValueForFaction),
                    new[] { typeof(BarterData), typeof(IFaction) }),
                prefix: new HarmonyMethod(
                    typeof(LordBarterSyncTests),
                    nameof(AcceptLordDefectionOffer)));
        });

        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData { MaxClansPerKingdom = maxClansPerKingdom });
        try
        {
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
                requestId,
                target.HeroId,
                PeaceConversationContext.MapParty,
                target.PartyId,
                LordBarterKind.JoinKingdomAsClan,
                destinationKingdomId)));
            Server.NetworkSentMessages.Clear();

            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
                target.HeroId,
                PeaceConversationContext.MapParty,
                target.PartyId,
                LordBarterKind.JoinKingdomAsClan,
                Array.Empty<PeaceBarterTerm>(),
                requestId)));
            TestEnvironment.FlushCoalescer();

            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
            Assert.True(result.Accepted == accepted, result.Reason);
            if (!accepted)
                Assert.Contains("already has the most clans this server allows (2)", result.Reason);

            void AssertMembership(EnvironmentInstance instance)
            {
                instance.Call(() =>
                {
                    Assert.True(instance.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                    Assert.True(instance.ObjectManager.TryGetObject<Kingdom>(destinationKingdomId, out var destinationKingdom));
                    Assert.True(instance.ObjectManager.TryGetObject<Kingdom>(originalKingdomId, out var originalKingdom));
                    var expectedKingdom = accepted ? destinationKingdom : originalKingdom;
                    var otherKingdom = accepted ? originalKingdom : destinationKingdom;
                    Assert.Same(expectedKingdom, targetHero.Clan.Kingdom);
                    Assert.Single(expectedKingdom.Clans, clan => clan == targetHero.Clan);
                    Assert.DoesNotContain(targetHero.Clan, otherKingdom.Clans);
                });
            }

            AssertMembership(Server);
            foreach (var instance in Clients)
                AssertMembership(instance);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            ModConfigProvider.ModOptions = previousOptions;
        }
    }

    [Fact]
    public void JoinKingdomBarter_KingdomlessTarget_PaysGoldOnceAndJoinsDestination()
    {
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 50;
        const int offeredGold = 100_000;
        var client = Clients.First();
        var fixture = CreateDefectionFixture(client, targetOrigin: TargetOrigin.Kingdomless);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.PlayerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(fixture.TargetMobilePartyId, out var targetParty));
            Assert.Null(targetHero.Clan.Kingdom);
            Assert.True(ConversationPartyHold.TryEngage(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer,
                fixture.PlayerPartyId,
                targetParty,
                fixture.TargetPartyId,
                engagerIsDefender: true));
        });
        var harmony = AcceptEveryDefectionOffer();

        try
        {

            var result = SendDefectionBarter(
                client,
                fixture,
                PeaceConversationContext.MapParty,
                fixture.TargetPartyId,
                terms: new[]
                {
                    new PeaceBarterTerm(PeaceBarterTermType.Gold, fixture.PlayerHeroId, null, null, true, offeredGold),
                });

            Assert.True(result.Accepted, result.Reason);
            Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
            PumpClients();

            foreach (var instance in Clients.Append(Server))
            {
                instance.Call(() =>
                {
                    Assert.True(instance.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
                    Assert.True(instance.ObjectManager.TryGetObject<Hero>(fixture.PlayerHeroId, out var playerHero));
                    Assert.True(instance.ObjectManager.TryGetObject<Kingdom>(fixture.DestinationKingdomId, out var destinationKingdom));
                    Assert.Equal(initialPlayerGold - offeredGold, playerHero.Gold);
                    Assert.Equal(initialTargetGold + offeredGold, targetHero.Gold);
                    Assert.Same(destinationKingdom, targetHero.Clan.Kingdom);
                    Assert.Single(destinationKingdom.Clans, clan => clan == targetHero.Clan);
                });
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static bool AcceptLordDefectionOffer(ref float __result)
    {
        __result = 0f;
        return false;
    }

    [Fact]
    public void JoinKingdomBarter_PlayerChangesKingdomAfterAuthorization_IsRejected()
    {
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var authorizedKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var changedKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var targetOriginalKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var requestId = Guid.NewGuid().ToString("N");

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(authorizedKingdomId, out var authorizedKingdom));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(targetOriginalKingdomId, out var targetOriginalKingdom));
            playerHero.Clan.Kingdom = authorizedKingdom;
            targetHero.Clan.Kingdom = targetOriginalKingdom;
            Assert.True(ConversationPartyHold.TryEngage(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer,
                player.PartyId,
                targetParty,
                target.PartyId,
                engagerIsDefender: true));
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
            requestId,
            target.HeroId,
            PeaceConversationContext.MapParty,
            target.PartyId,
            LordBarterKind.JoinKingdomAsClan,
            authorizedKingdomId)));
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(changedKingdomId, out var changedKingdom));
            playerHero.Clan.Kingdom = changedKingdom;
        });
        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
            target.HeroId,
            PeaceConversationContext.MapParty,
            target.PartyId,
            LordBarterKind.JoinKingdomAsClan,
            Array.Empty<PeaceBarterTerm>(),
            requestId)));

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
        Assert.False(result.Accepted);
        Assert.Contains("not eligible", result.Reason);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(changedKingdomId, out var changedKingdom));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(targetOriginalKingdomId, out var targetOriginalKingdom));
            Assert.Same(changedKingdom, playerHero.Clan.Kingdom);
            Assert.Same(targetOriginalKingdom, targetHero.Clan.Kingdom);
        });
    }

    /// <summary>
    /// Vanilla starts the prisoner barter with no OtherParty, and the party screen talk sets no location,
    /// so no older branch matches it (#3072). The captor branch goes first, so it also wins while the
    /// player stands in a settlement or a location mission.
    /// </summary>
    [Theory]
    [InlineData("map")]
    [InlineData("settlement")]
    [InlineData("location")]
    public void PrisonerHeldByPlayerParty_ClientResolverResolvesACaptorContext(string where)
    {
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();

        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            TakePrisonerAction.Apply(playerParty.Party, targetHero);
            if (where == "settlement")
                playerParty.CurrentSettlement = settlement;
        });
        PumpClients();

        try
        {
            if (where == "location")
            {
                var location = ObjectHelper.SkipConstructor<Location>();
                client.Call(() =>
                    Assert.True(client.ObjectManager.AddExisting($"prisoner-talk-{Guid.NewGuid():N}", location)));
                var campaignMission = new Mock<ICampaignMission>();
                campaignMission.SetupGet(value => value.Location).Returns(location);
                client.CampaignMissionContext = campaignMission.Object;
            }

            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
                // PartyBelongedToAsPrisoner replicates here, but this environment drops the ChangeState broadcast.
                targetHero._heroState = Hero.CharacterStates.Prisoner;
                Assert.Same(playerParty.Party, targetHero.PartyBelongedToAsPrisoner);
                Assert.Null(targetHero.PartyBelongedTo);
                if (where == "settlement")
                    Assert.Same(playerParty.CurrentSettlement, targetHero.CurrentSettlement);
                if (where == "location")
                    Assert.NotNull(CampaignMission.Current?.Location);

                // conversation_leave_faction_barter_consequence passes PartyBelongedTo?.Party, null here.
                var barter = new BarterData(playerHero, targetHero, playerParty.Party, null, null);
                Assert.True(client.Resolve<IBarterConversationContextResolver>().TryGetConversationContext(
                    barter, out var context, out var contextId));
                Assert.Equal(PeaceConversationContext.PlayerPartyPrisoner, context);
                Assert.Equal(player.PartyId, contextId);
            });
        }
        finally
        {
            client.CampaignMissionContext = null!;
        }
    }

    /// <summary>
    /// Peace with a held lord sends the captor context and waits for the server even if the lord is freed.
    /// </summary>
    [Fact]
    public void PeaceBarter_PrisonerHeldByPlayerParty_SendsCaptorContextAndWaitsForServerAnswer()
    {
        var client = Clients.First();
        var router = Server.Resolve<TestNetworkRouter>();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            TakePrisonerAction.Apply(playerParty.Party, targetHero);
        });
        PumpClients();
        client.NetworkSentMessages.Clear();
        // Held so this fixture's server answer cannot clear the offer before the lord is released.
        router.PauseLink(client.NetPeer, Server.NetPeer);

        try
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
                // PartyBelongedToAsPrisoner replicates here, but this environment drops the ChangeState broadcast.
                targetHero._heroState = Hero.CharacterStates.Prisoner;

                var barter = new BarterData(playerHero, targetHero, playerParty.Party, null, null);
                var peace = new PeaceBarterable(targetHero, playerHero.MapFaction, targetHero.MapFaction, CampaignTime.Years(1f));
                barter.AddBarterable<OtherBarterGroup>(peace, true);
                peace.SetIsOffered(true);

                BarterManager.Instance.ApplyAndFinalizePlayerBarter(playerHero, targetHero, barter);
                var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestPeaceBarter>());
                Assert.Equal((int)PeaceConversationContext.PlayerPartyPrisoner, request.Context);
                Assert.Equal(player.PartyId, request.ContextId);

                using (new AllowedThread())
                {
                    targetHero.PartyBelongedToAsPrisoner = null;
                    targetHero._heroState = Hero.CharacterStates.Active;
                }

                BarterManager.Instance.LastBarterIsAccepted = false;
                BarterManager.Instance.ApplyAndFinalizePlayerBarter(playerHero, targetHero, barter);
                Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestPeaceBarter>());
                Assert.False(BarterManager.Instance.LastBarterIsAccepted);

                PeaceBarterPatch.CompleteRequest(
                    new NetworkPeaceBarterResult(request.ContextId, accepted: true, playerGold: 500, requestId: request.RequestId),
                    client.Resolve<IBarterClientPresentation>());
                Assert.True(BarterManager.Instance.LastBarterIsAccepted);
            });
        }
        finally
        {
            client.Call(() =>
            {
                PeaceBarterPatch.ClearPendingRequest();
                BarterManager.Instance.LastBarterIsAccepted = false;
            });
        }
    }

    /// <summary>
    /// A settlement-menu conversation can recruit a lord held in the dungeon or by a vassal's party
    /// in the player's town. The lord's release replicates once his clan joins.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void JoinKingdomBarter_PrisonerAtPlayerOwnedTown_ReleasesOnServerAndClients(bool heldInDungeon)
    {
        var client = Clients.First();
        var fixture = CreateDefectionFixture(client);
        var vassalCaptor = CreatePartyWithRegisteredLeader();
        var settlementId = CreateTownOwnedBy(fixture.PlayerHeroId);

        using var nativeState = new NativeHeroStateScope();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(fixture.PlayerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(vassalCaptor.MobilePartyId, out var captorParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(fixture.DestinationKingdomId, out var destination));

            new PrisonerReleaseCampaignBehavior().RegisterEvents();
            playerParty.CurrentSettlement = settlement;
            if (heldInDungeon)
            {
                TakePrisonerAction.Apply(settlement.Party, targetHero);
            }
            else
            {
                using (new AllowedThread())
                {
                    captorParty.LeaderHero.Clan._kingdom = destination;
                    destination._clans.Add(captorParty.LeaderHero.Clan);
                }

                captorParty.CurrentSettlement = settlement;
                TakePrisonerAction.Apply(captorParty.Party, targetHero);
            }

            Assert.True(targetHero.IsPrisoner);
            Assert.Same(settlement, targetHero.CurrentSettlement);
        });

        PumpClients();
        foreach (var observer in Clients)
        {
            observer.Call(() =>
                Assert.True(observer.GetRegisteredObject<Hero>(fixture.TargetHeroId).IsPrisoner));
        }

        var harmony = AcceptEveryDefectionOffer(scoreFiefsAsZero: true);
        try
        {
            var result = SendDefectionBarter(client, fixture, PeaceConversationContext.Settlement, settlementId);

            Assert.True(result.Accepted, result.Reason);
            AssertDefection(fixture, defected: true);
            foreach (var instance in Clients.Append(Server))
            {
                instance.Call(() =>
                {
                    var lord = instance.GetRegisteredObject<Hero>(fixture.TargetHeroId);
                    var captor = heldInDungeon
                        ? instance.GetRegisteredObject<Settlement>(settlementId).Party
                        : instance.GetRegisteredObject<MobileParty>(vassalCaptor.MobilePartyId).Party;
                    Assert.Equal(Hero.CharacterStates.Released, lord.HeroState);
                    Assert.False(captor.PrisonRoster.Contains(lord.CharacterObject));
                });
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }

        Server.PumpGameThread();
    }

    /// <summary>
    /// The screenshot case: a lord held by the player's own party, talked to away from any settlement.
    /// The barter has no OtherParty, so the item and prisoner behaviors source nothing and only the
    /// heroes' gold is on the table. Vanilla's release frees him from the player's war party once his
    /// clan joins.
    /// </summary>
    [Fact]
    public void JoinKingdomBarter_PrisonerHeldByPlayerParty_IsAcceptedAndReleased()
    {
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 50;
        const int offeredGold = 100_000;
        var client = Clients.First();
        var fixture = CreateDefectionFixture(client);
        BarterData? serverBarter = null;
        AddCampaignTowns();

        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            new ItemBarterBehavior().RegisterEvents();
            new SetPrisonerFreeBarterBehavior().RegisterEvents();
            new TransferPrisonerBarterBehavior().RegisterEvents();
            new PrisonerReleaseCampaignBehavior().RegisterEvents();
            CampaignEvents.BarterablesRequested.AddNonSerializedListener(this, barter => serverBarter = barter);
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.PlayerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(fixture.PlayerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));

            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            TakePrisonerAction.Apply(playerParty.Party, targetHero);

            Assert.Null(playerParty.CurrentSettlement);
            Assert.Null(targetHero.PartyBelongedTo);
        });

        var harmony = AcceptEveryDefectionOffer();
        try
        {
            var result = SendDefectionBarter(
                client,
                fixture,
                PeaceConversationContext.PlayerPartyPrisoner,
                fixture.PlayerPartyId,
                terms: new[]
                {
                    new PeaceBarterTerm(PeaceBarterTermType.Gold, fixture.PlayerHeroId, null, null, true, offeredGold),
                });

            Assert.True(result.Accepted, result.Reason);
            Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
            Assert.NotNull(serverBarter);
            Assert.Null(serverBarter!.OtherParty);
            Assert.All(serverBarter.GetBarterables(), barterable => Assert.True(
                barterable is GoldBarterable || barterable is JoinKingdomAsClanBarterable,
                barterable.GetType().Name));
            AssertDefection(fixture, defected: true);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(fixture.PlayerMobilePartyId, out var playerParty));
                Assert.Equal(initialTargetGold + offeredGold, targetHero.Gold);
                Assert.False(playerParty.PrisonRoster.Contains(targetHero.CharacterObject));
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }

        Server.PumpGameThread();
    }

    public enum PrisonerRecruitGuard
    {
        AiCaptorInForeignSettlement,
        CaptorPartyClaimedAsOwn,
        GenericBarter,
        VassalRecruiter,
        NonLeaderClanmate,
        RulingClanPrisoner,
    }

    /// <summary>
    /// The server mirrors vanilla's prisoner condition, so a client that skips it cannot recruit a
    /// lord vanilla would never offer.
    /// </summary>
    [Theory]
    [InlineData(PrisonerRecruitGuard.AiCaptorInForeignSettlement, "prisoners you hold")]
    [InlineData(PrisonerRecruitGuard.CaptorPartyClaimedAsOwn, "prisoners you hold")]
    [InlineData(PrisonerRecruitGuard.GenericBarter, "only be offered to join")]
    [InlineData(PrisonerRecruitGuard.VassalRecruiter, "Only a kingdom leader")]
    [InlineData(PrisonerRecruitGuard.NonLeaderClanmate, "Only a kingdom leader")]
    [InlineData(PrisonerRecruitGuard.RulingClanPrisoner, "ruling clan")]
    public void JoinKingdomBarter_PrisonerRecruitGuards_AreRejected(PrisonerRecruitGuard guard, string expectedReason)
    {
        var client = Clients.First();
        var fixture = CreateDefectionFixture(
            client,
            guard == PrisonerRecruitGuard.VassalRecruiter
                ? RecruiterRole.Vassal
                : guard == PrisonerRecruitGuard.NonLeaderClanmate
                    ? RecruiterRole.NonLeaderClanmate
                    : RecruiterRole.KingdomLeader,
            targetOrigin: guard == PrisonerRecruitGuard.RulingClanPrisoner
                ? TargetOrigin.RulesOrigin
                : TargetOrigin.ServesOriginRuler);
        var aiCaptor = CreatePartyWithRegisteredLeader();
        var captorInSettlement = guard is PrisonerRecruitGuard.AiCaptorInForeignSettlement or PrisonerRecruitGuard.CaptorPartyClaimedAsOwn;
        // A town the player owns, so only the own-party check refuses the captor's party id.
        var settlementId = CreateTownOwnedBy(
            guard == PrisonerRecruitGuard.CaptorPartyClaimedAsOwn ? fixture.PlayerHeroId : aiCaptor.HeroId);
        var context = PeaceConversationContext.PlayerPartyPrisoner;
        var contextId = fixture.PlayerPartyId;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(fixture.PlayerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(aiCaptor.MobilePartyId, out var captorParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            if (captorInSettlement)
            {
                playerParty.CurrentSettlement = settlement;
                captorParty.CurrentSettlement = settlement;
                TakePrisonerAction.Apply(captorParty.Party, targetHero);
            }
            else
            {
                TakePrisonerAction.Apply(playerParty.Party, targetHero);
            }
        });
        if (guard == PrisonerRecruitGuard.AiCaptorInForeignSettlement)
        {
            context = PeaceConversationContext.Settlement;
            contextId = settlementId;
        }
        else if (guard == PrisonerRecruitGuard.CaptorPartyClaimedAsOwn)
        {
            contextId = aiCaptor.PartyId;
        }

        var result = SendDefectionBarter(
            client,
            fixture,
            context,
            contextId,
            guard == PrisonerRecruitGuard.GenericBarter ? LordBarterKind.Generic : LordBarterKind.JoinKingdomAsClan);

        Assert.False(result.Accepted);
        Assert.Contains(expectedReason, result.Reason);
        AssertDefection(fixture, defected: false);

        Server.PumpGameThread();
    }

    public enum PrisonerTalk
    {
        HeldByPlayerParty,
        DungeonSettlementMenu,
        DungeonLocation,
    }

    public enum PrisonerRecruiterBattle
    {
        EndsBeforeOffer,
        StartsBeforeOffer,
    }

    /// <summary>
    /// The requester's battle refuses a prisoner in every context, both when the barter is authorized
    /// and on Offer, so a siege assault that starts during a dungeon barter refuses it too.
    /// </summary>
    [Theory]
    [InlineData(PrisonerTalk.HeldByPlayerParty, PrisonerRecruiterBattle.EndsBeforeOffer, "The lord barter is no longer authorized.")]
    [InlineData(PrisonerTalk.HeldByPlayerParty, PrisonerRecruiterBattle.StartsBeforeOffer, "Your party is in a battle.")]
    [InlineData(PrisonerTalk.DungeonSettlementMenu, PrisonerRecruiterBattle.EndsBeforeOffer, "The lord barter is no longer authorized.")]
    [InlineData(PrisonerTalk.DungeonSettlementMenu, PrisonerRecruiterBattle.StartsBeforeOffer, "Your party is in a battle.")]
    [InlineData(PrisonerTalk.DungeonLocation, PrisonerRecruiterBattle.EndsBeforeOffer, "The lord barter is no longer authorized.")]
    [InlineData(PrisonerTalk.DungeonLocation, PrisonerRecruiterBattle.StartsBeforeOffer, "Your party is in a battle.")]
    public void JoinKingdomBarter_PrisonerRecruiterInBattle_IsRejected(
        PrisonerTalk talk, PrisonerRecruiterBattle battleTiming, string expectedReason)
    {
        const string locationId = "e2e_prisoner_siege_dungeon";
        const int initialPlayerGold = 1_000_000;
        const int initialTargetGold = 50;
        var client = Clients.First();
        var fixture = CreateDefectionFixture(client);
        var settlementId = CreateTownOwnedBy(fixture.PlayerHeroId);
        var mapEvent = CreateServerMapEvent();
        var tracker = Server.Resolve<LocationConversationTracker>();
        var inDungeon = talk != PrisonerTalk.HeldByPlayerParty;
        var (context, contextId) = talk switch
        {
            PrisonerTalk.DungeonSettlementMenu => (PeaceConversationContext.Settlement, settlementId),
            PrisonerTalk.DungeonLocation => (PeaceConversationContext.Location, locationId),
            _ => (PeaceConversationContext.PlayerPartyPrisoner, fixture.PlayerPartyId),
        };

        // In the dungeon the battle is a siege assault on the player's own town, defended from inside.
        void SetRecruiterInBattle(bool inBattle) => Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(fixture.PlayerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEvent.MapEventId, out var battle));
            var side = inDungeon ? battle.DefenderSide : battle.AttackerSide;
            playerParty.Party._mapEventSide = inBattle ? side : null;
            Assert.Equal(inBattle, playerParty.MapEvent != null);
        });

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.PlayerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(fixture.PlayerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEvent.MapEventId, out var battle));

            new GoldBarterBehavior().RegisterEvents();
            new PrisonerReleaseCampaignBehavior().RegisterEvents();
            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = initialTargetGold;
            if (inDungeon)
            {
                playerParty.CurrentSettlement = settlement;
                TakePrisonerAction.Apply(settlement.Party, targetHero);
                battle.SetBattleType(MapEvent.BattleTypes.Siege);
                battle.SetMapEventSettlement(settlement);
            }
            else
            {
                TakePrisonerAction.Apply(playerParty.Party, targetHero);
            }

            if (talk == PrisonerTalk.DungeonLocation)
            {
                Assert.True(Server.ObjectManager.TryGetId(playerHero.CharacterObject, out var playerCharacterId));
                Assert.True(Server.ObjectManager.TryGetId(targetHero.CharacterObject, out var targetCharacterId));
                Assert.True(tracker.TryBeginEngagement(
                    client.NetPeer,
                    LocationConversationTracker.ComposeKey(locationId, playerCharacterId),
                    LocationConversationTracker.ComposeKey(locationId, targetCharacterId)));
            }
        });

        var harmony = AcceptEveryDefectionOffer(scoreFiefsAsZero: true);
        try
        {
            if (battleTiming == PrisonerRecruiterBattle.EndsBeforeOffer)
                SetRecruiterInBattle(true);

            var result = SendDefectionBarter(
                client,
                fixture,
                context,
                contextId,
                betweenAuthorizationAndRequest: () =>
                    SetRecruiterInBattle(battleTiming == PrisonerRecruiterBattle.StartsBeforeOffer),
                terms: new[]
                {
                    new PeaceBarterTerm(PeaceBarterTermType.Gold, fixture.PlayerHeroId, null, null, true, 100_000),
                });

            Assert.False(result.Accepted);
            Assert.Equal(expectedReason, result.Reason);
            Assert.Equal(initialPlayerGold, result.PlayerGold);
            AssertDefection(fixture, defected: false);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.PlayerHeroId, out var playerHero));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(fixture.PlayerMobilePartyId, out var playerParty));
                Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
                Assert.Equal(initialPlayerGold, playerHero.Gold);
                Assert.Equal(initialTargetGold, targetHero.Gold);
                Assert.Same(inDungeon ? settlement.Party : playerParty.Party, targetHero.PartyBelongedToAsPrisoner);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            SetRecruiterInBattle(false);
            Server.Call(() => tracker.TryEndEngagement(client.NetPeer, out _));
        }

        Server.PumpGameThread();
    }

    public enum PrisonerLocationTalk
    {
        DungeonWithPlayerInside,
        DungeonWithPlayerOutside,
        CaptorOnTheMap,
        HoldEnded,
    }

    /// <summary>
    /// A prisoner talk in a location mission. The location hold names no settlement, so the server also
    /// needs the requester's party in the lord's settlement, which vanilla's talk implies.
    /// </summary>
    [Theory]
    [InlineData(PrisonerLocationTalk.DungeonWithPlayerInside, null)]
    [InlineData(PrisonerLocationTalk.DungeonWithPlayerOutside, "You can only recruit prisoners you hold.")]
    [InlineData(PrisonerLocationTalk.CaptorOnTheMap, "You can only recruit prisoners you hold.")]
    [InlineData(PrisonerLocationTalk.HoldEnded, "The lord location conversation is no longer active.")]
    public void JoinKingdomBarter_PrisonerLocationTalk_NeedsThePlayerInTheLordsSettlement(
        PrisonerLocationTalk talk, string? expectedReason)
    {
        const string locationId = "e2e_prisoner_dungeon";
        var client = Clients.First();
        var fixture = CreateDefectionFixture(client);
        var aiCaptor = CreatePartyWithRegisteredLeader();
        var settlementId = CreateTownOwnedBy(fixture.PlayerHeroId);
        var tracker = Server.Resolve<LocationConversationTracker>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.PlayerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(fixture.PlayerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(aiCaptor.MobilePartyId, out var captorParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetId(playerHero.CharacterObject, out var playerCharacterId));
            Assert.True(Server.ObjectManager.TryGetId(targetHero.CharacterObject, out var targetCharacterId));

            new PrisonerReleaseCampaignBehavior().RegisterEvents();
            TakePrisonerAction.Apply(
                talk == PrisonerLocationTalk.CaptorOnTheMap ? captorParty.Party : settlement.Party,
                targetHero);
            if (talk is PrisonerLocationTalk.DungeonWithPlayerInside or PrisonerLocationTalk.HoldEnded)
                playerParty.CurrentSettlement = settlement;
            if (talk != PrisonerLocationTalk.HoldEnded)
            {
                Assert.True(tracker.TryBeginEngagement(
                    client.NetPeer,
                    LocationConversationTracker.ComposeKey(locationId, playerCharacterId),
                    LocationConversationTracker.ComposeKey(locationId, targetCharacterId)));
            }
        });

        var harmony = AcceptEveryDefectionOffer(scoreFiefsAsZero: true);
        try
        {
            var result = SendDefectionBarter(client, fixture, PeaceConversationContext.Location, locationId);

            if (expectedReason == null)
            {
                Assert.True(result.Accepted, result.Reason);
            }
            else
            {
                Assert.False(result.Accepted);
                Assert.Equal(expectedReason, result.Reason);
            }

            AssertDefection(fixture, defected: expectedReason == null);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            Server.Call(() => tracker.TryEndEngagement(client.NetPeer, out _));
        }

        Server.PumpGameThread();
    }

    /// <summary>
    /// The request re-runs the custody check, so a lord who escaped or was ransomed after the barter
    /// opened cannot be recruited from the stale screen.
    /// </summary>
    [Fact]
    public void JoinKingdomBarter_PrisonerReleasedBeforeRequest_IsRejected()
    {
        var client = Clients.First();
        var fixture = CreateDefectionFixture(client);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(fixture.PlayerMobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
            TakePrisonerAction.Apply(playerParty.Party, targetHero);
        });

        var result = SendDefectionBarter(
            client,
            fixture,
            PeaceConversationContext.PlayerPartyPrisoner,
            fixture.PlayerPartyId,
            betweenAuthorizationAndRequest: () => Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
                EndCaptivityAction.ApplyByEscape(targetHero);
                Assert.False(targetHero.IsPrisoner);
            }));

        Assert.False(result.Accepted);
        Assert.Contains("prisoners you hold", result.Reason);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(fixture.OriginKingdomId, out var originKingdom));
            Assert.Same(originKingdom, targetHero.Clan.Kingdom);
        });

        Server.PumpGameThread();
    }

    public enum MapPartyRefusal
    {
        PlayerPartyInBattle,
        LordPartyInBattle,
        HoldEnded,
        HoldOnAnotherLordParty,
        HoldFromAnotherParty,
    }

    /// <summary>
    /// A refused map-party barter names the check that failed, instead of the "no longer active" text
    /// every map-party refusal shared.
    /// </summary>
    [Theory]
    [InlineData(MapPartyRefusal.PlayerPartyInBattle, "Your party is in a battle.")]
    [InlineData(MapPartyRefusal.LordPartyInBattle, "The lord's party is in a battle.")]
    [InlineData(MapPartyRefusal.HoldEnded, "The conversation hold on the lord's party ended or belongs to another party.")]
    [InlineData(MapPartyRefusal.HoldOnAnotherLordParty, "The conversation hold on the lord's party ended or belongs to another party.")]
    [InlineData(MapPartyRefusal.HoldFromAnotherParty, "The conversation hold on the lord's party ended or belongs to another party.")]
    public void MapPartyBarter_Refused_ReportsWhichCheckFailed(MapPartyRefusal refusal, string expectedReason)
    {
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var other = CreatePartyWithRegisteredLeader();
        var mapEvent = refusal is MapPartyRefusal.PlayerPartyInBattle or MapPartyRefusal.LordPartyInBattle
            ? CreateServerMapEvent()
            : null;
        var tracker = Server.Resolve<ConversationPartyTracker>();
        var requestId = Guid.NewGuid().ToString("N");

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));
            Assert.True(ConversationPartyHold.TryEngage(
                tracker,
                client.NetPeer,
                player.PartyId,
                targetParty,
                target.PartyId,
                engagerIsDefender: true));
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
            requestId, target.HeroId, PeaceConversationContext.MapParty, target.PartyId, LordBarterKind.Generic)));
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(other.MobilePartyId, out var otherParty));
            MapEvent? battle = null;
            if (mapEvent != null)
                Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEvent.MapEventId, out battle));

            switch (refusal)
            {
                case MapPartyRefusal.PlayerPartyInBattle:
                    playerParty.Party._mapEventSide = battle!.AttackerSide;
                    break;
                case MapPartyRefusal.LordPartyInBattle:
                    targetParty.Party._mapEventSide = battle!.DefenderSide;
                    break;
                case MapPartyRefusal.HoldEnded:
                    ConversationPartyHold.EndEngagement(tracker, client.NetPeer);
                    break;
                case MapPartyRefusal.HoldOnAnotherLordParty:
                    ConversationPartyHold.EndEngagement(tracker, client.NetPeer);
                    Assert.True(ConversationPartyHold.TryEngage(
                        tracker, client.NetPeer, player.PartyId, otherParty, other.PartyId, engagerIsDefender: true));
                    break;
                case MapPartyRefusal.HoldFromAnotherParty:
                    Assert.True(ConversationPartyHold.TryEngage(
                        tracker, client.NetPeer, other.PartyId, targetParty, target.PartyId, engagerIsDefender: true));
                    break;
            }
        });
        Server.NetworkSentMessages.Clear();

        try
        {
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
                target.HeroId,
                PeaceConversationContext.MapParty,
                target.PartyId,
                LordBarterKind.Generic,
                Array.Empty<PeaceBarterTerm>(),
                requestId)));
            TestEnvironment.FlushCoalescer();

            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
            Assert.False(result.Accepted);
            Assert.Equal(expectedReason, result.Reason);
        }
        finally
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));
                playerParty.Party._mapEventSide = null;
                targetParty.Party._mapEventSide = null;
                ConversationPartyHold.EndEngagement(tracker, client.NetPeer);
            });
        }

        Server.PumpGameThread();
    }

    /// <summary>
    /// Vanilla's army menu talks to an attached member while the Coop conversation hold stays on the
    /// army leader's party. That hold covers a barter with the member, but not once the member has
    /// left the leader.
    /// </summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "The conversation hold on the lord's party ended or belongs to another party.")]
    public void MapPartyBarter_WithArmyMember_IsCoveredByTheLeaderHoldOnlyWhileAttached(
        bool memberStaysAttached, string? expectedReason)
    {
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var leader = CreatePartyWithRegisteredLeader();
        var member = CreatePartyWithRegisteredLeader();
        var tracker = Server.Resolve<ConversationPartyTracker>();
        var requestId = Guid.NewGuid().ToString("N");

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leader.MobilePartyId, out var leaderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(member.MobilePartyId, out var memberParty));
            memberParty.Army = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), leaderParty, Army.ArmyTypes.Patrolling);
            memberParty.AttachedTo = leaderParty;
            Assert.True(ConversationPartyHold.TryEngage(
                tracker, client.NetPeer, player.PartyId, leaderParty, leader.PartyId, engagerIsDefender: false));
            if (!memberStaysAttached) memberParty.AttachedTo = null;
        });

        try
        {
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
                requestId, member.HeroId, PeaceConversationContext.MapParty, member.PartyId, LordBarterKind.Generic)));
            Server.NetworkSentMessages.Clear();
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
                member.HeroId,
                PeaceConversationContext.MapParty,
                member.PartyId,
                LordBarterKind.Generic,
                Array.Empty<PeaceBarterTerm>(),
                requestId)));
            TestEnvironment.FlushCoalescer();

            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
            Assert.Equal(memberStaysAttached, result.Accepted);
            Assert.Equal(expectedReason, result.Reason);
        }
        finally
        {
            Server.Call(() => ConversationPartyHold.EndEngagement(tracker, client.NetPeer));
        }

        Server.PumpGameThread();
    }

    [Fact]
    public void MapPartyBarter_WithArmyMember_PlayerHoldingTheMemberGetsTheBarterAndTheLeaderHoldersLeftoverOfferIsRefused()
    {
        const int initialPlayerGold = 1_000_000;
        const int offeredGold = 100_000;
        const int initialMemberGold = 50;
        var clientOne = Clients.First();
        var clientTwo = Clients.Skip(1).First();
        var playerOne = CreatePartyWithRegisteredLeader();
        var playerTwo = CreatePartyWithRegisteredLeader();
        var leader = CreatePartyWithRegisteredLeader();
        var member = CreatePartyWithRegisteredLeader();
        var tracker = Server.Resolve<ConversationPartyTracker>();
        var requestOne = Guid.NewGuid().ToString("N");
        var requestTwo = Guid.NewGuid().ToString("N");

        NetworkLordBarterResult RequestMemberBarter(EnvironmentInstance client, string requestId, PeaceBarterTerm[] terms)
        {
            Server.NetworkSentMessages.Clear();
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
                member.HeroId, PeaceConversationContext.MapParty, member.PartyId, LordBarterKind.Generic, terms, requestId)));
            TestEnvironment.FlushCoalescer();
            return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
        }

        RegisterPlayer(clientOne, playerOne.HeroId, playerOne.MobilePartyId, "PlayerOne");
        RegisterPlayer(clientTwo, playerTwo.HeroId, playerTwo.MobilePartyId, "PlayerTwo");
        SetMainHero(playerTwo.HeroId);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerTwo.HeroId, out var heroTwo));
            heroTwo.Gold = initialPlayerGold;
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerOne.HeroId, out var heroOne));
            heroOne.Gold = 0;
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(member.HeroId, out var memberHero));
            memberHero.Gold = initialMemberGold;
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leader.MobilePartyId, out var leaderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(member.MobilePartyId, out var memberParty));
            memberParty.Army = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), leaderParty, Army.ArmyTypes.Patrolling);
            memberParty.AttachedTo = leaderParty;
            Assert.True(ConversationPartyHold.TryEngage(
                tracker, clientOne.NetPeer, playerOne.PartyId, leaderParty, leader.PartyId, engagerIsDefender: false));
        });

        try
        {
            clientOne.Call(() => clientOne.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
                requestOne, member.HeroId, PeaceConversationContext.MapParty, member.PartyId, LordBarterKind.Generic)));
            // Player one cannot afford this, so a term refusal (not a missing authorization) proves the authorization was stored
            var unaffordable = RequestMemberBarter(clientOne, requestOne,
                new[] { new PeaceBarterTerm(PeaceBarterTermType.Gold, playerOne.HeroId, null, null, true, offeredGold) });
            Assert.False(unaffordable.Accepted);
            Assert.Equal(requestOne, unaffordable.RequestId);
            Assert.Equal("The lord barter no longer matches the server's available terms.", unaffordable.Reason);
            Server.Call(() =>
            {
                // Models a request that targeted the member before it attached: vanilla targets the leader once the
                // member is attached, but the server engages the party the request names
                Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(member.MobilePartyId, out var memberParty));
                Assert.True(ConversationPartyHold.TryEngage(
                    tracker, clientTwo.NetPeer, playerTwo.PartyId, memberParty, member.PartyId, engagerIsDefender: false));
            });

            // Player one's leader-hold reservation no longer blocks the lord once player two holds the member.
            clientTwo.Call(() => clientTwo.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
                requestTwo, member.HeroId, PeaceConversationContext.MapParty, member.PartyId, LordBarterKind.Generic)));
            var result = RequestMemberBarter(clientTwo, requestTwo,
                new[] { new PeaceBarterTerm(PeaceBarterTermType.Gold, playerTwo.HeroId, null, null, true, offeredGold) });
            Assert.Null(result.Reason);
            Assert.True(result.Accepted);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerTwo.HeroId, out var heroTwo));
                Assert.Equal(initialPlayerGold - offeredGold, heroTwo.Gold);
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(member.HeroId, out var memberHero));
                Assert.Equal(initialMemberGold + offeredGold, memberHero.Gold);
            });

            var leftoverResult = RequestMemberBarter(clientOne, requestOne, Array.Empty<PeaceBarterTerm>());
            Assert.False(leftoverResult.Accepted);
            Assert.Equal("The conversation hold on the lord's party ended or belongs to another party.", leftoverResult.Reason);
        }
        finally
        {
            Server.Call(() =>
            {
                ConversationPartyHold.EndEngagement(tracker, clientOne.NetPeer);
                ConversationPartyHold.EndEngagement(tracker, clientTwo.NetPeer);
            });
        }

        Server.PumpGameThread();
    }

    public enum UnsendableLordBarter
    {
        UnresolvedContext,
        LordWithoutId,
        KingdomWithoutId,
        ItemWithoutId,
        FiefWithoutId,
        ReleasedPrisonerWithoutId,
        TransferredPrisonerWithoutId,
        UnsupportedTerm,
    }

    /// <summary>
    /// A lord barter the client can't send says why on Offer in plain words, never a type name, and
    /// no barter request is sent.
    /// </summary>
    [Theory]
    [InlineData(UnsendableLordBarter.UnresolvedContext, "The conversation with this lord could not be identified.")]
    [InlineData(UnsendableLordBarter.LordWithoutId, "This lord could not be identified.")]
    [InlineData(UnsendableLordBarter.KingdomWithoutId, "The kingdom this lord would join could not be identified.")]
    [InlineData(UnsendableLordBarter.ItemWithoutId, "The offered item cannot be sent.")]
    [InlineData(UnsendableLordBarter.FiefWithoutId, "The offered fief cannot be sent.")]
    [InlineData(UnsendableLordBarter.ReleasedPrisonerWithoutId, "The offered prisoner cannot be sent.")]
    [InlineData(UnsendableLordBarter.TransferredPrisonerWithoutId, "The offered prisoner cannot be sent.")]
    [InlineData(UnsendableLordBarter.UnsupportedTerm, "The offered term cannot be sent.")]
    public void LordBarter_ClientCannotSend_OfferSaysWhy(UnsendableLordBarter failure, string expectedReason)
    {
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var harmony = new Harmony($"e2e.lord-barter-unsendable.{Guid.NewGuid():N}");

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        client.NetworkSentMessages.Clear();
        shownMessages.Clear();
        harmony.Patch(
            AccessTools.Method(typeof(InformationManager), nameof(InformationManager.DisplayMessage)),
            prefix: new HarmonyMethod(typeof(LordBarterSyncTests), nameof(CaptureShownMessage)));

        try
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));

                var barter = CreateUnsendableBarter(failure, playerHero, playerParty.Party, targetHero, targetParty.Party);
                LordBarterPatch.BeginPlayerBarterPostfix(barter);
                Assert.False(LordBarterPatch.ApplyAndFinalizePlayerBarterPrefix(playerHero, barter));
            });

            Assert.Equal($"Unable to send the lord barter to the server. {expectedReason}", Assert.Single(shownMessages));
            Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkRequestLordBarter>());
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            client.Call(LordBarterPatch.ClearPendingRequest);
            shownMessages.Clear();
        }
    }

    /// <summary>
    /// Vanilla lists a side's gold even when that side has none, and its amount is capped at the
    /// owner's gold, so clicking it offers 0 gold. That term changes nothing, so the offer is still
    /// sent without it, and the server accepts it.
    /// </summary>
    [Fact]
    public void LordBarter_GoldOfferedAtZero_IsSentWithoutItAndAccepted()
    {
        const int initialPlayerGold = 1000;
        const int offeredGold = 500;
        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var tracker = Server.Resolve<ConversationPartyTracker>();
        var harmony = new Harmony($"e2e.lord-barter-zero-gold.{Guid.NewGuid():N}");

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));
            playerHero.Gold = initialPlayerGold;
            targetHero.Gold = 0;
            Assert.True(ConversationPartyHold.TryEngage(
                tracker, client.NetPeer, player.PartyId, targetParty, target.PartyId, engagerIsDefender: true));
        });
        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();
        shownMessages.Clear();
        harmony.Patch(
            AccessTools.Method(typeof(InformationManager), nameof(InformationManager.DisplayMessage)),
            prefix: new HarmonyMethod(typeof(LordBarterSyncTests), nameof(CaptureShownMessage)));

        try
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(target.MobilePartyId, out var targetParty));

                var barter = new BarterData(playerHero, targetHero, playerParty.Party, targetParty.Party, null);
                barter.AddBarterGroup(new GoldBarterGroup());
                // CurrentAmount = 1 is what BarterItemVM sets on every listed barterable.
                var playerGold = new GoldBarterable(playerHero, targetHero, playerParty.Party, targetParty.Party, initialPlayerGold) { CurrentAmount = offeredGold };
                var lordGold = new GoldBarterable(targetHero, playerHero, targetParty.Party, playerParty.Party, 0) { CurrentAmount = 1 };
                Assert.Equal(0, lordGold.CurrentAmount);
                foreach (var gold in new[] { playerGold, lordGold })
                {
                    gold.SetIsOffered(true);
                    barter.AddBarterable<GoldBarterGroup>(gold);
                }

                LordBarterPatch.BeginPlayerBarterPostfix(barter);
                Assert.False(LordBarterPatch.ApplyAndFinalizePlayerBarterPrefix(playerHero, barter));
            });

            TestEnvironment.FlushCoalescer();

            var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestLordBarter>());
            var term = Assert.Single(request.Terms);
            Assert.Equal((int)PeaceBarterTermType.Gold, term.Type);
            Assert.Equal(player.HeroId, term.OwnerHeroId);
            Assert.Equal(offeredGold, term.Amount);
            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
            Assert.True(result.Accepted, result.Reason);
            Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
            Assert.Empty(shownMessages);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            client.Call(LordBarterPatch.ClearPendingRequest);
            Server.Call(() => ConversationPartyHold.EndEngagement(tracker, client.NetPeer));
            shownMessages.Clear();
        }

        Server.PumpGameThread();
    }

    private static bool CaptureShownMessage(InformationMessage message)
    {
        shownMessages.Add(message.Information);
        return false;
    }

    /// <summary>
    /// Every case but the first two resolves the map party context, so the failure comes from the
    /// offered term.
    /// </summary>
    private static BarterData CreateUnsendableBarter(
        UnsendableLordBarter failure, Hero playerHero, PartyBase playerParty, Hero targetHero, PartyBase targetParty)
    {
        if (failure == UnsendableLordBarter.UnresolvedContext)
            return new BarterData(playerHero, targetHero, playerParty, null, null);
        if (failure == UnsendableLordBarter.LordWithoutId)
            return new BarterData(playerHero, ObjectHelper.SkipConstructor<Hero>(), playerParty, targetParty, null);

        Barterable term = failure switch
        {
            UnsendableLordBarter.KingdomWithoutId =>
                new JoinKingdomAsClanBarterable(targetHero, ObjectHelper.SkipConstructor<Kingdom>(), isDefecting: true),
            UnsendableLordBarter.ItemWithoutId =>
                new ItemBarterable(
                    playerHero, targetHero, playerParty, targetParty, new ItemRosterElement(ObjectHelper.SkipConstructor<ItemObject>(), 1), 1),
            UnsendableLordBarter.FiefWithoutId =>
                new FiefBarterable(ObjectHelper.SkipConstructor<Settlement>(), playerHero, targetHero),
            UnsendableLordBarter.ReleasedPrisonerWithoutId =>
                new SetPrisonerFreeBarterable(ObjectHelper.SkipConstructor<Hero>(), playerHero, playerParty, targetHero),
            UnsendableLordBarter.TransferredPrisonerWithoutId =>
                new TransferPrisonerBarterable(ObjectHelper.SkipConstructor<Hero>(), playerHero, playerParty, targetHero, targetParty),
            UnsendableLordBarter.UnsupportedTerm =>
                new LeaveKingdomAsClanBarterable(targetHero, targetParty),
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };

        var barter = new BarterData(playerHero, targetHero, playerParty, targetParty, null);
        barter.AddBarterGroup(new DefaultsBarterGroup());
        term.CurrentAmount = 1;
        term.SetIsOffered(true);
        barter.AddBarterable<DefaultsBarterGroup>(term, false);
        return barter;
    }

    public enum RecruiterRole
    {
        KingdomLeader,
        Vassal,
        NonLeaderClanmate,
    }

    /// <summary>Describes the target clan's starting relationship with the origin kingdom.</summary>
    public enum TargetOrigin
    {
        /// <summary>The target clan serves a separate ruling clan.</summary>
        ServesOriginRuler,
        /// <summary>The target clan rules the origin kingdom.</summary>
        RulesOrigin,
        /// <summary>The target clan has no kingdom.</summary>
        Kingdomless,
    }

    private sealed record DefectionFixture(
        string PlayerHeroId,
        string PlayerMobilePartyId,
        string PlayerPartyId,
        string TargetHeroId,
        string TargetMobilePartyId,
        string TargetPartyId,
        string DestinationKingdomId,
        string? OriginKingdomId);

    /// <summary>
    /// A registered player whose clan belongs to the destination kingdom and a target with the requested
    /// origin status. Set on every instance, like JoinKingdomBarter_SynchronizesDestinationKingdomClanList_UnlessItHasMaxClansPerKingdom.
    /// </summary>
    private DefectionFixture CreateDefectionFixture(
        EnvironmentInstance client,
        RecruiterRole role = RecruiterRole.KingdomLeader,
        TargetOrigin targetOrigin = TargetOrigin.ServesOriginRuler)
    {
        var player = CreatePartyWithRegisteredLeader();
        var target = CreatePartyWithRegisteredLeader();
        var destinationRuler = CreatePartyWithRegisteredLeader();
        var originRuler = CreatePartyWithRegisteredLeader();
        var destinationKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var originKingdomId = targetOrigin == TargetOrigin.Kingdomless
            ? null
            : TestEnvironment.CreateRegisteredObject<Kingdom>();

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(target.HeroId, out var targetHero));
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(destinationRuler.HeroId, out var destinationRulerHero));
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(originRuler.HeroId, out var originRulerHero));
                Assert.True(instance.ObjectManager.TryGetObject<Kingdom>(destinationKingdomId, out var destination));
                Kingdom? origin = null;
                if (originKingdomId != null)
                    Assert.True(instance.ObjectManager.TryGetObject<Kingdom>(originKingdomId, out origin));

                using (new AllowedThread())
                {
                    var playerClan = playerHero.Clan;
                    Campaign.Current.PlayerDefaultFaction = playerClan;
                    playerClan._kingdom = destination;
                    destination._clans.Add(playerClan);
                    destination._rulingClan = playerClan;
                    if (role == RecruiterRole.Vassal)
                    {
                        destinationRulerHero.Clan._kingdom = destination;
                        destination._clans.Add(destinationRulerHero.Clan);
                        destination._rulingClan = destinationRulerHero.Clan;
                    }
                    else if (role == RecruiterRole.NonLeaderClanmate)
                    {
                        // The player's clan rules, but another member leads it.
                        playerClan._leader = destinationRulerHero;
                    }

                    switch (targetOrigin)
                    {
                        case TargetOrigin.RulesOrigin:
                            targetHero.Clan._kingdom = origin;
                            origin!._clans.Add(targetHero.Clan);
                            origin._rulingClan = targetHero.Clan;
                            break;
                        case TargetOrigin.ServesOriginRuler:
                            targetHero.Clan._kingdom = origin;
                            origin!._clans.Add(targetHero.Clan);
                            originRulerHero.Clan._kingdom = origin;
                            origin._clans.Add(originRulerHero.Clan);
                            origin._rulingClan = originRulerHero.Clan;
                            break;
                        case TargetOrigin.Kingdomless:
                            break;
                        default:
                            throw new ArgumentOutOfRangeException(nameof(targetOrigin), targetOrigin, null);
                    }
                }
            });
        }

        return new DefectionFixture(
            player.HeroId,
            player.MobilePartyId,
            player.PartyId,
            target.HeroId,
            target.MobilePartyId,
            target.PartyId,
            destinationKingdomId,
            originKingdomId);
    }

    private string CreateTownOwnedBy(string ownerHeroId)
    {
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(ownerHeroId, out var owner));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<Town>(townId, out var town));

            settlement.SetSettlementComponent(town);
            town.OwnerClan = owner.Clan;
            town.IsOwnerUnassigned = false;
            Assert.Same(owner.Clan, settlement.OwnerClan);
        });
        return settlementId;
    }

    /// <summary>
    /// ItemBarterBehavior reads the three closest towns before it checks the parties, and a real
    /// campaign always has them.
    /// </summary>
    private void AddCampaignTowns()
    {
        for (var i = 0; i < 3; i++)
        {
            var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
            var townId = TestEnvironment.CreateRegisteredObject<Town>();
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
                Assert.True(Server.ObjectManager.TryGetObject<Town>(townId, out var town));
                settlement.SetSettlementComponent(town);
                Campaign.Current._towns.Add(town);
            });
        }
    }

    private NetworkLordBarterResult SendDefectionBarter(
        EnvironmentInstance client,
        DefectionFixture fixture,
        PeaceConversationContext context,
        string contextId,
        LordBarterKind kind = LordBarterKind.JoinKingdomAsClan,
        Action? betweenAuthorizationAndRequest = null,
        PeaceBarterTerm[]? terms = null)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var targetKingdomId = kind == LordBarterKind.JoinKingdomAsClan ? fixture.DestinationKingdomId : null;

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeLordBarter(
            requestId, fixture.TargetHeroId, context, contextId, kind, targetKingdomId)));
        betweenAuthorizationAndRequest?.Invoke();
        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestLordBarter(
            fixture.TargetHeroId, context, contextId, kind, terms, requestId)));
        TestEnvironment.FlushCoalescer();

        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkLordBarterResult>());
    }

    private Harmony AcceptEveryDefectionOffer(bool scoreFiefsAsZero = false)
    {
        var harmony = new Harmony($"e2e.lord-prisoner-defection.{Guid.NewGuid():N}");
        harmony.Patch(
            AccessTools.Method(
                typeof(BarterManager),
                nameof(BarterManager.GetOfferValueForFaction),
                new[] { typeof(BarterData), typeof(IFaction) }),
            prefix: new HarmonyMethod(typeof(LordBarterSyncTests), nameof(AcceptLordDefectionOffer)));

        // Apply() prices the clan's fiefs, and a synthetic town has no distance cache to price with.
        if (scoreFiefsAsZero)
        {
            harmony.Patch(
                AccessTools.Method(
                    typeof(JoinKingdomAsClanBarterable),
                    nameof(JoinKingdomAsClanBarterable.GetUnitValueForFaction)),
                prefix: new HarmonyMethod(typeof(LordBarterSyncTests), nameof(ZeroJoinKingdomValue)));
        }

        return harmony;
    }

    private static bool ZeroJoinKingdomValue(ref int __result)
    {
        __result = 0;
        return false;
    }

    /// <summary>
    /// A defected lord is in the destination kingdom and held by no party on every instance, and not a
    /// prisoner on the server; a refused one is still held and still in his origin kingdom.
    /// </summary>
    private void AssertDefection(DefectionFixture fixture, bool defected)
    {
        PumpClients();
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(fixture.TargetHeroId, out var targetHero));
                Assert.True(instance.ObjectManager.TryGetObject<Kingdom>(
                    defected ? fixture.DestinationKingdomId : fixture.OriginKingdomId,
                    out var expectedKingdom));

                Assert.True(expectedKingdom == targetHero.Clan.Kingdom, $"{instance.GetType().Name}: {targetHero.Clan.Kingdom?.StringId}");
                if (instance == Server)
                    Assert.Equal(!defected, targetHero.IsPrisoner);
                if (defected)
                    Assert.Null(targetHero.PartyBelongedToAsPrisoner);
                else
                    Assert.NotNull(targetHero.PartyBelongedToAsPrisoner);
            });
        }
    }

    // Clients apply replicated hero state on their game thread.
    private void PumpClients()
    {
        foreach (var client in Clients)
            client.PumpGameThread();
    }

    private (string HeroId, string MobilePartyId, string PartyId) CreatePartyWithRegisteredLeader()
    {
        var mobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string heroId = null;
        string partyId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.NotNull(party.LeaderHero);
            Assert.True(Server.ObjectManager.TryGetId(party.LeaderHero, out heroId));
            Assert.True(Server.ObjectManager.TryGetId(party.Party, out partyId));
        });
        return (heroId, mobilePartyId, partyId);
    }

    private string CreateSyntheticSiegeEvent()
    {
        return TestEnvironment.CreateRegisteredObject<SiegeEvent>(new[]
        {
            AccessTools.Method(
                typeof(MobileParty),
                nameof(MobileParty.OnPartyJoinedSiegeInternal)),
            AccessTools.Method(
                typeof(BesiegerCamp),
                nameof(BesiegerCamp.InitializeSiegeEventSide)),
            AccessTools.Method(
                typeof(Settlement),
                nameof(Settlement.InitializeSiegeEventSide)),
        });
    }

    private void RegisterPlayer(EnvironmentInstance client, string heroId, string mobilePartyId)
        => RegisterPlayer(client, heroId, mobilePartyId, "PlayerOne");

    private void RegisterPlayer(EnvironmentInstance client, string heroId, string mobilePartyId, string controllerId)
    {
        client.Resolve<IControllerIdProvider>().SetControllerId(controllerId);
        RegisterAsPlayerParty(controllerId, heroId, mobilePartyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer);
    }

    private void SetMainHero(string heroId)
    {
        void Set(EnvironmentInstance instance)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                Game.Current.PlayerTroop = hero.CharacterObject;
            });
        }

        Set(Server);
        foreach (var client in Clients)
            Set(client);
    }

    private static void ObserveBarterAcceptedDispatch()
        => observedBarterAcceptedDispatches++;

    private static bool SupplySafePassageWarState(
        IFaction faction1,
        IFaction faction2,
        ref bool __result)
    {
        var playerFaction = safePassagePlayerFaction;
        var targetFaction = safePassageTargetFaction;
        var nearbyFaction = safePassageNearbyFaction;
        if (playerFaction == null || targetFaction == null || nearbyFaction == null)
            return true;

        if ((faction1 == playerFaction &&
             (faction2 == targetFaction || faction2 == nearbyFaction)) ||
            (faction2 == playerFaction &&
             (faction1 == targetFaction || faction1 == nearbyFaction)))
        {
            __result = true;
            return false;
        }

        if ((faction1 == targetFaction && faction2 == nearbyFaction) ||
            (faction1 == nearbyFaction && faction2 == targetFaction))
        {
            __result = false;
            return false;
        }

        return true;
    }
}
