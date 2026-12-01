using Common.Commands;
using GameInterface.Services.Clans.Extensions;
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

        // The server only allows an issue talk with a giver the player is with, so the giver has to wait in a settlement
        bool CanOffer(Hero hero) => hero.IsLord && !hero.IsPlayerHero() && !hero.Clan.IsPlayerClan() && !hero.MapFaction.IsAtWarWith(playerHero.MapFaction) &&
            hero.GetRelation(playerHero) >= -10 && hero.CurrentSettlement != null && !hero.CurrentSettlement.IsHideout;

        // Vanilla gives a lord one issue at a time, so an untaken Tutor offer already in the save is the usual giver
        var giver = Hero.AllAliveHeroes.FirstOrDefault(hero => hero.Issue is Issue offered && offered.IsOngoingWithoutQuest &&
            offered.IssueStayAliveConditions() && CanOffer(hero));
        Hero pupil = null;
        var how = "offer";
        int? loweredFrom = null;
        if (giver == null)
        {
            giver = Hero.AllAliveHeroes.FirstOrDefault(hero => hero.Issue == null && CanOffer(hero) && behavior.ConditionsHold(hero, out _));
            how = "vanilla";
        }
        if (giver == null)
        {
            // Older saves have no pupil at vanilla's level 15 limit, so take one the issue still keeps alive (level 20)
            var pairs = Hero.AllAliveHeroes
                .Where(hero => hero.Issue == null && CanOffer(hero) && hero.Age > 30f && !hero.IsMinorFactionHero && hero.Clan != null)
                .SelectMany(hero => hero.Clan.AliveLords.Where(young => young != hero && IsPupilCandidate(young, playerClan))
                    .Select(young => (giver: hero, pupil: young)))
                .OrderBy(pair => pair.pupil.Level)
                .ToList();
            if (pairs.Count == 0)
            {
                var youngMen = Hero.AllAliveHeroes.Where(hero => hero.IsLord && !hero.IsFemale && hero.Age >= 18f && hero.Age < 23f).ToList();
                return Failed($"No lord at peace with {playerHero.Name} can offer {nameof(Issue)}. " +
                    $"{youngMen.Count} male lords are 18 to 22: {youngMen.Count(hero => hero.PartyBelongedTo != null)} in a party, " +
                    $"{youngMen.Count(hero => hero.CurrentSettlement == null)} outside a settlement, {youngMen.Count(hero => !hero.IsActive)} inactive");
            }
            (giver, pupil) = pairs[0];
            how = "debug";
            if (pupil.Level > 20)
            {
                loweredFrom = pupil.Level;
                pupil.Level = 20;
            }
        }

        if (playerClan.Tier < 2)
        {
            playerClan.AddRenown(Campaign.Current.Models.ClanTierModel.GetRequiredRenownForTier(2) - playerClan.Renown);
        }

        if (giver.Issue == null)
        {
            byte[] captured;
            if (pupil != null) captured = creationStrategy.CapturePupil(pupil);
            else if (!creationStrategy.TryBuildDebugCapture(giver, out captured))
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
            settlementId = giver.CurrentSettlement.StringId,
            how,
            pupilLevel = issue._youngHero.Level,
            loweredFrom,
            stayAlive = issue.IssueStayAliveConditions(),
        }));
    }

    // The issue's own stay-alive rules without vanilla's level 15 generation limit
    private static bool IsPupilCandidate(Hero hero, Clan playerClan) =>
        !hero.IsFemale && hero.Age >= 18f && hero.Age < (float)(23 - 200 / CampaignTime.DaysInYear) && hero.PartyBelongedTo == null && hero.PartyBelongedToAsPrisoner == null &&
        hero.IsActive && hero.CurrentSettlement != null && hero.Clan != playerClan && (hero.Spouse == null || hero.Children.Count == 0);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");
}
