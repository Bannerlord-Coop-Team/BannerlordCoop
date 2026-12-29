using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEventParties;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.ObjectManager;
using Missions.Messages;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Roster;

namespace Missions.Battles;

/// <summary>
/// [Server] Applies battle casualties reported by agent owners to the authoritative map-event roster. The
/// host's vanilla mission casualty accounting is suppressed during a coop battle (see MapEventPartyPatches),
/// so the owner→server path is the single source. It applies the kill/wound to the server roster and
/// republishes the matching <c>OnTroop*Attempted</c> so the existing <c>MapEventPartyHandler</c> fans it out
/// to every client through the established troop-casualty sync.
/// </summary>
internal class BattleCasualtyHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleCasualtyHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IBattleTroopResolver troopResolver;

    public BattleCasualtyHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IBattleTroopResolver troopResolver)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.troopResolver = troopResolver;

        messageBroker.Subscribe<NetworkRequestBattleCasualty>(Handle_NetworkRequestBattleCasualty);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkRequestBattleCasualty>(Handle_NetworkRequestBattleCasualty);
    }

    private void Handle_NetworkRequestBattleCasualty(MessagePayload<NetworkRequestBattleCasualty> payload)
    {
        if (ModInformation.IsClient) return;

        var msg = payload.What;

        // Touches the map-event roster the game loop reads, so apply on the main thread.
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<MapEventParty>(msg.MapEventPartyId, out var mapEventParty))
                return;

            var mapEvent = mapEventParty.Party?.MapEventSide?.MapEvent;
            if (mapEvent == null || mapEvent.IsFinalized)
            {
                Logger.Information("[BattleSync] Casualty for {Char} in party {Party} dropped: map event is no longer active",
                    msg.TroopCharacterId, msg.MapEventPartyId);
                return;
            }

            if (!objectManager.TryGetObjectWithLogging<CharacterObject>(msg.TroopCharacterId, out var troop))
                return;

            if (troopResolver.Find(mapEventParty.Troops, troop, msg.TroopSeed) is not { } soldier || IsCasualty(soldier))
            {
                Logger.Warning("[BattleSync] Casualty for {Char} with seed {Seed} in party {Party} dropped: soldier already counted, or no live matching troop in the server roster",
                    msg.TroopCharacterId, msg.TroopSeed, msg.MapEventPartyId);
                return;
            }

            var descriptor = soldier.Descriptor;
            if (msg.Wounded)
            {
                try
                {
                    mapEventParty.OnTroopWounded(descriptor);
                    if (mapEventParty.Party.MapEventSide != null)
                        mapEventParty.Party.MapEventSide.TroopCasualties++;
                }
                catch (IndexOutOfRangeException e)
                {
                    Logger.Warning(e, "[BattleSync] Casualty for {Char} in party {Party} dropped: roster no longer has the troop",
                        msg.TroopCharacterId, msg.MapEventPartyId);
                    return;
                }
                messageBroker.Publish(this, new OnTroopWoundedAttempted(mapEventParty, descriptor.UniqueSeed));
            }
            else
            {
                try
                {
                    mapEventParty.OnTroopKilled(descriptor);
                    if (mapEventParty.Party.MapEventSide != null)
                        mapEventParty.Party.MapEventSide.TroopCasualties++;
                }
                catch (IndexOutOfRangeException e)
                {
                    Logger.Warning(e, "[BattleSync] Casualty for {Char} in party {Party} dropped: roster no longer has the troop",
                        msg.TroopCharacterId, msg.MapEventPartyId);
                    return;
                }

                // The server has no PartyAgentOrigin to mark hero deaths
                if (troop.IsHero)
                    KillCharacterAction.ApplyByBattle(troop.HeroObject, null, false);

                messageBroker.Publish(this, new OnTroopKilledAttempted(mapEventParty, descriptor.UniqueSeed));
            }
        });
    }

    private static bool IsCasualty(FlattenedTroopRosterElement element) =>
        element.State == RosterTroopState.Killed ||
        element.State == RosterTroopState.Wounded ||
        element.State == RosterTroopState.WoundedInThisBattle;
}
