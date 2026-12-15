using Common;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Localization;

/// <summary>
/// Shows localized text in the message log. Safe from any thread: the text renders on the game thread.
/// </summary>
public static class InformationText
{
    public static void Show(TextObject text) =>
        GameThread.RunSafe(
            () => InformationManager.DisplayMessage(new InformationMessage(text.ToString())),
            context: nameof(InformationText));
}
