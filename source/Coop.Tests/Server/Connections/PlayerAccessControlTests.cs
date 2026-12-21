using Common.Logging;
using Common.Network;
using Coop.Core.Common.Network;
using Coop.Core.Server.Connections;
using Coop.Tests.Mocks;
using GameInterface.Configuration;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using Moq;
using Serilog.Events;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Coop.Tests.Server.Connections;

/// <summary>Tests the player blacklist and whitelist files and who they let join.</summary>
public sealed class PlayerAccessControlTests : IDisposable
{
    private const string PlayerId = "76561198000000042";
    private const string OtherId = "76561198000000043";
    private const string ThirdId = "76561198000000044";
    private const string FourthId = "76561198000000045";
    private const string FifthId = "76561198000000046";
    private const string SixthId = "76561198000000047";

    private readonly string directory = Path.Combine(
        Path.GetTempPath(),
        "BannerlordCoop-PlayerAccessControlTests-" + Guid.NewGuid().ToString("N"));

    private readonly Mock<IPlayerManager> playerManager = new Mock<IPlayerManager>();
    private readonly List<Player> registeredPlayers = new List<Player>();
    private readonly Mock<IPeerTerminator> peerTerminator = new Mock<IPeerTerminator>();

    public PlayerAccessControlTests()
    {
        Directory.CreateDirectory(directory);
        playerManager.Setup(manager => manager.Players).Returns(() => registeredPlayers.ToArray());
    }

    private string BlacklistFile => Path.Combine(directory, PlayerAccessControl.BlacklistFileName);
    private string WhitelistFile => Path.Combine(directory, PlayerAccessControl.WhitelistFileName);
    private string LegacyBanFile => Path.Combine(directory, "steam-bans.json");

    [Theory]
    [InlineData(false, OtherId, OtherId, PlayerAccessDenial.None)]
    [InlineData(false, PlayerId, OtherId, PlayerAccessDenial.Blacklisted)]
    [InlineData(true, OtherId, OtherId, PlayerAccessDenial.NotWhitelisted)]
    [InlineData(true, OtherId, PlayerId, PlayerAccessDenial.None)]
    [InlineData(true, PlayerId, PlayerId, PlayerAccessDenial.Blacklisted)]
    public void CheckAccess_BlacklistWinsAndWhitelistAppliesOnlyWhenOn(
        bool whitelistEnabled, string blacklisted, string whitelisted, PlayerAccessDenial expected)
    {
        WriteList(BlacklistFile, blacklisted);
        WriteList(WhitelistFile, whitelisted);

        Assert.Equal(expected, Create(whitelistEnabled).CheckAccess(PlayerId));
    }

