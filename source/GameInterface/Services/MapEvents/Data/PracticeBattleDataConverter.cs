using Common.Logging;
using Serilog;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameInterface.Services.MapEvents.Data;

/// <summary>
/// Reads the practice battle health of a session file row by row. A damaged row is logged and skipped, because an exception
/// here would fail the whole file and with it every player's registration.
/// </summary>
internal sealed class PracticeBattleDataConverter : JsonConverter<PracticeBattleData>
{
    private static readonly ILogger Logger = LogManager.GetLogger<PracticeBattleDataConverter>();

    public override PracticeBattleData Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var partyHealth = new Dictionary<string, PartyHealthData>();
        ReadRows(document.RootElement, nameof(PracticeBattleData.PartyHealth), "session", party =>
        {
            if (!TryGet(party.Value, nameof(PartyHealthData.BattleId), JsonValueKind.String, out var battleId) ||
                !TryGet(party.Value, nameof(PartyHealthData.RecordedAtTicks), JsonValueKind.Number, out var recordedAt) ||
                !recordedAt.TryGetInt64(out var recordedAtTicks))
            {
                return false;
            }

            partyHealth[party.Name] = new PartyHealthData(battleId.GetString(), recordedAtTicks,
                ReadCounts(party, nameof(PartyHealthData.HeroHitPoints)),
                ReadCounts(party, nameof(PartyHealthData.WoundedTroops)));
            return true;
        });

        return new PracticeBattleData(partyHealth);
    }

    public override void Write(Utf8JsonWriter writer, PracticeBattleData value, JsonSerializerOptions options)
        => JsonSerializer.Serialize(writer, value, options);

    private static Dictionary<string, int> ReadCounts(JsonProperty party, string name)
    {
        var counts = new Dictionary<string, int>();
        ReadRows(party.Value, name, party.Name, row =>
        {
            if (row.Value.ValueKind != JsonValueKind.Number || !row.Value.TryGetInt32(out var count) || count < 0) return false;

            counts[row.Name] = count;
            return true;
        });

        return counts;
    }

    private static void ReadRows(JsonElement parent, string name, string owner, Func<JsonProperty, bool> readRow)
    {
        if (!TryGet(parent, name, JsonValueKind.Object, out var rows))
        {
            Logger.Warning("The co-op session file has no readable list of practice battle health. List={List}, Owner={Owner}", name, owner);
            return;
        }

        foreach (var row in rows.EnumerateObject())
        {
            if (TryRead(() => readRow(row))) continue;

            // The raw text, because the row's name can be what is damaged.
            Logger.Warning("Skipping damaged practice battle health in the co-op session file. List={List}, Owner={Owner}, Damaged={Damaged}",
                name, owner, row.ToString());
        }
    }

    // Not JsonElement.TryGetProperty, which throws when a name beside the wanted one is broken.
    private static bool TryGet(JsonElement parent, string name, JsonValueKind kind, out JsonElement value)
    {
        value = default;
        if (parent.ValueKind != JsonValueKind.Object) return false;

        foreach (var property in parent.EnumerateObject())
        {
            if (!TryRead(() => property.NameEquals(name))) continue;

            value = property.Value;
            return value.ValueKind == kind;
        }

        return false;
    }

    // A broken escape like a lone \uD800 is valid JSON. It only throws when its text or name is read or compared.
    private static bool TryRead(Func<bool> read)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
