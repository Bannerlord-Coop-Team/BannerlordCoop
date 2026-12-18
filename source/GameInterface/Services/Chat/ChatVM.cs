using GameInterface.Localization;
using GameInterface.Services.Chat.Messages;
using GameInterface.Services.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.Chat;

/// <summary>Bounded, session-only chat history and channel selection.</summary>
internal sealed class ChatVM : ViewModel
{
    internal const string AllChannelId = "__all__";
    internal const string EventsChannelId = "__events__";
    internal const string GlobalChannelId = "__global__";
    internal const string VicinityChannelId = "__vicinity__";
    internal const string ClanChannelId = "__clan__";
    internal const string KingdomChannelId = "__kingdom__";

    private static TextObject AllChannelName => new TextObject("{=str_coop_chat_channel_all}All");
    private static TextObject EventsChannelName => new TextObject("{=str_coop_chat_channel_events}Events");
    private static TextObject GlobalChannelName => new TextObject("{=str_coop_chat_channel_global}Global");
    private static TextObject VicinityChannelName => new TextObject("{=str_coop_chat_channel_vicinity}Vicinity");
    private static TextObject ClanChannelName => new TextObject("{=str_coop_chat_channel_clan}Clan");
    private static TextObject KingdomChannelName => new TextObject("{=str_coop_chat_channel_kingdom}Kingdom");
    private static TextObject GlobalChatTitle => new TextObject("{=str_coop_chat_global_chat}Global chat");
    private static TextObject VicinityChatTitle => new TextObject("{=str_coop_chat_vicinity_chat}Vicinity chat");
    private static TextObject ClanChatTitle => new TextObject("{=str_coop_chat_clan_chat}Clan chat");
    private static TextObject KingdomChatTitle => new TextObject("{=str_coop_chat_kingdom_chat}Kingdom chat");
    private static TextObject MuteText => new TextObject("{=str_coop_chat_mute}Mute");
    private static TextObject UnmuteText => new TextObject("{=str_coop_chat_unmute}Unmute");
    private static TextObject SenderFallbackText => new TextObject("{=str_coop_chat_player}Player");

    private const int MaxHistoryPerChannel = 50;
    private const int VisibleHistoryLines = 12;
    internal const float DefaultChatBoxSizeX = 520f;
    internal const float DefaultChatBoxSizeY = 350f;
    internal const float MinChatBoxSizeX = 425f;
    internal const float MaxChatBoxSizeX = 650f;
    internal const float MinChatBoxSizeY = 170f;
    internal const float MaxChatBoxSizeY = 470f;

