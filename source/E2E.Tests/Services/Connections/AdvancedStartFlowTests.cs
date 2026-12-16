using Coop.Api.Messaging;
using Common.Util;
using Coop.Core.Client.Messages;
using Coop.Core.Server.Connections;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Connections.States;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.AdvancedStart.Data;
using GameInterface.Services.AdvancedStart.Interfaces;
using GameInterface.Services.AdvancedStart.Patches;
using HarmonyLib;
using Helpers;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Connections;

/// <summary>Verifies a start the server applies to a joining hero reaches players in the world and players still picking one.</summary>
public class AdvancedStartFlowTests : SyncTestBase, IDisposable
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
        AccessTools.Method(typeof(EquipmentHelper), nameof(EquipmentHelper.AssignHeroEquipmentFromEquipment)),
        AccessTools.Method(typeof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior),
            nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.GiveTroopsFromTree)),
        AccessTools.Method(typeof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior),
            nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior.GiveStartingCompanions)),
    };

    private readonly Harmony gameStartedPatches = new Harmony(nameof(AdvancedStartFlowTests));

    public AdvancedStartFlowTests(ITestOutputHelper output) : base(output)
    {
        // The environment leaves out the patches the game applies at game start.
        gameStartedPatches.CreateClassProcessor(typeof(AdvancedStartMethodPatches)).Patch();
    }

    public new void Dispose()
    {
        gameStartedPatches.UnpatchAll(gameStartedPatches.Id);
        base.Dispose();
    }

    [Fact]
    public void KingStart_ClientsSeeTheNewRuler_AndAPlayerStillPickingCanNoLongerTakeTheKingdom()
    {
        var worldClient = Clients.First();
        var pickingClient = Clients.Last();
        var lordPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var (kingdomId, cultureId) = CreateStartKingdom(lordPartyId);
        var townIds = new[] { CreateTown(lordPartyId, cultureId), CreateTown(lordPartyId, cultureId) };
        var king = CreatePlayer(null, "King");

        string startKingdomId = null!;
        Server.Call(() =>
        {
            startKingdomId = Server.GetRegisteredObject<Kingdom>(kingdomId).StringId;

            Server.Resolve<IMessageBroker>().Publish(this, new PlayerConnected(pickingClient.NetPeer));
            Server.Resolve<ConnectionCollection>().ConnectionStates[pickingClient.NetPeer].SetState<CreateCharacterState>();
            Server.SimulateMessage(pickingClient.NetPeer, new NetworkRequestAdvancedStartPolicy());
        });
        var opened = LastPolicySent();
        Assert.Contains(startKingdomId, opened.JoinableKingdomIds);
        Assert.DoesNotContain(startKingdomId, opened.PlayerRuledKingdomIds);

        // Nameplates and banners pick up the clan's new colours from this event.
        var kingdomChanges = new List<(Clan Clan, Kingdom OldKingdom, Kingdom NewKingdom)>();
        worldClient.Call(() => CampaignEvents.OnClanChangedKingdomEvent.AddNonSerializedListener(this,
            (clan, oldKingdom, newKingdom, _, _) => kingdomChanges.Add((clan, oldKingdom, newKingdom))));

        ApplyKingStart(king.HeroId, kingdomId);

        worldClient.Call(() =>
        {
            var clan = worldClient.GetRegisteredObject<Clan>(king.ClanId);
            var kingdom = worldClient.GetRegisteredObject<Kingdom>(kingdomId);
            Assert.Same(kingdom, clan.Kingdom);
            Assert.Same(clan, kingdom.RulingClan);
            Assert.Equal((clan, null, kingdom), Assert.Single(kingdomChanges));
            Assert.All(townIds, townId => Assert.Same(clan, worldClient.GetRegisteredObject<Town>(townId).OwnerClan));
        });
        Assert.Contains(startKingdomId, LastPolicySent().PlayerRuledKingdomIds);
    }

    [Fact]
    public void KingStart_LeavesAnotherPlayersTownAlone()
    {
        var lordPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var vassal = CreatePlayer(null, "Vassal");
        var (kingdomId, cultureId) = CreateStartKingdom(lordPartyId, vassal.MobilePartyId);
        // A king gets two towns, so vanilla would hand out both of these.
        var lordTownId = CreateTown(lordPartyId, cultureId);
        var vassalTownId = CreateTown(vassal.MobilePartyId, cultureId);
        var king = CreatePlayer(null, "King");

        ApplyKingStart(king.HeroId, kingdomId);

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.Same(instance.GetRegisteredObject<Clan>(king.ClanId), instance.GetRegisteredObject<Town>(lordTownId).OwnerClan);
                Assert.Same(instance.GetRegisteredObject<Clan>(vassal.ClanId), instance.GetRegisteredObject<Town>(vassalTownId).OwnerClan);
            });
        }
    }

    /// <summary>Creates a kingdom holding the given parties' clans, on a server that can run vanilla's starts.</summary>
    private (string KingdomId, string CultureId) CreateStartKingdom(params string[] partyIds)
    {
        BannerManager.Initialize();
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var cultureId = TestEnvironment.CreateRegisteredObject<CultureObject>();
        KingdomTestSetup.EnsureKingdomRegistered(Clients.Prepend(Server), kingdomId);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                foreach (var partyId in partyIds)
                {
                    KingdomTestSetup.PlaceClanInKingdom(
                        instance.GetRegisteredObject<MobileParty>(partyId).ActualClan,
                        instance.GetRegisteredObject<Kingdom>(kingdomId));
                }
            });
        }
        Server.Call(() =>
        {
            Server.GetRegisteredObject<Kingdom>(kingdomId).Culture = Server.GetRegisteredObject<CultureObject>(cultureId);
            Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(
                new CampaignBehaviorBase[] { new CampaignAdvancedStartingPlayerOptionsCampaignBehavior() }));
        });
        return (kingdomId, cultureId);
    }

    private void ApplyKingStart(string heroId, string kingdomId)
    {
        Server.Call(() => Assert.True(Server.Resolve<IAdvancedStartInterface>().ApplySelections(
            Server.GetRegisteredObject<Hero>(heroId),
            new[]
            {
                new AdvancedStartSelection("StartType", "king"),
                new AdvancedStartSelection("KingdomId", Server.GetRegisteredObject<Kingdom>(kingdomId).StringId),
            })), GameDataMethods);
    }

    // Towns in the harness have no neighbours, so vanilla picks the second starting fief by the kingdom's culture.
    private string CreateTown(string ownerPartyId, string cultureId)
    {
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                using var scope = new AllowedThread();
                var settlement = instance.GetRegisteredObject<Settlement>(settlementId);
                var town = instance.GetRegisteredObject<Town>(townId);
                settlement.SetSettlementComponent(town);
                settlement.Culture = instance.GetRegisteredObject<CultureObject>(cultureId);
                town.OwnerClan = instance.GetRegisteredObject<MobileParty>(ownerPartyId).ActualClan;
                town.IsOwnerUnassigned = false;
                Campaign.Current._towns.Add(town);
            });
        }
        return townId;
    }

    private AdvancedStartPolicy LastPolicySent() =>
        Server.NetworkSentImmediateMessages.GetMessages<NetworkAdvancedStartPolicy>().Last().Policy;
}
