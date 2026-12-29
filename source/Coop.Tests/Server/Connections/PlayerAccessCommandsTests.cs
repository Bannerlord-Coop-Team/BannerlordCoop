using Common;
using Common.Commands;
using Coop.Api.Commands;
using Coop.Core.Server.Connections;
using Moq;
using Serilog;
using System;
using System.Collections.Generic;
using Xunit;

namespace Coop.Tests.Server.Connections;

/// <summary>Tests the coop.access and coop.server.kick console commands' parsing and replies.</summary>
[Collection(ModInformationRoleCollection.Name)]
public class PlayerAccessCommandsTests
{
    private const string PlayerId = "76561198000000042";

    private static readonly PlayerAccessCommandRules Rules = new PlayerAccessCommandRules();

    private readonly Mock<IPlayerAccessControl> accessControl = new Mock<IPlayerAccessControl>(MockBehavior.Strict);

    [Theory]
    [InlineData(PlayerAccessChange.Changed, true, "Added 76561198000000042 to the blacklist.")]
    [InlineData(PlayerAccessChange.Unchanged, true, "76561198000000042 is already on the blacklist.")]
    [InlineData(PlayerAccessChange.Failed, false, "The blacklist file could not be read or saved. The server log says why.")]
    public void Add_RepliesWithWhatTheChangeDid(PlayerAccessChange change, bool succeeded, string output)
    {
        accessControl.Setup(control => control.Add(PlayerAccessList.Blacklist, PlayerId, null)).Returns(change);

        CoopCommandResult result = RunFromConsole("coop.access.add", "Blacklist", PlayerId);

        Assert.Equal(succeeded, result.Succeeded);
        Assert.Equal(output, result.Output);
        accessControl.Verify(control => control.Add(PlayerAccessList.Blacklist, PlayerId, null), Times.Once);
        accessControl.VerifyNoOtherCalls();
    }

    // An id with a control character inside gets past the console's argument check, but it is no controller id.
    [Fact]
    public void Add_InvalidId_RepliesThatItIsNotAControllerId()
    {
        const string badId = "765611980\u000100000042";
        accessControl.Setup(control => control.Add(PlayerAccessList.Blacklist, badId, null)).Returns(PlayerAccessChange.InvalidId);

        CoopCommandResult result = new PlayerAccessCommands.AddCoopCommand(accessControl.Object, Rules)
            .ProcessCommand(Args("blacklist", badId));

        Assert.False(result.Succeeded);
        Assert.Equal("'" + badId + "' is not a controller id.", result.Output);
    }

    // Through the console and the server's registry, a quoted reason is one argument: \" in it is a quote, \\ a
    // backslash, and braces and other text stay as typed.
    [Fact]
    public void Add_QuotedReasonFromTheConsole_ReachesTheBlacklistAsTyped()
    {
        const string reason = "Said \"gg {ez}\" in 村 chat \\o/";
        accessControl.Setup(control => control.Add(PlayerAccessList.Blacklist, PlayerId, reason)).Returns(PlayerAccessChange.Changed);

        CoopCommandResult result = RunFromConsole(
            "coop.access.add", "blacklist", PlayerId, "\"Said", "\\\"gg", "{ez}\\\"", "in", "村", "chat", "\\\\o/\"");

        Assert.True(result.Succeeded);
        accessControl.Verify(control => control.Add(PlayerAccessList.Blacklist, PlayerId, reason), Times.Once);
        accessControl.VerifyNoOtherCalls();
    }

    // Adding an id that is already banned keeps its old reason, so the reply says the new one was not saved.
    [Fact]
    public void Add_AlreadyBannedWithAReason_SaysTheReasonIsUnchanged()
    {
        accessControl.Setup(control => control.Add(PlayerAccessList.Blacklist, PlayerId, "Spam")).Returns(PlayerAccessChange.Unchanged);

        CoopCommandResult result = RunFromConsole("coop.access.add", "blacklist", PlayerId, "Spam");

        Assert.True(result.Succeeded);
        Assert.Equal(
            "76561198000000042 is already on the blacklist, so its reason is unchanged. To change it, edit its reason in the blacklist file.",
            result.Output);
    }

