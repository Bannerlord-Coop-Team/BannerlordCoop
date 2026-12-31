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
    private volatile TextInquiryData pending;
    private JoinIntent pendingIntent;

    public SessionPasswordInquiry(Action<TextInquiryData> showInquiry)
    {
        this.showInquiry = showInquiry;
    }

    // Starting a client or host invalidates callbacks from the previous menu.
    public void Invalidate() => pending = null;

    public void Show(JoinIntent intent, TextObject prompt, Action<string> join, Action cancel = null)
    {
        // An incoming Steam invite can supersede a Direct prompt before a new client starts.
        if (pending != null && pendingIntent == intent) return;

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
