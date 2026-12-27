using Coop.Api.Messaging;

namespace Coop.Core.Server.Services.Instances.Messages;

/// <summary>[Server] A battle no longer waits for one of its joins, or a member left its mission. The battle may be able to
/// end now.</summary>
public readonly struct BattleJoinsEnded : IEvent
{
    public readonly string InstanceId;
    /// <summary>The member who left the mission. Null when only a join ended.</summary>
    public readonly string DepartedControllerId;

    public BattleJoinsEnded(string instanceId, string departedControllerId)
    {
        InstanceId = instanceId;
        DepartedControllerId = departedControllerId;
    }
}
