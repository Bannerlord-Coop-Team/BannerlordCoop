using GameInterface.Localization;
using GameInterface.Services.UI;
using System;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace Coop.Core.Common.Session;

/// <summary>Shares one password inquiry between Direct joins and Steam lobbies across session changes.</summary>
internal sealed class SessionPasswordInquiry
{
    private volatile TextInquiryData pending;

    // Starting a client or host invalidates callbacks from the previous menu.
    public void Invalidate() => pending = null;

    public void Show(TextObject prompt, Action<string> join, Action cancel = null)
    {
        if (pending != null) return;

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
        pending = inquiry;
        InformationManager.ShowTextInquiry(inquiry);
    }
}
