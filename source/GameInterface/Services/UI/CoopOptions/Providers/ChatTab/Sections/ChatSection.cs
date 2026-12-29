using Coop.Api.Messaging;
using GameInterface.Services.UI.Messages;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.ChatTab.Sections;

public class ChatSection : CoopOptionsSectionVM
{
    internal static TextObject Title => new TextObject("{=str_coop_options_tab_chat}Chat");

    public const string SectionId = "ChatSection";

    private readonly IMessageBroker messageBroker;
    private bool showChat;

    public ChatSection(bool showChat, IMessageBroker messageBroker)
    {
        this.showChat = showChat;
        this.messageBroker = messageBroker;
    }

    public override string Id => SectionId;
    public string TitleText => Title.ToString();
    public string DescriptionText => new TextObject("{=str_coop_options_chat_description}" +
        "Configure co-op player chat. Game event lines still show in the bottom-left log.").ToString();
    public string ShowChatText => new TextObject("{=str_coop_options_show_player_chat}Show Player Chat").ToString();

    [DataSourceProperty]
    public bool ShowChat
    {
        get => showChat;
        set
        {
            if (showChat == value) return;

            showChat = value;
            OnPropertyChanged(nameof(ShowChat));
        }
    }

    public override void Apply(string tabId, CoopOptionsData options)
    {
        options.SetSection(
            tabId,
            Id,
            new ChatSectionOptions { ShowChat = showChat });
    }

    public override void AfterApply()
    {
        messageBroker.Publish(this, new ChatVisibilitySelected(showChat));
    }
}
