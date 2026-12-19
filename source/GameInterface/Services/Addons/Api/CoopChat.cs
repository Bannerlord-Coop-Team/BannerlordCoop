using Common;
using Coop.Api;
using GameInterface.Services.Chat;
using System;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopChat"/>
internal class CoopChat : ICoopChat
{
    // Lazy, because creating the chat service builds its UI, which the server never has.
    private readonly Lazy<IChatService> chatService;

    public CoopChat(Lazy<IChatService> chatService)
    {
        this.chatService = chatService;
    }

    public bool IsTyping => ModInformation.IsClient && chatService.Value.IsTyping;
}
