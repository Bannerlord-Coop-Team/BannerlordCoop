#if COOP_NAVAL
using Autofac;
using Coop.Naval;
using Coop.Naval.AdvancedStarts.Patches;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.AdvancedStart.Data;
using GameInterface.Services.AdvancedStart.Interfaces;
using HarmonyLib;
using Helpers;
using NavalDLC.CampaignBehaviors;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Connections;

/// <summary>Verifies a War Sails start the server applies to a joining hero reaches the clients.</summary>
public class NavalAdvancedStartFlowTests : SyncTestBase, IDisposable
{
    // Gear, food, troops and companions come from game data the harness doesn't load.
    private static readonly MethodBase[] GameDataMethods =
    {
        AccessTools.Method(typeof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior),
            nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.AdjustStartingFood)),
        AccessTools.Method(typeof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior),
            nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.GetSuitableEquipmentSet)),
        AccessTools.Method(typeof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior),
            nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.AssignMainHeroEquipmentKeepingHorse)),
        AccessTools.Method(typeof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior),
            nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.GiveStartingCompanions)),
        AccessTools.Method(typeof(EquipmentHelper), nameof(EquipmentHelper.AssignHeroEquipmentFromEquipment)),
        AccessTools.Method(typeof(NavalAdvancedStartingPlayerOptionsCampaignBehavior),
            nameof(NavalAdvancedStartingPlayerOptionsCampaignBehavior.GiveTroopsFromTree)),
        AccessTools.Method(typeof(SettlementHelper), nameof(SettlementHelper.FindNearestSettlementToPoint)),
    };

    private readonly Harmony gameStartedPatches = new Harmony(nameof(NavalAdvancedStartFlowTests));

    public NavalAdvancedStartFlowTests(ITestOutputHelper output)
        : base(output, builder => builder.RegisterModule<CoopNavalModule>())
    {
        // The environment leaves out the patches the game applies at game start.
        gameStartedPatches.CreateClassProcessor(typeof(NavalAdvancedStartMethodPatches)).Patch();
    }

    public new void Dispose()
    {
        gameStartedPatches.UnpatchAll(gameStartedPatches.Id);
        base.Dispose();
    }

    [Fact]
    public void FleetAdmiralStart_ClientsSeeTheGoldHomeCastleAndShips()
    {
        var lordPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var (kingdomId, cultureId) = KingdomTestSetup.CreateKingdom(TestEnvironment, lordPartyId);
        var (castleSettlementId, castleId) = KingdomTestSetup.CreateFief(TestEnvironment, lordPartyId, cultureId, isCastle: true);
        var hullId = CreateShipHull(cultureId);
        var admiral = CreatePlayer(null, "Admiral");
        var worldClient = Clients.First();
        var kingdomChanges = new List<(Clan Clan, Kingdom NewKingdom)>();
        worldClient.Call(() => CampaignEvents.OnClanChangedKingdomEvent.AddNonSerializedListener(this,
            (clan, _, newKingdom, _, _) => kingdomChanges.Add((clan, newKingdom))));

        int goldBefore = 0;
        int startingGold = 0;
        Server.Call(() =>
        {
            Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(
                new CampaignBehaviorBase[] { new NavalAdvancedStartingPlayerOptionsCampaignBehavior() }));
            var hero = Server.GetRegisteredObject<Hero>(admiral.HeroId);
            goldBefore = hero.Gold;

            Assert.True(Server.Resolve<IAdvancedStartInterface>().ApplySelections(hero, new[]
            {
                new AdvancedStartSelection("StartType", "fleetadmiral"),
                new AdvancedStartSelection("KingdomId", Server.GetRegisteredObject<Kingdom>(kingdomId).StringId),
            }));
            startingGold = hero.Gold;
        }, GameDataMethods);
        TestEnvironment.FlushCoalescer();

        Assert.NotEqual(goldBefore, startingGold);
        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                var hero = client.GetRegisteredObject<Hero>(admiral.HeroId);
                Assert.Equal(startingGold, hero.Gold);
                Assert.Same(client.GetRegisteredObject<Settlement>(castleSettlementId), hero.BornSettlement);
                Assert.Same(hero.Clan, client.GetRegisteredObject<Town>(castleId).OwnerClan);
                Assert.Same(client.GetRegisteredObject<Kingdom>(kingdomId), hero.Clan.Kingdom);

                // Two medium ships and a light one.
                var ships = client.GetRegisteredObject<MobileParty>(admiral.MobilePartyId).Ships;
                Assert.Equal(3, ships.Count);
                Assert.All(ships, ship => Assert.Same(client.GetRegisteredObject<ShipHull>(hullId), ship.ShipHull));
            });
        }
        // The start joins through ChangeKingdomAction, which already fires the event.
        worldClient.Call(() => Assert.Equal(
            (worldClient.GetRegisteredObject<Clan>(admiral.ClanId), worldClient.GetRegisteredObject<Kingdom>(kingdomId)),
            Assert.Single(kingdomChanges)));
    }

    // The only hull of the culture, so the start gives it for every ship type.
    private string CreateShipHull(string cultureId)
    {
        var hullId = TestEnvironment.CreateRegisteredObject<ShipHull>();
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var hull = instance.GetRegisteredObject<ShipHull>(hullId);
                hull.MaxHitPoints = 100;
                hull.MaxSailHitPoints = 100;
                hull.AvailableSlots = new Dictionary<string, ShipSlot>().GetReadOnlyDictionary();
                instance.GetRegisteredObject<CultureObject>(cultureId).AvailableShipHulls = new MBList<ShipHull> { hull };
            });
        }
        return hullId;
    }
}
#endif
