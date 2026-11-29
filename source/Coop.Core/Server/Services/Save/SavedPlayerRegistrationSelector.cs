using Common.Logging;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Serilog;
using System;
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
    /// <summary>Selects one valid row per controller, restores each row's player graph, and drops any whose party still belongs to another hero.</summary>
    IReadOnlyList<Player> SelectAndRestore(IEnumerable<Player> savedPlayers);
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

    public IReadOnlyList<Player> SelectAndRestore(IEnumerable<Player> savedPlayers)
    {
        // A row can name a hero or party by its full or its short id, so claims compare the objects they resolve to.
        var (claims, savedHeroes) = ResolveClaims(FilterValidControllerIds(savedPlayers));
        var selected = SelectValidRows(claims);
        var restored = RestoreSelected(selected);
        return KeepOwnedParties(restored, savedHeroes);
    }

    private static IEnumerable<Player> FilterValidControllerIds(IEnumerable<Player> savedPlayers)
    {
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

            yield return player;
        }
    }

    private static IReadOnlyList<Player> SelectValidRows(SavedRowClaim[] claims)
    {
        var heroClaims = claims.Where(claim => claim.Hero != null).Select(claim => (claim.Player, Claimed: claim.Hero));
        var partyClaims = claims.Where(claim => claim.KeepsParty).Select(claim => (claim.Player, Claimed: claim.Party));

        // A pre-#2400 save can give one hero or party to two controllers, so restore neither; remove once those saves
        // are unsupported. Checked over every row first, so the row order can't decide which controller keeps it.
        var shared = new HashSet<Player>();
        foreach (var player in SharedClaims(heroClaims).Concat(SharedClaims(partyClaims)))
        {
            if (shared.Add(player))
                Logger.Error(
                    "Skipped saved registration for hero {HeroId}: another saved controller names the same hero or party. " +
                    CopySessionFileHint,
                    player.HeroId);
        }

        return SelectOneRowPerController(claims.Where(claim => !shared.Contains(claim.Player))).ToArray();
    }

    private List<Player> RestoreSelected(IReadOnlyList<Player> rows)
    {
        var restored = new List<Player>(rows.Count);
        foreach (var player in rows)
        {
            // The restorer calls vanilla party code, and one bad row must not cost every other player
            // their registration.
            Player registration;
            bool restoredGraph;
            try
            {
                restoredGraph = playerPartyRestorer.TryRestore(player, out registration);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Skipped saved registration for hero {HeroId}: restoring its party threw", player.HeroId);
                continue;
            }

            if (!restoredGraph)
            {
                Logger.Error(
                    "Skipped saved registration for controller {ControllerId} (hero {HeroId}): " +
                    "the player graph could not be restored",
                    player.ControllerId,
                    player.HeroId);
                continue;
            }

            restored.Add(registration);
        }

        return restored;
    }

    private IReadOnlyList<Player> KeepOwnedParties(IReadOnlyList<Player> restored, Hero[] savedHeroes)
    {
        var kept = new List<Player>(restored.Count);

        foreach (var registration in restored)
        {
            var ownsParty =
                objectManager.TryGetObject(registration.HeroId, out Hero hero) &&
                objectManager.TryGetObject(registration.MobilePartyId, out MobileParty party) &&
                playerPartyRestorer.KeepsParty(hero, party, savedHeroes);

            if (!ownsParty)
            {
                Logger.Error(
                    "Skipped saved registration for hero {HeroId}: its saved party {PartyId} belongs to another hero. " +
                    CopySessionFileHint,
                    registration.HeroId,
                    registration.MobilePartyId);
                continue;
            }

            kept.Add(registration);
        }

        return kept;
    }

    private (SavedRowClaim[] Claims, Hero[] SavedHeroes) ResolveClaims(IEnumerable<Player> rows)
    {
        var resolved = new List<(Player Player, Hero Hero, MobileParty Party)>();
        foreach (var player in rows)
        {
            objectManager.TryGetObject(player.HeroId, out Hero hero);
            objectManager.TryGetObject(player.MobilePartyId, out MobileParty party);
            resolved.Add((player, hero, party));
        }

        var savedHeroes = resolved.Where(row => row.Hero != null).Select(row => row.Hero).ToArray();

        var claims = resolved
            .Select(row => new SavedRowClaim(
                row.Player,
                row.Hero,
                row.Party,
                row.Hero != null && row.Party != null && playerPartyRestorer.KeepsParty(row.Hero, row.Party, savedHeroes)))
            .ToArray();

        return (claims, savedHeroes);
    }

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

    // One saved row with its hero and party resolved once (null when missing), and whether the campaign still gives
    // the row that party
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
