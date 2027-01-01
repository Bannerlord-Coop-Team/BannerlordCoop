using Common.Commands;
using Coop.Api.Commands;
using Coop.Core.Server.Services.ServerLoad;
using Coop.Core.Server.Services.ServerLoad.Commands;
using Xunit;

namespace Coop.Tests.Server.Services.ServerLoad;

public class SetLoadProgressCommandTests
{
    private readonly ServerLoadProgress loadProgress = new ServerLoadProgress();

    private CoopCommandResult Run(params string[] args) =>
        new SetLoadProgressCommand(loadProgress).ProcessCommand(new CoopCommandArgsFactory().FromValues(args));

    [Theory]
    [InlineData("0", (byte)0)]
    [InlineData("100", (byte)100)]
    public void Progress_FromZeroThroughOneHundred_HoldsJoinsAtThatProgress(string arg, byte expected)
    {
        Assert.True(Run(arg).Succeeded);
        Assert.Equal(expected, loadProgress.Current);
    }

    [Fact]
    public void Done_ReopensJoins()
    {
        loadProgress.Report(50);

        Assert.True(Run("DONE").Succeeded);
        Assert.Null(loadProgress.Current);
    }

    [Theory]
    [InlineData("101")]
    [InlineData("-1")]
    [InlineData("+5")]
    [InlineData("half")]
    public void Progress_OutsideZeroThroughOneHundred_IsRefusedAndKeepsTheServerJoinable(string arg)
    {
        CoopCommandResult result = Run(arg);

        Assert.False(result.Succeeded);
        Assert.Null(loadProgress.Current);
    }
}
