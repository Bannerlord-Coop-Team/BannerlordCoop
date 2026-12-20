using Common;
using Common.Util;
using GameInterface.Configuration;
using GameInterface.Services.Players;
using GameInterface.Services.Settlements;
using HarmonyLib;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using Xunit;

namespace GameInterface.Tests.Services.Settlements;

[Collection(ModInformationRoleCollection.Name)]
public class OfflineSiegeAndRaidProtectionTests : IDisposable
{
    private readonly bool wasServer = ModInformation.IsServer;
    private readonly Mock<IPlayerManager> playerManager = new();
    private readonly ModConfigData config = new() { ModOptions = new ModOptionsData() };
    private readonly HashSet<Clan> playerClans = new();
    private readonly List<Clan> connectedPlayerClans = new();
    private readonly OfflineSiegeAndRaidProtection protection;

    private readonly Kingdom kingdom = ObjectHelper.SkipConstructor<Kingdom>();
    private readonly Clan ownerClan;
    private readonly Settlement fief;
    private readonly MobileParty aiParty = CreateParty();

    public OfflineSiegeAndRaidProtectionTests()
    {
        ModInformation.IsServer = true;
        SetOption(true);

        playerManager.Setup(manager => manager.Contains(It.IsAny<object>()))
            .Returns((object obj) => obj is Clan clan && playerClans.Contains(clan));
        playerManager.Setup(manager => manager.HasConnectedPlayer(It.IsAny<Func<Clan, bool>>()))
            .Returns((Func<Clan, bool> clanMatches) => connectedPlayerClans.Any(clanMatches));
        var modConfig = new Mock<IModConfig>();
        modConfig.SetupGet(c => c.Data).Returns(config);
        protection = new OfflineSiegeAndRaidProtection(playerManager.Object, modConfig.Object);

        ownerClan = CreatePlayerClan(kingdom);
        fief = CreateFief(ownerClan);
    }

    public void Dispose()
    {
        ModInformation.IsServer = wasServer;
    }

    [Fact]
    public void OptionOff_DoesNotBlock()
    {
        SetOption(false);

        Assert.False(protection.ShouldBlock(fief, aiParty, Army.ArmyTypes.Besieger));
    }

    [Theory]
    [InlineData(Army.ArmyTypes.Besieger, true)]
    [InlineData(Army.ArmyTypes.Raider, true)]
    [InlineData(Army.ArmyTypes.Defender, false)]
    public void KingdomWithNoPlayerOnline_BlocksSiegesAndRaidsButNotDefense(Army.ArmyTypes missionType, bool expectedBlocked)
    {
        connectedPlayerClans.Add(CreatePlayerClan(ObjectHelper.SkipConstructor<Kingdom>()));

        Assert.Equal(expectedBlocked, protection.ShouldBlock(fief, aiParty, missionType));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayerOfTheOwnersKingdomOnline_DoesNotBlock(bool isMercenary)
    {
        Clan otherClan = CreatePlayerClan(kingdom);
        otherClan.IsUnderMercenaryService = isMercenary;
        connectedPlayerClans.Add(otherClan);

        Assert.False(protection.ShouldBlock(fief, aiParty, Army.ArmyTypes.Besieger));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void IndependentClan_IsBlockedOnlyWhileNoClanMemberIsOnline(bool memberOnline, bool expectedBlocked)
    {
        Clan independentClan = CreatePlayerClan();
        if (memberOnline) connectedPlayerClans.Add(independentClan);
        // Another independent clan has no kingdom in common with it.
        connectedPlayerClans.Add(CreatePlayerClan());

        Assert.Equal(expectedBlocked, protection.ShouldBlock(CreateFief(independentClan), aiParty, Army.ArmyTypes.Raider));
    }

    // The kingdom's offline player is the ruler in one row and only a vassal in the other.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void AiOwnedFief_IsBlockedOnlyInAPlayerRuledKingdom(bool playerRules, bool expectedBlocked)
    {
        var aiClan = ObjectHelper.SkipConstructor<Clan>();
        aiClan._kingdom = kingdom;
        kingdom._rulingClan = playerRules ? ownerClan : aiClan;

        Assert.Equal(expectedBlocked, protection.ShouldBlock(CreateFief(aiClan), aiParty, Army.ArmyTypes.Besieger));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void AiVassalOfPlayerRuledKingdom_IsBlockedOnlyWhileNoKingdomPlayerIsOnline(bool kingdomPlayerOnline, bool expectedBlocked)
    {
        var vassalClan = ObjectHelper.SkipConstructor<Clan>();
        vassalClan._kingdom = kingdom;
        kingdom._rulingClan = ownerClan;
        aiParty._actualClan = vassalClan;
        if (kingdomPlayerOnline) connectedPlayerClans.Add(ownerClan);
        var enemyClan = ObjectHelper.SkipConstructor<Clan>();
        enemyClan._kingdom = ObjectHelper.SkipConstructor<Kingdom>();

        Assert.Equal(expectedBlocked, protection.ShouldBlock(CreateFief(enemyClan), aiParty, Army.ArmyTypes.Besieger));
    }

    [Fact]
    public void PartyAlreadyBesiegingTheFief_KeepsIt()
    {
        var siegeEvent = ObjectHelper.SkipConstructor<SiegeEvent>();
        AccessTools.Field(typeof(SiegeEvent), nameof(SiegeEvent.BesiegedSettlement)).SetValue(siegeEvent, fief);
        var camp = ObjectHelper.SkipConstructor<BesiegerCamp>();
        camp.SiegeEvent = siegeEvent;
        aiParty._besiegerCamp = camp;

        Assert.False(protection.ShouldBlock(fief, aiParty, Army.ArmyTypes.Besieger));
    }

    [Fact]
    public void PartyAlreadyRaidingTheFief_KeepsIt()
    {
        var raid = ObjectHelper.SkipConstructor<RaidEventComponent>();
        raid.MapEventSettlement = fief;
        var mapEvent = ObjectHelper.SkipConstructor<MapEvent>();
        mapEvent.Component = raid;
        var side = ObjectHelper.SkipConstructor<MapEventSide>();
        AccessTools.Field(typeof(MapEventSide), "_mapEvent").SetValue(side, mapEvent);
        aiParty.Party._mapEventSide = side;

        Assert.False(protection.ShouldBlock(fief, aiParty, Army.ArmyTypes.Raider));
    }

    private void SetOption(bool enabled)
    {
        config.ModOptions.BlockAiSiegesAndRaidsForOfflinePlayers = enabled;
    }

    private Clan CreatePlayerClan(Kingdom? clanKingdom = null)
    {
        var clan = ObjectHelper.SkipConstructor<Clan>();
        clan._kingdom = clanKingdom;
        playerClans.Add(clan);
        return clan;
    }

    private static Settlement CreateFief(Clan owner)
    {
        var town = ObjectHelper.SkipConstructor<Town>();
        town._ownerClan = owner;
        var settlement = ObjectHelper.SkipConstructor<Settlement>();
        settlement.Town = town;
        return settlement;
    }

    private static MobileParty CreateParty()
    {
        var party = ObjectHelper.SkipConstructor<MobileParty>();
        party.Party = ObjectHelper.SkipConstructor<PartyBase>();
        return party;
    }
}
