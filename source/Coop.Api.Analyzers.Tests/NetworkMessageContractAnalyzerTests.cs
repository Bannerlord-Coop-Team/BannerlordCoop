using Xunit;

namespace Coop.Api.Analyzers.Tests;

public class NetworkMessageContractAnalyzerTests
{
    private const string Source = @"
using Coop.Api.Messaging;
using Coop.Api;
using ProtoBuf;

[ProtoContract]
public readonly struct WithContract : ICommand { }

public readonly struct WithoutContract : ICommand { }

public class Sender
{
    private readonly ICoopNetwork network;

    public Sender(ICoopNetwork network) { this.network = network; }

    public void SendBoth(object sender)
    {
        network.SendAll(new WithContract());
        network.SendTo(sender, new WithoutContract());
    }
}";

    [Fact]
    public async Task MessageWithoutProtoContract_IsReported()
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new NetworkMessageContractAnalyzer(), Source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(NetworkMessageContractAnalyzer.DiagnosticId, diagnostic.Id);
        Assert.Contains("WithoutContract", diagnostic.GetMessage());
    }
}
