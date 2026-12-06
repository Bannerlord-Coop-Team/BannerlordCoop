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

    /// <summary>
    /// Whether the method rides the reliable message stream, ReliableOrdered or ReliableUnordered, so buffered messages
    /// must flush ahead of it to keep their send order.
    /// </summary>
    public static bool IsReliableStream(this DeliveryMethod deliveryMethod) =>
        deliveryMethod == DeliveryMethod.ReliableOrdered ||
        deliveryMethod == DeliveryMethod.ReliableUnordered;
}
