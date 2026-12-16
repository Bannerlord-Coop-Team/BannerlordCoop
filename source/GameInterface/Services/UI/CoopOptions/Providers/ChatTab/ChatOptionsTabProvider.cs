using Coop.Api.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.UI.CoopOptions.Providers.ChatTab.Sections;
using System;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.ChatTab;

public class ChatOptionsTabProvider : ICoopOptionsTabProvider
{
    public const string TabId = "ChatTab";
    public static TextObject TabName => ChatSection.Title;

    public string Id => TabId;
    public bool IsAvailable(ModOptions modOptions) => true;

    public CoopOptionsTabVM CreateTab(
        CoopOptionsData options,
        IMessageBroker messageBroker,
        Action<CoopOptionsTabVM> onSelect)
    {
        return new CoopOptionsTabVM(
            Id,
            TabName.ToString(),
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