    // A kick takes the same quoted reason or none. An unquoted reason of more than one word is more arguments than the
    // command takes, so the registry answers with the usage and nobody is kicked.
    [Fact]
    public void Kick_FromTheConsole_TakesAQuotedReasonOrNone()
    {
        accessControl.Setup(control => control.Kick(PlayerId, "Away too long")).Returns(1);
        accessControl.Setup(control => control.Kick(PlayerId, null)).Returns(1);

        Assert.True(RunFromConsole("coop.server.kick", PlayerId, "\"Away", "too", "long\"").Succeeded);
        Assert.True(RunFromConsole("coop.server.kick", PlayerId).Succeeded);
        CoopCommandResult unquoted = RunFromConsole("coop.server.kick", PlayerId, "Away", "too");

        Assert.Equal("invalid_arguments", unquoted.ErrorCode);
        accessControl.Verify(control => control.Kick(PlayerId, "Away too long"), Times.Once);
        accessControl.Verify(control => control.Kick(PlayerId, null), Times.Once);
        accessControl.VerifyNoOtherCalls();
    }

    [Fact]
    public void Add_LongestReason_IsPassedOnAndALongerOneIsRefused()
    {
        string longest = new string('x', 100);
        accessControl.Setup(control => control.Add(PlayerAccessList.Blacklist, PlayerId, longest)).Returns(PlayerAccessChange.Changed);
        var command = new PlayerAccessCommands.AddCoopCommand(accessControl.Object, Rules);

        Assert.True(command.ProcessCommand(Args("blacklist", PlayerId, longest)).Succeeded);
        CoopCommandResult tooLong = command.ProcessCommand(Args("blacklist", PlayerId, longest + "x"));

        Assert.False(tooLong.Succeeded);
        Assert.Equal("A reason can be at most 100 characters.", tooLong.Output);
        accessControl.Verify(control => control.Add(PlayerAccessList.Blacklist, PlayerId, longest), Times.Once);
        accessControl.VerifyNoOtherCalls();
    }

    // Nobody refused by the whitelist is ever shown a reason, so one is refused rather than kept unseen.
    [Fact]
    public void Add_ReasonOnTheWhitelist_IsRefused()
    {
        CoopCommandResult result = new PlayerAccessCommands.AddCoopCommand(accessControl.Object, Rules)
            .ProcessCommand(Args("whitelist", PlayerId, "Friend"));

        Assert.False(result.Succeeded);
        Assert.Equal("A reason can only be given for the blacklist.", result.Output);
        accessControl.VerifyNoOtherCalls();
    }

    [Fact]
    public void Remove_FromTheWhitelist_NamesTheWhitelist()
    {
        accessControl.Setup(control => control.Remove(PlayerAccessList.Whitelist, PlayerId)).Returns(PlayerAccessChange.Changed);

        CoopCommandResult result = new PlayerAccessCommands.RemoveCoopCommand(accessControl.Object, Rules)
            .ProcessCommand(Args("WHITELIST", PlayerId));

        Assert.True(result.Succeeded);
        Assert.Equal("Removed 76561198000000042 from the whitelist.", result.Output);
        accessControl.Verify(control => control.Remove(PlayerAccessList.Whitelist, PlayerId), Times.Once);
        accessControl.VerifyNoOtherCalls();
    }

