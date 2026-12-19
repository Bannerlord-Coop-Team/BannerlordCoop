using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>
/// The server's quests have no event listeners and clients do not run every world action, so the server runs
/// each registered quest's own vanilla listener for a world event, as the player that owns the quest.
/// </summary>
public interface IQuestEventRelay
{
    // Server: runs the listener with that name and parameters on every running registered quest that has one
    void Relay(string listenerName, Type[] parameterTypes, params object[] arguments);

    // Server: intercept runs inside each owner's scope, gets the checked issue and its bound listener, and returns true to defer or skip it
    void Relay(Func<IssueBase, Action, bool> intercept, string listenerName, Type[] parameterTypes, params object[] arguments);

    // Server: same, only on the quests that player owns, for an event about that player like a desertion
    void RelayToOwner(Hero owner, string listenerName, Type[] parameterTypes, params object[] arguments);
}
