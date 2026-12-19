using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Relays every hero death, runs cancellation as the owner and retains blocked cancellations for this session.</summary>
public interface IIssueCancellationCoordinator
{
    // Tests check that detached issues never enter the retry queue.
    bool IsPending(IssueBase issue);
    bool BeforeCancellation(IssueBase issue, TextObject log, out IDisposable owner);
    bool BeforeHeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail,
        bool showNotification, out IDisposable owner);
    bool BeforeGiverOwnerChange(IssueBase issue, Hero deadOwner);
    void CancelForPlayerDeath(string controllerId, Hero oldHero, MobileParty originalParty);

    // The vanilla journal line for an agreement the giver's death cancelled
    TextObject BuildGiverDeathLog(IssueBase issue);
    void Retry();
}
