using Common.Network;
using Common.Tests.Utils;
using Coop.Core.Server.Services.Save;
using Coop.Core.Server.Services.Save.Handlers;
using Coop.Core.Server.Services.Save.Messages;
using GameInterface.CoopSessionData;
using GameInterface.CoopSessionData.Save.Data;
using GameInterface.Registry.Messages;
using GameInterface.Services.Clans;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Players.Messages;
using GameInterface.Services.Save.Messages;
using Moq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Coop.Tests.Server.Services.Save;

public class SaveGameHandlerTests
{
    private const string SaveName = "TestSave";
    private const string LiveHeroId = "Hero_Live";
    private const string LivePartyId = "Party_Live";
    private const string StaleHeroId = "Hero_Stale";
    private const string StalePartyId = "Party_Stale";

    [Fact]
    public void GameSaveStateChanged_BroadcastsFirstStartAndLastEnd()
    {
        var messageBroker = new TestMessageBroker();
        var network = new Mock<INetwork>();
        using var handler = new SaveGameHandler(
            messageBroker,
            null!,
            null!,
            null!,
            null!,
            network.Object,
            null!);

        var firstSave = new object();
        var secondSave = new object();

        messageBroker.Publish(firstSave, new GameSaveStateChanged(true));
        messageBroker.Publish(secondSave, new GameSaveStateChanged(true));
        messageBroker.Publish(firstSave, new GameSaveStateChanged(false));
        messageBroker.Publish(secondSave, new GameSaveStateChanged(false));

        network.Verify(
            value => value.SendAll(It.Is<NetworkGameSaveStateChanged>(
                message => message.IsSaving)),
            Times.Once);
        network.Verify(
            value => value.SendAll(It.Is<NetworkGameSaveStateChanged>(
                message => !message.IsSaving)),
            Times.Once);
        network.VerifyNoOtherCalls();
    }

    [Fact]
    public void GameSaved_WritesSessionWithCampaignIdAndReportsWritten()
    {
        var messageBroker = new TestMessageBroker();
        var saveManager = new StubSaveManager(null!);
        using var handler = CreateSavingHandler(messageBroker, saveManager);

        messageBroker.Publish(new object(), new GameSaved(SaveName, "Campaign_A"));

        Assert.Equal(new[] { SaveName }, saveManager.WrittenSaveNames);
        Assert.Equal("Campaign_A", Assert.Single(saveManager.WrittenSessions).CampaignId);
        var written = Assert.Single(messageBroker.Messages.GetMessages<CoopSessionWritten>());
        Assert.Equal(SaveName, written.SaveName);
        Assert.True(written.Success);
    }

    [Fact]
    public void GameSaved_KeepsCompanionData()
    {
        var messageBroker = new TestMessageBroker();
        var sessionProvider = new CoopSessionProvider();
        var companionData = sessionProvider.CoopSession.CompanionPlayerData;
        using var handler = CreateSavingHandler(messageBroker, new StubSaveManager(null!), sessionProvider: sessionProvider);

        messageBroker.Publish(new object(), new GameSaved(SaveName, campaignId: null));

        Assert.Same(companionData, sessionProvider.CoopSession.CompanionPlayerData);
    }

    [Fact]
    public void GameLoaded_KeepsCompanionData()
    {
        var messageBroker = new TestMessageBroker();
        var loaded = CoopSession.Empty;
        var sessionProvider = new CoopSessionProvider();
        using var handler = new SaveGameHandler(
            messageBroker,
            new StubSaveManager(loaded),
            sessionProvider,
            new Mock<IPlayerManager>().Object,
            null!,
            new Mock<INetwork>().Object,
            null!);

        messageBroker.Publish(new object(), new GameLoaded(SaveName, campaignId: null));

        Assert.Same(loaded.CompanionPlayerData, sessionProvider.CoopSession.CompanionPlayerData);
    }

