using Coop.Api.Commands;
using System;
using System.Collections.Generic;

namespace Coop.Core.Server.Connections;

/// <summary>Server console commands that show and change the player blacklist and whitelist.</summary>
public static class PlayerAccessCommands
{
    private const string Prefix = "coop.access";

    private static readonly IExpectedArgs ListArg =
        new ExpectedArgs("list", "blacklist or whitelist.", isRequired: true);

    private static readonly IExpectedArgs ControllerIdArg =
        new ExpectedArgs("controller_id", "The player's controller id, for example a Steam64 id.", isRequired: true);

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

        public string Description => "Shows the controller ids on the player blacklist or whitelist.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { ListArg };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!TryParseList(args[0], out PlayerAccessList list)) return UnknownList(args[0]);

            IReadOnlyList<string>? ids = accessControl.GetIds(list);
            if (ids == null) return CoopCommandResult.Fail($"The {ListName(list)} file could not be read. The server log says why.");

            string output = ids.Count == 0
                ? $"The {ListName(list)} is empty."
                : string.Join(Environment.NewLine, ids);
            return CoopCommandResult.Ok(output);
        }
    }

    // coop.access.add <blacklist|whitelist> <controller_id>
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

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { ListArg, ControllerIdArg };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!TryParseList(args[0], out PlayerAccessList list)) return UnknownList(args[0]);

            string listName = ListName(list);
            return Describe(
                accessControl.Add(list, args[1]),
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
}
