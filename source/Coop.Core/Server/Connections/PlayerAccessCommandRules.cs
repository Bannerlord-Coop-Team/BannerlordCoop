using Coop.Api.Commands;
using Coop.Core.Common.Network;
using System;

namespace Coop.Core.Server.Connections;

/// <summary>What the coop.access and coop.server.kick commands share: the list name, the reason limit and the reply
/// to a list change.</summary>
public interface IPlayerAccessCommandRules
{
    /// <summary>Reads blacklist or whitelist in any case. False for any other value.</summary>
    bool TryParseList(string value, out PlayerAccessList list);

    /// <summary>The failed reply to a list name <see cref="TryParseList"/> didn't read.</summary>
    CoopCommandResult UnknownList(string value);

    string ListName(PlayerAccessList list);

    /// <summary>A failed reply when <paramref name="reason"/> is longer than
    /// <see cref="DisconnectReasons.MaxDetailLength"/>, else null.</summary>
    CoopCommandResult? RefuseLongReason(string? reason);

    /// <summary>The reply to an add or remove, <paramref name="done"/> or <paramref name="already"/> when it worked.
    /// </summary>
    CoopCommandResult Describe(
        PlayerAccessChange change, PlayerAccessList list, string controllerId, string done, string already);
}

/// <inheritdoc cref="IPlayerAccessCommandRules"/>
internal sealed class PlayerAccessCommandRules : IPlayerAccessCommandRules
{
    public bool TryParseList(string value, out PlayerAccessList list)
    {
        switch (value.ToLowerInvariant())
        {
            case "blacklist":
                list = PlayerAccessList.Blacklist;
                return true;
            case "whitelist":
                list = PlayerAccessList.Whitelist;
                return true;
            default:
                list = default;
                return false;
        }
    }

    public CoopCommandResult UnknownList(string value) =>
        CoopCommandResult.Fail($"Unknown list '{value}'. Use blacklist or whitelist.");

    public string ListName(PlayerAccessList list) => list == PlayerAccessList.Blacklist ? "blacklist" : "whitelist";

    // Longer than the server sends with its code, so it is refused rather than cut.
    public CoopCommandResult? RefuseLongReason(string? reason) =>
        reason != null && reason.Length > DisconnectReasons.MaxDetailLength
            ? CoopCommandResult.Fail($"A reason can be at most {DisconnectReasons.MaxDetailLength} characters.")
            : null;

    public CoopCommandResult Describe(
        PlayerAccessChange change,
        PlayerAccessList list,
        string controllerId,
        string done,
        string already)
    {
        switch (change)
        {
            case PlayerAccessChange.Changed:
                return CoopCommandResult.Ok(done);
            case PlayerAccessChange.Unchanged:
                return CoopCommandResult.Ok(already);
            case PlayerAccessChange.InvalidId:
                return CoopCommandResult.Fail($"'{controllerId}' is not a controller id.");
            case PlayerAccessChange.Failed:
                return CoopCommandResult.Fail($"The {ListName(list)} file could not be read or saved. The server log says why.");
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "Not a player access change");
        }
    }
}
