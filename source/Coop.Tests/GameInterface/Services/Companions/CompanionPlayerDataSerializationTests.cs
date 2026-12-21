using Common.Serialization;
using GameInterface.CoopSessionData.Messages;
using GameInterface.CoopSessionData.Save.Data;
using GameInterface.Services.Companions;
using GameInterface.Services.Companions.Data;
using GameInterface.Surrogates;
using ProtoBuf;
using System.IO;
using System.Text.Json;
using Xunit;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace Coop.Tests.GameInterface.Services.Companions;

/// <summary>
/// Companion grievances reach clients over the wire and are kept between sessions in the JSON session file.
/// </summary>
public class CompanionPlayerDataSerializationTests
{
    public CompanionPlayerDataSerializationTests()
    {
        _ = new SurrogateCollection();
    }

    [Fact]
    public void NetworkUpdateCoopSession_KeepsGrievancesAndNextGrievableTimes()
    {
        var received = RoundTrip(new NetworkUpdateCoopSession(CreateSession())).UpdatedSession.CompanionPlayerData;

        AssertMatchesCreatedSession(received);
    }

    [Fact]
    public void JsonSessionFile_KeepsGrievancesAndNextGrievableTimes()
    {
        var options = new JsonFileIO().JsonOptions;
        var json = JsonSerializer.Serialize(CreateSession(), options);

        var loaded = JsonSerializer.Deserialize<CoopSession>(json, options).CompanionPlayerData;

        AssertMatchesCreatedSession(loaded);
    }

    private static CoopSession CreateSession()
    {
        var session = CoopSession.Empty;
        var data = session.CompanionPlayerData;
        data.PlayerHeroGrievances["Hero_Player1"] = new()
        {
            ["companion_1"] = new GrievanceData(true, "companion_1", 78691296244235L, GrievanceType.NoWage, false, 2),
        };
        data.PlayerCurrentGrievanceData["Hero_Player1"] =
            new GrievanceData(true, "companion_1", 78691296244235L, GrievanceType.NoWage, false, 2);
        data.PlayerNextGrievableTimeForComplaintType["Hero_Player1"] = new()
        {
            [GrievanceType.VillageRaided] = 78691300000000L,
        };
        return session;
    }

    private static void AssertMatchesCreatedSession(CompanionPlayerData data)
    {
        AssertGrievance(data.PlayerHeroGrievances["Hero_Player1"]["companion_1"]);
        AssertGrievance(data.PlayerCurrentGrievanceData["Hero_Player1"]);
        Assert.Equal(78691300000000L, data.PlayerNextGrievableTimeForComplaintType["Hero_Player1"][GrievanceType.VillageRaided]);
    }

    private static void AssertGrievance(GrievanceData grievance)
    {
        Assert.Equal(
            (true, "companion_1", 78691296244235L, GrievanceType.NoWage, false, 2),
            (grievance.HaveGrievance, grievance.GrievingHeroId, grievance.NextGrievanceTimeTicks, grievance.TypeOfGrievance, grievance.HasBeenSettled, grievance.Count));
    }

    private static T RoundTrip<T>(T message)
    {
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, message);
        stream.Position = 0;
        return Serializer.Deserialize<T>(stream);
    }
}
