using Coop.Api.Messaging;
using Common.Network.Messages;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Players;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.SiegeEvents;

/// <summary>
/// Shared setup for siege tests: a registered siege whose besieger camp holds the given parties on every instance,
/// the models siege teardown needs, and a player disconnect.
/// </summary>
public abstract class SiegeTestBase : MapEventTestBase
{
    protected SiegeTestBase(ITestOutputHelper output) : base(output)
    {
    }

    protected SiegeContext SetupSiege(params string[] attackerPartyIds)
    {
        var siegeEventId = TestEnvironment.CreateRegisteredObject<SiegeEvent>(SiegeCreationDisabledMethods);
        ConfigureSiegeTeardownModels();
        string? campId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<SiegeEvent>(siegeEventId, out var siegeEvent));
            Assert.True(Server.ObjectManager.TryGetId(siegeEvent.BesiegerCamp, out campId));
        });
        Assert.NotNull(campId);

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<BesiegerCamp>(campId!, out var camp));
                camp._besiegerParties.Clear();

                foreach (var partyId in attackerPartyIds)
                {
                    Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                    if (party.Ai == null)
                    {
                        using (new AllowedThread())
                        {
                            party.Ai = new MobilePartyAi(party);
                        }
                    }

                    party._besiegerCamp = camp;
                    camp._besiegerParties.Add(party);
                }

                camp._leaderParty = camp._besiegerParties[0];
                camp._faction = camp._leaderParty.MapFaction;
            });
        }

        return new SiegeContext(siegeEventId, campId!);
    }

    protected void ConfigureSiegeTeardownModels()
    {
        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                var models = Campaign.Current.Models.GetGameModels().ToList();
                models.Add(new DefaultEncounterModel());
                models.Add(new DefaultPartyImpairmentModel());
                models.Add(new DefaultPartyNavigationModel());
                var gameModels = new GameModels(models);

                instance.GameInstance.Game._gameModelManagers[typeof(GameModels)] = gameModels;
                Campaign.Current._gameModels = gameModels;
            });
        }
    }

    protected void DisconnectPlayer(
        EnvironmentInstance disconnectedClient,
        string controllerId)
    {
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, disconnectedClient.NetPeer);
            Server.Resolve<IMessageBroker>().Publish(
                this,
                new PlayerDisconnected(disconnectedClient.NetPeer, default));
        });
    }

    /// <summary>
    /// Makes the party the client's main party with no encounter, sitting in the siege strategies menu.
    /// </summary>
    protected static void ConfigureSiegeMenuClient(EnvironmentInstance client, string mainPartyId)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(mainPartyId, out var mainParty));
            Campaign.Current.MainParty = mainParty;
            Campaign.Current.PlayerEncounter = null;

            var gameStateManager = Game.Current.GameStateManager;
            var mapState = gameStateManager.CreateState<MapState>();
            var menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            menuContext.GameMenu = new GameMenu("menu_siege_strategies");
            mapState._menuContext = menuContext;
            gameStateManager._gameStates.Add(mapState);
        });
    }

    protected readonly record struct SiegeContext(string SiegeEventId, string CampId);
}
