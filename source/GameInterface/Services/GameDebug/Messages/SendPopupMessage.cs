using Coop.Api.Messaging;
using TaleWorlds.Localization;

namespace GameInterface.Services.GameDebug.Messages;

/// <summary>
/// Shows text in a popup. Safe from any thread: the handler renders the text on the game thread.
/// </summary>
public record SendPopupMessage(TextObject Text) : ICommand;
