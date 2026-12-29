using Common.Util;
using Coop.Core.Server.Services.Time.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Configuration;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using SandBox.View.Map;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Time;

/// <summary>
/// In these tests a travel click while paused moves the server to normal speed and tells every client, and a double click
/// at normal speed leaves the server there instead of fast forwarding.
/// </summary>
public class MapClickTimeControlTests : IDisposable
{
    private const string ControllerId = "MapClickPlayer";

    private readonly E2ETestEnvironment environment;
    private CampaignTimeControlMode? previousTimeMode;
    private readonly ModOptions previousOptions = ModConfigProvider.ModOptions;

    private EnvironmentInstance Server => environment.Server;
    private EnvironmentInstance Client => environment.Clients.First();

    public MapClickTimeControlTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
    }

    public void Dispose()
    {
        ModConfigProvider.ModOptions = previousOptions;

        // Server and clients share the static mode the TimeControlMode getter reads, so put it back for later tests.
        if (previousTimeMode is CampaignTimeControlMode mode)
            Server.Call(() => TimePatches.OverrideTimeControlMode(mode));

        environment.Dispose();
    }

    [Fact]
    public void MapClick_WhilePaused_ResumesTimeOnServerAndClients()
    {
        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData { MapClickChangesTime = true });
        ConnectPlayer();
        SetServerTimeControl(TimeControlEnum.Pause);

        WithMapScreen(mapScreen => mapScreen.HandleClickTimeChange(isDoubleClick: false));

        Server.Call(() => Assert.Equal(TimeControlEnum.Play_1x, Server.Resolve<ITimeControlInterface>().GetTimeControl()));
        foreach (var client in environment.Clients)
        {
            var change = Assert.Single(client.InternalMessages.GetMessages<NetworkChangeTimeControlMode>());
            Assert.Equal(TimeControlEnum.Play_1x, change.NewControlMode);
        }
    }

    [Fact]
    public void MapDoubleClick_WhilePlaying_DoesNotFastForwardServer()
    {
        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData { MapClickChangesTime = true });
        ConnectPlayer();
        SetServerTimeControl(TimeControlEnum.Play_1x);

        WithMapScreen(mapScreen =>
        {
            // Mode 2 would keep normal speed even without the patch.
            Assert.InRange(TaleWorlds.MountAndBlade.BannerlordConfig.MapDoubleClickBehavior, 0, 1);
            mapScreen.HandleClickTimeChange(isDoubleClick: true);
        });

        Server.Call(() => Assert.Equal(TimeControlEnum.Play_1x, Server.Resolve<ITimeControlInterface>().GetTimeControl()));
        foreach (var client in environment.Clients)
        {
            Assert.DoesNotContain(client.InternalMessages.GetMessages<NetworkChangeTimeControlMode>(),
                change => change.NewControlMode == TimeControlEnum.Play_2x);
        }
    }

    // Exercise the Harmony patch without building the map UI.
    private void WithMapScreen(Action<MapScreen> click)
    {
        // HandleClickTimeChange reads BannerlordConfig, whose static initializer asks the native layer for the system language
        var disabledMethods = new[] { AccessTools.Method(typeof(TaleWorlds.Engine.Utilities), nameof(TaleWorlds.Engine.Utilities.GetSystemLanguage)) };

        Client.Call(() =>
        {
            var mapScreen = (MapScreen)RuntimeHelpers.GetUninitializedObject(typeof(MapScreen));
            click(mapScreen);

            Assert.False(AllowedThread.IsThisThreadAllowed());
        }, disabledMethods);
    }

    // A connected player keeps the no-players unpause policy from holding the pause.
    private void ConnectPlayer()
    {
        var heroId = environment.CreateRegisteredObject<Hero>();
        var partyId = environment.CreateRegisteredObject<MobileParty>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetId(hero.CharacterObject, out string characterId));
            Assert.True(Server.ObjectManager.TryGetId(hero.Clan, out string clanId));

            Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(
                new Player(ControllerId, heroId, partyId, clanId, characterId)));
        });

        environment.ConnectRegisteredPlayer(Client, ControllerId);
    }

    private void SetServerTimeControl(TimeControlEnum mode)
    {
        Server.Call(() =>
        {
            previousTimeMode ??= Campaign.Current.TimeControlMode;
            Server.Resolve<ITimeControlInterface>().ServerSetTimeControl(mode);
            Assert.Equal(mode, Server.Resolve<ITimeControlInterface>().GetTimeControl());
        });

        foreach (var client in environment.Clients)
        {
            client.InternalMessages.Clear();
        }
    }
}
