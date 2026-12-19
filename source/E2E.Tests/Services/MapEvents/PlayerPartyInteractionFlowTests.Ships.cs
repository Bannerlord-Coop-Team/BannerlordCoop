using Common.Network;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.TroopRosters.Data;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.ViewModelCollection.Barter;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace E2E.Tests.Services.MapEvents;

// Ship trades between players. Shares the party and trade setup of PlayerPartyInteractionFlowTests.
public partial class PlayerPartyInteractionFlowTests
{
    [Fact]
    public void ShipTrade_Accepted_MovesTheShipAnchorsItAtTheNearestPortAndRedrawsBothFleets()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var shipId = GiveShips(initiatorPartyId, 2)[0];
        var unportedId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var nearPortId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var farPortId = TestEnvironment.CreateRegisteredObject<Settlement>();
        Server.Call(() => UseDistances(
            (Server.GetRegisteredObject<Settlement>(unportedId), 1f, false),
            (Server.GetRegisteredObject<Settlement>(nearPortId), 2f, true),
            (Server.GetRegisteredObject<Settlement>(farPortId), 3f, true)));
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        OfferShips(client1, sessionId, initiatorPartyId, shipId);
        // As if the map had drawn both fleets, so only the trade can mark them for a redraw.
        client2.Call(() =>
        {
            client2.GetRegisteredObject<PartyBase>(initiatorPartyId).MobileParty.OnNavalVisualsUpdated();
            client2.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty.OnNavalVisualsUpdated();
        });
        Server.NetworkSentMessages.Clear();
        // The nearest-settlement search only counts distances under twice the map diagonal, which the headless campaign leaves at 0.
        var mapDiagonal = Campaign.MapDiagonal;
        Campaign.MapDiagonal = 100f;
        try
        {
            AcceptTrade(client1, client2, sessionId);
        }
        finally
        {
            Campaign.MapDiagonal = mapDiagonal;
        }

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.TradeAccepted, ended.OutcomeType);
        Server.Call(() =>
        {
            var responderParty = Server.GetRegisteredObject<PartyBase>(responderPartyId);
            Assert.Same(responderParty, Server.GetRegisteredObject<Ship>(shipId).Owner);
            Assert.True(responderParty.MobileParty.Anchor.IsAtSettlement(Server.GetRegisteredObject<Settlement>(nearPortId)));
        });
        // The other client gets the owner through sync, and both fleets it draws changed ships.
        client2.PumpGameThread();
        client2.Call(() =>
        {
            var responderParty = client2.GetRegisteredObject<PartyBase>(responderPartyId);
            Assert.Same(responderParty, client2.GetRegisteredObject<Ship>(shipId).Owner);
            Assert.True(client2.GetRegisteredObject<PartyBase>(initiatorPartyId).MobileParty.IsNavalVisualDirty);
            Assert.True(responderParty.MobileParty.IsNavalVisualDirty);
        });
    }

    // Each party at sea has to end the trade with a ship, which may be one it receives, so a swap of last ships goes through.
    // On land a party may give its last ship away, which clears its anchor, while a party that ends with ships keeps its anchor.
    [Theory]
    [InlineData(1, 1, 1, 1, true, true)] // Swap of last ships at sea.
    [InlineData(1, 1, 1, 1, false, true)] // Swap of last ships on land.
    [InlineData(1, 0, 1, 0, false, true)] // Initiator gives its last ship away on land.
    [InlineData(1, 1, 1, 0, true, false)] // Initiator gives its last ship away at sea.
    [InlineData(1, 1, 0, 1, true, false)] // Responder gives its last ship away at sea.
    public void ShipTrade_ServerApply_RefusesOnlyWhenAPartyAtSeaEndsWithoutAShip(
        int initiatorShipCount, int responderShipCount, int initiatorOfferCount, int responderOfferCount, bool atSea, bool expectedAccepted)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var initiatorShipIds = GiveShips(initiatorPartyId, initiatorShipCount);
        var responderShipIds = GiveShips(responderPartyId, responderShipCount);
        var portId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        OfferShips(client1, sessionId, initiatorPartyId, initiatorShipIds.Take(initiatorOfferCount).ToArray());
        OfferShips(client2, sessionId, responderPartyId, responderShipIds.Take(responderOfferCount).ToArray());
        Server.Call(() =>
        {
            var parties = new[] { initiatorPartyId, responderPartyId }.Select(id => Server.GetRegisteredObject<PartyBase>(id).MobileParty).ToArray();
            if (atSea)
            {
                // The parties put to sea after offering, so only the server's check stands between them and the trade.
                foreach (var party in parties)
                    party._isCurrentlyAtSea = true;
                return;
            }

            UseNavalMap();
            var port = Server.GetRegisteredObject<Settlement>(portId);
            port.PortPosition = new CampaignVec2(new Vec2(10f, 10f), isOnLand: false)
            {
                _faceCache = new PathFaceRecord(1, 0, 0),
                _isPositionCacheValid = true,
            };
            // A party without ships has no anchor, so only the trade can give one to a party's first fleet.
            foreach (var party in parties.Where(party => party.Party.Ships.Count > 0))
            {
                party.Anchor.Settlement = port;
                Assert.True(party.Anchor.IsValid);
            }
        });
        Server.NetworkSentMessages.Clear();
        AcceptTrade(client1, client2, sessionId);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(expectedAccepted ? PlayerPartyInteractionOutcomeType.TradeAccepted : PlayerPartyInteractionOutcomeType.TradeDeclined, ended.OutcomeType);
        Assert.Equal(expectedAccepted ? PlayerPartyTradeRefusedReason.None : PlayerPartyTradeRefusedReason.LastShipAtSea, ended.TradeRefusedReason);
        Server.Call(() =>
        {
            var initiatorParty = Server.GetRegisteredObject<PartyBase>(initiatorPartyId);
            var responderParty = Server.GetRegisteredObject<PartyBase>(responderPartyId);
            var initiatorShipOwner = expectedAccepted ? responderParty : initiatorParty;
            var responderShipOwner = expectedAccepted ? initiatorParty : responderParty;
            foreach (var shipId in initiatorShipIds.Take(initiatorOfferCount))
                Assert.Same(initiatorShipOwner, Server.GetRegisteredObject<Ship>(shipId).Owner);
            foreach (var shipId in responderShipIds.Take(responderOfferCount))
                Assert.Same(responderShipOwner, Server.GetRegisteredObject<Ship>(shipId).Owner);
            if (atSea) return;

            // Docking a first fleet is covered by ShipTrade_Accepted_MovesTheShipAnchorsItAtTheNearestPortAndRedrawsBothFleets.
            if (initiatorShipCount > 0)
                Assert.Equal(initiatorParty.Ships.Count > 0, initiatorParty.MobileParty.Anchor.IsValid);
            if (responderShipCount > 0)
                Assert.Equal(responderParty.Ships.Count > 0, responderParty.MobileParty.Anchor.IsValid);
        });
    }

    [Fact]
    public void ShipTrade_BarterData_OffersEachTradeableShipInTheShipsGroup()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var shipIds = GiveShips(initiatorPartyId, 2);

        Server.Call(() =>
        {
            var initiatorParty = Server.GetRegisteredObject<PartyBase>(initiatorPartyId);
            var responderParty = Server.GetRegisteredObject<PartyBase>(responderPartyId);
            var tradeableShip = Server.GetRegisteredObject<Ship>(shipIds[0]);
            Server.GetRegisteredObject<Ship>(shipIds[1]).IsUsedByQuest = true;

            var barterData = new BarterData(initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty, null, 0, false);
            InvokeAddBarterGroups(barterData);
            InvokeAddPartyBarterables(barterData, initiatorParty.LeaderHero, responderParty.LeaderHero, initiatorParty, responderParty);

            var offered = Assert.Single(barterData.GetBarterables().OfType<PlayerPartyShipBarterable>());
            Assert.Same(tradeableShip, offered.Ship);
            Assert.IsType<PlayerPartyShipBarterGroup>(offered.Group);
        });
    }

    // Offering a ship is never refused on click, so a swap can start, and accepting is what checks the ships each party ends with.
    [Theory]
    [InlineData(1, 1, 1, 1, null)] // Swap of last ships.
    [InlineData(1, 1, 1, 0, true)] // Initiator gives its last ship away.
    [InlineData(1, 1, 0, 1, false)] // Responder gives its last ship away.
    public void ShipTrade_Accept_IsRefusedWhileItLeavesAPartyAtSeaWithoutAShip(
        int initiatorShipCount, int responderShipCount, int initiatorOfferCount, int responderOfferCount, bool? initiatorLeftWithoutShip)
    {
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        var initiatorShipIds = GiveShips(initiatorPartyId, initiatorShipCount);
        var responderShipIds = GiveShips(responderPartyId, responderShipCount);
        var sessionId = StartTrade(client1, client2, initiatorPartyId, responderPartyId);
        client1.Call(() =>
        {
            client1.GetRegisteredObject<PartyBase>(initiatorPartyId).MobileParty._isCurrentlyAtSea = true;
            client1.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty._isCurrentlyAtSea = true;
        });

        RunOnBarterScreen(
            client1,
            initiatorPartyId,
            responderPartyId,
            data => AddShips(client1, data, initiatorShipIds.Concat(responderShipIds).ToArray()),
            barterVM =>
            {
                var trade = client1.Resolve<IPlayerPartyTradeContext>();
                foreach (var shipId in initiatorShipIds.Take(initiatorOfferCount))
                    OfferLocalItem(barterVM, ((PlayerPartyBarterVM)barterVM).RightShipList.Single(item => IsShip(item.Barterable, client1, shipId)), 1);
                trade.ApplyOfferUpdate(new NetworkPlayerPartyTradeOfferUpdated(
                    sessionId, responderPartyId, Array.Empty<ItemRosterElementData>(), Array.Empty<TroopRosterElementData>(),
                    offeredShips: responderShipIds.Take(responderOfferCount).ToArray()));

                client1.Resolve<IPlayerPartyTradeSender>().Accept();
                Assert.Equal(initiatorLeftWithoutShip == null, trade.LocalAccepted);

                var offeredShips = barterVM.LeftOfferList.Concat(barterVM.RightOfferList)
                    .Select(item => item.Barterable)
                    .OfType<PlayerPartyShipBarterable>()
                    .ToArray();
                var expectedParty = initiatorLeftWithoutShip switch
                {
                    true => client1.GetRegisteredObject<PartyBase>(initiatorPartyId),
                    false => client1.GetRegisteredObject<PartyBase>(responderPartyId),
                    null => null,
                };
                var localParty = client1.GetRegisteredObject<PartyBase>(initiatorPartyId);
                Assert.Same(expectedParty, PlayerPartyShipBarterable.FindPartyLeftWithoutShipAtSea(localParty, offeredShips));
            },
            createScreen: data => new PlayerPartyBarterVM(data, client1.Resolve<IPlayerPartyTradeContext>()));
    }

    [Fact]
    public void ShipTrade_OfferUpdate_ShowsTheShipOfferedOnTheOtherClient()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var shipIds = GiveShips(initiatorPartyId, 2);
        StartTrade(client1, client2, initiatorPartyId, responderPartyId);

        PlayerPartyBarterVM responderScreen = null!;
        RunOnBarterScreen(
            client2,
            responderPartyId,
            initiatorPartyId,
            data => AddShips(client2, data, shipIds),
            barterVM => responderScreen = (PlayerPartyBarterVM)barterVM,
            createScreen: data => new PlayerPartyBarterVM(data, client2.Resolve<IPlayerPartyTradeContext>()));

        RunOnBarterScreen(
            client1,
            initiatorPartyId,
            responderPartyId,
            data => AddShips(client1, data, shipIds),
            barterVM =>
            {
                var ship = ((PlayerPartyBarterVM)barterVM).RightShipList.Single(item => IsShip(item.Barterable, client1, shipIds[0]));
                OfferLocalItem(barterVM, ship, 1);
                // Sent inside the call, so client2 applies it while the screen is open.
                client1.Resolve<IPlayerPartyTradeSender>().Flush();
            },
            createScreen: data => new PlayerPartyBarterVM(data, client1.Resolve<IPlayerPartyTradeContext>()));

        client2.Call(() =>
        {
            // The initiator's ships sit in the other trader's column on the responder's screen.
            var ships = responderScreen.LeftShipList;
            Assert.True(ships.Single(item => IsShip(item.Barterable, client2, shipIds[0])).IsOffered);
            Assert.False(ships.Single(item => IsShip(item.Barterable, client2, shipIds[1])).IsOffered);
        });
        client2.PumpGameThread();
    }

    // Gives a party new ships on the server, which syncs their owner to the clients.
    private string[] GiveShips(string partyId, int count)
    {
        var shipIds = Enumerable.Range(0, count).Select(_ => TestEnvironment.CreateRegisteredObject<Ship>()).ToArray();
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<PartyBase>(partyId);
            foreach (var shipId in shipIds)
                ChangeShipOwnerAction.ApplyByProduction(party, Server.GetRegisteredObject<Ship>(shipId));
        });
        foreach (var client in Clients) client.PumpGameThread();

        // Barter items show the ship's name and look up its thumbnail by mission ship id, which the registered test hulls lack.
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                foreach (var shipId in shipIds)
                {
                    var ship = instance.GetRegisteredObject<Ship>(shipId);
                    ship._name = new TextObject("Trade ship");
                    ship.ShipHull.MissionShipObjectId = "trade_ship";
                }
            });
        }

        return shipIds;
    }

    // Puts the ships, each offered by the trader that owns it, in their own group on either trader's barter screen.
    private static void AddShips(EnvironmentInstance client, BarterData barterData, string[] shipIds)
    {
        barterData.AddBarterGroup(new PlayerPartyShipBarterGroup());
        foreach (var shipId in shipIds)
        {
            var ship = client.GetRegisteredObject<Ship>(shipId);
            var barterable = ship.Owner == barterData.OffererParty
                ? new PlayerPartyShipBarterable(barterData.OffererHero, barterData.OtherHero, barterData.OffererParty, barterData.OtherParty, ship)
                : new PlayerPartyShipBarterable(barterData.OtherHero, barterData.OffererHero, barterData.OtherParty, barterData.OffererParty, ship);

            barterData.AddBarterable<PlayerPartyShipBarterGroup>(barterable, false);
        }
    }

    private static bool IsShip(Barterable barterable, EnvironmentInstance client, string shipId)
        => barterable is PlayerPartyShipBarterable ship && ship.Ship == client.GetRegisteredObject<Ship>(shipId);

    private static void OfferShips(EnvironmentInstance client, string sessionId, string partyId, params string[] shipIds)
        => client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeOfferUpdated(
            sessionId, partyId, Array.Empty<ItemRosterElementData>(), Array.Empty<TroopRosterElementData>(), offeredShips: shipIds)));

    private static void AcceptTrade(EnvironmentInstance client1, EnvironmentInstance client2, string sessionId)
    {
        client1.Call(() => client1.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
        client2.Call(() => client2.Resolve<INetwork>().SendAll(new NetworkPlayerPartyTradeAcceptChanged(sessionId, accepted: true)));
    }

    // Call inside Server.Call. The headless campaign has no map to measure on, so each settlement gets a fixed distance from any party.
    private void UseDistances(params (Settlement Settlement, float Distance, bool HasPort)[] settlements)
    {
        var distances = new Mock<MapDistanceModel>();
        // The harness doesn't list created settlements in Settlement.All, which the search walks.
        var allSettlements = new MBList<Settlement>(Settlement.All ?? new MBList<Settlement>());
        foreach (var (settlement, distance, hasPort) in settlements)
        {
            allSettlements.Add(settlement);
            settlement.HasPort = hasPort;
            float landRatio;
            distances
                .Setup(model => model.GetDistance(It.IsAny<MobileParty>(), settlement, It.IsAny<bool>(), It.IsAny<MobileParty.NavigationType>(), out landRatio))
                .Returns(distance);
        }
        Campaign.Current.CampaignObjectManager.Settlements = allSettlements;

        var models = Campaign.Current.Models.GetGameModels().ToList();
        models.Add(distances.Object);
        var gameModels = new GameModels(models);
        Server.GameInstance.Game._gameModelManagers[typeof(GameModels)] = gameModels;
        Campaign.Current._gameModels = gameModels;
    }
}
