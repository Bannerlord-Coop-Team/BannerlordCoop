using Coop.Api.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.Voice;
using GameInterface.Services.UI.CoopOptions.Providers.VoiceTab.Sections;
using System;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.CoopOptions.Providers.VoiceTab;

public sealed class VoiceOptionsTabProvider : ICoopOptionsTabProvider
{
    public const string TabId = "VoiceTab";
    public static TextObject TabName => new TextObject("{=str_coop_options_tab_voice}Voice");
    private readonly IVoiceClient client;
    private readonly ICoopOptionsStore store;
    public VoiceOptionsTabProvider(IVoiceClient client, ICoopOptionsStore store)
    {
        this.client = client;
        this.store = store;
    }
    public string Id => TabId;
    public bool IsAvailable(ModOptions modOptions) => true;

    public CoopOptionsTabVM CreateTab(CoopOptionsData options, IMessageBroker messageBroker, Action<CoopOptionsTabVM> onSelect)
    {
        return new(Id, TabName.ToString(), new[] { new VoiceSection(client, Load(options), store) }, onSelect);
    }

    public static VoiceSettings Load(CoopOptionsData options)
        => (options ?? new CoopOptionsData()).GetSectionOrDefault(TabId, VoiceSection.SectionId, new VoiceSettings());
}
