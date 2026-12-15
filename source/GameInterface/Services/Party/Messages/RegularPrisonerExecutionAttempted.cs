using Common.Messaging;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Party.Messages;

/// <summary>The player confirmed executing one regular prisoner of their party on the party screen.</summary>
internal readonly struct RegularPrisonerExecutionAttempted : IEvent
{
    public readonly CharacterObject Character;

    public RegularPrisonerExecutionAttempted(CharacterObject character)
    {
        Character = character;
    }
}
