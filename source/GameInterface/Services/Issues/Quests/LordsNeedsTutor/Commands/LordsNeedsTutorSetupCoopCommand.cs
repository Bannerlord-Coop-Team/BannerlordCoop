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

        var (giver, pupil, how) = FindGiver(playerHero, playerClan, behavior);
        if (giver == null) return Failed(DescribeMissingGiver(playerHero));

        var loweredFrom = PrepareFallbackPupil(pupil);
        RaiseClanTier(playerClan);
        if (giver.Issue == null && !TryGiveIssue(giver, pupil, out var error)) return Failed(error);

        return BuildResult(giver, playerClan, how, loweredFrom);
    }

    private static (Hero Giver, Hero Pupil, string How) FindGiver(
        Hero playerHero, Clan playerClan, LordsNeedsTutorIssueBehavior behavior)
    {
        var existing = FindExistingOffer(playerHero);
        if (existing != null) return (existing, null, "offer");
        var vanilla = FindVanillaGiver(playerHero, behavior);
        if (vanilla != null) return (vanilla, null, "vanilla");

        var (giver, pupil) = FindFallbackPair(playerHero, playerClan);
        return (giver, pupil, "debug");
    }

    // A lord can hold one issue at a time, so reuse an untaken Tutor offer already in the save.
    private static Hero FindExistingOffer(Hero playerHero) => Hero.AllAliveHeroes.FirstOrDefault(hero =>
        hero.Issue is Issue offered && offered.IsOngoingWithoutQuest &&
        offered.IssueStayAliveConditions() && CanOffer(hero, playerHero));

    private static Hero FindVanillaGiver(Hero playerHero, LordsNeedsTutorIssueBehavior behavior) =>
        Hero.AllAliveHeroes.FirstOrDefault(hero =>
            hero.Issue == null && CanOffer(hero, playerHero) && behavior.ConditionsHold(hero, out _));

    private static (Hero Giver, Hero Pupil) FindFallbackPair(Hero playerHero, Clan playerClan)
    {
        var pairs = from giver in Hero.AllAliveHeroes
                    where giver.Issue == null && CanOffer(giver, playerHero) &&
                          giver.Age > 30f && !giver.IsMinorFactionHero && giver.Clan != null
                    from pupil in giver.Clan.AliveLords
                    where pupil != giver && IsPupilCandidate(pupil, playerClan)
                    orderby pupil.Level
                    select (giver, pupil);
        return pairs.FirstOrDefault();
    }

    // Pick a giver waiting in a settlement so the player can meet them to take the offer.
    private static bool CanOffer(Hero hero, Hero playerHero) =>
        hero.IsLord && !hero.IsPlayerHero() && !hero.Clan.IsPlayerClan() &&
        !hero.MapFaction.IsAtWarWith(playerHero.MapFaction) && hero.GetRelation(playerHero) >= -10 &&
        hero.CurrentSettlement != null && !hero.CurrentSettlement.IsHideout;

    private static string DescribeMissingGiver(Hero playerHero)
    {
        var youngMen = Hero.AllAliveHeroes
            .Where(hero => hero.IsLord && !hero.IsFemale && hero.Age >= 18f && hero.Age < 23f)
            .ToList();
        return $"No lord at peace with {playerHero.Name} can offer {nameof(Issue)}. " +
            $"{youngMen.Count} male lords are 18 to 22: {youngMen.Count(hero => hero.PartyBelongedTo != null)} in a party, " +
            $"{youngMen.Count(hero => hero.CurrentSettlement == null)} outside a settlement, {youngMen.Count(hero => !hero.IsActive)} inactive";
    }

    private static int? PrepareFallbackPupil(Hero pupil)
    {
        // Older saves can lack a pupil at the generation limit. The issue stays valid through level 20.
        if (pupil == null || pupil.Level <= 20) return null;
        var originalLevel = pupil.Level;
        pupil.Level = 20;
        return originalLevel;
    }

    private static void RaiseClanTier(Clan playerClan)
    {
        if (playerClan.Tier >= 2) return;
        var requiredRenown = Campaign.Current.Models.ClanTierModel.GetRequiredRenownForTier(2);
        playerClan.AddRenown(requiredRenown - playerClan.Renown);
    }

    private bool TryGiveIssue(Hero giver, Hero pupil, out string error)
    {
        error = null;
        byte[] captured;
        if (pupil != null) captured = creationStrategy.CapturePupil(pupil);
        else if (!creationStrategy.TryBuildDebugCapture(giver, out captured))
        {
            error = $"No default values could be found for {nameof(Issue)}";
            return false;
        }

        var potentialIssue = new PotentialIssueData(
            (in PotentialIssueData _, Hero owner) => creationStrategy.CreateIssue(owner, captured),
            typeof(Issue),
            IssueBase.IssueFrequency.Common);

        try
        {
            if (Campaign.Current.IssueManager.CreateNewIssue(in potentialIssue, giver)) return true;
            error = $"{giver.Name} was not given a registered {nameof(Issue)}";
            return false;
        }
        catch (Exception e)
        {
            giver.Issue?.IssueFinalized();
            error = $"Creating {nameof(Issue)} failed: {e.Message}";
            return false;
        }
    }

    private CoopCommandResult BuildResult(Hero giver, Clan playerClan, string how, int? loweredFrom)
    {
        if (giver.Issue is not Issue issue ||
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
        !hero.IsFemale && hero.Age >= 18f && hero.Age < (float)(23 - 200 / CampaignTime.DaysInYear) &&
        hero.PartyBelongedTo == null && hero.PartyBelongedToAsPrisoner == null && hero.IsActive &&
        hero.CurrentSettlement != null && hero.Clan != playerClan && (hero.Spouse == null || hero.Children.Count == 0);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");
}
