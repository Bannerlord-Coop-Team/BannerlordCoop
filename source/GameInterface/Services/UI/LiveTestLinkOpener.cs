#if DEBUG
using Common.Logging;
using Serilog;

namespace GameInterface.Services.UI;

/// <summary>Reports menu link clicks captured during a live test.</summary>
public interface ILiveTestLinkCapture
{
    string LastOpenedUrl { get; }
    int LinkOpenCount { get; }
}

/// <summary>Records menu link clicks without launching a browser.</summary>
internal sealed class LiveTestLinkOpener : ILinkOpener, ILiveTestLinkCapture
{
    private static readonly ILogger Logger = LogManager.GetLogger<LiveTestLinkOpener>();

    public string LastOpenedUrl { get; private set; }
    public int LinkOpenCount { get; private set; }

    public void Open(string url)
    {
        LastOpenedUrl = url;
        LinkOpenCount++;
        Logger.Information("[LiveTest] Captured link {Url}", url);
    }
}
#endif