    private readonly Action<NetworkSendChatMessage> send;
    private readonly Func<string> getLocalControllerId;
    private readonly Func<string, Color> getPlayerColor;
    private readonly Dictionary<string, ChatChannelVM> channelsById =
        new Dictionary<string, ChatChannelVM>(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ChatLineVM>> histories =
        new Dictionary<string, List<ChatLineVM>>(StringComparer.Ordinal);

    private ChatChannelVM selectedChannel;
    private string clanId;
    private string kingdomId;
    private string writtenText = string.Empty;
    private bool isOpen;
    private float chatBoxSizeX;
    private float chatBoxSizeY;
    // The closed feed shows recent lines from every channel.
    private readonly List<ChatLineVM> passiveHistory = new List<ChatLineVM>();

    public ChatVM(
        Action<NetworkSendChatMessage> send,
        Func<string> getLocalControllerId,
        Func<string, Color> getPlayerColor = null)
    {
        if (send == null) throw new ArgumentNullException(nameof(send));
        if (getLocalControllerId == null) throw new ArgumentNullException(nameof(getLocalControllerId));

        this.send = send;
        this.getLocalControllerId = getLocalControllerId;
        // Same colors as nameplates
        this.getPlayerColor = getPlayerColor ?? PlayerColorAssigner.GetColor;

        Channels = new MBBindingList<ChatChannelVM>();
        VisibleLines = new MBBindingList<ChatLineVM>();
        // Session only, no BannerlordConfig save
        chatBoxSizeX = DefaultChatBoxSizeX;
        chatBoxSizeY = DefaultChatBoxSizeY;

        EnsureFixedChannel(AllChannelId, AllChannelName.ToString(), ChatChannelKind.All, addToList: true);
        EnsureFixedChannel(EventsChannelId, EventsChannelName.ToString(), ChatChannelKind.Events, addToList: true);
        EnsureFixedChannel(GlobalChannelId, GlobalChannelName.ToString(), ChatChannelKind.Global, addToList: true);
        EnsureFixedChannel(VicinityChannelId, VicinityChannelName.ToString(), ChatChannelKind.Vicinity, addToList: true);
        // Listed only while the local player belongs to that group
        EnsureFixedChannel(ClanChannelId, ClanChannelName.ToString(), ChatChannelKind.Clan, addToList: false);
        EnsureFixedChannel(KingdomChannelId, KingdomChannelName.ToString(), ChatChannelKind.Kingdom, addToList: false);
        SelectChannel(channelsById[AllChannelId]);
    }

    public event Action FeedScrolledToBottomRequested;

#if DEBUG
    internal IReadOnlyList<string> GetPlayerChatLines() =>
        passiveHistory.Where(line => line.IsPlayerChat).Select(line => line.Text).ToArray();
#endif

    [DataSourceProperty]
    public MBBindingList<ChatChannelVM> Channels { get; }

    [DataSourceProperty]
    public MBBindingList<ChatLineVM> VisibleLines { get; }

    [DataSourceProperty]
    public int MaxMessageLength => ChatMessageLimits.MaxMessageLength;

    [DataSourceProperty]
    public string ActiveChannelText
    {
        get
        {
            if (selectedChannel.IsDirect)
            {
                string directName = selectedChannel.Name.TrimEnd(' ', '*');
                TextObject directLabel = new TextObject("{=str_coop_chat_direct_message}Direct message: {NAME}")
                    .SetTextVariable("NAME", LiteralText.From(directName));
                return directLabel.ToString();
            }
            if (selectedChannel.IsEvents) return EventsChannelName.ToString();
            if (selectedChannel.IsGlobal) return GlobalChatTitle.ToString();
            if (selectedChannel.IsVicinity) return VicinityChatTitle.ToString();
            if (selectedChannel.IsClan) return ClanChatTitle.ToString();
            if (selectedChannel.IsKingdom) return KingdomChatTitle.ToString();
            return AllChannelName.ToString();
        }
    }

    [DataSourceProperty]
    public bool IsMuteButtonVisible => selectedChannel.IsDirect;

    [DataSourceProperty]
    public string MuteButtonText => (selectedChannel.IsMuted ? UnmuteText : MuteText).ToString();

    [DataSourceProperty]
    public string WrittenText
    {
        get => writtenText;
        set
        {
            value ??= string.Empty;
            if (writtenText == value) return;

            writtenText = value;
            OnPropertyChanged(nameof(WrittenText));
        }
    }

    [DataSourceProperty]
    public bool IsOpen
    {
        get => isOpen;
        private set
        {
            if (isOpen == value) return;

            isOpen = value;
            OnPropertyChanged(nameof(IsOpen));
            OnPropertyChanged(nameof(IsChatInputEnabled));
            RefreshForceVisible();
            UpdateVisibleLines();
        }
    }

    /// <summary>False when closed or the selected channel has no send target.</summary>
    [DataSourceProperty]
    public bool IsChatInputEnabled => isOpen && selectedChannel.SendChannel != null;

    [DataSourceProperty]
    public float ChatBoxSizeX
    {
        get => chatBoxSizeX;
        set
        {
            float clamped = ClampSizeX(value);
            if (chatBoxSizeX == clamped) return;

            chatBoxSizeX = clamped;
            OnPropertyChanged(nameof(ChatBoxSizeX));
        }
    }

    [DataSourceProperty]
    public float ChatBoxSizeY
    {
        get => chatBoxSizeY;
        set
        {
            float clamped = ClampSizeY(value);
            if (chatBoxSizeY == clamped) return;

            chatBoxSizeY = clamped;
            OnPropertyChanged(nameof(ChatBoxSizeY));
        }
    }

    public void ActionSend()
    {
        if (selectedChannel.SendChannel is not ChatChannel channel) return;

        string text = WrittenText.Trim();
        if (text.Length == 0) return;

        string recipientControllerId = channel == ChatChannel.Direct
            ? selectedChannel.ControllerId
            : string.Empty;

        send(new NetworkSendChatMessage(channel, recipientControllerId, text));
        WrittenText = string.Empty;
    }

    public void ActionToggleMute()
    {
        if (selectedChannel == null || !selectedChannel.IsDirect) return;

        selectedChannel.SetMuted(!selectedChannel.IsMuted);
        OnPropertyChanged(nameof(MuteButtonText));
        OnPropertyChanged(nameof(ActiveChannelText));
    }

    internal static float ClampSizeX(float value)
    {
        if (value <= 0f) return DefaultChatBoxSizeX;
        return MBMath.ClampFloat(value, MinChatBoxSizeX, MaxChatBoxSizeX);
    }

    internal static float ClampSizeY(float value)
    {
        if (value <= 0f) return DefaultChatBoxSizeY;
        return MBMath.ClampFloat(value, MinChatBoxSizeY, MaxChatBoxSizeY);
    }

    public void SetOpen(bool open)
    {
        IsOpen = open;

        // opening shows the selected tab, so whatever arrived on it while closed is now seen
        if (open) selectedChannel?.SetSelected(true);
    }

    public void Tick(float dt)
    {
        // Skip All: it reuses Events/Global line instances
        foreach (var pair in histories)
        {
            if (string.Equals(pair.Key, AllChannelId, StringComparison.Ordinal)) continue;
            for (int i = 0; i < pair.Value.Count; i++)
                pair.Value[i].HandleFading(dt);
        }
    }

    /// <summary>Lists Clan and Kingdom tabs before DMs when the local player belongs to them.</summary>
    public void SetGroupChannelMembership(string clanId, string kingdomId)
    {
        UpdateGroupChannel(ClanChannelId, ref this.clanId, clanId);
        UpdateGroupChannel(KingdomChannelId, ref this.kingdomId, kingdomId);
    }

    public void AddParticipant(string controllerId, string displayName)
    {
        if (string.IsNullOrWhiteSpace(controllerId) ||
            string.Equals(controllerId, getLocalControllerId(), StringComparison.Ordinal) ||
            IsReservedChannelId(controllerId))
        {
            return;
        }

        EnsureDirectChannel(controllerId, displayName);
    }

    public void SetParticipants(IEnumerable<(string ControllerId, string DisplayName)> participants)
    {
        if (participants == null) throw new ArgumentNullException(nameof(participants));

        var availableIds = new HashSet<string>(StringComparer.Ordinal);
        var availableParticipants = new List<(string ControllerId, string DisplayName)>();
        foreach (var participant in participants)
        {
            if (string.IsNullOrWhiteSpace(participant.ControllerId) ||
                string.Equals(participant.ControllerId, getLocalControllerId(), StringComparison.Ordinal) ||
                IsReservedChannelId(participant.ControllerId) ||
                !availableIds.Add(participant.ControllerId))
            {
                continue;
            }

            availableParticipants.Add(participant);
        }

        if (selectedChannel.IsDirect && !availableIds.Contains(selectedChannel.ControllerId))
            SelectChannel(channelsById[AllChannelId]);

        var directChannels = new List<ChatChannelVM>();
        foreach (var channel in Channels)
        {
            if (channel.IsDirect) directChannels.Add(channel);
        }

        foreach (var channel in directChannels)
            Channels.Remove(channel);

        foreach (var participant in availableParticipants)
            EnsureDirectChannel(participant.ControllerId, participant.DisplayName);
    }

    public void ReceiveEvent(string text, Color color)
    {
        if (string.IsNullOrEmpty(text)) return;

        AddLine(EventsChannelId, new ChatLineVM(text, color, isPlayerChat: false));
    }

    public void Receive(NetworkChatMessage message)
    {
        if (message.Channel != ChatChannel.System &&
            !string.Equals(message.SenderControllerId, getLocalControllerId(), StringComparison.Ordinal) &&
            channelsById.TryGetValue(message.SenderControllerId ?? string.Empty, out var senderChannel) &&
            senderChannel.IsMuted)
        {
            return;
        }

        string channelId;
        string line;
        bool incomingDirect = false;

        switch (message.Channel)
        {
            case ChatChannel.Global:
                channelId = GlobalChannelId;
                line = FormatLine(GlobalChannelName, DisplayName(message.SenderName, message.SenderControllerId), message.Text);
                AddParticipant(message.SenderControllerId, message.SenderName);
                break;
            case ChatChannel.Vicinity:
                channelId = VicinityChannelId;
                line = FormatLine(VicinityChannelName, DisplayName(message.SenderName, message.SenderControllerId), message.Text);
                AddParticipant(message.SenderControllerId, message.SenderName);
                break;
            case ChatChannel.Clan:
                channelId = ClanChannelId;
                line = FormatLine(ClanChannelName, DisplayName(message.SenderName, message.SenderControllerId), message.Text);
                AddParticipant(message.SenderControllerId, message.SenderName);
                break;
            case ChatChannel.Kingdom:
                channelId = KingdomChannelId;
                line = FormatLine(KingdomChannelName, DisplayName(message.SenderName, message.SenderControllerId), message.Text);
                AddParticipant(message.SenderControllerId, message.SenderName);
                break;
            case ChatChannel.Direct:
                bool sentByLocalPlayer = string.Equals(
                    message.SenderControllerId,
                    getLocalControllerId(),
                    StringComparison.Ordinal);
                incomingDirect = !sentByLocalPlayer;
                channelId = sentByLocalPlayer ? message.RecipientControllerId : message.SenderControllerId;
                string otherName = sentByLocalPlayer
                    ? DisplayName(message.RecipientName, message.RecipientControllerId)
                    : DisplayName(message.SenderName, message.SenderControllerId);
                EnsureDirectChannel(channelId, otherName);
                line = FormatDirectLine(sentByLocalPlayer, otherName, message.Text);
                break;
            case ChatChannel.System:
                if (string.IsNullOrEmpty(message.RecipientControllerId))
                {
                    // All is skipped by Tick. Events is read-only. Both map to Global.
                    channelId = selectedChannel.IsAll || selectedChannel.IsEvents
                        ? GlobalChannelId
                        : selectedChannel.ControllerId;
                }
                else
                {
                    channelId = message.RecipientControllerId;
                    EnsureDirectChannel(channelId, DisplayName(message.RecipientName, channelId));
                }
                TextObject chatTag = new TextObject("{=str_coop_chat_tag_chat}Chat");
                line = FormatLine(chatTag, message.Text);
                break;
            default:
                return;
        }

        AddLine(
            channelId,
            new ChatLineVM(line, getPlayerColor(message.SenderControllerId), isPlayerChat: true),
            incomingDirect);
    }

    private void EnsureFixedChannel(string channelId, string displayName, ChatChannelKind kind, bool addToList)
    {
        if (channelsById.ContainsKey(channelId)) return;

        var channel = new ChatChannelVM(channelId, displayName, kind, SelectChannel);
        channelsById.Add(channelId, channel);
        histories.Add(channelId, new List<ChatLineVM>());
        if (addToList) Channels.Add(channel);
    }

    private void SetFixedChannelListed(string channelId, bool listed)
    {
        if (!channelsById.TryGetValue(channelId, out var channel)) return;

        bool present = Channels.Contains(channel);
        if (listed == present) return;

        if (!listed)
        {
            if (ReferenceEquals(selectedChannel, channel))
                SelectChannel(channelsById[AllChannelId]);
            Channels.Remove(channel);
            return;
        }

        Channels.Insert(IndexForGroupChannel(channel.Kind), channel);
    }

    private void UpdateGroupChannel(string channelId, ref string previousFactionId, string factionId)
    {
        if (!string.Equals(previousFactionId, factionId, StringComparison.Ordinal))
        {
            if (!string.IsNullOrEmpty(previousFactionId))
                ClearGroupChannelHistory(channelId);
            previousFactionId = factionId;
        }

        SetFixedChannelListed(channelId, !string.IsNullOrEmpty(factionId));
    }

    private void ClearGroupChannelHistory(string channelId)
    {
        var history = histories[channelId];
        passiveHistory.RemoveAll(line => history.Contains(line));
        history.Clear();
        channelsById[channelId].ClearUnreadMessages();

        if (!IsOpen || string.Equals(selectedChannel.ControllerId, channelId, StringComparison.Ordinal))
            UpdateVisibleLines();
    }

    private int IndexForGroupChannel(ChatChannelKind kind)
    {
        int firstGroupIndex = Channels.IndexOf(channelsById[VicinityChannelId]) + 1;
        if (kind == ChatChannelKind.Clan) return firstGroupIndex;
        return Channels.Contains(channelsById[ClanChannelId]) ? firstGroupIndex + 1 : firstGroupIndex;
    }

    private bool IsReservedChannelId(string controllerId)
    {
        return channelsById.TryGetValue(controllerId, out var channel) && !channel.IsDirect;
    }

    private ChatChannelVM EnsureDirectChannel(string controllerId, string displayName)
    {
        if (channelsById.TryGetValue(controllerId, out var existing))
        {
            existing.UpdateDisplayName(displayName);
            if (!Channels.Contains(existing)) Channels.Add(existing);
            return existing;
        }

        var channel = new ChatChannelVM(controllerId, displayName, ChatChannelKind.Direct, SelectChannel);
        channelsById.Add(controllerId, channel);
        histories.Add(controllerId, new List<ChatLineVM>());
        Channels.Add(channel);
        return channel;
    }

    private void SelectChannel(ChatChannelVM channel)
    {
        if (channel == null || ReferenceEquals(selectedChannel, channel))
        {
            channel?.SetSelected(true);
            UpdateVisibleLines();
            return;
        }

        selectedChannel?.SetSelected(false);
        selectedChannel = channel;
        selectedChannel.SetSelected(true);
        OnPropertyChanged(nameof(ActiveChannelText));
        OnPropertyChanged(nameof(IsMuteButtonVisible));
        OnPropertyChanged(nameof(MuteButtonText));
        OnPropertyChanged(nameof(IsChatInputEnabled));
        UpdateVisibleLines();
    }

    private void AddLine(string channelId, ChatLineVM line, bool incomingDirect = false)
    {
        var history = histories[channelId];

        line.ToggleForceVisible(IsOpen);
        history.Add(line);
        ChatLineVM trimmed = TrimHistory(history);

        // All combines Events and Global.
        ChatLineVM allTrimmed = null;
        bool feedsAll = channelId == EventsChannelId || channelId == GlobalChannelId;
        if (feedsAll)
        {
            var allHistory = histories[AllChannelId];
            allHistory.Add(line);
            allTrimmed = TrimHistory(allHistory);
        }

        passiveHistory.Add(line);
        ChatLineVM passiveTrimmed = TrimHistory(passiveHistory);

        bool viewingThisChannel = IsOpen &&
            string.Equals(selectedChannel.ControllerId, channelId, StringComparison.Ordinal);
        bool viewingAll = IsOpen && selectedChannel.IsAll && feedsAll;
        if (!IsOpen)
        {
            AppendVisibleLine(line, passiveTrimmed);

            // the closed feed fades, so a DM someone sent keeps the unread marker until it is seen (#3930)
            if (incomingDirect && channelsById.TryGetValue(channelId, out var closedChannel))
                closedChannel.MarkUnread(hidden: true);
        }
        else if (viewingThisChannel || viewingAll)
        {
            ChatLineVM visibleTrimmed = viewingAll ? allTrimmed : trimmed;
            AppendVisibleLine(line, visibleTrimmed);
        }
        else if (channelsById.TryGetValue(channelId, out var channel) && line.IsPlayerChat)
            channel.MarkUnread();
    }

    private static ChatLineVM TrimHistory(List<ChatLineVM> history)
    {
        if (history.Count <= MaxHistoryPerChannel) return null;

        var trimmed = history[0];
        history.RemoveAt(0);
        return trimmed;
    }

    private void AppendVisibleLine(ChatLineVM line, ChatLineVM trimmed)
    {
        if (trimmed != null)
            VisibleLines.Remove(trimmed);
        if (!IsOpen && VisibleLines.Count >= VisibleHistoryLines)
            VisibleLines.RemoveAt(0);

        VisibleLines.Add(line);
        FeedScrolledToBottomRequested?.Invoke();
    }

    private void UpdateVisibleLines()
    {
        VisibleLines.Clear();

        IList<ChatLineVM> history;
        if (!IsOpen)
            history = passiveHistory;
        else if (!histories.TryGetValue(selectedChannel.ControllerId, out var channelHistory))
            return;
        else
            history = channelHistory;

        int firstLine = !IsOpen
            ? Math.Max(0, history.Count - VisibleHistoryLines)
            : 0;

        for (int i = firstLine; i < history.Count; i++)
            VisibleLines.Add(history[i]);

        FeedScrolledToBottomRequested?.Invoke();
    }

    private void RefreshForceVisible()
    {
        // Skip All: it reuses Events/Global line instances
        foreach (var pair in histories)
        {
            if (string.Equals(pair.Key, AllChannelId, StringComparison.Ordinal)) continue;
            for (int i = 0; i < pair.Value.Count; i++)
                pair.Value[i].ToggleForceVisible(IsOpen);
        }
    }

    private static string DisplayName(string name, string controllerId)
    {
        if (!string.IsNullOrWhiteSpace(name)) return name;
        if (controllerId != null) return controllerId;
        return SenderFallbackText.ToString();
    }

    private static string FormatLine(TextObject channel, string sender, string text)
    {
        string tag = channel.ToString();
        return $"[{tag}] {sender}: {text}";
    }

    private static string FormatLine(TextObject channel, string text)
    {
        string tag = channel.ToString();
        return $"[{tag}] {text}";
    }

    private static string FormatDirectLine(bool sentByLocalPlayer, string otherName, string text)
    {
        if (sentByLocalPlayer)
        {
            TextObject toLabel = new TextObject("{=str_coop_chat_direct_to}To {NAME}").SetTextVariable("NAME", LiteralText.From(otherName));
            string you = new TextObject("{=str_coop_chat_you}You").ToString();
            return FormatLine(toLabel, you, text);
        }

        TextObject fromLabel = new TextObject("{=str_coop_chat_direct_from}From {NAME}").SetTextVariable("NAME", LiteralText.From(otherName));
        return FormatLine(fromLabel, otherName, text);
    }
}
