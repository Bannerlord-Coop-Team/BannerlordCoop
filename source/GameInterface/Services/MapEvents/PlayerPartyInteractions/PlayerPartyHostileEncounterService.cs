using Common;
using Common.Logging;
using Common.Network;
using Common.Util;
using GameInterface.Configuration;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Villages.Interfaces;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

internal class PlayerPartyHostileEncounterService : IPlayerPartyHostileEncounterService
{
    private static readonly ILogger Logger = LogManager.GetLogger<PlayerPartyHostileEncounterService>();

    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;
    private readonly IPracticeBattleRegistry practiceBattles;

    public PlayerPartyHostileEncounterService(
        IObjectManager objectManager,
        INetwork network,
        IPlayerManager playerManager,
        IPracticeBattleRegistry practiceBattles)
    {
        this.objectManager = objectManager;
        this.network = network;
        this.playerManager = playerManager;
        this.practiceBattles = practiceBattles;
    }

    public bool CanStartHostileEncounter(PartyBase initiatorParty, PartyBase responderParty)
    {
        return HasValidHostileEncounterParties(initiatorParty, responderParty);
    }

    public bool TryStartHostileEncounter(string sessionId, string initiatorPartyId, string responderPartyId, bool responderSurrenders)
    {
        if (ModInformation.IsClient) return false;

        var started = false;
        RunOnGameThread(
            () => started = TryStartHostileEncounterOnGameThread(sessionId, initiatorPartyId, responderPartyId, responderSurrenders),
            "Start player-party hostile encounter");

        return started;
    }

    // A practice battle needs no war, so it works between friends in the same kingdom or clan, and never between
    // enemies, whose battle is a real one. Not at sea for now: ship damage in a practice battle isn't covered.
    public bool CanStartPracticeBattle(PartyBase initiatorParty, PartyBase responderParty)
    {
        // Checked again at the start, so turning practice battles off also stops one that is only agreed on.
        if (!ModConfigProvider.ModOptions.PracticeBattlesEnabled) return false;
        if (!AreFreeMobileParties(initiatorParty, responderParty)) return false;
        var initiator = initiatorParty.MobileParty;
        var responder = responderParty.MobileParty;
        if (initiator.CurrentSettlement != null || responder.CurrentSettlement != null) return false;
        if (initiator.IsCurrentlyAtSea || responder.IsCurrentlyAtSea) return false;
        // An attack drops a wounded player's party from the battle, which would end it before anyone fights.
        if (initiator.LeaderHero?.IsWounded == true || responder.LeaderHero?.IsWounded == true) return false;
        // Attached parties fight their army leader's battles, so they start none and may not be at war with the other side.
        if (initiator.AttachedTo != null || responder.AttachedTo != null) return false;
        if (WithAttachedParties(initiator).Any(party => WithAttachedParties(responder).Any(other => AreHostile(party, other)))) return false;
        // Not from a siege camp: a besieging responder would get a siege battle, and Leave isn't ours for a besieging initiator.
        if (initiator.BesiegedSettlement != null || responder.BesiegedSettlement != null) return false;

        // The factory's own refusals too, such as safe passage and attack protection, so an accepted battle can start.
        return MapEventBattleFactory.CanCreateMapEvent(initiatorParty, responderParty, DefaultFieldBattleFlags());
    }

    private static IEnumerable<PartyBase> WithAttachedParties(MobileParty leader)
        => leader.AttachedParties.Append(leader).Select(party => party.Party);

    public bool TryPreparePracticeBattle(string sessionId, string initiatorPartyId, string responderPartyId, out string mapEventId)
    {
        string preparedId = null;
        if (ModInformation.IsServer)
        {
            RunOnGameThread(
                () => preparedId = PreparePracticeBattleOnGameThread(sessionId, initiatorPartyId, responderPartyId),
                "Prepare player-party practice battle");
        }

        mapEventId = preparedId;
        return mapEventId != null;
    }

    public void SendPracticeBattleStarted(string sessionId, string initiatorPartyId, string responderPartyId, string mapEventId)
        => network.SendAll(new NetworkPlayerPartyHostileEncounterStarted(sessionId, initiatorPartyId, responderPartyId, mapEventId, isPractice: true));

