using Coop.Api.Messaging;
using Coop.Tests.Stubs;
using GameInterface.Utils;
using Missions;
using Missions.Battles;
using Missions.Messages;
#if COOP_NAVAL
using Missions.Naval;
#endif
using Moq;
using ProtoBuf;
using System.IO;
using Xunit;

namespace Coop.Tests.Missions.Battles;

public class BattleWaterClockTests
{
    private readonly Mock<IBattleNetwork> network = new();
    private readonly StubMessageBroker messageBroker = new();
    private readonly Mock<IBattleSession> session = new();
    private readonly FakeWaterClock waterClock = new();
    private readonly BattleWaterClock clock;

    public BattleWaterClockTests()
    {
        session.SetupGet(s => s.HostEpoch).Returns(2);
        session.SetupGet(s => s.InstanceId).Returns("battle");
        clock = new BattleWaterClock(network.Object, messageBroker, session.Object, new HostEpochPolicy(), waterClock,
            new BattleWaterTimeEstimator());
    }

    [Fact]
    public void WithoutThePatch_TickAndSamplesDoNothing()
    {
        waterClock.Installed = false;
        session.SetupGet(s => s.IsLocalHost).Returns(true);

        clock.Tick(5f);
        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 5000f, 2));
        clock.SendTimeTo("peer");
        clock.Dispose();

        Assert.Equal(0, waterClock.Begins);
        Assert.Equal(0, waterClock.Writes);
        Assert.Equal(0, waterClock.Ends);
        Assert.Equal(0, clock.SamplesAccepted);
        network.VerifyNoOtherCalls();
    }

    [Fact]
    public void Start_WithoutHostTime_BeginsAtTheSharedBattleStartTime()
    {
        waterClock.Vanilla = 1234.5f;

        clock.Start();

        Assert.True(waterClock.IsRedirected);
        Assert.Equal(BattleWaterClock.BattleStartWaterTime, waterClock.BeganAt);
    }

    [Fact]
    public void Start_AfterAHostTimeArrivedDuringLoading_BeginsAtTheHostTime()
    {
        waterClock.Vanilla = 1000f;
        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 700f, 2));

        clock.Start();

        Assert.Equal(700f, waterClock.BeganAt);
    }

    [Fact]
    public void Tick_StartsTheClockWhenAfterStartWasSkipped()
    {
        waterClock.Vanilla = 1000f;

        clock.Tick(0.016f);
        clock.Start();

        Assert.Equal(1, waterClock.Begins);
        Assert.Equal(BattleWaterClock.BattleStartWaterTime, waterClock.WrittenTime);
    }

    [Fact]
    public void Client_WritesTheAdoptedHostTime()
    {
        waterClock.Vanilla = 1000f;
        clock.Tick(0.016f);

        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 5000f, 2));
        waterClock.Vanilla = 1000.25f;
        clock.Tick(0.016f);

        Assert.Equal(1, clock.SamplesAccepted);
        Assert.Equal(5000.25f, waterClock.WrittenTime);
    }

    [Fact]
    public void Client_DropsASupersededHostsTime()
    {
        waterClock.Vanilla = 1000f;

        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 5000f, 1));

        Assert.Equal(0, clock.SamplesAccepted);
        Assert.False(clock.Estimator.HasHostTime);
    }

    [Fact]
    public void Client_DropsANonFiniteHostTime()
    {
        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", float.NaN, 2));
        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", float.PositiveInfinity, 2));

        Assert.Equal(0, clock.SamplesAccepted);
    }

    [Fact]
    public void AFailedRedirect_IsNotRetriedEveryFrame()
    {
        waterClock.RefuseOverride = true;

        clock.Tick(0.016f);
        clock.Tick(0.016f);

        Assert.Equal(1, waterClock.Begins);
        Assert.Equal(0, waterClock.Writes);
        network.VerifyNoOtherCalls();
    }

    [Fact]
    public void Host_IgnoresTimeSamplesAndBroadcastsItsOwnEverySecond()
    {
        session.SetupGet(s => s.IsLocalHost).Returns(true);
        waterClock.Vanilla = 1000f;

        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 5000f, 2));
        clock.Tick(0.5f);
        waterClock.Vanilla = 1004f;
        clock.Tick(0.4f);
        waterClock.Vanilla = 1008f;
        clock.Tick(0.4f);

        Assert.Equal(0, clock.SamplesAccepted);
        network.Verify(n => n.SendAll(It.Is<NetworkBattleWaterTime>(m => m.WaterTime == 0f && m.HostEpoch == 2)), Times.Once);
        network.Verify(n => n.SendAll(It.IsAny<IMessage>()), Times.Once);
    }

    [Fact]
    public void Host_SendsItsTimeToAnEnteringPeer()
    {
        session.SetupGet(s => s.IsLocalHost).Returns(true);
        waterClock.Vanilla = 1000f;
        clock.Tick(0.016f);
        waterClock.Vanilla = 1010f;
        clock.Tick(0.016f);

        clock.SendTimeTo("peer");

        network.Verify(n => n.Send("peer", It.Is<NetworkBattleWaterTime>(m => m.WaterTime == 10f && m.HostEpoch == 2)), Times.Once);
    }

    [Fact]
    public void Client_OnAHostChange_SendsItsTimeToTheNewHost()
    {
        waterClock.Vanilla = 1000f;
        clock.Tick(0.016f);

        messageBroker.Publish(this, new BattleHostMigrated("battle", "old-host", "new-host", 3));

        network.Verify(n => n.Send("new-host", It.Is<NetworkBattleWaterTime>(m => !m.FromHost && m.HostEpoch == 3 && m.WaterTime == 0f)),
            Times.Once);
    }

    [Fact]
    public void Client_IgnoresAnotherBattlesHostChange()
    {
        waterClock.Vanilla = 1000f;
        clock.Tick(0.016f);

        messageBroker.Publish(this, new BattleHostMigrated("other-battle", "old-host", "new-host", 3));

        network.VerifyNoOtherCalls();
    }

    [Fact]
    public void PromotedHost_SendsNoReportToItself()
    {
        waterClock.Vanilla = 1000f;
        clock.Tick(0.016f);
        session.SetupGet(s => s.IsLocalHost).Returns(true);

        messageBroker.Publish(this, new BattleHostMigrated("battle", "old-host", "me", 3));

        network.Verify(n => n.Send(It.IsAny<string>(), It.IsAny<IMessage>()), Times.Never);
    }

    [Fact]
    public void PromotedHost_CatchesUpToAReportThatArrivedBeforeItsOwnAssignment()
    {
        waterClock.Vanilla = 1000f;
        clock.Tick(0.016f);

        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 3000f, 3, fromHost: false));
        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 2500f, 3, fromHost: false));
        session.SetupGet(s => s.IsLocalHost).Returns(true);
        session.SetupGet(s => s.HostEpoch).Returns(3);
        waterClock.Vanilla = 1000.5f;
        clock.Tick(0.016f);

        Assert.Equal(3000.5f, waterClock.WrittenTime);
    }

    [Fact]
    public void PromotedHost_KeepsAReportForANewerEpochUntilThatEpochArrives()
    {
        waterClock.Vanilla = 1000f;
        clock.Tick(0.016f);

        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 3000f, 4, fromHost: false));
        session.SetupGet(s => s.IsLocalHost).Returns(true);
        session.SetupGet(s => s.HostEpoch).Returns(3);
        waterClock.Vanilla = 1000.5f;
        clock.Tick(0.016f);
        Assert.Equal(0.5f, waterClock.WrittenTime);

        session.SetupGet(s => s.HostEpoch).Returns(4);
        waterClock.Vanilla = 1001f;
        clock.Tick(0.016f);

        Assert.Equal(3001f, waterClock.WrittenTime);
    }

    [Fact]
    public void Client_DropsAReportForAnEpochItAlreadyHolds()
    {
        waterClock.Vanilla = 1000f;
        clock.Tick(0.016f);

        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 3000f, 2, fromHost: false));
        session.SetupGet(s => s.IsLocalHost).Returns(true);
        session.SetupGet(s => s.HostEpoch).Returns(3);
        waterClock.Vanilla = 1000.5f;
        clock.Tick(0.016f);

        Assert.Equal(0.5f, waterClock.WrittenTime);
    }

    [Fact]
    public void Host_JumpsForwardToAClientTimeFarAhead()
    {
        session.SetupGet(s => s.IsLocalHost).Returns(true);
        waterClock.Vanilla = 1000f;
        clock.Tick(0.016f);

        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 3000f, 3, fromHost: false));
        waterClock.Vanilla = 1000.5f;
        clock.Tick(0.016f);

        Assert.Equal(3000.5f, waterClock.WrittenTime);
    }

    [Fact]
    public void Client_IgnoresAnotherClientsReport()
    {
        waterClock.Vanilla = 1000f;
        clock.Tick(0.016f);

        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 3000f, 2, fromHost: false));
        waterClock.Vanilla = 1000.5f;
        clock.Tick(0.016f);

        Assert.Equal(0.5f, waterClock.WrittenTime);
        Assert.False(clock.Estimator.HasHostTime);
    }

    [Fact]
    public void Dispose_GivesTheEngineItsClockBackOnce()
    {
        clock.Tick(0.016f);

        clock.Dispose();
        clock.Dispose();

        Assert.Equal(1, waterClock.Ends);
        Assert.False(waterClock.IsRedirected);
    }

    [Fact]
    public void Dispose_BeforeAnyTick_LeavesTheEngineClockAlone()
    {
        clock.Dispose();

        Assert.Equal(0, waterClock.Ends);
    }

    [Fact]
    public void Message_SurvivesTheWire()
    {
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, new NetworkBattleWaterTime("battle", 4321.25f, 3, fromHost: false));
        stream.Position = 0;

        var copy = Serializer.Deserialize<NetworkBattleWaterTime>(stream);

        Assert.Equal("battle", copy.BattleInstanceId);
        Assert.Equal(4321.25f, copy.WaterTime);
        Assert.Equal(3, copy.HostEpoch);
        Assert.False(copy.FromHost);
    }

