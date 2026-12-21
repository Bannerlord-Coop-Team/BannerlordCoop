using Common.Commands;
using Coop.Api.Commands;
using Coop.Core.Server.Connections;
using Moq;
using System;
using System.Collections.Generic;
using Xunit;

namespace Coop.Tests.Server.Connections;

/// <summary>Tests the coop.access console commands' parsing and replies.</summary>
public class PlayerAccessCommandsTests
{
    private const string PlayerId = "76561198000000042";

    private readonly Mock<IPlayerAccessControl> accessControl = new Mock<IPlayerAccessControl>(MockBehavior.Strict);

    [Theory]
    [InlineData(PlayerAccessChange.Changed, true, "Added 76561198000000042 to the blacklist.")]
    [InlineData(PlayerAccessChange.Unchanged, true, "76561198000000042 is already on the blacklist.")]
    [InlineData(PlayerAccessChange.Failed, false, "The blacklist file could not be read or saved. The server log says why.")]
    public void Add_RepliesWithWhatTheChangeDid(PlayerAccessChange change, bool succeeded, string output)
    {
        accessControl.Setup(control => control.Add(PlayerAccessList.Blacklist, PlayerId)).Returns(change);

        CoopCommandResult result = new PlayerAccessCommands.AddCoopCommand(accessControl.Object)
            .ProcessCommand(Args("Blacklist", PlayerId));

        Assert.Equal(succeeded, result.Succeeded);
        Assert.Equal(output, result.Output);
        accessControl.Verify(control => control.Add(PlayerAccessList.Blacklist, PlayerId), Times.Once);
        accessControl.VerifyNoOtherCalls();
    }

    // An id with a control character inside gets past the console's argument check, but it is no controller id.
    [Fact]
    public void Add_InvalidId_RepliesThatItIsNotAControllerId()
    {
        const string badId = "765611980\u000100000042";
        accessControl.Setup(control => control.Add(PlayerAccessList.Blacklist, badId)).Returns(PlayerAccessChange.InvalidId);

        CoopCommandResult result = new PlayerAccessCommands.AddCoopCommand(accessControl.Object)
            .ProcessCommand(Args("blacklist", badId));

        Assert.False(result.Succeeded);
        Assert.Equal("'" + badId + "' is not a controller id.", result.Output);
    }

    [Fact]
    public void Remove_FromTheWhitelist_NamesTheWhitelist()
    {
        accessControl.Setup(control => control.Remove(PlayerAccessList.Whitelist, PlayerId)).Returns(PlayerAccessChange.Changed);

        CoopCommandResult result = new PlayerAccessCommands.RemoveCoopCommand(accessControl.Object)
            .ProcessCommand(Args("WHITELIST", PlayerId));

        Assert.True(result.Succeeded);
        Assert.Equal("Removed 76561198000000042 from the whitelist.", result.Output);
        accessControl.Verify(control => control.Remove(PlayerAccessList.Whitelist, PlayerId), Times.Once);
        accessControl.VerifyNoOtherCalls();
    }

    [Fact]
    public void List_ShowsEachIdOrSaysTheListIsEmpty()
    {
        accessControl.SetupSequence(control => control.GetIds(PlayerAccessList.Whitelist))
            .Returns(new[] { "a", "b" })
            .Returns(Array.Empty<string>());
        var command = new PlayerAccessCommands.ListCoopCommand(accessControl.Object);

        CoopCommandResult listed = command.ProcessCommand(Args("whitelist"));
        CoopCommandResult empty = command.ProcessCommand(Args("whitelist"));

        Assert.True(listed.Succeeded);
        Assert.Equal("a" + Environment.NewLine + "b", listed.Output);
        Assert.True(empty.Succeeded);
        Assert.Equal("The whitelist is empty.", empty.Output);
    }

    // A list that can't be read must not show as empty, or an operator would think every ban is gone.
    [Fact]
    public void List_UnreadableFile_ReportsTheCommandAsFailed()
    {
        accessControl.Setup(control => control.GetIds(PlayerAccessList.Blacklist)).Returns((IReadOnlyList<string>?)null);

        CoopCommandResult result = new PlayerAccessCommands.ListCoopCommand(accessControl.Object)
            .ProcessCommand(Args("blacklist"));

        Assert.False(result.Succeeded);
        Assert.Equal("The blacklist file could not be read. The server log says why.", result.Output);
    }

    [Fact]
    public void Remove_UnknownList_FailsWithoutChangingAnything()
    {
        CoopCommandResult result = new PlayerAccessCommands.RemoveCoopCommand(accessControl.Object)
            .ProcessCommand(Args("greylist", PlayerId));

        Assert.False(result.Succeeded);
        Assert.Equal("Unknown list 'greylist'. Use blacklist or whitelist.", result.Output);
    }

    private static ICoopCommandArgs Args(params string[] values) => new CoopCommandArgsFactory().FromValues(values);
}
