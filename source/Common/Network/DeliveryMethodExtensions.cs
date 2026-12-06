using LiteNetLib;

namespace Common.Network;

/// <summary>
/// Classifies LiteNetLib delivery methods.
/// </summary>
public static class DeliveryMethodExtensions
{
    /// <summary>Whether the method guarantees delivery: one of the Reliable* methods.</summary>
    public static bool IsReliable(this DeliveryMethod deliveryMethod) =>
        deliveryMethod == DeliveryMethod.ReliableOrdered ||
        deliveryMethod == DeliveryMethod.ReliableUnordered ||
        deliveryMethod == DeliveryMethod.ReliableSequenced;
}
