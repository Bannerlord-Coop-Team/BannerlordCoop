using Common;
using Common.Messaging;
using Coop.Core.Common.Services.Connection.Messages;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.UI.Interfaces;
using System.Threading;
using TaleWorlds.Localization;

namespace Coop.Core.Common;

/// <summary>
/// Finalizer for the Coop Module by sending finalizing events
/// </summary>
public interface ICoopFinalizer
{
    void Finalize(string closeText);

    /// <summary>
    /// Like <see cref="Finalize(string)"/>, for a caller off the game thread: the popup renders the text there.
    /// </summary>
    void Finalize(TextObject closeText);

    /// <summary>
    /// Makes every finalize in this session whose teardown has not run yet, including one queued after its hide timed out,
    /// show <paramref name="closeText"/> once instead of its own text.
    /// </summary>
    void SetCloseText(string closeText);

    /// <inheritdoc cref="SetCloseText(string)"/>
    void SetCloseText(TextObject closeText);

    /// <summary>
    /// Shows the <see cref="SetCloseText"/> text once for a session that ended without a <see cref="Finalize"/> showing it.
    /// </summary>
    void ShowCloseText();
}

/// <inheritdoc cref="ICoopFinalizer"/>
public class CoopFinalizer : ICoopFinalizer
{
    private readonly IMessageBroker messageBroker;
    private readonly ILoadingInterface loadingInterface;
    // Set on the network thread and read by a finalize on the game thread.
    private volatile SendPopupMessage closeTextOverride;
    // Set when a finalize or ShowCloseText reaches its popup, so the SetCloseText text shows only once.
    private int closeTextShown;

    public CoopFinalizer(IMessageBroker messageBroker, ILoadingInterface loadingInterface)
    {
        this.messageBroker = messageBroker;
        this.loadingInterface = loadingInterface;
    }

    public void SetCloseText(string closeText)
    {
        closeTextOverride = ToPopup(closeText);
    }

    public void SetCloseText(TextObject closeText)
    {
        closeTextOverride = ToPopup(closeText);
    }

    public void ShowCloseText()
    {
        if (Interlocked.Exchange(ref closeTextShown, 1) != 0) return;

        SendPopupMessage closeText = closeTextOverride;
        if (closeText != null)
        {
            messageBroker.Publish(this, closeText);
        }
    }

    /// <summary>
    /// Sends relevant events to end the coop mod
    /// </summary>
    /// <param name="closeText">Text for ending notification pop-up message</param>
    public void Finalize(string closeText = null) => Finalize(ToPopup(closeText));

    public void Finalize(TextObject closeText) => Finalize(ToPopup(closeText));

    private void Finalize(SendPopupMessage closeText)
    {
        // A join/load flow may have force-shown the global loading window (ILoadingInterface keeps
        // it up across state transitions via the static LoadingWindowPatches.ForceLoadingWindow
        // flag, which even blocks native disables and survives the container teardown below).
        // Coop ending must always release it, or a pre-campaign teardown — e.g. a client whose
        // module validation was denied — leaves the player stuck on the loading screen forever,
        // with the pop-up explaining why hidden behind it. No-op when no loading window exists
        // (headless server).
        //
        // HideLoadingScreen disables the native Gauntlet loading window, so it must run on the game
        // thread. Finalize is reached from the network poller thread as well (a client state's
        // message handler denying validation runs there), so marshal it. Blocking so the screen is
        // down before the teardown messages below, and inline (no marshal) when already on the game
        // thread — e.g. the validation-timeout path.
        GameThread.RunCleanupSafe(loadingInterface.HideLoadingScreen, then: () => EndCoop(closeText));
    }

    private static SendPopupMessage ToPopup(string closeText) =>
        string.IsNullOrEmpty(closeText) ? null : new SendPopupMessage(closeText);

    private static SendPopupMessage ToPopup(TextObject closeText) =>
        closeText == null ? null : new SendPopupMessage(closeText);

    private void EndCoop(SendPopupMessage closeText)
    {
        // Read here rather than when Finalize starts, so a SetCloseText that arrives while a timed-out hide
        // waits in the queue still wins.
        SendPopupMessage overrideText = closeTextOverride;
        closeText = overrideText ?? closeText;

        // After the hide above, whose marshal throws once the session is cancelled, and before EndCoopMode,
        // whose teardown can wake a caller that shows the close text itself.
        bool firstToShow = Interlocked.Exchange(ref closeTextShown, 1) == 0;

        // Only show pop-up with valid message, and the SetCloseText text only once
        if (closeText != null && (overrideText == null || firstToShow))
        {
            messageBroker.Publish(this, closeText);
        }

        messageBroker.Publish(this, new EndCoopMode());
    }
}