#if COOP_NAVAL && DEBUG
    [Fact]
    public void DebugLine_ReportsPatchVanillaAndOffset()
    {
        waterClock.Vanilla = 1000f;
        clock.AcceptWaterTime(new NetworkBattleWaterTime("battle", 1002.5f, 2));
        clock.Tick(0.016f);

        string line = NavalWaterClockCoopCommand.Describe(waterClock, clock);

        Assert.StartsWith("NAVAL_WATER_CLOCK installed=true redirected=true", line);
        Assert.Contains("written=1002.500 vanilla=1000.000 offset=2.500", line);
        Assert.Contains("battle=naval host=false hostTime=true samples=1", line);
    }
#endif

    /// <summary>An installed water clock in memory, counting what the battle clock asks of it.</summary>
    private sealed class FakeWaterClock : IWaterClock
    {
        public bool Installed = true;
        public bool RefuseOverride;
        public float Vanilla;
        public float BeganAt;
        public int Begins;
        public int Writes;
        public int Ends;

        public bool IsInstalled => Installed;

        public bool IsRedirected { get; private set; }

        public string Status => Installed ? "installed" : "disabled: test";

        public float WrittenTime { get; private set; }

        public bool TryInstall() => Installed;

        public bool TryReadVanillaMissionTime(out float waterTime)
        {
            waterTime = Vanilla;
            return Installed;
        }

        public bool TryRedirect(float waterTime)
        {
            if (!Installed) return false;
            Begins++;
            if (RefuseOverride) return false;
            BeganAt = waterTime;
            WrittenTime = waterTime;
            IsRedirected = true;
            return true;
        }

        public void SetWaterTime(float waterTime)
        {
            if (!Installed) return;
            Writes++;
            WrittenTime = waterTime;
        }

        public void Restore()
        {
            if (!IsRedirected) return;
            Ends++;
            IsRedirected = false;
        }
    }
}
