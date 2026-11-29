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
    /// <summary>Selects one valid row per controller, dropping rows with blank controller ids or hero/party claims shared across controllers.</summary>
    IReadOnlyList<Player> Select(IEnumerable<Player> savedPlayers);

    /// <summary>Keeps only restored registrations whose party still belongs to their hero instead of another saved player's hero.</summary>
    IReadOnlyList<Player> KeepOwnedParties(IEnumerable<Player> savedPlayers, IReadOnlyList<Player> restored);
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
        // A row can name a hero or party by its full or its short id, so claims compare the objects they resolve to.
        var resolved = ResolveSavedHeroes(ValidRows(savedPlayers, player =>
            Logger.Error(
                "Skipped saved registration for hero {HeroId}: its controller id is blank. " +
                CopySessionFileHint,
                player.HeroId))).ToArray();
        return SelectValidRows(ResolveClaims(resolved));
    }

    public IReadOnlyList<Player> KeepOwnedParties(IEnumerable<Player> savedPlayers, IReadOnlyList<Player> restored)
    {
        var savedHeroes = ExistingHeroes(ResolveSavedHeroes(ValidRows(savedPlayers)));
        var kept = new List<Player>(restored.Count);

        foreach (var registration in restored)
        {
            if (!objectManager.TryGetObject(registration.HeroId, out Hero hero) ||
                !objectManager.TryGetObject(registration.MobilePartyId, out MobileParty party))
            {
                Logger.Error(
                    "Skipped saved registration for hero {HeroId}: could not resolve its hero or party {PartyId}. " +
                    CopySessionFileHint,
                    registration.HeroId,
                    registration.MobilePartyId);
                continue;
            }

            if (!playerPartyRestorer.KeepsParty(hero, party, savedHeroes))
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

    private static IEnumerable<Player> ValidRows(IEnumerable<Player> rows, Action<Player> onBlankControllerId = null)
    {
        foreach (var player in rows)
        {
            if (player == null) continue;
            if (string.IsNullOrWhiteSpace(player.ControllerId))
            {
                onBlankControllerId?.Invoke(player);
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

    private IEnumerable<(Player Player, Hero Hero)> ResolveSavedHeroes(IEnumerable<Player> validRows)
    {
        foreach (var player in validRows)
        {
            var found = objectManager.TryGetObject(player.HeroId, out Hero hero);
            yield return (player, found ? hero : null);
        }
    }

    private static Hero[] ExistingHeroes(IEnumerable<(Player Player, Hero Hero)> rows) =>
        rows.Where(row => row.Hero != null).Select(row => row.Hero).ToArray();

    private SavedRowClaim[] ResolveClaims((Player Player, Hero Hero)[] resolved)
    {
        var savedHeroes = ExistingHeroes(resolved);
        var claims = new List<SavedRowClaim>(resolved.Length);
        foreach (var (player, hero) in resolved)
        {
            if (!objectManager.TryGetObject(player.MobilePartyId, out MobileParty party))
                party = null;

            claims.Add(new SavedRowClaim(
                player,
                hero,
                party,
                hero != null && party != null && playerPartyRestorer.KeepsParty(hero, party, savedHeroes)));
        }

        return claims.ToArray();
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
