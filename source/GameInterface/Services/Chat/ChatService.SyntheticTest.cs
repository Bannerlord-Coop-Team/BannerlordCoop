#if DEBUG
using GameInterface.Services.Chat.Messages;
using System.Collections.Generic;
using System.Linq;

namespace GameInterface.Services.Chat;

public interface IChatSyntheticTest
{
    bool SendChat(ChatChannel channel, string text);
    IReadOnlyList<string> GetPlayerChatLines();
}

public sealed partial class ChatService : IChatSyntheticTest
{
    public bool SendChat(ChatChannel channel, string text)
    {
        RefreshGroupChannels();
        var tab = viewModel.Channels.FirstOrDefault(candidate => candidate.SendChannel == channel);
        if (tab == null || string.IsNullOrWhiteSpace(text)) return false;

        tab.ExecuteSelection();
        viewModel.WrittenText = text;
        viewModel.ActionSend();
        return true;
    }

    public IReadOnlyList<string> GetPlayerChatLines() =>
        viewModel.GetPlayerChatLines();
}
#endif
