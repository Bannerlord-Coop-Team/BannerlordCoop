using Common.Messaging;
using E2E.Tests.Environment.Mock;
using GameInterface.Services.MapEvents.Messages.Start;
using HarmonyLib;
using System.Reflection;

namespace E2E.Tests.Util;

/// <summary>Models the packet serializer throwing before the battle join request is queued.</summary>
internal sealed class BattleJoinSendFailureScope : IDisposable
{
    private readonly Harmony harmony = new($"join-send-failure.{Guid.NewGuid()}");
    private readonly MethodInfo send = AccessTools.Method(typeof(MockNetworkBase), nameof(MockNetworkBase.SendAll), new[] { typeof(IMessage) });

    public BattleJoinSendFailureScope()
    {
        harmony.Patch(send, prefix: new HarmonyMethod(typeof(BattleJoinSendFailureScope), nameof(ThrowOnBattleJoinSend)));
    }

    public void Dispose() => harmony.Unpatch(send, HarmonyPatchType.Prefix, harmony.Id);

    private static void ThrowOnBattleJoinSend(IMessage message)
    {
        if (message is NetworkRequestJoinBattle)
            throw new InvalidOperationException("Test battle join send failure");
    }
}
