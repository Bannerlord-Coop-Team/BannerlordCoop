using Common.Messaging;
using TaleWorlds.Localization;

namespace GameInterface.Services.GameDebug.Messages;

/// <summary>
/// Shows localized text in the message log. Local only: send <see cref="SendInformationMessage"/> over the network.
/// Safe from any thread: the handler renders the text on the game thread. Game-thread code may call
/// <c>InformationText.Show</c> directly; publish this instead where a test asserts on the message.
/// </summary>
public record ShowLocalizedInformation(TextObject Text) : ICommand;
