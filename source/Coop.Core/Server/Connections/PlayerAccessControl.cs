using Common.Logging;
using Common.Network;
using Coop.Core.Common.Network;
using GameInterface.Configuration;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Coop.Core.Server.Connections;

/// <summary>Which of the two player access lists a call reads or changes.</summary>
public enum PlayerAccessList
{
    Blacklist,
    Whitelist,
}

/// <summary>Why a controller id may not join.</summary>
public enum PlayerAccessDenial
{
    None,
    Blacklisted,
    NotWhitelisted,

    /// <summary>A list that decides this join is there but has never been read, so it could hold anyone.</summary>
    ListUnreadable,
}

/// <summary>An id on a player list and the reason the file keeps for it, or null when it keeps none.</summary>
public sealed record PlayerAccessEntry
{
    public PlayerAccessEntry(string controllerId, string? reason)
    {
        ControllerId = controllerId;
        Reason = reason;
    }

    public string ControllerId { get; }

    public string? Reason { get; }
}

/// <summary>What adding an id to a list, or removing it, did.</summary>
public enum PlayerAccessChange
{
    Changed,

    /// <summary>The id was already on the list (add) or wasn't on it (remove).</summary>
    Unchanged,

    InvalidId,

    /// <summary>The file couldn't be read or saved. The log says why.</summary>
    Failed,
}

/// <summary>
/// Decides who may join from the player blacklist and whitelist, which are files next to mod-config.json. The
/// blacklist always wins, and the whitelist applies only while modOptions.whitelistEnabled is on. While a list that
/// decides the join can't be read and no read since start worked or found it missing, nobody it decides for joins.
/// </summary>
public interface IPlayerAccessControl
{
    /// <summary>Disconnects the peer with the matching reason when the controller may not play. True when it did.</summary>
    bool DisconnectIfDenied(NetPeer peer, string controllerId);

    /// <summary>The ids on the list in order with their reasons, or null while its file can't be read. The log says why.</summary>
    IReadOnlyList<PlayerAccessEntry>? GetEntries(PlayerAccessList list);

    /// <summary>
    /// Adds the id with an optional <paramref name="reason"/> and saves the file. An invalid or already listed id, or a
    /// file that can't be read, changes nothing. When the list changes, a player online with that id is disconnected if
    /// they may no longer play. A banned player is shown the blacklist's reason when they are refused.
    /// </summary>
    PlayerAccessChange Add(PlayerAccessList list, string controllerId, string? reason = null);

    /// <summary>
    /// Removes the id and saves the file. An invalid or unlisted id, or a file that can't be read, changes nothing.
    /// When the list changes, a player online with that id is disconnected if they may no longer play.
    /// </summary>
    PlayerAccessChange Remove(PlayerAccessList list, string controllerId);

    /// <summary>
    /// Disconnects every player online with the id and shows them <paramref name="reason"/> when there is one. Changes
    /// neither list. Returns how many players were disconnected, which is 0 for an invalid id.
    /// </summary>
    int Kick(string controllerId, string? reason);
}

/// <inheritdoc cref="IPlayerAccessControl"/>
internal sealed class PlayerAccessControl : IPlayerAccessControl
{
    internal const string BlacklistFileName = "player-blacklist.json";
    internal const string WhitelistFileName = "player-whitelist.json";
    private const string LegacyBanFileName = "steam-bans.json";
    private const string LegacyBanFileVariable = "COOP_STEAM_BAN_FILE";

    private static readonly ILogger Logger = LogManager.GetLogger<PlayerAccessControl>();

    private readonly IModConfig modConfig;
    private readonly IPlayerManager playerManager;
    private readonly IPeerTerminator peerTerminator;
    private readonly IDisconnectReasonFormat reasonFormat;
    private readonly ControllerIdListFile blacklist;
    private readonly ControllerIdListFile whitelist;
    private int unreadBlacklistLogged;
    private int unreadWhitelistLogged;

