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
    private readonly Action<string> openBrowser;

    public LinkOpener()
        : this(url => Process.Start(url))
    {
    }

    internal LinkOpener(Action<string> openBrowser)
    {
        this.openBrowser = openBrowser;
    }

    public void Open(string url)
    {
        try
        {
            openBrowser(url);
        }
        catch (Exception exception)
        {
            Logger.Warning(exception, "Could not open menu link {Url}", url);
        }
    }
}
