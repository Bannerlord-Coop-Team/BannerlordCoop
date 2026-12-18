using GameInterface.Services.MapEvents;
using System;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace Missions.Battles;

/// <summary>Shows or withdraws the outside host's Ready action as membership changes.</summary>
public interface IArmyReadyInquiry : IDisposable
{
    void Refresh(BattleArmy army, bool hasLayout, Action<BattleArmy> ready);
}

/// <summary>An outside host can start an army without opening its private deployment view.</summary>
internal sealed class ArmyReadyInquiry : IArmyReadyInquiry
{
    private BattleArmy current;

    public void Refresh(BattleArmy army, bool hasLayout, Action<BattleArmy> ready)
    {
        if (army == current) return;
        Dispose();
        current = army;
        if (army == null) return;
        var question = hasLayout
            ? new TextObject("{=str_coop_army_start}Start the battle with the last confirmed deployment?")
            : new TextObject("{=str_coop_army_start_ai}Start the battle with the army under AI control?");
        InformationManager.ShowInquiry(new InquiryData(
            new TextObject("{=str_coop_army_fallback}Army leader disconnected").ToString(),
            question.ToString(), true, false, new TextObject("{=SYYOSOoa}Ready").ToString(), null, () =>
            {
                if (current != army) return;
                current = null;
                ready(army);
            }, null));
    }

    public void Dispose()
    {
        if (current == null) return;
        current = null;
        InformationManager.HideInquiry();
    }
}
