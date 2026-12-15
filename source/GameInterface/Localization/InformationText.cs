using System;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Localization;

/// <summary>
/// Shows localized text in the message log. Call on the game thread.
/// </summary>
public static class InformationText
{
    // Swappable so tests can capture the rendered text.
    internal static Action<string> Display = rendered => InformationManager.DisplayMessage(new InformationMessage(rendered));

    public static void Show(TextObject text)
    {
        string rendered = text.ToString();
        Display(rendered);
    }
}
