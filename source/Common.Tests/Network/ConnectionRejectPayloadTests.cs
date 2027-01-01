using Common.Network;
using LiteNetLib.Utils;
using Xunit;

namespace Common.Tests.Network;

public class ConnectionRejectPayloadTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(42)]
    [InlineData(100)]
    public void ServerLoading_RoundTripsItsProgress(byte progress)
    {
        NetDataWriter written = ConnectionRejectPayload.WriteServerLoading(progress);

        Assert.Equal(new byte[] { 3, progress }, written.CopyData());
        Assert.Equal(ConnectionRejectCode.ServerLoading, ConnectionRejectPayload.Read(new NetDataReader(written), out byte read));
        Assert.Equal(progress, read);
    }

    // IServerLoadProgress.Report takes any byte, so the writer keeps the server inside the documented range.
    [Fact]
    public void WriteServerLoading_CapsProgressAt100()
    {
        Assert.Equal(new byte[] { 3, 100 }, ConnectionRejectPayload.WriteServerLoading(101).CopyData());
    }

    [Theory]
    [InlineData(new byte[] { 3, 101 }, 100)]
    [InlineData(new byte[] { 3, 255 }, 100)]
    [InlineData(new byte[] { 3, 50, 9, 9 }, 50)]
    public void Read_CapsOutOfRangeProgressAndIgnoresTrailingBytes(byte[] payload, byte expected)
    {
        Assert.Equal(ConnectionRejectCode.ServerLoading, ConnectionRejectPayload.Read(new NetDataReader(payload), out byte progress));
        Assert.Equal(expected, progress);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 3 })]
    [InlineData(new byte[] { 200, 50 })]
    public void Read_MissingTruncatedOrUnknownPayload_IsNone(byte[] payload)
    {
        Assert.Equal(ConnectionRejectCode.None, ConnectionRejectPayload.Read(new NetDataReader(payload), out byte progress));
        Assert.Equal(0, progress);
    }

    [Theory]
    [InlineData(ConnectionRejectCode.IncorrectPassword)]
    [InlineData(ConnectionRejectCode.ServerRestarting)]
    [InlineData(ConnectionRejectCode.ServerFull)]
    public void SingleByteCodes_KeepTheirExistingOneByteWireForm(ConnectionRejectCode code)
    {
        NetDataWriter written = ConnectionRejectPayload.Write(code);

        Assert.Equal(new[] { (byte)code }, written.CopyData());
        Assert.Equal(code, ConnectionRejectPayload.Read(new NetDataReader(written), out _));
    }
}
