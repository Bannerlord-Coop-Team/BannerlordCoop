using GameInterface.Services.Chat;
using GameInterface.Services.Chat.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Library;
using Xunit;

namespace GameInterface.Tests.Services.Chat;

public class ChatVMTests
{
    [Fact]
    public void ActionSend_DefaultChannel_SendsTrimmedGlobalRequest()
    {
        var sent = new List<NetworkSendChatMessage>();
        var vm = new ChatVM(sent.Add, () => "local");
        vm.SetOpen(true);
        vm.WrittenText = "  hello world  ";

        vm.ActionSend();

        var request = Assert.Single(sent);
        Assert.Equal(ChatChannel.Global, request.Channel);
        Assert.Equal(string.Empty, request.RecipientControllerId);
        Assert.Equal("hello world", request.Text);
        Assert.Equal(string.Empty, vm.WrittenText);
        Assert.True(vm.IsOpen);
    }

    [Fact]
    public void ActionSend_SelectedPlayer_SendsDirectRequestToControllerId()
    {
        var sent = new List<NetworkSendChatMessage>();
        var vm = new ChatVM(sent.Add, () => "local");
        vm.AddParticipant("other-controller", "Other Hero");
        vm.Channels.Single(channel => channel.ControllerId == "other-controller").ExecuteSelection();
        vm.WrittenText = "secret";

        vm.ActionSend();

        var request = Assert.Single(sent);
        Assert.Equal(ChatChannel.Direct, request.Channel);
        Assert.Equal("other-controller", request.RecipientControllerId);
        Assert.Equal("secret", request.Text);
    }

    [Fact]
    public void Receive_DirectMessage_ShowsInClosedFeedAndMarksSenderUnread_NotInAll()
    {
        var vm = new ChatVM(_ => { }, () => "local");

        vm.Receive(new NetworkChatMessage(
            ChatChannel.Direct,
            "other-controller",
            "Other Hero",
            "local",
            "Local Hero",
            "meet me in Pravend"));

        var all = vm.Channels.Single(channel => channel.IsAll);
        var direct = vm.Channels.Single(channel => channel.ControllerId == "other-controller");
        Assert.True(all.IsSelected);
        // the fade feed is easy to miss, so the sender's tab shows it is unread (#3930)
        Assert.True(direct.HasUnreadMessages);
        Assert.False(vm.IsOpen);
        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[From Other Hero] Other Hero: meet me in Pravend"));

        vm.SetOpen(true);

        Assert.DoesNotContain(vm.VisibleLines, line => line.Text.Contains("[From Other Hero]"));

        direct.ExecuteSelection();

        Assert.False(direct.HasUnreadMessages);
        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[From Other Hero] Other Hero: meet me in Pravend"));
    }

    [Fact]
    public void Receive_DirectMessageWhileClosedOnThatTab_MarksUnreadUntilChatOpens()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.AddParticipant("other-controller", "Other Hero");
        var direct = vm.Channels.Single(channel => channel.ControllerId == "other-controller");
        vm.SetOpen(true);
        direct.ExecuteSelection();
        vm.SetOpen(false);

        vm.Receive(new NetworkChatMessage(ChatChannel.Direct, "other-controller", "Other Hero", "local", "Local Hero", "still there?"));

        // the tab stays selected while chat is closed, but nobody has seen the message yet
        Assert.True(direct.IsSelected);
        Assert.True(direct.HasUnreadMessages);

        vm.SetOpen(true);

