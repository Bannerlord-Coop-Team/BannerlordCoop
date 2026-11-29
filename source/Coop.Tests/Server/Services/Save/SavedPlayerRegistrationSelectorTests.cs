using Common.Util;
using Coop.Core.Server.Services.Save;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Xunit;

namespace Coop.Tests.Server.Services.Save;

public class SavedPlayerRegistrationSelectorTests
{
    private const string ControllerId = "PlayerOne";
    private const string LiveHeroId = "Hero_Live";
    private const string LivePartyId = "Party_Live";
    // The object manager resolves an id with or without its type prefix, so both name the same hero
    private const string LiveHeroFullId = "Hero_" + LiveHeroId;
    private const string StaleHeroId = "Hero_Stale";
    private const string StalePartyId = "Party_Stale";
    private const string MissingHeroId = "Hero_Missing";
    private const string DeadHeroId = "Hero_Dead";
    private const string DeadPartyId = "Party_Dead";
    private const string OtherDeadHeroId = "Hero_OtherDead";

    private readonly Hero liveHero = ObjectHelper.SkipConstructor<Hero>();
    private readonly Hero staleHero = ObjectHelper.SkipConstructor<Hero>();
    private readonly Hero deadHero = ObjectHelper.SkipConstructor<Hero>();
    private readonly Hero otherDeadHero = ObjectHelper.SkipConstructor<Hero>();
    private readonly MobileParty liveParty = ObjectHelper.SkipConstructor<MobileParty>();
    private readonly MobileParty staleParty = ObjectHelper.SkipConstructor<MobileParty>();
    private readonly MobileParty deadParty = ObjectHelper.SkipConstructor<MobileParty>();
    private readonly Mock<IPlayerPartyRestorer> playerPartyRestorer = new Mock<IPlayerPartyRestorer>();

    private delegate void TryRestoreCallback(Player input, out Player restored);

    public SavedPlayerRegistrationSelectorTests()
    {
        // By default, TryRestore leaves a valid row unchanged; tests override individual rows to simulate repair or failure.
        playerPartyRestorer
            .Setup(restorer => restorer.TryRestore(It.IsAny<Player>(), out It.Ref<Player>.IsAny))
            .Callback(new TryRestoreCallback((Player input, out Player restored) => restored = input))
            .Returns(true);
    }

    [Theory]
    // A save written before controller ids were unique can hold the duplicates in either order,
    // and the dead one comes first as often as not.
    [InlineData(true)]
    [InlineData(false)]
    public void SelectAndRestore_DuplicateController_KeepsTheRowWhoseGraphExists(bool missingFirst)
    {
        var missing = new Player(ControllerId, MissingHeroId, "Party_Missing", "Clan_One", "Character_Missing");
        var live = new Player(ControllerId, LiveHeroId, LivePartyId, "Clan_One", "Character_Live");
        Keeps(liveHero, liveParty);

        var rows = SelectAndRestore(missingFirst ? new[] { missing, live } : new[] { live, missing });

        Assert.Equal(new[] { live }, rows);
    }

    [Fact]
    public void SelectAndRestore_DuplicateController_DropsTheRowWithAMissingParty()
    {
        var stale = new Player(ControllerId, StaleHeroId, "Party_Gone", "Clan_One", "Character_Stale");
        var live = new Player(ControllerId, LiveHeroId, LivePartyId, "Clan_One", "Character_Live");
        Keeps(liveHero, liveParty);

        var rows = SelectAndRestore(stale, live);

        Assert.Equal(new[] { live }, rows);
    }

    [Fact]
    public void SelectAndRestore_DuplicateControllerWithStaleParties_RepairsTheRowWhoseHeroExists()
    {
        var missing = new Player(ControllerId, MissingHeroId, "Party_Missing", "Clan_One", "Character_Missing");
        var recoverable = new Player(ControllerId, LiveHeroId, "Party_Gone", "Clan_One", "Character_Live");
        var repaired = new Player(ControllerId, LiveHeroId, LivePartyId, "Clan_One", "Character_Live");
        var restoredPlayer = repaired;
        playerPartyRestorer.Setup(restorer => restorer.TryRestore(recoverable, out restoredPlayer)).Returns(true);
        Keeps(liveHero, liveParty);

        var rows = SelectAndRestore(missing, recoverable);

        Assert.Equal(new[] { repaired }, rows);
    }

