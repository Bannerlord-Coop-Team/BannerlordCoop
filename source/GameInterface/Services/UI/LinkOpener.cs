using Common.Logging;
using Serilog;
using System;
using System.Diagnostics;

namespace GameInterface.Services.UI;

/// <summary>Handles requests to open menu links.</summary>
public interface ILinkOpener
{
    void Open(string url);
}

/// <inheritdoc />
public sealed class LinkOpener : ILinkOpener
{
    private static readonly ILogger Logger = LogManager.GetLogger<LinkOpener>();

    public void Open(string url)
    {
        try
        {
            Process.Start(url);
        }
        catch (Exception exception)
        {
            Logger.Warning(exception, "Could not open menu link {Url}", url);
        }
    }
}
