using Common.Commands;
using Common.Network;
using Coop.Api.Commands;
using Coop.Core.Server.Connections;
using Coop.Tests.Mocks;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using Moq;
using System;
using System.Collections.Generic;
using Xunit;

namespace Coop.Tests.Server.Connections;

/// <summary>Tests the coop.access and coop.server.kick console commands' parsing and replies.</summary>
public class PlayerAccessCommandsTests
{
    private const string PlayerId = "76561198000000042";
    private const string OtherId = "76561198000000043";
    private const string ThirdId = "76561198000000044";

    private readonly Mock<IPlayerAccessControl> accessControl = new Mock<IPlayerAccessControl>(MockBehavior.Strict);

    [Theory]
    [InlineData(PlayerAccessChange.Changed, true, "Added 76561198000000042 to the blacklist.")]
    [InlineData(PlayerAccessChange.Unchanged, true, "76561198000000042 is already on the blacklist.")]
    [InlineData(PlayerAccessChange.Failed, false, "The blacklist file could not be read or saved. The server log says why.")]
    public void Add_RepliesWithWhatTheChangeDid(PlayerAccessChange change, bool succeeded, string output)
    {
        accessControl.Setup(control => control.Add(PlayerAccessList.Blacklist, PlayerId, null)).Returns(change);

        CoopCommandResult result = new PlayerAccessCommands.AddCoopCommand(accessControl.Object)
            .ProcessCommand(Args("Blacklist", PlayerId));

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

        CoopCommandResult result = new PlayerAccessCommands.AddCoopCommand(accessControl.Object)
            .ProcessCommand(Args("blacklist", badId));

        Assert.False(result.Succeeded);
        Assert.Equal("'" + badId + "' is not a controller id.", result.Output);
    }

    // The console joins a quoted reason, reads \" in it as a quote and \\ as a backslash, and keeps braces and other
    // text as typed.
    [Fact]
    public void Add_QuotedReasonFromTheConsole_ReachesTheBlacklistAsTyped()
    {
        const string reason = "Said \"gg {ez}\" in 村 chat \\o/";
        accessControl.Setup(control => control.Add(PlayerAccessList.Blacklist, PlayerId, reason)).Returns(PlayerAccessChange.Changed);
        Assert.True(new CoopCommandArgsFactory().TryFromConsoleTokens(
            new[] { "blacklist", PlayerId, "\"Said", "\\\"gg", "{ez}\\\"", "in", "村", "chat", "\\\\o/\"" },
            out ICoopCommandArgs args,
            out _));

        CoopCommandResult result = new PlayerAccessCommands.AddCoopCommand(accessControl.Object).ProcessCommand(args);

        Assert.True(result.Succeeded);
        accessControl.Verify(control => control.Add(PlayerAccessList.Blacklist, PlayerId, reason), Times.Once);
    }

    // A quote typed without its backslash ends the quoted reason. Here that leaves a quote open, so the line is
    // refused and the command never runs with part of the reason.
    [Fact]
    public void ConsoleTokens_UnescapedQuoteLeftOpen_IsRefused()
    {
        Assert.False(new CoopCommandArgsFactory().TryFromConsoleTokens(
            new[] { "blacklist", PlayerId, "\"Said", "\"gg\"" },
            out _,
            out string error));
        Assert.Equal("Command arguments contain an unterminated double quote.", error);
    }

