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

    [Fact]
    public void DoNotShowAgain_IsSavedWhenToggledAndCanBeUndone()
    {
        var viewModel = new HostingOptionsPopupVM(optionsStore, () => { }, () => { });
        Assert.False(HostingOptionsPopupVM.IsSkipped(optionsStore.LoadOrDefault()));

        viewModel.DoNotShowAgain = true;
        Assert.True(HostingOptionsPopupVM.IsSkipped(optionsStore.LoadOrDefault()));

        viewModel.DoNotShowAgain = false;
        Assert.False(HostingOptionsPopupVM.IsSkipped(optionsStore.LoadOrDefault()));
    }

    [Fact]
    public void CoopOptions_KeepSkippedPopupUntilItIsTurnedBackOn()
    {
        new HostingOptionsPopupVM(optionsStore, () => { }, () => { }).DoNotShowAgain = true;
        using var messageBroker = new MessageBroker();
        var viewModel = CoopOptionsVMTestFactory.Create(optionsStore, messageBroker);
        var uiSection = Assert.IsType<UISection>(Assert.Single(viewModel.UITab.Sections));

        uiSection.Chat.ShowChat = false;
        viewModel.ActionApply();
        Assert.True(HostingOptionsPopupVM.IsSkipped(optionsStore.LoadOrDefault()));

        uiSection.Hosting.ShowPopup = true;
        viewModel.ActionApply();
        Assert.False(HostingOptionsPopupVM.IsSkipped(optionsStore.LoadOrDefault()));
    }
}