    [Fact]
    public void GameSaved_SessionWriteThrows_ReportsNotWritten()
    {
        var messageBroker = new TestMessageBroker();
        var saveManager = new StubSaveManager(null!, new IOException("disk full"));
        using var handler = CreateSavingHandler(messageBroker, saveManager);

        // TestMessageBroker does not catch subscriber exceptions, so a leaked throw fails here.
        messageBroker.Publish(new object(), new GameSaved(SaveName, campaignId: null));

        var written = Assert.Single(messageBroker.Messages.GetMessages<CoopSessionWritten>());
        Assert.Equal(SaveName, written.SaveName);
        Assert.False(written.Success);
    }

    [Fact]
    public void GameSaved_SessionSnapshotThrows_ReportsNotWritten()
    {
        var messageBroker = new TestMessageBroker();
        var saveManager = new StubSaveManager(null!);
        var playerRegistry = new Mock<IPlayerManager>();
        playerRegistry.SetupGet(registry => registry.Players).Throws(new InvalidOperationException("registry changed"));
        using var handler = CreateSavingHandler(messageBroker, saveManager, playerRegistry.Object);

        messageBroker.Publish(new object(), new GameSaved(SaveName, campaignId: null));

        Assert.Empty(saveManager.WrittenSaveNames);
        var written = Assert.Single(messageBroker.Messages.GetMessages<CoopSessionWritten>());
        Assert.Equal(SaveName, written.SaveName);
        Assert.False(written.Success);
    }

    [Fact]
    public void AllGameObjectsRegistered_PublishesRestoredAfterEveryRegistration()
    {
        var first = new Player("PlayerOne", LiveHeroId, LivePartyId, "Clan_One", "Character_A");
        var second = new Player("PlayerTwo", StaleHeroId, StalePartyId, "Clan_Two", "Character_B");
        var order = new List<string>();

        var playerRegistry = new Mock<IPlayerManager>();
        playerRegistry
            .Setup(registry => registry.AddPlayer(It.IsAny<Player>()))
            .Callback(() => order.Add("registered"))
            .Returns(true);

        using var handler = CreateHandler(
            playerRegistry,
            SessionWith(new[] { first, second }),
            configureBroker: broker => broker.Subscribe<SavedPlayerRegistrationsRestored>(
                _ => order.Add("restored")));

        Assert.Equal(new[] { "registered", "registered", "restored" }, order);
    }

    [Fact]
    public void AllGameObjectsRegistered_RestorerThrowsForOneRow_RegistersTheOtherRestoredInstances()
    {
        var first = new Player("PlayerOne", LiveHeroId, LivePartyId, "Clan_One", "Character_A");
        var broken = new Player("PlayerTwo", StaleHeroId, StalePartyId, "Clan_Two", "Character_B");
        var third = new Player("PlayerThree", "Hero_Third", "Party_Third", "Clan_Three", "Character_C");
        var restoredFirst = new Player(first.ControllerId, "Hero_RestoredOne", "Party_RestoredOne", first.ClanId, first.CharacterObjectId);
        var restoredThird = new Player(third.ControllerId, "Hero_RestoredThree", "Party_RestoredThree", third.ClanId, third.CharacterObjectId);
        var registered = new List<Player>();

        var playerRegistry = new Mock<IPlayerManager>();
        playerRegistry
            .Setup(registry => registry.AddPlayer(It.IsAny<Player>()))
            .Callback<Player>(player => registered.Add(player))
            .Returns(true);

        var restorer = new Mock<IPlayerPartyRestorer>();
        restorer.Setup(value => value.TryRestore(first, out restoredFirst)).Returns(true);
        restorer.Setup(value => value.TryRestore(third, out restoredThird)).Returns(true);
        restorer
            .Setup(value => value.TryRestore(broken, out It.Ref<Player>.IsAny))
            .Throws(new InvalidOperationException("party roster broken"));

        using var handler = CreateHandler(
            playerRegistry,
            SessionWith(new[] { first, broken, third }),
            restorer: restorer.Object);

        Assert.Collection(registered,
            player => Assert.Same(restoredFirst, player),
            player => Assert.Same(restoredThird, player));
    }

