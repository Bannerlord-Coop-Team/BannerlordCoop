using GameInterface.Services.BugReporting;
using GameInterface.Services.Heroes.Interfaces;
using Moq;
using Serilog;
using System.IO;
using Xunit;

namespace GameInterface.Tests.Services.BugReporting;

public class BugReportServerSaveProviderTests
{
    [Fact]
    public void TryCapture_SidecarReadThrows_ReturnsCampaignSave()
    {
        var campaignData = new byte[] { 1, 2, 3 };
        var error = new IOException("Sidecar is locked");
        var saveInterface = new Mock<ISaveInterface>();
        saveInterface.Setup(value => value.SaveCurrentGameToFile(BugReportServerSaveProvider.SaveName))
            .Returns(new SaveResults(true, campaignData, "campaign-id", null, error));
        var logger = new Mock<ILogger>();
        var provider = new BugReportServerSaveProvider(saveInterface.Object, logger.Object);

        var captured = provider.TryCapture(out var save);

        Assert.True(captured);
        Assert.Equal("coop_bug_report.sav", save.FileName);
        Assert.Equal(campaignData, save.Data);
        Assert.Null(save.SidecarFileName);
        Assert.Null(save.SidecarData);
        logger.Verify(value => value.Warning(error, It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public void TryCapture_PreviousSidecarCannotBeDeleted_ReturnsFailure()
    {
        var saveInterface = new Mock<ISaveInterface>();
        saveInterface.Setup(value => value.SaveCurrentGameToFile(BugReportServerSaveProvider.SaveName))
            .Throws(new IOException("Sidecar is locked"));
        var provider = new BugReportServerSaveProvider(saveInterface.Object, Mock.Of<ILogger>());

        var captured = provider.TryCapture(out var save);

        Assert.False(captured);
        Assert.Null(save);
    }
}
