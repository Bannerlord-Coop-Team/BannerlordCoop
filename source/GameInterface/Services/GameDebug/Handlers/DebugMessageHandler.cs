using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.UI;
using Serilog;
using System;
using System.Threading;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.GauntletUI;
using TaleWorlds.ScreenSystem;

namespace GameInterface.Services.GameDebug.Handlers;

/// <summary>
/// Handler for managing debug messages
/// </summary>
internal class DebugMessageHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<DebugMessageHandler>();
    private static readonly TimeSpan PopupHostReadyTimeout = TimeSpan.FromSeconds(30);

    private readonly IMessageBroker messageBroker;
    private readonly Action<Action> enqueue;
    private readonly Func<bool> isPopupHostReady;
    private readonly Func<DateTime> utcNow;
    private readonly Action<string> showPopup;

    public DebugMessageHandler(IMessageBroker messageBroker)
        : this(
            messageBroker,
            EnqueueOutsideSession,
            () => IsPopupHostReady(GameStateManager.Current?.ActiveState, ScreenManager.TopScreen),
            () => DateTime.UtcNow,
            ShowPopup)
    {
    }

    internal DebugMessageHandler(IMessageBroker messageBroker, Action<string> showPopup)
        : this(
            messageBroker,
            EnqueueOutsideSession,
            () => true,
            () => DateTime.UtcNow,
            showPopup)
    {
    }

    internal DebugMessageHandler(
        IMessageBroker messageBroker,
        Action<Action> enqueue,
        Func<bool> isPopupHostReady,
        Func<DateTime> utcNow,
        Action<string> showPopup)
    {
        this.messageBroker = messageBroker;
        this.enqueue = enqueue;
        this.isPopupHostReady = isPopupHostReady;
        this.utcNow = utcNow;
        this.showPopup = showPopup;

        messageBroker.Subscribe<SendInformationMessage>(Handle);
        messageBroker.Subscribe<SendPopupMessage>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<SendInformationMessage>(Handle);
        messageBroker.Unsubscribe<SendPopupMessage>(Handle);
    }

    private void Handle(MessagePayload<SendInformationMessage> payload)
    {
        var text = payload.What.Text;
        // DisplayMessage touches UI, so run it on the main thread. No campaign guard: these
        // messages also fire outside a loaded campaign (connecting, disconnected, etc.).
        GameThread.Run(() =>
        {
            try
            {
                InformationManager.DisplayMessage(new InformationMessage(text));
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to display information message");
            }
        });
    }

    private void Handle(MessagePayload<SendPopupMessage> payload)
    {
        var text = payload.What.Text;
        EnqueuePopup(text, utcNow().Add(PopupHostReadyTimeout));
    }

    private void EnqueuePopup(string text, DateTime deadlineUtc)
    {
        // InitialState.OnActivate precedes completion of GauntletInitialScreen.OnInitialize, so
        // wait for the real screen to avoid later transition work dismissing the popup. Use
        // elapsed time because uncapped/no-focus transitions can drain hundreds of frames before
        // readiness; the deadline also prevents a headless context retaining the closure forever.
        enqueue(() =>
        {
            if (utcNow() < deadlineUtc && !isPopupHostReady())
            {
                EnqueuePopup(text, deadlineUtc);
                return;
            }

            showPopup(text);
        });
    }

    // A popup usually explains why the session ended, so the teardown that cancels the session must not drop it.
    private static void EnqueueOutsideSession(Action action)
    {
        using (GameThread.ActivateCancellation(CancellationToken.None))
        {
            GameThread.EnqueueSafe(action, context: nameof(DebugMessageHandler));
        }
    }

    internal static bool IsPopupHostReady(TaleWorlds.Core.GameState activeState, ScreenBase topScreen)
    {
        if (activeState is not InitialState) return true;
        // A refused join leaves the player on the join menu over the main menu, so show the reason there
        return topScreen is CoopConnectionUI or GauntletInitialScreen;
    }

    private static void ShowPopup(string text)
    {
        try
        {
            var inquiry = new InquiryData("Notice", text,
                isAffirmativeOptionShown: true,
                affirmativeText: "Ok",
                affirmativeAction: null,
                isNegativeOptionShown: false,
                negativeText: string.Empty,
                negativeAction: null);
            InformationManager.ShowInquiry(inquiry);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Failed to show popup message");
        }
    }
}
