using Coop.Api.Messaging;
using TaleWorlds.Localization;

namespace Coop.Core.Common.Services.Connection.Messages;

/// <summary>
/// Event signifying that the Coop Mode (module) should end
/// </summary>
public record EndCoopMode : ICommand
{
    internal TextObject? PasswordPrompt { get; set; }
}

/// <summary>
/// Event signifying that the Coop Mode (module) has been disposed
/// </summary>
public record CoopModeEnded : IEvent
{
}