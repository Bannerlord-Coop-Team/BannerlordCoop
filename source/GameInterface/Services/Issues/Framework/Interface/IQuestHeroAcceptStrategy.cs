using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>
/// Opts into server-first acceptance. Capture runs on the server and Apply on the owner, after
/// the constructor has received the server's heroes in CreateSpecialHero call order.
/// The client still runs the code after each factory call. Gate non-idempotent writes in the quest.
/// </summary>
internal interface IQuestHeroAcceptStrategy : IQuestSolutionAcceptStrategy
{
    // Only heroes created for this quest, in CreateSpecialHero call order. Also used on disconnect.
    Hero[] GetCreatedHeroes(QuestBase quest);

    // A companion may have to leave its party or clan before removal.
    void RemoveCreatedHeroes(QuestBase quest);
}
