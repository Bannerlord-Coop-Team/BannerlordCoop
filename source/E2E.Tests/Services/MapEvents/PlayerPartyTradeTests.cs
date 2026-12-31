using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using Coop.Core.Server.Services.Stances.Messages;
using E2E.Tests.Environment.Instance;
using GameInterface.CoopSessionData;
using GameInterface.Services.Barters;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.BloodFeuds.Interfaces;
using GameInterface.Services.BloodFeuds.Messages;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Stances.Messages;
using GameInterface.Services.TroopRosters.Data;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.ViewModelCollection.Barter;
using TaleWorlds.Core;
using TaleWorlds.Core.ImageIdentifiers;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using Xunit.Abstractions;
using TaleWorlds.ObjectSystem;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Checks barter offers and settlement of trades between players.</summary>
public partial class PlayerPartyTradeTests : PlayerPartyInteractionTestBase
{
    public PlayerPartyTradeTests(ITestOutputHelper output) : base(output) { }

    // The troop count of every stack on a barter screen built by RunOnInitiatorBarterScreen.
    private const int TroopStackSize = 5;

    [Fact]
    public void TradeProposal_AcceptedByResponder_EntersTradeActiveForBothParties()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initiatorInitialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        Server.NetworkSentMessages.Clear();
        client1.NetworkSentMessages.Clear();
        SubmitDialogOption(client1, initiatorInitialState, PlayerPartyInteractionOption.TradeProposal);

        var submittedOption = client1.NetworkSentMessages.GetMessages<NetworkSubmitPlayerPartyInteractionOption>().Single();
        Assert.Equal(sessionId, submittedOption.SessionId);
        Assert.Equal(initiatorPartyId, submittedOption.PartyId);
        Assert.Equal(PlayerPartyInteractionOption.TradeProposal, submittedOption.Option);

