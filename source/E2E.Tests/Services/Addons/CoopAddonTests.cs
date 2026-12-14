using Common.Commands;
using Coop.Api;
using E2E.TestAddon;
using E2E.Tests.Environment;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Addons;

/// <summary>Covers a mod's coop addon end to end, using the test addon every environment loads.</summary>
public class CoopAddonTests : IDisposable
{
    E2ETestEnvironment TestEnvironment { get; }

    public CoopAddonTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
    }

    public void Dispose()
    {
        TestEnvironment.Dispose();
    }

    [Fact]
    public void ServerSendsAddonMessage_EveryClientReceivesIt()
    {
        var server = TestEnvironment.Server;

        server.Call(() => server.Resolve<ICoopNetwork>().SendAll(new NetworkAddonEcho("hello")));

        foreach (var client in TestEnvironment.Clients)
        {
            Assert.Equal(new[] { "hello" }, client.Resolve<AddonEchoHandler>().Received);
        }
    }

    [Fact]
    public void ClientSendsToServer_OnlyTheServerReceivesIt()
    {
        var server = TestEnvironment.Server;
        var sender = TestEnvironment.Clients.First();

        sender.Call(() => sender.Resolve<ICoopNetwork>().SendToServer(new NetworkAddonEcho("hello")));

        Assert.Equal(new[] { "hello" }, server.Resolve<AddonEchoHandler>().Received);
        foreach (var client in TestEnvironment.Clients)
        {
            Assert.Empty(client.Resolve<AddonEchoHandler>().Received);
        }
    }

    [Fact]
    public void ServerSendsToAllExceptOneClient_OnlyTheOtherClientsReceiveIt()
    {
        var server = TestEnvironment.Server;
        var excluded = TestEnvironment.Clients.First();

        server.Call(() => server.Resolve<ICoopNetwork>().SendAllExcept(excluded.NetPeer, new NetworkAddonEcho("hello")));

        Assert.Empty(excluded.Resolve<AddonEchoHandler>().Received);
        foreach (var client in TestEnvironment.Clients.Skip(1))
        {
            Assert.Equal(new[] { "hello" }, client.Resolve<AddonEchoHandler>().Received);
        }
    }

    [Fact]
    public void ServerCreatesAddonObjectAndSetsSyncedField_EveryClientGetsTheValue()
    {
        var server = TestEnvironment.Server;
        string? thingId = null;

        server.Call(() =>
        {
            var thing = new AddonThing();
            Assert.True(server.ObjectManager.TryGetId(thing, out thingId));

            thing.SetValue(42);
        });

        Assert.NotNull(thingId);
        foreach (var client in TestEnvironment.Clients)
        {
            Assert.True(client.ObjectManager.TryGetObject<AddonThing>(thingId, out var thing));
            Assert.Equal(42, thing.Value);
        }
    }

    [Fact]
    public void TryActAsPlayer_MakesMainHeroAndMainPartyThatPlayersUntilDisposed()
    {
        var server = TestEnvironment.Server;
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        server.Call(() =>
        {
            var party = server.GetRegisteredObject<MobileParty>(partyId);
            var hero = party.LeaderHero;
            Assert.True(server.ObjectManager.TryGetId(hero, out var heroId));
            Assert.True(server.Resolve<IPlayerManager>().AddPlayer(new Player("Actor", heroId, partyId, null, null)));
            var players = server.Resolve<ICoopPlayers>();

            Assert.True(players.TryActAsPlayer(heroId, out var scope));
            using (scope)
            {
                Assert.Same(hero, Hero.MainHero);
                Assert.Same(party, MobileParty.MainParty);
            }

            Assert.NotSame(hero, Hero.MainHero);
            Assert.False(players.TryActAsPlayer("UnknownHero", out _));
        });
    }

    // The test addon's DuplicateAddonCommand also claims coop.addons.list, so this checks co-op's own command won.
    [Fact]
    public void AddonsListCommand_ListsTheLoadedTestAddon()
    {
        var addonName = typeof(AddonPatchTarget).Assembly.GetName();

        foreach (var instance in TestEnvironment.Clients.Append(TestEnvironment.Server))
        {
            var result = instance.Resolve<ICoopCommandRegistry>()
                .ProcessCommand("coop.addons.list", new CoopCommandArgsFactory().FromValues(Array.Empty<string>()));

            Assert.True(result.Succeeded);
            Assert.Contains($"  {addonName.Name} {addonName.Version}", result.Output);
        }
    }

    [Fact]
    public void AddonCommand_RunsThroughTheCommandRegistry()
    {
        var result = TestEnvironment.Server.Resolve<ICoopCommandRegistry>()
            .ProcessCommand("coop.testaddon.echo", new CoopCommandArgsFactory().FromValues(new[] { "hello" }));

        Assert.Equal("hello", result.Output);
    }

    [Fact]
    public void AddonPatchWithoutCategory_AppliesUnderTheAddonsOwnHarmonyId()
    {
        var describe = AccessTools.Method(typeof(AddonPatchTarget), nameof(AddonPatchTarget.Describe));
        var patch = Assert.Single(Harmony.GetPatchInfo(describe).Postfixes);

        Assert.Equal("Bannerlord.Coop.Addon.E2E.TestAddon", patch.owner);
        Assert.Equal("patched", AddonPatchTarget.Describe());
    }
}
