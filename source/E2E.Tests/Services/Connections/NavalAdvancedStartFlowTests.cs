#if COOP_NAVAL
using Autofac;
using Common.Util;
using Coop.Naval;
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
using Xunit.Abstractions;

namespace E2E.Tests.Services.Connections;

/// <summary>Verifies a War Sails start the server applies to a joining hero reaches the clients.</summary>
public class NavalAdvancedStartFlowTests : SyncTestBase
{
    // Gear, food, troops, companions and ships come from game data the harness doesn't load.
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
        AccessTools.Method(typeof(NavalAdvancedStartingPlayerOptionsCampaignBehavior),
            nameof(NavalAdvancedStartingPlayerOptionsCampaignBehavior.GiveRandomShipsByType)),
        AccessTools.Method(typeof(SettlementHelper), nameof(SettlementHelper.FindNearestSettlementToPoint)),
    };

    public NavalAdvancedStartFlowTests(ITestOutputHelper output)
        : base(output, builder => builder.RegisterModule<CoopNavalModule>())
    {
    }

    [Fact]
    public void FleetAdmiralStart_ClientsSeeTheGoldHomeAndCastle()
    {
        BannerManager.Initialize();
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var lordPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var cultureId = TestEnvironment.CreateRegisteredObject<CultureObject>();
        var castleSettlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var castleId = TestEnvironment.CreateRegisteredObject<Town>();
        KingdomTestSetup.EnsureKingdomRegistered(Clients.Prepend(Server), kingdomId);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var lordClan = instance.GetRegisteredObject<MobileParty>(lordPartyId).ActualClan;
                KingdomTestSetup.PlaceClanInKingdom(lordClan, instance.GetRegisteredObject<Kingdom>(kingdomId));
                using var scope = new AllowedThread();
                var settlement = instance.GetRegisteredObject<Settlement>(castleSettlementId);
                var castle = instance.GetRegisteredObject<Town>(castleId);
                castle._isCastle = true;
                settlement.SetSettlementComponent(castle);
                castle.OwnerClan = lordClan;
                castle.IsOwnerUnassigned = false;
                Campaign.Current._castles.Add(castle);
            });
        }
        Server.Call(() => Server.GetRegisteredObject<Kingdom>(kingdomId).Culture = Server.GetRegisteredObject<CultureObject>(cultureId));
        var admiral = CreatePlayer(null, "Admiral");

        int startingGold = 0;
        Server.Call(() =>
        {
            Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(
                new CampaignBehaviorBase[] { new NavalAdvancedStartingPlayerOptionsCampaignBehavior() }));
            var hero = Server.GetRegisteredObject<Hero>(admiral.HeroId);

            Assert.True(Server.Resolve<IAdvancedStartInterface>().ApplySelections(hero, new[]
            {
                new AdvancedStartSelection("StartType", "fleetadmiral"),
                new AdvancedStartSelection("KingdomId", Server.GetRegisteredObject<Kingdom>(kingdomId).StringId),
            }));
            startingGold = hero.Gold;
        }, GameDataMethods);
        TestEnvironment.FlushCoalescer();

        Assert.InRange(startingGold, 25000, 75000);
        foreach (var client in Clients)
        {
            client.Call(() =>
            {
                var hero = client.GetRegisteredObject<Hero>(admiral.HeroId);
                Assert.Equal(startingGold, hero.Gold);
                Assert.Same(client.GetRegisteredObject<Settlement>(castleSettlementId), hero.BornSettlement);
                Assert.Same(hero.Clan, client.GetRegisteredObject<Town>(castleId).OwnerClan);
                Assert.Same(client.GetRegisteredObject<Kingdom>(kingdomId), hero.Clan.Kingdom);
            });
        }
    }
}
#endif
