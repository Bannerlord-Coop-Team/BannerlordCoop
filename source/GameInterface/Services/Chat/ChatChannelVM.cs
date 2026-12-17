using GameInterface.Localization;
using GameInterface.Services.Chat.Messages;
using System;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.Chat;

internal enum ChatChannelKind
{
    All = 0,
    Events = 1,
    Global = 2,
    Clan = 3,
    Kingdom = 4,
    Direct = 5,
    Vicinity = 6,
}

/// <summary>One selectable feed or direct-message channel.</summary>
internal sealed class ChatChannelVM : ViewModel
{
    private readonly Action<ChatChannelVM> select;
    private string displayName;
    private bool isSelected;
    private bool hasUnreadMessages;
    private bool isMuted;

    public ChatChannelVM(
        string controllerId,
        string displayName,
        ChatChannelKind kind,
        Action<ChatChannelVM> select)
    {
        if (select == null) throw new ArgumentNullException(nameof(select));

        ControllerId = controllerId ?? string.Empty;
        Kind = kind;
        SendChannel = SendChannelForKind(kind);
        this.displayName = string.IsNullOrWhiteSpace(displayName) ? ControllerId : displayName;
        this.select = select;
    }

    public string ControllerId { get; }

    public ChatChannelKind Kind { get; }

    /// <summary>Null for Events (read-only). All sends on Global.</summary>
    public ChatChannel? SendChannel { get; }

    public bool IsAll => Kind == ChatChannelKind.All;

    public bool IsEvents => Kind == ChatChannelKind.Events;

    public bool IsGlobal => Kind == ChatChannelKind.Global;

    public bool IsVicinity => Kind == ChatChannelKind.Vicinity;

    public bool IsClan => Kind == ChatChannelKind.Clan;

    public bool IsKingdom => Kind == ChatChannelKind.Kingdom;

    public bool IsDirect => Kind == ChatChannelKind.Direct;

    [DataSourceProperty]
    public string Name
    {
        get
        {
            string name = displayName;
            if (IsMuted)
            {
                TextObject mutedName = new TextObject("{=str_coop_chat_channel_muted}{NAME} (Muted)")
                    .SetTextVariable("NAME", LiteralText.From(displayName));
                name = mutedName.ToString();
            }
            return HasUnreadMessages ? $"{name} *" : name;
        }
    }

    public bool IsMuted => isMuted;

    [DataSourceProperty]
    public bool IsSelected
    {
        get => isSelected;
        private set
        {
            if (isSelected == value) return;
            isSelected = value;
            OnPropertyChanged(nameof(IsSelected));
        }
    }

    public bool HasUnreadMessages
    {
        get => hasUnreadMessages;
        private set
        {
            if (hasUnreadMessages == value) return;
            hasUnreadMessages = value;
            OnPropertyChanged(nameof(Name));
        }
    }

    public void ExecuteSelection()
    {
        select(this);
    }

    public void SetSelected(bool selected)
    {
        IsSelected = selected;
        if (selected) HasUnreadMessages = false;
    }

    // hidden: chat is closed, so even the selected tab hasn't been seen
    public void MarkUnread(bool hidden = false)
    {
        if (hidden || !IsSelected) HasUnreadMessages = true;
    }

    public void ClearUnreadMessages()
    {
        HasUnreadMessages = false;
    }

    public void SetMuted(bool muted)
    {
        if (isMuted == muted) return;

        isMuted = muted;
        OnPropertyChanged(nameof(Name));
    }

    public void UpdateDisplayName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || string.Equals(displayName, name, StringComparison.Ordinal)) return;

        displayName = name;
        OnPropertyChanged(nameof(Name));
    }

    private static ChatChannel? SendChannelForKind(ChatChannelKind kind)
    {
        switch (kind)
        {
            case ChatChannelKind.All:
            case ChatChannelKind.Global:
                return ChatChannel.Global;
            case ChatChannelKind.Vicinity:
                return ChatChannel.Vicinity;
            case ChatChannelKind.Clan:
                return ChatChannel.Clan;
            case ChatChannelKind.Kingdom:
                return ChatChannel.Kingdom;
            case ChatChannelKind.Direct:
                return ChatChannel.Direct;
            default:
                return null;
        }
    }
}
