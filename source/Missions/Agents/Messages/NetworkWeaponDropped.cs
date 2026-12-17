using Coop.Api.Messaging;
using Missions.Agents.Packets;
using ProtoBuf;
using System;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace Missions.Agents.Messages
{
    /// <summary>
    /// External event for agent weapon drops
    /// </summary>
    [ProtoContract(SkipConstructor = true)]
    public sealed class NetworkWeaponDropped : IEvent
    {
        [ProtoMember(1)]
        public Guid AgentId { get; }

        [ProtoMember(2)]
        public EquipmentIndex EquipmentIndex { get; }

        [ProtoMember(3)]
        public Guid WorldItemId { get; }

        [ProtoMember(4)]
        public Guid DropId { get; }

        [ProtoMember(5)]
        public string OriginControllerId { get; }

        [ProtoMember(6)]
        public string ItemObjectId { get; }

        [ProtoMember(7)]
        public string ItemModifierId { get; }

        [ProtoMember(8)]
        public string BannerCode { get; }

        [ProtoMember(9)]
        public short DataValue { get; }

        [ProtoMember(10)]
        public Vec3 Position { get; }

        [ProtoMember(11)]
        public Mat3 Rotation { get; }

        [ProtoMember(12)]
        public int SpawnFlags { get; }

        [ProtoMember(13)]
        public bool HasLifeTime { get; }

        [ProtoMember(14)]
        public AgentEquipmentData CurrentEquipment { get; }

        [ProtoMember(15)]
        public bool HasCurrentEquipment { get; }

        [ProtoMember(16)]
        public bool IsCatchUp { get; }

        [ProtoMember(17)]
        public float RemainingLifeTime { get; }
        [ProtoMember(18)]
        public Guid SiegeEquipmentGrant { get; }
        /// <summary>The owner announced this drop after its agent died, so observers expect a native copy to follow.</summary>
        [ProtoMember(19)]
        public bool IsCasualtyDrop { get; }

        public NetworkWeaponDropped(
            Guid dropId,
            Guid agentId,
            EquipmentIndex equipmentIndex,
            Guid worldItemId,
            string originControllerId,
            string itemObjectId,
            string itemModifierId,
            string bannerCode,
            short dataValue,
            Vec3 position,
            Mat3 rotation,
            int spawnFlags,
            bool hasLifeTime,
            float remainingLifeTime,
            AgentEquipmentData? currentEquipment,
            bool isCatchUp,
            Guid siegeEquipmentGrant = default,
            bool isCasualtyDrop = false)
        {
            DropId = dropId;
            AgentId = agentId;
            EquipmentIndex = equipmentIndex;
            WorldItemId = worldItemId;
            OriginControllerId = originControllerId;
            ItemObjectId = itemObjectId;
            ItemModifierId = itemModifierId;
            BannerCode = bannerCode;
            DataValue = dataValue;
            Position = position;
            Rotation = rotation;
            SpawnFlags = spawnFlags;
            HasLifeTime = hasLifeTime;
            RemainingLifeTime = remainingLifeTime;
            CurrentEquipment = currentEquipment.GetValueOrDefault();
            HasCurrentEquipment = currentEquipment.HasValue;
            IsCatchUp = isCatchUp;
            SiegeEquipmentGrant = siegeEquipmentGrant;
            IsCasualtyDrop = isCasualtyDrop;
        }
    }

    [ProtoContract(SkipConstructor = true)]
    public sealed class NetworkWeaponDropResyncRequest : IEvent
    {
        [ProtoMember(1)]
        public Guid WorldItemId { get; }

        [ProtoMember(2)]
        public string RequesterControllerId { get; }

        [ProtoMember(3)]
        public Guid[] AgentIds { get; } = Array.Empty<Guid>();

        [ProtoMember(4)]
        public EquipmentIndex[] EquipmentIndices { get; } = Array.Empty<EquipmentIndex>();

        [ProtoMember(5)]
        public Guid RequestId { get; }

        [ProtoMember(6)]
        public Guid[] RequiredPickupIds { get; } = Array.Empty<Guid>();

        public NetworkWeaponDropResyncRequest(
            Guid worldItemId,
            string requesterControllerId,
            Guid[] agentIds,
            EquipmentIndex[] equipmentIndices,
            Guid requestId = default,
            Guid[] requiredPickupIds = null)
        {
            WorldItemId = worldItemId;
            RequesterControllerId = requesterControllerId;
            AgentIds = agentIds ?? Array.Empty<Guid>();
            EquipmentIndices = equipmentIndices ?? Array.Empty<EquipmentIndex>();
            RequestId = requestId;
            RequiredPickupIds = requiredPickupIds ?? Array.Empty<Guid>();
        }
    }

    [ProtoContract(SkipConstructor = true)]
    public sealed class NetworkWeaponPickupSlotState : IEvent
    {
        [ProtoMember(1)]
        public Guid AgentId { get; }

        [ProtoMember(2)]
        public EquipmentIndex EquipmentIndex { get; }

        [ProtoMember(3)]
        public string ItemObjectId { get; }

        [ProtoMember(4)]
        public string ItemModifierId { get; }

        [ProtoMember(5)]
        public string BannerCode { get; }

        [ProtoMember(6)]
        public short DataValue { get; }

        [ProtoMember(7)]
        public AgentEquipmentData Equipment { get; }

        [ProtoMember(8)]
        public Guid RequestId { get; }

        [ProtoMember(9)]
        public Guid WorldItemId { get; }

        [ProtoMember(10)]
        public long StateRevision { get; }

        [ProtoMember(11)]
        public string ResponderControllerId { get; }

        public NetworkWeaponPickupSlotState(
            Guid agentId,
            EquipmentIndex equipmentIndex,
            string itemObjectId,
            string itemModifierId,
            string bannerCode,
            short dataValue,
            AgentEquipmentData equipment,
            Guid requestId = default,
            Guid worldItemId = default,
            long stateRevision = 0,
            string responderControllerId = null)
        {
            AgentId = agentId;
            EquipmentIndex = equipmentIndex;
            ItemObjectId = itemObjectId;
            ItemModifierId = itemModifierId;
            BannerCode = bannerCode;
            DataValue = dataValue;
            Equipment = equipment;
            RequestId = requestId;
            WorldItemId = worldItemId;
            StateRevision = stateRevision;
            ResponderControllerId = responderControllerId;
        }
    }

    [ProtoContract(SkipConstructor = true)]
    public sealed class NetworkWeaponDropStateResponse : IEvent
    {
        [ProtoMember(1)]
        public Guid RequestId { get; }

        [ProtoMember(2)]
        public Guid WorldItemId { get; }

        [ProtoMember(3)]
        public long StateRevision { get; }

        [ProtoMember(4)]
        public bool WorldItemConsumed { get; }

        [ProtoMember(5)]
        public NetworkWeaponDropped Drop { get; }

        [ProtoMember(6)]
        public Guid[] IncludedPickupIds { get; } = Array.Empty<Guid>();

        [ProtoMember(7)]
        public bool HasRemainingAmount { get; }

        [ProtoMember(8)]
        public short RemainingAmount { get; }

        public NetworkWeaponDropStateResponse(
            Guid requestId,
            Guid worldItemId,
            long stateRevision,
            bool worldItemConsumed,
            NetworkWeaponDropped drop,
            Guid[] includedPickupIds,
            bool hasRemainingAmount = false,
            short remainingAmount = 0)
        {
            RequestId = requestId;
            WorldItemId = worldItemId;
            StateRevision = stateRevision;
            WorldItemConsumed = worldItemConsumed;
            Drop = drop;
            IncludedPickupIds = includedPickupIds ?? Array.Empty<Guid>();
            HasRemainingAmount = hasRemainingAmount;
            RemainingAmount = remainingAmount;
        }
    }
}
