using GameInterface.Services.AdvancedStart;
using Xunit;

namespace GameInterface.Tests.Services.AdvancedStart;

public class CoopSiblingsModifierTests
{
    [Theory]
    // A player weaker than the template: half of 60 points out of 300.
    [InlineData(60, 300, 0.1f)]
    // A player so strong that their share would pass the template's own skills.
    [InlineData(900, 300, 1f)]
    // A template with no skills.
    [InlineData(60, 0, 0f)]
    public void SkillScale_GivesAShareOfThePlayersTotal_UpToTheTemplatesOwnSkills(int playerTotal, int templateTotal, float scale)
    {
        Assert.Equal(scale, CoopSiblingsModifier.SkillScale(playerTotal, templateTotal, share: 0.5f), precision: 3);
    }
}