    [Fact]
    public void AllGameObjectsRegistered_RestorerDeclinesOneRow_RegistersTheNextRestoredRow()
    {
        var declined = new Player("PlayerOne", StaleHeroId, StalePartyId, "Clan_One", "Character_A");
        var next = new Player("PlayerTwo", LiveHeroId, LivePartyId, "Clan_Two", "Character_B");
        var restored = new Player(next.ControllerId, LiveHeroId, "Party_Restored", next.ClanId, next.CharacterObjectId);
        var registered = new List<Player>();
        var playerRegistry = new Mock<IPlayerManager>();
        playerRegistry.Setup(registry => registry.AddPlayer(It.IsAny<Player>()))
            .Callback<Player>(player => registered.Add(player))
            .Returns(true);

        var restorer = new Mock<IPlayerPartyRestorer>();
        restorer.Setup(value => value.TryRestore(declined, out declined)).Returns(false);
        restorer.Setup(value => value.TryRestore(next, out restored)).Returns(true);

        using var handler = CreateHandler(playerRegistry, SessionWith(new[] { declined, next }), restorer: restorer.Object);

        Assert.Same(restored, Assert.Single(registered));
    }

    [Fact]
    public void GameLoaded_SessionFromAnotherCampaign_DropsSessionRegistersNoPlayersAndReportsRestored()
    {
        var (sidecar, provider) = CampaignCase("Campaign_A");
        var playerRegistry = new Mock<IPlayerManager>();
        var restored = 0;

        using var handler = CreateHandler(
            playerRegistry,
            sidecar,
            configureBroker: broker => broker.Subscribe<SavedPlayerRegistrationsRestored>(_ => restored++),
            loadedCampaignId: "Campaign_B",
            provider: provider.Object);

        playerRegistry.Verify(registry => registry.AddPlayer(It.IsAny<Player>()), Times.Never);
        Assert.Equal(1, restored);
        provider.VerifySet(value => value.CoopSession = It.IsAny<ICoopSession>(), Times.Once);
        var session = provider.Object.CoopSession;
        Assert.Empty(session.Players);
        Assert.Empty(session.ClanFinance);
        Assert.Null(session.CampaignId);
        // Every per-player block must be a fresh one, never the other campaign's instance.
        foreach (var property in typeof(ICoopSession).GetProperties())
        {
            if (property.PropertyType == typeof(string)) continue;
            Assert.NotSame(property.GetValue(sidecar), property.GetValue(session));
        }
    }

    [Theory]
    [InlineData("Campaign_A", "Campaign_A")]
    [InlineData(null, "Campaign_B")]
    [InlineData("oldSave", "Campaign_B")]
    [InlineData("Campaign_A", null)]
    public void GameLoaded_SameOrUnknownCampaign_RestoresTheSessionAndItsRow(string? savedCampaignId, string? loadedCampaignId)
    {
        var (sidecar, provider) = CampaignCase(savedCampaignId);
        var playerRegistry = new Mock<IPlayerManager>();
        playerRegistry.Setup(registry => registry.AddPlayer(It.IsAny<Player>())).Returns(true);

        using var handler = CreateHandler(
            playerRegistry,
            sidecar,
            loadedCampaignId: loadedCampaignId,
            provider: provider.Object);

        playerRegistry.Verify(registry => registry.AddPlayer(sidecar.Players[0]), Times.Once);
        Assert.Equal(600, provider.Object.CoopSession.ClanFinance[LiveHeroId].DailyPayment);
        Assert.Equal(savedCampaignId, provider.Object.CoopSession.CampaignId);
    }

    private delegate void TryRestoreCallback(Player input, out Player restored);