    [Fact]
    public void CheckAccess_ReloadsAnEditedFileAndClearsADeletedOne()
    {
        WriteList(BlacklistFile, PlayerId);
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));

        WriteList(BlacklistFile, OtherId);
        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(OtherId));

        File.Delete(BlacklistFile);
        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(OtherId));
    }

    // Each wrong shape fails the read: the last good list still applies, a change is refused and the file is left as
    // it was, since a save would overwrite what wasn't read.
    [Theory]
    [InlineData("{")]
    [InlineData("[\"76561198000000043\"]")]
    // A misspelled controllerIDs fails even beside a valid controllerIds: only the exact spelling is read.
    [InlineData("{\"controllerIds\":[\"76561198000000042\"],\"controllerIDs\":[\"76561198000000043\"],\"entries\":[]}")]
    // Any root key the reader doesn't know, and a repeated key.
    [InlineData("{\"controllerIds\":[\"76561198000000042\"],\"note\":\"\"}")]
    [InlineData("{\"controllerIds\":[\"76561198000000042\"],\"controllerIds\":[\"76561198000000043\"]}")]
    // A steamIds beside controllerIds, or a name on an id that isn't listed, lists nobody but must still be valid.
    [InlineData("{\"controllerIds\":[],\"steamIds\":\"76561198000000042\"}")]
    [InlineData("{\"controllerIds\":[],\"steamIds\":[\"76561198000000042\",7]}")]
    [InlineData("{\"controllerIds\":[],\"entries\":[{\"controllerId\":\"76561198000000042\",\"heroName\":7}]}")]
    // A key of an entry that can't be decoded may be one the reader needs.
    [InlineData("{\"controllerIds\":[],\"entries\":[{\"heroNam\\ud800\":\"old\",\"controllerId\":\"76561198000000042\"}]}")]
    // A key repeated inside an entry, where the reader would keep only the last one.
    [InlineData("{\"controllerIds\":[\"76561198000000043\"],\"entries\":[{\"controllerId\":\"76561198000000043\",\"heroName\":\"Aldric\",\"heroName\":\"Brand\"}]}")]
    [InlineData("{\"controllerIds\":[76561198000000043]}")]
    [InlineData("{\"controllerIds\":\"76561198000000043\"}")]
    [InlineData("{\"controllerIds\":[\"76561198000000043\"],\"entries\":[{\"heroName\":\"Aldric\"}]}")]
    [InlineData("{\"controllerIds\":[\"76561198000000043\"],\"entries\":[\"76561198000000043\"]}")]
    // An empty entries alone is no list under the current name, so it can't lift every ban.
    [InlineData("{\"entries\":[]}")]
    // An entries that isn't an array.
    [InlineData("{\"controllerIds\":[],\"entries\":{}}")]
    // A key with a lone surrogate can't be decoded, so it isn't a key the reader knows and the read fails.
    [InlineData("{\"controllerIds\":[],\"entrie\\ud800\":[]}")]
    // A lone UTF-16 surrogate escape, as a cut emoji leaves, which the JSON reader accepts but can't turn into text.
    [InlineData("{\"controllerIds\":[\"\\ud800\"]}")]
    // A blank id, or one with a control character left once trimmed, would lift that ban on reload and lose it on the
    // next save.
    [InlineData("{\"controllerIds\":[\"   \"]}")]
    [InlineData("{\"controllerIds\":[\"76561198000000043\\u0001\"]}")]
    [InlineData("{\"controllerIds\":[\"76561198000000043\"],\"entries\":[{\"controllerId\":\" \",\"heroName\":\"Aldric\"}]}")]
    [InlineData("{\"controllerIds\":[\"76561198000000043\"],\"entries\":[{\"controllerId\":\"76561198000000043\",\"heroName\":\"\\ud800\"}]}")]
    // A reason is held to the same rule as a name.
    [InlineData("{\"controllerIds\":[\"76561198000000043\"],\"entries\":[{\"controllerId\":\"76561198000000043\",\"reason\":7}]}")]
    [InlineData("{\"controllerIds\":[\"76561198000000043\"],\"entries\":[{\"controllerId\":\"76561198000000043\",\"reason\":\"\\ud800\"}]}")]
    public void BrokenEdit_KeepsTheLastValidListAndIsNotOverwritten(string brokenText)
    {
        WriteList(BlacklistFile, PlayerId);
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));

        WriteText(BlacklistFile, brokenText);

        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessChange.Failed, accessControl.Add(PlayerAccessList.Blacklist, OtherId));
        Assert.Equal(brokenText, File.ReadAllText(BlacklistFile));
    }

    // In steam-bans.json a list pasted in twice is read in every copy, so neither copy's bans are lost, a copy that
    // isn't an array is skipped, and the next save writes one list.
    [Theory]
    [InlineData("{\"steamIds\":[\"" + PlayerId + "\"],\"steamIds\":[\"" + OtherId + "\"]}")]
    [InlineData("{\"entries\":[{\"steamId\":\"" + PlayerId + "\"}],\"entries\":[{\"steamId\":\"" + OtherId + "\"}]}")]
    [InlineData("{\"steamIds\":7,\"steamIds\":[\"" + PlayerId + "\"],\"entries\":[{\"steamId\":\"" + OtherId + "\"}]}")]
    [InlineData("{\"steamIds\":[\"" + PlayerId + "\"],\"entries\":7,\"entries\":[{\"steamId\":\"" + OtherId + "\"}]}")]
    public void LegacySteamBans_RepeatedList_ReadsEveryCopy(string text)
    {
        WriteText(LegacyBanFile, text);
        var accessControl = Create();
        Assert.Equal(new[] { PlayerId, OtherId }, Ids(accessControl.GetEntries(PlayerAccessList.Blacklist)));

        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, ThirdId));

        using (JsonDocument saved = JsonDocument.Parse(File.ReadAllText(BlacklistFile)))
            Assert.Single(saved.RootElement.EnumerateObject(), property => property.NameEquals("controllerIds"));
        Assert.Equal(new[] { PlayerId, OtherId, ThirdId }, Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
    }

    // A blacklist that can't be read the first time could hold anyone, so nobody joins until it is fixed, and the
    // joiner is told the list can't be read rather than that they are banned.
    [Fact]
    public void UnreadableBlacklistAtStart_LetsNobodyInUntilFixed()
    {
        WriteText(BlacklistFile, "{");
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.ListUnreadable, accessControl.CheckAccess(OtherId));
        NetPeer peer = new TestNetwork().CreatePeer();
        Assert.True(accessControl.DisconnectIfDenied(peer, OtherId));
        peerTerminator.Verify(terminator => terminator.Disconnect(peer, "AccessListUnreadable"), Times.Once);

        WriteList(BlacklistFile, PlayerId);

        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(OtherId));
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
    }

    // A whitelist that can't be read the first time would refuse every listed player as not on it, so they are told
    // the list can't be read, and the list decides again once it is fixed.
    [Fact]
    public void UnreadableWhitelistAtStart_LetsNobodyInUntilFixed()
    {
        WriteText(WhitelistFile, "{");
        var accessControl = Create(whitelistEnabled: true);
        Assert.Equal(PlayerAccessDenial.ListUnreadable, accessControl.CheckAccess(PlayerId));
        NetPeer peer = new TestNetwork().CreatePeer();
        Assert.True(accessControl.DisconnectIfDenied(peer, PlayerId));
        peerTerminator.Verify(terminator => terminator.Disconnect(peer, "AccessListUnreadable"), Times.Once);

        WriteList(WhitelistFile, PlayerId);

        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessDenial.NotWhitelisted, accessControl.CheckAccess(OtherId));
    }

    // With no steam-bans.json either, a missing blacklist is a good read of an empty list, so a broken file written after that is a broken edit of it:
    // it bans nobody, the error names the file so the operator learns it is broken, and the file isn't saved over.
    [Fact]
    public void BrokenFileAfterAMissingOne_LogsItAndKeepsTheEmptyList()
    {
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(PlayerId));
        var errors = new ConcurrentQueue<string>();
        Action<string> callback = message =>
        {
            if (message.Contains(BlacklistFile)) errors.Enqueue(message);
        };

        OutputSinkManager.AddLogCallback(callback, LogEventLevel.Error);
        try
        {
            WriteText(BlacklistFile, "{");
            Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(PlayerId));
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(callback);
        }

        Assert.Contains("could not be read", Assert.Single(errors));
        Assert.Equal(PlayerAccessChange.Failed, accessControl.Add(PlayerAccessList.Blacklist, OtherId));
        Assert.Equal("{", File.ReadAllText(BlacklistFile));
    }

    // A byte that isn't valid UTF-8, such as a no-break space pasted in another encoding, would turn into U+FFFD and
    // change the id, lifting its ban, so the read fails and the last list stays.
    [Fact]
    public void InvalidUtf8Byte_KeepsTheLastValidListAndIsNotOverwritten()
    {
        WriteList(BlacklistFile, PlayerId);
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));

        byte[] broken = Encoding.UTF8.GetBytes("{\"controllerIds\":[\"" + PlayerId + "\u00a0\"]}")
            .Where(value => value != 0xC2).ToArray();
        File.WriteAllBytes(BlacklistFile, broken);
        File.SetLastWriteTimeUtc(BlacklistFile, File.GetLastWriteTimeUtc(BlacklistFile).AddSeconds(5));

        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessChange.Failed, accessControl.Add(PlayerAccessList.Blacklist, OtherId));
        Assert.Equal(broken, File.ReadAllBytes(BlacklistFile));
    }

    // Notepad's "UTF-8 with BOM" and UTF-16 choices save a byte order mark, and PowerShell can save UTF-32 with one.
    // File.ReadAllText read them all, so they still load.
    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    [InlineData("utf-32le")]
    [InlineData("utf-32be")]
    public void FileWithAByteOrderMark_StillLoads(string encodingName)
    {
        Encoding encoding = WithAByteOrderMark(encodingName);
        File.WriteAllText(BlacklistFile, "{\"controllerIds\":[\"" + PlayerId + "\",\"" + OtherId + "\"]}", encoding);
        Assert.Equal(encoding.GetPreamble(), File.ReadAllBytes(BlacklistFile).Take(encoding.GetPreamble().Length));

        Assert.Equal(new[] { PlayerId, OtherId }, Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
    }

    private static Encoding WithAByteOrderMark(string encodingName) => encodingName switch
    {
        "utf-8" => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
        "utf-16le" => Encoding.Unicode,
        "utf-16be" => Encoding.BigEndianUnicode,
        "utf-32le" => new UTF32Encoding(bigEndian: false, byteOrderMark: true),
        "utf-32be" => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
        _ => throw new ArgumentOutOfRangeException(nameof(encodingName), encodingName, null),
    };

    // A UTF-16 or UTF-32 file with a lone U+D800, a surrogate that isn't valid text on its own, can't be read, so it
    // keeps the last list. The surrogate sits inside the id, so a decoder swapping it for U+FFFD would lift the ban.
    [Theory]
    [InlineData("utf-16le", new byte[] { 0x00, 0xD8 })]
    [InlineData("utf-16be", new byte[] { 0xD8, 0x00 })]
    [InlineData("utf-32le", new byte[] { 0x00, 0xD8, 0x00, 0x00 })]
    [InlineData("utf-32be", new byte[] { 0x00, 0x00, 0xD8, 0x00 })]
    public void DamagedUtf16OrUtf32_KeepsTheLastValidListAndIsNotOverwritten(string encodingName, byte[] loneSurrogate)
    {
        WriteList(BlacklistFile, PlayerId);
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));

        Encoding encoding = WithAByteOrderMark(encodingName);
        byte[] broken = encoding.GetPreamble()
            .Concat(encoding.GetBytes("{\"controllerIds\":[\"" + PlayerId))
            .Concat(loneSurrogate)
            .Concat(encoding.GetBytes("\"]}"))
            .ToArray();
        File.WriteAllBytes(BlacklistFile, broken);
        File.SetLastWriteTimeUtc(BlacklistFile, File.GetLastWriteTimeUtc(BlacklistFile).AddSeconds(5));

        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessChange.Failed, accessControl.Add(PlayerAccessList.Blacklist, OtherId));
        Assert.Equal(broken, File.ReadAllBytes(BlacklistFile));
    }

    // A file that keeps failing to load the same way logs its load error once, and again once a read worked or the
    // cause changed.
    [Fact]
    public void FailedRead_LogsOneErrorPerCause()
    {
        var list = new ControllerIdListFile(() => BlacklistFile, null);
        var errors = new ConcurrentQueue<string>();
        Action<string> callback = message =>
        {
            if (message.Contains(directory)) errors.Enqueue(message);
        };
        int ErrorsDuring(Action action)
        {
            int before = errors.Count;
            action();
            return errors.Count - before;
        }

        OutputSinkManager.AddLogCallback(callback, LogEventLevel.Error);
        try
        {
            // Both failures are a JsonException, so only the message tells the two causes apart.
            WriteText(BlacklistFile, "{\"note\":\"\",\"controllerIds\":[7]}");
            Assert.Equal(1, ErrorsDuring(() => Assert.Null(Ids(list.GetEntries()))));
            Assert.Equal(0, ErrorsDuring(() => Assert.Null(Ids(list.GetEntries()))));

            WriteText(BlacklistFile, "{\"controllerIds\":[7]}");
            Assert.Equal(1, ErrorsDuring(() => Assert.Null(Ids(list.GetEntries()))));

            WriteList(BlacklistFile, PlayerId);
            Assert.Equal(0, ErrorsDuring(() => Assert.Equal(new[] { PlayerId }, Ids(list.GetEntries()))));

            // The same cause as the last failure, so only the reset on a good read makes it an error again.
            WriteText(BlacklistFile, "{\"controllerIds\":[7]}");
            Assert.Equal(1, ErrorsDuring(() => Assert.Null(Ids(list.GetEntries()))));
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(callback);
        }
    }

    // The cached list may be stale after a failed read, so neither change may answer "no change" from it.
    [Fact]
    public void BrokenEdit_RefusesAddAndRemoveThatTheCachedListCallsNoChange()
    {
        WriteList(BlacklistFile, PlayerId);
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));

        WriteText(BlacklistFile, "{");

        Assert.Equal(PlayerAccessChange.Failed, accessControl.Add(PlayerAccessList.Blacklist, PlayerId));
        Assert.Equal(PlayerAccessChange.Failed, accessControl.Remove(PlayerAccessList.Blacklist, OtherId));
        Assert.Null(Ids(accessControl.GetEntries(PlayerAccessList.Blacklist)));
        Assert.Equal("{", File.ReadAllText(BlacklistFile));
    }

    // After a failed read, a file that comes back with the loaded write time is read for what it holds and saved again.
    [Fact]
    public void RestoredFileWithTheLoadedWriteTime_IsReadAgainAfterAFailedRead()
    {
        WriteList(BlacklistFile, PlayerId);
        DateTime loadedWriteTimeUtc = File.GetLastWriteTimeUtc(BlacklistFile);
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));

        WriteText(BlacklistFile, "{");
        Assert.Null(Ids(accessControl.GetEntries(PlayerAccessList.Blacklist)));
        File.WriteAllText(BlacklistFile, "{\"controllerIds\":[\"" + OtherId + "\"]}");
        File.SetLastWriteTimeUtc(BlacklistFile, loadedWriteTimeUtc);

        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(OtherId));
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, ThirdId));
        Assert.Equal(new[] { OtherId, ThirdId }, Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
    }

    // A change reads the file first, so an edit that kept the loaded write time is never saved over unread.
    [Fact]
    public void ValidEditThatKeptTheLoadedWriteTime_IsKeptWhenAddSaves()
    {
        PlayerAccessControl accessControl = LoadThenEditKeepingTheWriteTime(
            "{\"controllerIds\":[\"" + PlayerId + "\",\"" + OtherId + "\"]}");

        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, ThirdId));
        Assert.Equal(new[] { PlayerId, OtherId, ThirdId }, Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
    }

    // A remove that read only the cached list would answer "no change" and leave the ban the edit added.
    [Fact]
    public void ValidEditThatKeptTheLoadedWriteTime_IsReadBeforeRemove()
    {
        PlayerAccessControl accessControl = LoadThenEditKeepingTheWriteTime(
            "{\"controllerIds\":[\"" + PlayerId + "\",\"" + OtherId + "\"]}");

        Assert.Equal(PlayerAccessChange.Changed, accessControl.Remove(PlayerAccessList.Blacklist, OtherId));
        Assert.Equal(new[] { PlayerId }, Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
    }

    [Fact]
    public void BrokenEditThatKeptTheLoadedWriteTime_RefusesAddAndStaysAsItIs()
    {
        PlayerAccessControl accessControl = LoadThenEditKeepingTheWriteTime("{");

        Assert.Equal(PlayerAccessChange.Failed, accessControl.Add(PlayerAccessList.Blacklist, ThirdId));
        Assert.Equal("{", File.ReadAllText(BlacklistFile));
    }

    private PlayerAccessControl LoadThenEditKeepingTheWriteTime(string edited)
    {
        WriteList(BlacklistFile, PlayerId);
        DateTime loadedWriteTimeUtc = File.GetLastWriteTimeUtc(BlacklistFile);
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));

        File.WriteAllText(BlacklistFile, edited);
        File.SetLastWriteTimeUtc(BlacklistFile, loadedWriteTimeUtc);
        return accessControl;
    }

    // A save that can't be written changes nothing: the list, steam-bans.json and who is online stay as they were.
    [Fact]
    public void SaveThatCantBeWritten_KeepsTheListAndTheLegacyFile()
    {
        WriteText(LegacyBanFile, "{\"steamIds\":[\"" + PlayerId + "\"]}");
        string legacyText = File.ReadAllText(LegacyBanFile);
        NetPeer peer = SetUpOnlinePeer(OtherId);
        bool armed = false;
        // Armed only for the add: its read asks for this path once the blacklist file was found missing, so it reads
        // steam-bans.json, and the folder put there makes the save itself fail.
        var accessControl = Create(resolveLegacyPath: () =>
        {
            if (armed)
            {
                armed = false;
                Directory.CreateDirectory(BlacklistFile);
            }

            return LegacyBanFile;
        });
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.False(Directory.Exists(BlacklistFile));
        armed = true;

        Assert.Equal(PlayerAccessChange.Failed, accessControl.Add(PlayerAccessList.Blacklist, OtherId));

        Assert.False(armed);
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(OtherId));
        Assert.Equal(legacyText, File.ReadAllText(LegacyBanFile));
        Assert.True(Directory.Exists(BlacklistFile));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        peerTerminator.Verify(terminator => terminator.Disconnect(peer, It.IsAny<string>()), Times.Never);
    }

    // The server's own constructor keeps the lists in the folder mod-config.json is read from. The whitelist has no
    // older file, so this test never reads a steam-bans.json on the machine that runs it.
    [Fact]
    public void ModConfigDataDirectory_HoldsTheLists()
    {
        var modConfig = new Mock<IModConfig>();
        modConfig.Setup(config => config.Data).Returns(new ModConfigData());
        modConfig.Setup(config => config.DataDirectory).Returns(directory);
        var accessControl = new PlayerAccessControl(
            modConfig.Object, playerManager.Object, peerTerminator.Object, new DisconnectReasonFormat());

        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Whitelist, PlayerId));
        Assert.True(File.Exists(WhitelistFile));
    }

    [Fact]
    public void FolderAtTheListPath_KeepsTheLastListAndRefusesSaves()
    {
        WriteList(BlacklistFile, PlayerId);
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));

        File.Delete(BlacklistFile);
        Directory.CreateDirectory(BlacklistFile);

        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessChange.Failed, accessControl.Add(PlayerAccessList.Blacklist, OtherId));
        Assert.True(Directory.Exists(BlacklistFile));
    }

    // The whitelist is on and leaves the player out, so only the blacklist decides the reason.
    [Fact]
    public void DisconnectIfDenied_BannedPlayer_DisconnectsAsBlacklisted()
    {
        WriteList(BlacklistFile, PlayerId);

        AssertDisconnectedOffTheWhitelist("PlayerBlacklisted");
    }

    [Fact]
    public void DisconnectIfDenied_NoBlacklistFile_DisconnectsAsNotWhitelisted()
    {
        AssertDisconnectedOffTheWhitelist("NotWhitelisted");
    }

    [Fact]
    public void DisconnectIfDenied_BannedWithAReason_SendsTheReasonAfterTheCode()
    {
        WriteText(BlacklistFile,
            "{\"controllerIds\":[\"" + PlayerId + "\"],\"entries\":[{\"controllerId\":\"" + PlayerId + "\",\"reason\":\"Spamming chat\"}]}");

        AssertDisconnectedOffTheWhitelist("PlayerBlacklisted:Spamming chat");
    }

    // A reason with quotes, a line break, braces and text outside ASCII is saved as JSON text, so it reads back as
    // written and old id-only rows keep no reason. A reason given for an id already listed changes nothing.
    [Fact]
    public void AddWithAReason_SavesItBesideTheIdAndReadsItBack()
    {
        const string reason = "Said \"gg ez\"\nthen {griefed} the 村 é twice";
        WriteList(BlacklistFile, OtherId);
        var accessControl = Create();

        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, PlayerId, "  " + reason + " "));
        Assert.Equal(
            new[] { new PlayerAccessEntry(PlayerId, reason), new PlayerAccessEntry(OtherId, null) },
            accessControl.GetEntries(PlayerAccessList.Blacklist));
        Assert.Equal(PlayerAccessChange.Unchanged, accessControl.Add(PlayerAccessList.Blacklist, PlayerId, "Other reason"));
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, ThirdId, "   "));

        Assert.Equal(
            new[] { new PlayerAccessEntry(PlayerId, reason), new PlayerAccessEntry(OtherId, null), new PlayerAccessEntry(ThirdId, null) },
            Create().GetEntries(PlayerAccessList.Blacklist));
        NetPeer peer = new TestNetwork().CreatePeer();
        Assert.True(Create().DisconnectIfDenied(peer, PlayerId));
        peerTerminator.Verify(terminator => terminator.Disconnect(peer, "PlayerBlacklisted:" + reason), Times.Once);
    }

    // A kick disconnects each player online under the id, matched once trimmed, with the reason after the code, and
    // changes no list.
    [Fact]
    public void Kick_DisconnectsEachOnlinePlayerWithTheIdAndChangesNoList()
    {
        NetPeer exact = SetUpOnlinePeer(PlayerId);
        NetPeer padded = SetUpOnlinePeer(PlayerId + "\u00a0");
        SetUpOnlinePeer(OtherId);
        var accessControl = Create();

        Assert.Equal(2, accessControl.Kick(" " + PlayerId, "AFK"));
        Assert.Equal(1, accessControl.Kick(OtherId, null));
        Assert.Equal(0, accessControl.Kick(ThirdId, "AFK"));
        Assert.Equal(0, accessControl.Kick("   ", "AFK"));

        peerTerminator.Verify(terminator => terminator.Disconnect(exact, "PlayerKicked:AFK"), Times.Once);
        peerTerminator.Verify(terminator => terminator.Disconnect(padded, "PlayerKicked:AFK"), Times.Once);
        peerTerminator.Verify(terminator => terminator.Disconnect(It.IsAny<NetPeer>(), "PlayerKicked"), Times.Once);
        peerTerminator.VerifyNoOtherCalls();
        Assert.False(File.Exists(BlacklistFile));
        Assert.False(File.Exists(WhitelistFile));
    }

    private void AssertDisconnectedOffTheWhitelist(string expectedReason)
    {
        WriteList(WhitelistFile, OtherId);
        NetPeer peer = new TestNetwork().CreatePeer();

        Assert.True(Create(whitelistEnabled: true).DisconnectIfDenied(peer, PlayerId));

        peerTerminator.Verify(terminator => terminator.Disconnect(peer, expectedReason), Times.Once);
        peerTerminator.VerifyNoOtherCalls();
    }

    [Fact]
    public void DisconnectIfDenied_LeavesAnAllowedPlayerConnected()
    {
        NetPeer peer = new TestNetwork().CreatePeer();

        Assert.False(Create().DisconnectIfDenied(peer, PlayerId));

        peerTerminator.VerifyNoOtherCalls();
    }

    // OtherId is in both steamIds and entries, so its name and reason must survive the steamIds read. PlayerId's reason
    // isn't text, so only that reason is dropped.
    [Fact]
    public void LegacySteamBans_ApplyUntilTheFirstSaveCopiesThemIntoTheBlacklist()
    {
        WriteText(LegacyBanFile,
            "{\"steamIds\":[\"" + PlayerId + "\",\"" + OtherId + "\"]," +
            "\"entries\":[{\"steamId\":\"" + OtherId + "\",\"heroName\":\"Aldric\",\"reason\":\"Griefing\"}," +
            "{\"steamId\":\"" + PlayerId + "\",\"heroName\":\"Bryn\",\"reason\":7}]}");
        string legacyText = File.ReadAllText(LegacyBanFile);
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(OtherId));
        Assert.Equal(
            new[] { new PlayerAccessEntry(PlayerId, null), new PlayerAccessEntry(OtherId, "Griefing") },
            accessControl.GetEntries(PlayerAccessList.Blacklist));

        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, ThirdId));
        Assert.Equal(legacyText, File.ReadAllText(LegacyBanFile));
        Assert.Equal(
            new[] { PlayerId, OtherId, ThirdId },
            Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
        var saved = ControllerIdListFormat.ParseList(File.ReadAllText(BlacklistFile));
        Assert.Equal(new ListedPlayer("Aldric", "Griefing"), saved[OtherId]);
        Assert.Equal(new ListedPlayer("Bryn", null), saved[PlayerId]);

        // steam-bans.json is still there, but the blacklist wins now, so a removed ban stays removed.
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Remove(PlayerAccessList.Blacklist, PlayerId));
        Assert.Equal(new[] { OtherId, ThirdId }, Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
    }

    // The old reader read a file with entries and no steamIds, so its bans and names move with the first save.
    [Fact]
    public void LegacySteamBans_EntriesOnly_MoveWithTheirNames()
    {
        // A missing or null name is no name.
        WriteText(LegacyBanFile,
            "{\"entries\":[{\"steamId\":\"" + OtherId + "\",\"heroName\":\"Aldric\"}," +
            "{\"steamId\":\"" + FifthId + "\"},{\"steamId\":\"" + SixthId + "\",\"heroName\":null}]}");
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(OtherId));

        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, ThirdId));

        Assert.Equal(new[] { OtherId, ThirdId, FifthId, SixthId }, Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
        var saved = ControllerIdListFormat.ParseList(File.ReadAllText(BlacklistFile));
        Assert.Equal("Aldric", saved[OtherId]!.HeroName);
        Assert.Null(saved[FifthId]);
        Assert.Null(saved[SixthId]);
    }

    // steam-bans.json rows with no usable id are skipped, so an upgrade keeps the file's other bans.
    [Fact]
    public void LegacySteamBans_SkipRowsWithNoUsableIdAndKeepTheOtherBans()
    {
        WriteText(LegacyBanFile,
            "{\"steamIds\":[\"" + PlayerId + "\",76561198000000044,\"\\ud800\",\"   \",\"76561198000000044\\u0001\"]," +
            "\"entries\":[{\"heroName\":\"Aldric\"},\"loose\",{\"steamId\":\" \"},{\"steamId\":\"76561198000000044\\u0001\"}," +
            "{\"steamId\":\"" + OtherId + "\",\"heroName\":\"\\ud800\"}]}");
        string legacyText = File.ReadAllText(LegacyBanFile);
        var accessControl = Create();

        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(OtherId));
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, FourthId));
        Assert.Equal(legacyText, File.ReadAllText(LegacyBanFile));
        Assert.Equal(
            new[] { PlayerId, OtherId, FourthId },
            Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
    }

    // The old reader read only each row's steamId, so neither an empty controllerIds nor a row's controllerId changes
    // which ids are banned.
    [Fact]
    public void LegacySteamBans_ReadOnlyWhatTheOldReaderRead()
    {
        WriteText(LegacyBanFile,
            "{\"controllerIds\":[],\"steamIds\":[\"" + OtherId + "\"]," +
            "\"entries\":[{\"steamId\":\"" + PlayerId + "\"},{\"controllerId\":null,\"steamId\":\"" + ThirdId + "\"}," +
            "{\"controllerId\":\" \",\"steamId\":\"" + FourthId + "\"}," +
            "{\"controllerId\":\"" + FifthId + "\",\"steamId\":\"" + SixthId + "\"}]}");
        var accessControl = Create();

        var expected = new[] { PlayerId, OtherId, ThirdId, FourthId, SixthId };
        Assert.Equal(expected, Ids(accessControl.GetEntries(PlayerAccessList.Blacklist)));
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Remove(PlayerAccessList.Blacklist, SixthId));
        Assert.Equal(expected.Where(id => id != SixthId), Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
    }

    // A key that can't be decoded may be one the reader needs, and a steamId repeated in an entry hides one of the two,
    // so the read fails, nothing is saved over the file, and nobody joins until it is fixed.
    [Theory]
    [InlineData("{\"steamIds\":[\"" + PlayerId + "\"],\"controllerId\\ud800\":[]}")]
    [InlineData("{\"steamIds\":[\"" + PlayerId + "\"],\"entries\":[{\"steamId\":\"" + OtherId + "\",\"heroNam\\ud800\":\"Aldric\"}]}")]
    [InlineData("{\"steamIds\":[\"" + PlayerId + "\"],\"entries\":[{\"steamId\":\"" + OtherId + "\",\"steamId\":\"" + FourthId + "\"}]}")]
    public void LegacySteamBans_BrokenOrRepeatedKeyFailsTheRead(string legacyText)
    {
        WriteText(LegacyBanFile, legacyText);
        var accessControl = Create();

        Assert.Null(Ids(accessControl.GetEntries(PlayerAccessList.Blacklist)));
        Assert.Equal(PlayerAccessDenial.ListUnreadable, accessControl.CheckAccess(ThirdId));
        Assert.Equal(PlayerAccessChange.Failed, accessControl.Add(PlayerAccessList.Blacklist, ThirdId));
        Assert.False(File.Exists(BlacklistFile));
    }

    // A name that isn't text in a row of steam-bans.json costs that row's name, never the ban.
    [Fact]
    public void LegacySteamBans_InvalidHeroNameKeepsTheBan()
    {
        WriteText(LegacyBanFile,
            "{\"steamIds\":[\"" + PlayerId + "\"]," +
            "\"entries\":[{\"steamId\":\"" + FourthId + "\",\"heroName\":7}]}");
        var accessControl = Create();

        Assert.Equal(new[] { PlayerId, FourthId }, Ids(accessControl.GetEntries(PlayerAccessList.Blacklist)));
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, ThirdId));
        Assert.Equal(new[] { PlayerId, ThirdId, FourthId }, Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
        Assert.Null(ControllerIdListFormat.ParseList(File.ReadAllText(BlacklistFile))[FourthId]);
    }

    // steam-bans.json with an empty entries was a valid empty ban list to the old reader, so it still loads empty.
    [Fact]
    public void LegacySteamBans_EmptyEntriesOnly_LoadsAnEmptyList()
    {
        WriteText(LegacyBanFile, "{\"entries\":[]}");

        var accessControl = Create();
        Assert.Equal(Array.Empty<string>(), Ids(accessControl.GetEntries(PlayerAccessList.Blacklist)));
        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(PlayerId));
    }

    // An add that changes nothing saves nothing, so steam-bans.json stays the list that is read.
    [Fact]
    public void LegacySteamBans_UnchangedAddDoesNotMoveThem()
    {
        WriteText(LegacyBanFile, "{\"steamIds\":[\"" + PlayerId + "\"]}");

        Assert.Equal(PlayerAccessChange.Unchanged, Create().Add(PlayerAccessList.Blacklist, PlayerId));
        Assert.False(File.Exists(BlacklistFile));
    }

    // The blacklist's own file is read only in the current layout, so a steam-bans.json renamed to it that doesn't fit
    // that layout, here one without controllerIds, is an unreadable blacklist: nobody joins, nothing is saved over it,
    // and steam-bans.json beside it isn't read in its place.
    [Fact]
    public void RenamedSteamBans_AreAnUnreadableBlacklist()
    {
        string renamed = "{\"steamIds\":[\"" + PlayerId + "\"]}";
        WriteText(BlacklistFile, renamed);
        WriteText(LegacyBanFile, "{\"steamIds\":[]}");
        var accessControl = Create();

        Assert.Equal(PlayerAccessDenial.ListUnreadable, accessControl.CheckAccess(OtherId));
        Assert.Null(Ids(accessControl.GetEntries(PlayerAccessList.Blacklist)));
        Assert.Equal(PlayerAccessChange.Failed, accessControl.Add(PlayerAccessList.Blacklist, FourthId));
        Assert.Equal(renamed, File.ReadAllText(BlacklistFile));
    }

    // controllerIds alone says who is listed, so a steamIds list beside it doesn't add ids, before or after a save.
    [Fact]
    public void SteamIdsBesideControllerIds_AreNotListed()
    {
        WriteText(BlacklistFile, "{\"controllerIds\":[\"" + OtherId + "\"],\"steamIds\":[\"" + PlayerId + "\"]}");
        var accessControl = Create();

        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, FourthId));
        Assert.Equal(new[] { OtherId, FourthId }, Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
    }

    // controllerIds alone says who is listed; a name left in entries must not add back an id removed from it.
    [Fact]
    public void NameLeftInEntries_DoesNotAddBackAnIdRemovedFromControllerIds()
    {
        WriteText(BlacklistFile,
            "{\"controllerIds\":[\"" + OtherId + "\"]," +
            "\"entries\":[{\"controllerId\":\"" + PlayerId + "\",\"heroName\":\"Aldric\"}]}");
        var accessControl = Create();

        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, FourthId));
        Assert.Equal(new[] { OtherId, FourthId }, Ids(Create().GetEntries(PlayerAccessList.Blacklist)));
    }

    [Fact]
    public void AddAndRemove_TrimTheIdSaveTheFileAndReportNoChange()
    {
        var accessControl = Create();

        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Whitelist, "  player-7  "));
        Assert.Equal(PlayerAccessChange.Unchanged, accessControl.Add(PlayerAccessList.Whitelist, "player-7"));
        Assert.Equal(new[] { "player-7" }, Ids(Create().GetEntries(PlayerAccessList.Whitelist)));

        Assert.Equal(PlayerAccessChange.Changed, accessControl.Remove(PlayerAccessList.Whitelist, "player-7"));
        Assert.Equal(PlayerAccessChange.Unchanged, accessControl.Remove(PlayerAccessList.Whitelist, "player-7"));
        var ids = Ids(Create().GetEntries(PlayerAccessList.Whitelist));
        Assert.NotNull(ids);
        Assert.Empty(ids);
    }

    [Fact]
    public void SavedWhitelistId_LetsInOnlyThatExactSpelling()
    {
        var accessControl = Create(whitelistEnabled: true);
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Whitelist, "player-7"));
        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess("player-7"));
        Assert.Equal(PlayerAccessDenial.NotWhitelisted, accessControl.CheckAccess("Player-7"));

        // Remove builds its own copy of the list, so the spelling rule is checked after one too.
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Whitelist, "other"));
        Assert.Equal(PlayerAccessChange.Changed, accessControl.Remove(PlayerAccessList.Whitelist, "other"));
        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess("player-7"));
        Assert.Equal(PlayerAccessDenial.NotWhitelisted, accessControl.CheckAccess("Player-7"));

        var reloaded = Create(whitelistEnabled: true);
        Assert.Equal(PlayerAccessDenial.None, reloaded.CheckAccess("player-7"));
        Assert.Equal(PlayerAccessDenial.NotWhitelisted, reloaded.CheckAccess("Player-7"));
    }

    [Fact]
    public void LegacySteamBans_BanOnlyThatExactSpelling()
    {
        WriteText(LegacyBanFile, "{\"steamIds\":[\"player-7\"]}");
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess("player-7"));
        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess("Player-7"));
    }

    // Creating or deleting player-blacklist.json moves the blacklist to the other file even at the same write time.
    [Fact]
    public void BlacklistFileSwitch_AtTheSameWriteTime_ReadsTheOtherFile()
    {
        WriteText(LegacyBanFile, "{\"steamIds\":[\"" + PlayerId + "\"]}");
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));

        WriteList(BlacklistFile, OtherId);
        File.SetLastWriteTimeUtc(BlacklistFile, File.GetLastWriteTimeUtc(LegacyBanFile));
        Assert.Equal(File.GetLastWriteTimeUtc(LegacyBanFile), File.GetLastWriteTimeUtc(BlacklistFile));
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(OtherId));
        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(PlayerId));

        File.Delete(BlacklistFile);
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(OtherId));
    }

    // A steam-bans.json with no steamIds or entries list, or only ones that aren't lists, fails the read rather than
    // pass for an empty ban list.
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"steamIds\":7}")]
    [InlineData("{\"entries\":{}}")]
    public void LegacySteamBans_WithNoListFailTheRead(string legacyText)
    {
        WriteText(LegacyBanFile, legacyText);

        Assert.Equal(PlayerAccessDenial.ListUnreadable, Create().CheckAccess(PlayerId));
    }

    // An id read from a file is trimmed, so spaces or an escaped tab around it in the file still ban that id.
    [Fact]
    public void IdsReadFromAFile_AreTrimmed()
    {
        WriteText(LegacyBanFile, "{\"steamIds\":[\" " + PlayerId + " \"],\"entries\":[{\"steamId\":\"\\t" + OtherId + "\"}]}");
        var accessControl = Create();
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(OtherId));

        WriteText(BlacklistFile, "{\"controllerIds\":[\" " + ThirdId + " \"]}");
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(ThirdId));
    }

    // A join with a blank id is on no list: the blacklist lets it past and the whitelist, while on, refuses it.
    [Fact]
    public void BlankId_IsOnNoList()
    {
        WriteList(BlacklistFile, PlayerId);
        WriteList(WhitelistFile, PlayerId);

        Assert.Equal(PlayerAccessDenial.None, Create().CheckAccess(" "));
        Assert.Equal(PlayerAccessDenial.NotWhitelisted, Create(whitelistEnabled: true).CheckAccess(" "));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("player\u0001")]
    public void Add_RejectsAnEmptyOrControlCharacterId(string controllerId)
    {
        Assert.Equal(PlayerAccessChange.InvalidId, Create().Add(PlayerAccessList.Blacklist, controllerId));
        Assert.False(File.Exists(BlacklistFile));
    }

    // A player's id is kept as sent, so one with a trailing no-break space is still the banned id. A ban disconnects
    // each player online under that id and nobody else: not a player a hand edit banned, nor an offline one.
    // An add that changes nothing and a removal that can't read the list disconnect nobody.
    [Fact]
    public void AddToBlacklist_DisconnectsEachOnlinePlayerWithTheIdAndNobodyElse()
    {
        NetPeer exact = SetUpOnlinePeer(PlayerId);
        SetUpOnlinePeer(OtherId);
        // Its lookup fails and gives no peer, as it does for a player who went offline.
        string offlineId = "\u00a0" + PlayerId;
        registeredPlayers.Add(new Player(offlineId, "hero offline", "party offline", "clan", "character"));
        NetPeer? noPeer = null;
        playerManager.Setup(manager => manager.TryGetCurrentConnectedPeer(offlineId, out noPeer)).Returns(false);
        NetPeer padded = SetUpOnlinePeer(PlayerId + "\u00a0");
        WriteList(BlacklistFile, OtherId);
        var accessControl = Create();

        Assert.Equal(PlayerAccessChange.Changed, accessControl.Add(PlayerAccessList.Blacklist, PlayerId));

        peerTerminator.Verify(terminator => terminator.Disconnect(exact, "PlayerBlacklisted"), Times.Once);
        peerTerminator.Verify(terminator => terminator.Disconnect(padded, "PlayerBlacklisted"), Times.Once);
        peerTerminator.VerifyNoOtherCalls();

        Assert.Equal(PlayerAccessChange.Unchanged, accessControl.Add(PlayerAccessList.Blacklist, OtherId));
        WriteText(BlacklistFile, "{");
        Assert.Equal(PlayerAccessChange.Failed, accessControl.Remove(PlayerAccessList.Blacklist, OtherId));
        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(OtherId));
        peerTerminator.VerifyNoOtherCalls();
    }

    // The blacklist decides first, so a banned player is told they're banned even while an enabled whitelist can't be read.
    [Fact]
    public void CheckAccess_BlacklistComesBeforeAnUnreadableWhitelist()
    {
        WriteList(BlacklistFile, PlayerId);
        WriteText(WhitelistFile, "{");
        var accessControl = Create(whitelistEnabled: true);

        Assert.Equal(PlayerAccessDenial.Blacklisted, accessControl.CheckAccess(PlayerId));
        Assert.Equal(PlayerAccessDenial.ListUnreadable, accessControl.CheckAccess(OtherId));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void RemoveFromWhitelist_DisconnectsTheOnlinePlayerOnlyWhileTheWhitelistIsOn(
        bool whitelistEnabled, int expectedDisconnects)
    {
        WriteList(WhitelistFile, PlayerId);
        NetPeer peer = SetUpOnlinePeer(PlayerId);

        Assert.Equal(PlayerAccessChange.Changed, Create(whitelistEnabled).Remove(PlayerAccessList.Whitelist, PlayerId));

        peerTerminator.Verify(
            terminator => terminator.Disconnect(peer, "NotWhitelisted"),
            Times.Exactly(expectedDisconnects));
        peerTerminator.VerifyNoOtherCalls();
    }

    // A mod-config.json without modOptions leaves the whitelist off.
    [Fact]
    public void CheckAccess_ModOptionsLeftOut_LetsEveryoneNotBlacklistedJoin()
    {
        AssertWhitelistOffLetsEveryoneNotBlacklistedJoin(modOptions: null);
    }

    // A mod-config.json without whitelistEnabled leaves the whitelist off.
    [Fact]
    public void CheckAccess_WhitelistSettingLeftOut_LetsEveryoneNotBlacklistedJoin()
    {
        AssertWhitelistOffLetsEveryoneNotBlacklistedJoin(new ModOptionsData());
    }

    private void AssertWhitelistOffLetsEveryoneNotBlacklistedJoin(ModOptionsData? modOptions)
    {
        WriteList(WhitelistFile, OtherId);
        var modConfig = new Mock<IModConfig>();
        modConfig.Setup(config => config.Data).Returns(new ModConfigData
        {
            ModOptions = modOptions,
        });
        var accessControl = new PlayerAccessControl(
            modConfig.Object,
            playerManager.Object,
            peerTerminator.Object,
            new DisconnectReasonFormat(),
            () => directory,
            () => LegacyBanFile);

        Assert.Equal(PlayerAccessDenial.None, accessControl.CheckAccess(PlayerId));
    }

    // The whitelist only decides while it is on, so a whitelist that can't be read refuses nobody while it is off.
    [Fact]
    public void CheckAccess_WhitelistOff_IgnoresAnUnreadableWhitelist()
    {
        WriteText(WhitelistFile, "{");

        Assert.Equal(PlayerAccessDenial.None, Create(whitelistEnabled: false).CheckAccess(PlayerId));
    }

    [Fact]
    public void ResolveLegacyBanPath_BanFileVariableWinsOverDataDirectory()
    {
        string banFile = Path.Combine(directory, "bans", "list.json");

        Assert.Equal(banFile, PlayerAccessControl.ResolveLegacyBanPath(
            banFile,
            Path.Combine(directory, "configured-data"),
            Path.Combine(directory, "engine", "bin", "server")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ResolveLegacyBanPath_BlankValuesFallThrough(string? blank)
    {
        string applicationDirectory = Path.Combine(directory, "engine", "bin", "server");
        string dataDirectory = Path.Combine(directory, "configured-data");

        Assert.Equal(
            Path.Combine(dataDirectory, "steam-bans.json"),
            PlayerAccessControl.ResolveLegacyBanPath(blank, dataDirectory, applicationDirectory));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(directory, "server-data", "steam-bans.json")),
            PlayerAccessControl.ResolveLegacyBanPath(blank, blank, applicationDirectory));
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    private PlayerAccessControl Create(bool whitelistEnabled = false, Func<string?>? resolveLegacyPath = null)
    {
        var modConfig = new Mock<IModConfig>();
        modConfig.Setup(config => config.Data).Returns(new ModConfigData
        {
            ModOptions = new ModOptionsData { WhitelistEnabled = whitelistEnabled },
        });
        return new PlayerAccessControl(
            modConfig.Object,
            playerManager.Object,
            peerTerminator.Object,
            new DisconnectReasonFormat(),
            () => directory,
            resolveLegacyPath ?? (() => LegacyBanFile));
    }

    private NetPeer SetUpOnlinePeer(string controllerId)
    {
        // A peer equals any other with the same address, so each player online gets its own.
        NetPeer peer = new TestNetwork().CreatePeer("127.0.0." + (registeredPlayers.Count + 1));
        registeredPlayers.Add(new Player(controllerId, "hero " + controllerId, "party " + controllerId, "clan", "character"));
        playerManager.Setup(manager => manager.TryGetCurrentConnectedPeer(controllerId, out peer)).Returns(true);
        return peer;
    }

    private static string[]? Ids(IReadOnlyList<PlayerAccessEntry>? entries) => entries?.Select(entry => entry.ControllerId).ToArray();

    private static void WriteList(string path, params string[] ids)
    {
        WriteText(path, "{\"controllerIds\":[" + string.Join(",", ids.Select(id => "\"" + id + "\"")) + "]}");
    }

    // The list reloads on a changed write time, so each write moves it past the last one the list saw.
    private static void WriteText(string path, string text)
    {
        DateTime previous = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        File.WriteAllText(path, text);
        if (File.GetLastWriteTimeUtc(path) <= previous) File.SetLastWriteTimeUtc(path, previous.AddSeconds(2));
    }
}
