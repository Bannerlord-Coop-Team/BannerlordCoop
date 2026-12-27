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
    public void SummarizeParties_KeepsQueuedAndRemotePartiesAndCountsDuplicateSeedsPerParty()
    {
        var parties = BattleDebugCommands.PartyReserveStateCoopCommand.SummarizeParties(
            "owner",
            new[] { ("local", 4, 2, true), ("waiting", 0, 6, false), ("recovering", 5, 3, false) },
            new[] { "recovering", "recovering" },
            new[] { ("local", 7, "owner"), ("local", 7, "guest"), ("local", 8, "guest"), ("remote", 7, "guest") });

        var rows = JArray.FromObject(parties).ToDictionary(row => row.Value<string>("partyId")!);
        Assert.Equal(4, rows.Count);
        Assert.Equal(6, rows["waiting"].Value<int>("remaining"));
        Assert.Equal(2, rows["recovering"].Value<int>("queued"));
        Assert.Equal("owner", rows["recovering"].Value<string>("supplierControllerId"));
        Assert.Equal("owner", rows["local"].Value<string>("supplierControllerId"));
        Assert.Equal(3, rows["local"].Value<int>("live"));
        Assert.Equal(1, rows["local"].Value<int>("duplicateSeeds"));
        var authorities = rows["local"]["authorities"]!.ToDictionary(row => row.Value<string>("id")!, row => row.Value<int>("count"));
        Assert.Equal(2, authorities.Count);
        Assert.Equal(1, authorities["owner"]);
        Assert.Equal(2, authorities["guest"]);
        Assert.Equal(JTokenType.Null, rows["remote"]["supplierControllerId"]!.Type);
        Assert.Equal(1, rows["remote"].Value<int>("live"));
        Assert.Equal(0, rows["remote"].Value<int>("duplicateSeeds"));
    }
}
#endif
