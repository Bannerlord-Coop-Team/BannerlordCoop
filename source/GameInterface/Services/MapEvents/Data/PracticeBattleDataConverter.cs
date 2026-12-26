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
        foreach (var party in ReadRows(document.RootElement, nameof(PracticeBattleData.PartyHealth)))
        {
            if (party.Value.ValueKind == JsonValueKind.Object)
                partyHealth[party.Name] = new PartyHealthData(
                    ReadCounts(party.Value, nameof(PartyHealthData.HeroHitPoints)),
                    ReadCounts(party.Value, nameof(PartyHealthData.WoundedTroops)));
            else
                LogSkipped(party.ToString());
        }

        return new PracticeBattleData(partyHealth);
    }

    public override void Write(Utf8JsonWriter writer, PracticeBattleData value, JsonSerializerOptions options)
        => JsonSerializer.Serialize(writer, value, options);

    private static Dictionary<string, int> ReadCounts(JsonElement party, string name)
    {
        var counts = new Dictionary<string, int>();
        foreach (var row in ReadRows(party, name))
        {
            if (row.Value.ValueKind == JsonValueKind.Number && row.Value.TryGetInt32(out var count) && count >= 0)
                counts[row.Name] = count;
            else
                LogSkipped(row.ToString());
        }

        return counts;
    }

    private static IEnumerable<JsonProperty> ReadRows(JsonElement parent, string name)
    {
        if (parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var rows) && rows.ValueKind == JsonValueKind.Object)
            return rows.EnumerateObject();

        LogSkipped(name);
        return Array.Empty<JsonProperty>();
    }

    private static void LogSkipped(string damaged)
        => Logger.Warning("Skipping damaged practice battle health in the co-op session file: {Damaged}", damaged);
}
