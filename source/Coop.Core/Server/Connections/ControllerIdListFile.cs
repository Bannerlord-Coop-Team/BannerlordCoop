using Common.Logging;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Coop.Core.Server.Connections;

/// <summary>
/// One operator file of controller ids, the player blacklist or whitelist. It reloads the file when its write time
/// changes, keeps the last valid list when a read fails, and saves changes atomically. The text itself is
/// <see cref="ControllerIdListFormat"/>'s.
/// </summary>
internal sealed class ControllerIdListFile
{
    private static readonly ILogger Logger = LogManager.GetLogger<ControllerIdListFile>();

    private readonly object sync = new object();
    private readonly Func<string> resolvePath;
    private readonly Func<string?>? resolveLegacyPath;

    /// <summary>Each listed id and the hero name and reason kept beside it, or null when the file keeps neither.</summary>
    private Dictionary<string, ListedPlayer?> listed = new Dictionary<string, ListedPlayer?>(StringComparer.Ordinal);

    /// <summary>The file the list was last read from or saved to, or empty when no file was there.</summary>
    private string loadedPath = string.Empty;

    /// <summary>The loaded file's write time, or null while it isn't known, so the next lookup reads the file again.</summary>
    private DateTime? loadedWriteTimeUtc;

    /// <summary>True once a read worked or found no file, so the list holds what the operator wrote.</summary>
    private bool readOnce;

    /// <summary>The file that is there but can't be read, or null. While set, a save doesn't overwrite an edit in progress.</summary>
    private string? failedPath;

    /// <summary>Why <see cref="failedPath"/> failed, so a new cause is logged as an error again.</summary>
    private string? failedCause;

    /// <param name="resolvePath">The file this list is read from and saved to.</param>
    /// <param name="resolveLegacyPath">The blacklist's older steam-bans.json, read while the file doesn't exist yet. The
    /// first save copies its ids into the new file. Null for the whitelist, which never had an older file.</param>
    public ControllerIdListFile(Func<string> resolvePath, Func<string?>? resolveLegacyPath)
    {
        this.resolvePath = resolvePath;
        this.resolveLegacyPath = resolveLegacyPath;
    }

    /// <summary>Whether the list holds the id, with <paramref name="unreadPath"/> and <paramref name="reason"/> from the
    /// same list state.</summary>
    /// <param name="controllerId">An id <see cref="ControllerIdListFormat.Normalize"/> returned, or null.</param>
    /// <param name="unreadPath">The file that failed while no read of this list has worked or found no file since start, else null.</param>
    /// <param name="reason">The reason the file keeps for a listed id, else null.</param>
    public bool Contains(string? controllerId, out string? unreadPath, out string? reason)
    {
        lock (sync)
        {
            Reload();
            unreadPath = readOnce ? null : failedPath;
            reason = null;
            if (controllerId == null || !listed.TryGetValue(controllerId, out ListedPlayer? entry)) return false;

            reason = entry?.Reason;
            return true;
        }
    }

