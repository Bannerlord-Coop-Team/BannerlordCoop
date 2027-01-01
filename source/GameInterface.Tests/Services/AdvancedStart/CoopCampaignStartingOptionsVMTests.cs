using GameInterface.Services.AdvancedStart;
using GameInterface.Tests.Services.SiegeEvents;
using System;
using Xunit;

namespace GameInterface.Tests.Services.AdvancedStart;

// Shares the collection because it swaps the process-wide game texts.
[Collection(nameof(CampaignCurrentCollection))]
public class CoopCampaignStartingOptionsVMTests : IDisposable
{
    private readonly ShippedGameTexts texts = new ShippedGameTexts();

    public void Dispose() => texts.Dispose();

    [Fact]
    public void OpenedOnOptions_BackAsksToLeaveInsteadOfShowingTheCards()
    {
        int closes = 0;

        var startingOptions = new CoopCampaignStartingOptionsVM(new SandBox.AdvancedStartOptions.AdvancedStartOptions(),
            _ => { }, () => closes++, openOnOptions: true);
        Assert.True(startingOptions.IsASOShown);
        // The Back button the way Gauntlet runs it, which would otherwise show the cards and their Default Start.
        startingOptions.ExecuteCommand(nameof(CoopCampaignStartingOptionsVM.ExecuteCancel), Array.Empty<object>());

        Assert.Equal(1, closes);
        Assert.True(startingOptions.IsASOShown);
    }
}