    [Fact]
    public void Add_LongestReason_IsSavedAndALongerOneIsRefused()
    {
        string longest = new string('x', 100);
        accessControl.Setup(control => control.Add(PlayerAccessList.Blacklist, PlayerId, longest)).Returns(PlayerAccessChange.Changed);
        var command = new PlayerAccessCommands.AddCoopCommand(accessControl.Object);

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
        CoopCommandResult result = new PlayerAccessCommands.AddCoopCommand(accessControl.Object)
            .ProcessCommand(Args("whitelist", PlayerId, "Friend"));

        Assert.False(result.Succeeded);
        Assert.Equal("A reason can only be given for the blacklist.", result.Output);
        accessControl.VerifyNoOtherCalls();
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
    public void List_ShowsEachIdWithItsReasonOrSaysTheListIsEmpty()
    {
        accessControl.SetupSequence(control => control.GetEntries(PlayerAccessList.Whitelist))
            .Returns(new[] { new PlayerAccessEntry("a", null), new PlayerAccessEntry("b", "Spamming chat") })
            .Returns(Array.Empty<PlayerAccessEntry>());
        var command = new PlayerAccessCommands.ListCoopCommand(accessControl.Object);

        CoopCommandResult listed = command.ProcessCommand(Args("whitelist"));
        CoopCommandResult empty = command.ProcessCommand(Args("whitelist"));

        Assert.True(listed.Succeeded);
        Assert.Equal("a" + Environment.NewLine + "b  Reason: Spamming chat", listed.Output);
        Assert.True(empty.Succeeded);
        Assert.Equal("The whitelist is empty.", empty.Output);
    }

    // A list that can't be read must not show as empty, or an operator would think every ban is gone.
    [Fact]
    public void List_UnreadableFile_ReportsTheCommandAsFailed()
    {
        accessControl.Setup(control => control.GetEntries(PlayerAccessList.Blacklist)).Returns((IReadOnlyList<PlayerAccessEntry>?)null);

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

    // A kick disconnects each player online under the id, matched once trimmed, with the reason after the code, and
    // changes no list.
    [Fact]
    public void Kick_DisconnectsEachPlayerOnlineWithTheIdAndChangesNoList()
    {
        var (playerManager, peerTerminator) = KickSetup(out NetPeer exact, out NetPeer padded);

        CoopCommandResult result = new PlayerAccessCommands.KickCoopCommand(playerManager.Object, peerTerminator.Object)
            .ProcessCommand(Args(PlayerId, "AFK"));

        Assert.True(result.Succeeded);
        Assert.Equal("Kicked 76561198000000042.", result.Output);
        peerTerminator.Verify(terminator => terminator.Disconnect(exact, "PlayerKicked:AFK"), Times.Once);
        peerTerminator.Verify(terminator => terminator.Disconnect(padded, "PlayerKicked:AFK"), Times.Once);
        peerTerminator.VerifyNoOtherCalls();
        accessControl.VerifyNoOtherCalls();
    }

    [Fact]
    public void Kick_NoReason_SendsTheCodeAlone()
    {
        var (playerManager, peerTerminator) = KickSetup(out NetPeer exact, out _);

        new PlayerAccessCommands.KickCoopCommand(playerManager.Object, peerTerminator.Object).ProcessCommand(Args(PlayerId));

        peerTerminator.Verify(terminator => terminator.Disconnect(exact, "PlayerKicked"), Times.Once);
    }

    [Fact]
    public void Kick_NobodyOnlineOrTooLongAReason_DisconnectsNobody()
    {
        var (playerManager, peerTerminator) = KickSetup(out _, out _);
        var command = new PlayerAccessCommands.KickCoopCommand(playerManager.Object, peerTerminator.Object);

        CoopCommandResult offline = command.ProcessCommand(Args(OtherId));
        CoopCommandResult tooLong = command.ProcessCommand(Args(PlayerId, new string('x', 101)));

        Assert.False(offline.Succeeded);
        Assert.Equal("No player with controller id 76561198000000043 is connected.", offline.Output);
        Assert.False(tooLong.Succeeded);
        Assert.Equal("A reason can be at most 100 characters.", tooLong.Output);
        peerTerminator.VerifyNoOtherCalls();
    }

    // Two players online under the id, one registered with a trailing no-break space, and one under another id.
    private static (Mock<IPlayerManager>, Mock<IPeerTerminator>) KickSetup(out NetPeer exact, out NetPeer padded)
    {
        var playerManager = new Mock<IPlayerManager>();
        var players = new List<Player>();
        playerManager.Setup(manager => manager.Players).Returns(players);
        exact = AddOnline(playerManager, players, PlayerId, "127.0.0.1");
        padded = AddOnline(playerManager, players, PlayerId + "\u00a0", "127.0.0.2");
        AddOnline(playerManager, players, ThirdId, "127.0.0.3");
        return (playerManager, new Mock<IPeerTerminator>());
    }

    private static NetPeer AddOnline(Mock<IPlayerManager> playerManager, List<Player> players, string controllerId, string address)
    {
        NetPeer peer = new TestNetwork().CreatePeer(address);
        players.Add(new Player(controllerId, "hero " + controllerId, "party " + controllerId, "clan", "character"));
        playerManager.Setup(manager => manager.TryGetCurrentConnectedPeer(controllerId, out peer)).Returns(true);
        return peer;
    }

    private static ICoopCommandArgs Args(params string[] values) => new CoopCommandArgsFactory().FromValues(values);
}