        Assert.False(direct.HasUnreadMessages);
        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("still there?"));
    }

    [Fact]
    public void Receive_GlobalMessageWhileClosed_DoesNotMarkGlobalUnread()
    {
        var vm = new ChatVM(_ => { }, () => "local");

        vm.Receive(new NetworkChatMessage(ChatChannel.Global, "other-controller", "Other Hero", string.Empty, string.Empty, "hello all"));

        Assert.False(vm.Channels.Single(channel => channel.ControllerId == ChatVM.GlobalChannelId).HasUnreadMessages);
    }

    [Fact]
    public void Receive_OwnDirectMessageEchoWhileClosed_DoesNotMarkUnread()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.AddParticipant("other-controller", "Other Hero");

        vm.Receive(new NetworkChatMessage(ChatChannel.Direct, "local", "Local Hero", "other-controller", "Other Hero", "on my way"));

        Assert.False(vm.Channels.Single(channel => channel.ControllerId == "other-controller").HasUnreadMessages);
    }

    [Fact]
    public void Receive_PlayerMessage_UsesResolvedNameplateColorForWholeLine()
    {
        var expected = new Color(0.1f, 0.2f, 0.3f, 1f);
        var vm = new ChatVM(
            _ => { },
            () => "local",
            controllerId => string.Equals(controllerId, "other", StringComparison.Ordinal)
                ? expected
                : Color.White);

        vm.Receive(new NetworkChatMessage(
            ChatChannel.Global,
            "other",
            "Other Hero",
            string.Empty,
            string.Empty,
            "colored line"));

        var line = Assert.Single(vm.VisibleLines);
        Assert.Equal(expected, line.Color);
        Assert.Contains("[Global] Other Hero: colored line", line.Text);
    }

    [Fact]
    public void SetOpen_AndReceive_RequestFeedScrollToBottom()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        int pinRequests = 0;
        vm.FeedScrolledToBottomRequested += () => pinRequests++;

        vm.SetOpen(true);
        Assert.True(pinRequests > 0);

        int afterOpen = pinRequests;
        vm.Receive(new NetworkChatMessage(
            ChatChannel.Global,
            "local",
            "Local Hero",
            string.Empty,
            string.Empty,
            "hello"));

        Assert.True(pinRequests > afterOpen);
    }

    [Fact]
    public void SetOpen_ShowsFullChannelHistoryForScrolling()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        for (int i = 0; i < 20; i++)
            vm.ReceiveEvent($"event {i}", Color.White);

        Assert.Equal(12, vm.VisibleLines.Count);

        vm.SetOpen(true);

        Assert.Equal(20, vm.VisibleLines.Count);
        Assert.Equal("event 0", vm.VisibleLines[0].Text);
        Assert.Equal("event 19", vm.VisibleLines[19].Text);
    }

    [Fact]
    public void Constructor_CreatesDefaultTabsBeforeDirects()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.AddParticipant("other-controller", "Other Hero");

        Assert.Equal(5, vm.Channels.Count);
        Assert.True(vm.Channels[0].IsAll);
        Assert.True(vm.Channels[1].IsEvents);
        Assert.True(vm.Channels[2].IsGlobal);
        Assert.True(vm.Channels[3].IsVicinity);
        Assert.True(vm.Channels[4].IsDirect);
        Assert.True(vm.Channels[0].IsSelected);
        Assert.Equal("All", vm.ActiveChannelText);
    }

    [Fact]
    public void SetGroupChannelMembership_InsertsClanAndKingdomBeforeDirects()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.AddParticipant("other-controller", "Other Hero");

        vm.SetGroupChannelMembership("clan-1", "kingdom-1");

        Assert.Equal(7, vm.Channels.Count);
        Assert.True(vm.Channels[0].IsAll);
        Assert.True(vm.Channels[1].IsEvents);
        Assert.True(vm.Channels[2].IsGlobal);
        Assert.True(vm.Channels[3].IsVicinity);
        Assert.True(vm.Channels[4].IsClan);
        Assert.True(vm.Channels[5].IsKingdom);
        Assert.True(vm.Channels[6].IsDirect);

        vm.SetGroupChannelMembership(null, "kingdom-1");

        Assert.Equal(6, vm.Channels.Count);
        Assert.True(vm.Channels[4].IsKingdom);
        Assert.True(vm.Channels[5].IsDirect);
        Assert.DoesNotContain(vm.Channels, channel => channel.IsClan);
    }

    [Fact]
    public void VicinityTab_SendsAndShowsVicinityMessages()
    {
        var sent = new List<NetworkSendChatMessage>();
        var vm = new ChatVM(sent.Add, () => "local");
        vm.SetOpen(true);
        vm.Receive(new NetworkChatMessage(
            ChatChannel.Vicinity, "other", "Other Hero", string.Empty, string.Empty, "nearby only"));

        Assert.Empty(vm.VisibleLines);
        var vicinity = vm.Channels.Single(channel => channel.IsVicinity);
        Assert.True(vicinity.HasUnreadMessages);
        vicinity.ExecuteSelection();
        Assert.Equal("[Vicinity] Other Hero: nearby only", Assert.Single(vm.VisibleLines).Text);
        Assert.True(vm.IsChatInputEnabled);

        vm.WrittenText = "hello nearby";
        vm.ActionSend();

        var request = Assert.Single(sent);
        Assert.Equal(ChatChannel.Vicinity, request.Channel);
        Assert.Equal(string.Empty, request.RecipientControllerId);
        Assert.Equal("hello nearby", request.Text);
    }

    [Theory]
    [InlineData(ChatChannel.Clan)]
    [InlineData(ChatChannel.Kingdom)]
    public void SetGroupChannelMembership_FactionChanges_ClearPreviousGroupHistory(ChatChannel channel)
    {
        var vm = new ChatVM(_ => { }, () => "local");
        string originalClanId = channel == ChatChannel.Clan ? "clan-a" : null;
        string originalKingdomId = channel == ChatChannel.Kingdom ? "kingdom-a" : null;
        vm.SetGroupChannelMembership(originalClanId, originalKingdomId);
        vm.SetOpen(true);

        vm.Receive(new NetworkChatMessage(
            channel,
            "other-controller",
            "Other Hero",
            string.Empty,
            string.Empty,
            "old faction line"));

        var groupChannel = vm.Channels.Single(candidate =>
            channel == ChatChannel.Clan ? candidate.IsClan : candidate.IsKingdom);
        Assert.True(groupChannel.HasUnreadMessages);

        vm.SetGroupChannelMembership(originalClanId, originalKingdomId);
        groupChannel.ExecuteSelection();
        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("old faction line"));
        vm.SetOpen(false);
        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("old faction line"));

        vm.SetGroupChannelMembership(
            channel == ChatChannel.Clan ? "clan-b" : originalClanId,
            channel == ChatChannel.Kingdom ? "kingdom-b" : originalKingdomId);

        Assert.False(groupChannel.HasUnreadMessages);
        Assert.Empty(vm.VisibleLines);

        vm.SetOpen(true);
        Assert.Empty(vm.VisibleLines);
    }

    [Fact]
    public void ActionSend_ClanChannel_SendsClanRequest()
    {
        var sent = new List<NetworkSendChatMessage>();
        var vm = new ChatVM(sent.Add, () => "local");
        vm.SetGroupChannelMembership("clan-1", null);
        vm.Channels.Single(channel => channel.IsClan).ExecuteSelection();
        vm.WrittenText = "for the clan";

        vm.ActionSend();

        var request = Assert.Single(sent);
        Assert.Equal(ChatChannel.Clan, request.Channel);
        Assert.Equal("for the clan", request.Text);
    }

    [Fact]
    public void ActionSend_KingdomChannel_SendsKingdomRequest()
    {
        var sent = new List<NetworkSendChatMessage>();
        var vm = new ChatVM(sent.Add, () => "local");
        vm.SetGroupChannelMembership(null, "kingdom-1");
        vm.Channels.Single(channel => channel.IsKingdom).ExecuteSelection();
        vm.WrittenText = "for the realm";

        vm.ActionSend();

        var request = Assert.Single(sent);
        Assert.Equal(ChatChannel.Kingdom, request.Channel);
        Assert.Equal("for the realm", request.Text);
    }

    [Fact]
    public void Receive_ClanMessage_ShowsInClosedFeed_NotInAll()
    {
        var vm = new ChatVM(_ => { }, () => "local");

        vm.Receive(new NetworkChatMessage(
            ChatChannel.Clan,
            "other-controller",
            "Other Hero",
            string.Empty,
            string.Empty,
            "rally at the keep"));

        // Tab listing stays membership-owned. History still feeds the closed panel.
        Assert.DoesNotContain(vm.Channels, channel => channel.IsClan);
        Assert.False(vm.IsOpen);
        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[Clan] Other Hero: rally at the keep"));

        vm.SetOpen(true);
        Assert.DoesNotContain(vm.VisibleLines, line => line.Text.Contains("[Clan]"));

        vm.SetGroupChannelMembership("clan-1", null);
        vm.Channels.Single(channel => channel.IsClan).ExecuteSelection();
        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[Clan] Other Hero: rally at the keep"));
    }

    [Fact]
    public void Receive_KingdomMessage_ShowsInClosedFeed_NotInAll()
    {
        var vm = new ChatVM(_ => { }, () => "local");

        vm.Receive(new NetworkChatMessage(
            ChatChannel.Kingdom,
            "other-controller",
            "Other Hero",
            string.Empty,
            string.Empty,
            "hold the pass"));

        Assert.DoesNotContain(vm.Channels, channel => channel.IsKingdom);
        Assert.False(vm.IsOpen);
        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[Kingdom] Other Hero: hold the pass"));

        vm.SetOpen(true);
        Assert.DoesNotContain(vm.VisibleLines, line => line.Text.Contains("[Kingdom]"));

        vm.SetGroupChannelMembership(null, "kingdom-1");
        vm.Channels.Single(channel => channel.IsKingdom).ExecuteSelection();
        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[Kingdom] Other Hero: hold the pass"));
    }

    [Fact]
    public void Receive_SystemWithEmptyRecipient_GoesToSelectedChannel()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.SetOpen(true);
        vm.SetGroupChannelMembership(null, "kingdom-1");
        vm.Channels.Single(channel => channel.IsKingdom).ExecuteSelection();

        vm.Receive(new NetworkChatMessage(
            ChatChannel.System,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            "You are not in a kingdom."));

        Assert.Contains(vm.VisibleLines, line => line.Text == "[Chat] You are not in a kingdom.");
        vm.Channels.Single(channel => channel.IsGlobal).ExecuteSelection();
        Assert.DoesNotContain(vm.VisibleLines, line => line.Text.Contains("You are not in a kingdom."));
    }

    [Fact]
    public void Receive_SystemWithEmptyRecipient_OnAll_GoesToGlobal()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.SetOpen(true);
        Assert.True(vm.Channels.Single(channel => channel.IsAll).IsSelected);

        vm.Receive(new NetworkChatMessage(
            ChatChannel.System,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            "You are not in a clan."));

        var systemLine = Assert.Single(vm.VisibleLines);
        Assert.Equal("[Chat] You are not in a clan.", systemLine.Text);
        vm.SetOpen(false);
        vm.Tick(10.25f);
        Assert.Equal(0.5f, systemLine.Alpha, 3);
        vm.SetOpen(true);
        vm.Channels.Single(channel => channel.IsGlobal).ExecuteSelection();
        Assert.Contains(vm.VisibleLines, line => line.Text == "[Chat] You are not in a clan.");
        vm.Channels.Single(channel => channel.IsEvents).ExecuteSelection();
        Assert.DoesNotContain(vm.VisibleLines, line => line.Text.Contains("You are not in a clan."));
    }

    [Fact]
    public void Receive_SystemWithEmptyRecipient_OnEvents_GoesToGlobal()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.SetOpen(true);
        vm.Channels.Single(channel => channel.IsEvents).ExecuteSelection();

        vm.Receive(new NetworkChatMessage(
            ChatChannel.System,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            "You are not in a clan."));

        Assert.DoesNotContain(vm.VisibleLines, line => line.Text.Contains("You are not in a clan."));
        vm.Channels.Single(channel => channel.IsGlobal).ExecuteSelection();
        Assert.Contains(vm.VisibleLines, line => line.Text == "[Chat] You are not in a clan.");
    }

    [Fact]
    public void ReceiveEvent_AppendsToEventsAndAll_NotGlobal()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.AddParticipant("other-controller", "Other Hero");
        vm.Channels.Single(channel => channel.ControllerId == "other-controller").ExecuteSelection();

        vm.ReceiveEvent("You received 2000 denars.", Color.White);

        Assert.False(vm.IsOpen);
        Assert.Contains(vm.VisibleLines, line => line.Text == "You received 2000 denars." && !line.IsPlayerChat);

        vm.SetOpen(true);
        Assert.DoesNotContain(vm.VisibleLines, line => line.Text == "You received 2000 denars.");

        vm.Channels.Single(channel => channel.IsGlobal).ExecuteSelection();
        Assert.DoesNotContain(vm.VisibleLines, line => line.Text == "You received 2000 denars.");

        vm.Channels.Single(channel => channel.IsEvents).ExecuteSelection();
        Assert.Contains(vm.VisibleLines, line => line.Text == "You received 2000 denars.");

        vm.Channels.Single(channel => channel.IsAll).ExecuteSelection();
        Assert.Contains(vm.VisibleLines, line => line.Text == "You received 2000 denars.");
    }

    [Fact]
    public void Receive_GlobalChat_AppearsOnGlobalAndAll_NotEvents()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.SetOpen(true);

        vm.Receive(new NetworkChatMessage(
            ChatChannel.Global,
            "local",
            "Local Hero",
            string.Empty,
            string.Empty,
            "hello everyone"));

        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[Global] Local Hero: hello everyone"));

        vm.Channels.Single(channel => channel.IsEvents).ExecuteSelection();
        Assert.DoesNotContain(vm.VisibleLines, line => line.IsPlayerChat);

        vm.Channels.Single(channel => channel.IsGlobal).ExecuteSelection();
        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[Global] Local Hero: hello everyone"));
    }

    [Fact]
    public void ActionSend_EventsChannel_DoesNotSend()
    {
        var sent = new List<NetworkSendChatMessage>();
        var vm = new ChatVM(sent.Add, () => "local");
        vm.SetOpen(true);
        vm.Channels.Single(channel => channel.IsEvents).ExecuteSelection();
        vm.WrittenText = "should not send";

        vm.ActionSend();

        Assert.Empty(sent);
        Assert.Equal("should not send", vm.WrittenText);
        Assert.False(vm.IsChatInputEnabled);
    }

    [Fact]
    public void IsChatInputEnabled_FalseOnEvents_TrueOnGlobalWhenOpen()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        Assert.False(vm.IsChatInputEnabled);

        vm.SetOpen(true);
        Assert.True(vm.IsChatInputEnabled);

        vm.Channels.Single(channel => channel.IsEvents).ExecuteSelection();
        Assert.False(vm.IsChatInputEnabled);

        vm.Channels.Single(channel => channel.IsGlobal).ExecuteSelection();
        Assert.True(vm.IsChatInputEnabled);
    }

    [Fact]
    public void Receive_DirectWhileOpenOnAll_MarksUnreadAndOmitsFromAll()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.SetOpen(true);

        vm.Receive(new NetworkChatMessage(
            ChatChannel.Direct,
            "other-controller",
            "Other Hero",
            "local",
            "Local Hero",
            "meet me in Pravend"));

        var direct = vm.Channels.Single(channel => channel.ControllerId == "other-controller");
        Assert.True(direct.HasUnreadMessages);
        Assert.DoesNotContain(vm.VisibleLines, line => line.Text.Contains("[From Other Hero]"));

        vm.SetOpen(false);

        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[From Other Hero] Other Hero: meet me in Pravend"));
    }

    [Fact]
    public void Receive_GlobalWhileClosedOnGlobalTab_StillShowsInPassiveFeed()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        int pinRequests = 0;
        vm.FeedScrolledToBottomRequested += () => pinRequests++;

        vm.SetOpen(true);
        vm.Channels.Single(channel => channel.IsGlobal).ExecuteSelection();
        vm.SetOpen(false);
        int pinsAfterClose = pinRequests;

        vm.Receive(new NetworkChatMessage(
            ChatChannel.Global,
            "local",
            "Local Hero",
            string.Empty,
            string.Empty,
            "still visible closed"));

        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[Global] Local Hero: still visible closed"));
        Assert.True(pinRequests > pinsAfterClose);
    }

    [Fact]
    public void SetOpen_False_RebuildsPassiveAllFeedAndRequestsPin()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        int pinRequests = 0;
        vm.FeedScrolledToBottomRequested += () => pinRequests++;

        vm.ReceiveEvent("map event", Color.White);
        vm.SetOpen(true);
        vm.Channels.Single(channel => channel.IsGlobal).ExecuteSelection();
        Assert.DoesNotContain(vm.VisibleLines, line => line.Text == "map event");

        int pinsBeforeClose = pinRequests;
        vm.SetOpen(false);

        Assert.Contains(vm.VisibleLines, line => line.Text == "map event");
        Assert.True(pinRequests > pinsBeforeClose);
    }

    [Fact]
    public void ActionToggleMute_SelectedPlayer_UpdatesChannelAndButtonState()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.AddParticipant("other-controller", "Other Hero");
        var direct = vm.Channels.Single(channel => channel.ControllerId == "other-controller");

        Assert.False(vm.IsMuteButtonVisible);

        direct.ExecuteSelection();

        Assert.True(vm.IsMuteButtonVisible);
        Assert.Equal("Mute", vm.MuteButtonText);

        vm.ActionToggleMute();

        Assert.True(direct.IsMuted);
        Assert.Equal("Unmute", vm.MuteButtonText);
        Assert.Equal("Other Hero (Muted)", direct.Name);

        vm.ActionToggleMute();

        Assert.False(direct.IsMuted);
        Assert.Equal("Mute", vm.MuteButtonText);
        Assert.Equal("Other Hero", direct.Name);
    }

    [Fact]
    public void Receive_FromMutedPlayer_SuppressesGlobalAndDirectMessages()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.AddParticipant("muted-controller", "Muted Hero");
        var global = vm.Channels.Single(channel => channel.IsGlobal);
        var muted = vm.Channels.Single(channel => channel.ControllerId == "muted-controller");
        muted.ExecuteSelection();
        vm.ActionToggleMute();
        global.ExecuteSelection();

        vm.Receive(new NetworkChatMessage(
            ChatChannel.Global,
            "muted-controller",
            "Muted Hero",
            string.Empty,
            string.Empty,
            "global noise"));
        vm.Receive(new NetworkChatMessage(
            ChatChannel.Direct,
            "muted-controller",
            "Muted Hero",
            "local",
            "Local Hero",
            "direct noise"));

        Assert.Empty(vm.VisibleLines);
        Assert.False(muted.HasUnreadMessages);

        muted.ExecuteSelection();
        Assert.Empty(vm.VisibleLines);

        vm.ActionToggleMute();
        global.ExecuteSelection();
        vm.Receive(new NetworkChatMessage(
            ChatChannel.Global,
            "muted-controller",
            "Muted Hero",
            string.Empty,
            string.Empty,
            "audible again"));

        Assert.Contains(vm.VisibleLines, line => line.Text.Contains("[Global] Muted Hero: audible again"));
    }

    [Fact]
    public void SetParticipants_ReplacesOfflineChannelsAndSelectsAllFallback()
    {
        var vm = new ChatVM(_ => { }, () => "local");
        vm.SetParticipants(new[]
        {
            (ControllerId: "offline", DisplayName: "Offline Hero"),
            (ControllerId: "online", DisplayName: "Online Hero"),
        });
        vm.Channels.Single(channel => channel.ControllerId == "offline").ExecuteSelection();

        vm.SetParticipants(new[]
        {
            (ControllerId: "online", DisplayName: "Online Hero"),
        });

        Assert.DoesNotContain(vm.Channels, channel => channel.ControllerId == "offline");
        Assert.Contains(vm.Channels, channel => channel.ControllerId == "online");
        Assert.True(vm.Channels.Single(channel => channel.IsAll).IsSelected);
    }

    [Theory]
    [InlineData(0f, ChatVM.DefaultChatBoxSizeX)]
    [InlineData(-10f, ChatVM.DefaultChatBoxSizeX)]
    [InlineData(200f, ChatVM.MinChatBoxSizeX)]
    [InlineData(400f, ChatVM.MinChatBoxSizeX)]
    [InlineData(700f, ChatVM.MaxChatBoxSizeX)]
    [InlineData(900f, ChatVM.MaxChatBoxSizeX)]
    [InlineData(500f, 500f)]
    public void ClampSizeX_ClampsToConfiguredBounds(float input, float expected)
    {
        Assert.Equal(expected, ChatVM.ClampSizeX(input));
    }

    [Theory]
    [InlineData(0f, ChatVM.DefaultChatBoxSizeY)]
    [InlineData(-10f, ChatVM.DefaultChatBoxSizeY)]
    [InlineData(100f, ChatVM.MinChatBoxSizeY)]
    [InlineData(500f, ChatVM.MaxChatBoxSizeY)]
    [InlineData(900f, ChatVM.MaxChatBoxSizeY)]
    [InlineData(300f, 300f)]
    public void ClampSizeY_ClampsToConfiguredBounds(float input, float expected)
    {
        Assert.Equal(expected, ChatVM.ClampSizeY(input));
    }
}
