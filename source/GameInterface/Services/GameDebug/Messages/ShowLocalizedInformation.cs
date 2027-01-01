using Coop.Api.Messaging;
using TaleWorlds.Localization;

namespace GameInterface.Services.GameDebug.Messages;

/// <summary>
/// The broker form of <c>InformationText.Show</c>, for code whose tests read the broker. Local only: send
/// <see cref="SendInformationMessage"/> over the network. The handler renders the text on the game thread.
/// </summary>
public record ShowLocalizedInformation(TextObject Text) : ICommand;
