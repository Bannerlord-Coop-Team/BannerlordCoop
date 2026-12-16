using Common;
using System.IO;
using System.Runtime.CompilerServices;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Localization;

/// <summary>
/// Shows localized text in the message log. Safe from any thread: the text renders on the game thread.
/// </summary>
public static class InformationText
{
    // The caller is captured here because the queued action's stack trace no longer names it.
    public static void Show(TextObject text, [CallerFilePath] string callerFile = "", [CallerMemberName] string callerMember = "") =>
        GameThread.RunSafe(
            () => InformationManager.DisplayMessage(new InformationMessage(text.ToString())),
            context: $"{nameof(InformationText)} from {Path.GetFileNameWithoutExtension(callerFile)}.{callerMember}");
}
