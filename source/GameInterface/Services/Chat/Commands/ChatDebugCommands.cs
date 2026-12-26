#if DEBUG
using Common.Commands;
using GameInterface.Services.Chat.Messages;
using System;
using System.Linq;

namespace GameInterface.Services.Chat.Commands;

/// <summary>Exercises channel selection and submission on the session's chat view model.</summary>
internal sealed class ChatSendCommand : ICoopCommand
{
    private readonly Lazy<IChatSyntheticTest> chat;

    public ChatSendCommand(Lazy<IChatSyntheticTest> chat) => this.chat = chat;

    public string Prefix => "coop.debug.chat";
    public string Name => "send";
    public string Description => "Submit one message through a visible group or public chat tab.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("channel", "Vicinity, Kingdom, Clan or Global"),
        new ExpectedArgs("text", "Message to send"),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!Enum.TryParse(args[0], ignoreCase: true, out ChatChannel channel))
            return new CoopCommandResult(false, $"Unknown channel {args[0]}", "invalid_argument");

        if (!chat.Value.SendChat(channel, args[1]))
            return new CoopCommandResult(false, $"No {channel} tab, or the message is empty", "invalid_argument");

        return new CoopCommandResult(true, $"Submitted {channel}");
    }
}

/// <summary>Reads player lines from the same feed that the overlay renders.</summary>
internal sealed class ChatLogCommand : ICoopCommand
{
    private readonly Lazy<IChatSyntheticTest> chat;

    public ChatLogCommand(Lazy<IChatSyntheticTest> chat) => this.chat = chat;

    public string Prefix => "coop.debug.chat";
    public string Name => "log";
    public string Description => "Show retained player chat, optionally matching a run marker.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[] { new ExpectedArgs("marker", "Text to match", false) };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var lines = chat.Value.GetPlayerChatLines();
        if (args.Count > 0)
            lines = lines.Where(line => line.Contains(args[0])).ToArray();
        return new CoopCommandResult(true, "Chat log\n" + string.Join("\n", lines));
    }
}

#endif
