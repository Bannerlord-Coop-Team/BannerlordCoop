#if DEBUG
using Missions.Battles;
using Newtonsoft.Json.Linq;
using System.Linq;
using Xunit;

namespace Coop.Tests.Missions.Battles;

/// <summary>Checks the per-party evidence reported after a battle reconnect.</summary>
public class PartyReserveStateCoopCommandTests
{
    [Fact]
    public void SummarizeParties_IncludesQueueOnlyPartiesAndCountsDuplicateSeedsPerParty()
    {
        var parties = BattleDebugCommands.PartyReserveStateCoopCommand.SummarizeParties(
            "owner",
            new[] { ("local", 4, 2, true), ("waiting", 0, 6, false) },
            new[] { ("recovering", 3), ("recovering", 2) },
            new[] { ("local", 7, "owner"), ("local", 7, "guest"), ("local", 8, "guest"), ("remote", 7, "guest") });

        var rows = JArray.FromObject(parties).ToDictionary(row => row.Value<string>("partyId")!);
        Assert.Equal(4, rows.Count);
        Assert.Equal(6, rows["waiting"].Value<int>("remaining"));
        Assert.Equal(5, rows["recovering"].Value<int>("queued"));
        Assert.Equal(JTokenType.Null, rows["recovering"]["supplierControllerId"]!.Type);
        Assert.Equal("owner", rows["local"].Value<string>("supplierControllerId"));
        Assert.Equal(3, rows["local"].Value<int>("live"));
        Assert.Equal(1, rows["local"].Value<int>("duplicateSeeds"));
        Assert.Equal(1, rows["remote"].Value<int>("live"));
        Assert.Equal(0, rows["remote"].Value<int>("duplicateSeeds"));
    }
}
#endif
