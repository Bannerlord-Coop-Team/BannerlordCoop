using System.Linq;
using Xunit;

namespace Coop.Api.Analyzers.Tests;

public class MessageNamespaceAnalyzerTests
{
    private const string Source = @"
using Common.Messaging;
using Coop.Api.Messaging;
using ProtoBuf;

[ProtoContract]
public readonly struct NetworkGlobal : ICommand { }

namespace Common.Messaging.Extra
{
    [ProtoContract]
    public readonly struct NetworkInCoopNamespace : ICommand { }
}

namespace SomeMod.Network
{
    [ProtoContract]
    public readonly struct NetworkInModNamespace : ICommand { }

    public class SomeAddon : Coop.Api.CoopAddon
    {
        public override int ApiVersion => CurrentApiVersion;
    }
}";

    [Fact]
    public async Task NetworkType_OutsideModNamespace_IsReported()
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new MessageNamespaceAnalyzer(), Source);

        Assert.All(diagnostics, diagnostic => Assert.Equal(MessageNamespaceAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Equal(
            new[] { "NetworkGlobal", "NetworkInCoopNamespace" },
            diagnostics.Select(diagnostic => diagnostic.GetMessage().Split('\'')[1]).OrderBy(name => name));
    }
}
