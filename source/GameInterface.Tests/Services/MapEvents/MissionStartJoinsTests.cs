using GameInterface.Services.MapEvents;
using LiteNetLib;
using Moq;
using System;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>The joins of one mission start: a player who isn't told about the start doesn't keep the battle waiting.</summary>
public class MissionStartJoinsTests
{
    private const string Battle = "battle";
    private const string Requester = "requester";
    private const string Teammate = "teammate";

    private readonly Guid requesterJoin = Guid.NewGuid();
    private readonly Guid teammateJoin = Guid.NewGuid();
    private readonly Mock<IBattleJoinReservations> reservations = new();
    private readonly MissionStartJoins joins;

    public MissionStartJoinsTests()
    {
        reservations.Setup(r => r.Reserve(Battle, Requester, It.IsAny<NetPeer>(), true)).Returns(requesterJoin);
        reservations.Setup(r => r.Reserve(Battle, Teammate, It.IsAny<NetPeer>(), true)).Returns(teammateJoin);
        joins = new MissionStartJoins(reservations.Object, Battle);
        joins.Reserve(Requester, null!);
        joins.Reserve(Teammate, null!);
    }

    [Fact]
    public void Reserve_SamePlayerAgain_KeepsTheFirstJoin()
    {
        joins.Reserve(Requester, null!);

        reservations.Verify(r => r.Reserve(Battle, Requester, It.IsAny<NetPeer>(), true), Times.Once());
    }

    [Fact]
    public void CancelUntold_TakesBackOnlyTheJoinsOfPlayersNotTold()
    {
        Guid told = default;
        joins.Tell(Requester, join => told = join);

        joins.CancelUntold();

        Assert.Equal(requesterJoin, told);
        reservations.Verify(r => r.Cancel(Battle, Teammate, teammateJoin), Times.Once());
        reservations.Verify(r => r.Cancel(Battle, Requester, It.IsAny<Guid>()), Times.Never());
    }

    [Fact]
    public void Tell_WhenTheSendFails_LeavesTheJoinToBeTakenBack()
    {
        Assert.Throws<InvalidOperationException>(() => joins.Tell(Requester, _ => throw new InvalidOperationException()));

        joins.CancelUntold();

        reservations.Verify(r => r.Cancel(Battle, Requester, requesterJoin), Times.Once());
    }
}
