using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.MapEvents;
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
    private readonly IPracticeBattleRegistry practiceBattleRegistry;

    public BattleCasualtyHandler(IMessageBroker messageBroker, IObjectManager objectManager, IPracticeBattleRegistry practiceBattleRegistry)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.practiceBattleRegistry = practiceBattleRegistry;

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

            var side = mapEventParty.Party?.MapEventSide;
            var mapEvent = side?.MapEvent;
            // The men of an AI party can fight on in a mission after it left that battle, when it may already be in its next
            // one. It has a new MapEventParty there, so their casualties don't count against it.
            if (mapEvent == null || mapEvent.IsFinalized || !side.Parties.Contains(mapEventParty))
            {
                Logger.Information("[BattleSync] Casualty for {Char} in party {Party} dropped: its battle is over or it left it",
                    msg.TroopCharacterId, msg.MapEventPartyId);
                return;
            }

            // The casualty is addressed by the troop character's coop object id (never a raw StringId);
            // resolve the character through the object manager.
            if (!objectManager.TryGetObjectWithLogging<CharacterObject>(msg.TroopCharacterId, out var troop))
                return;

            // A reported death in a practice battle is recorded as a wound, whatever the owner's model decided.
            var wounded = msg.Wounded || practiceBattleRegistry.IsPractice(mapEvent);

            // Find a live troop of this character in the party's flattened battle roster and apply the casualty
            // to its CURRENT descriptor. Matching by character rather than the owner's captured seed sidesteps
            // the descriptor churn — the engine re-flattens parties during setup, minting fresh seeds — that
            // otherwise threw KeyNotFoundException and dropped casualties. One of N identical troops is
            // interchangeable here. Applying to the server roster runs the original (the prefix lets the server
            // through), then we republish the attempt so MapEventPartyHandler broadcasts NetworkTroop* to clients.
            var roster = mapEventParty.Troops;
            if (roster != null)
            {
                foreach (var element in roster)
                {
                    // Hero.IsWounded can update before this message arrives. The flattened state is the
                    // authoritative record of whether this battle casualty was already applied.
                    if (element.State == RosterTroopState.Killed ||
                        element.State == RosterTroopState.Wounded ||
                        element.State == RosterTroopState.WoundedInThisBattle) continue;
                    if (element.Troop != troop) continue;

                    if (wounded)
                    {
                        try
                        {
                            mapEventParty.OnTroopWounded(element.Descriptor);
                            if (mapEventParty.Party.MapEventSide != null)
                                mapEventParty.Party.MapEventSide.TroopCasualties++;
                        }
                        catch (IndexOutOfRangeException e)
                        {
                            Logger.Warning(e, "[BattleSync] Casualty for {Char} in party {Party} dropped: roster no longer has the troop",
                                msg.TroopCharacterId, msg.MapEventPartyId);
                            return;
                        }
                        messageBroker.Publish(this, new OnTroopWoundedAttempted(mapEventParty, element.Descriptor.UniqueSeed));
                    }
                    else
                    {
                        try
                        {
                            mapEventParty.OnTroopKilled(element.Descriptor);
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

                        messageBroker.Publish(this, new OnTroopKilledAttempted(mapEventParty, element.Descriptor.UniqueSeed));
                    }
                    return;
                }
            }

            Logger.Warning("[BattleSync] Casualty for {Char} in party {Party} dropped: no live matching troop in the server roster",
                msg.TroopCharacterId, msg.MapEventPartyId);
        });
    }
}
