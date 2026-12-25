using Common.Logging;
using Coop.Api.Messaging;
using Common.PacketHandlers;
using Coop.Core.Client.Messages;
using Coop.Core.Common.Network.Packets;
using GameInterface.Services.Alleys;
using GameInterface.Services.BloodFeuds;
using GameInterface.Services.CampaignService.Data;
using GameInterface.Services.Caravans;
using GameInterface.Services.Clans;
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
using Serilog;
using System;

namespace Coop.Core.Client.Services.Save.PacketHandlers;

/// <summary>
/// Reassembles the chunked transfer save and republishes it as the local save-data event.
/// </summary>
internal class GameSaveDataPacketHandler : IPacketHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<GameSaveDataPacketHandler>();

    public PacketType PacketType => PacketType.SaveDataChunk;

    private readonly IPacketManager packetManager;
    private readonly IMessageBroker messageBroker;
    private PendingTransfer currentTransfer;

    public GameSaveDataPacketHandler(IPacketManager packetManager, IMessageBroker messageBroker)
    {
        this.packetManager = packetManager;
        this.messageBroker = messageBroker;
        packetManager.RegisterPacketHandler(this);
        messageBroker.Subscribe<NetworkDisconnected>(HandleDisconnected);
    }

    public void Dispose()
    {
        packetManager.RemovePacketHandler(this);
        messageBroker.Unsubscribe<NetworkDisconnected>(HandleDisconnected);
        currentTransfer = null;
    }

    private void HandleDisconnected(MessagePayload<NetworkDisconnected> payload) => currentTransfer = null;

    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        GameSaveDataChunkPacket chunk = (GameSaveDataChunkPacket)packet;
        if (chunk.ChunkCount <= 0 || chunk.ChunkIndex < 0 || chunk.ChunkIndex >= chunk.ChunkCount)
        {
            Logger.Warning(
                "Ignoring invalid save chunk {ChunkIndex}/{ChunkCount} for transfer {TransferId}",
                chunk.ChunkIndex,
                chunk.ChunkCount,
                chunk.TransferId);
            return;
        }

        if (currentTransfer == null || currentTransfer.TransferId != chunk.TransferId)
        {
            if (chunk.ChunkIndex != 0)
            {
                Logger.Warning(
                    "Ignoring save chunk {ChunkIndex}/{ChunkCount} for unknown transfer {TransferId}",
                    chunk.ChunkIndex,
                    chunk.ChunkCount,
                    chunk.TransferId);
                return;
            }

            currentTransfer = new PendingTransfer(chunk);
            Logger.Information(
                "Receiving host save transfer {TransferId}: {ChunkCount} chunks, {CompressedSize:N0} compressed bytes, {UncompressedSize:N0} save bytes",
                chunk.TransferId,
                chunk.ChunkCount,
                chunk.CompressedSize,
                chunk.UncompressedSize);
        }

        if (currentTransfer.TryAdd(chunk) == false)
        {
            Logger.Warning(
                "Ignoring duplicate save chunk {ChunkIndex}/{ChunkCount} for transfer {TransferId}",
                chunk.ChunkIndex,
                chunk.ChunkCount,
                chunk.TransferId);
            return;
        }

        int remaining = currentTransfer.ChunksRemaining;
        messageBroker.Publish(this, new NetworkGameSaveDataProgress(remaining));
        if (remaining > 0) return;

        PendingTransfer completedTransfer = currentTransfer;
        currentTransfer = null;
        byte[] compressedSave = completedTransfer.Assemble();
        byte[] saveData = SaveDataCompression.Decompress(compressedSave, completedTransfer.UncompressedSize);
        var attachmentIdMap = SaveDataCompression.Decompress<AttachmentIdMap>(completedTransfer.CompressedAttachmentIdMap);
        Logger.Information(
            "Received host save transfer {TransferId}: {CompressedSize:N0} compressed bytes decompressed to {UncompressedSize:N0} bytes",
            completedTransfer.TransferId,
            compressedSave.Length,
            saveData.Length);

        messageBroker.Publish(this, new NetworkGameSaveDataReceived(
            saveData,
            completedTransfer.CampaignID,
            completedTransfer.CraftingPlayerData,
            completedTransfer.WorkshopPlayerData,
            completedTransfer.CaravansPlayerData,
            completedTransfer.AlleyPlayerData,
            completedTransfer.InteractionsPlayerData,
            completedTransfer.TradePlayerData,
            completedTransfer.InventoryPlayerData,
            completedTransfer.HeroMeetingData,
            completedTransfer.AgingPlayerData,
            completedTransfer.NavalPlayerData,
            attachmentIdMap,
            completedTransfer.ServerOptions,
            completedTransfer.ClanFinance,
            completedTransfer.OrderOfBattlePlayerData,
            completedTransfer.HeldLootShipIds,
            completedTransfer.ViewDataPlayerData,
            completedTransfer.BloodFeudPlayerData));
    }

    private sealed class PendingTransfer
    {
        private readonly byte[][] chunks;
        private int chunksReceived;

        public PendingTransfer(GameSaveDataChunkPacket firstChunk)
        {
            TransferId = firstChunk.TransferId;
            CompressedSize = firstChunk.CompressedSize;
            UncompressedSize = firstChunk.UncompressedSize;
            chunks = new byte[firstChunk.ChunkCount][];
            CampaignID = firstChunk.CampaignID;
            CraftingPlayerData = firstChunk.CraftingPlayerData;
            WorkshopPlayerData = firstChunk.WorkshopPlayerData;
            CaravansPlayerData = firstChunk.CaravansPlayerData;
            AlleyPlayerData = firstChunk.AlleyPlayerData;
            InteractionsPlayerData = firstChunk.InteractionsPlayerData;
            TradePlayerData = firstChunk.TradePlayerData;
            InventoryPlayerData = firstChunk.InventoryPlayerData;
            HeroMeetingData = firstChunk.HeroMeetingData;
            AgingPlayerData = firstChunk.AgingPlayerData;
            NavalPlayerData = firstChunk.NavalPlayerData;
            CompressedAttachmentIdMap = firstChunk.CompressedAttachmentIdMap;
            ServerOptions = firstChunk.ServerOptions;
            ClanFinance = firstChunk.ClanFinance;
            OrderOfBattlePlayerData = firstChunk.OrderOfBattlePlayerData;
            HeldLootShipIds = firstChunk.HeldLootShipIds;
            ViewDataPlayerData = firstChunk.ViewDataPlayerData;
            BloodFeudPlayerData = firstChunk.BloodFeudPlayerData;
        }

        public int TransferId { get; }
        public int CompressedSize { get; }
        public int UncompressedSize { get; }
        public int ChunksRemaining => chunks.Length - chunksReceived;
        public string CampaignID { get; }
        public CraftingPlayerData CraftingPlayerData { get; }
        public WorkshopPlayerData WorkshopPlayerData { get; }
        public CaravansPlayerData CaravansPlayerData { get; }
        public AlleyPlayerData AlleyPlayerData { get; }
        public InteractionsPlayerData InteractionsPlayerData { get; }
        public TradePlayerData TradePlayerData { get; }
        public InventoryPlayerData InventoryPlayerData { get; }
        public HeroMeetingData HeroMeetingData { get; }
        public AgingPlayerData AgingPlayerData { get; }
        public NavalPlayerData NavalPlayerData { get; }
        public byte[] CompressedAttachmentIdMap { get; }
        public ServerOptions ServerOptions { get; }
        public Dictionary<string, ClanFinanceSettings> ClanFinance { get; }
        public OrderOfBattlePlayerData OrderOfBattlePlayerData { get; }
        public string[] HeldLootShipIds { get; }
        public ViewDataPlayerData ViewDataPlayerData { get; }
        public BloodFeudPlayerData BloodFeudPlayerData { get; }

        public bool TryAdd(GameSaveDataChunkPacket chunk)
        {
            if (chunks[chunk.ChunkIndex] != null) return false;
            chunks[chunk.ChunkIndex] = chunk.ChunkData ?? Array.Empty<byte>();
            chunksReceived++;
            return true;
        }

        public byte[] Assemble()
        {
            byte[] data = new byte[CompressedSize];
            int offset = 0;
            for (int i = 0; i < chunks.Length; i++)
            {
                byte[] chunk = chunks[i];
                if (chunk == null)
                {
                    throw new InvalidOperationException($"Save transfer {TransferId} is missing chunk {i}");
                }

                Buffer.BlockCopy(chunk, 0, data, offset, chunk.Length);
                offset += chunk.Length;
            }

            if (offset != CompressedSize)
            {
                throw new InvalidOperationException(
                    $"Save transfer {TransferId} assembled {offset} bytes, expected {CompressedSize}");
            }

            return data;
        }
    }
}
