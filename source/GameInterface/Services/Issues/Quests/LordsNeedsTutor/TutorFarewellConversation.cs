using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

internal interface ITutorFarewellConversation
{
    bool CanOpen();
    void Open(Hero pupil);
}

internal sealed class TutorFarewellConversation : ITutorFarewellConversation
{
    public bool CanOpen() => Settlement.CurrentSettlement == null && PlayerEncounter.Current == null &&
        MapEvent.PlayerMapEvent == null && GameStateManager.Current.ActiveState is MapState;

    public void Open(Hero pupil) =>
        CampaignMapConversation.OpenConversation(new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty),
            new ConversationCharacterData(pupil.CharacterObject, PartyBase.MainParty));
}