    [Theory]
    // One controller's old save can hold a stale row and a row for its living hero, both naming the party the living
    // hero owns. Only the owner's row can keep that party, in either order.
    [InlineData(true)]
    [InlineData(false)]
    public void SelectAndRestore_DuplicateController_KeepsTheRowThatOwnsItsParty(bool staleFirst)
    {
        var stale = new Player(ControllerId, StaleHeroId, LivePartyId, "Clan_One", "Character_Stale");
        var owner = new Player(ControllerId, LiveHeroId, LivePartyId, "Clan_One", "Character_Live");
        Keeps(liveHero, liveParty);

        var rows = SelectAndRestore(staleFirst ? new[] { stale, owner } : new[] { owner, stale });

        Assert.Equal(new[] { owner }, rows);
    }

    [Theory]
    // The file can't tell which controller really owns the hero, so neither gets it, whichever id each row spells
    [InlineData(LiveHeroId)]
    [InlineData(LiveHeroFullId)]
    public void SelectAndRestore_TwoControllersClaimOneHero_SelectsNeither(string secondHeroId)
    {
        var first = new Player("PlayerOne", LiveHeroId, LivePartyId, "Clan_One", "Character_Live");
        var second = new Player("PlayerTwo", secondHeroId, LivePartyId, "Clan_One", "Character_Live");
        var other = new Player("PlayerThree", StaleHeroId, StalePartyId, "Clan_Three", "Character_Stale");
        Keeps(staleHero, staleParty);

        var rows = SelectAndRestore(first, second, other);

        Assert.Equal(new[] { other }, rows);
    }

    [Fact]
    public void SelectAndRestore_SharedHeroInDuplicateController_KeepsTheControllersOtherHero()
    {
        var own = new Player("PlayerOne", StaleHeroId, StalePartyId, "Clan_One", "Character_Stale");
        // Both of PlayerOne's rows have a live graph, and the shared row spells the hero by its full id
        var shared = new Player("PlayerOne", LiveHeroFullId, LivePartyId, "Clan_One", "Character_Live");
        var claimed = new Player("PlayerTwo", LiveHeroId, LivePartyId, "Clan_Two", "Character_Live");
        Keeps(staleHero, staleParty);

        var rows = SelectAndRestore(shared, own, claimed);

        Assert.Equal(new[] { own }, rows);
    }

    [Fact]
    public void SelectAndRestore_PartySharedWithAnotherController_KeepsTheControllersOtherRow()
    {
        // Two controllers' dead heroes can both still be given one party, which neither then owns
        var sharedRow = new Player(ControllerId, DeadHeroId, LivePartyId, "Clan_One", "Character_Dead");
        var livingRow = new Player(ControllerId, StaleHeroId, StalePartyId, "Clan_One", "Character_Stale");
        var otherDeadRow = new Player("PlayerTwo", OtherDeadHeroId, LivePartyId, "Clan_Two", "Character_OtherDead");
        Keeps(deadHero, liveParty);
        Keeps(staleHero, staleParty);
        Keeps(otherDeadHero, liveParty);

        var rows = SelectAndRestore(sharedRow, livingRow, otherDeadRow);

        Assert.Equal(new[] { livingRow }, rows);
    }