    public PlayerAccessControl(
        IModConfig modConfig,
        IPlayerManager playerManager,
        IPeerTerminator peerTerminator,
        IDisconnectReasonFormat reasonFormat)
        : this(
            modConfig,
            playerManager,
            peerTerminator,
            reasonFormat,
            () => modConfig.DataDirectory ?? ServerDataDirectory(AppContext.BaseDirectory),
            ResolveLegacyBanPathFromEnvironment)
    {
    }

    /// <summary>Test seam for the folder the lists live in and the older steam-bans.json.</summary>
    internal PlayerAccessControl(
        IModConfig modConfig,
        IPlayerManager playerManager,
        IPeerTerminator peerTerminator,
        IDisconnectReasonFormat reasonFormat,
        Func<string> resolveDirectory,
        Func<string?> resolveLegacyBanPath)
    {
        this.modConfig = modConfig;
        this.playerManager = playerManager;
        this.peerTerminator = peerTerminator;
        this.reasonFormat = reasonFormat;
        blacklist = new ControllerIdListFile(() => Path.Combine(resolveDirectory(), BlacklistFileName), resolveLegacyBanPath);
        whitelist = new ControllerIdListFile(() => Path.Combine(resolveDirectory(), WhitelistFileName), resolveLegacyPath: null);
    }

    // mod-config.json is read once per session, so turning the whitelist on or off takes effect at the next start.
    private bool WhitelistEnabled => modConfig.Data.ModOptions?.WhitelistEnabled ?? false;

    public PlayerAccessDenial CheckAccess(string controllerId) => CheckAccess(controllerId, out _);

    /// <param name="controllerId">The id the player sent.</param>
    /// <param name="banReason">The blacklist's reason when the answer is <see cref="PlayerAccessDenial.Blacklisted"/>, else null.</param>
    private PlayerAccessDenial CheckAccess(string controllerId, out string? banReason)
    {
        string? id = ControllerIdListFormat.Normalize(controllerId);

        // A blacklist that can't be read, with no read since the server started that worked or found it missing, could
        // hold anyone, so nobody joins until it can be read.
        bool blacklisted = blacklist.Contains(id, out string? unreadBlacklist, out banReason);
        if (unreadBlacklist != null)
        {
            LogUnreadOnce(unreadBlacklist, "blacklist", ref unreadBlacklistLogged);
            return PlayerAccessDenial.ListUnreadable;
        }

        if (blacklisted) return PlayerAccessDenial.Blacklisted;
        if (!WhitelistEnabled) return PlayerAccessDenial.None;

        // An unread whitelist would refuse every listed player as not on it, so they are told the list can't be read.
        bool whitelisted = whitelist.Contains(id, out string? unreadWhitelist, out _);
        if (unreadWhitelist != null)
        {
            LogUnreadOnce(unreadWhitelist, "whitelist", ref unreadWhitelistLogged);
            return PlayerAccessDenial.ListUnreadable;
        }

        return whitelisted ? PlayerAccessDenial.None : PlayerAccessDenial.NotWhitelisted;
    }

    public IReadOnlyList<PlayerAccessEntry>? GetEntries(PlayerAccessList list) => ListFile(list).GetEntries();

    public PlayerAccessChange Add(PlayerAccessList list, string controllerId, string? reason = null) =>
        Change(controllerId, id => ListFile(list).Add(id, reason));

    public PlayerAccessChange Remove(PlayerAccessList list, string controllerId) => Change(controllerId, ListFile(list).Remove);

