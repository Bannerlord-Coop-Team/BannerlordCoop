using GameInterface.Services.UI.Patches;
using Xunit;

namespace GameInterface.Tests.Services.UI;

/// <summary>Checks which main menu actions require a restart after co-op.</summary>
public class SinglePlayerMenuPatchTests
{
    [Theory]
    [InlineData("ContinueCampaign", true)]
    [InlineData("CampaignResumeGame", true)]
    [InlineData("StoryModeNewGame", true)]
    [InlineData("SandBoxNewGame", true)]
    [InlineData("CoOp Campaign", false)]
    [InlineData("Join Coop Game", false)]
    [InlineData("CustomBattle", false)]
    public void OnlySinglePlayerCampaignActionsRequireRestartAfterCoop(string optionId, bool requiresRestart)
    {
        Assert.False(SinglePlayerMenuPatch.ShouldBlock(optionId, coopPatchesInstalled: false));
        Assert.Equal(requiresRestart, SinglePlayerMenuPatch.ShouldBlock(optionId, coopPatchesInstalled: true));
    }
}
