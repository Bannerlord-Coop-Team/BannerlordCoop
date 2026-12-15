using Common.Messaging;
using Common.Network;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.Services.Party.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Party;

/// <summary>
/// The host option that lets players execute regular (non-hero) prisoners from the party screen.
/// </summary>
public class RegularPrisonerExecutionTests : IDisposable
{
    private const PartyScreenLogic.TroopType Prisoner = PartyScreenLogic.TroopType.Prisoner;
    private const PartyScreenLogic.PartyRosterSide Right = PartyScreenLogic.PartyRosterSide.Right;

    private E2ETestEnvironment TestEnvironment { get; }
    private EnvironmentInstance Server => TestEnvironment.Server;
    private EnvironmentInstance Client => TestEnvironment.Clients.First();

    private readonly ModOptions previousOptions = ModConfigProvider.ModOptions;

    public RegularPrisonerExecutionTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output, numClients: 2);
    }

    public void Dispose()
    {
        ModConfigProvider.ModOptions = previousOptions;
        TestEnvironment.Dispose();
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void IsExecutable_ForRegularPrisoner_FollowsHostOptions(
        bool regularPrisonerExecutions,
        bool heroExecutions,
        bool expected)
    {
        SetOptions(regularPrisonerExecutions, heroExecutions);
        var fixture = CreateFixture(healthy: 1);

        Client.Call(() =>
        {
            Assert.True(Client.ObjectManager.TryGetObject<CharacterObject>(fixture.PrisonerId, out var prisoner));

            Assert.Equal(expected, new PartyScreenLogic().IsExecutable(Prisoner, prisoner, Right));
        });
    }

    [Fact]
    public void PartyScreenExecution_RemovesOnePrisoner_OnServerAndEveryClient()
    {
        SetOptions(regularPrisonerExecutions: true);
        var fixture = CreateFixture(healthy: 3);
        var otherPartyId = CreateOtherParty(fixture.PrisonerId, count: 3);
        int heroExecutions = 0;
        void CountHeroExecution(MessagePayload<HeroExecuted> _) => heroExecutions++;
        var clientBroker = Client.Resolve<IMessageBroker>();
        clientBroker.Subscribe<HeroExecuted>(CountHeroExecution);

        try
        {
            Client.Call(() =>
            {
                Assert.True(Client.ObjectManager.TryGetObject<Hero>(fixture.HeroId, out var hero));
                Assert.True(Client.ObjectManager.TryGetObject<CharacterObject>(fixture.PrisonerId, out var prisoner));
                var logic = new PartyScreenLogic();
                logic.PrisonerRosters[(int)Right] = hero.PartyBelongedTo.PrisonRoster;

                var command = new PartyScreenLogic.PartyCommand();
                command.FillForExecuteTroop(Right, Prisoner, prisoner);
                logic.AddCommand(command);

                // The screen shows the server's removal once it replicates, so nothing changes here yet.
                Assert.Equal(3, hero.PartyBelongedTo.PrisonRoster.GetTroopCount(prisoner));
            });
            TestEnvironment.FlushCoalescer();
        }
        finally
        {
            clientBroker.Unsubscribe<HeroExecuted>(CountHeroExecution);
        }

        Assert.Equal(0, heroExecutions);
        AssertPrisonersEverywhere(fixture, total: 2, wounded: 0);
        AssertOtherPartyPrisoners(otherPartyId, fixture.PrisonerId, total: 3);
    }

    [Fact]
    public void WoundedPrisoners_AreExecutedLast()
    {
        SetOptions(regularPrisonerExecutions: true);
        var fixture = CreateFixture(healthy: 1, wounded: 2);

        Request(fixture.PrisonerId);
        AssertPrisonersEverywhere(fixture, total: 2, wounded: 2);

        Request(fixture.PrisonerId);
        AssertPrisonersEverywhere(fixture, total: 1, wounded: 1);
    }

    [Fact]
    public void SecondRequest_ForLastPrisoner_DoesNothing()
    {
        SetOptions(regularPrisonerExecutions: true);
        var fixture = CreateFixture(healthy: 1);
        var otherPartyId = CreateOtherParty(fixture.PrisonerId, count: 2);

        // A second execution sent before the first removal reached the client.
        Request(fixture.PrisonerId, times: 2);

        AssertPrisonersEverywhere(fixture, total: 0, wounded: 0);
        AssertOtherPartyPrisoners(otherPartyId, fixture.PrisonerId, total: 2);
    }

    private static void SetOptions(bool regularPrisonerExecutions, bool heroExecutions = true)
    {
        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData
        {
            EnableHeroExecutions = heroExecutions,
            EnableRegularPrisonerExecutions = regularPrisonerExecutions,
        });
    }

    private PrisonerFixture CreateFixture(int healthy, int wounded = 0)
    {
        PrisonerFixture fixture = default;
        Server.Call(() =>
        {
            var party = GameObjectCreator.CreateInitializedObject<MobileParty>();
            var prisoner = GameObjectCreator.CreateInitializedObject<CharacterObject>();
            party.PrisonRoster.AddToCounts(prisoner, healthy + wounded, woundedCount: wounded);

            Assert.True(Server.ObjectManager.TryGetId(party.LeaderHero, out var heroId));
            Assert.True(Server.ObjectManager.TryGetId(prisoner, out var prisonerId));

            var playerManager = Server.Resolve<IPlayerManager>();
            Assert.True(playerManager.AddPlayer(new Player("ExecutingControllerId", heroId, string.Empty, string.Empty, string.Empty)));
            playerManager.BindRegisteredPeer("ExecutingControllerId", Client.NetPeer);

            fixture = new PrisonerFixture(heroId, prisonerId);
        });
        TestEnvironment.FlushCoalescer();
        return fixture;
    }

    private string CreateOtherParty(string prisonerId, int count)
    {
        string partyId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(prisonerId, out var prisoner));
            var party = GameObjectCreator.CreateInitializedObject<MobileParty>();
            party.PrisonRoster.AddToCounts(prisoner, count);
            Assert.True(Server.ObjectManager.TryGetId(party, out partyId));
        });
        TestEnvironment.FlushCoalescer();
        return partyId;
    }

    private void Request(string prisonerId, int times = 1)
    {
        Client.Call(() =>
        {
            for (int i = 0; i < times; i++)
                Client.Resolve<INetwork>().SendAll(new NetworkExecuteRegularPrisoner(prisonerId));
        });
        TestEnvironment.FlushCoalescer();
    }

    private void AssertPrisonersEverywhere(PrisonerFixture fixture, int total, int wounded)
    {
        foreach (var instance in TestEnvironment.Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(fixture.HeroId, out var hero));
                Assert.True(instance.ObjectManager.TryGetObject<CharacterObject>(fixture.PrisonerId, out var prisoner));
                var roster = hero.PartyBelongedTo.PrisonRoster;
                Assert.Equal(total, roster.GetTroopCount(prisoner));
                int index = roster.FindIndexOfTroop(prisoner);
                Assert.Equal(wounded, index < 0 ? 0 : roster.GetElementWoundedNumber(index));
            });
        }
    }

    private void AssertOtherPartyPrisoners(string partyId, string prisonerId, int total)
    {
        foreach (var instance in TestEnvironment.Clients.Append(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                Assert.True(instance.ObjectManager.TryGetObject<CharacterObject>(prisonerId, out var prisoner));
                Assert.Equal(total, party.PrisonRoster.GetTroopCount(prisoner));
            });
        }
    }

    private readonly record struct PrisonerFixture(string HeroId, string PrisonerId);
}
