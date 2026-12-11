using Common.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.UI.CoopOptions.Providers.ChatTab.Sections;
using System;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.ChatTab;

public class ChatOptionsTabProvider : ICoopOptionsTabProvider
{
    public const string TabId = "ChatTab";
    public static string TabName => new TextObject("{=str_coop_options_tab_chat}Chat").ToString();

    public string Id => TabId;
    public bool IsAvailable(ModOptions modOptions) => true;

    public CoopOptionsTabVM CreateTab(
        CoopOptionsData options,
        IMessageBroker messageBroker,
        Action<CoopOptionsTabVM> onSelect)
    {
        return new CoopOptionsTabVM(
            Id,
            TabName,
            new CoopOptionsSectionVM[]
            {
                new ChatSection(GetShowChatOrDefault(options), messageBroker)
            },
            onSelect);
    }

    public static bool GetShowChatOrDefault(CoopOptionsData options)
    {
        var sectionOptions =
            (options ?? new CoopOptionsData()).GetSectionOrDefault(
                TabId,
                ChatSection.SectionId,
                new ChatSectionOptions());
        return sectionOptions.GetShowChatOrDefault();
    }
}