    // A Windows line break in a reason is shown as the text \r\n, so the "c" after it can't pass for another listed id.
    [Fact]
    public void List_ShowsEachIdWithItsReasonOrSaysTheListIsEmpty()
    {
        accessControl.SetupSequence(control => control.GetEntries(PlayerAccessList.Whitelist))
            .Returns(new[] { new PlayerAccessEntry("a", null), new PlayerAccessEntry("b", "Spamming chat\r\nc") })
            .Returns(Array.Empty<PlayerAccessEntry>());
        var command = new PlayerAccessCommands.ListCoopCommand(accessControl.Object, Rules);

        CoopCommandResult listed = command.ProcessCommand(Args("whitelist"));
        CoopCommandResult empty = command.ProcessCommand(Args("whitelist"));

        Assert.True(listed.Succeeded);
        Assert.Equal("a" + Environment.NewLine + "b  Reason: Spamming chat\\r\\nc", listed.Output);
        Assert.True(empty.Succeeded);
        Assert.Equal("The whitelist is empty.", empty.Output);
    }

    // A list that can't be read must not show as empty, or an operator would think every ban is gone.
    [Fact]
    public void List_UnreadableFile_ReportsTheCommandAsFailed()
    {
        accessControl.Setup(control => control.GetEntries(PlayerAccessList.Blacklist)).Returns((IReadOnlyList<PlayerAccessEntry>?)null);

        CoopCommandResult result = new PlayerAccessCommands.ListCoopCommand(accessControl.Object, Rules)
            .ProcessCommand(Args("blacklist"));

        Assert.False(result.Succeeded);
        Assert.Equal("The blacklist file could not be read. The server log says why.", result.Output);
    }

    [Fact]
    public void Remove_UnknownList_FailsWithoutChangingAnything()
    {
        CoopCommandResult result = new PlayerAccessCommands.RemoveCoopCommand(accessControl.Object, Rules)
            .ProcessCommand(Args("greylist", PlayerId));

        Assert.False(result.Succeeded);
        Assert.Equal("Unknown list 'greylist'. Use blacklist or whitelist.", result.Output);
    }

    [Theory]
    [InlineData(1, true, "Kicked 76561198000000042.")]
    [InlineData(0, false, "No player with controller id 76561198000000042 is connected.")]
    public void Kick_RepliesWithWhetherAnyoneWasOnline(int kicked, bool succeeded, string output)
    {
        accessControl.Setup(control => control.Kick(PlayerId, "AFK")).Returns(kicked);

        CoopCommandResult result = new PlayerAccessCommands.KickCoopCommand(accessControl.Object, Rules)
            .ProcessCommand(Args(PlayerId, "AFK"));

        Assert.Equal(succeeded, result.Succeeded);
        Assert.Equal(output, result.Output);
        accessControl.Verify(control => control.Kick(PlayerId, "AFK"), Times.Once);
        accessControl.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("765611980\u000100000042", 1, "'765611980\u000100000042' is not a controller id.")]
    [InlineData(PlayerId, 101, "A reason can be at most 100 characters.")]
    public void Kick_InvalidIdOrTooLongAReason_KicksNobody(string controllerId, int reasonLength, string output)
    {
        CoopCommandResult result = new PlayerAccessCommands.KickCoopCommand(accessControl.Object, Rules)
            .ProcessCommand(Args(controllerId, new string('x', reasonLength)));

        Assert.False(result.Succeeded);
        Assert.Equal(output, result.Output);
        accessControl.VerifyNoOtherCalls();
    }

    private static ICoopCommandArgs Args(params string[] values) => new CoopCommandArgsFactory().FromValues(values);

    // Reads the console tokens as the console does and runs the command through the server's registry.
    private CoopCommandResult RunFromConsole(string fullName, params string[] tokens)
    {
        var registry = new CoopCommandRegistry(
            new ICoopCommand[]
            {
                new PlayerAccessCommands.AddCoopCommand(accessControl.Object, Rules),
                new PlayerAccessCommands.KickCoopCommand(accessControl.Object, Rules),
            },
            new LoggerConfiguration().CreateLogger());
        Assert.True(new CoopCommandArgsFactory().TryFromConsoleTokens(tokens, out ICoopCommandArgs args, out _));

        bool wasServer = ModInformation.IsServer;
        try
        {
            ModInformation.IsServer = true;
            return registry.ProcessCommand(fullName, args);
        }
        finally
        {
            ModInformation.IsServer = wasServer;
        }
    }
}
