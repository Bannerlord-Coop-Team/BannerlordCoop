using Common.Network.Coalescing;
using Common.Util;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Moq;
using Serilog;
using System;
using System.Runtime.Serialization;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit;

namespace GameInterface.Tests.Services.Players;

public class PlayerCreationRollbackTests
{
    [Fact]
    public void Rollback_RemovesCapturedChildAfterPartyRegistrationWasAlreadyDestroyed()
    {
        var objectManager = new global::GameInterface.Services.ObjectManager.ObjectManager(
            new Mock<ILogger>().Object);
        var coalescer = new Mock<ISendCoalescer>();
        var rollback = new PlayerCreationRollback(objectManager, coalescer.Object);
        var hero = Uninitialized<Hero>();
        var party = Uninitialized<MobileParty>();
        var clan = Uninitialized<Clan>();
        var characterObject = Uninitialized<CharacterObject>();
        var orphanedRoster = new object();

        hero._partyBelongedTo = party;
        hero._clan = clan;
        hero._characterObject = characterObject;

        Assert.True(objectManager.AddExisting("Hero_player", hero, 1));
        Assert.True(objectManager.AddExisting("MobileParty_player", party, 2));
        Assert.True(objectManager.AddExisting("Clan_player", clan, 3));
        Assert.True(objectManager.AddExisting("CharacterObject_player", characterObject, 4));
        Assert.True(objectManager.AddExisting("TroopRoster_MemberRoster_player", orphanedRoster, 5));
        Assert.True(objectManager.TryGetHandle(hero, out var heroHandle));

        var player = new Player(
            "controller",
            "Hero_player",
            "MobileParty_player",
            "Clan_player",
            "CharacterObject_player");

        var registrationIds = new[] { "Hero_player", "MobileParty_player", "TroopRoster_MemberRoster_player" };
        Assert.True(objectManager.Remove(party));
        rollback.Rollback(player, registrationIds);

        Assert.False(objectManager.Contains(hero));
        Assert.False(objectManager.Contains(party));
        Assert.False(objectManager.Contains(clan));
        Assert.False(objectManager.Contains(characterObject));
        Assert.False(objectManager.Contains(orphanedRoster));
        coalescer.Verify(instance => instance.DropInstance("Hero_player"), Times.Once);
        coalescer.Verify(instance => instance.DropInstance(heroHandle), Times.Once);
    }

    [Fact]
    public void RollbackAnnounced_RemovalSucceeds_ReturnsCapturedIdsAndRemovesGraph()
    {
        var (objectManager, player, hero, character) = RegisterAnnouncedGraph();
        var rollback = new PlayerCreationRollback(objectManager);

        var registrationIds = rollback.RollbackAnnounced(player);

        Assert.Equal(new[] { "Character_announced", "Hero_announced" }, registrationIds);
        Assert.False(objectManager.Contains(hero));
        Assert.False(objectManager.Contains(character));
    }

    [Fact]
    public void RollbackAnnounced_RemovalThrows_StillReturnsCapturedIds()
    {
        var (objectManager, player, hero, character) = RegisterAnnouncedGraph();
        var coalescer = new Mock<ISendCoalescer>();
        // A coalescer failure interrupts graph removal before the registered objects can be removed.
        coalescer.Setup(value => value.DropInstance("Hero_announced"))
            .Throws(new InvalidOperationException("Interrupted graph removal"));
        var rollback = new PlayerCreationRollback(objectManager, coalescer.Object);

        var registrationIds = rollback.RollbackAnnounced(player);

        Assert.Equal(new[] { "Character_announced", "Hero_announced" }, registrationIds);
        Assert.True(objectManager.Contains(hero));
        Assert.True(objectManager.Contains(character));
        coalescer.Verify(value => value.DropInstance("Hero_announced"), Times.Once);
    }

    [Fact]
    public void RollbackUnannounced_RemovesGraphWithinLocalCleanupScope()
    {
        var objectManager = new global::GameInterface.Services.ObjectManager.ObjectManager(Mock.Of<ILogger>());
        var hero = Uninitialized<Hero>();
        Assert.True(objectManager.AddExisting("Hero_unannounced", hero, 1));
        var coalescer = new Mock<ISendCoalescer>();
        coalescer.Setup(value => value.DropInstance("Hero_unannounced"))
            .Callback(() => Assert.True(AllowedThread.IsThisThreadAllowed()));
        var rollback = new PlayerCreationRollback(objectManager, coalescer.Object);
        var player = new Player("controller", "Hero_unannounced", "Party_missing", "Clan_missing", "Character_missing");

        rollback.RollbackUnannounced(player);

        coalescer.Verify(value => value.DropInstance("Hero_unannounced"), Times.Once);
        Assert.False(objectManager.Contains(hero));
        Assert.False(AllowedThread.IsThisThreadAllowed());
    }

    private static (IObjectManager Manager, Player Player, Hero Hero, CharacterObject Character) RegisterAnnouncedGraph()
    {
        var objectManager = new global::GameInterface.Services.ObjectManager.ObjectManager(Mock.Of<ILogger>());
        var hero = Uninitialized<Hero>();
        var character = Uninitialized<CharacterObject>();
        Assert.True(objectManager.AddExisting("Hero_announced", hero, 1));
        Assert.True(objectManager.AddExisting("Character_announced", character, 2));
        var player = new Player("controller", "Hero_announced", "Party_missing", "Clan_missing", "Character_announced");
        return (objectManager, player, hero, character);
    }

    private static T Uninitialized<T>() where T : class =>
        (T)FormatterServices.GetUninitializedObject(typeof(T));
}
