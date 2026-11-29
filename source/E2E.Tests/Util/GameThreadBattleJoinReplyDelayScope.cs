using Common.Messaging;
using E2E.Tests.Environment.Mock;
using GameInterface.Services.MapEvents.Messages.Start;
using HarmonyLib;
using LiteNetLib;
using System.Reflection;

namespace E2E.Tests.Util;

/// <summary>Models a game-thread reply stalling before the network serializes it.</summary>
internal sealed class GameThreadBattleJoinReplyDelayScope : IDisposable
{
    [ThreadStatic]
    private static Action? delay;
    private readonly Harmony harmony = new($"battle-join-reply-delay.{Guid.NewGuid()}");
    private readonly MethodInfo send = AccessTools.Method(typeof(MockNetworkBase), nameof(MockNetworkBase.Send),
        new[] { typeof(NetPeer), typeof(IMessage) });

    public GameThreadBattleJoinReplyDelayScope(Action beforeGameThreadReply)
    {
        harmony.Patch(send, prefix: new HarmonyMethod(typeof(GameThreadBattleJoinReplyDelayScope), nameof(DelayGameThreadReply)));
        delay = beforeGameThreadReply;
    }

    public void Dispose()
    {
        delay = null;
        harmony.Unpatch(send, HarmonyPatchType.Prefix, harmony.Id);
    }

    private static void DelayGameThreadReply(IMessage message)
    {
        if (message is NetworkJoinBattleReply)
            delay?.Invoke();
    }
}