    /// <summary>The listed ids in order with their reasons, or null while the file can't be read.</summary>
    public IReadOnlyList<PlayerAccessEntry>? GetEntries()
    {
        lock (sync)
        {
            Reload();
            if (failedPath != null) return null;

            return listed
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new PlayerAccessEntry(entry.Key, entry.Value?.Reason))
                .ToList();
        }
    }

    /// <param name="controllerId">An id that <see cref="ControllerIdListFormat.Normalize"/> already returned.</param>
    /// <param name="reason">Kept beside the id when it is added, or null. An id already listed keeps its own.</param>
    public PlayerAccessChange Add(string controllerId, string? reason)
    {
        lock (sync)
        {
            if (!TryReadBeforeChange()) return PlayerAccessChange.Failed;
            if (listed.ContainsKey(controllerId)) return PlayerAccessChange.Unchanged;

            string? keptReason = ControllerIdListFormat.NormalizeReason(reason);
            var next = new Dictionary<string, ListedPlayer?>(listed, StringComparer.Ordinal)
            {
                [controllerId] = keptReason == null ? null : new ListedPlayer(HeroName: null, keptReason),
            };
            return Save(next);
        }
    }

    /// <param name="controllerId">An id that <see cref="ControllerIdListFormat.Normalize"/> already returned.</param>
    public PlayerAccessChange Remove(string controllerId)
    {
        lock (sync)
        {
            if (!TryReadBeforeChange()) return PlayerAccessChange.Failed;
            if (!listed.ContainsKey(controllerId)) return PlayerAccessChange.Unchanged;

            var next = new Dictionary<string, ListedPlayer?>(listed, StringComparer.Ordinal);
            next.Remove(controllerId);
            return Save(next);
        }
    }

    // False when the file can't be read: the cached list may be stale, and a save would overwrite an edit in progress.
    private bool TryReadBeforeChange()
    {
        // A change always reads the file, so an edit that kept the loaded write time can't be saved over unread.
        Load(skipRead: (_, _) => false);
        if (failedPath == null) return true;

        Logger.Error(
            "Player access list {Path} can't be read, so it was not changed; fix or delete the file first",
            failedPath);
        return false;
    }

    // A lookup reuses the list only when the last read worked, the path resolves to the same file and that file's
    // write time is the known one. A failed read, or a save whose write time couldn't be read, makes the next lookup
    // read the file again even at the same time, so a backup restored with that time is read for what it holds.
    private void Reload() => Load(skipRead: (source, writeTimeUtc) =>
        failedPath == null && source == loadedPath && writeTimeUtc == loadedWriteTimeUtc);

    private void Load(Func<string, DateTime, bool> skipRead)
    {
        string source = resolvePath();
        try
        {
            if (!TryFindSource(ref source, out Func<string, Dictionary<string, ListedPlayer?>> parse))
            {
                listed = new Dictionary<string, ListedPlayer?>(StringComparer.Ordinal);
                loadedPath = string.Empty;
                loadedWriteTimeUtc = null;
                failedPath = null;
                failedCause = null;
                readOnce = true;
                return;
            }

            DateTime writeTimeUtc = File.GetLastWriteTimeUtc(source);
            if (skipRead(source, writeTimeUtc)) return;

            listed = parse(ControllerIdListFormat.DecodeText(File.ReadAllBytes(source)));
            loadedPath = source;
            loadedWriteTimeUtc = writeTimeUtc;
            failedPath = null;
            failedCause = null;
            readOnce = true;
            Logger.Information("Player access list loaded from {Path} ({Count} id(s))", source, listed.Count);
        }
        catch (Exception exception) when (
            exception is IOException ||
            exception is UnauthorizedAccessException ||
            exception is DecoderFallbackException ||
            exception is JsonException)
        {
            // Each join that needs the list retries the read, so a file that keeps failing the same way logs its error
            // once, until a read works again or the cause changes.
            string cause = exception.GetType().FullName + ": " + exception.Message;
            bool alreadyLogged = failedPath == source && failedCause == cause;
            failedPath = source;
            failedCause = cause;
            if (alreadyLogged) Logger.Debug(exception, "Player access list still can't be read from {Path}", source);
            else Logger.Error(exception, "Player access list could not be read from {Path}; keeping the previous list", source);
        }
    }

    // The list's own file, else steam-bans.json while the own file doesn't exist. False when neither is there. path is
    // set to steam-bans.json before it is checked, so a check that fails is logged against that file.
    private bool TryFindSource(ref string path, out Func<string, Dictionary<string, ListedPlayer?>> parse)
    {
        parse = ControllerIdListFormat.ParseList;
        if (Exists(path)) return true;

        string? legacyPath = resolveLegacyPath?.Invoke();
        if (legacyPath == null) return false;

        path = legacyPath;
        parse = ControllerIdListFormat.ParseLegacyBans;
        return Exists(legacyPath);
    }

    // Only a missing path counts as gone. A folder at the path, or one the server may not open, fails the read and
    // keeps the last list, where File.Exists would answer false and clear every ban.
    private static bool Exists(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException || exception is DirectoryNotFoundException)
        {
            return false;
        }
    }

    private PlayerAccessChange Save(Dictionary<string, ListedPlayer?> next)
    {
        string path = resolvePath();
        try
        {
            Write(path, next);
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        {
            Logger.Error(exception, "Player access list could not be saved to {Path}", path);
            return PlayerAccessChange.Failed;
        }

        listed = next;
        loadedPath = path;
        try
        {
            loadedWriteTimeUtc = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        {
            // The file is saved, so this stays a change; the unknown write time only makes the next lookup read it again.
            loadedWriteTimeUtc = null;
            Logger.Warning(exception, "Player access list {Path} was saved but its write time could not be read", path);
        }

        return PlayerAccessChange.Changed;
    }

    private static void Write(string path, Dictionary<string, ListedPlayer?> listed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, ControllerIdListFormat.Serialize(listed));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally
        {
            DeleteLeftover(temporary);
        }
    }

    // A temporary file left behind is only clutter, so a failed delete is logged and never hides the save's own error.
    private static void DeleteLeftover(string temporary)
    {
        try
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        {
            Logger.Warning(exception, "Could not delete the temporary file {Path}", temporary);
        }
    }
}
