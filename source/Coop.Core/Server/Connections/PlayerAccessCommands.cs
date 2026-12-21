using Common.Network;
using Coop.Api.Commands;
using Coop.Core.Common.Network;
using GameInterface.Services.Players;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Coop.Core.Server.Connections;

/// <summary>Server console commands that show and change the player blacklist and whitelist, and kick a player.</summary>
public static class PlayerAccessCommands
{
    private const string Prefix = "coop.access";

    private static readonly IExpectedArgs ListArg =
        new ExpectedArgs("list", "blacklist or whitelist.", isRequired: true);

    private static readonly IExpectedArgs ControllerIdArg =
        new ExpectedArgs("controller_id", "The player's controller id, for example a Steam64 id.", isRequired: true);

    // The console reads \" inside double quotes as a quote and \\ as a backslash, so any reason can be typed.
    private static readonly string ReasonRules =
        $"At most {DisconnectReasons.MaxDetailLength} characters. Write a double quote in it as \\\" and a backslash as \\\\.";

    private static readonly IExpectedArgs BanReasonArg = new ExpectedArgs(
        "reason",
        "Blacklist only: why the player is banned, shown to them when they are refused. " + ReasonRules,
        isRequired: false);

    private static readonly IExpectedArgs KickReasonArg = new ExpectedArgs(
        "reason",
        "Why the player is kicked, shown to them. " + ReasonRules,
        isRequired: false);

    // Longer than the client reads with its code, so it is refused rather than cut.
    private static CoopCommandResult? RefuseLongReason(string? reason) =>
        reason != null && reason.Length > DisconnectReasons.MaxDetailLength
            ? CoopCommandResult.Fail($"A reason can be at most {DisconnectReasons.MaxDetailLength} characters.")
            : null;

    private static CoopCommandResult UnknownList(string value) =>
        CoopCommandResult.Fail($"Unknown list '{value}'. Use blacklist or whitelist.");

    private static string ListName(PlayerAccessList list) => list == PlayerAccessList.Blacklist ? "blacklist" : "whitelist";

    private static bool TryParseList(string value, out PlayerAccessList list)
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

    private static CoopCommandResult Describe(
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

    // coop.access.list <blacklist|whitelist>
    public sealed class ListCoopCommand : ICoopCommand
    {
        private readonly IPlayerAccessControl accessControl;

        public ListCoopCommand(IPlayerAccessControl accessControl)
        {
            this.accessControl = accessControl;
        }

        public string Prefix => PlayerAccessCommands.Prefix;

        public string Name => "list";

        public string Description => "Shows the controller ids on the player blacklist or whitelist, with each one's reason.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { ListArg };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!TryParseList(args[0], out PlayerAccessList list)) return UnknownList(args[0]);

            IReadOnlyList<PlayerAccessEntry>? entries = accessControl.GetEntries(list);
            if (entries == null) return CoopCommandResult.Fail($"The {ListName(list)} file could not be read. The server log says why.");

            string output = entries.Count == 0
                ? $"The {ListName(list)} is empty."
                : string.Join(Environment.NewLine, entries.Select(entry =>
                    entry.Reason == null ? entry.ControllerId : $"{entry.ControllerId}  Reason: {entry.Reason}"));
            return CoopCommandResult.Ok(output);
        }
    }

    // coop.access.add <blacklist|whitelist> <controller_id> [reason]
    public sealed class AddCoopCommand : ICoopCommand
    {
        private readonly IPlayerAccessControl accessControl;

        public AddCoopCommand(IPlayerAccessControl accessControl)
        {
            this.accessControl = accessControl;
        }

        public string Prefix => PlayerAccessCommands.Prefix;

        public string Name => "add";

        public string Description =>
            "Adds a controller id to the blacklist or whitelist. If that changes the list and that player is online " +
            "and may no longer play, they are disconnected.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { ListArg, ControllerIdArg, BanReasonArg };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!TryParseList(args[0], out PlayerAccessList list)) return UnknownList(args[0]);

            string? reason = args.Count > 2 ? args[2] : null;
            if (reason != null && list != PlayerAccessList.Blacklist)
                return CoopCommandResult.Fail("A reason can only be given for the blacklist.");
            if (RefuseLongReason(reason) is CoopCommandResult refused) return refused;

            string listName = ListName(list);
            return Describe(
                accessControl.Add(list, args[1], reason),
                list,
                args[1],
                $"Added {args[1]} to the {listName}.",
                $"{args[1]} is already on the {listName}.");
        }
    }

    // coop.access.remove <blacklist|whitelist> <controller_id>
    public sealed class RemoveCoopCommand : ICoopCommand
    {
        private readonly IPlayerAccessControl accessControl;

        public RemoveCoopCommand(IPlayerAccessControl accessControl)
        {
            this.accessControl = accessControl;
        }

        public string Prefix => PlayerAccessCommands.Prefix;

        public string Name => "remove";

        public string Description =>
            "Removes a controller id from the blacklist or whitelist. If that changes the list and that player is " +
            "online and may no longer play, they are disconnected.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { ListArg, ControllerIdArg };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!TryParseList(args[0], out PlayerAccessList list)) return UnknownList(args[0]);

            string listName = ListName(list);
            return Describe(
                accessControl.Remove(list, args[1]),
                list,
                args[1],
                $"Removed {args[1]} from the {listName}.",
                $"{args[1]} is not on the {listName}.");
        }
    }

    // coop.server.kick <controller_id> [reason]
    // Under coop.server, beside shutdown, since it acts on the running server and leaves the coop.access lists alone.
    public sealed class KickCoopCommand : ICoopCommand
    {
        private readonly IPlayerManager playerManager;
        private readonly IPeerTerminator peerTerminator;

        public KickCoopCommand(IPlayerManager playerManager, IPeerTerminator peerTerminator)
        {
            this.playerManager = playerManager;
            this.peerTerminator = peerTerminator;
        }

        public string Prefix => "coop.server";

        public string Name => "kick";

        public string Description =>
            "Disconnects every connected player with the controller id. It changes neither list, so they can join again.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { ControllerIdArg, KickReasonArg };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            string? reason = args.Count > 1 ? args[1] : null;
            if (RefuseLongReason(reason) is CoopCommandResult refused) return refused;

            string? id = ControllerIdListFormat.Normalize(args[0]);
            if (id == null) return CoopCommandResult.Fail($"'{args[0]}' is not a controller id.");

            string code = DisconnectReasons.WithDetail(DisconnectReasons.PlayerKicked, reason);
            int kicked = 0;
            foreach (var online in PlayerAccessControl.ConnectedPlayers(playerManager, id))
            {
                peerTerminator.Disconnect(online.Peer, code);
                kicked++;
            }

            return kicked == 0
                ? CoopCommandResult.Fail($"No player with controller id {id} is connected.")
                : CoopCommandResult.Ok($"Kicked {id}.");
        }
    }
}
