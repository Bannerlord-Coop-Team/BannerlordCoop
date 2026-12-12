using Common.Logging;
using Common.Messaging;
using GameInterface.Services.UI.Messages;
using Serilog;
using System;
using System.Diagnostics;

namespace GameInterface.Services.UI;

/// <summary>Opens menu links or records the clicks for a live test.</summary>
public interface ILinkOpener : IDisposable
{
    void Open(string url);
    string LastOpenedUrl { get; }
    int LinkOpenCount { get; }
}

/// <inheritdoc />
public sealed class LinkOpener : ILinkOpener
{
    private static readonly ILogger Logger = LogManager.GetLogger<LinkOpener>();
    private readonly IMessageBroker broker;
    private readonly bool isLiveTestRun;
    private readonly Action<string> openBrowser;

    public LinkOpener(IMessageBroker broker, bool isLiveTestRun)
        : this(broker, isLiveTestRun, url => Process.Start(url))
    {
    }

    internal LinkOpener(IMessageBroker broker, bool isLiveTestRun, Action<string> openBrowser)
    {
        this.broker = broker;
        this.isLiveTestRun = isLiveTestRun;
        this.openBrowser = openBrowser;
        broker.Subscribe<OpenLink>(HandleOpenLink);
    }

    public string LastOpenedUrl { get; private set; }
    public int LinkOpenCount { get; private set; }

    public void Dispose() => broker.Unsubscribe<OpenLink>(HandleOpenLink);

    private void HandleOpenLink(MessagePayload<OpenLink> payload) => Open(payload.What.Url);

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
