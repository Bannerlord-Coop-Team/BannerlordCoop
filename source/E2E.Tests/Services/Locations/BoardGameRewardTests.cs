using Common.Network;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Locations.BoardGames.Messages;
using GameInterface.Services.Locations.BoardGames.Patches;
using GameInterface.Services.Players;
using SandBox.CampaignBehaviors;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using Xunit;
using Xunit.Abstractions;
using static Helpers.BoardGameHelper;

namespace E2E.Tests.Services.Locations;

public sealed class BoardGameRewardTests : MapEventTestBase
{
    private const string ControllerId = "BoardGameRewards";
    private const int StartingGold = 1000;

    public BoardGameRewardTests(ITestOutputHelper output) : base(output)
    {
    }

    [Theory]
    [InlineData(500, BoardGameState.Win, StartingGold + 500)]
    [InlineData(200, BoardGameState.Loss, StartingGold - 200)]
    public void TavernResult_ForwardsCapturedBetAndSettlesGoldEverywhere(int betAmount, BoardGameState state, int expectedGold)
    {
        var client = Clients.First();
        var heroId = BindPlayer(client);
        Server.Call(() => Server.GetRegisteredObject<Hero>(heroId).Gold = StartingGold);

        PlayTavernGame(client, betAmount, state);

        var message = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameTavernResult>());
        Assert.Equal(betAmount, message.BetAmount);
        Assert.Equal(state, message.GameOver);

