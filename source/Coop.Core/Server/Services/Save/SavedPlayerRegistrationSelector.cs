using Common.Logging;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Serilog;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace Coop.Core.Server.Services.Save;

/// <summary>
/// Picks the rows of a loaded co-op session to restore as player registrations.
/// </summary>
public interface ISavedPlayerRegistrationSelector
{
    /// <summary>Selects at most one saved row per controller for the restorer. Drops blank controller IDs, shared hero or party claims,
    /// and dead heroes' rows when they cannot keep their parties.</summary>
    IReadOnlyList<Player> Select(IEnumerable<Player> savedPlayers);
}

/// <inheritdoc cref="ISavedPlayerRegistrationSelector"/>
internal class SavedPlayerRegistrationSelector : ISavedPlayerRegistrationSelector
{
    private static readonly ILogger Logger = LogManager.GetLogger<SavedPlayerRegistrationSelector>();

    // The fix hint for a skipped saved row the host can still repair by hand
    private const string CopySessionFileHint =
        "The next save writes the session file without it, so copy the session .json now and fix the copy";

    private readonly IObjectManager objectManager;
    private readonly IPlayerPartyRestorer playerPartyRestorer;

    public SavedPlayerRegistrationSelector(IObjectManager objectManager, IPlayerPartyRestorer playerPartyRestorer)
    {
        this.objectManager = objectManager;
        this.playerPartyRestorer = playerPartyRestorer;
    }

    public IReadOnlyList<Player> Select(IEnumerable<Player> savedPlayers)
    {
        var rowsWithController = new List<Player>();
        foreach (var player in savedPlayers)
        {
            if (player == null) continue;
            if (string.IsNullOrWhiteSpace(player.ControllerId))
            {
                Logger.Error(
                    "Skipped saved registration for hero {HeroId}: its controller id is blank. " +
                    CopySessionFileHint,
                    player.HeroId);
                continue;
            }

            rowsWithController.Add(player);
        }

        // Full and short ids can name the same hero or party, so compare the resolved objects.
        return SelectRestorableRows(ResolveClaims(rowsWithController));
    }

    private static IReadOnlyList<Player> SelectRestorableRows(SavedRowClaim[] claims)
    {
        var heroClaims = claims.Where(claim => claim.Hero != null).Select(claim => (claim.Player, Claimed: claim.Hero));
        // Only claim parties the campaign still gives this row, since a living hero can recover with another party.
        var partyClaims = claims.Where(claim => claim.KeepsParty).Select(claim => (claim.Player, Claimed: claim.Party));

        // A pre-#2400 save can give one hero or party to two controllers, so restore neither; remove once those saves
        // are unsupported. Checked over every row first, so the row order can't decide which controller keeps it.
        var skipped = new HashSet<Player>();
        foreach (var player in SharedClaims(heroClaims).Concat(SharedClaims(partyClaims)))
        {
            if (skipped.Add(player))
                Logger.Error(
                    "Skipped saved registration for hero {HeroId}: another saved controller names the same hero or party. " +
                    CopySessionFileHint,
                    player.HeroId);
        }

        foreach (var claim in claims.Where(IsDeadWithoutItsParty))
        {
            if (skipped.Add(claim.Player))
                Logger.Error(
                    "Skipped saved registration for dead hero {HeroId}: it cannot keep its saved party {PartyId}. " +
                    CopySessionFileHint,
                    claim.Player.HeroId,
                    claim.Player.MobilePartyId);
        }

        return SelectOneRowPerController(claims.Where(claim => !skipped.Contains(claim.Player))).ToArray();
    }

    private static bool IsDeadWithoutItsParty(SavedRowClaim claim) =>
        claim.Hero is { IsDead: true } && !claim.KeepsParty;

    private SavedRowClaim[] ResolveClaims(IReadOnlyList<Player> rows)
    {
        var heroes = new Hero[rows.Count];
        var savedHeroes = new List<Hero>(rows.Count);
        // KeepsParty needs every saved hero first, to tell whether another player's hero now owns the party
        for (var index = 0; index < rows.Count; index++)
        {
            if (objectManager.TryGetObject(rows[index].HeroId, out Hero hero))
            {
                heroes[index] = hero;
                savedHeroes.Add(hero);
            }
        }

        var claims = new SavedRowClaim[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            var player = rows[index];
            var hero = heroes[index];
            var party = objectManager.TryGetObject(player.MobilePartyId, out MobileParty found) ? found : null;

            bool keepsParty = hero != null && party != null && playerPartyRestorer.KeepsParty(hero, party, savedHeroes);
            claims[index] = new SavedRowClaim(player, hero, party, keepsParty);
        }

        return claims;
    }

    // Every row whose claimed hero or party is also claimed by a different controller
    private static IEnumerable<Player> SharedClaims<T>(IEnumerable<(Player Player, T Claimed)> claims) =>
        claims.GroupBy(claim => claim.Claimed)
            .Where(group => group.Select(claim => claim.Player.ControllerId).Distinct().Count() > 1)
            .SelectMany(group => group.Select(claim => claim.Player));

    // A save written before controller ids were unique can carry several rows for one controller. Rank duplicates by
    // party ownership (KeepsParty), then existing hero and party, then existing hero, falling back to the first row.
    private static IEnumerable<Player> SelectOneRowPerController(IEnumerable<SavedRowClaim> claims)
    {
        foreach (var group in claims.GroupBy(claim => claim.Player.ControllerId))
        {
            var registrations = group.ToArray();
            if (registrations.Length == 1)
            {
                yield return registrations[0].Player;
                continue;
            }

            var kept =
                registrations.FirstOrDefault(claim => claim.KeepsParty)?.Player ??
                registrations.FirstOrDefault(claim => claim.Hero != null && claim.Party != null)?.Player ??
                registrations.FirstOrDefault(claim => claim.Hero != null)?.Player ??
                registrations[0].Player;

            Logger.Warning(
                "Save carries {Count} registrations for controller {ControllerId} (heroes {HeroIds}); " +
                "restoring {KeptHeroId} and dropping the rest",
                registrations.Length,
                group.Key,
                string.Join(", ", registrations.Select(claim => claim.Player.HeroId)),
                kept.HeroId);

            yield return kept;
        }
    }

    /// <summary>
    /// A saved row with its resolved hero and party (null on a miss) and whether the campaign still gives it that party.
    /// </summary>
    private sealed class SavedRowClaim
    {
        public SavedRowClaim(Player player, Hero hero, MobileParty party, bool keepsParty)
        {
            Player = player;
            Hero = hero;
            Party = party;
            KeepsParty = keepsParty;
        }

        public Player Player { get; }
        public Hero Hero { get; }
        public MobileParty Party { get; }
        public bool KeepsParty { get; }
    }
}
