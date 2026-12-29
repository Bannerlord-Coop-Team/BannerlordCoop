using GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;
using GameInterface.Services.ObjectManager;
using Moq;
using ProtoBuf;
using System.IO;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit;
using static TaleWorlds.Core.BattleSideEnum;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssue;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks the two spawn messages, village capture and battle results after a party leaves.</summary>
public class VillageCommonsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("rival")]
    public void PartyBindingsRoundTripBeforeAndAfterTheRivalSpawns(string? rivalId)
    {
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, new NetworkVillageCommonsParties("giver", "issue", "escort", rivalId));
        stream.Position = 0;
        var received = Serializer.Deserialize<NetworkVillageCommonsParties>(stream);
        Assert.Equal("giver", received.IssueOwnerId);
        Assert.Equal("issue", received.IssueId);
        Assert.Equal("escort", received.HerdersId);
        Assert.Equal(rivalId, received.RivalId);
    }

    [Fact]
    public void MirrorUsesTheServersVillageEvenWhenLocalNotableOrderDiffers()
    {
        var server = (Issue)RuntimeHelpers.GetUninitializedObject(typeof(Issue));
        var mirror = (Issue)RuntimeHelpers.GetUninitializedObject(typeof(Issue));
        server._targetSettlement = (Settlement)RuntimeHelpers.GetUninitializedObject(typeof(Settlement));
        mirror._targetSettlement = (Settlement)RuntimeHelpers.GetUninitializedObject(typeof(Settlement));
        var target = (Settlement)RuntimeHelpers.GetUninitializedObject(typeof(Settlement));
        var id = "pasture";
        var objects = new Mock<IObjectManager>();
        objects.Setup(manager => manager.TryGetIdWithLogging(server._targetSettlement, out id)).Returns(true);
        objects.Setup(manager => manager.TryGetObjectWithLogging(id, out target)).Returns(true);
        var strategy = new LandlordNeedsAccessToVillageCommonsCreationCaptureStrategy(objects.Object);

        strategy.ApplyAfterCreation(mirror, strategy.Capture(server));

        Assert.Same(target, mirror._targetSettlement);
    }

    [Theory]
    // Owner, rival, surviving herders, winner, retreat, success.
    [InlineData(Attacker, Defender, Attacker, Attacker, false, true)]
    [InlineData(Defender, Attacker, Defender, Defender, false, true)]
    [InlineData(Attacker, Attacker, Defender, Attacker, false, false)]
    [InlineData(Defender, Attacker, Defender, Attacker, false, false)]
    [InlineData(Defender, Attacker, None, Defender, false, false)]
    [InlineData(Defender, None, Defender, Defender, false, false)]
    [InlineData(Defender, Attacker, Defender, Defender, true, false)]
    [InlineData(None, Attacker, Defender, Defender, false, false)]
    [InlineData(None, Attacker, None, None, false, false)]
    public void OwnerMustDefeatTheRivalAndSaveTheHerders(BattleSideEnum owner, BattleSideEnum rival,
        BattleSideEnum herders, BattleSideEnum winner, bool retreated, bool won)
    {
        Assert.Equal(won, VillageCommonsWorldEventService.OwnerWon(owner, rival, herders, winner, retreated));
    }
}
