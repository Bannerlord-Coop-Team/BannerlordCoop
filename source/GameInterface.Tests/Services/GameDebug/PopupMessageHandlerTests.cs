using Common;
using Common.Messaging;
using GameInterface.Services.GameDebug.Handlers;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.UI;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.GauntletUI;
using TaleWorlds.ScreenSystem;
using Xunit;

namespace GameInterface.Tests.Services.GameDebug;

public class PopupMessageHandlerTests
{
    static PopupMessageHandlerTests()
    {
        RuntimeHelpers.RunModuleConstructor(typeof(Coop.Tests.Mocks.TestNetwork).Module.ModuleHandle);
    }

    [Fact]
    public void SendPopupMessage_WhenPublishedOnGameThread_RunsAfterCurrentTeardownStack()
    {
        using var shown = new ManualResetEventSlim(false);
        using var messageBroker = new MessageBroker();
        using var handler = new PopupMessageHandler(messageBroker, _ => shown.Set());
        bool ranInline = true;

        GameThread.Run(() =>
        {
            messageBroker.Publish(this, new SendPopupMessage(new TextObject("connection timed out")));
            ranInline = shown.IsSet;
        }, blocking: true);

        Assert.False(ranInline);
        Assert.True(shown.Wait(TimeSpan.FromSeconds(5)), "the deferred popup was not drained");
    }

    [Fact]
    public void SendPopupMessage_StillShowsWhenItsSessionEndsBeforeTheNextFrame()
    {
        using var shown = new ManualResetEventSlim(false);
        using var tornDown = new ManualResetEventSlim(false);
        using var messageBroker = new MessageBroker();
        using var handler = new PopupMessageHandler(messageBroker, _ => shown.Set());
        using var session = new CancellationTokenSource();

        // A refused join publishes the popup and then runs the teardown that cancels the session.
        using (GameThread.ActivateCancellation(session.Token))
        {
            GameThread.Run(() =>
            {
                messageBroker.Publish(this, new SendPopupMessage(new TextObject("The server is restarting.")));
                session.Cancel();
                tornDown.Set();
            });
        }

        Assert.True(tornDown.Wait(TimeSpan.FromSeconds(5)), "the teardown action did not run");
        Assert.True(shown.Wait(TimeSpan.FromSeconds(5)), "the teardown dropped the popup");
    }

    [Fact]
    public void SendPopupMessage_WaitsUntilTheMainMenuScreenCanHostTheInquiry()
    {
        using var messageBroker = new MessageBroker();
        var queued = new Queue<Action>();
        var shown = new List<string>();
        bool popupHostReady = false;
        DateTime now = new(2026, 7, 24, 0, 0, 0, DateTimeKind.Utc);
        var handler = new PopupMessageHandler(
            messageBroker,
            queued.Enqueue,
            () => popupHostReady,
            () => now,
            shown.Add);

        // Changed after publish: the popup must render when the game thread shows it.
        TextObject text = new TextObject("connection timed out after {ATTEMPTS} attempts").SetTextVariable("ATTEMPTS", 1);
        messageBroker.Publish(this, new SendPopupMessage(text));
        text.SetTextVariable("ATTEMPTS", 2);
        handler.Dispose();

        Assert.Single(queued);
        Assert.Empty(shown);

        queued.Dequeue().Invoke();

        Assert.Single(queued);
        Assert.Empty(shown);

        popupHostReady = true;
        queued.Dequeue().Invoke();

        Assert.Empty(queued);
        Assert.Equal(new[] { "connection timed out after 2 attempts" }, shown);
    }

    [Fact]
    public void SendPopupMessage_UsesElapsedTimeInsteadOfFrameCountForTheHeadlessFallback()
    {
        using var messageBroker = new MessageBroker();
        var queued = new Queue<Action>();
        var shown = new List<string>();
        DateTime now = new(2026, 7, 24, 0, 0, 0, DateTimeKind.Utc);
        using var handler = new PopupMessageHandler(
            messageBroker,
            queued.Enqueue,
            () => false,
            () => now,
            shown.Add);

        messageBroker.Publish(this, new SendPopupMessage(new TextObject("server stopped")));

        for (int drained = 0; drained < 200; drained++)
        {
            Assert.Single(queued);
            queued.Dequeue().Invoke();
        }

        Assert.Single(queued);
        Assert.Empty(shown);

        now = now.AddSeconds(30);
        queued.Dequeue().Invoke();

        Assert.Empty(queued);
        Assert.Equal(new[] { "server stopped" }, shown);
    }

    [Fact]
    public void IsPopupHostReady_OnTheJoinMenu_ShowsTheRefusalReason()
    {
        var mainMenu = new InitialState();
        var screens = new ScreenBase[] { new GauntletInitialScreen(mainMenu), new CoopConnectionUI() };

        Assert.True(PopupMessageHandler.IsPopupHostReady(mainMenu, screens));
    }

    [Fact]
    public void IsPopupHostReady_BeforeTheMainMenuScreenIsUp_KeepsWaiting()
    {
        Assert.False(PopupMessageHandler.IsPopupHostReady(new InitialState(), new ScreenBase[] { new OtherScreen() }));
    }

    private sealed class OtherScreen : ScreenBase
    {
    }
}
