using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using HarmonyLib;
using SandBox.GauntletUI.Map;
using SandBox.GauntletUI.Missions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection.Barter;

namespace GameInterface.Services.Barters.Patches;

[HarmonyPatch]
internal class PlayerPartyBarterViewPatches
{
    // The map view opens trades on land, the mission view opens them at sea.
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(GauntletMapConversationBarterView), nameof(GauntletMapConversationBarterView.CreateBarterView));
        yield return AccessTools.Method(typeof(MissionGauntletBarterView), nameof(MissionGauntletBarterView.OnBarterBegin));
    }

    // The Troops and Ships columns bind to lists only PlayerPartyBarterVM has, so a player trade builds the screen on it.
    [HarmonyTranspiler]
    static IEnumerable<CodeInstruction> CreateBarterVMTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var barterVMConstructor = AccessTools.Constructor(typeof(BarterVM), new[] { typeof(BarterData) });
        var codes = instructions.ToList();
        var constructions = codes.Where(code => code.Is(OpCodes.Newobj, barterVMConstructor)).ToList();
        if (constructions.Count != 1)
            throw new InvalidOperationException($"Expected one BarterVM construction in {original.DeclaringType.Name}.{original.Name}, found {constructions.Count}");

        constructions[0].opcode = OpCodes.Call;
        constructions[0].operand = AccessTools.Method(typeof(PlayerPartyBarterViewPatches), nameof(CreateBarterVM));
        return codes;
    }

    private static BarterVM CreateBarterVM(BarterData args)
    {
        if (ContainerProvider.TryResolve<IPlayerPartyTradeContext>(out var trade) && trade.IsActive)
            return new PlayerPartyBarterVM(args, trade);

        return new BarterVM(args);
    }
}