        var proposalStates = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().ToArray();
        Assert.Contains(proposalStates, s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.WaitingForResponse &&
            s.Proposal == PlayerPartyInteractionProposal.Trade);
        var responderState = Assert.Single(proposalStates, s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.ProposalPending &&
            s.Proposal == PlayerPartyInteractionProposal.Trade &&
            s.Options.Contains(PlayerPartyInteractionOption.AcceptProposal));
        client2.SimulateMessage(Server.NetPeer, responderState);
        client2.Call(() =>
        {
            Assert.Equal(sessionId, PlayerPartyInteractionDialogState.SessionId);
            Assert.Equal(responderPartyId, PlayerPartyInteractionDialogState.PartyId);
            Assert.Equal(PlayerPartyInteractionPhase.ProposalPending, PlayerPartyInteractionDialogState.Phase);
            Assert.Equal(PlayerPartyInteractionProposal.Trade, PlayerPartyInteractionDialogState.Proposal);
            Assert.Equal("I have a proposal that may benefit us both.", PlayerPartyInteractionDialogState.GetDialogText());
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.AcceptProposal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.DeclineProposal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
        });

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var tradeStates = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().ToArray();
        Assert.Contains(tradeStates, s => s.PartyId == initiatorPartyId && s.Phase == PlayerPartyInteractionPhase.TradeActive);
        Assert.Contains(tradeStates, s => s.PartyId == responderPartyId && s.Phase == PlayerPartyInteractionPhase.TradeActive);
    }

    [Fact]
    public void TradeBarterData_IncludesPartyItemRosterBarterables()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var initiatorItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var responderItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var initiatorTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(initiatorItemId, out var initiatorItem));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(responderItemId, out var responderItem));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var initiatorTroop));

            initiatorParty.ItemRoster.AddToCounts(initiatorItem, 3);
            responderParty.ItemRoster.AddToCounts(responderItem, 4);
            initiatorParty.MemberRoster.AddToCounts(initiatorTroop, 5);

            var barterData = new BarterData(
                initiatorParty.LeaderHero,
                responderParty.LeaderHero,
                initiatorParty,
                responderParty,
                null,
                0,
                false);

            PlayerPartyInteractionHandler.AddBarterGroups(barterData);
            PlayerPartyInteractionHandler.AddPartyBarterables(barterData, initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty);
            PlayerPartyInteractionHandler.AddPartyBarterables(barterData, responderParty.LeaderHero, initiatorParty.LeaderHero, responderParty, initiatorParty);

            var barterables = barterData.GetBarterables();

            Assert.Contains(barterables, b =>
                b is ItemBarterable itemBarterable &&
                itemBarterable.OriginalParty == initiatorParty &&
                itemBarterable.Group is ItemBarterGroup &&
                itemBarterable.ItemRosterElement.Amount == 3);
            Assert.Contains(barterables, b =>
                b is ItemBarterable itemBarterable &&
                itemBarterable.OriginalParty == responderParty &&
                itemBarterable.Group is ItemBarterGroup &&
                itemBarterable.ItemRosterElement.Amount == 4);
            var troopBarterable = Assert.Single(
                barterables.OfType<PlayerPartyTroopBarterable>(),
                b => b.OriginalParty == initiatorParty && b.TroopRosterElement.Character == initiatorTroop);
            Assert.Equal(initiatorParty, troopBarterable.OriginalParty);
            Assert.IsType<PlayerPartyTroopBarterGroup>(troopBarterable.Group);
            Assert.Equal(initiatorTroop, troopBarterable.TroopRosterElement.Character);
            Assert.Equal(5, troopBarterable.TroopRosterElement.Number);
            Assert.Equal("item_barterable", troopBarterable.StringID);
            Assert.IsType<CharacterImageIdentifier>(troopBarterable.GetVisualIdentifier());
        });
    }

    [Fact]
    public void TradeBarterData_LeaderWithNoDenars_OffersNoGold()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();

        Server.Call(() =>
        {
            var initiatorParty = Server.GetRegisteredObject<PartyBase>(initiatorPartyId);
            var responderParty = Server.GetRegisteredObject<PartyBase>(responderPartyId);
            initiatorParty.LeaderHero.Gold = 100;
            responderParty.LeaderHero.Gold = 0;

            var barterData = new BarterData(initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty, null, 0, false);
            PlayerPartyInteractionHandler.AddBarterGroups(barterData);
            PlayerPartyInteractionHandler.AddPartyBarterables(barterData, initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty);
            PlayerPartyInteractionHandler.AddPartyBarterables(barterData, responderParty.LeaderHero, initiatorParty.LeaderHero, responderParty, initiatorParty);

            var gold = Assert.Single(barterData.GetBarterables().OfType<GoldBarterable>());
            Assert.Equal(initiatorParty, gold.OriginalParty);
            Assert.Equal(100, gold.MaxAmount);
        });
    }

    [Fact]
    public void TradeContext_CanOffer_AllowsLocalFiefsWithNullOriginalParty()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();

        client1.Call(() =>
        {
            Assert.True(client1.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(client1.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(client1.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            var localFief = new FiefBarterable(settlement, initiatorParty.LeaderHero, responderParty.LeaderHero);
            var remoteFief = new FiefBarterable(settlement, responderParty.LeaderHero, initiatorParty.LeaderHero);

            Assert.Null(localFief.OriginalParty);
            Assert.Null(remoteFief.OriginalParty);

            var trade = client1.Resolve<IPlayerPartyTradeContext>();
            trade.Begin("session-1", initiatorParty, initiatorPartyId, "PlayerTwo");

            Assert.True(trade.CanOffer(localFief));
            Assert.False(trade.CanOffer(remoteFief));
        });
    }

    [Fact]
    public void TradeAccept_GoldListenerThrowsAfterMarriage_FinishesBothOffers()
    {
        var (client1, client2, firstPartyId, secondPartyId) = CreateTwoPlayerParties();
        AssignPeaceTradeLeaders(firstPartyId, secondPartyId, responderRulesKingdom: false);
        var firstId = TestEnvironment.CreateRegisteredObject<Hero>();
        var secondId = TestEnvironment.CreateRegisteredObject<Hero>();
        var itemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var payments = 0;
        Server.Call(() =>
        {
            var payer = Server.GetRegisteredObject<PartyBase>(firstPartyId);
            var recipient = Server.GetRegisteredObject<PartyBase>(secondPartyId);
            var first = Server.GetRegisteredObject<Hero>(firstId);
            var second = Server.GetRegisteredObject<Hero>(secondId);
            first.Clan = payer.LeaderHero.Clan;
            second.Clan = recipient.LeaderHero.Clan;
            first.SetBirthDay(CampaignTime.YearsFromNow(-28f));
            second.SetBirthDay(CampaignTime.YearsFromNow(-24f));
            first.Occupation = second.Occupation = Occupation.Lord;
            first.IsFemale = false;
            second.IsFemale = true;
            payer.LeaderHero.Gold = 100;
            recipient.LeaderHero.Gold = 10;
            recipient.ItemRoster.AddToCounts(Server.GetRegisteredObject<ItemObject>(itemId), 1);
            CampaignEvents.HeroOrPartyTradedGold.AddNonSerializedListener(this, (_, _, _, _) =>
            {
                payments++;
                throw new InvalidOperationException("Interrupted after paying for an arranged marriage.");
            });
        });

        var session = StartTrade(client1, client2, firstPartyId, secondPartyId);
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            session, firstPartyId, null, null, offeredGold: 25,
            offeredMarriages: new[] { new PlayerPartyMarriageOfferData(firstId, secondId) })));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            session, secondPartyId, new[] { new ItemRosterElementData(new ItemObjectData(itemId, null, true), 1) }, null)));
        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(session, true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(session, true)));
        TestEnvironment.FlushCoalescer();

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        Assert.Equal(1, payments);
        Server.Call(() =>
        {
            Assert.Equal(75, Server.GetRegisteredObject<PartyBase>(firstPartyId).LeaderHero.Gold);
            Assert.Equal(35, Server.GetRegisteredObject<PartyBase>(secondPartyId).LeaderHero.Gold);
        });
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var first = instance.GetRegisteredObject<Hero>(firstId);
                var second = instance.GetRegisteredObject<Hero>(secondId);
                Assert.Same(first, second.Spouse);
                Assert.Same(second, first.Spouse);
                Assert.Same(first.Clan, second.Clan);
                Assert.Equal(Romance.RomanceLevelEnum.Marriage, Romance.GetRomanticLevel(first, second));
                var item = instance.GetRegisteredObject<ItemObject>(itemId);
                Assert.Equal(1, GetItemAmount(instance.GetRegisteredObject<PartyBase>(firstPartyId), item));
                Assert.Equal(0, GetItemAmount(instance.GetRegisteredObject<PartyBase>(secondPartyId), item));
            });
        }
    }

    [Fact]
    public void TradeAccept_FromBothParties_AppliesAcceptedTradeContents()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var initiatorItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var responderItemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var initiatorTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var responderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var initiatorPrisonerId = TestEnvironment.CreateRegisteredObject<Hero>();
        var responderPrisonerId = TestEnvironment.CreateRegisteredObject<Hero>();
        var initiatorSettlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var responderSettlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var initiatorTownId = TestEnvironment.CreateRegisteredObject<Town>();
        var responderTownId = TestEnvironment.CreateRegisteredObject<Town>();

        // Prisoners are Heroes, but the prison roster (and the trade resolution) works on the Hero's
        // unique CharacterObject. The offer must reference the prisoner by that CharacterObject's id,
        // not the Hero's id - resolved below.
        string initiatorPrisonerCharacterId = null;
        string responderPrisonerCharacterId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(initiatorItemId, out var initiatorItem));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(responderItemId, out var responderItem));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var initiatorTroop));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(responderTroopId, out var responderTroop));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(initiatorPrisonerId, out var initiatorPrisoner));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(responderPrisonerId, out var responderPrisoner));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(initiatorSettlementId, out var initiatorSettlement));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(responderSettlementId, out var responderSettlement));
            Assert.True(Server.ObjectManager.TryGetObject<Town>(initiatorTownId, out var initiatorTown));
            Assert.True(Server.ObjectManager.TryGetObject<Town>(responderTownId, out var responderTown));

            initiatorParty.LeaderHero.Gold = 100;
            responderParty.LeaderHero.Gold = 60;
            initiatorParty.ItemRoster.AddToCounts(initiatorItem, 5);
            responderParty.ItemRoster.AddToCounts(responderItem, 7);
            initiatorParty.MemberRoster.AddToCounts(initiatorTroop, 6);
            responderParty.MemberRoster.AddToCounts(responderTroop, 8);
            initiatorParty.PrisonRoster.AddToCounts(initiatorPrisoner.CharacterObject, 1);
            responderParty.PrisonRoster.AddToCounts(responderPrisoner.CharacterObject, 1);
            // The CharacterObject is already registered (its own id); reference it by that id. Fall
            // back to registering it if not.
            if (!Server.ObjectManager.TryGetId(initiatorPrisoner.CharacterObject, out initiatorPrisonerCharacterId))
                Assert.True(Server.ObjectManager.AddExisting(initiatorPrisonerCharacterId = "InitiatorPrisonerCharacter", initiatorPrisoner.CharacterObject));
            if (!Server.ObjectManager.TryGetId(responderPrisoner.CharacterObject, out responderPrisonerCharacterId))
                Assert.True(Server.ObjectManager.AddExisting(responderPrisonerCharacterId = "ResponderPrisonerCharacter", responderPrisoner.CharacterObject));
            SetupFief(initiatorSettlement, initiatorTown, initiatorParty);
            SetupFief(responderSettlement, responderTown, responderParty);
        });

        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            new[]
            {
                new ItemRosterElementData(new ItemObjectData(initiatorItemId, null, itemModifierNull: true), 2)
            },
            new[] { new TroopRosterElementData(client1.GetHandle<CharacterObject>(initiatorTroopId), 4, 0, 0) },
            offeredGold: 25,
            offeredFiefs: new[] { initiatorSettlementId },
            offeredPrisoners: new[] { new TroopRosterElementData(client1.GetHandle<CharacterObject>(initiatorPrisonerCharacterId), 1, 0, 0) })));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            responderPartyId,
            new[]
            {
                new ItemRosterElementData(new ItemObjectData(responderItemId, null, itemModifierNull: true), 3)
            },
            new[] { new TroopRosterElementData(client2.GetHandle<CharacterObject>(responderTroopId), 5, 0, 0) },
            offeredGold: 10,
            offeredFiefs: new[] { responderSettlementId },
            offeredPrisoners: new[] { new TroopRosterElementData(client2.GetHandle<CharacterObject>(responderPrisonerCharacterId), 1, 0, 0) })));

        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        AssertInteractionStateCleared(client1);
        AssertInteractionStateCleared(client2);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(initiatorItemId, out var initiatorItem));
            Assert.True(Server.ObjectManager.TryGetObject<ItemObject>(responderItemId, out var responderItem));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var initiatorTroop));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(responderTroopId, out var responderTroop));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(initiatorPrisonerId, out var initiatorPrisoner));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(responderPrisonerId, out var responderPrisoner));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(initiatorSettlementId, out var initiatorSettlement));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(responderSettlementId, out var responderSettlement));

            Assert.Equal(85, initiatorParty.LeaderHero.Gold);
            Assert.Equal(75, responderParty.LeaderHero.Gold);

            Assert.Equal(3, GetItemAmount(initiatorParty, initiatorItem));
            Assert.Equal(2, GetItemAmount(responderParty, initiatorItem));
            Assert.Equal(3, GetItemAmount(initiatorParty, responderItem));
            Assert.Equal(4, GetItemAmount(responderParty, responderItem));

            Assert.Equal(2, initiatorParty.MemberRoster.GetElementNumber(initiatorTroop));
            Assert.Equal(4, responderParty.MemberRoster.GetElementNumber(initiatorTroop));
            Assert.Equal(5, initiatorParty.MemberRoster.GetElementNumber(responderTroop));
            Assert.Equal(3, responderParty.MemberRoster.GetElementNumber(responderTroop));

            Assert.Equal(0, initiatorParty.PrisonRoster.GetElementNumber(initiatorPrisoner.CharacterObject));
            Assert.Equal(1, responderParty.PrisonRoster.GetElementNumber(initiatorPrisoner.CharacterObject));
            Assert.Equal(1, initiatorParty.PrisonRoster.GetElementNumber(responderPrisoner.CharacterObject));
            Assert.Equal(0, responderParty.PrisonRoster.GetElementNumber(responderPrisoner.CharacterObject));

            Assert.Equal(responderParty.LeaderHero.Clan, initiatorSettlement.OwnerClan);
            Assert.Equal(initiatorParty.LeaderHero.Clan, responderSettlement.OwnerClan);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PeaceTrade_EnemyLeadersAfterABattleMakePeaceOnAServerWithNoMainHero(bool responderRulesKingdom)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var (initiatorClanId, responderClanId, responderFactionId) =
            AssignPeaceTradeLeaders(initiatorPartyId, responderPartyId, responderRulesKingdom);

        var pursuerId = JoinBattleAgainstPlayerClan(client1, initiatorPartyId, responderClanId);
        foreach (var instance in Clients.Prepend(Server))
            AssertWarDeclared(instance, initiatorClanId, responderFactionId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var initial = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(),
            state => state.Phase == PlayerPartyInteractionPhase.InitialOptions);
        var tradeText = string.Empty;
        client1.Call(() => WithGlobalStrings(() =>
        {
            PlayerPartyInteractionDialogState.Apply(initial);
            var option = GetRegisteredTradeOption();
            Assert.True(option.RunClickableCondition());
            tradeText = option.Text.ToString();
            Assert.Equal("Let us discuss trade or peace.", tradeText);
            option.RunConsequence(Game.Current);
        }));

        var proposal = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(),
            state => state.Phase == PlayerPartyInteractionPhase.ProposalPending);
        // Capture what each client's trade handler actually passes to the barter screen.
        var barters = new Dictionary<PartyBase, BarterData>();
        var unsubscribe = CaptureOpenedBarters(barters);
        try
        {
            client2.Call(() => WithGlobalStrings(() =>
            {
                PlayerPartyInteractionDialogState.Apply(proposal);
                Assert.Equal(tradeText, PlayerPartyInteractionDialogState.GetDialogText());
                PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.AcceptProposal);
            }));
        }
        finally
        {
            unsubscribe();
        }

        Server.NetworkSentMessages.Clear();
        var initiatorScreen = OfferPeace(client1, initiatorPartyId, barters);
        var responderScreen = OfferPeace(client2, responderPartyId, barters);
        Server.Call(() =>
        {
            // Start a pursuit so the test can verify that peace stops it.
            var pursuer = Server.GetRegisteredObject<MobileParty>(pursuerId);
            var target = Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MobileParty;
            pursuer.SetMoveEngageParty(target, MobileParty.NavigationType.Default);
            Assert.Equal(AiBehavior.EngageParty, pursuer.DefaultBehavior);
        });

        // The harness normally supplies a main hero even on the dedicated server.
        Server.Call(() => { Game.Current.PlayerTroop = null; });
        client1.Call(() => initiatorScreen.ExecuteOffer());
        client2.Call(() => responderScreen.ExecuteOffer());

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);

        var peaceMade = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMakePeace>());
        Assert.Equal(initiatorClanId, peaceMade.Faction1Id);
        Assert.Equal(responderFactionId, peaceMade.Faction2Id);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyHostileEncounterStarted>());

        Server.Call(() =>
        {
            Assert.Null(Game.Current.PlayerTroop);
            Assert.Equal(AiBehavior.Hold, Server.GetRegisteredObject<MobileParty>(pursuerId).DefaultBehavior);
        });
        AssertPeaceMade(Server, initiatorClanId, responderFactionId);
        foreach (var syncedClient in Clients)
        {
            Assert.Single(syncedClient.InternalMessages.GetMessages<MakePeaceChanged>(), message =>
                message.Faction1Id == initiatorClanId &&
                message.Faction2Id == responderFactionId);
            AssertPeaceMade(syncedClient, initiatorClanId, responderFactionId);
        }
    }

    [Fact]
    public void BloodFeudTrade_LeadersOfferFromBothSides_AcceptingTradeEndsTheFeudOnBothClans()
    {
        var initiatorFeud = new BloodFeudData { HasBloodFeud = true, ExecutionsReceivedCount = 1 };
        var responderFeud = new BloodFeudData { HasBloodFeud = true, ExecutionsDoneCount = 1 };
        var (client1, client2, _, sessionId, initiatorPartyId, responderPartyId) = StartBloodFeudTrade(initiatorFeud, responderFeud);

        var settlementOffers = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>()
            .Where(message => message.OfferedBloodFeudSettlement)
            .ToArray();
        // Each offer is relayed to both peers
        Assert.Equal(2, settlementOffers.Count(offer => offer.PartyId == initiatorPartyId));
        Assert.Equal(2, settlementOffers.Count(offer => offer.PartyId == responderPartyId));

        Server.NetworkSentMessages.Clear();
        client1.InternalMessages.Clear();
        client2.InternalMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        Assert.Equal((false, 0, 0), (initiatorFeud.HasBloodFeud, initiatorFeud.ExecutionsDoneCount, initiatorFeud.ExecutionsReceivedCount));
        Assert.Equal((false, 0, 0), (responderFeud.HasBloodFeud, responderFeud.ExecutionsDoneCount, responderFeud.ExecutionsReceivedCount));
        foreach (var client in new[] { client1, client2 })
        {
            var notice = Assert.Single(client.InternalMessages.GetMessages<NetworkNotifyBloodFeudStateChanged>());
            Assert.Equal(BloodFeudChangeDetail.SettledByAgreement, notice.Detail);
        }
    }

    [Fact]
    public void BloodFeudTrade_FeudEndingWhileTheTradeIsOpen_RefusesTheWholeTrade()
    {
        var initiatorFeud = new BloodFeudData { HasBloodFeud = true };
        var responderFeud = new BloodFeudData { HasBloodFeud = true };
        var (client1, client2, initiatorHeroId, sessionId, _, _) = StartBloodFeudTrade(initiatorFeud, responderFeud, initiatorOfferedGold: 25);
        int initiatorGold = 0;
        Server.Call(() => initiatorGold = Server.GetRegisteredObject<Hero>(initiatorHeroId).Gold);

        // Settled some other way, like relations improving, before both players accept
        initiatorFeud.HasBloodFeud = false;
        responderFeud.HasBloodFeud = false;
        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeDeclined, ended.OutcomeType);
        Assert.Equal(PlayerPartyTradeRefusedReason.BloodFeudEnded, ended.TradeRefusedReason);
        Server.Call(() => Assert.Equal(initiatorGold, Server.GetRegisteredObject<Hero>(initiatorHeroId).Gold));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BloodFeudTrade_ClientOffersTheBarterableForBothLeadersOnlyWhileTheirClansFeud(bool hasBloodFeud)
    {
        var (client1, _, initiatorHeroId, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        var (initiatorClanId, responderClanId) = MakePartiesHostile(initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            var initiatorHero = Server.GetRegisteredObject<Hero>(initiatorHeroId);
            using (new AllowedThread())
            {
                initiatorHero.Clan = Server.GetRegisteredObject<Clan>(initiatorClanId);
            }

            var feuds = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds;
            feuds[initiatorClanId] = new() { [responderClanId] = new BloodFeudData { HasBloodFeud = hasBloodFeud } };
            // Sends the player their clan's feuds, which the client mirrors onto vanilla's flags
            Server.Resolve<IExecutionCampaignBehaviorInterface>().OnHeroChangedClan(initiatorHero, oldClan: null);
        });
        client1.PumpGameThread();

        client1.Call(() =>
        {
            var offeringPartyIds = GetPartyBarterables<PlayerPartyBloodFeudBarterable>(client1, initiatorPartyId, responderPartyId)
                .Select(barterable => client1.ObjectManager.TryGetId(barterable.OriginalParty, out var partyId) ? partyId : null);

            Assert.Equal(hasBloodFeud ? new[] { initiatorPartyId, responderPartyId } : Array.Empty<string>(), offeringPartyIds);
        });
    }

    [Fact]
    public void PeaceTrade_NonLeaderDoesNotExposeOrApplyPeace()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var (initiatorClanId, responderClanId) = MakePartiesHostile(initiatorPartyId, responderPartyId);
        ReplaceResponderClanLeader(responderPartyId);
        AssertPeaceBarterablesUnavailable(initiatorPartyId, responderPartyId);

        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            offeredPeace: true)));

        var relayedOffers = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>().ToArray();
        Assert.NotEmpty(relayedOffers);
        Assert.All(relayedOffers, relayedOffer =>
        {
            Assert.Equal(initiatorPartyId, relayedOffer.PartyId);
            Assert.False(relayedOffer.OfferedPeace);
        });

        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            responderPartyId,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            offeredPeace: true)));

        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMakePeace>());
        AssertWarDeclared(Server, initiatorClanId, responderClanId);
    }

    [Fact]
    public void TradeProposal_DeclinedByResponder_EndsInteraction()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.TradeProposal);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.DeclineProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeDeclined, ended.OutcomeType);
        AssertInteractionStateCleared(client1);
        AssertInteractionStateCleared(client2);
    }

    [Fact]
    public void TradeOfferUpdate_RelaysToBothTradersWithoutTradeStates()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            new[]
            {
                new ItemRosterElementData(new ItemObjectData("item-1", null, itemModifierNull: true), 2)
            },
            new[] { new TroopRosterElementData(1, 3, 0, 7) },
            offeredGold: 25,
            offeredFiefs: new[] { "fief-1" },
            offeredPrisoners: new[] { new TroopRosterElementData(2, 1, 0, 0) })));

        // One copy per trader, the other player applies it and the sender's echo clears its acceptance.
        var relayedOffers = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>().ToArray();
        Assert.Equal(2, relayedOffers.Length);
        var relayedOffer = relayedOffers[0];
        Assert.Equal(sessionId, relayedOffer.SessionId);
        Assert.Equal(initiatorPartyId, relayedOffer.PartyId);
        Assert.Single(relayedOffer.OfferedItems);
        Assert.Equal(2, relayedOffer.OfferedItems[0].Amount);
        Assert.Single(relayedOffer.OfferedTroops);
        Assert.Equal(1u, relayedOffer.OfferedTroops[0].CharacterId);
        Assert.Equal(3, relayedOffer.OfferedTroops[0].Number);
        Assert.Equal(25, relayedOffer.OfferedGold);
        Assert.Single(relayedOffer.OfferedFiefs);
        Assert.Equal("fief-1", relayedOffer.OfferedFiefs[0]);
        Assert.Single(relayedOffer.OfferedPrisoners);
        Assert.Equal(2u, relayedOffer.OfferedPrisoners[0].CharacterId);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
    }

    [Fact]
    public void TradeOfferUpdate_TroopOffer_AppliesAsOfferedOnOtherClientWithoutSendingBack()
    {
        var (client1, client2, initiatorHeroId, responderHeroId, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        var initiatorTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var responderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var initiatorTroop));
            initiatorParty.MemberRoster.AddToCounts(initiatorTroop, 5);
        });

        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        PlayerPartyBarterVM barterVM = null;

        client2.Call(() =>
        {
            Assert.True(client2.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(client2.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(client2.ObjectManager.TryGetObject<Hero>(responderHeroId, out var responderHero));
            Assert.True(client2.ObjectManager.TryGetObject<Hero>(initiatorHeroId, out var initiatorHero));
            Assert.True(client2.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var initiatorTroop));
            Assert.True(client2.ObjectManager.TryGetObject<CharacterObject>(responderTroopId, out var responderTroop));

            var troopRosterElement = new TroopRosterElement(initiatorTroop)
            {
                _number = 5
            };
            var responderBarterable = new PlayerPartyTroopBarterable(
                responderHero, initiatorHero, responderParty, initiatorParty, new TroopRosterElement(responderTroop) { _number = 5 });

            var barterData = new BarterData(responderHero, initiatorHero, responderParty, initiatorParty, null, 0, false);
            PlayerPartyInteractionHandler.AddBarterGroups(barterData);
            barterData.AddBarterable<PlayerPartyTroopBarterGroup>(
                new PlayerPartyTroopBarterable(initiatorHero, responderHero, initiatorParty, responderParty, troopRosterElement),
                false);
            barterData.AddBarterable<PlayerPartyTroopBarterGroup>(responderBarterable, false);

            barterVM = new PlayerPartyBarterVM(barterData, client2.Resolve<IPlayerPartyTradeContext>());

            // client2 offers its own stack first, so the relayed offer is compared against a non empty one.
            var responderItem = Assert.Single(GetAllBarterItems(barterVM), item => item.Barterable == responderBarterable);
            responderBarterable.SetIsOffered(true);
            barterVM.RightOfferList.Add(responderItem);
        });
        client2.PumpGameThread();

        Assert.Single(client2.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
        Server.NetworkSentMessages.Clear();
        client2.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            Array.Empty<ItemRosterElementData>(),
            new[] { new TroopRosterElementData(client1.GetHandle<CharacterObject>(initiatorTroopId), 4, 0, 0) })));

        client2.Call(() =>
        {
            Assert.True(client2.ObjectManager.TryGetObject<CharacterObject>(initiatorTroopId, out var registeredTroop));

            Assert.NotNull(barterVM);

            var troopItem = Assert.Single(
                GetAllBarterItems(barterVM),
                item => item.Barterable is PlayerPartyTroopBarterable troopBarterable &&
                        ReferenceEquals(troopBarterable.TroopRosterElement.Character, registeredTroop));

            Assert.True(troopItem.IsOffered);
            Assert.Equal(4, troopItem.CurrentOfferedAmount);
        });
        client2.PumpGameThread();

        // Applying the other player's offer runs SendOffer for every amount, which must not send an offer back.
        Assert.Empty(client2.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
    }

    [Fact]
    public void TradeOfferUpdate_ItemGoldAndFiefOffer_ShowsTheSameAmountsOnTheOtherClient()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var itemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var modifierId = string.Empty;
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetId(new ItemModifier(), out modifierId)));
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        // Barter items show a name, an encyclopedia link and a fief image, which registered test objects and the harness campaign lack.
        foreach (var client in new[] { client1, client2 })
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<ItemObject>(itemId, out var item));
                Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
                Assert.True(client.ObjectManager.TryGetObject<Town>(townId, out var town));

                item.Name = new TextObject("Trade item");
                settlement._name = new TextObject("Trade fief");
                settlement.SetSettlementComponent(town);
                Campaign.Current.EncyclopediaManager ??= new TaleWorlds.CampaignSystem.Encyclopedia.EncyclopediaManager();
                Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
            });
        }

        PlayerPartyBarterVM responderScreen = null!;
        RunOnBarterScreen(
            client2,
            responderPartyId,
            initiatorPartyId,
            barterData => AddInitiatorItemGoldAndFief(client2, barterData, initiatorIsOfferer: false, itemId, modifierId, settlementId),
            barterVM => responderScreen = barterVM);

        RunOnBarterScreen(
            client1,
            initiatorPartyId,
            responderPartyId,
            barterData => AddInitiatorItemGoldAndFief(client1, barterData, initiatorIsOfferer: true, itemId, modifierId, settlementId),
            barterVM =>
            {
                OfferLocalItem(barterVM, barterVM.RightItemList.Single(item => IsModifiedStack(item.Barterable)), 3);
                OfferLocalItem(barterVM, barterVM.RightGoldList.Single(), 25);
                OfferLocalItem(barterVM, barterVM.RightFiefList.Single(), 1);
                // Sent inside the call, so client2 applies it while fiefs go unvalued.
                client1.Resolve<IPlayerPartyTradeSender>().Flush();
            },
            // Every amount change values the offer, and the harness has no map to value a fief on.
            disabledMethods: new[] { AccessTools.Method(typeof(FiefBarterable), nameof(FiefBarterable.GetUnitValueForFaction)) });

        client2.Call(() =>
        {
            var items = GetAllBarterItems(responderScreen).Distinct().ToArray();
            var modifiedStack = items.Single(item => IsModifiedStack(item.Barterable));
            var plainStack = items.Single(item => item.Barterable is ItemBarterable && !IsModifiedStack(item.Barterable));
            var gold = items.Single(item => item.Barterable is GoldBarterable);
            var fief = items.Single(item => item.Barterable is FiefBarterable);

            Assert.True(modifiedStack.IsOffered);
            Assert.Equal(3, modifiedStack.CurrentOfferedAmount);
            Assert.False(plainStack.IsOffered);
            Assert.True(gold.IsOffered);
            Assert.Equal(25, gold.CurrentOfferedAmount);
            Assert.True(fief.IsOffered);
            Assert.Equal(1, fief.CurrentOfferedAmount);
        });
        // Drains the flush the applied amounts scheduled.
        client2.PumpGameThread();
    }

    [Fact]
    public void OfferFlush_LargeBarterSetup_SendsNothing_ThenOneOfferPerChange()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        client1.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopStacks: 50, barterVM =>
        {
            // Every barter item's constructor runs SendOffer, but nothing is offered yet.
            client1.Resolve<IPlayerPartyTradeSender>().Flush();
            Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());

            var item = OfferFirstTroopStack(barterVM);
            item.CurrentOfferedAmount = 2;
            item.CurrentOfferedAmount = 3;
        });

        var offer = Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
        Assert.Equal(3, Assert.Single(offer.OfferedTroops).Number);
    }

    [Fact]
    public void OfferFlush_TransferAll_SendsOneOfferWithEveryStack()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        client1.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopStacks: 50, barterVM =>
            barterVM.ExecuteTransferAllRightTroop());

        var offer = Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
        Assert.Equal(50, offer.OfferedTroops.Length);
        Assert.All(offer.OfferedTroops, troop => Assert.Equal(TroopStackSize, troop.Number));
    }

    [Fact]
    public void TradeAccept_AfterUnflushedOfferChange_ReachesServerAfterTheOffer()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        Server.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopStacks: 1, barterVM =>
        {
            OfferFirstTroopStack(barterVM).CurrentOfferedAmount = 3;
            barterVM.ExecuteOffer();
        });
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        // An offer arriving after the accept would clear it, and the responder's accept alone wouldnt end the trade.
        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        var relayedOffer = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>().Last();
        Assert.Equal(3, Assert.Single(relayedOffer.OfferedTroops).Number);
    }

    [Fact]
    public void TradeAccept_AgainAfterEditingTheAcceptedOfferInOneFrame_KeepsTheNewAccept()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        Server.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopStacks: 1, barterVM =>
        {
            var item = OfferFirstTroopStack(barterVM);
            item.CurrentOfferedAmount = 2;
            barterVM.ExecuteOffer();
            item.CurrentOfferedAmount = 3;
            barterVM.ExecuteOffer();
        });
        Assert.True(client1.Resolve<IPlayerPartyTradeContext>().LocalAccepted);
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        var relayedOffer = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>().Last();
        Assert.Equal(3, Assert.Single(relayedOffer.OfferedTroops).Number);
    }

    [Fact]
    public void TradeCancel_AfterEditingTheAcceptedOfferInOneFrame_EndsTheTrade()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        Server.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopStacks: 1, barterVM =>
        {
            var item = OfferFirstTroopStack(barterVM);
            item.CurrentOfferedAmount = 2;
            barterVM.ExecuteOffer();
            item.CurrentOfferedAmount = 3;
            barterVM.ExecuteCancel();
        });

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeDeclined, ended.OutcomeType);
    }

    [Fact]
    public void OfferFlush_NextTrade_SetupSendsNothing_ThenSendsTheOffer()
    {
        var parties = CreateTwoPlayerPartiesWithHeroes();
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = parties;
        var troopIds = CreateTroops(1);
        var firstSessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        RunOnInitiatorBarterScreen(parties, troopIds, barterVM =>
            OfferFirstTroopStack(barterVM));
        Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
        SubmitOption(client1, firstSessionId, initiatorPartyId, PlayerPartyInteractionOption.Leave);

        Server.NetworkSentMessages.Clear();
        var secondSessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        client1.NetworkSentMessages.Clear();

        RunOnInitiatorBarterScreen(parties, troopIds, barterVM =>
        {
            // The new trade opens with nothing offered, so its setup compares against an empty offer, not the last trade's.
            client1.Resolve<IPlayerPartyTradeSender>().Flush();
            Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());

            OfferFirstTroopStack(barterVM).CurrentOfferedAmount = 2;
        });

        var offer = Assert.Single(client1.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>());
        Assert.Equal(secondSessionId, offer.SessionId);
    }

    [Fact]
    public void TradeOpen_AfterRosterChangeInTheSameTick_BuildsBarterFromCurrentCounts()
    {
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        TestEnvironment.FlushCoalescer();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.TradeProposal);

        // Stays in the coalescer like food consumption from the tick the responder accepts in.
        var serverGrain = 0;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            initiatorParty.ItemRoster.AddToCounts(DefaultItems.Grain, 2);
            serverGrain = initiatorParty.ItemRoster.GetItemNumber(DefaultItems.Grain);
        });

        var openedGrain = new List<int>();
        var unsubscribes = new[] { client1, client2 }
            .Select(trader => CaptureOpenedGrain(trader, initiatorPartyId, openedGrain))
            .ToArray();

        try
        {
            SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);
        }
        finally
        {
            foreach (var unsubscribe in unsubscribes)
                unsubscribe();
        }

        // Each trader opens its own barter screen.
        Assert.Equal(new[] { serverGrain, serverGrain }, openedGrain);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void TradeOfferUpdate_AfterEitherPlayerAccepts_ClearsAcceptanceWithoutTradeStates(
        bool initiatorAccepted,
        bool initiatorUpdates)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        var acceptingClient = initiatorAccepted ? client1 : client2;
        var otherClient = initiatorAccepted ? client2 : client1;
        var updatingClient = initiatorUpdates ? client1 : client2;
        var updaterPartyId = initiatorUpdates ? initiatorPartyId : responderPartyId;

        var acceptingTrade = acceptingClient.Resolve<IPlayerPartyTradeContext>();
        var otherTrade = otherClient.Resolve<IPlayerPartyTradeContext>();

        acceptingClient.Call(() => acceptingClient.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        Assert.True(acceptingTrade.LocalAccepted);
        Assert.False(acceptingTrade.RemoteAccepted);
        Assert.False(otherTrade.LocalAccepted);
        Assert.True(otherTrade.RemoteAccepted);

        Server.NetworkSentMessages.Clear();
        updatingClient.Call(() => updatingClient.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            updaterPartyId,
            new[]
            {
                new ItemRosterElementData(new ItemObjectData("item-1", null, itemModifierNull: true), 2)
            },
            Array.Empty<TroopRosterElementData>())));

        var relayedOffers = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>().ToArray();
        Assert.NotEmpty(relayedOffers);
        Assert.All(relayedOffers, offer => Assert.Equal(updaterPartyId, offer.PartyId));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        Assert.False(acceptingTrade.LocalAccepted);
        Assert.False(acceptingTrade.RemoteAccepted);
        Assert.False(otherTrade.LocalAccepted);
        Assert.False(otherTrade.RemoteAccepted);

        // The first acceptance was cleared, so the other player's accept alone doesnt end the trade.
        otherClient.Call(() => otherClient.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
    }

    [Fact]
    public void TradeCancel_EndsInteractionAndAllowsNewInteraction()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.Leave);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(sessionId, ended.SessionId);
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeDeclined, ended.OutcomeType);
        AssertInteractionStateCleared(client1);
        AssertInteractionStateCleared(client2);

        Server.NetworkSentMessages.Clear();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var restarted = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single();
        Assert.NotEqual(sessionId, restarted.SessionId);
        Assert.Equal(initiatorPartyId, restarted.InitiatorPartyId);
        Assert.Equal(responderPartyId, restarted.ResponderPartyId);
    }

    // Two feuding clan leaders in a trade where both have offered to end the feud, with the server's sent messages from the offers
    private (EnvironmentInstance client1, EnvironmentInstance client2, string initiatorHeroId, string sessionId, string initiatorPartyId, string responderPartyId)
        StartBloodFeudTrade(BloodFeudData initiatorFeud, BloodFeudData responderFeud, int initiatorOfferedGold = 0)
    {
        var (client1, client2, initiatorHeroId, responderHeroId, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        var (initiatorClanId, responderClanId) = MakePartiesHostile(initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            // Feuds belong to the players' clans, so the registered player heroes join the party leaders' clans
            using (new AllowedThread())
            {
                Server.GetRegisteredObject<Hero>(initiatorHeroId).Clan = Server.GetRegisteredObject<Clan>(initiatorClanId);
                Server.GetRegisteredObject<Hero>(responderHeroId).Clan = Server.GetRegisteredObject<Clan>(responderClanId);
            }

            var feuds = Server.Resolve<ICoopSessionProvider>().CoopSession.BloodFeudPlayerData.PlayerClanBloodFeuds;
            feuds[initiatorClanId] = new() { [responderClanId] = initiatorFeud };
            feuds[responderClanId] = new() { [initiatorClanId] = responderFeud };
        });

        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        Server.NetworkSentMessages.Clear();
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            offeredGold: initiatorOfferedGold,
            offeredBloodFeudSettlement: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            responderPartyId,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            offeredBloodFeudSettlement: true)));

        return (client1, client2, initiatorHeroId, sessionId, initiatorPartyId, responderPartyId);
    }

    private string StartTrade(
        EnvironmentInstance client1,
        EnvironmentInstance client2,
        string initiatorPartyId,
        string responderPartyId,
        PlayerPartyInteractionOption tradeOption = PlayerPartyInteractionOption.TradeProposal)
    {
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, tradeOption);
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        return sessionId;
    }

    // Builds the initiator's barter screen with new troop stacks and runs an action on it as that player.
    private void RunOnInitiatorBarterScreen(TwoPlayerParties parties, int troopStacks, Action<PlayerPartyBarterVM> action)
        => RunOnInitiatorBarterScreen(parties, CreateTroops(troopStacks), action);

    // Builds the initiator's barter screen with a stack of each troop, runs an action on it as that player, then drains the flush it scheduled.
    private void RunOnInitiatorBarterScreen(TwoPlayerParties parties, string[] troopIds, Action<PlayerPartyBarterVM> action)
    {
        var client = parties.Client1;

        RunOnBarterScreen(client, parties.InitiatorPartyId, parties.ResponderPartyId, barterData =>
        {
            foreach (var troopId in troopIds)
            {
                Assert.True(client.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));
                barterData.AddBarterable<PlayerPartyTroopBarterGroup>(
                    new PlayerPartyTroopBarterable(
                        barterData.OffererHero,
                        barterData.OtherHero,
                        barterData.OffererParty,
                        barterData.OtherParty,
                        new TroopRosterElement(troop) { _number = TroopStackSize }),
                    false);
            }
        }, action);
    }

    // Builds a trader's barter screen with what addBarterables puts on it, runs an action on it as that player, then drains the flush it scheduled.
    private static void RunOnBarterScreen(
        EnvironmentInstance client,
        string partyId,
        string otherPartyId,
        Action<BarterData> addBarterables,
        Action<PlayerPartyBarterVM> action,
        IEnumerable<MethodBase>? disabledMethods = null)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));
            Assert.True(client.ObjectManager.TryGetObject<PartyBase>(otherPartyId, out var otherParty));

            var barterData = new BarterData(party.LeaderHero, otherParty.LeaderHero, party, otherParty, null, 0, false);
            PlayerPartyInteractionHandler.AddBarterGroups(barterData);
            addBarterables(barterData);

            using var playerContext = new BarterPlayerContext(party.LeaderHero, party.MobileParty);
            action(new PlayerPartyBarterVM(barterData, client.Resolve<IPlayerPartyTradeContext>()));
        }, disabledMethods);
        client.PumpGameThread();
    }

    // Puts the initiator's modified and plain stacks of one item, its gold and a fief on either trader's barter screen.
    private static void AddInitiatorItemGoldAndFief(
        EnvironmentInstance client,
        BarterData barterData,
        bool initiatorIsOfferer,
        string itemId,
        string modifierId,
        string settlementId)
    {
        Assert.True(client.ObjectManager.TryGetObject<ItemObject>(itemId, out var item));
        Assert.True(client.ObjectManager.TryGetObject<ItemModifier>(modifierId, out var modifier));
        Assert.True(client.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

        var (initiator, responder) = initiatorIsOfferer
            ? (barterData.OffererHero, barterData.OtherHero)
            : (barterData.OtherHero, barterData.OffererHero);
        var (initiatorParty, responderParty) = initiatorIsOfferer
            ? (barterData.OffererParty, barterData.OtherParty)
            : (barterData.OtherParty, barterData.OffererParty);

        barterData.AddBarterable<ItemBarterGroup>(
            new ItemBarterable(initiator, responder, initiatorParty, responderParty, new ItemRosterElement(item, 5, modifier), 0),
            false);
        barterData.AddBarterable<ItemBarterGroup>(
            new ItemBarterable(initiator, responder, initiatorParty, responderParty, new ItemRosterElement(item, 5), 0),
            false);
        barterData.AddBarterable<GoldBarterGroup>(new GoldBarterable(initiator, responder, initiatorParty, responderParty, 100), false);
        barterData.AddBarterable<FiefBarterGroup>(new FiefBarterable(settlement, initiator, responder), false);
    }

    // Puts a local barter item on the offer at an amount, the way dragging it across and setting its count does.
    private static void OfferLocalItem(BarterVM barterVM, BarterItemVM item, int amount)
    {
        item.Barterable.SetIsOffered(true);
        barterVM.RightOfferList.Add(item);
        item.CurrentOfferedAmount = amount;
    }

    // Whether a barterable is an item stack with a modifier.
    private static bool IsModifiedStack(Barterable barterable)
        => barterable is ItemBarterable itemBarterable && itemBarterable.ItemRosterElement.EquipmentElement.ItemModifier != null;

    // Registers troops on every instance for a barter screen's troop stacks.
    private string[] CreateTroops(int count)
        => Enumerable.Range(0, count)
            .Select(_ => TestEnvironment.CreateRegisteredObject<CharacterObject>())
            .ToArray();

    // Puts the first of the local party's troop stacks on the offer, the way dragging it across does.
    private static BarterItemVM OfferFirstTroopStack(PlayerPartyBarterVM barterVM)
    {
        var item = barterVM.RightTroopList[0];
        item.Barterable.SetIsOffered(true);
        barterVM.RightOfferList.Add(item);
        return item;
    }

    private Action CaptureOpenedBarters(Dictionary<PartyBase, BarterData> barters)
    {
        void CaptureBarter(BarterData data) => barters.Add(data.OffererParty, data);
        foreach (var client in Clients)
            client.Call(() => BarterManager.Instance.BarterBegin += CaptureBarter);

        return () =>
        {
            foreach (var client in Clients)
                client.Call(() => BarterManager.Instance.BarterBegin -= CaptureBarter);
        };
    }

    // Records the initiator's grain count on every barter the trader opens, and returns the unsubscribe.
    private static Action CaptureOpenedGrain(EnvironmentInstance trader, string initiatorPartyId, List<int> openedGrain)
    {
        Action unsubscribe = null!;

        trader.Call(() =>
        {
            Assert.True(trader.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            var barterManager = BarterManager.Instance;
            BarterManager.BarterBeginEventDelegate capture = barterData => openedGrain.AddRange(GetOfferedGrainAmounts(barterData, initiatorParty));
            barterManager.BarterBegin += capture;
            unsubscribe = () => barterManager.BarterBegin -= capture;
        });

        return unsubscribe;
    }

    // Reads the grain stack sizes this party brings to the barter.
    private static IEnumerable<int> GetOfferedGrainAmounts(BarterData barterData, PartyBase party)
        => barterData
            .GetBarterables()
            .OfType<ItemBarterable>()
            .Where(barterable => barterable.OriginalParty == party &&
                                 barterable.ItemRosterElement.EquipmentElement.Item == DefaultItems.Grain)
            .Select(barterable => barterable.ItemRosterElement.Amount);

    private static int GetItemAmount(PartyBase party, ItemObject itemObject)
    {
        foreach (var item in party.ItemRoster)
        {
            if (item.EquipmentElement.Item == itemObject)
                return item.Amount;
        }

        return 0;
    }

    private static IEnumerable<BarterItemVM> GetAllBarterItems(PlayerPartyBarterVM barterVM)
    {
        foreach (var list in new IEnumerable<BarterItemVM>[]
        {
            barterVM.LeftFiefList,
            barterVM.RightFiefList,
            barterVM.LeftPrisonerList,
            barterVM.RightPrisonerList,
            barterVM.LeftItemList,
            barterVM.RightItemList,
            barterVM.LeftOtherList,
            barterVM.RightOtherList,
            barterVM.LeftTroopList,
            barterVM.RightTroopList,
            barterVM.LeftDiplomaticList,
            barterVM.RightDiplomaticList,
            barterVM.LeftGoldList,
            barterVM.RightGoldList,
        })
        {
            if (list == null) continue;

            foreach (var item in list)
            {
                if (item != null) yield return item;
            }
        }
    }

    private (string initiatorClanId, string responderClanId, string responderFactionId) AssignPeaceTradeLeaders(
        string initiatorPartyId, string responderPartyId, bool responderRulesKingdom)
    {
        var (initiatorClanId, responderClanId) = AssignDistinctClans(initiatorPartyId, responderPartyId);
        var responderFactionId = responderRulesKingdom ? TestEnvironment.CreateRegisteredObject<Kingdom>() : responderClanId;
        Server.Call(() =>
        {
            var initiator = Server.GetRegisteredObject<PartyBase>(initiatorPartyId);
            var responder = Server.GetRegisteredObject<PartyBase>(responderPartyId);

            // Stance keys order the two factions by id. The fixture creates both with id zero.
            initiator.LeaderHero.Clan.Id = new MBGUID(1);
            initiator.LeaderHero.Clan.SetLeader(initiator.LeaderHero);
            responder.LeaderHero.Clan.SetLeader(responder.LeaderHero);
            if (responderRulesKingdom)
            {
                var kingdom = Server.GetRegisteredObject<Kingdom>(responderFactionId);
                responder.LeaderHero.Clan.Kingdom = kingdom;
                kingdom.RulingClan = responder.LeaderHero.Clan;
            }
        });

        return (initiatorClanId, responderClanId, responderFactionId);
    }

    private string JoinBattleAgainstPlayerClan(EnvironmentInstance client, string partyId, string enemyClanId)
    {
        var pursuerId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var joinerId = GetMobilePartyId(Server, partyId);
        Server.Call(() =>
        {
            var pursuer = Server.GetRegisteredObject<MobileParty>(pursuerId);
            pursuer.ActualClan = Server.GetRegisteredObject<Clan>(enemyClanId);
            pursuer.LeaderHero.Clan = pursuer.ActualClan;
            Assert.False(pursuer.MapFaction.IsAtWarWith(Server.GetRegisteredObject<MobileParty>(joinerId).MapFaction));
        });

        var battle = CreateServerMapEvent(attackerId: pursuerId);
        client.Call(() =>
        {
            var party = client.GetRegisteredObject<PartyBase>(partyId);
            party.MapEventSide = client.GetRegisteredObject<MapEvent>(battle.MapEventId).DefenderSide;
        }, MapEventDisabledMethods);
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);

        Server.Call(() =>
        {
            EnsureEncounterModel();
            StartAcceptedSimulation(client, battle, joinerId);
            var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
            mapEvent.RetreatingSide = BattleSideEnum.Defender;
            mapEvent.BattleState = BattleState.AttackerVictory;
            Server.Resolve<IMessageBroker>().Publish(client.NetPeer, new NetworkAdvanceBattleSimulation(battle.MapEventId, 1));
            Assert.True(mapEvent.IsFinalized);
        }, BattleResultDisabledMethods);
        return pursuerId;
    }

    private static ConversationSentence GetRegisteredTradeOption()
    {
        var campaign = Campaign.Current;
        var behavior = new PlayerPartyInteractionCampaignBehavior();
        behavior.RegisterEvents();
        try
        {
            CampaignEvents.Instance.OnSessionStart(new CampaignGameStarter(campaign.GameMenuManager, campaign.ConversationManager));
            return Assert.Single(campaign.ConversationManager._sentences, line =>
                (line.Id == "coop_player_party_interaction_trade" || line.Id == "coop_player_party_interaction_trade_peace") &&
                line.RunCondition());
        }
        finally
        {
            CampaignEvents.OnSessionLaunchedEvent.ClearListeners(behavior);
        }
    }

    private static BarterVM OfferPeace(EnvironmentInstance client, string partyId,
        Dictionary<PartyBase, BarterData> barters)
    {
        BarterVM screen = null!;
        // The headless fixture has no body data for the troop portraits.
        var troopPortrait = AccessTools.Method(typeof(PlayerPartyRosterStackBarterable), nameof(PlayerPartyRosterStackBarterable.GetVisualIdentifier));
        client.Call(() =>
        {
            var party = client.GetRegisteredObject<PartyBase>(partyId);
            using var context = new BarterPlayerContext(party.LeaderHero, party.MobileParty);
            screen = new PlayerPartyBarterVM(barters[party], client.Resolve<IPlayerPartyTradeContext>());
            var peace = Assert.Single(screen.RightOtherList, item => item.Barterable is PlayerPartyPeaceBarterable);
            Assert.True(peace.IsItemTransferrable);
            screen.TransferItem(peace, false);
        }, new[] { troopPortrait });
        client.PumpGameThread();
        Assert.True(Assert.Single(client.NetworkSentMessages.GetMessages<NetworkPlayerPartyTradeOfferUpdated>()).OfferedPeace);
        return screen;
    }

    private void AssertPeaceBarterablesUnavailable(string initiatorPartyId, string responderPartyId)
    {
        Server.Call(() => Assert.Empty(GetPartyBarterables<PlayerPartyPeaceBarterable>(Server, initiatorPartyId, responderPartyId)));
    }

    private static T[] GetPartyBarterables<T>(EnvironmentInstance instance, string initiatorPartyId, string responderPartyId)
    {
        Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
        Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

        var barterData = new BarterData(
            initiatorParty.LeaderHero,
            responderParty.LeaderHero,
            initiatorParty,
            responderParty,
            null,
            0,
            false);

        PlayerPartyInteractionHandler.AddBarterGroups(barterData);
        PlayerPartyInteractionHandler.AddPartyBarterables(barterData, initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty);
        PlayerPartyInteractionHandler.AddPartyBarterables(barterData, responderParty.LeaderHero, initiatorParty.LeaderHero, responderParty, initiatorParty);

        return barterData.GetBarterables().OfType<T>().ToArray();
    }

    private void ReplaceResponderClanLeader(string responderPartyId)
    {
        var replacementLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(replacementLeaderId, out var replacementLeader));
            var responderClan = responderParty.LeaderHero.Clan;

            replacementLeader.Clan = responderClan;
            responderClan.SetLeader(replacementLeader);
            Assert.NotEqual(responderParty.LeaderHero, responderClan.Leader);
        });
    }
}
