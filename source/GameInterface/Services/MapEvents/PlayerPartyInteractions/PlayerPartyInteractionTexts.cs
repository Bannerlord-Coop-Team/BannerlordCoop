using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

/// <summary>
/// Party-interaction dialog lines used by both the dialog registration and the dialog state.
/// </summary>
internal static class PlayerPartyInteractionTexts
{
    public static TextObject HostilePrompt => new TextObject("{=coop_player_party_hostile_prompt}Eh? What do you want?");
    public static TextObject HostileDemand => new TextObject("{=coop_player_party_hostile_offer_bubble}I offer you one chance to surrender or die");
    public static TextObject TradeProposal => new TextObject("{=str_coop_interaction_trade_proposal}I have a proposal that may benefit us both.");
    public static TextObject JoinClan => new TextObject("{=str_coop_interaction_join_clan}I wish to offer my services in your clan.");
    public static TextObject SwearAllegiance => new TextObject("{=str_coop_interaction_swear_allegiance}I wish to swear my allegiance to your majesty.");
}
