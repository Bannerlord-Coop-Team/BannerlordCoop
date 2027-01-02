using GameInterface.Localization;
using GameInterface.Services.UI;
using System;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace Coop.Core.Common.Session;

/// <summary>Shares one password inquiry between Direct joins and Steam lobbies across session changes.</summary>
internal sealed class SessionPasswordInquiry
{
    private readonly Action<TextInquiryData> showInquiry;
    private readonly Action hideInquiry;
    private volatile TextInquiryData pending;
    private JoinIntent pendingIntent;

    public SessionPasswordInquiry(Action<TextInquiryData> showInquiry, Action hideInquiry)
    {
        this.showInquiry = showInquiry;
        this.hideInquiry = hideInquiry;
    }

    // Starting a client or host ends the previous menu's prompt, otherwise it stays up with dead buttons.
    public void Invalidate()
    {
        if (pending == null) return;

        pending = null;
        hideInquiry();
    }

    public void Show(JoinIntent intent, TextObject prompt, Action<string> join, Action cancel = null)
    {
        // Keep the open prompt for a repeated request of the same kind.
        if (pending != null && pendingIntent == intent) return;

        // An incoming Steam invite can supersede a Direct prompt before a new client starts.
        Invalidate();

        TextInquiryData inquiry = null;
        inquiry = new TextInquiryData(
            CoopMenuTexts.ServerPasswordTitle.ToString(),
            prompt.ToString(),
            true,
            true,
            SharedTexts.Join.ToString(),
            SharedTexts.Cancel.ToString(),
            password =>
            {
                if (pending != inquiry) return;
                pending = null;
                join(password ?? string.Empty);
            },
            () =>
            {
                if (pending != inquiry) return;
                pending = null;
                cancel?.Invoke();
            },
            shouldInputBeObfuscated: true,
            textCondition: PasswordInputValidator.ValidatePasswordInput);
        pendingIntent = intent;
        pending = inquiry;
        showInquiry(inquiry);
    }
}
