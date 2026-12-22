using GameInterface.Configuration;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Tests.Configuration;
using Newtonsoft.Json.Linq;
using System.IO;
using System.Linq;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

public class PlayerPartyPvpRulesTests
{
    private readonly PlayerPartyPvpRules rules = new PlayerPartyPvpRules();

    [Theory]
    [InlineData(PlayerPartyInteractionProposal.HostileDemand, true, true, PlayerPartyInteractionOutcomeType.HostileDemandAccepted)]
    [InlineData(PlayerPartyInteractionProposal.HostileDemand, true, false, PlayerPartyInteractionOutcomeType.Left)]
    [InlineData(PlayerPartyInteractionProposal.HostileDemand, false, true, PlayerPartyInteractionOutcomeType.Left)]
    [InlineData(PlayerPartyInteractionProposal.Vassal, true, false, PlayerPartyInteractionOutcomeType.Left)]
    public void GetTimeoutOutcome_StartsTheBattleOnlyForAConfirmedDemandAtWar(
        PlayerPartyInteractionProposal proposal, bool atWar, bool demandConfirmed, PlayerPartyInteractionOutcomeType expectedOutcome)
    {
        var session = CreateSession(proposal);
        session.HostileDemandConfirmed = demandConfirmed;

        Assert.Equal(expectedOutcome, rules.GetTimeoutOutcome(session, atWar));
    }

    [Theory]
    [InlineData(PlayerPartyInteractionProposal.Vassal, 1, 10)]
    [InlineData(PlayerPartyInteractionProposal.Vassal, 10, 10)]
    [InlineData(PlayerPartyInteractionProposal.Vassal, 45, 45)]
    [InlineData(PlayerPartyInteractionProposal.Trade, 30, 0)]
    public void GetIdleSeconds_RaisesAShortResponseTimerToTenSeconds_AndNeverTimesATrade(
        PlayerPartyInteractionProposal proposal, int responseTimerSeconds, int expectedSeconds)
    {
        var session = CreateSession(proposal);

        Assert.Equal(expectedSeconds, rules.GetIdleSeconds(session, Options(blockLeave: false, responseTimerSeconds)));
    }

    [Theory]
    [InlineData(PlayerPartyInteractionProposal.None, true, 30)]
    [InlineData(PlayerPartyInteractionProposal.None, false, 0)]
    [InlineData(PlayerPartyInteractionProposal.HostileDemand, true, 30)]
    [InlineData(PlayerPartyInteractionProposal.Vassal, true, 0)]
    [InlineData(PlayerPartyInteractionProposal.Trade, true, 0)]
    public void GetIdleSeconds_WithOnlyBlockLeave_ReleasesAnIdleAttacker(
        PlayerPartyInteractionProposal proposal, bool leaveHidden, int expectedSeconds)
    {
        var session = CreateSession(proposal);
        session.IsLeaveHidden = leaveHidden;

        Assert.Equal(expectedSeconds, rules.GetIdleSeconds(session, Options(blockLeave: true, responseTimerSeconds: 0)));
    }

    [Fact]
    public void PublishedResponseTimerRangeMatchesTheGameAtBothBoundaries()
    {
        var catalog = JObject.Parse(File.ReadAllText(ManagedConfigCatalogTests.CatalogPath));
        var timer = catalog["options"]!.Single(option => (string?)option["key"] == "pvpResponseTimerSeconds");
        var range = Assert.Single(timer["coerceRanges"]!);
        int low = (int)range[0]!;
        int high = (int)range[1]!;
        int normalized = (int)range[2]!;
        var session = CreateSession(PlayerPartyInteractionProposal.Vassal);

        foreach (int seconds in new[] { low - 1, low, high, high + 1, high + 2 })
        {
            int expected = seconds >= low && seconds <= high ? normalized : seconds;
            Assert.Equal(expected, rules.GetIdleSeconds(session, Options(blockLeave: false, seconds)));
        }
    }

    private static PlayerPartyInteractionSession CreateSession(PlayerPartyInteractionProposal proposal)
        => new PlayerPartyInteractionSession("session", "initiator", "responder", "Initiator", "Responder", null)
        {
            Proposal = proposal,
        };

    private static ModOptions Options(bool blockLeave, int responseTimerSeconds)
        => new ModOptions(new ModOptionsData
        {
            PvpBlockLeave = blockLeave,
            PvpResponseTimerSeconds = responseTimerSeconds,
        });
}
