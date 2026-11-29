using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem.Party;

namespace E2E.Tests.Util;

/// <summary>Runs a test callback around one party's native membership setter.</summary>
internal sealed class BattlePartyAttachScope : IDisposable
{
    [ThreadStatic]
    private static BattlePartyAttachScope? active;
    private readonly Harmony harmony = new($"before-battle-party-attach.{Guid.NewGuid()}");
    private readonly MethodInfo attach = AccessTools.PropertySetter(typeof(PartyBase), nameof(PartyBase.MapEventSide));
    private readonly PartyBase party;
    private readonly Action? beforeAttach;
    private readonly Action? afterAttach;

    public BattlePartyAttachScope(PartyBase party, Action? beforeAttach = null, Action? afterAttach = null)
    {
        this.party = party;
        this.beforeAttach = beforeAttach;
        this.afterAttach = afterAttach;
        harmony.Patch(attach,
            prefix: new HarmonyMethod(typeof(BattlePartyAttachScope), nameof(BeforeAttach)),
            postfix: new HarmonyMethod(typeof(BattlePartyAttachScope), nameof(AfterAttach)));
        active = this;
    }

    public void Dispose()
    {
        active = null;
        harmony.Unpatch(attach, HarmonyPatchType.All, harmony.Id);
    }

    private static void BeforeAttach(PartyBase __instance)
    {
        if (active != null && ReferenceEquals(active.party, __instance))
            active.beforeAttach?.Invoke();
    }

    private static void AfterAttach(PartyBase __instance)
    {
        if (active != null && ReferenceEquals(active.party, __instance))
            active.afterAttach?.Invoke();
    }
}
