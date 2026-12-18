using GameInterface.Services.MapEvents;
using System;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace Missions.Battles;

/// <summary>An outside host can start an army without opening its private deployment view.</summary>
internal sealed class ArmyReadyInquiry : IDisposable
{
    private readonly IArmyPlanCoordinator plans;
    private BattleArmy current;

    public ArmyReadyInquiry(IArmyPlanCoordinator plans)
    {
        this.plans = plans;
        plans.PermissionsChanged += Refresh;
    }

    public void Dispose()
    {
        plans.PermissionsChanged -= Refresh;
        Hide();
    }

    private void Refresh()
    {
        var army = plans.OutsideFallback;
        if (army == current) return;
        Hide();
        current = army;
        if (army == null) return;
        var question = plans.HasLayout(army)
            ? new TextObject("{=str_coop_army_start}Start the battle with the last confirmed deployment?")
            : new TextObject("{=str_coop_army_start_ai}Start the battle with the army under AI control?");
        InformationManager.ShowInquiry(new InquiryData(
            new TextObject("{=str_coop_army_fallback}Army leader disconnected").ToString(),
            question.ToString(), true, false, new TextObject("{=SYYOSOoa}Ready").ToString(), null, () =>
            {
                if (current != army) return;
                current = null;
                plans.FreezeFallback(army);
            }, null));
    }

    private void Hide()
    {
        if (current == null) return;
        current = null;
        InformationManager.HideInquiry();
    }
}
