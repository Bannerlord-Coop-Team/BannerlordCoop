using Common;
using Coop.Api.Messaging;
using GameInterface.Localization;
using GameInterface.Services.GameDebug.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.GauntletUI;
using TaleWorlds.ScreenSystem;
using TaleWorlds.Localization;

namespace GameInterface.Services.GameDebug.Handlers;

/// <summary>
/// Shows popup messages once the popup host is ready
/// </summary>
internal class PopupMessageHandler : IHandler
{
    private static readonly TimeSpan PopupHostReadyTimeout = TimeSpan.FromSeconds(30);

    private readonly IMessageBroker messageBroker;
    private readonly Action<Action> enqueue;
    private readonly Func<bool> isPopupHostReady;
    private readonly Func<DateTime> utcNow;
    private readonly Action<string> showPopup;

    public PopupMessageHandler(IMessageBroker messageBroker)
        : this(
            messageBroker,
            EnqueueOutsideSession,
            () => IsPopupHostReady(GameStateManager.Current?.ActiveState, ScreenManager._screenList),
            () => DateTime.UtcNow,
            ShowPopup)
    {
    }

    internal PopupMessageHandler(IMessageBroker messageBroker, Action<string> showPopup)
        : this(
            messageBroker,
            EnqueueOutsideSession,
            () => true,
            () => DateTime.UtcNow,
            showPopup)
    {
    }

    internal PopupMessageHandler(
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

        messageBroker.Subscribe<SendPopupMessage>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<SendPopupMessage>(Handle);
    }

    private void Handle(MessagePayload<SendPopupMessage> payload)
    {
        EnqueuePopup(payload.What.Text, utcNow().Add(PopupHostReadyTimeout));
    }

    private void EnqueuePopup(TextObject text, DateTime deadlineUtc)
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

            showPopup(text.ToString());
        });
    }

    // A popup usually explains why the session ended, so the teardown that cancels the session must not drop it.
    private static void EnqueueOutsideSession(Action action)
    {
        using (GameThread.ActivateCancellation(CancellationToken.None))
        {
            GameThread.EnqueueSafe(action, context: nameof(PopupMessageHandler));
        }
    }

    internal static bool IsPopupHostReady(TaleWorlds.Core.GameState activeState, IEnumerable<ScreenBase> screens)
    {
        if (activeState is not InitialState) return true;
        // Menus such as the join menu are pushed over the main menu, so look for it anywhere in the stack
        return screens.Any(screen => screen is GauntletInitialScreen);
    }

    internal static void ShowPopup(string text)
    {
        string title = new TextObject("{=str_coop_notice_title}Notice").ToString();
        string ok = SharedTexts.Ok.ToString();
        var inquiry = new InquiryData(title, text,
            isAffirmativeOptionShown: true,
            affirmativeText: ok,
            affirmativeAction: null,
            isNegativeOptionShown: false,
            negativeText: string.Empty,
            negativeAction: null);
        InformationManager.ShowInquiry(inquiry);
    }
}
