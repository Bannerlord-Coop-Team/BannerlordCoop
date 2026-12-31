using Coop.Api.Messaging;
using GameInterface.Services.UI.Messages;
using System.Net;
using TaleWorlds.Localization;

namespace Coop.Core.Common.Services.Connection.Messages;

/// <summary>
/// Event signifying that the Coop Mode (module) should end
/// </summary>
public record EndCoopMode : ICommand
{
    internal DirectJoinRetry? PasswordRetry { get; set; }
}

/// <summary>The rejected Direct join's destination and prompt, without its password.</summary>
internal sealed class DirectJoinRetry
{
    private readonly IPAddress address;
    private readonly int port;
    private readonly bool enableSteamInvites;
    public TextObject Prompt { get; }

    public DirectJoinRetry(IPAddress address, int port, bool enableSteamInvites, TextObject prompt)
    {
        this.address = address;
        this.port = port;
        this.enableSteamInvites = enableSteamInvites;
        Prompt = prompt;
    }

    public AttemptJoin WithPassword(string password) => new AttemptJoin(address, port, password, enableSteamInvites);
}

/// <summary>
/// Event signifying that the Coop Mode (module) has been disposed
/// </summary>
public record CoopModeEnded : IEvent
{
}