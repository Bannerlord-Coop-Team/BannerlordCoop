using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem.Party;

namespace E2E.Tests.Util;

/// <summary>Pauses a native battle attachment before the party's membership changes.</summary>
internal sealed class BeforeBattlePartyAttachScope : IDisposable
{
    [ThreadStatic]
    private static BeforeBattlePartyAttachScope? active;
    private readonly Harmony harmony = new($"before-battle-party-attach.{Guid.NewGuid()}");
    private readonly MethodInfo attach = AccessTools.PropertySetter(typeof(PartyBase), nameof(PartyBase.MapEventSide));
    private readonly PartyBase party;
    private readonly Action beforeAttach;

    public BeforeBattlePartyAttachScope(PartyBase party, Action beforeAttach)
    {
        this.party = party;
        this.beforeAttach = beforeAttach;
        harmony.Patch(attach, prefix: new HarmonyMethod(typeof(BeforeBattlePartyAttachScope), nameof(BeforeAttach)));
        active = this;
    }

    public void Dispose()
    {
        active = null;
        harmony.Unpatch(attach, HarmonyPatchType.Prefix, harmony.Id);
    }

    private static void BeforeAttach(PartyBase __instance)
    {
        if (active != null && ReferenceEquals(active.party, __instance))
            active.beforeAttach();
    }
}
