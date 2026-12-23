using Common.Network;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.TroopRosters.Data;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.ViewModelCollection.Barter;

namespace E2E.Tests.Services.MapEvents;

// Regular prisoner trades between players. Shares the party and trade setup of PlayerPartyInteractionFlowTests.
public partial class PlayerPartyInteractionFlowTests
{
    private const int PrisonerStackSize = 5;

    [Fact]
    public void PrisonerTrade_BarterData_OffersRegularPrisonersByTheStackBesideHeroPrisoners()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var prisonerTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var prisonerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            var initiatorParty = Server.GetRegisteredObject<PartyBase>(initiatorPartyId);
            var responderParty = Server.GetRegisteredObject<PartyBase>(responderPartyId);
            var prisonerTroop = Server.GetRegisteredObject<CharacterObject>(prisonerTroopId);
            initiatorParty.PrisonRoster.AddToCounts(prisonerTroop, PrisonerStackSize);
            initiatorParty.PrisonRoster.AddToCounts(Server.GetRegisteredObject<Hero>(prisonerHeroId).CharacterObject, 1);

            var barterData = new BarterData(initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty, null, 0, false);
            PlayerPartyInteractionHandler.AddBarterGroups(barterData);
            PlayerPartyInteractionHandler.AddPartyBarterables(barterData, initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty);

            var stack = Assert.Single(barterData.GetBarterables().OfType<PlayerPartyPrisonerBarterable>());
            Assert.Same(prisonerTroop, stack.TroopRosterElement.Character);
            Assert.Equal(PrisonerStackSize, stack.MaxAmount);
            Assert.IsType<PrisonerBarterGroup>(stack.Group);
            // The hero stays vanilla's prisoner barterable, so it isn't offered a second time as a stack.
            Assert.Single(barterData.GetBarterables().OfType<TransferPrisonerBarterable>());
        });
    }

    [Fact]
    public void PrisonerTrade_OfferUpdate_ShowsTheOfferedCountOnTheOtherClient()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var prisonerTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        BarterVM responderScreen = null!;
        RunOnBarterScreen(
            client2,
            responderPartyId,
            initiatorPartyId,
            data => AddInitiatorPrisoners(client2, data, initiatorIsOfferer: false, prisonerTroopId),
            barterVM => responderScreen = barterVM);

        RunOnBarterScreen(
            client1,
            initiatorPartyId,
            responderPartyId,
            data => AddInitiatorPrisoners(client1, data, initiatorIsOfferer: true, prisonerTroopId),
            barterVM =>
            {
                OfferLocalItem(barterVM, Assert.Single(barterVM.RightPrisonerList), 3);
                // Sent inside the call, so client2 applies it while the screen is open.
                client1.Resolve<IPlayerPartyTradeSender>().Flush();
            });

        client2.Call(() =>
        {
            // The initiator's prisoners sit in the other trader's column on the responder's screen.
            var prisoners = Assert.Single(responderScreen.LeftPrisonerList);
            Assert.True(prisoners.IsOffered);
            Assert.Equal(3, prisoners.CurrentOfferedAmount);
        });
        client2.PumpGameThread();
    }

    [Fact]
    public void PrisonerTrade_Accepted_MovesTheOfferedRegularPrisonersHealthyFirst()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var prisonerTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        // 2 healthy and 3 wounded, so offering 3 moves both healthy prisoners and 1 wounded one.
        Server.Call(() => Server.GetRegisteredObject<PartyBase>(initiatorPartyId).PrisonRoster.AddToCounts(
            Server.GetRegisteredObject<CharacterObject>(prisonerTroopId), PrisonerStackSize, false, 3));
        TestEnvironment.PumpAndFlush();
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId,
            initiatorPartyId,
            Array.Empty<ItemRosterElementData>(),
            Array.Empty<TroopRosterElementData>(),
            offeredPrisoners: new[] { new TroopRosterElementData(client1.GetHandle<CharacterObject>(prisonerTroopId), 3, 0, 0) })));
        Server.NetworkSentMessages.Clear();
        AcceptTrade(client1, client2, sessionId);
        // The server replicates both roster changes to the clients.
        TestEnvironment.PumpAndFlush();

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        foreach (var instance in new[] { Server }.Concat(Clients))
        {
            instance.Call(() =>
            {
                var prisonerTroop = instance.GetRegisteredObject<CharacterObject>(prisonerTroopId);
                var initiatorStack = GetPrisonerStack(instance.GetRegisteredObject<PartyBase>(initiatorPartyId), prisonerTroop);
                var responderStack = GetPrisonerStack(instance.GetRegisteredObject<PartyBase>(responderPartyId), prisonerTroop);
                Assert.Equal((2, 2), (initiatorStack.Number, initiatorStack.WoundedNumber));
                Assert.Equal((3, 1), (responderStack.Number, responderStack.WoundedNumber));
            });
        }
    }

    private static TroopRosterElement GetPrisonerStack(PartyBase party, CharacterObject troop)
        => party.PrisonRoster.GetElementCopyAtIndex(party.PrisonRoster.FindIndexOfTroop(troop));

    // Puts a stack of the initiator's regular prisoners on either trader's barter screen.
    private static void AddInitiatorPrisoners(EnvironmentInstance client, BarterData barterData, bool initiatorIsOfferer, string prisonerTroopId)
    {
        var prisoners = new TroopRosterElement(client.GetRegisteredObject<CharacterObject>(prisonerTroopId)) { _number = PrisonerStackSize };
        var barterable = initiatorIsOfferer
            ? new PlayerPartyPrisonerBarterable(barterData.OffererHero, barterData.OtherHero, barterData.OffererParty, barterData.OtherParty, prisoners)
            : new PlayerPartyPrisonerBarterable(barterData.OtherHero, barterData.OffererHero, barterData.OtherParty, barterData.OffererParty, prisoners);

        barterData.AddBarterable<PrisonerBarterGroup>(barterable, false);
    }
}
