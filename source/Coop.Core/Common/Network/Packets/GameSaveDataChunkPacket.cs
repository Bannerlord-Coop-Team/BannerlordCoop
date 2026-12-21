using Common.PacketHandlers;
using GameInterface.Services.Alleys;
using GameInterface.Services.BloodFeuds;
using GameInterface.Services.CampaignService.Data;
using GameInterface.Services.Caravans;
using GameInterface.Services.Clans;
using GameInterface.Services.Companions;
using System.Collections.Generic;
using GameInterface.Services.Heroes;
using GameInterface.Services.Inventory;
using GameInterface.Services.Inventory.TradeSkills;
using GameInterface.Services.MobileParties;
using GameInterface.Services.NavalDLC;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.OrderOfBattle;
using GameInterface.Services.Smithing;
using GameInterface.Services.ViewData;
using GameInterface.Services.Workshops;
using LiteNetLib;
using ProtoBuf;

namespace Coop.Core.Common.Network.Packets;

/// <summary>
/// Carries one bounded chunk of the compressed campaign transfer save.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct GameSaveDataChunkPacket : IPacket
{
    public const int ChunkSize = 64 * 1024;

    public readonly PacketType PacketType => PacketType.SaveDataChunk;

    public readonly DeliveryMethod DeliveryMethod => DeliveryMethod.ReliableOrdered;

    [ProtoMember(1)]
    public readonly int TransferId;

    [ProtoMember(2)]
    public readonly int ChunkIndex;

    [ProtoMember(3)]
    public readonly int ChunkCount;

    [ProtoMember(4)]
    public readonly int CompressedSize;

    [ProtoMember(5)]
    public readonly int UncompressedSize;

    [ProtoMember(6)]
    public readonly byte[] ChunkData;

    [ProtoMember(7)]
    public readonly string CampaignID;

    [ProtoMember(8)]
    public readonly CraftingPlayerData CraftingPlayerData;

    [ProtoMember(9)]
    public readonly WorkshopPlayerData WorkshopPlayerData;

    [ProtoMember(10)]
    public readonly CaravansPlayerData CaravansPlayerData;

    [ProtoMember(11)]
    public readonly AlleyPlayerData AlleyPlayerData;

    [ProtoMember(12)]
    public readonly InteractionsPlayerData InteractionsPlayerData;

    [ProtoMember(13)]
    public readonly TradePlayerData TradePlayerData;

    [ProtoMember(14)]
    public readonly InventoryPlayerData InventoryPlayerData;

    [ProtoMember(15)]
    public readonly HeroMeetingData HeroMeetingData;

    [ProtoMember(16)]
    public readonly AgingPlayerData AgingPlayerData;

    [ProtoMember(17)]
    public readonly AttachmentIdMap AttachmentIdMap;

    [ProtoMember(18)]
    public readonly ServerOptions ServerOptions;

    [ProtoMember(19)]
    public readonly Dictionary<string, ClanFinanceSettings> ClanFinance;

    [ProtoMember(20)]
    public readonly OrderOfBattlePlayerData OrderOfBattlePlayerData;
    [ProtoMember(21)]
    public readonly NavalPlayerData NavalPlayerData;
    [ProtoMember(22)]
    public readonly string[] HeldLootShipIds;

    [ProtoMember(23)]
    public readonly ViewDataPlayerData ViewDataPlayerData;

    [ProtoMember(24)]
    public readonly BloodFeudPlayerData BloodFeudPlayerData;

    [ProtoMember(25)]
    public readonly CompanionPlayerData CompanionPlayerData;

    public GameSaveDataChunkPacket(
        int transferId,
        int chunkIndex,
        int chunkCount,
        int compressedSize,
        int uncompressedSize,
        byte[] chunkData,
        string campaignID,
        CraftingPlayerData craftingPlayerData,
        WorkshopPlayerData workshopPlayerData,
        CaravansPlayerData caravansPlayerData,
        AlleyPlayerData alleyPlayerData,
        InteractionsPlayerData interactionsPlayerData,
        TradePlayerData tradePlayerData,
        InventoryPlayerData inventoryPlayerData,
        HeroMeetingData heroMeetingData,
        AgingPlayerData agingPlayerData,
        NavalPlayerData navalPlayerData,
        AttachmentIdMap attachmentIdMap,
        ServerOptions serverOptions,
        Dictionary<string, ClanFinanceSettings> clanFinance = null,
        OrderOfBattlePlayerData orderOfBattlePlayerData = null,
        string[] heldLootShipIds = null,
        ViewDataPlayerData viewDataPlayerData = null,
        BloodFeudPlayerData bloodFeudPlayerData = null,
        CompanionPlayerData companionPlayerData = null)
    {
        TransferId = transferId;
        ChunkIndex = chunkIndex;
        ChunkCount = chunkCount;
        CompressedSize = compressedSize;
        UncompressedSize = uncompressedSize;
        ChunkData = chunkData;
        CampaignID = campaignID;
        CraftingPlayerData = craftingPlayerData;
        WorkshopPlayerData = workshopPlayerData;
        CaravansPlayerData = caravansPlayerData;
        AlleyPlayerData = alleyPlayerData;
        InteractionsPlayerData = interactionsPlayerData;
        TradePlayerData = tradePlayerData;
        InventoryPlayerData = inventoryPlayerData;
        HeroMeetingData = heroMeetingData;
        AgingPlayerData = agingPlayerData;
        NavalPlayerData = navalPlayerData;
        AttachmentIdMap = attachmentIdMap;
        ServerOptions = serverOptions;
        ClanFinance = clanFinance;
        OrderOfBattlePlayerData = orderOfBattlePlayerData;
        HeldLootShipIds = heldLootShipIds;
        ViewDataPlayerData = viewDataPlayerData;
        BloodFeudPlayerData = bloodFeudPlayerData;
        CompanionPlayerData = companionPlayerData;
    }
}
