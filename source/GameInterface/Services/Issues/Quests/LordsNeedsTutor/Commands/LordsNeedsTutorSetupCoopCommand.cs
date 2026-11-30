using Common.Commands;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Newtonsoft.Json;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Issue = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssue;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Commands;

internal sealed class LordsNeedsTutorSetupCoopCommand : ICoopCommand
{
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly LordsNeedsTutorCreationCaptureStrategy creationStrategy;

    public LordsNeedsTutorSetupCoopCommand(
        IObjectManager objectManager,
        IPlayerManager playerManager,
        LordsNeedsTutorCreationCaptureStrategy creationStrategy)
    {
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.creationStrategy = creationStrategy;
    }

    public string Prefix => "coop.debug.issues.lords_needs_tutor";

    public string Name => "setup";

    public string Description => "Lets a player take Lord Needs a Tutor: reaches clan tier 2 and gives the issue to the first lord at peace with the player whose clan has a pupil.";

    public CoopCommandSide Side => CoopCommandSide.Server;

    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("controller_id", "The controller id of the player who will take the quest, see coop.debug.players.list."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!playerManager.TryGetPlayer(args[0], out var player))
        {
            return Failed($"Player with controller id '{args[0]}' not found");
        }

        if (!objectManager.TryGetObject<Hero>(player.HeroId, out var playerHero) ||
            !objectManager.TryGetObject<Clan>(player.ClanId, out var playerClan))
        {
            return Failed($"The hero or clan of player '{args[0]}' was not found");
        }

        var behavior = Campaign.Current.GetCampaignBehavior<LordsNeedsTutorIssueBehavior>();
        if (behavior == null)
        {
            return Failed($"{nameof(LordsNeedsTutorIssueBehavior)} is not running");
        }

        bool CanOffer(Hero hero) => hero.IsLord && !hero.IsPlayerHero() && !hero.MapFaction.IsAtWarWith(playerHero.MapFaction) &&
            hero.GetRelation(playerHero) >= -10;

        // Vanilla gives a lord one issue at a time, so an untaken Tutor offer already in the save is the usual giver
        var giver = Hero.AllAliveHeroes.FirstOrDefault(hero => hero.Issue is Issue offered && offered.IsOngoingWithoutQuest &&
            offered.IssueStayAliveConditions() && CanOffer(hero));
        giver ??= Hero.AllAliveHeroes.FirstOrDefault(hero => hero.Issue == null && CanOffer(hero) && behavior.ConditionsHold(hero, out _));

        if (giver == null)
        {
            var withPupil = Hero.AllAliveHeroes.Where(hero => hero.IsLord && !hero.IsPlayerHero() && behavior.ConditionsHold(hero, out _)).ToList();
            var youngMen = Hero.AllAliveHeroes.Where(hero => hero.IsLord && !hero.IsFemale && hero.Age >= 18f && hero.Age < 23f).ToList();
            return Failed($"No lord at peace with {playerHero.Name} can offer {nameof(Issue)}. {withPupil.Count} lords have a pupil, " +
                $"{withPupil.Count(hero => hero.Issue != null)} of them already offer another issue, " +
                $"{withPupil.Count(hero => hero.MapFaction.IsAtWarWith(playerHero.MapFaction))} are at war with the player. " +
                $"{youngMen.Count} male lords are 18 to 22: {youngMen.Count(hero => hero.PartyBelongedTo != null)} in a party, " +
                $"{youngMen.Count(hero => hero.CurrentSettlement == null)} outside a settlement, {youngMen.Count(hero => hero.Level > 15)} above level 15, " +
                $"{youngMen.Count(hero => !hero.IsActive)} inactive. Tutor offers in the save: " +
                $"{Hero.AllAliveHeroes.Count(hero => hero.Issue is Issue)}");
        }

        if (playerClan.Tier < 2)
        {
            playerClan.AddRenown(Campaign.Current.Models.ClanTierModel.GetRequiredRenownForTier(2) - playerClan.Renown);
        }

        if (giver.Issue == null)
        {
            if (!creationStrategy.TryBuildDebugCapture(giver, out var captured))
            {
                return Failed($"No default values could be found for {nameof(Issue)}");
            }

            var potentialIssue = new PotentialIssueData(
                (in PotentialIssueData _, Hero owner) => creationStrategy.CreateIssue(owner, captured),
                typeof(Issue),
                IssueBase.IssueFrequency.Common);

            try
            {
                Campaign.Current.IssueManager.CreateNewIssue(in potentialIssue, giver);
            }
            catch (Exception e)
            {
                giver.Issue?.IssueFinalized();
                return Failed($"Creating {nameof(Issue)} failed: {e.Message}");
            }
        }

        if (!(giver.Issue is Issue issue) ||
            !objectManager.TryGetId(giver, out var giverId) ||
            !objectManager.TryGetId(issue._youngHero, out var pupilId))
        {
            return Failed($"{giver.Name} was not given a registered {nameof(Issue)}");
        }

        return new CoopCommandResult(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
        {
            giverId,
            giver = giver.Name.ToString(),
            pupilId,
            pupil = issue._youngHero.Name.ToString(),
            issueId = issue.StringId,
            clanTier = playerClan.Tier,
        }));
    }

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");
}
