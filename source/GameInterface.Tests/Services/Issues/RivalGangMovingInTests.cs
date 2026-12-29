using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn.Messages;
using HarmonyLib;
using ProtoBuf;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using Xunit;
using Branch = GameInterface.Services.Issues.Quests.RivalGangMovingIn.RivalGangMovingInBranch;
using Issue = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssue;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks what survives a different local clock and the two directions of the fight handshake.</summary>
public class RivalGangMovingInTests
{
    [Fact]
    public void AcceptReplacesBothConstructorDeadlinesAndTheJournalDueTime()
    {
        var source = WithDeadlines(12345678901, 67890123456);
        var server = WithDeadlines(12345670000, 67890120000);
        var strategy = new RivalGangMovingInQuestSolutionAcceptStrategy();

        strategy.Apply(server, strategy.Capture(source));

        var quest = (Quest)server.IssueQuest;
        Assert.Equal(12345678901, quest._preparationCompletionTime.NumTicks);
        Assert.Equal(67890123456, quest._questTimeoutTime.NumTicks);
        Assert.Equal(67890123456, quest.QuestDueTime.NumTicks);
    }

    [Fact]
    public void FightNoticeKeepsTheTwoHenchmenAndTheirPartiesDistinct()
    {
        var sent = new NetworkRivalGangBattle("giver", "generation", RivalGangNotice.Fight,
            "rival-party", "ally-party", "rival-hero", "ally-hero");

        var received = RoundTrip(sent);

        Assert.Equal("giver", received.IssueOwnerId);
        Assert.Equal("generation", received.IssueId);
        Assert.Equal((byte)RivalGangNotice.Fight, received.Notice);
        Assert.Equal("rival-party", received.RivalPartyId);
        Assert.Equal("ally-party", received.AllyPartyId);
        Assert.Equal("rival-hero", received.RivalHenchmanId);
        Assert.Equal("ally-hero", received.AllyHenchmanId);
    }

    [Fact]
    public void FirstSpawnKeepsTheOwnerAndBestFiveOriginalSeedsAheadOfTheAllies()
    {
        var owner = (MapEventParty)RuntimeHelpers.GetUninitializedObject(typeof(MapEventParty));
        var ally = (MapEventParty)RuntimeHelpers.GetUninitializedObject(typeof(MapEventParty));
        owner._roster = new FlattenedTroopRoster();
        var player = Troop(1);
        var regular = Troop(10);
        var veteran = Troop(25);
        var ready = new List<(FlattenedTroopRosterElement, MapEventParty, float)>();
        for (var i = 0; i < 21; i++) ready.Add((Fighter(regular, 100 + i), ally, 1f));
        for (var seed = 1; seed <= 32; seed++)
        {
            var troop = seed == 1 ? player : seed >= 25 ? veteran : regular;
            var fighter = Fighter(troop, seed);
            if (seed == 25) fighter.IsWounded = true;
            owner.Troops[fighter.Descriptor] = fighter;
            if (!fighter.IsWounded) ready.Add((fighter, owner, 0f));
        }

        RivalGangEncounterHandler.SelectFighters(ready, owner, player);

        var spawn = ready.Take(25).ToList();
        Assert.Equal(new[] { 1, 26, 27, 28, 29, 30 },
            spawn.Where(t => t.Item2 == owner).Select(t => t.Item1.Descriptor.UniqueSeed));
        Assert.Equal(19, spawn.Count(t => t.Item2 == ally));
        Assert.Equal(32, owner.Troops.Count());
        Assert.True(owner.Troops[new UniqueTroopDescriptor(25)].IsWounded);
    }

    private static CharacterObject Troop(int level)
    {
        var character = (CharacterObject)RuntimeHelpers.GetUninitializedObject(typeof(CharacterObject));
        ((BasicCharacterObject)character).Level = level;
        return character;
    }

    private static FlattenedTroopRosterElement Fighter(CharacterObject troop, int seed) =>
        new(troop, uniqueNo: new UniqueTroopDescriptor(seed));

    [Fact]
    public void RoutPreservesThePartyAndExactTroopSeed()
    {
        var received = RoundTrip(new RequestRivalGangRout("owner-party", 16833529));

        Assert.Equal("owner-party", received.MapEventPartyId);
        Assert.Equal(16833529, received.TroopSeed);
    }

    [Theory]
    [InlineData((byte)Branch.LoyalVictory, BattleState.AttackerVictory, false)]
    [InlineData((byte)Branch.LoyalDefeat, BattleState.DefenderVictory, false)]
    [InlineData((byte)Branch.LoyalRetreat, BattleState.None, false)]
    [InlineData((byte)Branch.BetrayalVictory, BattleState.AttackerVictory, true)]
    [InlineData((byte)Branch.BetrayalDefeat, BattleState.DefenderVictory, true)]
    [InlineData((byte)Branch.BetrayalRetreat, BattleState.None, true)]
    public void ServerReadsTheOwnersResultAndSideFromTheSameRequest(byte proof, BattleState state, bool betrayed)
    {
        var received = RoundTrip(new RequestQuestBranch("giver", "generation", proof));

        var result = RivalGangMovingInFinalizationProofStrategy.FightResult((Branch)received.Proof);

        Assert.Equal("generation", received.IssueId);
        Assert.True(result.HasValue);
        Assert.Equal((state, betrayed), result.Value);
    }

    private static Issue WithDeadlines(long preparation, long timeout)
    {
        var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
        AccessTools.Field(typeof(Quest), nameof(Quest._preparationCompletionTime)).SetValue(quest, new CampaignTime(preparation));
        AccessTools.Field(typeof(Quest), nameof(Quest._questTimeoutTime)).SetValue(quest, new CampaignTime(timeout));
        quest.QuestDueTime = new CampaignTime(timeout);
        var issue = (Issue)RuntimeHelpers.GetUninitializedObject(typeof(Issue));
        issue.IssueQuest = quest;
        return issue;
    }

    private static T RoundTrip<T>(T message)
    {
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, message);
        stream.Position = 0;
        return Serializer.Deserialize<T>(stream);
    }
}
