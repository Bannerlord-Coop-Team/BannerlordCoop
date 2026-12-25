using TaleWorlds.CampaignSystem;
using TaleWorlds.Localization;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

public class PlayerPartyInteractionCampaignBehavior : CampaignBehaviorBase
{
    private const string RootToken = "start";
    private const string InitialToken = "coop_player_party_interaction_initial";
    private const string ServiceToken = "coop_player_party_interaction_services";
    private const string MarriageToken = "coop_player_party_interaction_marriage";
    private const string DivorceToken = "coop_player_party_interaction_divorce";
    private const string ResponderToken = "coop_player_party_interaction_responder";
    private const string HostileConfirmToken = "coop_player_party_interaction_hostile_confirm";
    private const string InitiatorWaitToken = "coop_player_party_interaction_initiator_wait";
    private const string MercenaryConfirmToken = "coop_player_party_interaction_mercenary_confirm";
    private const string CloseToken = "close_window";
    private const int PlayerPartyDialogPriority = 10000;

    private static TextObject LeaveNow => new TextObject("{=str_coop_interaction_leave_now}I must leave now.");

    public override void RegisterEvents()
    {
        CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, AddDialogs);
    }

    public override void SyncData(IDataStore dataStore)
    {
    }

    private void AddDialogs(CampaignGameStarter starter)
    {
        starter.AddPlayerLine(
            "coop_player_party_interaction_leave_clan",
            InitialToken,
            CloseToken,
            GameTexts.FindText("str_coop_clan_leave_dialogue").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.LeaveClan),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.LeaveClan),
            PlayerPartyDialogPriority,
            IsLeaveClanEnabled,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_remove_from_clan",
            InitialToken,
            CloseToken,
            GameTexts.FindText("str_coop_clan_remove_player_dialogue").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.RemoveFromClan),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.RemoveFromClan),
            PlayerPartyDialogPriority,
            IsRemoveFromClanEnabled,
            null);

        starter.AddDialogLine(
            "coop_player_party_interaction_initial_line",
            RootToken,
            InitialToken,
            "{=!}{COOP_PLAYER_PARTY_INTERACTION_TEXT}",
            () => IsPhase(PlayerPartyInteractionPhase.InitialOptions),
            null,
            PlayerPartyDialogPriority,
            null);

        starter.AddDialogLine(
            "coop_player_party_interaction_services_line",
            ServiceToken,
            ServiceToken,
            "{=!}{COOP_PLAYER_PARTY_INTERACTION_TEXT}",
            () => IsPhase(PlayerPartyInteractionPhase.OfferServices),
            null,
            PlayerPartyDialogPriority,
            null);

        starter.AddDialogLine(
            "coop_player_party_interaction_responder_line",
            RootToken,
            ResponderToken,
            "{=!}{COOP_PLAYER_PARTY_INTERACTION_TEXT}",
            () => IsPhase(PlayerPartyInteractionPhase.WaitingForProposal, PlayerPartyInteractionPhase.ProposalPending),
            null,
            PlayerPartyDialogPriority,
            null);

        // pvpBlockLeave can leave a waiting responder with no answer, and a click on a dialog without answers
        // continues it, which ends the conversation unless a partner line follows.
        starter.AddDialogLine(
            "coop_player_party_interaction_responder_wait_line",
            ResponderToken,
            ResponderToken,
            "{=!}{COOP_PLAYER_PARTY_INTERACTION_TEXT}",
            () => IsPhase(PlayerPartyInteractionPhase.WaitingForProposal) &&
                  !PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave),
            null,
            PlayerPartyDialogPriority,
            null);

        starter.AddDialogLine(
            "coop_player_party_interaction_initiator_wait_line",
            InitiatorWaitToken,
            InitiatorWaitToken,
            "{=!}{COOP_PLAYER_PARTY_INTERACTION_TEXT}",
            () => IsPhase(PlayerPartyInteractionPhase.WaitingForResponse, PlayerPartyInteractionPhase.TradeActive),
            null,
            PlayerPartyDialogPriority,
            null);

        starter.AddDialogLine(
            "coop_player_party_interaction_hostile_confirm_line",
            HostileConfirmToken,
            HostileConfirmToken,
            // AddDialogLine takes the unrendered {=id} template and localizes it per line, so pass Value, not ToString().
            PlayerPartyInteractionTexts.HostilePrompt.Value,
            () => IsPhase(PlayerPartyInteractionPhase.HostileDemandConfirm),
            null,
            PlayerPartyDialogPriority,
            null);

        starter.AddDialogLine(
            "coop_player_party_interaction_hostile_responder_line",
            RootToken,
            ResponderToken,
            PlayerPartyInteractionTexts.HostileDemand.Value,
            () => IsPhase(PlayerPartyInteractionPhase.HostileDemandPending),
            null,
            PlayerPartyDialogPriority,
            null);

        starter.AddDialogLine(
            "coop_player_party_interaction_mercenary_confirm_line",
            MercenaryConfirmToken,
            MercenaryConfirmToken,
            "{=!}{COOP_PLAYER_PARTY_INTERACTION_TEXT}",
            () => IsPhase(PlayerPartyInteractionPhase.MercenaryConfirm),
            null,
            PlayerPartyDialogPriority,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_trade",
            InitialToken,
            InitiatorWaitToken,
            PlayerPartyInteractionTexts.TradeProposal.Value,
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.TradeProposal) &&
                !PlayerPartyInteractionDialogState.CanOfferPeace(),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.TradeProposal),
            PlayerPartyDialogPriority,
            IsTradeProposalEnabled,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_trade_peace",
            InitialToken,
            InitiatorWaitToken,
            GameTexts.FindText("str_coop_trade_or_peace_request").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.TradeProposal) &&
                PlayerPartyInteractionDialogState.CanOfferPeace(),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.TradeProposal),
            PlayerPartyDialogPriority,
            IsTradeProposalEnabled,
            null);

        AddMarriageDialogs(starter);
        AddDivorceDialogs(starter);

        starter.AddPlayerLine(
            "coop_player_party_interaction_map_tracking",
            InitialToken,
            InitiatorWaitToken,
            GameTexts.FindText("str_coop_map_tracking_request").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.RequestMapTracking),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.RequestMapTracking),
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_stop_map_tracking",
            InitialToken,
            CloseToken,
            GameTexts.FindText("str_coop_map_tracking_stop").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.StopMapTracking),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.StopMapTracking),
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_services",
            InitialToken,
            ServiceToken,
            "{=str_coop_interaction_offer_services}I wish to offer my services.",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.OfferServices),
            PlayerPartyInteractionDialogState.ShowServiceOptions,
            PlayerPartyDialogPriority,
            IsOfferServicesEnabled,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_practice_battle",
            InitialToken,
            InitiatorWaitToken,
            GameTexts.FindText("str_coop_practice_battle_request").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.PracticeBattle),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.PracticeBattle),
            PlayerPartyDialogPriority,
            IsPracticeBattleEnabled,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_hostile_demand",
            InitialToken,
            HostileConfirmToken,
            "{=VrnlUvV8}I'm here to deliver you my demands!",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.HostileDemand),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.HostileDemand),
            PlayerPartyDialogPriority,
            IsHostileDemandEnabled,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_join_clan",
            ServiceToken,
            ServiceToken,
            PlayerPartyInteractionTexts.JoinClan.Value,
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan),
            PlayerPartyInteractionDialogState.ConfirmClanJoin,
            PlayerPartyDialogPriority,
            IsJoinClanEnabled,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_vassal",
            ServiceToken,
            InitiatorWaitToken,
            PlayerPartyInteractionTexts.SwearAllegiance.Value,
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.Vassal),
            PlayerPartyDialogPriority,
            IsVassalEnabled,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_mercenary_select",
            ServiceToken,
            MercenaryConfirmToken,
            "{=str_coop_interaction_join_mercenary}I wish to join as a mercenary.",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary),
            PlayerPartyInteractionDialogState.SelectMercenary,
            PlayerPartyDialogPriority,
            IsMercenaryEnabled,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_mercenary_confirm",
            MercenaryConfirmToken,
            InitiatorWaitToken,
            "{=str_coop_interaction_accept_terms}I accept these terms.",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.ConfirmMercenary),
            PlayerPartyInteractionDialogState.ConfirmMercenary,
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_mercenary_cancel",
            MercenaryConfirmToken,
            ServiceToken,
            "{=str_coop_interaction_never_mind}On second thought, never mind.",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.CancelMercenary),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.CancelMercenary),
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_hostile_confirm",
            HostileConfirmToken,
            InitiatorWaitToken,
            "{=coop_player_party_hostile_offer}I offer you one chance to surrender or die.",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.ConfirmHostileDemand),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.ConfirmHostileDemand),
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_hostile_cancel",
            HostileConfirmToken,
            CloseToken,
            "{=coop_player_party_hostile_cancel}Forgive me. It's nothing.",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.CancelHostileDemand),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.CancelHostileDemand),
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_accept",
            ResponderToken,
            InitiatorWaitToken,
            "{=str_coop_interaction_accept}I accept.",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.AcceptProposal) &&
                !PlayerPartyInteractionDialogState.IsMarriageProposal,
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.AcceptProposal),
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_decline",
            ResponderToken,
            CloseToken,
            "{=str_coop_interaction_decline}I decline.",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.DeclineProposal),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.DeclineProposal),
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_hostile_refuse",
            ResponderToken,
            CloseToken,
            "{=jBN2LlgF}We'll fight to our last drop of blood!",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.RefuseHostileDemand),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.RefuseHostileDemand),
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_hostile_yield",
            ResponderToken,
            CloseToken,
            "{=coop_player_party_hostile_yield}I yield! Call your men off.",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.YieldHostileDemand),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.YieldHostileDemand),
            PlayerPartyDialogPriority,
            IsYieldHostileDemandEnabled,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_leave_initial",
            InitialToken,
            CloseToken,
            LeaveNow.Value,
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.Leave),
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_leave_services",
            ServiceToken,
            CloseToken,
            "{=str_coop_interaction_nevermind}Nevermind.",
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.Leave),
            PlayerPartyDialogPriority,
            null,
            null);

        starter.AddPlayerLine(
            "coop_player_party_interaction_leave_responder",
            ResponderToken,
            CloseToken,
            LeaveNow.Value,
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave),
            () => PlayerPartyInteractionDialogState.Submit(PlayerPartyInteractionOption.Leave),
            PlayerPartyDialogPriority,
            null,
            null);
    }

    private static bool IsTradeProposalEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.TradeProposal, out explanation);

    private static void AddMarriageDialogs(CampaignGameStarter starter)
    {
        starter.AddPlayerLine(
            "coop_player_party_interaction_marriage", InitialToken, MarriageToken,
            GameTexts.FindText("str_coop_marriage_propose").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.ProposeMarriage),
            PlayerPartyInteractionDialogState.ShowMarriageOptions,
            PlayerPartyDialogPriority, IsMarriageEnabled);

        starter.AddDialogLine(
            "coop_player_party_interaction_marriage_choices", MarriageToken, MarriageToken,
            "{=!}{COOP_PLAYER_PARTY_INTERACTION_TEXT}",
            () => IsPhase(PlayerPartyInteractionPhase.MarriageOptions, PlayerPartyInteractionPhase.WaitingForResponse), null, PlayerPartyDialogPriority);

        starter.AddDialogLine(
            "coop_player_party_interaction_marriage_response", ResponderToken, ResponderToken,
            "{=!}{COOP_PLAYER_PARTY_INTERACTION_TEXT}",
            () => PlayerPartyInteractionDialogState.IsMarriageProposal, null, PlayerPartyDialogPriority);

        starter.AddPlayerLine(
            "coop_player_party_interaction_marriage_accept", ResponderToken, ResponderToken,
            GameTexts.FindText("str_coop_marriage_accept").ToString(),
            () => PlayerPartyInteractionDialogState.IsMarriageProposal &&
                PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.AcceptProposal),
            PlayerPartyInteractionDialogState.AcceptProposal, PlayerPartyDialogPriority);

        starter.AddPlayerLine(
            "coop_player_party_interaction_patrilineal", MarriageToken, MarriageToken,
            GameTexts.FindText("str_coop_marriage_patrilineal").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.PatrilinealMarriage),
            () => PlayerPartyInteractionDialogState.ProposeMarriage(matrilineal: false),
            PlayerPartyDialogPriority, IsPatrilinealMarriageEnabled);

        starter.AddPlayerLine(
            "coop_player_party_interaction_matrilineal", MarriageToken, MarriageToken,
            GameTexts.FindText("str_coop_marriage_matrilineal").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.MatrilinealMarriage),
            () => PlayerPartyInteractionDialogState.ProposeMarriage(matrilineal: true),
            PlayerPartyDialogPriority, IsMatrilinealMarriageEnabled);

        starter.AddPlayerLine(
            "coop_player_party_interaction_marriage_cancel", MarriageToken, RootToken,
            GameTexts.FindText("str_cancel").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.CancelMarriage),
            PlayerPartyInteractionDialogState.CancelMarriageOptions,
            PlayerPartyDialogPriority);
    }

    private static void AddDivorceDialogs(CampaignGameStarter starter)
    {
        starter.AddPlayerLine(
            "coop_player_party_interaction_divorce", InitialToken, DivorceToken,
            GameTexts.FindText("str_coop_divorce_propose").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.ProposeDivorce),
            PlayerPartyInteractionDialogState.ShowDivorceOptions,
            PlayerPartyDialogPriority);

        starter.AddDialogLine(
            "coop_player_party_interaction_divorce_choices", DivorceToken, DivorceToken,
            "{=!}{COOP_PLAYER_PARTY_INTERACTION_TEXT}",
            () => IsPhase(PlayerPartyInteractionPhase.DivorceOptions), null, PlayerPartyDialogPriority);

        starter.AddPlayerLine(
            "coop_player_party_interaction_divorce_stay", DivorceToken, CloseToken,
            "{=!}{COOP_DIVORCE_STAY_TEXT}",
            () => HasDivorceOption(PlayerPartyInteractionOption.DivorceStayInClan, "COOP_DIVORCE_STAY_TEXT", leaveClan: false),
            () => PlayerPartyInteractionDialogState.ConfirmDivorce(leaveClan: false),
            PlayerPartyDialogPriority);

        starter.AddPlayerLine(
            "coop_player_party_interaction_divorce_leave", DivorceToken, DivorceToken,
            "{=!}{COOP_DIVORCE_LEAVE_TEXT}",
            () => HasDivorceOption(PlayerPartyInteractionOption.DivorceLeaveClan, "COOP_DIVORCE_LEAVE_TEXT", leaveClan: true),
            () => PlayerPartyInteractionDialogState.ConfirmDivorce(leaveClan: true),
            PlayerPartyDialogPriority, IsDivorceLeaveClanEnabled);

        starter.AddPlayerLine(
            "coop_player_party_interaction_divorce_cancel", DivorceToken, RootToken,
            GameTexts.FindText("str_cancel").ToString(),
            () => PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.CancelDivorce),
            PlayerPartyInteractionDialogState.CancelDivorceOptions,
            PlayerPartyDialogPriority);
    }

    private static bool HasDivorceOption(PlayerPartyInteractionOption option, string textVariable, bool leaveClan)
    {
        MBTextManager.SetTextVariable(textVariable, PlayerPartyInteractionDialogState.GetDivorceClanOptionText(leaveClan));
        return PlayerPartyInteractionDialogState.HasOption(option);
    }

    private static bool IsLeaveClanEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.LeaveClan, out explanation);

    private static bool IsRemoveFromClanEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.RemoveFromClan, out explanation);

    private static bool IsDivorceLeaveClanEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.DivorceLeaveClan, out explanation);

    private static bool IsMarriageEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.ProposeMarriage, out explanation);

    private static bool IsPatrilinealMarriageEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.PatrilinealMarriage, out explanation);

    private static bool IsMatrilinealMarriageEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.MatrilinealMarriage, out explanation);

    private static bool IsOfferServicesEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.OfferServices, out explanation);

    private static bool IsJoinClanEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan, out explanation);

    private static bool IsVassalEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal, out explanation);

    private static bool IsMercenaryEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary, out explanation);
    private static bool IsHostileDemandEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.HostileDemand, out explanation);

    private static bool IsPracticeBattleEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.PracticeBattle, out explanation);

    private static bool IsYieldHostileDemandEnabled(out TextObject explanation)
        => PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.YieldHostileDemand, out explanation);

    private static bool IsPhase(params PlayerPartyInteractionPhase[] phases)
    {
        MBTextManager.SetTextVariable("COOP_PLAYER_PARTY_INTERACTION_TEXT", PlayerPartyInteractionDialogState.GetDialogText());

        foreach (var phase in phases)
        {
            if (PlayerPartyInteractionDialogState.Phase == phase)
                return true;
        }

        return false;
    }
}
