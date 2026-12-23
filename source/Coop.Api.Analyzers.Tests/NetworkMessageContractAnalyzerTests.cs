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

[ProtoContract]
public readonly struct WithMemberProperty : ICommand
{
    [ProtoMember(1)] public string Id { get; }
    public WithMemberProperty(string id) { Id = id; }
}

public readonly struct WithoutContract : ICommand { }

[ProtoContract]
public class WithoutParameterlessConstructor : ICommand
{
    [ProtoMember(1)] public string Id;
    public WithoutParameterlessConstructor(string id) { Id = id; }
}

[ProtoContract(SkipConstructor = true)]
public class SkipsConstructor : ICommand
{
    [ProtoMember(1)] public string Id;
    public SkipsConstructor(string id) { Id = id; }
}

[ProtoContract]
public struct WithoutMembers : ICommand { public string Id { get; set; } }

[ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
public struct WithImplicitFields : ICommand { public string Id; }

public class Sender
{
    private readonly ICoopNetwork network;

    public Sender(ICoopNetwork network) { this.network = network; }

    public void SendBoth(object sender)
    {
        network.SendAll(new WithContract());
        network.SendAll(new WithMemberProperty(""a""));
        network.SendTo(sender, new WithoutContract());
        network.SendAll(new WithoutParameterlessConstructor(""a""));
        network.SendAll(new SkipsConstructor(""a""));
        network.SendAll(new WithoutMembers());
        network.SendAll(new WithImplicitFields());
    }
}";

    [Fact]
    public async Task MessageProtobufCantRoundTrip_IsReported()
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new NetworkMessageContractAnalyzer(), Source);

        Assert.All(diagnostics, diagnostic => Assert.Equal(NetworkMessageContractAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Equal(
            new[]
            {
                "'WithoutContract' is sent over the network but has no [ProtoContract], so sending it throws",
                "'WithoutParameterlessConstructor' is sent over the network but has no parameterless constructor, so receiving it throws",
                "'WithoutMembers' is sent over the network but none of its fields or properties is a [ProtoMember], so they arrive empty",
            },
            diagnostics.Select(diagnostic => diagnostic.GetMessage()));
    }
}
