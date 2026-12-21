using Coop.Api.Commands;
using Coop.Core.Common.Network;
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

    // The console joins one double-quoted value and reads \" in it as a quote and \\ as a backslash.
    private static readonly string ReasonRules =
        "Put it in double quotes if it has spaces, and write a double quote in it as \\\" and a backslash as \\\\. " +
        $"At most {DisconnectReasons.MaxDetailLength} characters, many emoji counting as two, so the server never cuts it.";

    private static readonly IExpectedArgs BanReasonArg = new ExpectedArgs(
        "reason",
        "Blacklist only: why the player is banned, shown to them when they are refused. " + ReasonRules,
        isRequired: false);

    private static readonly IExpectedArgs KickReasonArg = new ExpectedArgs(
        "reason",
        "Why the player is kicked, shown to them. " + ReasonRules,
        isRequired: false);

    // coop.access.list <blacklist|whitelist>
    public sealed class ListCoopCommand : ICoopCommand
    {
        private readonly IPlayerAccessControl accessControl;
        private readonly IPlayerAccessCommandRules rules;

        public ListCoopCommand(IPlayerAccessControl accessControl, IPlayerAccessCommandRules rules)
        {
            this.accessControl = accessControl;
            this.rules = rules;
        }

        public string Prefix => PlayerAccessCommands.Prefix;

        public string Name => "list";

        public string Description => "Shows the controller ids on the player blacklist or whitelist, with each one's reason.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { ListArg };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!rules.TryParseList(args[0], out PlayerAccessList list)) return rules.UnknownList(args[0]);

            IReadOnlyList<PlayerAccessEntry>? entries = accessControl.GetEntries(list);
            string listName = rules.ListName(list);
            if (entries == null) return CoopCommandResult.Fail($"The {listName} file could not be read. The server log says why.");
            if (entries.Count == 0) return CoopCommandResult.Ok($"The {listName} is empty.");

            return CoopCommandResult.Ok(string.Join(Environment.NewLine, entries.Select(entry =>
            {
                if (entry.Reason == null) return entry.ControllerId;

                // A reason keeps its line breaks, so they are shown as \r and \n and each id stays on its own line.
                string reason = entry.Reason.Replace("\r", "\\r").Replace("\n", "\\n");
                return $"{entry.ControllerId}  Reason: {reason}";
            })));
        }
    }

    // coop.access.add <blacklist|whitelist> <controller_id> [reason]
    public sealed class AddCoopCommand : ICoopCommand
    {
        private readonly IPlayerAccessControl accessControl;
        private readonly IPlayerAccessCommandRules rules;

        public AddCoopCommand(IPlayerAccessControl accessControl, IPlayerAccessCommandRules rules)
        {
            this.accessControl = accessControl;
            this.rules = rules;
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
            if (!rules.TryParseList(args[0], out PlayerAccessList list)) return rules.UnknownList(args[0]);

            string? reason = args.Count > 2 ? args[2] : null;
            if (reason != null && list != PlayerAccessList.Blacklist)
                return CoopCommandResult.Fail("A reason can only be given for the blacklist.");
            if (rules.RefuseLongReason(reason) is CoopCommandResult refused) return refused;

            string listName = rules.ListName(list);
            return rules.Describe(
                accessControl.Add(list, args[1], reason),
                list,
                args[1],
                $"Added {args[1]} to the {listName}.",
                reason == null
                    ? $"{args[1]} is already on the {listName}."
                    : $"{args[1]} is already on the {listName}, so its reason is unchanged. To change it, edit its reason in the blacklist file.");
        }
    }

    // coop.access.remove <blacklist|whitelist> <controller_id>
    public sealed class RemoveCoopCommand : ICoopCommand
    {
        private readonly IPlayerAccessControl accessControl;
        private readonly IPlayerAccessCommandRules rules;

        public RemoveCoopCommand(IPlayerAccessControl accessControl, IPlayerAccessCommandRules rules)
        {
            this.accessControl = accessControl;
            this.rules = rules;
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
            if (!rules.TryParseList(args[0], out PlayerAccessList list)) return rules.UnknownList(args[0]);

            string listName = rules.ListName(list);
            return rules.Describe(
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
        private readonly IPlayerAccessControl accessControl;
        private readonly IPlayerAccessCommandRules rules;

        public KickCoopCommand(IPlayerAccessControl accessControl, IPlayerAccessCommandRules rules)
        {
            this.accessControl = accessControl;
            this.rules = rules;
        }

        public string Prefix => "coop.server";

        public string Name => "kick";

        public string Description =>
            "Disconnects every connected player with the controller id. It changes neither list, so the usual join checks " +
            "decide whether they can come back.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { ControllerIdArg, KickReasonArg };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            string? reason = args.Count > 1 ? args[1] : null;
            if (rules.RefuseLongReason(reason) is CoopCommandResult refused) return refused;

            if (ControllerIdListFormat.Normalize(args[0]) == null) return CoopCommandResult.Fail($"'{args[0]}' is not a controller id.");

            return accessControl.Kick(args[0], reason) == 0
                ? CoopCommandResult.Fail($"No player with controller id {args[0]} is connected.")
                : CoopCommandResult.Ok($"Kicked {args[0]}.");
        }
    }
}
