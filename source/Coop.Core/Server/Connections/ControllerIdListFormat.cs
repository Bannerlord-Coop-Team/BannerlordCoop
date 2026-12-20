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
/// The text of a player list file: the current layout each list is read and saved in, and the blacklist's older
/// steam-bans.json, which is only read.
/// </summary>
internal static class ControllerIdListFormat
{
    private const string ControllerIdsKey = "controllerIds";
    private const string SteamIdsKey = "steamIds";
    private const string EntriesKey = "entries";
    private const string ControllerIdKey = "controllerId";
    private const string SteamIdKey = "steamId";
    private const string HeroNameKey = "heroName";

    private static readonly ILogger Logger = LogManager.GetLogger(typeof(ControllerIdListFormat));

    /// <summary>Trims the id, or returns null when it is empty or still has a control character once trimmed.</summary>
    internal static string? Normalize(string? controllerId)
    {
        string? trimmed = controllerId?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Any(char.IsControl)) return null;

        return trimmed;
    }

    // File.ReadAllText swaps a byte that isn't valid text for U+FFFD, which would silently change an id, so a bad byte
    // fails the read. UTF-8 with or without a BOM and UTF-16 or UTF-32 with a BOM are read, as File.ReadAllText read
    // them. UTF-32 goes first: its little endian mark starts with UTF-16's.
    internal static string DecodeText(byte[] bytes)
    {
        var utf32LittleEndian = new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true);
        var utf32BigEndian = new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true);
        var utf16LittleEndian = new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
        var utf16BigEndian = new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true);
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
        Encoding encoding = utf8;
        int start = 0;
        foreach (Encoding candidate in new Encoding[] { utf32LittleEndian, utf32BigEndian, utf16LittleEndian, utf16BigEndian, utf8 })
        {
            byte[] mark = candidate.GetPreamble();
            if (bytes.Length < mark.Length || !bytes.Take(mark.Length).SequenceEqual(mark)) continue;

            encoding = candidate;
            start = mark.Length;
            break;
        }

        return encoding.GetString(bytes, start, bytes.Length - start);
    }

    // A read that throws keeps the last list, so a save can't overwrite ids the operator wrote but this code can't read.
    // A list's own file is read only in the current layout, so a steam-bans.json renamed to it fails the read unless
    // the whole file fits that layout, a well formed steamIds included, and then its steamIds ban nobody.
    internal static Dictionary<string, string?> ParseList(string json) => ParseObject(json, ReadCurrentLayout);

    // steam-bans.json, read while the blacklist's own file doesn't exist yet.
    internal static Dictionary<string, string?> ParseLegacyBans(string json) => ParseObject(json, ReadLegacyLayout);

    private static Dictionary<string, string?> ParseObject(string json, Func<JsonElement, Dictionary<string, string?>> read)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("The list must be a JSON object");

        return read(root);
    }

    private static Dictionary<string, string?> ReadCurrentLayout(JsonElement root)
    {
        var reader = new ListReader(BadRows.FailTheRead);
        RejectUnknownRootKeys(root);
        reader.RejectRepeatedKeys(root, "The list");

        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (!reader.ReadIds(root, ControllerIdsKey, result)) throw new JsonException("The list has no controllerIds");

        // A steamIds beside controllerIds lists nobody, but a wrong one is still a bad row that fails the read.
        reader.ReadIds(root, SteamIdsKey, new Dictionary<string, string?>(StringComparer.Ordinal));
        reader.ReadEntries(root, ControllerIdKey, result, EntryNames.NameListedIdsOnly);
        return result;
    }

    // Like the old ban reader this skips a wrong row and allows any other root key. Unlike it, it reads every copy of a
    // repeated top-level steamIds or entries key, so a later copy can't hide the bans in an earlier one.
    private static Dictionary<string, string?> ReadLegacyLayout(JsonElement root)
    {
        var reader = new ListReader(BadRows.SkipAndLog);
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        bool hasIds = reader.ReadIds(root, SteamIdsKey, result);
        bool hasEntries = reader.ReadEntries(root, SteamIdKey, result, EntryNames.AddTheirIds);
        // An empty entries is a valid empty ban list, as it was to the old reader, but {} lists nothing.
        if (!hasIds && !hasEntries) throw new JsonException("The list has no steamIds or entries");

        return result;
    }

    internal static byte[] Serialize(Dictionary<string, string?> listed)
    {
        var ordered = listed.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToList();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteStartArray(ControllerIdsKey);
            foreach (var entry in ordered) writer.WriteStringValue(entry.Key);
            writer.WriteEndArray();

            writer.WriteStartArray(EntriesKey);
            foreach (var entry in ordered.Where(entry => entry.Value != null))
            {
                writer.WriteStartObject();
                writer.WriteString(ControllerIdKey, entry.Key);
                writer.WriteString(HeroNameKey, entry.Value);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    // A top-level steamIds or entries key repeated in steam-bans.json is read in every copy, so no copy hides the ids
    // in another; a save writes them once to the new file. The lookup runs first so a broken key it trips over still fails the read, and the scan then
    // skips keys it can't decode.
    private static List<JsonElement> AllValues(JsonElement root, string key)
    {
        if (!TryGetDecodedProperty(root, key, out _)) return new List<JsonElement>();

        var values = root.EnumerateObject().Where(property => DecodedName(property) == key).Select(property => property.Value).ToList();
        if (values.Count > 1) Logger.Warning("Player access list has {Count} copies of {Key}; every copy was read", values.Count, key);

        return values;
    }

    // A key that isn't exactly one the reader knows, such as controllerIDs, would leave its ids unread, and the next save
    // would drop them.
    private static void RejectUnknownRootKeys(JsonElement root)
    {
        foreach (JsonProperty property in root.EnumerateObject())
        {
            string? name = DecodedName(property);
            if (name is not (ControllerIdsKey or SteamIdsKey or EntriesKey))
                throw new JsonException($"The list has a key it doesn't know: {name ?? "a key that isn't valid UTF-16"}");
        }
    }

    // Null for a key with a lone UTF-16 surrogate escape, which can't be turned into text.
    private static string? DecodedName(JsonProperty property)
    {
        try { return property.Name; }
        catch (InvalidOperationException) { return null; }
    }

    // A lone UTF-16 surrogate escape in a key throws while a lookup decodes it. The lookup can't say whether what it
    // wanted is there, so an id could be lost, and the whole read fails instead.
    private static bool TryGetDecodedProperty(JsonElement value, string key, out JsonElement found)
    {
        try
        {
            return value.TryGetProperty(key, out found);
        }
        catch (InvalidOperationException exception)
        {
            throw new JsonException("The list has text that can't be decoded", exception);
        }
    }

    // GetString throws InvalidOperationException for a lone UTF-16 surrogate escape, which the JSON reader lets through.
    private static bool TryReadString(JsonElement value, out string? text)
    {
        text = null;
        if (value.ValueKind != JsonValueKind.String) return false;

        try
        {
            text = value.GetString();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private enum BadRows
    {
        FailTheRead,
        SkipAndLog,
    }

    // The current layout names only ids it lists, so a name left behind doesn't add back a removed id.
    private enum EntryNames
    {
        NameListedIdsOnly,
        AddTheirIds,
    }

    // Reads one list's rows under one rule. In steam-bans.json a wrong row is logged and left out; in a list's own file
    // it fails the read.
    private sealed class ListReader
    {
        private readonly BadRows badRows;

        public ListReader(BadRows badRows)
        {
            this.badRows = badRows;
        }

        // The reader keeps only the last of two keys with one name, so a repeated key would hide the other, and the read
        // fails. A key that can't be decoded may hide a repeat, so it fails a strict read and is skipped otherwise.
        public void RejectRepeatedKeys(JsonElement value, string what)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in value.EnumerateObject())
            {
                string? name = DecodedName(property);
                if (name == null && badRows == BadRows.FailTheRead) throw new JsonException($"{what} has a key that isn't valid UTF-16");
                if (name != null && !names.Add(name)) throw new JsonException($"{what} has more than one {name}");
            }
        }

        // True when a copy of the key holds an array. A skipped non-array doesn't count, so it can't pass for an empty list.
        public bool ReadIds(JsonElement root, string key, Dictionary<string, string?> result)
        {
            bool found = false;
            foreach (JsonElement ids in AllValues(root, key))
            {
                if (ids.ValueKind != JsonValueKind.Array)
                {
                    RejectRow($"{key} must be an array");
                    continue;
                }

                found = true;
                ReadIdArray(ids, key, result);
            }

            return found;
        }

        // Reads each entry's id from idKey and keeps its name. True when a copy of entries is an array.
        public bool ReadEntries(JsonElement root, string idKey, Dictionary<string, string?> result, EntryNames names)
        {
            bool found = false;
            foreach (JsonElement entries in AllValues(root, EntriesKey))
            {
                if (entries.ValueKind != JsonValueKind.Array)
                {
                    RejectRow($"{EntriesKey} must be an array");
                    continue;
                }

                found = true;
                ReadEntryArray(entries, idKey, result, names);
            }

            return found;
        }

        private void ReadIdArray(JsonElement ids, string key, Dictionary<string, string?> result)
        {
            foreach (JsonElement id in ids.EnumerateArray())
            {
                // An id typed without quotes is a wrong row, never read as no id.
                if (!TryReadString(id, out string? text))
                {
                    RejectRow($"Each id in {key} must be a quoted string");
                    continue;
                }

                // A blank id, or one with a control character left once trimmed, is a wrong row, so the current
                // layout keeps the last list rather than drop that ban on the next save.
                string? normalized = Normalize(text);
                if (normalized == null)
                {
                    RejectRow($"An id in {key} is blank or has a control character");
                    continue;
                }

                result[normalized] = null;
            }
        }

        private void ReadEntryArray(JsonElement entries, string idKey, Dictionary<string, string?> result, EntryNames names)
        {
            foreach (JsonElement entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    RejectRow($"Each of {EntriesKey} must be an object");
                    continue;
                }

                RejectRepeatedKeys(entry, "An entry");

                if (!TryGetDecodedProperty(entry, idKey, out JsonElement idValue) || !TryReadString(idValue, out string? text))
                {
                    RejectRow($"An entry has no quoted {idKey}");
                    continue;
                }

                string? id = Normalize(text);
                if (id == null)
                {
                    RejectRow($"An entry's {idKey} is blank or has a control character");
                    continue;
                }

                // The name is checked even for an id that isn't listed, so in the current layout a bad row fails the
                // read wherever it is. In steam-bans.json the id stays and only the name is dropped.
                string? name = ReadHeroName(entry);
                if (names == EntryNames.NameListedIdsOnly && !result.ContainsKey(id)) continue;

                result[id] = name;
            }
        }

        // A name that isn't text, or a broken key that looks like heroName, is a wrong name (RejectName).
        private string? ReadHeroName(JsonElement entry)
        {
            try
            {
                if (!entry.TryGetProperty(HeroNameKey, out JsonElement name) || name.ValueKind == JsonValueKind.Null) return null;
                if (name.ValueKind == JsonValueKind.String) return name.GetString();

                RejectName($"A {HeroNameKey} must be quoted text");
            }
            catch (InvalidOperationException)
            {
                RejectName($"A {HeroNameKey} is not valid text");
            }

            return null;
        }

        private void RejectRow(string problem)
        {
            if (badRows == BadRows.FailTheRead) throw new JsonException(problem);

            Logger.Warning("Player access list row skipped: {Problem}", problem);
        }

        // The same rule for a wrong name: where rows are skipped the id stays without it.
        private void RejectName(string problem)
        {
            if (badRows == BadRows.FailTheRead) throw new JsonException(problem);

            Logger.Warning("Player access list name dropped, id kept: {Problem}", problem);
        }
    }
}