        // Flush the coalesced gold sync so clients hold the server's value before asserting.
        TestEnvironment.FlushCoalescer();
        AssertGoldEverywhere(heroId, expectedGold);
    }

    [Theory]
    [InlineData(0, BoardGameState.Win)]
    [InlineData(500, BoardGameState.Draw)]
    public void TavernNonPayout_SendsNothing(int betAmount, BoardGameState state)
    {
        var client = Clients.First();

        PlayTavernGame(client, betAmount, state);

        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkBoardGameTavernResult>());
    }

    [Theory]
    [InlineData(BoardGameState.Loss)]
    [InlineData(BoardGameState.Draw)]
    public void LordNonWin_SendsNothing(BoardGameState state)
    {
        var client = Clients.First();
        var opposingHeroId = TestEnvironment.CreateRegisteredObject<Hero>();

        PlayAgainstLord(client, opposingHeroId, AIDifficulty.Normal, state);

        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>());
    }

    [Fact]
    public void LordWin_Normal_None_ForwardsAndAppliesStewardXp()
    {
        var client = Clients.First();
        var heroId = BindPlayer(client);
        var opposingHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        float xpBefore = StewardXp(heroId);

        PlayAgainstLord(client, opposingHeroId, AIDifficulty.Normal, BoardGameState.Win);

        var message = SentLordResult(client);
        Assert.Equal(AIDifficulty.Normal, message.Difficulty);
        Assert.Equal(LordBoardGameReward.None, message.Reward);
        Assert.False(message.ExtraXp);
        Assert.True(StewardXp(heroId) > xpBefore);
    }

    [Fact]
    public void LordWin_Normal_Relation_RaisesRelationWithOpposingLord()
    {
        var client = Clients.First();
        var heroId = BindPlayer(client);
        var opposingHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        Server.Call(() =>
        {
            var playerHero = Server.GetRegisteredObject<Hero>(heroId);
            var opposingHero = Server.GetRegisteredObject<Hero>(opposingHeroId);
            // Relation is kept between clan leaders; a leaderless clan has no effective pair.
            playerHero.Clan.SetLeader(playerHero);
            opposingHero.Clan.SetLeader(opposingHero);
        });
        int relationBefore = Relation(heroId, opposingHeroId);

        PlayAgainstLord(client, opposingHeroId, AIDifficulty.Normal, BoardGameState.Win, b => b._relationGained = true);

        Assert.Equal(LordBoardGameReward.Relation, SentLordResult(client).Reward);

        // Vanilla ApplyPlayerRelation(opposingHero, 1); no Charm perks on a fresh hero to scale it.
        Assert.Equal(relationBefore + 1, Relation(heroId, opposingHeroId));
    }

    [Fact]
    public void LordWin_Hard_Influence_CreditsOpposingLordsClan()
    {
        var client = Clients.First();
        BindPlayer(client);
        var opposingHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        // Vanilla only credits influence to a clan that has a kingdom.
        Server.Call(() =>
        {
            var opposingHero = Server.GetRegisteredObject<Hero>(opposingHeroId);
            opposingHero.Clan.Kingdom = Server.GetRegisteredObject<Kingdom>(kingdomId);
        });
        float influenceBefore = ClanInfluence(opposingHeroId);

        PlayAgainstLord(client, opposingHeroId, AIDifficulty.Hard, BoardGameState.Win, b => b._influenceGained = true);

        Assert.Equal(LordBoardGameReward.Influence, SentLordResult(client).Reward);

        // Vanilla ApplyForBoardGameWon(opposingHero, 1f) credits the opposing lord's clan, not the player's.
        Assert.Equal(influenceBefore + 1f, ClanInfluence(opposingHeroId));
    }

    [Fact]
    public void LordWin_Hard_Renown_CreditsPlayerClan()
    {
        var client = Clients.First();
        var heroId = BindPlayer(client);
        var opposingHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        float renownBefore = ClanRenown(heroId);

        PlayAgainstLord(client, opposingHeroId, AIDifficulty.Hard, BoardGameState.Win, b => b._renownGained = true);

        Assert.Equal(LordBoardGameReward.Renown, SentLordResult(client).Reward);

        // Vanilla GainRenownAction.Apply(playerHero, 1f) credits the player's clan.
        Assert.Equal(renownBefore + 1f, ClanRenown(heroId));
    }

    [Fact]
    public void LordWin_AfterRewardedWin_DoesNotRepeatReward()
    {
        var client = Clients.First();
        BindPlayer(client);
        var opposingHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        BoardGameCampaignBehavior behavior = null!;
        client.Call(() => behavior = new BoardGameCampaignBehavior());

        PlayAgainstLord(client, opposingHeroId, AIDifficulty.Hard, BoardGameState.Win, rollOutcome: b => b._renownGained = true, behavior: behavior);
        // Normal with no roll is vanilla's "gained nothing" route; Hard always rolls a reward.
        PlayAgainstLord(client, opposingHeroId, AIDifficulty.Normal, BoardGameState.Win, behavior: behavior);

        Assert.Collection(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>(),
            first => Assert.Equal(LordBoardGameReward.Renown, first.Reward),
            second => Assert.Equal(LordBoardGameReward.None, second.Reward));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LordWin_Normal_ExtraXp_GivesOpposingLordStewardXpOnlyWhenRolled(bool extraXp)
    {
        var client = Clients.First();
        BindPlayer(client);
        var opposingHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        float opposingXpBefore = StewardXp(opposingHeroId);

        PlayAgainstLord(client, opposingHeroId, AIDifficulty.Normal, BoardGameState.Win, b => b._opposingHeroExtraXPGained = extraXp);

        Assert.Equal(extraXp, SentLordResult(client).ExtraXp);
        Assert.Equal(extraXp, StewardXp(opposingHeroId) > opposingXpBefore);
    }

    private string BindPlayer(EnvironmentInstance client)
    {
        var (heroId, _) = CreatePlayerHeroParty(ControllerId);
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer(ControllerId, client.NetPeer);
        }, MapEventDisabledMethods);
        return heroId;
    }

    private static void PlayTavernGame(EnvironmentInstance client, int bet, BoardGameState state)
    {
        client.Call(() =>
        {
            var behavior = new BoardGameCampaignBehavior();
            behavior._betAmount = bet;
            BoardGameRewardPatches.Prefix(behavior, out int capturedBet);
            behavior._betAmount = 0; // vanilla SetBetAmount(0) at the end of OnPlayerBoardGameOver
            BoardGameRewardPatches.Postfix(behavior, null, state, capturedBet);
        });
    }

    // rollOutcome stands in for vanilla's rolls, which run between the prefix and postfix.
    // Pass a behavior to replay on one instance, as vanilla does across games.
    private static void PlayAgainstLord(
        EnvironmentInstance client,
        string opposingHeroId,
        AIDifficulty difficulty,
        BoardGameState state,
        Action<BoardGameCampaignBehavior>? rollOutcome = null,
        BoardGameCampaignBehavior? behavior = null)
    {
        client.Call(() =>
        {
            var opposing = client.GetRegisteredObject<Hero>(opposingHeroId);
            var instance = behavior ?? new BoardGameCampaignBehavior();
            instance._difficulty = difficulty;
            BoardGameRewardPatches.Prefix(instance, out int capturedBet);
            rollOutcome?.Invoke(instance);
            BoardGameRewardPatches.Postfix(instance, opposing, state, capturedBet);
        });
    }

    private static NetworkBoardGameLordResult SentLordResult(EnvironmentInstance client)
        => Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBoardGameLordResult>());

    private float StewardXp(string heroId)
        => ReadServerHero(heroId, h => h.HeroDeveloper.GetSkillXp(DefaultSkills.Steward));

    private int Relation(string heroId, string otherHeroId)
        => ReadServerHero(heroId, h => h.GetRelation(Server.GetRegisteredObject<Hero>(otherHeroId)));

    private float ClanInfluence(string heroId) => ReadServerHero(heroId, h => h.Clan.Influence);

    private float ClanRenown(string heroId) => ReadServerHero(heroId, h => h.Clan.Renown);

    private T ReadServerHero<T>(string heroId, Func<Hero, T> read)
    {
        T value = default!;
        Server.Call(() => value = read(Server.GetRegisteredObject<Hero>(heroId)));
        return value;
    }

    private void AssertGoldEverywhere(string heroId, int expected)
    {
        Server.Call(() => Assert.Equal(expected, Server.GetRegisteredObject<Hero>(heroId).Gold));
        foreach (var client in Clients)
            client.Call(() => Assert.Equal(expected, client.GetRegisteredObject<Hero>(heroId).Gold));
    }
}
