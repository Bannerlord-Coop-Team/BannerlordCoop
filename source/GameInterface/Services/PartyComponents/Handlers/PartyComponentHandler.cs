using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PartyComponents.Data;
using GameInterface.Services.PartyComponents.Messages;
using HarmonyLib;
using Serilog;
using System;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace GameInterface.Services.PartyComponents.Handlers;

internal class PartyComponentHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<PartyComponentHandler>();

    private static readonly FieldInfo HomeSettlementField =
        AccessTools.Field(typeof(PatrolPartyComponent), "_homeSettlement");
    private static readonly MethodInfo PatrolInitializeProperties =
        AccessTools.Method(typeof(PatrolPartyComponent), "InitializePartyComponentProperties");
    private static readonly PropertyInfo GarrisonSettlementProperty =
        AccessTools.Property(typeof(GarrisonPartyComponent), nameof(GarrisonPartyComponent.Settlement));

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;

    private readonly Type[] partyTypes = new Type[]
    {
        typeof(BanditPartyComponent),    // 0
        typeof(CaravanPartyComponent),   // 1
        typeof(CustomPartyComponent),    // 2
        typeof(GarrisonPartyComponent),  // 3
        typeof(LordPartyComponent),      // 4
        typeof(MilitiaPartyComponent),   // 5
        typeof(PatrolPartyComponent),    // 6
        typeof(VillagerPartyComponent),  // 7
    };

    public PartyComponentHandler(IMessageBroker messageBroker, INetwork network, IObjectManager objectManager)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        messageBroker.Subscribe<PartyComponentCreated>(Handle);
        messageBroker.Subscribe<NetworkCreatePartyComponent>(Handle);

        messageBroker.Subscribe<PartyComponentMobilePartyUpdated>(Handle_PartyComponentMobilePartyUpdated);
        messageBroker.Subscribe<NetworkPartyComponentMobilePartyUpdated>(Handle_NetworkPartyComponentMobilePartyUpdated);

        messageBroker.Subscribe<PartyComponentLeaderChanged>(Handle_PartyComponentLeaderChanged);
        messageBroker.Subscribe<NetworkPartyComponentLeaderChanged>(Handle_NetworkPartyComponentLeaderChanged);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PartyComponentCreated>(Handle);
        messageBroker.Unsubscribe<NetworkCreatePartyComponent>(Handle);

        messageBroker.Unsubscribe<PartyComponentMobilePartyUpdated>(Handle_PartyComponentMobilePartyUpdated);
        messageBroker.Unsubscribe<NetworkPartyComponentMobilePartyUpdated>(Handle_NetworkPartyComponentMobilePartyUpdated);

        messageBroker.Unsubscribe<PartyComponentLeaderChanged>(Handle_PartyComponentLeaderChanged);
        messageBroker.Unsubscribe<NetworkPartyComponentLeaderChanged>(Handle_NetworkPartyComponentLeaderChanged);
    }

    private void Handle(MessagePayload<PartyComponentCreated> payload)
    {
        uint settlementHandle = 0;
        if (payload.What.SettlementId != null &&
            (!objectManager.TryGetObjectWithLogging<Settlement>(payload.What.SettlementId, out var settlement) ||
             !objectManager.TryGetHandleWithLogging(settlement, out settlementHandle))) return;

        if (!objectManager.AddNewObject(payload.What.Instance, out var id)) return;
        if (!objectManager.TryGetHandleWithLogging(payload.What.Instance, out var handle)) return;

        var componentType = payload.What.Instance.GetType();
        var typeIndex = GetTypeIndex(componentType);
        if (typeIndex < 0)
        {
            Logger.Error("Unsupported party component type {Type}", componentType.FullName);
            return;
        }

        var data = new PartyComponentData(typeIndex, id, handle)
        {
            HomeSettlementId = settlementHandle,
            IsNaval = payload.What.IsNaval,
            ConcreteTypeName = componentType == partyTypes[typeIndex] ? null : componentType.FullName,
        };

        network.SendAll(new NetworkCreatePartyComponent(data));
    }

    private void Handle(MessagePayload<NetworkCreatePartyComponent> payload)
    {
        var data = payload.What.Data;

        GameThread.Run(() =>
        {
            try
            {
                var obj = CreatePartyComponent(data);

                switch (data.TypeIndex)
                {
                    case 0:
                        objectManager.AddExisting(data.Id, obj, data.Handle);
                        break;
                    case 1:
                        objectManager.AddExisting(data.Id, obj, data.Handle);
                        break;
                    case 2:
                        objectManager.AddExisting(data.Id, obj, data.Handle);
                        break;
                    case 3:
                        objectManager.AddExisting(data.Id, obj, data.Handle);

                        var garrisonComponent = (GarrisonPartyComponent)obj;

                        if (data.HomeSettlementId == 0) break;

                        // Reconstitute the Settlement link that is normally set in the constructor.
                        // It is bundled in the creation message to avoid any dependency on AutoSync
                        // field-update ordering — without it GarrisonPartyComponent.PartyOwner
                        // (Settlement.OwnerClan.Leader) throws and crashes the nameplate VM.
                        if (!objectManager.TryGetObject(data.HomeSettlementId, out Settlement garrisonSettlement))
                        {
                            Logger.Warning(
                                "GarrisonPartyComponent {Id}: could not find Settlement '{SettlementId}' in ObjectManager; " +
                                "Settlement will not be set on client",
                                data.Id, data.HomeSettlementId);
                            break;
                        }

                        using (new AllowedThread())
                        {
                            GarrisonSettlementProperty.SetValue(garrisonComponent, garrisonSettlement);

                            // Vanilla OnInitialize sets this back-link so the town resolves its garrison.
                            if (garrisonSettlement.Town != null)
                            {
                                garrisonSettlement.Town.GarrisonPartyComponent = garrisonComponent;
                            }
                        }

                        break;
                    case 4:
                        objectManager.AddExisting(data.Id, obj, data.Handle);
                        break;
                    case 5:
                        objectManager.AddExisting(data.Id, obj, data.Handle);

                        var militiaComponent = (MilitiaPartyComponent)obj;

                        if (data.HomeSettlementId == 0) break;

                        // Reconstitute the Settlement link that is normally set in the constructor,
                        // bundled in the creation message like the garrison's. Without it the militia's
                        // PartyOwner and MapFaction stay null, and once the settlement is besieged
                        // vanilla's siege menu paths (Town.GetDefenderParties) throw on the party
                        // every frame, freezing every client at the siege menus.
                        if (!objectManager.TryGetObject(data.HomeSettlementId, out Settlement militiaSettlement))
                        {
                            Logger.Warning(
                                "MilitiaPartyComponent {Id}: could not find Settlement '{SettlementId}' in ObjectManager; " +
                                "Settlement will not be set on client",
                                data.Id, data.HomeSettlementId);
                            break;
                        }

                        using (new AllowedThread())
                        {
                            militiaComponent.Settlement = militiaSettlement;

                            // Vanilla OnInitialize sets this back-link so the settlement resolves its militia.
                            militiaSettlement.MilitiaPartyComponent = militiaComponent;
                        }

                        break;
                    case 6:
                        objectManager.AddExisting(data.Id, obj, data.Handle);

                        var patrolComponent = (PatrolPartyComponent)obj;

                        if (data.HomeSettlementId == 0) break;

                        // Reconstitute fields that are normally set in the constructor and
                        // InitializePartyComponentProperties. These are bundled in the creation
                        // message to avoid any dependency on AutoSync field-update ordering.
                        if (!objectManager.TryGetObject(data.HomeSettlementId, out Settlement homeSettlement))
                        {
                            Logger.Warning(
                                "PatrolPartyComponent {Id}: could not find Settlement '{SettlementId}' in ObjectManager; " +
                                "Settlement.PatrolParty will not be set on client",
                                data.Id, data.HomeSettlementId);
                            break;
                        }

                        using (new AllowedThread())
                        {
                            HomeSettlementField.SetValue(patrolComponent, homeSettlement);
                            // Reflect IsNaval through its private setter so that IsNaval is correct
                            // before InitializePartyComponentProperties checks it.
                            AccessTools.Property(typeof(PatrolPartyComponent), nameof(PatrolPartyComponent.IsNaval))
                                .SetValue(patrolComponent, data.IsNaval);
                            PatrolInitializeProperties.Invoke(patrolComponent, null);
                        }

                        break;
                    case 7:
                        objectManager.AddExisting(data.Id, obj, data.Handle);
                        break;
                    default:
                        Logger.Error(
                            "Invalid TypeIndex {TypeIndex}. Valid range: [0..{MaxIndex}] (0=Bandit,1=Caravan,2=Custom,3=Garrison,4=Lord,5=Militia,6=Patrol,7=Villager). PacketId: {Id}",
                            data.TypeIndex,
                            partyTypes.Length - 1,
                            data.Id);
                        break;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply {Message}", nameof(NetworkCreatePartyComponent));
            }
        });
    }

    // Module subclasses (e.g. Warsails' VillagerPartyComponent child FishingPartyComponent) use their nearest listed base type's index
    internal int GetTypeIndex(Type componentType)
    {
        for (var type = componentType; type != null; type = type.BaseType)
        {
            var typeIndex = partyTypes.IndexOf(type);
            if (typeIndex >= 0) return typeIndex;
        }

        return -1;
    }

    internal Type ResolveComponentType(PartyComponentData data)
    {
        if (data.TypeIndex < 0 || data.TypeIndex >= partyTypes.Length)
        {
            throw new InvalidOperationException($"Invalid party component TypeIndex {data.TypeIndex}");
        }

        var baseType = partyTypes[data.TypeIndex];
        if (data.ConcreteTypeName == null) return baseType;

        var concreteType = AccessTools.TypeByName(data.ConcreteTypeName);
        if (concreteType == null || !baseType.IsAssignableFrom(concreteType))
        {
            throw new InvalidOperationException($"Could not resolve party component type {data.ConcreteTypeName} as {baseType.Name}");
        }

        return concreteType;
    }

    private PartyComponent CreatePartyComponent(PartyComponentData data)
    {
        var componentType = ResolveComponentType(data);

        if (componentType != typeof(BanditPartyComponent) || data.HomeSettlementId == 0)
        {
            return (PartyComponent)ObjectHelper.SkipConstructor(componentType);
        }

        if (!objectManager.TryGetObjectWithLogging(data.HomeSettlementId, out Settlement relatedSettlement))
        {
            return (PartyComponent)ObjectHelper.SkipConstructor(componentType);
        }

        using (new AllowedThread())
        {
            return new BanditPartyComponent(relatedSettlement, null);
        }
    }

    private void Handle_PartyComponentMobilePartyUpdated(MessagePayload<PartyComponentMobilePartyUpdated> payload)
    {
        var obj = payload.What;

        string partyComponentId = null;
        if (obj.Instance != null && !objectManager.TryGetIdWithLogging(obj.Instance, out partyComponentId))
            return;
        if (!objectManager.TryGetIdWithLogging(obj.MobileParty, out var partyId))
            return;

        var message = new NetworkPartyComponentMobilePartyUpdated(partyComponentId, partyId);
        network.SendAll(message);
    }

    private void Handle_NetworkPartyComponentMobilePartyUpdated(MessagePayload<NetworkPartyComponentMobilePartyUpdated> payload)
    {
        var obj = payload.What;

        // Re-resolve inside in case the object is removed concurrently.
        GameThread.Run(() =>
        {
            try
            {
                PartyComponent partyComponent = null;
                if (obj.InstanceId != null &&
                    !objectManager.TryGetObjectWithLogging(obj.InstanceId, out partyComponent))
                    return;

                if (!objectManager.TryGetObjectWithLogging<MobileParty>(obj.MobilePartyId, out var mobileParty))
                    return;

                using (new AllowedThread())
                {
                    if (partyComponent != null) partyComponent.MobileParty = mobileParty;
                    mobileParty._partyComponent = partyComponent;

                    // The type flags (IsMilitia/IsLordParty/IsCaravan/etc.) are derived from the
                    // component, so recompute them from the component we just set; otherwise they
                    // stay stale on the client.
                    mobileParty.UpdatePartyComponentFlags();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply {Message}", nameof(NetworkPartyComponentMobilePartyUpdated));
            }
        });
    }

    private void Handle_PartyComponentLeaderChanged(MessagePayload<PartyComponentLeaderChanged> payload)
    {
        var obj = payload.What;

        var mobileParty = obj.Instance.MobileParty;
        if (mobileParty != null && mobileParty.IsPlayerParty())
        {
            messageBroker.Publish(this, new PartyLeaderChanged(mobileParty, obj.NewLeader));
            return;
        }

        if (!objectManager.TryGetIdWithLogging(obj.Instance, out var partyComponentId)) return;

        // NewLeader can be null (when a party is disbanded)
        string newLeaderId = null;
        if (obj.NewLeader != null && !objectManager.TryGetIdWithLogging(obj.NewLeader, out newLeaderId)) return;

        var message = new NetworkPartyComponentLeaderChanged(partyComponentId, newLeaderId);
        network.SendAll(message);
    }

    private void Handle_NetworkPartyComponentLeaderChanged(MessagePayload<NetworkPartyComponentLeaderChanged> payload)
    {
        var obj = payload.What;

        GameThread.Run(() =>
        {
            try
            {
                if (!objectManager.TryGetObjectWithLogging<PartyComponent>(obj.PartyComponentId, out var partyComponent)) return;

                Hero newLeader = null;
                if (obj.NewLeaderId != null && !objectManager.TryGetObjectWithLogging<Hero>(obj.NewLeaderId, out newLeader)) return;

                using (new AllowedThread())
                {
                    partyComponent.OnChangePartyLeader(newLeader);
                    partyComponent.Party?.SetVisualAsDirty();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply {Message}", nameof(NetworkPartyComponentLeaderChanged));
            }
        });
    }
}
