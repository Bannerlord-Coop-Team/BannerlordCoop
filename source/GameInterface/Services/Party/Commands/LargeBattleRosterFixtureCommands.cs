#if DEBUG
using Coop.Api.Commands;
using Autofac;
using Common;
using Common.Messaging;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Utils.Commands;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Party.Commands;

internal static class LargeBattleRosterFixtureCommands
{
    private static CoopCommandResult Succeeded(string output) =>
        new CoopCommandResult(true, output);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

    private const string FixtureTroopId = "imperial_recruit";
    private static LargeBattleRosterFixture fixture;

    private sealed class LargeBattleRosterFixture
    {
        public Campaign Campaign;
        public PartySnapshot FirstParty;
        public PartySnapshot SecondParty;
        public int? FirstExactHealthyCount;
        public int? SecondExactHealthyCount;
    }

    private sealed class PartySnapshot
    {
        public string PartyId;
        public MobileParty Party;
        public TroopRosterElement[] MemberRoster;
        public string Fingerprint;
        public Hero LeaderHero;
        public Dictionary<Hero, int> HeroHitPoints;
        public bool HasBehavior;
        public PartyBehaviorUpdateData Behavior;
    }

    public sealed class LargeBattleRosterBeginCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mobile_party";

        public string Name => "large_battle_roster_begin";