    // Returns the id of the created and marked battle, or null when none is left behind.
    private string PreparePracticeBattleOnGameThread(string sessionId, string initiatorPartyId, string responderPartyId)
    {
        if (!TryResolveParties(initiatorPartyId, responderPartyId, out var initiatorParty, out var responderParty))
            return null;

        if (!CanStartPracticeBattle(initiatorParty, responderParty))
        {
            Logger.Warning(
                "Unable to start player-party practice battle. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                sessionId,
                initiatorPartyId,
                responderPartyId);
            return null;
        }

        // Marked before its parties join, so its join refusals and the reinforcement check apply from its start.
        var mapEvent = MapEventBattleFactory.CreateFieldBattle(initiatorParty, responderParty, DefaultFieldBattleFlags(), practiceBattles.Mark);
        if (mapEvent == null)
        {
            Logger.Error("Unable to start player-party practice battle: field map event was not created. SessionId={SessionId}", sessionId);
            return null;
        }

        if (objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId)) return mapEventId;

        // Started cannot name a battle without an id, so none is sent and it ends here; a client may have it, but never opens it.
        mapEvent.FinalizeEvent();
        return null;
    }

    private bool TryStartHostileEncounterOnGameThread(string sessionId, string initiatorPartyId, string responderPartyId, bool responderSurrenders)
    {
        if (!TryResolveParties(initiatorPartyId, responderPartyId, out var initiatorParty, out var responderParty))
            return false;

        if (!CanStartHostileEncounter(initiatorParty, responderParty))
        {
            Logger.Warning(
                "Unable to start player-party hostile demand encounter. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                sessionId,
                initiatorPartyId,
                responderPartyId);
            return false;
        }

        DeclareWar(initiatorParty, responderParty);
        if (responderSurrenders)
            return TrySurrenderResponder(sessionId, initiatorPartyId, responderPartyId, initiatorParty, responderParty);

        return TryCreateAndStartEncounter(sessionId, initiatorPartyId, responderPartyId, initiatorParty, responderParty);
    }

    private bool TryResolveParties(string initiatorPartyId, string responderPartyId, out PartyBase initiatorParty, out PartyBase responderParty)
    {
        initiatorParty = null;
        responderParty = null;

        if (!objectManager.TryGetObjectWithLogging<PartyBase>(initiatorPartyId, out initiatorParty))
            return false;

        return objectManager.TryGetObjectWithLogging<PartyBase>(responderPartyId, out responderParty);
    }

    private bool TryCreateAndStartEncounter(
        string sessionId,
        string initiatorPartyId,
        string responderPartyId,
        PartyBase initiatorParty,
        PartyBase responderParty)
    {
        var mapEvent = MapEventBattleFactory.CreateMapEvent(initiatorParty, responderParty, DefaultFieldBattleFlags());
        if (mapEvent == null)
        {
            Logger.Error(
                "Unable to start player-party hostile encounter: field map event was not created. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                sessionId,
                initiatorPartyId,
                responderPartyId);
            return false;
        }

        if (!objectManager.TryGetIdWithLogging(mapEvent, out var mapEventId))
            return false;

        network.SendAll(new NetworkPlayerPartyHostileEncounterStarted(
            sessionId,
            initiatorPartyId,
            responderPartyId,
            mapEventId));

        return true;
    }

    private bool TrySurrenderResponder(
        string sessionId,
        string initiatorPartyId,
        string responderPartyId,
        PartyBase initiatorParty,
        PartyBase responderParty)
    {
        try
        {
            if (!TryResolvePlayerHero(responderParty, out var responderHero))
                return false;

            if (!responderHero.IsPrisoner)
            {
                PrepareHeroForCapture(responderHero, responderParty.MobileParty);
                TakePrisonerAction.Apply(initiatorParty, responderHero);
            }

            PvpEncounterCloseSender.Send(network, new[] { initiatorPartyId, responderPartyId }, responderPartyId);
            return true;
        }
        catch (Exception e)
        {
            Logger.Error(
                e,
                "Failed to auto-surrender player-party hostile demand. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                sessionId,
                initiatorPartyId,
                responderPartyId);
            return false;
        }
    }

    private bool TryResolvePlayerHero(PartyBase party, out Hero hero)
    {
        hero = null;

        if (party?.MobileParty == null)
            return false;

        if (!objectManager.TryGetIdWithLogging(party.MobileParty, out var mobilePartyId))
            return false;

        var player = playerManager.Players.FirstOrDefault(player => player.MobilePartyId == mobilePartyId);
        if (player == null)
        {
            Logger.Warning("Could not resolve a registered player for surrendered party {PartyId}", mobilePartyId);
            return false;
        }

        return objectManager.TryGetObjectWithLogging(player.HeroId, out hero);
    }

    private static void PrepareHeroForCapture(Hero hero, MobileParty playerParty)
    {
        using (new AllowedThread())
        {
            if (hero.PartyBelongedTo != playerParty)
                hero.PartyBelongedTo = playerParty;

            if (!playerParty.MemberRoster.Contains(hero.CharacterObject))
                playerParty.MemberRoster.AddToCounts(hero.CharacterObject, 1);
        }
    }

    // Both battle kinds need two distinct mobile parties outside any battle.
    private static bool AreFreeMobileParties(PartyBase initiatorParty, PartyBase responderParty)
        => initiatorParty.MobileParty != null && responderParty.MobileParty != null &&
           initiatorParty.MobileParty != responderParty.MobileParty &&
           initiatorParty.MapEvent == null && responderParty.MapEvent == null;

    private static bool HasValidHostileEncounterParties(PartyBase initiatorParty, PartyBase responderParty)
    {
        if (!AreFreeMobileParties(initiatorParty, responderParty))
            return false;

        var initiatorFaction = GetMapFaction(initiatorParty);
        var responderFaction = GetMapFaction(responderParty);
        return initiatorFaction != null && responderFaction != null && initiatorFaction != responderFaction;
    }

    internal static bool AreHostile(PartyBase initiatorParty, PartyBase responderParty)
    {
        var initiatorFaction = GetMapFaction(initiatorParty);
        var responderFaction = GetMapFaction(responderParty);

        if (initiatorFaction == null || responderFaction == null || initiatorFaction == responderFaction)
            return false;

        return VillageHostileFactionStanceHelper.HasWarStance(initiatorFaction, responderFaction) ||
               IsAtWarAgainstFaction(initiatorFaction, responderFaction) ||
               HasFactionWar(initiatorFaction, responderFaction) ||
               HasFactionWar(responderFaction, initiatorFaction);
    }

    private static bool IsAtWarAgainstFaction(IFaction faction, IFaction otherFaction)
    {
        try
        {
            return FactionManager.IsAtWarAgainstFaction(faction, otherFaction);
        }
        catch (NullReferenceException)
        {
            return false;
        }
    }

    private static bool HasFactionWar(IFaction faction, IFaction otherFaction)
    {
        try
        {
            return faction.FactionsAtWarWith?.Contains(otherFaction) == true;
        }
        catch (NullReferenceException)
        {
            return false;
        }
    }

    private static void DeclareWar(PartyBase initiatorParty, PartyBase responderParty)
    {
        var initiatorFaction = GetMapFaction(initiatorParty);
        var responderFaction = GetMapFaction(responderParty);
        if (initiatorFaction == null || responderFaction == null || initiatorFaction == responderFaction)
            return;

        if (AreHostile(initiatorParty, responderParty))
            return;

        Logger.Debug(
            "Applying player-party hostile demand war between {InitiatorFaction} and {ResponderFaction}",
            initiatorFaction.Name,
            responderFaction.Name);
        DeclareWarByPlayerHostility(initiatorParty, initiatorFaction, responderFaction);
        VillageHostileFactionStanceHelper.ApplyWarStance(initiatorFaction, responderFaction);
    }

    private static void DeclareWarByPlayerHostility(PartyBase initiatorParty, IFaction initiatorFaction, IFaction responderFaction)
    {
        using (new MainHeroSubstitutionScope(initiatorParty.LeaderHero, initiatorParty.MobileParty))
        {
            DeclareWarAction.ApplyByPlayerHostility(initiatorFaction, responderFaction);
        }
    }

    private static IFaction GetMapFaction(PartyBase party)
        => party?.MapFaction?.MapFaction ?? party?.MapFaction;

    private static BattleCreationFlags DefaultFieldBattleFlags()
        => new BattleCreationFlags(
            forceRaid: false,
            forceSallyOut: false,
            forceVolunteers: false,
            forceSupplies: false,
            isSallyOutAmbush: false,
            forceBlockadeAttack: false,
            forceBlockadeSallyOutAttack: false,
            forceHideoutSendTroops: false);

    private static void RunOnGameThread(Action action, string context)
    {
        if (!GameThread.Instance.IsInitialized || GameThread.Instance.IsGameThread)
        {
            action();
            return;
        }

        GameThread.RunSafe(action, blocking: true, context: context);
    }
}