    // Drives a handler through GameLoaded, then AllGameObjectsRegistered, with the selector returning every row it is given.
    private static SaveGameHandler CreateHandler(
        Mock<IPlayerManager> playerRegistry,
        ICoopSession sidecar,
        Action<TestMessageBroker>? configureBroker = null,
        IPlayerPartyRestorer? restorer = null,
        string? loadedCampaignId = null,
        ICoopSessionProvider? provider = null)
    {
        var messageBroker = new TestMessageBroker();
        configureBroker?.Invoke(messageBroker);

        if (restorer == null)
        {
            var restorerMock = new Mock<IPlayerPartyRestorer>();
            restorerMock
                .Setup(value => value.TryRestore(It.IsAny<Player>(), out It.Ref<Player>.IsAny))
                .Callback(new TryRestoreCallback((Player input, out Player output) => output = input))
                .Returns(true);
            restorer = restorerMock.Object;
        }

        var registrationSelector = new Mock<ISavedPlayerRegistrationSelector>();
        registrationSelector
            .Setup(selector => selector.Select(It.IsAny<IEnumerable<Player>>()))
            .Returns<IEnumerable<Player>>(saved => saved.ToArray());

        var handler = new SaveGameHandler(
            messageBroker,
            new StubSaveManager(sidecar),
            provider ?? new Mock<ICoopSessionProvider>().Object,
            playerRegistry.Object,
            restorer,
            new Mock<INetwork>().Object,
            registrationSelector.Object);

        messageBroker.Publish(new object(), new GameLoaded(SaveName, loadedCampaignId));
        messageBroker.Publish(new object(), new AllGameObjectsRegistered());

        return handler;
    }

    private static SaveGameHandler CreateSavingHandler(
        TestMessageBroker messageBroker,
        StubSaveManager saveManager,
        IPlayerManager? playerRegistry = null,
        ICoopSessionProvider? sessionProvider = null)
    {
        if (playerRegistry == null)
        {
            var registry = new Mock<IPlayerManager>();
            registry.SetupGet(value => value.Players).Returns(Array.Empty<Player>());
            playerRegistry = registry.Object;
        }

        return new SaveGameHandler(
            messageBroker,
            saveManager,
            sessionProvider ?? new Mock<ICoopSessionProvider>().Object,
            playerRegistry,
            null!,
            new Mock<INetwork>().Object,
            null!);
    }

    /// <summary>
    /// Serves one loaded session. A hand-written stub rather than a mock because ICoopSaveManager
    /// is internal to Coop.Core, which is not marked visible to Moq's proxy generator.
    /// </summary>
    private sealed class StubSaveManager : ICoopSaveManager
    {
        private readonly ICoopSession session;
        private readonly Exception? writeFailure;

        public StubSaveManager(ICoopSession session, Exception? writeFailure = null)
        {
            this.session = session;
            this.writeFailure = writeFailure;
        }

        public string DefaultPath => string.Empty;
        public string FileType => ".json";
        public List<string> WrittenSaveNames { get; } = new List<string>();
        public List<ICoopSession> WrittenSessions { get; } = new List<ICoopSession>();

        public ICoopSession LoadCoopSession(string saveName) => session;

        public void SaveCoopSession(string saveName, ICoopSession session)
        {
            if (writeFailure != null) throw writeFailure;

            WrittenSaveNames.Add(saveName);
            WrittenSessions.Add(session);
        }
    }

    // One saved row and a clan payment from the given campaign, and a provider that keeps what the handler sets.
    private static (CoopSession Sidecar, Mock<ICoopSessionProvider> Provider) CampaignCase(string? campaignId)
    {
        var sidecar = SessionWith(new[] { new Player("PlayerOne", LiveHeroId, LivePartyId, "Clan_One", "Character_A") }, campaignId);
        sidecar.ClanFinance[LiveHeroId] = new ClanFinanceSettings("Clan_One", LiveHeroId, 600);
        var provider = new Mock<ICoopSessionProvider>();
        provider.SetupProperty(value => value.CoopSession);
        return (sidecar, provider);
    }

    private static CoopSession SessionWith(Player[] players, string? campaignId = null)
    {
        var empty = CoopSession.Empty;

        return new CoopSession(
            SaveName,
            players,
            empty.CraftingPlayerData,
            empty.WorkshopPlayerData,
            empty.CaravansPlayerData,
            empty.AlleyPlayerData,
            empty.InteractionsPlayerData,
            empty.TradePlayerData,
            empty.InventoryPlayerData,
            empty.HeroMeetingData,
            empty.AgingPlayerData,
            empty.NavalPlayerData,
            campaignId: campaignId);
    }
}
