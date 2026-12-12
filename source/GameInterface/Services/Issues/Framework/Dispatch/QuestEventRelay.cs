using GameInterface.Services.Issues.Framework.Interface;
using System;
using System.Collections.Concurrent;
using System.Reflection;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Dispatch;

internal class QuestEventRelay : IQuestEventRelay
{
    private static readonly ConcurrentDictionary<(Type Quest, string Listener), MethodInfo> Listeners =
        new ConcurrentDictionary<(Type Quest, string Listener), MethodInfo>();
    private static readonly ConcurrentDictionary<(Type Quest, string Listener), byte> MissingListeners =
        new ConcurrentDictionary<(Type Quest, string Listener), byte>();

    private readonly IOutcomeDispatcher dispatcher;
    private readonly IQuestTypeRegistry registry;
    private readonly IIssueCancellationCoordinator cancellation;

    public QuestEventRelay(IOutcomeDispatcher dispatcher, IQuestTypeRegistry registry, IIssueCancellationCoordinator cancellation)
    {
        this.dispatcher = dispatcher;
        this.registry = registry;
        this.cancellation = cancellation;
    }

    public void Relay(string listenerName, Type[] parameterTypes, params object[] arguments)
    {
        dispatcher.RunAsOwners<QuestBase>(quest => InvokeListener(quest, listenerName, parameterTypes, arguments));
    }

    public void RelayToOwner(Hero owner, string listenerName, Type[] parameterTypes, params object[] arguments)
    {
        dispatcher.RunAsOwner<QuestBase>(owner, quest => InvokeListener(quest, listenerName, parameterTypes, arguments));
    }

    private void InvokeListener(QuestBase quest, string listenerName, Type[] parameterTypes, object[] arguments)
    {
        var issue = quest.QuestGiver?.Issue;
        if (issue?.IssueQuest != quest || !registry.IsRegistered(issue.GetType()))
        {
            return;
        }

        // Which quests have the listener is only known at runtime, so it is looked up by its vanilla name
        var key = (Quest: quest.GetType(), Listener: listenerName);
        if (MissingListeners.ContainsKey(key)) return;

        if (!Listeners.TryGetValue(key, out var listener))
        {
            listener = FindListener(key.Quest, key.Listener, parameterTypes);
            if (listener == null)
            {
                MissingListeners.TryAdd(key, 0);
                return;
            }

            Listeners.TryAdd(key, listener);
        }

        if (listenerName == "OnHeroKilled" && cancellation.IsPending(issue))
        {
            // Only the giver's death belongs to this retry. Other quests already heard the event.
            if (quest.QuestGiver == (Hero)arguments[0])
                cancellation.DeferGiverDeath(issue, () => listener.Invoke(quest, arguments));
            return;
        }

        listener.Invoke(quest, arguments);
    }

    // GetMethod does not return a private method declared on a base type, so each type is asked for its own
    private static MethodInfo FindListener(Type questType, string listenerName, Type[] parameterTypes)
    {
        for (var type = questType; type != null && type != typeof(QuestBase); type = type.BaseType)
        {
            var listener = type.GetMethod(
                listenerName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                null,
                parameterTypes,
                null);

            if (listener != null)
            {
                return listener;
            }
        }

        return null;
    }
}
