using GameInterface.Services.Issues.Quests.FamilyFeud;
using GameInterface.Services.Issues.Quests.FamilyFeud.Patches;
using System.Runtime.CompilerServices;
using Xunit;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;
using static GameInterface.Services.Issues.Quests.FamilyFeud.FamilyFeudBranch;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Cover simultaneous flags before the owner sends one ending to the server.</summary>
public class FamilyFeudFinalizationProofStrategyTests
{
    [Theory]
    [InlineData(true, true, true, true, false, (byte)OwnerKnockedOut)]
    [InlineData(false, true, false, true, true, (byte)CulpritDied)]
    [InlineData(false, true, true, false, true, (byte)CulpritBetrayed)]
    [InlineData(false, false, true, false, true, (byte)Success)]
    [InlineData(false, false, false, true, false, (byte)Success)]
    [InlineData(false, false, false, false, false, (byte)None)]
    public void MissionEndRespectsVanillaPrecedence(bool ownerKnockedOut, bool culpritDied, bool betrayed,
        bool persuaded, bool notableKnockedDown, byte expected)
    {
        var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
        quest._isCulpritDiedInMissionFight = culpritDied;
        quest._playerBetrayedCulprit = betrayed;
        quest._persuationInDoneAndSuccessfull = persuaded;
        quest._isNotableKnockedDownInMissionFight = notableKnockedDown;

        Assert.Equal((FamilyFeudBranch)expected, FamilyFeudBranchPatches.EndingOf(quest, ownerKnockedOut));
    }
}
