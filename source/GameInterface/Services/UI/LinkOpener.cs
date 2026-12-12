using Common.Logging;
using Serilog;
using System;
using System.Diagnostics;

namespace GameInterface.Services.UI;

/// <summary>Opens menu links or records the clicks for a live test.</summary>
public interface ILinkOpener
{
    void Open(string url);
    string LastOpenedUrl { get; }
    int LinkOpenCount { get; }
}

/// <inheritdoc />
public sealed class LinkOpener : ILinkOpener
{
    private static readonly ILogger Logger = LogManager.GetLogger<LinkOpener>();
    private readonly bool isLiveTestRun;
    private readonly Action<string> openBrowser;

    public LinkOpener(bool isLiveTestRun)
        : this(isLiveTestRun, url => Process.Start(url))
    {
    }

    internal LinkOpener(bool isLiveTestRun, Action<string> openBrowser)
    {
        this.isLiveTestRun = isLiveTestRun;
        this.openBrowser = openBrowser;
    }

    public string LastOpenedUrl { get; private set; }
    public int LinkOpenCount { get; private set; }

    public void Open(string url)
    {
        if (isLiveTestRun)
        {
            LastOpenedUrl = url;
            LinkOpenCount++;
            Logger.Information("[LiveTest] Captured link {Url}", url);
            return;
        }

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