    public bool DisconnectIfDenied(NetPeer peer, string controllerId)
    {
        PlayerAccessDenial denial = CheckAccess(controllerId, out string? banReason);
        if (denial == PlayerAccessDenial.None) return false;

        Logger.Warning("Controller {ControllerId} is {Denial}; disconnecting the peer", controllerId, denial);
        string reason = denial switch
        {
            PlayerAccessDenial.Blacklisted => reasonFormat.WithDetail(DisconnectReasons.PlayerBlacklisted, banReason),
            PlayerAccessDenial.ListUnreadable => DisconnectReasons.AccessListUnreadable,
            PlayerAccessDenial.NotWhitelisted => DisconnectReasons.NotWhitelisted,
            _ => throw new ArgumentOutOfRangeException(nameof(denial), denial, "Not a reason to disconnect"),
        };
        peerTerminator.Disconnect(peer, reason);
        return true;
    }

    private static void LogUnreadOnce(string unreadPath, string name, ref int logged)
    {
        if (Interlocked.Exchange(ref logged, 1) == 0)
            Logger.Error("Player {List} {Path} can't be read, so every join it decides is refused until it is fixed", name, unreadPath);
    }

    // The dedicated server's server-data folder, three levels above its bin folder.
    private static string ServerDataDirectory(string applicationBaseDirectory) =>
        Path.GetFullPath(Path.Combine(applicationBaseDirectory, "..", "..", "..", "server-data"));

    /// <summary>Where servers before the blacklist kept their Steam bans: COOP_STEAM_BAN_FILE, else COOP_DATA_DIR,
    /// else the dedicated server's server-data folder.</summary>
    internal static string ResolveLegacyBanPath(
        string? configuredPath,
        string? coopDataDirectory,
        string applicationBaseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath)) return Path.GetFullPath(configuredPath);
        if (!string.IsNullOrWhiteSpace(coopDataDirectory)) return Path.Combine(coopDataDirectory, LegacyBanFileName);

        return Path.Combine(ServerDataDirectory(applicationBaseDirectory), LegacyBanFileName);
    }

    private static string? ResolveLegacyBanPathFromEnvironment() => ResolveLegacyBanPath(
        Environment.GetEnvironmentVariable(LegacyBanFileVariable),
        Environment.GetEnvironmentVariable("COOP_DATA_DIR"),
        AppContext.BaseDirectory);

    private ControllerIdListFile ListFile(PlayerAccessList list) => list == PlayerAccessList.Blacklist ? blacklist : whitelist;

    private PlayerAccessChange Change(string controllerId, Func<string, PlayerAccessChange> change)
    {
        string? id = ControllerIdListFormat.Normalize(controllerId);
        if (id == null) return PlayerAccessChange.InvalidId;

        PlayerAccessChange result = change(id);
        if (result != PlayerAccessChange.Changed) return result;

        // A change can only deny a player who is online now; one who isn't is checked when they next join.
        foreach (var online in ConnectedPlayers(id))
        {
            DisconnectIfDenied(online.Peer, online.ControllerId);
        }

        return result;
    }

    public int Kick(string controllerId, string? reason)
    {
        string? id = ControllerIdListFormat.Normalize(controllerId);
        if (id == null) return 0;

        string code = reasonFormat.WithDetail(DisconnectReasons.PlayerKicked, reason);
        int kicked = 0;
        foreach (var online in ConnectedPlayers(id))
        {
            peerTerminator.Disconnect(online.Peer, code);
            kicked++;
        }

        return kicked;
    }

    /// <summary>The players connected under <paramref name="controllerId"/>, an id
    /// <see cref="ControllerIdListFormat.Normalize"/> returned, with the id each one sent.</summary>
    private IEnumerable<(string ControllerId, NetPeer Peer)> ConnectedPlayers(string controllerId)
    {
        // A player is registered under the id they sent, which the lists match once trimmed, so each registration is
        // matched that way.
        foreach (var player in playerManager.Players)
        {
            if (ControllerIdListFormat.Normalize(player.ControllerId) != controllerId) continue;
            if (playerManager.TryGetCurrentConnectedPeer(player.ControllerId, out NetPeer peer))
            {
                yield return (player.ControllerId, peer);
            }
        }
    }
}
