using LiteNetLib;

namespace Common.PacketHandlers
{
    public enum PacketType
    {
        Invalid,
        PacketWrapper,
        Message,
        Example,
        Test,
        Movement,
        RequestMobilePartyMovement,
        UpdateMobilePartyMovement,
        RequestUpdatePartyBehavior,
        FieldAutoSync,
        PropertyAutoSync,
        SaveDataChunk = 12, // 11 was the unchunked save packet.
        Relay,
        AgentAction,
        MountMovement,
        AggregateMessage,
        CampaignTime,
        CompressedMovement = 19, // 18 was the standalone agent equipment packet.
        Voice
    }

    public interface IPacket
    {
        PacketType PacketType { get; }
        DeliveryMethod DeliveryMethod { get; }
    }
}
