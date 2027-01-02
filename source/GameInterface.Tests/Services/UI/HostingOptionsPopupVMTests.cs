using Common.Messaging;
using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.CoopOptions.Providers.UITab;
using GameInterface.Services.UI.HostingOptions;
using System;
using System.IO;
using Xunit;

namespace GameInterface.Tests.Services.UI;

[Collection(nameof(ViewModelCacheCollection))]
public class HostingOptionsPopupVMTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly CoopOptionsStore optionsStore;

    public HostingOptionsPopupVMTests()
    {
        optionsStore = new CoopOptionsStore(Path.Combine(directory, "coop_options.json"));
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DoNotShowAgain_IsSavedOnlyWhenHostingInGame(bool doNotShowAgain)
    {
        var viewModel = new HostingOptionsPopupVM(optionsStore, () => { }, () => { });

        viewModel.DoNotShowAgain = doNotShowAgain;
        viewModel.ActionBack();
        Assert.False(HostingOptionsPreference.IsSkipped(optionsStore.LoadOrDefault()));

        viewModel.ActionHostInGame();
        Assert.Equal(doNotShowAgain, HostingOptionsPreference.IsSkipped(optionsStore.LoadOrDefault()));
    }

    [Fact]
    public void CoopOptions_KeepSkippedPopupUntilItIsTurnedBackOn()
    {
        new HostingOptionsPopupVM(optionsStore, () => { }, () => { }) { DoNotShowAgain = true }.ActionHostInGame();
        using var messageBroker = new MessageBroker();
        var viewModel = CoopOptionsVMTestFactory.Create(optionsStore, messageBroker);
        var uiSection = Assert.IsType<UISection>(Assert.Single(viewModel.UITab.Sections));

        uiSection.Chat.ShowChat = false;
        viewModel.ActionApply();
        Assert.True(HostingOptionsPreference.IsSkipped(optionsStore.LoadOrDefault()));

        uiSection.Hosting.ShowPopup = true;
        viewModel.ActionApply();
        Assert.False(HostingOptionsPreference.IsSkipped(optionsStore.LoadOrDefault()));
    }
}
