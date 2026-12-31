using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Localization;
using GameInterface.Services.BugReporting;
using GameInterface.Services.MobileParties.Messages.Unstuck;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Interfaces;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Settlements.Interfaces;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Localization;

namespace GameInterface.Services.MobileParties.Handlers;

/// <summary>
/// Dedicated recovery flow behind coop.unstuck. The client forwards
/// <see cref="PlayerUnstuckRequested"/> to the server as <see cref="NetworkRequestPlayerUnstuck"/>;
/// the server force-applies every applicable exit (broken captivity, map event, follower army, siege camp,
/// settlement, unusable map spot) for the requesting connection's registered player through
/// <see cref="IServerPlayerUnstuck"/>, with each step guarded independently, so one broken exit flow
/// cannot block the others; the
/// <see cref="NetworkPlayerUnstuckResult"/> reply then lets the requesting client clear the
/// local-only encounter and menu state the server cannot see. Intentionally separate from the
/// normal exit request flows — those carry gating state that may be exactly what is stuck.
/// </summary>
internal class PlayerUnstuckHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<PlayerUnstuckHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IBugReportService bugReportService;
    private readonly IObjectManager objectManager;
    private readonly IPlayerCaptivityInterface playerCaptivityInterface;
    private readonly IPlayerManager playerManager;
    private readonly ISettlementInterface settlementInterface;
    private readonly IServerPlayerUnstuck serverPlayerUnstuck;

    public PlayerUnstuckHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IBugReportService bugReportService,
        IObjectManager objectManager,
        IPlayerCaptivityInterface playerCaptivityInterface,
        IPlayerManager playerManager,
        ISettlementInterface settlementInterface,
        IServerPlayerUnstuck serverPlayerUnstuck)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.bugReportService = bugReportService;
        this.objectManager = objectManager;
        this.playerCaptivityInterface = playerCaptivityInterface;
        this.playerManager = playerManager;
        this.settlementInterface = settlementInterface;
        this.serverPlayerUnstuck = serverPlayerUnstuck;

        messageBroker.Subscribe<PlayerUnstuckRequested>(Handle_PlayerUnstuckRequested);
        messageBroker.Subscribe<NetworkRequestPlayerUnstuck>(Handle_NetworkRequestPlayerUnstuck);
        messageBroker.Subscribe<NetworkPlayerUnstuckResult>(Handle_NetworkPlayerUnstuckResult);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<PlayerUnstuckRequested>(Handle_PlayerUnstuckRequested);
        messageBroker.Unsubscribe<NetworkRequestPlayerUnstuck>(Handle_NetworkRequestPlayerUnstuck);
        messageBroker.Unsubscribe<NetworkPlayerUnstuckResult>(Handle_NetworkPlayerUnstuckResult);
    }

    /// <summary>
    /// Client: forward the local unstuck request to the server.
    /// </summary>
    private void Handle_PlayerUnstuckRequested(MessagePayload<PlayerUnstuckRequested> payload)
    {
        if (ModInformation.IsServer) return;

        if (!objectManager.TryGetIdWithLogging(payload.What.Party, out var partyId)) return;

        // Optional: the hero speeds up server-side captivity resolution but is not required.
        objectManager.TryGetId(Hero.MainHero, out var heroId);

        network.SendAll(new NetworkRequestPlayerUnstuck(partyId, heroId));
    }

    /// <summary>
    /// Server: force-apply every applicable exit for the requesting connection's registered party
    /// and report back to that connection.
    /// </summary>
    private void Handle_NetworkRequestPlayerUnstuck(MessagePayload<NetworkRequestPlayerUnstuck> payload)
    {
        if (!ModInformation.IsServer) return;

        if (!(payload.Who is NetPeer requester))
        {
            Logger.Warning("{Message} arrived without a source peer; cannot resolve the requesting player",
                nameof(NetworkRequestPlayerUnstuck));
            return;
        }

        var data = payload.What;
        GameThread.RunSafe(() => UnstuckRequester(requester, data), context: nameof(PlayerUnstuckHandler));
    }

    private void UnstuckRequester(NetPeer requester, NetworkRequestPlayerUnstuck request)
    {
        if (!playerManager.TryGetPlayer(requester, out var player))
        {
            // No kick: a peer without a player may still be joining.
            Logger.Warning("Unstuck request from peer {PeerId} with no registered player", requester.Id);
            return;
        }

        // The request ids can be stale local state; only the registration decides what is changed.
        if (request.PartyId != player.MobilePartyId ||
            (!string.IsNullOrEmpty(request.HeroId) && request.HeroId != player.HeroId))
        {
            Logger.Warning(
                "Unstuck request names party {RequestedPartyId} and hero {RequestedHeroId} but controller {ControllerId} is registered with party {PartyId} and hero {HeroId}; unsticking the registered player",
                request.PartyId, request.HeroId, player.ControllerId, player.MobilePartyId, player.HeroId);
        }

        try
        {
            ApplyServerUnstuck(player);
        }
        finally
        {
            TryRequestBugReport(requester);
        }
    }

    private void TryRequestBugReport(NetPeer requester)
    {
        if (!BugReportConfig.UnstuckCommandReportsEnabled) return;

        try
        {
            bugReportService.RequestReport("unstuck", requester);
        }
        catch (Exception exception)
        {
            Logger.Warning(exception, "Could not start the unstuck diagnostic bug report");
        }
    }

    // The DEBUG siege defense fixture patches this method by name and binds its player parameter.
    // Operator runs call the service directly, so only network requests reach it.
    private void ApplyServerUnstuck(Player player)
    {
        serverPlayerUnstuck.Apply(player, forceCaptivityRelease: false);
    }

    /// <summary>
    /// Requesting client: the server finished its part — clear the local-only encounter and menu
    /// state it cannot see, then surface the combined report.
    /// </summary>
    private void Handle_NetworkPlayerUnstuckResult(MessagePayload<NetworkPlayerUnstuckResult> payload)
    {
        if (ModInformation.IsServer) return;

        var data = payload.What;
        GameThread.RunSafe(() => ApplyLocalCleanup(data), context: nameof(PlayerUnstuckHandler));
    }

    private void ApplyLocalCleanup(NetworkPlayerUnstuckResult data)
    {
        var mainParty = MobileParty.MainParty;
        if (mainParty == null) return;

        // Only the stuck player's client applies local cleanup.
        if (!objectManager.TryGetId(mainParty, out var mainPartyId) || mainPartyId != data.PartyId) return;

        var actions = new List<string>(data.Actions ?? Array.Empty<string>());
        var hero = Hero.MainHero;
        if (data.Captivity != UnstuckCaptivity.Unknown)
        {
            var repairFailed = new TextObject("{=str_coop_unstuck_captivity_repair_failed}Failed to restore captivity status: {ERROR}");
            TryStep(actions, "captivity repair", repairFailed, () =>
            {
                RepairCaptivity(hero, data);
                return null;
            });
        }

        if (hero?.IsPrisoner == true || data.Captivity == UnstuckCaptivity.Held)
        {
            actions.Add(new TextObject("{=str_coop_unstuck_still_captive}You are still a prisoner.").ToString());
        }
        else if (PlayerEncounter.Current != null || mainParty.CurrentSettlement != null || GetLocalEncounterSettlementSafe() != null)
        {
            var cleanupFailed = new TextObject("{=str_coop_unstuck_encounter_cleanup_failed}Failed to clear the local encounter: {ERROR}");
            TryStep(actions, "local encounter cleanup", cleanupFailed, () =>
            {
                using (new AllowedThread())
                {
                    settlementInterface.EndSettlementEncounter();
                }
                return new TextObject("{=str_coop_unstuck_cleared_local_encounter}Cleared the local settlement/encounter state.");
            });
        }
        else if (GetCurrentMenuContextSafe() != null)
        {
            var menuExitFailed = new TextObject("{=str_coop_unstuck_menu_exit_failed}Failed to exit the game menu: {ERROR}");
            TryStep(actions, "menu exit", menuExitFailed, () =>
            {
                GameMenu.ExitToLast();
                return new TextObject("{=str_coop_unstuck_exited_menu}Exited the stuck game menu.");
            });
        }

        messageBroker.Publish(this, new PlayerUnstuckCompleted(data.PartyId, actions.ToArray()));
        ShowReport(actions);
    }

    private void RepairCaptivity(Hero hero, NetworkPlayerUnstuckResult data)
    {
        if (hero == null || !objectManager.TryGetId(hero, out var heroId) || heroId != data.HeroId) return;

        if (data.Captivity == UnstuckCaptivity.Free)
        {
            playerCaptivityInterface.SetCaptor(hero, null);
            return;
        }

        if (!objectManager.TryGetObjectWithLogging<PartyBase>(data.CaptorPartyId, out var captor))
            throw new InvalidOperationException($"Captor {data.CaptorPartyId} was not found.");

        playerCaptivityInterface.SetCaptor(hero, captor);
    }

    private static void TryStep(List<string> actions, string step, TextObject failedText, Func<TextObject> apply)
    {
        try
        {
            var line = apply();
            if (line != null) actions.Add(line.ToString());
        }
        catch (Exception e)
        {
            Logger.Error(e, "Unstuck step {Step} failed", step);
            TextObject error = LiteralText.From($"{e.GetType().Name} ({e.Message})");
            actions.Add(failedText.SetTextVariable("ERROR", error).ToString());
        }
    }

    /// <summary>
    /// Settlement.CurrentSettlement dereferences the local captivity and encounter statics, which
    /// can be half-built in exactly the broken states this flow recovers from. Treat a throw as none.
    /// </summary>
    private static Settlement GetLocalEncounterSettlementSafe()
    {
        try
        {
            return Settlement.CurrentSettlement;
        }
        catch (NullReferenceException)
        {
            return null;
        }
    }

    private static MenuContext GetCurrentMenuContextSafe()
    {
        try
        {
            return Campaign.Current.CurrentMenuContext;
        }
        catch (NullReferenceException)
        {
            return null;
        }
    }

    private static void ShowReport(List<string> actions)
    {
        foreach (var action in actions)
        {
            var line = new TextObject("{=str_coop_unstuck_report_line}[Unstuck] {ACTION}")
                .SetTextVariable("ACTION", LiteralText.From(action));
            InformationText.Show(line);
        }
    }
}