    [Fact]
    public void SelectAndRestore_OwnerRestoreFails_DeadHeroStillDoesNotGetTheParty()
    {
        var owner = new Player("PlayerOne", LiveHeroId, LivePartyId, "Clan_One", "Character_Live");
        var deadClaim = new Player("PlayerTwo", DeadHeroId, LivePartyId, "Clan_Two", "Character_Dead");
        var unrelated = new Player("PlayerThree", StaleHeroId, StalePartyId, "Clan_Three", "Character_Stale");
        playerPartyRestorer
            .Setup(restorer => restorer.TryRestore(owner, out It.Ref<Player>.IsAny))
            .Returns(false);
        // Dead hero keeps the party only when the saved owner hero isn't in the player-heroes list
        playerPartyRestorer
            .Setup(restorer => restorer.KeepsParty(
                It.Is<Hero>(value => ReferenceEquals(value, deadHero)),
                It.Is<MobileParty>(value => ReferenceEquals(value, liveParty)),
                It.Is<IReadOnlyCollection<Hero>>(heroes => !heroes.Contains(liveHero))))
            .Returns(true);
        Keeps(staleHero, staleParty);

        var kept = SelectAndRestore(deadClaim, owner, unrelated);

        Assert.Equal(new[] { unrelated }, kept);
    }

    [Fact]
    public void SelectAndRestore_RestorerThrowsForOneRow_RestoresTheOthers()
    {
        var first = new Player("PlayerOne", LiveHeroId, LivePartyId, "Clan_One", "Character_A");
        var broken = new Player("PlayerTwo", StaleHeroId, StalePartyId, "Clan_Two", "Character_B");
        var third = new Player("PlayerThree", DeadHeroId, DeadPartyId, "Clan_Three", "Character_C");
        playerPartyRestorer
            .Setup(restorer => restorer.TryRestore(broken, out It.Ref<Player>.IsAny))
            .Throws(new InvalidOperationException("party roster broken"));
        Keeps(liveHero, liveParty);
        Keeps(staleHero, staleParty);
        Keeps(deadHero, deadParty);

        var kept = SelectAndRestore(first, broken, third);

        Assert.Equal(new[] { first, third }, kept);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void SelectAndRestore_BlankControllerIdSharingHero_DoesNotSuppressValidRow(string? blankControllerId)
    {
        var invalidRow = new Player(blankControllerId, LiveHeroId, LivePartyId, "Clan_One", "Character_Live");
        var validRow = new Player(ControllerId, LiveHeroId, LivePartyId, "Clan_One", "Character_Live");
        Keeps(liveHero, liveParty);

        var kept = SelectAndRestore(invalidRow, validRow);

        Assert.Equal(new[] { validRow }, kept);
    }

    // The restorer says the campaign still gives the hero this party
    private void Keeps(Hero hero, MobileParty party) =>
        playerPartyRestorer
            .Setup(restorer => restorer.KeepsParty(
                It.Is<Hero>(value => ReferenceEquals(value, hero)),
                It.Is<MobileParty>(value => ReferenceEquals(value, party)),
                It.IsAny<IReadOnlyCollection<Hero>>()))
            .Returns(true);

    // The live, stale and dead heroes and the live, stale and dead parties resolve in the object manager
    private IReadOnlyList<Player> SelectAndRestore(params Player[] savedPlayers) =>
        CreateSelector().SelectAndRestore(savedPlayers);

    private SavedPlayerRegistrationSelector CreateSelector()
    {
        var live = liveHero;
        var stale = staleHero;
        var dead = deadHero;
        var otherDead = otherDeadHero;
        var liveHeroParty = liveParty;
        var staleHeroParty = staleParty;
        var deadHeroParty = deadParty;
        var objectManager = new Mock<IObjectManager>();
        objectManager.Setup(manager => manager.TryGetObject(LiveHeroId, out live)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObject(LiveHeroFullId, out live)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObject(StaleHeroId, out stale)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObject(DeadHeroId, out dead)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObject(OtherDeadHeroId, out otherDead)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObject(LivePartyId, out liveHeroParty)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObject(StalePartyId, out staleHeroParty)).Returns(true);
        objectManager.Setup(manager => manager.TryGetObject(DeadPartyId, out deadHeroParty)).Returns(true);

        return new SavedPlayerRegistrationSelector(objectManager.Object, playerPartyRestorer.Object);
    }
}
