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
        foreach (var party in ReadRows(document.RootElement, nameof(PracticeBattleData.PartyHealth), "session"))
        {
            if (party.Value.ValueKind != JsonValueKind.Object ||
                !party.Value.TryGetProperty(nameof(PartyHealthData.BattleId), out var battleId) ||
                battleId.ValueKind != JsonValueKind.String ||
                !party.Value.TryGetProperty(nameof(PartyHealthData.BattleStartTicks), out var startTicks) ||
                startTicks.ValueKind != JsonValueKind.Number || !startTicks.TryGetInt64(out var battleStartTicks))
            {
                LogSkipped(nameof(PracticeBattleData.PartyHealth), party.Name, party.ToString());
                continue;
            }

            partyHealth[party.Name] = new PartyHealthData(battleId.GetString(), battleStartTicks,
                ReadCounts(party, nameof(PartyHealthData.HeroHitPoints)),
                ReadCounts(party, nameof(PartyHealthData.WoundedTroops)));
        }

        return new PracticeBattleData(partyHealth);
    }

    public override void Write(Utf8JsonWriter writer, PracticeBattleData value, JsonSerializerOptions options)
        => JsonSerializer.Serialize(writer, value, options);

    private static Dictionary<string, int> ReadCounts(JsonProperty party, string name)
    {
        var counts = new Dictionary<string, int>();
        foreach (var row in ReadRows(party.Value, name, party.Name))
        {
            if (row.Value.ValueKind == JsonValueKind.Number && row.Value.TryGetInt32(out var count) && count >= 0)
            {
                counts[row.Name] = count;
            }
            else
            {
                LogSkipped(name, party.Name, row.ToString());
            }
        }

        return counts;
    }

    private static IEnumerable<JsonProperty> ReadRows(JsonElement parent, string name, string owner)
    {
        if (parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var rows) && rows.ValueKind == JsonValueKind.Object)
            return rows.EnumerateObject();

        Logger.Warning("The co-op session file has no readable list of practice battle health. List={List}, Owner={Owner}", name, owner);
        return Array.Empty<JsonProperty>();
    }

    private static void LogSkipped(string listName, string partyId, string damaged)
        => Logger.Warning("Skipping damaged practice battle health in the co-op session file. List={List}, Party={Party}, Damaged={Damaged}",
            listName, partyId, damaged);
}
