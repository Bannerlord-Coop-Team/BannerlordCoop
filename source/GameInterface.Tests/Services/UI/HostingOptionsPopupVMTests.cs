using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.HostingOptions;
using System;
using System.IO;
using Xunit;

namespace GameInterface.Tests.Services.UI;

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
        Assert.False(HostingOptionsPopupVM.IsSkipped(optionsStore));

        viewModel.DoNotShowAgain = true;
        Assert.True(HostingOptionsPopupVM.IsSkipped(optionsStore));

        viewModel.DoNotShowAgain = false;
        Assert.False(HostingOptionsPopupVM.IsSkipped(optionsStore));
    }
}