        public string Description => "Runs the large battle roster begin debug operation.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("first_party_or_controller_id", "First mobile party name or id, or a player controller id; quote names with spaces.", true),
            new ExpectedArgs("second_party_or_controller_id", "Second mobile party name or id, or a player controller id; quote names with spaces.", true),
            new ExpectedArgs("troops_per_party", "The troops per party.", true),
            new ExpectedArgs("first_troop_id", $"The troop added to the first party; defaults to {FixtureTroopId}.", false),
            new ExpectedArgs("second_troop_id", $"The troop added to the second party; defaults to {FixtureTroopId}.", false),
        };

        private readonly ICommandObjectResolver resolver;

        public LargeBattleRosterBeginCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!ModInformation.IsServer)
                return Failed("Run this command on the server.");
            if (!int.TryParse(args[2], out int addedPerParty)
                || addedPerParty < 1
                || addedPerParty > 500)
            {
                return Failed("Invalid command argument value.");
            }
            if (fixture != null)
                return Failed("A large-battle roster fixture is already pending restoration.");
            if (!TryGetObjectManager(out IObjectManager objectManager))
                return Failed("Unable to resolve ObjectManager.");
            if (!TryResolveParty(
                    resolver,
                    objectManager,
                    args[0],
                    out MobileParty firstParty,
                    out string firstError))
            {
                return Failed(firstError);
            }
            if (!TryResolveParty(
                    resolver,
                    objectManager,
                    args[1],
                    out MobileParty secondParty,
                    out string secondError))
            {
                return Failed(secondError);
            }
            if (firstParty == secondParty)
                return Failed("The fixture requires two distinct parties.");
            string firstTroopId = args.Count > 3 ? args[3] : FixtureTroopId;
            string secondTroopId = args.Count > 4 ? args[4] : FixtureTroopId;
            if (!objectManager.TryGetObject(firstTroopId, out CharacterObject firstTroop))
                return Failed($"Unable to resolve fixture troop {firstTroopId}.");
            if (!objectManager.TryGetObject(secondTroopId, out CharacterObject secondTroop))
                return Failed($"Unable to resolve fixture troop {secondTroopId}.");

            var activeFixture = new LargeBattleRosterFixture
            {
                Campaign = Campaign.Current,
                FirstParty = Capture(firstParty),
                SecondParty = Capture(secondParty),
            };
            fixture = activeFixture;

            firstParty.MemberRoster.AddToCounts(
                firstTroop,
                addedPerParty);
            secondParty.MemberRoster.AddToCounts(
                secondTroop,
                addedPerParty);

            return Succeeded($"LARGE_BATTLE_ROSTER_FIXTURE_STARTED troop={firstTroopId},{secondTroopId} addedPerParty={addedPerParty}\n" +
                FormatState("active", firstParty, secondParty, null, null));
        }
    }

    public sealed class ExactBattleRosterBeginCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mobile_party";

        public string Name => "exact_battle_roster_begin";

        public string Description => "Runs the exact battle roster begin debug operation.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("first_party_or_controller_id", "First mobile party name or id, or a player controller id; quote names with spaces.", true),
            new ExpectedArgs("second_party_or_controller_id", "Second mobile party name or id, or a player controller id; quote names with spaces.", true),
            new ExpectedArgs("healthy_per_party", "The healthy per party.", true),
        };

        private readonly ICommandObjectResolver resolver;

        public ExactBattleRosterBeginCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!ModInformation.IsServer)
                return Failed("Run this command on the server.");
            if (!int.TryParse(args[2], out int healthyPerParty)
                || (healthyPerParty != 5 && healthyPerParty != 900))
            {
                return Failed("Invalid command argument value.");
            }

            return BeginExact(resolver, args[0], args[1], healthyPerParty, healthyPerParty);
        }
    }

    public sealed class BattleSizeRosterBeginCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mobile_party";

        public string Name => "battle_size_roster_begin";

        public string Description => "Runs the battle size roster begin debug operation.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("first_party_or_controller_id", "First mobile party name or id, or a player controller id; quote names with spaces.", true),
            new ExpectedArgs("second_party_or_controller_id", "Second mobile party name or id, or a player controller id; quote names with spaces.", true),
            new ExpectedArgs("first_healthy", "The first healthy.", true),
            new ExpectedArgs("second_healthy", "The second healthy.", true),
        };

        private readonly ICommandObjectResolver resolver;

        public BattleSizeRosterBeginCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!ModInformation.IsServer)
                return Failed("Run this command on the server.");
            if (!int.TryParse(args[2], out int firstHealthyCount)
                || !int.TryParse(args[3], out int secondHealthyCount)
                || firstHealthyCount < 1
                || firstHealthyCount > 1000
                || secondHealthyCount < 1
                || secondHealthyCount > 1000)
            {
                return Failed("Invalid command argument value.");
            }

            return BeginExact(resolver, args[0], args[1], firstHealthyCount, secondHealthyCount);
        }
    }

    private static CoopCommandResult BeginExact(
        ICommandObjectResolver resolver,
        string firstPartyId,
        string secondPartyId,
        int firstHealthyCount,
        int secondHealthyCount)
    {
        if (fixture != null)
            return Failed("A large-battle roster fixture is already pending restoration.");
        if (!TryGetObjectManager(out IObjectManager objectManager) ||
            !ContainerProvider.TryResolve<IMobilePartyBehaviorSnapshot>(out var behaviorSnapshot))
        {
            return Failed("Unable to resolve the exact battle fixture services.");
        }
        if (!TryResolveParty(
                resolver,
                objectManager,
                firstPartyId,
                out MobileParty firstParty,
                out string firstError))
        {
            return Failed(firstError);
        }
        if (!TryResolveParty(
                resolver,
                objectManager,
                secondPartyId,
                out MobileParty secondParty,
                out string secondError))
        {
            return Failed(secondError);
        }
        if (firstParty == secondParty)
            return Failed("The fixture requires two distinct parties.");
        if (!CanStageExactBattleParty(firstParty) || !CanStageExactBattleParty(secondParty))
            return Failed("Both parties must be active on the campaign map, outside settlements and map events.");
        if (!objectManager.TryGetObjectWithLogging(
                FixtureTroopId,
                out CharacterObject fixtureTroop))
        {
            return Failed($"Unable to resolve fixture troop {FixtureTroopId}.");
        }
        if (!behaviorSnapshot.TryCreate(firstParty, out var firstBehavior) ||
            !behaviorSnapshot.TryCreate(secondParty, out var secondBehavior))
        {
            return Failed("Unable to capture both parties' original movement state.");
        }

        PartySnapshot firstSnapshot = Capture(firstParty, firstBehavior);
        PartySnapshot secondSnapshot = Capture(secondParty, secondBehavior);
        if (!TryGetFixtureTroopCount(
                firstSnapshot,
                firstHealthyCount,
                out int firstTroops,
                out firstError))
        {
            return Failed(firstError);
        }
        if (!TryGetFixtureTroopCount(
                secondSnapshot,
                secondHealthyCount,
                out int secondTroops,
                out secondError))
        {
            return Failed(secondError);
        }

        var activeFixture = new LargeBattleRosterFixture
        {
            Campaign = Campaign.Current,
            FirstParty = firstSnapshot,
            SecondParty = secondSnapshot,
            FirstExactHealthyCount = firstHealthyCount,
            SecondExactHealthyCount = secondHealthyCount,
        };
        fixture = activeFixture;
        try
        {
            SetExactRoster(firstSnapshot, fixtureTroop, firstTroops);
            SetExactRoster(secondSnapshot, fixtureTroop, secondTroops);
        }
        catch (Exception ex)
        {
            Restore(firstSnapshot);
            Restore(secondSnapshot);
            bool firstBehaviorRestored = RestoreBehavior(firstSnapshot);
            bool secondBehaviorRestored = RestoreBehavior(secondSnapshot);
            bool restored =
                IsPartyStateRestored(firstSnapshot) &&
                IsPartyStateRestored(secondSnapshot) &&
                firstBehaviorRestored &&
                secondBehaviorRestored;
            if (restored) fixture = null;

            return Failed($"Unable to stage the exact battle roster fixture: {ex.GetType().Name}: {ex.Message}\n" +
                $"restored={restored}");
        }

        string started = firstHealthyCount == secondHealthyCount
            ? $"EXACT_BATTLE_ROSTER_FIXTURE_STARTED troop={FixtureTroopId} healthyPerParty={firstHealthyCount}"
            : $"EXACT_BATTLE_ROSTER_FIXTURE_STARTED troop={FixtureTroopId} " +
              $"firstHealthy={firstHealthyCount} secondHealthy={secondHealthyCount}";
        return Succeeded(started + "\n" +
               FormatState("active", firstParty, secondParty, firstHealthyCount, secondHealthyCount));
    }

    public sealed class LargeBattleRosterStatusCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mobile_party";

        public string Name => "large_battle_roster_status";

        public string Description => "Reports large battle roster status.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("first_party_or_controller_id", "First mobile party name or id, or a player controller id; quote names with spaces.", true),
            new ExpectedArgs("second_party_or_controller_id", "Second mobile party name or id, or a player controller id; quote names with spaces.", true),
        };

        private readonly ICommandObjectResolver resolver;

        public LargeBattleRosterStatusCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            return Status(resolver, args);
        }
    }

    private static CoopCommandResult Status(ICommandObjectResolver resolver, IReadOnlyList<string> args)
    {
        if (!ModInformation.IsServer)
            return Failed("Run this command on the server.");
        if (!TryGetObjectManager(out IObjectManager objectManager))
            return Failed("Unable to resolve ObjectManager.");
        if (!TryResolveParty(
                resolver,
                objectManager,
                args[0],
                out MobileParty firstParty,
                out string firstError))
        {
            return Failed(firstError);
        }
        if (!TryResolveParty(
                resolver,
                objectManager,
                args[1],
                out MobileParty secondParty,
                out string secondError))
        {
            return Failed(secondError);
        }

        return Succeeded(FormatState(
            fixture == null ? "none" : "active",
            firstParty,
            secondParty,
            fixture?.FirstExactHealthyCount,
            fixture?.SecondExactHealthyCount));
    }

    public sealed class ExactBattleRosterStatusCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mobile_party";

        public string Name => "exact_battle_roster_status";

        public string Description => "Reports exact battle roster status.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("first_party_or_controller_id", "First mobile party name or id, or a player controller id; quote names with spaces.", true),
            new ExpectedArgs("second_party_or_controller_id", "Second mobile party name or id, or a player controller id; quote names with spaces.", true),
        };

        private readonly ICommandObjectResolver resolver;

        public ExactBattleRosterStatusCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            return Status(resolver, args);
        }
    }

    public sealed class LargeBattleRosterRestoreCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mobile_party";

        public string Name => "large_battle_roster_restore";

        public string Description => "Restores or clears large battle roster restore.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            return Restore(args);
        }
    }

    private static CoopCommandResult Restore(IReadOnlyList<string> args)
    {
        if (!ModInformation.IsServer)
            return Failed("Run this command on the server.");
        if (fixture == null)
            return Failed("No large-battle roster fixture is pending restoration.");

        LargeBattleRosterFixture activeFixture = fixture;
        if (activeFixture.Campaign != Campaign.Current)
        {
            fixture = null;
            return Succeeded("The fixture belongs to a previous campaign and was discarded.");
        }
        if (!TryGetObjectManager(out IObjectManager objectManager))
            return Failed("Unable to resolve ObjectManager.");
        if (!TryResolveSnapshotParty(
                objectManager,
                activeFixture.FirstParty,
                out string firstError))
        {
            fixture = null;
            return Failed(firstError);
        }
        if (!TryResolveSnapshotParty(
                objectManager,
                activeFixture.SecondParty,
                out string secondError))
        {
            fixture = null;
            return Failed(secondError);
        }

        bool firstRestoredDeadHero = Restore(activeFixture.FirstParty);
        bool secondRestoredDeadHero = Restore(activeFixture.SecondParty);
        bool restoredDeadHero =
            firstRestoredDeadHero || secondRestoredDeadHero;
        bool firstBehaviorRestored = RestoreBehavior(activeFixture.FirstParty);
        bool secondBehaviorRestored = RestoreBehavior(activeFixture.SecondParty);
        bool behaviorRestored = firstBehaviorRestored && secondBehaviorRestored;
        string warning = restoredDeadHero
            ? "WARNING: the restored roster contains a dead hero and may be invalid.\n"
            : string.Empty;

        if (!IsPartyStateRestored(activeFixture.FirstParty)
            || !IsPartyStateRestored(activeFixture.SecondParty)
            || !behaviorRestored)
        {
            return Failed("Large-battle fixture restoration did not restore the original rosters, heroes, leaders, and movement behavior.\n" +
                   warning +
                   FormatState(
                       "restore-failed",
                       activeFixture.FirstParty.Party,
                       activeFixture.SecondParty.Party,
                       activeFixture.FirstExactHealthyCount,
                       activeFixture.SecondExactHealthyCount));
        }

        fixture = null;
        return Succeeded("LARGE_BATTLE_ROSTER_FIXTURE_RESTORED\n" +
            warning +
            FormatState(
                "none",
                activeFixture.FirstParty.Party,
                activeFixture.SecondParty.Party,
                null,
                null));
    }

    public sealed class ExactBattleRosterRestoreCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mobile_party";

        public string Name => "exact_battle_roster_restore";

        public string Description => "Restores or clears exact battle roster restore.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            return Restore(args);
        }
    }

    private static bool TryGetObjectManager(
        out IObjectManager objectManager)
    {
        objectManager = null;
        if (!ContainerProvider.TryGetContainer(
                out ILifetimeScope container))
            return false;

        return container.TryResolve(out objectManager);
    }

    // Resolves a party by name or id, then falls back to a player controller id mapped to that player's party.
    private static bool TryResolveParty(
        ICommandObjectResolver resolver,
        IObjectManager objectManager,
        string id,
        out MobileParty party,
        out string error)
    {
        if (resolver.TryResolveMobileParty(id, out party, out error))
            return true;

        if (ContainerProvider.TryResolve<IPlayerManager>(out var playerManager)
            && playerManager.TryGetPlayer(id, out var player)
            && objectManager.TryGetObject(player.MobilePartyId, out party))
        {
            error = null;
            return true;
        }

        if (error != null && !resolver.IsAmbiguous(error))
            error += $" No player controller with id '{id}' was found either.";

        return false;
    }

    private static bool TryResolveSnapshotParty(
        IObjectManager objectManager,
        PartySnapshot snapshot,
        out string error)
    {
        if (objectManager.TryGetObjectWithLogging(
                snapshot.PartyId,
                out MobileParty party))
        {
            snapshot.Party = party;
            error = null;
            return true;
        }

        error =
            $"The captured party {snapshot.PartyId} is no longer available; the fixture was discarded.";
        return false;
    }

    private static PartySnapshot Capture(MobileParty party)
    {
        TroopRosterElement[] memberRoster = CopyRoster(party.MemberRoster);
        var heroHitPoints = new Dictionary<Hero, int>();
        foreach (TroopRosterElement element in memberRoster)
        {
            Hero hero = element.Character.HeroObject;
            if (hero != null && !heroHitPoints.ContainsKey(hero))
                heroHitPoints.Add(hero, hero.HitPoints);
        }

        Hero leaderHero = party.LeaderHero;
        if (leaderHero != null && !heroHitPoints.ContainsKey(leaderHero))
            heroHitPoints.Add(leaderHero, leaderHero.HitPoints);

        return new PartySnapshot
        {
            PartyId = party.StringId,
            Party = party,
            MemberRoster = memberRoster,
            Fingerprint = Fingerprint(party.MemberRoster),
            LeaderHero = leaderHero,
            HeroHitPoints = heroHitPoints,
        };
    }

    private static PartySnapshot Capture(
        MobileParty party,
        PartyBehaviorUpdateData behavior)
    {
        PartySnapshot snapshot = Capture(party);
        snapshot.HasBehavior = true;
        snapshot.Behavior = behavior;
        return snapshot;
    }

    private static bool CanStageExactBattleParty(MobileParty party) =>
        party != null &&
        party.IsActive &&
        party.MapEvent == null &&
        party.CurrentSettlement == null;

    private static bool TryGetFixtureTroopCount(
        PartySnapshot snapshot,
        int healthyTarget,
        out int fixtureTroops,
        out string error)
    {
        int healthyHeroes = 0;
        bool hasHealthyLeader = false;
        foreach (TroopRosterElement element in snapshot.MemberRoster)
        {
            if (!element.Character.IsHero) continue;

            int healthy = Math.Max(0, element.Number - element.WoundedNumber);
            healthyHeroes += healthy;
            if (element.Character.HeroObject == snapshot.Party.LeaderHero && healthy > 0)
                hasHealthyLeader = true;
        }

        if (!hasHealthyLeader)
        {
            fixtureTroops = 0;
            error = $"Party {snapshot.PartyId} must have a healthy leader before staging the battle.";
            return false;
        }
        if (healthyHeroes > healthyTarget)
        {
            fixtureTroops = 0;
            error = $"Party {snapshot.PartyId} has {healthyHeroes} healthy heroes, more than target {healthyTarget}.";
            return false;
        }

        fixtureTroops = healthyTarget - healthyHeroes;
        error = null;
        return true;
    }

    private static void SetExactRoster(
        PartySnapshot snapshot,
        CharacterObject fixtureTroop,
        int fixtureTroops)
    {
        TroopRoster roster = snapshot.Party.MemberRoster;
        ClearRoster(roster);
        foreach (TroopRosterElement element in snapshot.MemberRoster)
        {
            if (!element.Character.IsHero) continue;

            roster.AddToCounts(
                element.Character,
                element.Number,
                false,
                element.WoundedNumber,
                element.Xp,
                true);
        }
        if (fixtureTroops > 0)
            roster.AddToCounts(fixtureTroop, fixtureTroops);
    }

    private static TroopRosterElement[] CopyRoster(TroopRoster roster)
    {
        var copy = new TroopRosterElement[roster.Count];
        for (int index = 0; index < roster.Count; index++)
            copy[index] = roster.GetElementCopyAtIndex(index);

        return copy;
    }

    private static bool Restore(PartySnapshot snapshot)
    {
        bool restoredDeadHero = false;
        TroopRoster roster = snapshot.Party.MemberRoster;
        ClearRoster(roster);

        foreach (TroopRosterElement element in snapshot.MemberRoster)
        {
            if (element.Character.IsHero
                && element.Character.HeroObject?.IsDead == true)
            {
                restoredDeadHero = true;
            }
            roster.AddToCounts(
                element.Character,
                element.Number,
                false,
                element.WoundedNumber,
                element.Xp,
                true);
        }

        foreach (KeyValuePair<Hero, int> hero in snapshot.HeroHitPoints)
        {
            if (!hero.Key.IsDead)
                hero.Key.HitPoints = hero.Value;
        }
        if (snapshot.Party.LeaderHero != snapshot.LeaderHero)
            snapshot.Party.ChangePartyLeader(snapshot.LeaderHero);

        return restoredDeadHero;
    }

    private static bool IsPartyStateRestored(PartySnapshot snapshot) =>
        Fingerprint(snapshot.Party.MemberRoster) == snapshot.Fingerprint &&
        snapshot.Party.LeaderHero == snapshot.LeaderHero &&
        snapshot.HeroHitPoints.All(hero => hero.Key.HitPoints == hero.Value);

    private static void ClearRoster(TroopRoster roster)
    {
        for (int index = roster.Count - 1; index >= 0; index--)
        {
            TroopRosterElement element = roster.GetElementCopyAtIndex(index);
            roster.AddToCountsAtIndex(
                index,
                -element.Number,
                -element.WoundedNumber,
                0,
                false);
        }
        roster.RemoveZeroCounts();
    }

    private static bool RestoreBehavior(PartySnapshot snapshot)
    {
        if (!snapshot.HasBehavior) return true;
        if (!ContainerProvider.TryResolve<IMobilePartyBehaviorSnapshot>(out var behaviorSnapshot))
            return false;

        snapshot.Party.Position = snapshot.Behavior.PartyPosition;
        if (!behaviorSnapshot.TryApply(snapshot.Party, snapshot.Behavior, out _))
            return false;

        MessageBroker.Instance.Publish(
            typeof(LargeBattleRosterFixtureCommands),
            new PartyBehaviorChangeAttempted(
                snapshot.Party,
                forcePosition: true,
                isCurrentlyAtSea: snapshot.Behavior.IsCurrentlyAtSea));
        return true;
    }

    private static string FormatState(
        string state,
        MobileParty firstParty,
        MobileParty secondParty,
        int? firstExactHealthyCount,
        int? secondExactHealthyCount)
    {
        var output = new StringBuilder();
        string exactHealthy = firstExactHealthyCount == secondExactHealthyCount
            ? firstExactHealthyCount?.ToString() ?? "none"
            : "mixed";
        output.AppendLine(
            $"LARGE_BATTLE_ROSTER_FIXTURE state={state}|" +
            $"exactHealthy={exactHealthy}|" +
            $"firstHealthyTarget={firstExactHealthyCount?.ToString() ?? "none"}|" +
            $"secondHealthyTarget={secondExactHealthyCount?.ToString() ?? "none"}");
        AppendPartyState(output, firstParty);
        AppendPartyState(output, secondParty);
        return output.ToString().TrimEnd();
    }

    private static void AppendPartyState(
        StringBuilder output,
        MobileParty party)
    {
        TroopRoster roster = party.MemberRoster;
        int total = 0;
        int wounded = 0;
        for (int index = 0; index < roster.Count; index++)
        {
            TroopRosterElement element =
                roster.GetElementCopyAtIndex(index);
            total += element.Number;
            wounded += element.WoundedNumber;
        }

        Hero leader = party.LeaderHero;

        output.AppendLine(
            $"party={party.StringId}|total={total}|wounded={wounded}|healthy={total - wounded}|" +
            $"leader={leader?.StringId ?? "none"}|leaderHitPoints={leader?.HitPoints.ToString() ?? "none"}|" +
            $"position={party.Position.X:R},{party.Position.Y:R},{party.Position.IsOnLand}|" +
            $"moveMode={party.PartyMoveMode}|" +
            $"fingerprint={Fingerprint(roster)}");
    }

    private static string Fingerprint(TroopRoster roster)
    {
        var content = new StringBuilder();
        var elements = new List<TroopRosterElement>();
        for (int index = 0; index < roster.Count; index++)
            elements.Add(roster.GetElementCopyAtIndex(index));

        foreach (TroopRosterElement element in elements
                     .OrderBy(
                         value => value.Character.StringId,
                         StringComparer.Ordinal))
        {
            content.Append(element.Character.StringId);
            content.Append('|');
            content.Append(element.Number);
            content.Append('|');
            content.Append(element.WoundedNumber);
            content.Append('|');
            content.Append(element.Xp);
            content.AppendLine();
        }

        using (SHA256 sha256 = SHA256.Create())
        {
            byte[] hash = sha256.ComputeHash(
                Encoding.UTF8.GetBytes(content.ToString()));
            var result = new StringBuilder(hash.Length * 2);
            foreach (byte value in hash)
                result.Append(value.ToString("x2"));
            return result.ToString();
        }
    }
}
#endif
