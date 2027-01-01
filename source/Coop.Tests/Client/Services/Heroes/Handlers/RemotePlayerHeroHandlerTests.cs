using Common.Tests.Utils;
using Coop.Core.Client.Services.Heroes.Handlers;
using Coop.Core.Client.Services.Heroes.Messages;
using GameInterface.Services.Heroes.Data;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.MapTracking;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Moq;
using System.Runtime.Serialization;
using TaleWorlds.CampaignSystem;
using Xunit;

namespace Coop.Tests.Client.Services.Heroes.Handlers;

public class RemotePlayerHeroHandlerTests
{
    private readonly TestMessageBroker messageBroker = new();
    private readonly Mock<IHeroInterface> heroInterface = new();
    private readonly Mock<IPlayerManager> playerManager = new();
    private readonly Mock<IPlayerCreationRollback> playerCreationRollback = new();
    private readonly Mock<IPlayerMapTracking> mapTracking = new();
    private readonly RemotePlayerHeroHandler handler;

    public RemotePlayerHeroHandlerTests()
    {
        handler = new RemotePlayerHeroHandler(
            messageBroker,
            heroInterface.Object,
            playerManager.Object,
            playerCreationRollback.Object,
            mapTracking.Object);
    }

    [Fact]
    public void PlayerCreationRolledBack_RemovesExactRegistrationAndGraph()
    {
        var announcedPlayer = new Player("ctrl", "hero1", "party1", "clan1", "char1");
        var registeredPlayer = new Player("ctrl", "hero1", "party1", "clan1", "char1");
        var registrationIds = new[] { "Hero_hero1", "TroopRoster_party1" };
        playerManager
            .Setup(manager => manager.TryGetPlayer(announcedPlayer.ControllerId, out registeredPlayer))
            .Returns(true);

        messageBroker.Publish(this, new NetworkPlayerCreationRolledBack(announcedPlayer, registrationIds));

        playerManager.Verify(manager => manager.RemovePlayer(registeredPlayer), Times.Once);
        playerCreationRollback.Verify(
            rollback => rollback.Rollback(announcedPlayer, registrationIds),
            Times.Once);
    }

    private static NetworkNewPlayerHeroCreated NewHeroMessage(
        out Player player,
        out byte[] heroData,
        out PlayerRegistrationHandles handles)
    {
        player = new Player("ctrl", "hero1", "party1", "clan1", "char1");
        heroData = new byte[] { 1, 2, 3 };
        handles = new PlayerRegistrationHandles(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12);
        return new NetworkNewPlayerHeroCreated("ctrl", player, heroData, handles);
    }

    [Fact]
    public void NewPlayerHeroCreated_RegistersAndUnpacksImmediately()
    {
        var message = NewHeroMessage(out var player, out var heroData, out var handles);
        heroInterface
            .Setup(x => x.ClientUnpackHero(heroData, player, handles))
            .Returns((Hero)FormatterServices.GetUninitializedObject(typeof(Hero)));
        playerManager.Setup(x => x.AddPlayer(player)).Returns(true);

        // No campaign-ready gate any more: the server queue already withheld this until the client is
        // in the campaign, so it is handled the instant it arrives.
        messageBroker.Publish(this, message);

        playerManager.Verify(x => x.AddPlayer(player), Times.Once);
        heroInterface.Verify(x => x.ClientUnpackHero(heroData, player, handles), Times.Once);
    }

    [Fact]
    public void NewPlayerHeroCreated_HeroUnpackFails_DoesNotRegister()
    {
        var message = NewHeroMessage(out var player, out var heroData, out var handles);
        playerManager.Setup(x => x.AddPlayer(player)).Returns(true);

        // The loose mock returns no hero, the same as a failed unpack.
        messageBroker.Publish(this, message);

        heroInterface.Verify(x => x.ClientUnpackHero(heroData, player, handles), Times.Once);
        playerManager.Verify(x => x.AddPlayer(It.IsAny<Player>()), Times.Never);
        mapTracking.Verify(x => x.RefreshTracker(It.IsAny<Player>()), Times.Never);
    }

    [Fact]
    public void ExistingPlayer_NoHeroData_RegistersWithoutUnpacking()
    {
        // A player already in the session when we joined carries no hero blob (its hero is in the save we
        // loaded), so it is registered as controlled without unpacking.
        var player = new Player("ctrl", "hero1", "party1", "clan1", "char1");
        playerManager.Setup(x => x.AddPlayer(player)).Returns(true);

        messageBroker.Publish(this, new NetworkNewPlayerHeroCreated("ctrl", player, System.Array.Empty<byte>()));

        playerManager.Verify(x => x.AddPlayer(player), Times.Once);
        heroInterface.Verify(x => x.ClientUnpackHero(
            It.IsAny<byte[]>(),
            It.IsAny<Player>(),
            It.IsAny<PlayerRegistrationHandles>()), Times.Never);
    }

    [Fact]
    public void ExistingPlayer_RefreshesMapTrackerAfterRegistering()
    {
        var player = new Player("ctrl", "hero1", "party1", "clan1", "char1");
        playerManager.Setup(x => x.AddPlayer(player)).Returns(true);

        messageBroker.Publish(this, new NetworkNewPlayerHeroCreated("ctrl", player, System.Array.Empty<byte>()));

        mapTracking.Verify(x => x.RefreshTracker(player), Times.Once);
    }

    [Fact]
    public void DuplicatePlayer_DoesNotUnpack()
    {
        var message = NewHeroMessage(out var player, out _, out _);
        // Already-known player: TryGetPlayer reports it, so the handler must bail before unpacking.
        playerManager
            .Setup(x => x.TryGetPlayer(player.ControllerId, out It.Ref<Player>.IsAny))
            .Returns(true);

        messageBroker.Publish(this, message);

        // A duplicate registration is logged and skipped — never unpacked or re-registered.
        heroInterface.Verify(x => x.ClientUnpackHero(
            It.IsAny<byte[]>(),
            It.IsAny<Player>(),
            It.IsAny<PlayerRegistrationHandles>()), Times.Never);
        playerManager.Verify(x => x.AddPlayer(It.IsAny<Player>()), Times.Never);
    }

    [Fact]
    public void PlayerRegistrationUpdated_ReplacesExistingMapping()
    {
        var registered = new Player("ctrl", "hero1", "staleParty", "clan1", "char1");
        var replacement = new Player("ctrl", "hero1", "party1", "clan1", "char1");
        var resolvedPlayer = registered;
        playerManager
            .Setup(manager => manager.TryGetPlayer(registered.ControllerId, out resolvedPlayer))
            .Returns(true);
        playerManager.Setup(manager => manager.ReplacePlayer(registered, replacement)).Returns(true);

        messageBroker.Publish(this, new NetworkPlayerRegistrationUpdated(replacement));

        playerManager.Verify(manager => manager.ReplacePlayer(registered, replacement), Times.Once);
    }
}
