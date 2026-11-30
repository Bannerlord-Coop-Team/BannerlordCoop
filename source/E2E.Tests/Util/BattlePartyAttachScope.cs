using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem.Party;

namespace E2E.Tests.Util;

/// <summary>Runs a test callback before one party's native membership setter.</summary>
internal sealed class BattlePartyAttachScope : IDisposable
{
    [ThreadStatic]
    private static BattlePartyAttachScope? active;
    private readonly Harmony harmony = new($"before-battle-party-attach.{Guid.NewGuid()}");
    private readonly MethodInfo attach = AccessTools.PropertySetter(typeof(PartyBase), nameof(PartyBase.MapEventSide));
    private readonly PartyBase party;
    private readonly Action beforeAttach;

    public BattlePartyAttachScope(PartyBase party, Action beforeAttach)
    {
        this.party = party;
        this.beforeAttach = beforeAttach;
        harmony.Patch(attach, prefix: new HarmonyMethod(typeof(BattlePartyAttachScope), nameof(BeforeAttach)));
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
            active.beforeAttach();
    }
}
