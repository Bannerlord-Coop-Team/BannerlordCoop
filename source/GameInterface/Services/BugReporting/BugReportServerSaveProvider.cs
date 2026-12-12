using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Save.Data;
using Serilog;
using System;

namespace GameInterface.Services.BugReporting;

/// <summary>Creates the server save pair attached to a diagnostic report.</summary>
public interface IBugReportServerSaveProvider
{
    bool TryCapture(out CollectedBugReportServerSave save);
}

/// <inheritdoc />
public class BugReportServerSaveProvider : IBugReportServerSaveProvider
{
    internal const string SaveName = "coop_bug_report";

    private readonly ISaveInterface saveInterface;
    private readonly ILogger logger;

    public BugReportServerSaveProvider(ISaveInterface saveInterface, ILogger logger)
    {
        if (saveInterface == null) throw new ArgumentNullException(nameof(saveInterface));
        if (logger == null) throw new ArgumentNullException(nameof(logger));
        this.saveInterface = saveInterface;
        this.logger = logger;
    }

    public bool TryCapture(out CollectedBugReportServerSave save)
    {
        save = null;
        try
        {
            var files = new SaveFileNames(SaveName);
            // GameSaved subscriber failures do not fail the campaign save, so discard the previous sidecar first.
            saveInterface.DeleteSaveFile(files.Sidecar);
            var result = saveInterface.SaveCurrentGameToFile(SaveName);
            if (!result.Success || result.Data == null || result.Data.Length == 0)
            {
                logger.Warning("The server campaign save for the diagnostic bug report could not be created");
                return false;
            }

            if (result.SidecarReadError != null)
                logger.Warning(result.SidecarReadError, "Reading the co-op session data for the diagnostic bug report failed");
            else if (!result.HasSidecar)
                logger.Warning("The co-op session data for the diagnostic bug report could not be read");

            save = new CollectedBugReportServerSave(
                files.Campaign,
                result.Data,
                result.HasSidecar ? files.Sidecar : null,
                result.HasSidecar ? result.SidecarData : null);
            return true;
        }
        catch (Exception exception)
        {
            logger.Warning(exception, "Creating the server campaign save for the diagnostic bug report failed");
            return false;
        }
    }
}
