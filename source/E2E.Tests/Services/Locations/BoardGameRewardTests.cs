using Common.Network;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Locations.BoardGames.Messages;
using GameInterface.Services.Locations.BoardGames.Patches;
using GameInterface.Services.Players;
using Helpers;
using SandBox.CampaignBehaviors;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

public sealed class BoardGameRewardTests : MapEventTestBase
{
    public BoardGameRewardTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void TavernWin_ForwardsCapturedBetAndPaysGoldEverywhere()
    {
        var client = Clients.First();
        var (heroId, _) = CreatePlayerHeroParty("BoardGameRewards");
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("BoardGameRewards", client.NetPeer);
        }, MapEventDisabledMethods);
        Server.Call(() => Server.GetRegisteredObject<Hero>(heroId).Gold = 1000);

        client.Call(() =>
        {
            var behavior = new BoardGameCampaignBehavior();
            behavior._betAmount = 500;
            BoardGameRewardPatches.Prefix(behavior, out int bet);
            behavior._betAmount = 0; // vanilla SetBetAmount(0) at the end of OnPlayerBoardGameOver
            BoardGameRewardPatches.Postfix(behavior, null, BoardGameHelper.BoardGameState.Win, bet);
        });

        var message = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameTavernResult>());
        Assert.Equal(500, message.BetAmount);
        Assert.Equal(BoardGameHelper.BoardGameState.Win, message.GameOver);

        AssertGoldEverywhere(heroId, 1500);
    }

    [Fact]
    public void TavernLoss_ForwardsCapturedBetAndDeductsGoldEverywhere()
    {
        var client = Clients.First();
        var (heroId, _) = CreatePlayerHeroParty("BoardGameRewards");
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("BoardGameRewards", client.NetPeer);
        }, MapEventDisabledMethods);
        Server.Call(() => Server.GetRegisteredObject<Hero>(heroId).Gold = 1000);

        client.Call(() =>
        {
            var behavior = new BoardGameCampaignBehavior();
            behavior._betAmount = 200;
            BoardGameRewardPatches.Prefix(behavior, out int bet);
            behavior._betAmount = 0;
            BoardGameRewardPatches.Postfix(behavior, null, BoardGameHelper.BoardGameState.Loss, bet);
        });

        var message = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameTavernResult>());
        Assert.Equal(200, message.BetAmount);
        Assert.Equal(BoardGameHelper.BoardGameState.Loss, message.GameOver);

        AssertGoldEverywhere(heroId, 800);
    }

    [Fact]
    public void TavernWin_ZeroBet_SendsNothing()
    {
        var client = Clients.First();

        client.Call(() =>
        {
            var behavior = new BoardGameCampaignBehavior();
            behavior._betAmount = 0;
            BoardGameRewardPatches.Prefix(behavior, out int bet);
            BoardGameRewardPatches.Postfix(behavior, null, BoardGameHelper.BoardGameState.Win, bet);
        });

        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkBoardGameTavernResult>());
    }

    [Fact]
    public void TavernWin_OnServer_SendsNothing()
    {
        Server.Call(() =>
        {
            var behavior = new BoardGameCampaignBehavior();
            behavior._betAmount = 500;
            BoardGameRewardPatches.Prefix(behavior, out int bet);
            behavior._betAmount = 0;
            BoardGameRewardPatches.Postfix(behavior, null, BoardGameHelper.BoardGameState.Win, bet);
        });

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBoardGameTavernResult>());
    }

    [Fact]
    public void TavernDraw_SendsNothing()
    {
        var client = Clients.First();

        client.Call(() =>
        {
            var behavior = new BoardGameCampaignBehavior();
            behavior._betAmount = 500;
            BoardGameRewardPatches.Prefix(behavior, out int bet);
            behavior._betAmount = 0;
            BoardGameRewardPatches.Postfix(behavior, null, BoardGameHelper.BoardGameState.Draw, bet);
        });

        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkBoardGameTavernResult>());
    }

    [Fact]
    public void TavernWin_InvalidBet_ServerDropsGold()
    {
        var client = Clients.First();
        var (heroId, _) = CreatePlayerHeroParty("BoardGameRewards");
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("BoardGameRewards", client.NetPeer);
        }, MapEventDisabledMethods);
        Server.Call(() => Server.GetRegisteredObject<Hero>(heroId).Gold = 1000);

        client.Call(() =>
        {
            var behavior = new BoardGameCampaignBehavior();
            behavior._betAmount = 50;
            BoardGameRewardPatches.Prefix(behavior, out int bet);
            behavior._betAmount = 0;
            BoardGameRewardPatches.Postfix(behavior, null, BoardGameHelper.BoardGameState.Win, bet);
        });

        // Patch forwards any positive bet; the server validates the vanilla set.
        var message = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameTavernResult>());
        Assert.Equal(50, message.BetAmount);

        int gold = 0;
        Server.Call(() => gold = Server.GetRegisteredObject<Hero>(heroId).Gold);
        Assert.Equal(1000, gold);
    }

    [Fact]
    public void LordLoss_SendsNothing()
    {
        var client = Clients.First();
        var opposingHeroId = TestEnvironment.CreateRegisteredObject<Hero>();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(opposingHeroId, out var opposing));
            var behavior = new BoardGameCampaignBehavior();
            behavior._difficulty = BoardGameHelper.AIDifficulty.Normal;
            BoardGameRewardPatches.Prefix(behavior, out int bet);
            BoardGameRewardPatches.Postfix(behavior, opposing, BoardGameHelper.BoardGameState.Loss, bet);
        });

        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>());
    }

    [Fact]
    public void LordDraw_SendsNothing()
    {
        var client = Clients.First();
        var opposingHeroId = TestEnvironment.CreateRegisteredObject<Hero>();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(opposingHeroId, out var opposing));
            var behavior = new BoardGameCampaignBehavior();
            behavior._difficulty = BoardGameHelper.AIDifficulty.Normal;
            BoardGameRewardPatches.Prefix(behavior, out int bet);
            BoardGameRewardPatches.Postfix(behavior, opposing, BoardGameHelper.BoardGameState.Draw, bet);
        });

        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>());
    }

    [Fact]
    public void LordWin_Normal_None_ForwardsAndAppliesStewardXp()
    {
        var client = Clients.First();
        var (heroId, opposingHeroId) = BindPlayerAgainstLord(client);
        float xpBefore = StewardXp(heroId);

        WinAgainstLord(client, opposingHeroId, BoardGameHelper.AIDifficulty.Normal, _ => { });

        var message = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>());
        Assert.Equal(BoardGameHelper.AIDifficulty.Normal, message.Difficulty);
        Assert.Equal(LordBoardGameReward.None, message.Reward);
        Assert.False(message.ExtraXp);
        Assert.True(StewardXp(heroId) > xpBefore);
    }

    [Fact]
    public void LordWin_Normal_Relation_RaisesRelationWithOpposingLord()
    {
        var client = Clients.First();
        var (heroId, opposingHeroId) = BindPlayerAgainstLord(client);
        int relationBefore = 0;
        Server.Call(() =>
        {
            var playerHero = Server.GetRegisteredObject<Hero>(heroId);
            var opposingHero = Server.GetRegisteredObject<Hero>(opposingHeroId);
            // Relation is kept between clan leaders; a leaderless clan has no effective pair.
            playerHero.Clan.SetLeader(playerHero);
            opposingHero.Clan.SetLeader(opposingHero);
            relationBefore = playerHero.GetRelation(opposingHero);
        });

        WinAgainstLord(client, opposingHeroId, BoardGameHelper.AIDifficulty.Normal, b => b._relationGained = true);

        var message = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>());
        Assert.Equal(LordBoardGameReward.Relation, message.Reward);

        // Vanilla ApplyPlayerRelation(opposingHero, 1); no Charm perks on a fresh hero to scale it.
        Server.Call(() => Assert.Equal(relationBefore + 1,
            Server.GetRegisteredObject<Hero>(heroId).GetRelation(Server.GetRegisteredObject<Hero>(opposingHeroId))));
    }

    [Fact]
    public void LordWin_Hard_Influence_CreditsOpposingLordsClan()
    {
        var client = Clients.First();
        var (heroId, opposingHeroId) = BindPlayerAgainstLord(client);
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        float influenceBefore = 0;
        Server.Call(() =>
        {
            // Vanilla only rolls influence against a lord of the player's own faction.
            var kingdom = Server.GetRegisteredObject<Kingdom>(kingdomId);
            Server.GetRegisteredObject<Hero>(heroId).Clan.Kingdom = kingdom;
            var opposingClan = Server.GetRegisteredObject<Hero>(opposingHeroId).Clan;
            opposingClan.Kingdom = kingdom;
            influenceBefore = opposingClan.Influence;
        });

        WinAgainstLord(client, opposingHeroId, BoardGameHelper.AIDifficulty.Hard, b => b._influenceGained = true);

        var message = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>());
        Assert.Equal(LordBoardGameReward.Influence, message.Reward);

        // Vanilla ApplyForBoardGameWon(opposingHero, 1f) credits the opposing lord's clan, not the player's.
        Server.Call(() => Assert.Equal(influenceBefore + 1f, Server.GetRegisteredObject<Hero>(opposingHeroId).Clan.Influence));
    }

    [Fact]
    public void LordWin_Hard_Renown_CreditsPlayerClan()
    {
        var client = Clients.First();
        var (heroId, opposingHeroId) = BindPlayerAgainstLord(client);
        float renownBefore = 0;
        Server.Call(() => renownBefore = Server.GetRegisteredObject<Hero>(heroId).Clan.Renown);

        WinAgainstLord(client, opposingHeroId, BoardGameHelper.AIDifficulty.Hard, b => b._renownGained = true);

        var message = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>());
        Assert.Equal(LordBoardGameReward.Renown, message.Reward);
        Server.Call(() => Assert.Equal(renownBefore + 1f, Server.GetRegisteredObject<Hero>(heroId).Clan.Renown));
    }

    [Fact]
    public void LordWin_Normal_ExtraXp_GivesOpposingLordStewardXp()
    {
        var client = Clients.First();
        var (_, opposingHeroId) = BindPlayerAgainstLord(client);
        float opposingXpBefore = StewardXp(opposingHeroId);

        WinAgainstLord(client, opposingHeroId, BoardGameHelper.AIDifficulty.Normal, b => b._opposingHeroExtraXPGained = true);

        Assert.True(Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>()).ExtraXp);
        Assert.True(StewardXp(opposingHeroId) > opposingXpBefore);
    }

    [Fact]
    public void LordWin_InfluenceOnNormal_Dropped()
    {
        var client = Clients.First();
        var (heroId, opposingHeroId) = BindPlayerAgainstLord(client);
        float xpBefore = StewardXp(heroId);

        WinAgainstLord(client, opposingHeroId, BoardGameHelper.AIDifficulty.Normal, b => b._influenceGained = true);

        var message = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>());
        Assert.Equal(LordBoardGameReward.Influence, message.Reward);

        // Influence only exists on Hard; the server drops the whole message.
        Assert.Equal(xpBefore, StewardXp(heroId));
    }

    [Fact]
    public void LordWin_ExtraXpOnHard_Dropped()
    {
        var client = Clients.First();
        var (heroId, opposingHeroId) = BindPlayerAgainstLord(client);
        float xpBefore = StewardXp(heroId);

        WinAgainstLord(client, opposingHeroId, BoardGameHelper.AIDifficulty.Hard, b => b._opposingHeroExtraXPGained = true);

        Assert.True(Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>()).ExtraXp);
        Assert.Equal(xpBefore, StewardXp(heroId));
    }

    private (string heroId, string opposingHeroId) BindPlayerAgainstLord(EnvironmentInstance client)
    {
        var (heroId, _) = CreatePlayerHeroParty("BoardGameRewards");
        var opposingHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("BoardGameRewards", client.NetPeer);
        }, MapEventDisabledMethods);
        return (heroId, opposingHeroId);
    }

    // rollOutcome stands in for vanilla's rolls, which run between the prefix and postfix.
    private static void WinAgainstLord(EnvironmentInstance client, string opposingHeroId,
        BoardGameHelper.AIDifficulty difficulty, Action<BoardGameCampaignBehavior> rollOutcome)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(opposingHeroId, out var opposing));
            var behavior = new BoardGameCampaignBehavior();
            behavior._difficulty = difficulty;
            BoardGameRewardPatches.Prefix(behavior, out int bet);
            behavior._opposingHeroExtraXPGained = false;
            rollOutcome(behavior);
            BoardGameRewardPatches.Postfix(behavior, opposing, BoardGameHelper.BoardGameState.Win, bet);
        });
    }

    private float StewardXp(string heroId)
    {
        float xp = 0;
        Server.Call(() => xp = Server.GetRegisteredObject<Hero>(heroId).HeroDeveloper.GetSkillXp(DefaultSkills.Steward));
        return xp;
    }

    // The player's own client must land on the server's value, not just the server.
    private void AssertGoldEverywhere(string heroId, int expected)
    {
        TestEnvironment.FlushCoalescer();
        Server.Call(() => Assert.Equal(expected, Server.GetRegisteredObject<Hero>(heroId).Gold));
        foreach (var client in Clients)
            client.Call(() => Assert.Equal(expected, client.GetRegisteredObject<Hero>(heroId).Gold));
    }
}
