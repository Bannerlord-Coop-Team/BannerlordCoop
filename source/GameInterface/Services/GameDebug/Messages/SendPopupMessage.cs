using Common.Messaging;
using TaleWorlds.Localization;

namespace GameInterface.Services.GameDebug.Messages;

public record SendPopupMessage : ICommand
{
    private readonly string text;
    private readonly TextObject textObject;

    public SendPopupMessage(string text)
    {
        this.text = text;
    }

    /// <summary>
    /// For a sender off the game thread: the text is rendered when <see cref="Text"/> is read, which the
    /// popup handler does on the game thread.
    /// </summary>
    public SendPopupMessage(TextObject text)
    {
        textObject = text;
    }

    public string Text => textObject?.ToString() ?? text;
}
