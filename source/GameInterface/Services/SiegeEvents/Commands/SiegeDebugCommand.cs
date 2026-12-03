using Common.Commands;
using Autofac;
using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.Armies.Patches;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.MobileParties.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Party.Commands;
using GameInterface.Services.Players;
using GameInterface.Services.SiegeEngines;
using GameInterface.Services.SiegeEvents;
using GameInterface.Services.SiegeEvents.Interfaces;
using GameInterface.Services.SiegeEvents.Messages;
using GameInterface.Utils.Commands;
using HarmonyLib;
using Newtonsoft.Json;
using SandBox.View.Map;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using static TaleWorlds.CampaignSystem.Army;
using static TaleWorlds.CampaignSystem.Siege.SiegeEvent;
namespace GameInterface.Services.SiegeEvents.Commands;

public class SiegeDebugCommand
{
    private static CoopCommandResult Succeeded(string output) =>
        new CoopCommandResult(true, output);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

    private static readonly ILogger Logger = LogManager.GetLogger<SiegeDebugCommand>();
    private static PrisonerPromptFixture prisonerPromptFixture;

    private sealed class PrisonerPromptFixture
    {
        public string ControllerId;
        public Settlement Settlement;
        public Hero OriginalOwner;
        public MobileParty PlayerParty;
        public MobileParty ArmyLeader;
        public PartyBehaviorUpdateData PlayerBehavior;
        public PartyBehaviorUpdateData LeaderBehavior;
        public IFaction AttackerFaction;
        public IFaction DefenderFaction;
        public bool WasAtWar;
        public Army Army;
        public PrisonerPromptPartySnapshot[] PartySnapshots;
        public PrisonerPromptHeroSnapshot[] HeroSnapshots;
        public PrisonerPromptClanSnapshot[] ClanSnapshots;
        public Hero Governor;
        public Clan LastCapturedBy;
        public bool HadGarrison;
        public float Prosperity;
        public float Loyalty;
        public float Security;
        public float FoodStocks;
    }

    private sealed class PrisonerPromptPartySnapshot
    {
        public PartyBase Party;
        public TroopRosterElement[] MemberRoster;
        public TroopRosterElement[] PrisonRoster;
        public ItemRosterElement[] Items;
        public Hero LeaderHero;
        public bool WasActive;
        public float RecentEventsMorale;
        public int PartyTradeGold;
        public CampaignVec2 Position;
        public bool IsSettlementGarrison;
        public bool IsSettlementMilitia;
        public string StringId;
    }

    private sealed class PrisonerPromptHeroSnapshot
    {
        public Hero Hero;
        public Hero.CharacterStates State;
        public MobileParty Party;
        public PartyBase PrisonerParty;
        public int HitPoints;
        public int Gold;
        public KillCharacterAction.KillCharacterActionDetail DeathMark;
        public Hero DeathMarkKillerHero;
        public Dictionary<SkillObject, int> SkillLevels;
        public Dictionary<SkillObject, float> SkillXps;
        public int TotalXp;
        public int UnspentFocusPoints;
        public int UnspentAttributePoints;
    }

    private sealed class PrisonerPromptClanSnapshot
    {
        public Clan Clan;
        public float Influence;
        public float Renown;
        public int Tier;
    }

    public sealed class StartPrisonerPromptFixtureCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public StartPrisonerPromptFixtureCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "prisoner_prompt_fixture_start";

        public string Description => "Runs prompt fixture start for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "The controller id."),
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!ModInformation.IsServer) return Failed("This command can only be used by the server");
            if (prisonerPromptFixture != null) return Failed("A prisoner-prompt siege fixture is already active.");

            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager) ||
                !ContainerProvider.TryResolve<IPlayerManager>(out var playerManager) ||
                !ContainerProvider.TryResolve<ISiegeEventInterface>(out var siegeEventInterface) ||
                !ContainerProvider.TryResolve<IMobilePartyBehaviorSnapshot>(out var behaviorSnapshot))
                return Failed("Unable to resolve prisoner-prompt fixture services.");

            if (!playerManager.TryGetPlayer(args[0], out var player) || !playerManager.IsConnected(player) ||
                !objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var playerParty))
                return Failed($"No connected player has controller id {args[0]}.");
            if (!resolver.TryResolveSettlement(args[1], out var settlement, out var settlementError))
                return Failed(settlementError);
            if (!settlement.IsFortification || settlement.OwnerClan?.Leader == null)
                return Failed($"{settlement.Name} must be an owned fortification.");
            if (playerParty.MapFaction is not Kingdom attackerKingdom ||
                settlement.MapFaction == null || settlement.MapFaction == attackerKingdom)
                return Failed("The player party must belong to a kingdom hostile to the target owner.");
            if (playerParty.MapEvent != null || playerParty.BesiegerCamp != null ||
                playerParty.CurrentSettlement != null || playerParty.Army != null || settlement.SiegeEvent != null)
                return Failed("The player party and target must be outside an army, settlement, siege, and map event.");

            var armyLeader = MobileParty.AllLordParties
                .Where(party => party.IsActive && !party.IsPlayerParty() && party.MapFaction == attackerKingdom &&
                    party.LeaderHero != null && party.MapEvent == null && party.CurrentSettlement == null &&
                    party.BesiegerCamp == null && party.Army == null && party.MemberRoster.TotalHealthyCount > 0)
                .OrderByDescending(party => party.Party.CalculateCurrentStrength())
                .FirstOrDefault();
            if (armyLeader == null)
                return Failed($"No available {attackerKingdom.Name} lord party can lead the fixture army.");
            if (!behaviorSnapshot.TryCreate(playerParty, out var playerBehavior) ||
                !behaviorSnapshot.TryCreate(armyLeader, out var leaderBehavior))
                return Failed("Unable to capture the original party behavior.");

            PrisonerPromptPartySnapshot[] partySnapshots;
            PrisonerPromptHeroSnapshot[] heroSnapshots;
            PrisonerPromptClanSnapshot[] clanSnapshots;
            try
            {
                partySnapshots = CapturePrisonerPromptParties(playerParty, armyLeader, settlement);
                heroSnapshots = CapturePrisonerPromptHeroes(partySnapshots, settlement);
                clanSnapshots = CapturePrisonerPromptClans(heroSnapshots);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to capture prisoner-prompt siege fixture");
                return Failed("Unable to capture the original combat state: " + ex.Message);
            }

            var fixture = new PrisonerPromptFixture
            {
                ControllerId = args[0],
                Settlement = settlement,
                OriginalOwner = settlement.OwnerClan.Leader,
                PlayerParty = playerParty,
                ArmyLeader = armyLeader,
                PlayerBehavior = playerBehavior,
                LeaderBehavior = leaderBehavior,
                AttackerFaction = attackerKingdom,
                DefenderFaction = settlement.MapFaction,
                WasAtWar = attackerKingdom.IsAtWarWith(settlement.MapFaction),
                PartySnapshots = partySnapshots,
                HeroSnapshots = heroSnapshots,
                ClanSnapshots = clanSnapshots,
                Governor = settlement.Town.Governor,
                LastCapturedBy = settlement.Town.LastCapturedBy,
                HadGarrison = settlement.Town.GarrisonParty != null,
                Prosperity = settlement.Town.Prosperity,
                Loyalty = settlement.Town.Loyalty,
                Security = settlement.Town.Security,
                FoodStocks = settlement.Town.FoodStocks,
            };
            prisonerPromptFixture = fixture;

            try
            {
                if (!fixture.WasAtWar)
                    DeclareWarAction.ApplyByDefault(fixture.AttackerFaction, fixture.DefenderFaction);

                armyLeader.Position = settlement.GatePosition;
                playerParty.Position = settlement.GatePosition;
                attackerKingdom.CreateArmy(armyLeader.LeaderHero, settlement, ArmyTypes.Besieger);
                fixture.Army = armyLeader.Army;
                if (fixture.Army == null)
                    throw new InvalidOperationException("Vanilla did not create the fixture army.");

                playerParty.Army = fixture.Army;
                fixture.Army.AddPartyToMergedParties(playerParty);
                armyLeader.SetMoveBesiegeSettlement(settlement, MobileParty.NavigationType.Default);
                siegeEventInterface.StartSiegeEvent(armyLeader, settlement);
                if (playerParty.BesiegerCamp == null)
                    siegeEventInterface.JoinSiegeCamp(playerParty, settlement);

                if (settlement.SiegeEvent == null || playerParty.Army != fixture.Army ||
                    fixture.Army.LeaderParty == playerParty)
                    throw new InvalidOperationException("The army siege fixture did not reach its required state.");

                objectManager.TryGetId(fixture.Army, out string armyId);
                return Succeeded("Prisoner-prompt army siege fixture started." + Environment.NewLine +
                    "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
                    {
                        success = true,
                        controllerId = fixture.ControllerId,
                        settlementId = settlement.StringId,
                        armyId,
                        leaderPartyId = armyLeader.StringId,
                        playerPartyId = playerParty.StringId,
                        playerIsArmyMember = playerParty.Army == fixture.Army,
                        playerIsNonLeaderMember = fixture.Army.LeaderParty != playerParty,
                        siegeActive = settlement.SiegeEvent != null,
                        warDeclaredByFixture = !fixture.WasAtWar,
                    }));
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to start prisoner-prompt siege fixture");
                bool restored = TryRestorePrisonerPromptFixture(
                    fixture,
                    behaviorSnapshot,
                    siegeEventInterface,
                    out var restoreError);
                if (restored)
                    prisonerPromptFixture = null;

                return Failed("Failed to start prisoner-prompt siege fixture: " + ex.Message +
                    (restored ? string.Empty : ". Restore is still required: " + restoreError));
            }

        }
    }

    public sealed class PrisonerPromptFixtureStateCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public PrisonerPromptFixtureStateCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "prisoner_prompt_fixture_state";

        public string Description => "Runs prompt fixture state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "The controller id."),
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!ModInformation.IsServer) return Failed("This command can only be used by the server");
            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager) ||
                !ContainerProvider.TryResolve<IPlayerManager>(out var playerManager) ||
                !playerManager.TryGetPlayer(args[0], out var player) ||
                !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty))
                return Failed("Unable to resolve prisoner-prompt fixture state.");
            if (!resolver.TryResolveSettlement(args[1], out var settlement, out var settlementError))
                return Failed(settlementError);

            var army = playerParty.Army;
            string armyId = null;
            if (army != null)
                objectManager.TryGetId(army, out armyId);
            return Succeeded("LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
            {
                success = true,
                fixtureActive = prisonerPromptFixture != null,
                controllerId = args[0],
                settlementId = settlement.StringId,
                settlementOwnerId = settlement.OwnerClan?.StringId,
                playerPartyId = playerParty.StringId,
                playerMapEventActive = playerParty.MapEvent != null,
                playerBesieger = settlement.SiegeEvent != null &&
                    playerParty.BesiegerCamp == settlement.SiegeEvent.BesiegerCamp,
                armyId,
                playerIsArmyMember = army != null,
                playerIsNonLeaderMember = army != null && army.LeaderParty != playerParty,
                armyLeaderPartyId = army?.LeaderParty?.StringId,
                siegeActive = settlement.SiegeEvent != null,
                atWar = playerParty.MapFaction?.IsAtWarWith(settlement.MapFaction) == true,
                playerX = playerParty.Position.X,
                playerY = playerParty.Position.Y,
            }));

        }
    }

    public sealed class RestorePrisonerPromptFixtureCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.siege";

        public string Name => "prisoner_prompt_fixture_restore";

        public string Description => "Runs prompt fixture restore for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!ModInformation.IsServer) return Failed("This command can only be used by the server");
            var fixture = prisonerPromptFixture;
            if (fixture == null) return Failed("No prisoner-prompt siege fixture is active.");
            if (fixture.PlayerParty.MapEvent != null || fixture.ArmyLeader.MapEvent != null)
                return Failed("The fixture battle must finish before restoration.");
            if (!ContainerProvider.TryResolve<IMobilePartyBehaviorSnapshot>(out var behaviorSnapshot) ||
                !ContainerProvider.TryResolve<ISiegeEventInterface>(out var siegeEventInterface))
                return Failed("Unable to resolve prisoner-prompt fixture restore services.");

            if (!TryRestorePrisonerPromptFixture(fixture, behaviorSnapshot, siegeEventInterface, out var error))
                return Failed("Failed to restore prisoner-prompt siege fixture: " + error);

            prisonerPromptFixture = null;
            return Succeeded("Prisoner-prompt army siege fixture restored." + Environment.NewLine +
                "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
                {
                    success = true,
                    restored = true,
                    controllerId = fixture.ControllerId,
                    settlementId = fixture.Settlement.StringId,
                    armyRemoved = fixture.PlayerParty.Army == null && fixture.ArmyLeader.Army == null,
                    siegeRemoved = fixture.Settlement.SiegeEvent == null,
                    ownerRestored = fixture.Settlement.OwnerClan == fixture.OriginalOwner.Clan,
                    warRestored = fixture.WasAtWar ||
                        !fixture.AttackerFaction.IsAtWarWith(fixture.DefenderFaction),
                    combatStateRestored = IsPrisonerPromptCombatStateRestored(fixture),
                }));

        }
    }

    private static PrisonerPromptPartySnapshot[] CapturePrisonerPromptParties(
        MobileParty playerParty,
        MobileParty armyLeader,
        Settlement settlement)
    {
        return new[]
            {
                playerParty.Party,
                armyLeader.Party,
                settlement.Party,
                settlement.Town.GarrisonParty?.Party,
            }
            .Concat(settlement.Parties.Select(party => party.Party))
            .Where(party => party != null)
            .Distinct()
            .Select(party => new PrisonerPromptPartySnapshot
            {
                Party = party,
                MemberRoster = party.MemberRoster.GetTroopRoster().ToArray(),
                PrisonRoster = party.PrisonRoster.GetTroopRoster().ToArray(),
                Items = party.ItemRoster.ToArray(),
                LeaderHero = party.LeaderHero,
                WasActive = party.MobileParty?.IsActive == true,
                RecentEventsMorale = party.MobileParty?.RecentEventsMorale ?? 0f,
                PartyTradeGold = party.MobileParty?.PartyTradeGold ?? 0,
                Position = party.MobileParty?.Position ?? default,
                IsSettlementGarrison = settlement.Town.GarrisonParty != null &&
                    party.MobileParty == settlement.Town.GarrisonParty,
                IsSettlementMilitia = settlement.MilitiaPartyComponent?.MobileParty != null &&
                    party.MobileParty == settlement.MilitiaPartyComponent.MobileParty,
                StringId = party.MobileParty?.StringId,
            })
            .ToArray();
    }

    private static PrisonerPromptHeroSnapshot[] CapturePrisonerPromptHeroes(
        PrisonerPromptPartySnapshot[] partySnapshots,
        Settlement settlement)
    {
        return partySnapshots
            .SelectMany(snapshot => snapshot.MemberRoster
                .Concat(snapshot.PrisonRoster)
                .Select(element => element.Character.HeroObject)
                .Concat(new[] { snapshot.LeaderHero }))
            .Concat(new[] { settlement.Town.Governor })
            .Where(hero => hero != null)
            .Distinct()
            .Select(hero => new PrisonerPromptHeroSnapshot
            {
                Hero = hero,
                State = hero.HeroState,
                Party = hero.PartyBelongedTo,
                PrisonerParty = hero.PartyBelongedToAsPrisoner,
                HitPoints = hero.HitPoints,
                Gold = hero.Gold,
                DeathMark = hero.DeathMark,
                DeathMarkKillerHero = hero.DeathMarkKillerHero,
                SkillLevels = Skills.All.ToDictionary(skill => skill, hero.GetSkillValue),
                SkillXps = hero.HeroDeveloper == null
                    ? null
                    : Skills.All.ToDictionary(skill => skill, hero.HeroDeveloper.GetSkillXp),
                TotalXp = hero.HeroDeveloper?._totalXp ?? 0,
                UnspentFocusPoints = hero.HeroDeveloper?.UnspentFocusPoints ?? 0,
                UnspentAttributePoints = hero.HeroDeveloper?.UnspentAttributePoints ?? 0,
            })
            .ToArray();
    }

    private static PrisonerPromptClanSnapshot[] CapturePrisonerPromptClans(
        PrisonerPromptHeroSnapshot[] heroSnapshots)
    {
        return heroSnapshots
            .Select(snapshot => snapshot.Hero.Clan)
            .Where(clan => clan != null)
            .Distinct()
            .Select(clan => new PrisonerPromptClanSnapshot
            {
                Clan = clan,
                Influence = clan._influence,
                Renown = clan.Renown,
                Tier = clan._tier,
            })
            .ToArray();
    }

    private static bool TryRestorePrisonerPromptFixture(
        PrisonerPromptFixture fixture,
        IMobilePartyBehaviorSnapshot behaviorSnapshot,
        ISiegeEventInterface siegeEventInterface,
        out string error)
    {
        error = string.Empty;
        try
        {
            var camp = fixture.Settlement.SiegeEvent?.BesiegerCamp;
            if (camp != null)
            {
                foreach (var party in camp._besiegerParties.ToArray())
                    siegeEventInterface.BreakSiege(party);
            }

            if (fixture.Army != null && fixture.PlayerParty.Army == fixture.Army)
                ArmyPatches.RemoveMobilePartyInArmyImmediate(
                    fixture.PlayerParty,
                    fixture.Army,
                    null);
            if (fixture.Army != null && fixture.ArmyLeader.Army == fixture.Army)
                DisbandArmyAction.ApplyByObjectiveFinished(fixture.Army);

            if (fixture.Settlement.OwnerClan != fixture.OriginalOwner.Clan)
                ChangeOwnerOfSettlementAction.ApplyByGift(fixture.Settlement, fixture.OriginalOwner);
            if (!fixture.WasAtWar && fixture.AttackerFaction.IsAtWarWith(fixture.DefenderFaction))
                MakePeaceAction.Apply(fixture.AttackerFaction, fixture.DefenderFaction);

            RestorePrisonerPromptGarrison(fixture);
            RestorePrisonerPromptMilitia(fixture);

            fixture.Settlement.Town.Prosperity = fixture.Prosperity;
            fixture.Settlement.Town.Loyalty = fixture.Loyalty;
            fixture.Settlement.Town.Security = fixture.Security;
            fixture.Settlement.Town.FoodStocks = fixture.FoodStocks;

            foreach (var hero in fixture.HeroSnapshots)
                RestorePrisonerPromptHeroProgression(hero);
            foreach (var party in fixture.PartySnapshots)
                RestorePrisonerPromptParty(fixture, party);
            foreach (var hero in fixture.HeroSnapshots)
                RestorePrisonerPromptHeroMembership(fixture, hero);
            foreach (var clan in fixture.ClanSnapshots)
                RestorePrisonerPromptClan(clan);

            fixture.Settlement.Town.Governor = fixture.Governor;
            fixture.Settlement.Town.LastCapturedBy = fixture.LastCapturedBy;

            fixture.PlayerParty.Position = fixture.PlayerBehavior.PartyPosition;
            fixture.ArmyLeader.Position = fixture.LeaderBehavior.PartyPosition;
            bool playerRestored = behaviorSnapshot.TryApply(
                fixture.PlayerParty,
                fixture.PlayerBehavior,
                out _);
            bool leaderRestored = behaviorSnapshot.TryApply(
                fixture.ArmyLeader,
                fixture.LeaderBehavior,
                out _);
            foreach (var party in fixture.PartySnapshots
                .Select(snapshot => ResolvePrisonerPromptParty(fixture, snapshot)?.MobileParty)
                .Where(party => party?.IsActive == true))
            {
                PublishPrisonerPromptForcedPosition(party);
            }
            var restoreFailures = GetPrisonerPromptFixtureRestoreFailures(
                fixture,
                playerRestored,
                leaderRestored);
            if (restoreFailures.Count != 0)
            {
                error = "fixture invariants not restored: " + string.Join(", ", restoreFailures);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to restore prisoner-prompt siege fixture");
            error = ex.Message;
            return false;
        }
    }

    private static void RestorePrisonerPromptHeroProgression(PrisonerPromptHeroSnapshot snapshot)
    {
        if (snapshot.Hero.IsPrisoner)
            EndCaptivityAction.ApplyByPeace(snapshot.Hero);

        snapshot.Hero.DeathMark = snapshot.DeathMark;
        snapshot.Hero.DeathMarkKillerHero = snapshot.DeathMarkKillerHero;
        snapshot.Hero.HitPoints = snapshot.HitPoints;
        snapshot.Hero.Gold = snapshot.Gold;
        snapshot.Hero.ChangeState(snapshot.State);
        foreach (var skill in snapshot.SkillLevels)
            snapshot.Hero.SetSkillValue(skill.Key, skill.Value);

        if (snapshot.Hero.HeroDeveloper == null || snapshot.SkillXps == null)
            return;

        foreach (var skillXp in snapshot.SkillXps)
            snapshot.Hero.HeroDeveloper.SetSkillXp(skillXp.Key, skillXp.Value);
        snapshot.Hero.HeroDeveloper._totalXp = snapshot.TotalXp;
        snapshot.Hero.HeroDeveloper.UnspentFocusPoints = snapshot.UnspentFocusPoints;
        snapshot.Hero.HeroDeveloper.UnspentAttributePoints = snapshot.UnspentAttributePoints;
    }

    private static void RestorePrisonerPromptGarrison(PrisonerPromptFixture fixture)
    {
        var snapshot = fixture.PartySnapshots.SingleOrDefault(party => party.IsSettlementGarrison);
        if (snapshot == null)
        {
            if (fixture.Settlement.Town.GarrisonParty != null)
                DestroyPartyAction.Apply(null, fixture.Settlement.Town.GarrisonParty);
            return;
        }

        var currentGarrison = fixture.Settlement.Town.GarrisonParty;
        if (currentGarrison == null)
            fixture.Settlement.AddGarrisonParty();

        if (fixture.Settlement.Town.GarrisonParty == null)
            throw new InvalidOperationException("Unable to recreate the settlement garrison.");
    }

    private static void RestorePrisonerPromptMilitia(PrisonerPromptFixture fixture)
    {
        var snapshot = fixture.PartySnapshots.SingleOrDefault(party => party.IsSettlementMilitia);
        var currentMilitia = fixture.Settlement.MilitiaPartyComponent?.MobileParty;
        if (snapshot == null)
        {
            if (currentMilitia != null)
                DestroyPartyAction.Apply(null, currentMilitia);
            return;
        }

        if (currentMilitia == null)
        {
            MilitiaPartyComponent.CreateMilitiaParty(
                "militias_of_" + fixture.Settlement.StringId + "_aaa1",
                fixture.Settlement);
        }

        if (fixture.Settlement.MilitiaPartyComponent?.MobileParty == null)
            throw new InvalidOperationException("Unable to recreate the settlement militia.");
    }

    private static PartyBase ResolvePrisonerPromptParty(
        PrisonerPromptFixture fixture,
        PrisonerPromptPartySnapshot snapshot)
    {
        if (snapshot.IsSettlementGarrison)
            return fixture.Settlement.Town.GarrisonParty?.Party;
        if (snapshot.IsSettlementMilitia)
            return fixture.Settlement.MilitiaPartyComponent?.MobileParty?.Party;
        return snapshot.Party;
    }

    private static PartyBase ResolvePrisonerPromptParty(
        PrisonerPromptFixture fixture,
        PartyBase originalParty)
    {
        var snapshot = fixture.PartySnapshots.FirstOrDefault(party => party.Party == originalParty);
        return snapshot == null ? originalParty : ResolvePrisonerPromptParty(fixture, snapshot);
    }

    private static void RestorePrisonerPromptParty(
        PrisonerPromptFixture fixture,
        PrisonerPromptPartySnapshot snapshot)
    {
        var party = ResolvePrisonerPromptParty(fixture, snapshot);
        if (party == null)
            throw new InvalidOperationException($"Unable to resolve restored party {snapshot.StringId}.");

        RestorePrisonerPromptRoster(party.MemberRoster, snapshot.MemberRoster);
        RestorePrisonerPromptRoster(party.PrisonRoster, snapshot.PrisonRoster);
        party.ItemRoster.Clear();
        foreach (var item in snapshot.Items)
            party.ItemRoster.AddToCounts(item.EquipmentElement, item.Amount);

        var mobileParty = party.MobileParty;
        if (mobileParty == null)
            return;

        if (!snapshot.IsSettlementGarrison && !snapshot.IsSettlementMilitia)
            mobileParty.IsActive = snapshot.WasActive;
        mobileParty.RecentEventsMorale = snapshot.RecentEventsMorale;
        mobileParty.PartyTradeGold = snapshot.PartyTradeGold;
        mobileParty.Position = snapshot.Position;
        mobileParty.ChangePartyLeader(snapshot.LeaderHero);
    }

    private static void RestorePrisonerPromptRoster(
        TroopRoster roster,
        TroopRosterElement[] baseline)
    {
        for (int index = roster.Count - 1; index >= 0; index--)
        {
            var element = roster.GetElementCopyAtIndex(index);
            roster.AddToCountsAtIndex(
                index,
                -element.Number,
                -element.WoundedNumber,
                0,
                false);
        }
        roster.RemoveZeroCounts();

        foreach (var element in baseline)
        {
            roster.AddToCounts(
                element.Character,
                element.Number,
                false,
                element.WoundedNumber,
                element.Xp,
                true);
        }
    }

    private static void RestorePrisonerPromptHeroMembership(
        PrisonerPromptFixture fixture,
        PrisonerPromptHeroSnapshot snapshot)
    {
        var prisonerParty = ResolvePrisonerPromptParty(fixture, snapshot.PrisonerParty);
        var party = ResolvePrisonerPromptParty(fixture, snapshot.Party?.Party)?.MobileParty;
        if (snapshot.Hero.PartyBelongedToAsPrisoner != prisonerParty)
        {
            if (snapshot.Hero.PartyBelongedToAsPrisoner != null)
                snapshot.Hero.OnRemovedFromPartyAsPrisoner(snapshot.Hero.PartyBelongedToAsPrisoner);
            if (prisonerParty != null)
                snapshot.Hero.OnAddedToPartyAsPrisoner(prisonerParty);
        }

        if (snapshot.Hero.PartyBelongedTo != party)
        {
            if (snapshot.Hero.PartyBelongedTo != null)
                snapshot.Hero.OnRemovedFromParty(snapshot.Hero.PartyBelongedTo);
            if (party != null)
                snapshot.Hero.OnAddedToParty(party);
        }
    }

    private static void RestorePrisonerPromptClan(PrisonerPromptClanSnapshot snapshot)
    {
        snapshot.Clan._influence = snapshot.Influence;
        if (snapshot.Clan.Renown > snapshot.Renown)
            snapshot.Clan.ResetClanRenown();
        if (snapshot.Clan.Renown < snapshot.Renown)
            snapshot.Clan.AddRenown(snapshot.Renown - snapshot.Clan.Renown);
        snapshot.Clan._tier = snapshot.Tier;
    }

    private static bool IsPrisonerPromptCombatStateRestored(PrisonerPromptFixture fixture)
    {
        return GetPrisonerPromptCombatStateRestoreFailures(fixture).Count == 0;
    }

    private static List<string> GetPrisonerPromptFixtureRestoreFailures(
        PrisonerPromptFixture fixture,
        bool playerBehaviorRestored,
        bool leaderBehaviorRestored)
    {
        var failures = new List<string>();
        if (!playerBehaviorRestored)
            failures.Add("player party behavior");
        if (!leaderBehaviorRestored)
            failures.Add("army leader behavior");
        if (fixture.Settlement.SiegeEvent != null)
            failures.Add("settlement siege");
        if (fixture.PlayerParty.Army != null)
            failures.Add("player party army");
        if (fixture.ArmyLeader.Army != null)
            failures.Add("army leader army");

        failures.AddRange(GetPrisonerPromptCombatStateRestoreFailures(fixture));
        return failures;
    }

    private static List<string> GetPrisonerPromptCombatStateRestoreFailures(
        PrisonerPromptFixture fixture)
    {
        var failures = new List<string>();
        bool townRestored = fixture.Settlement.Town.Prosperity == fixture.Prosperity &&
            fixture.Settlement.Town.Loyalty == fixture.Loyalty &&
            fixture.Settlement.Town.Security == fixture.Security &&
            fixture.Settlement.Town.FoodStocks == fixture.FoodStocks &&
            fixture.Settlement.Town.Governor == fixture.Governor &&
            fixture.Settlement.Town.LastCapturedBy == fixture.LastCapturedBy &&
            (fixture.HadGarrison
                ? fixture.Settlement.Town.GarrisonParty?.IsActive == true
                : fixture.Settlement.Town.GarrisonParty == null) &&
            (fixture.PartySnapshots.Any(snapshot => snapshot.IsSettlementMilitia)
                ? fixture.Settlement.MilitiaPartyComponent?.MobileParty?.IsActive == true
                : fixture.Settlement.MilitiaPartyComponent == null);
        if (!townRestored)
            failures.Add("settlement town state");

        foreach (var snapshot in fixture.PartySnapshots
            .Where(snapshot => !IsPrisonerPromptPartyRestored(fixture, snapshot)))
        {
            failures.Add("party " + (snapshot.StringId ?? fixture.Settlement.StringId));
        }

        foreach (var snapshot in fixture.HeroSnapshots
            .Where(snapshot => !IsPrisonerPromptHeroRestored(fixture, snapshot)))
        {
            failures.Add("hero " + snapshot.Hero.StringId);
        }

        foreach (var snapshot in fixture.ClanSnapshots.Where(snapshot =>
            snapshot.Clan._influence != snapshot.Influence ||
            snapshot.Clan.Renown != snapshot.Renown ||
            snapshot.Clan._tier != snapshot.Tier))
        {
            failures.Add("clan " + snapshot.Clan.StringId);
        }

        return failures;
    }

    private static bool IsPrisonerPromptPartyRestored(
        PrisonerPromptFixture fixture,
        PrisonerPromptPartySnapshot snapshot)
    {
        var party = ResolvePrisonerPromptParty(fixture, snapshot);
        if (party == null ||
            !IsPrisonerPromptRosterRestored(party.MemberRoster, snapshot.MemberRoster) ||
            !IsPrisonerPromptRosterRestored(party.PrisonRoster, snapshot.PrisonRoster))
            return false;

        var items = party.ItemRoster.ToArray();
        if (items.Length != snapshot.Items.Length || snapshot.Items.Any(expected =>
            !items.Any(actual => actual.EquipmentElement.Equals(expected.EquipmentElement) &&
                actual.Amount == expected.Amount)))
            return false;

        var mobileParty = party.MobileParty;
        return mobileParty == null ||
            (((snapshot.IsSettlementGarrison || snapshot.IsSettlementMilitia)
                ? mobileParty.IsActive
                : mobileParty.IsActive == snapshot.WasActive) &&
             mobileParty.RecentEventsMorale == snapshot.RecentEventsMorale &&
             mobileParty.PartyTradeGold == snapshot.PartyTradeGold &&
             mobileParty.Position == snapshot.Position &&
             mobileParty.LeaderHero == snapshot.LeaderHero);
    }

    private static bool IsPrisonerPromptRosterRestored(
        TroopRoster roster,
        TroopRosterElement[] baseline)
    {
        var current = roster.GetTroopRoster().ToArray();
        return current.Length == baseline.Length && baseline.All(expected =>
            current.Any(actual => actual.Character == expected.Character &&
                actual.Number == expected.Number &&
                actual.WoundedNumber == expected.WoundedNumber &&
                actual.Xp == expected.Xp));
    }

    private static bool IsPrisonerPromptHeroRestored(
        PrisonerPromptFixture fixture,
        PrisonerPromptHeroSnapshot snapshot)
    {
        var party = ResolvePrisonerPromptParty(fixture, snapshot.Party?.Party)?.MobileParty;
        var prisonerParty = ResolvePrisonerPromptParty(fixture, snapshot.PrisonerParty);
        bool progressionRestored = snapshot.Hero.HeroState == snapshot.State &&
            snapshot.Hero.PartyBelongedTo == party &&
            snapshot.Hero.PartyBelongedToAsPrisoner == prisonerParty &&
            snapshot.Hero.HitPoints == snapshot.HitPoints &&
            snapshot.Hero.Gold == snapshot.Gold &&
            snapshot.Hero.DeathMark == snapshot.DeathMark &&
            snapshot.Hero.DeathMarkKillerHero == snapshot.DeathMarkKillerHero &&
            snapshot.SkillLevels.All(skill => snapshot.Hero.GetSkillValue(skill.Key) == skill.Value);
        if (!progressionRestored || snapshot.SkillXps == null)
            return progressionRestored;

        return snapshot.Hero.HeroDeveloper != null &&
            snapshot.SkillXps.All(skill => snapshot.Hero.HeroDeveloper.GetSkillXp(skill.Key) == skill.Value) &&
            snapshot.Hero.HeroDeveloper._totalXp == snapshot.TotalXp &&
            snapshot.Hero.HeroDeveloper.UnspentFocusPoints == snapshot.UnspentFocusPoints &&
            snapshot.Hero.HeroDeveloper.UnspentAttributePoints == snapshot.UnspentAttributePoints;
    }

    private static void PublishPrisonerPromptForcedPosition(MobileParty party)
    {
        MessageBroker.Instance.Publish(
            typeof(SiegeDebugCommand),
            new PartyBehaviorChangeAttempted(
                party,
                forcePosition: true,
                isCurrentlyAtSea: party.IsCurrentlyAtSea));
    }

    internal static bool IsPrisonerPromptFixtureHero(Hero hero) =>
        prisonerPromptFixture?.HeroSnapshots.Any(snapshot => snapshot.Hero == hero) == true;

    /// <summary>
    /// Creates a player-led siege and sends a multi-party defending army to interrupt it. Server only.
    /// </summary>
    public sealed class StartArmyReliefCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public StartArmyReliefCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "start_army_relief";

        public string Description => "Starts army relief for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "The controller id."),
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
            new ExpectedArgs("armyPartyCount", "The army party count.", isRequired: false),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsClient)
            {
                return Failed("This command can only be used by the server");
            }


            int armyPartyCount = 3;
            if (args.Count == 3 && (!int.TryParse(args[2], out armyPartyCount) || armyPartyCount < 2))
            {
                return Failed("armyPartyCount must be at least 2");
            }

            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager)
                || !ContainerProvider.TryResolve<IPlayerManager>(out var playerManager)
                || !ContainerProvider.TryResolve<ISiegeEventInterface>(out var siegeEventInterface))
            {
                return Failed("Unable to resolve siege test services");
            }

            if (!playerManager.TryGetPlayer(args[0], out var player) || !playerManager.IsConnected(player))
            {
                return Failed($"No connected player has controller id {args[0]}");
            }

            if (!objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var playerParty))
            {
                return Failed($"Unable to resolve player party {player.MobilePartyId}");
            }

            if (!resolver.TryResolveSettlement(args[1], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            if (!settlement.IsFortification || settlement.MapFaction is not Kingdom kingdom)
            {
                return Failed($"{settlement.Name} must be a kingdom fortification");
            }

            if (settlement.SiegeEvent != null || playerParty.MapEvent != null || playerParty.BesiegerCamp != null)
            {
                return Failed($"{settlement.Name} or {playerParty.Name} is already in a siege or battle");
            }

            if (playerParty.MapFaction == null)
            {
                return Failed($"{playerParty.Name} has no map faction");
            }

            if (!playerParty.MapFaction.IsAtWarWith(settlement.MapFaction))
            {
                DeclareWarAction.ApplyByDefault(playerParty.MapFaction, settlement.MapFaction);
            }

            var defenders = MobileParty.AllLordParties
                .Where(party => party.IsActive && !party.IsPlayerParty()
                    && party.MapFaction == settlement.MapFaction && party.LeaderHero != null
                    && party.MapEvent == null && party.CurrentSettlement == null
                    && party.BesiegerCamp == null && party.Army == null
                    && party.MemberRoster.TotalHealthyCount > 0)
                .OrderByDescending(party => party.Party.CalculateCurrentStrength())
                .Take(armyPartyCount)
                .ToList();

            if (defenders.Count < armyPartyCount)
            {
                return Failed($"Only found {defenders.Count} available {settlement.MapFaction.Name} lord parties; need {armyPartyCount}");
            }

            siegeEventInterface.StartSiegeEvent(playerParty, settlement);
            foreach (var otherPlayer in playerManager.Players)
            {
                if (otherPlayer.ControllerId == player.ControllerId || !playerManager.IsConnected(otherPlayer)) continue;
                if (!objectManager.TryGetObjectWithLogging<MobileParty>(otherPlayer.MobilePartyId, out var otherParty)) continue;
                if (otherParty.MapEvent != null || otherParty.BesiegerCamp != null) continue;
                if (settlement.SiegeEvent?.CanPartyJoinSide(otherParty.Party, BattleSideEnum.Attacker) != true) continue;

                siegeEventInterface.JoinSiegeCamp(otherParty, settlement);
            }

            var armyLeader = defenders[0];
            kingdom.CreateArmy(armyLeader.LeaderHero, settlement, ArmyTypes.Defender);
            var army = armyLeader.Army;
            if (army == null)
            {
                return Failed($"Failed to create a relief army led by {armyLeader.Name}");
            }

            armyLeader.Position = playerParty.Position;
            foreach (var defender in defenders.Skip(1))
            {
                defender.Position = playerParty.Position;
                defender.Army = army;
                army.AddPartyToMergedParties(defender);
            }

            StartBattleAction.Apply(armyLeader.Party, playerParty.Party);

            return Succeeded($"Started {settlement.Name} siege relief: {army.Name} with {army.Parties.Count} parties is attacking " +
                $"{playerParty.Name}; connected friendly player parties joined the siege");

        }
    }

    public sealed class ArmyReliefStateCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public ArmyReliefStateCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "army_relief_state";

        public string Description => "Runs relief state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "The controller id."),
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager)
                || !ContainerProvider.TryResolve<IPlayerManager>(out var playerManager)
                || !playerManager.TryGetPlayer(args[0], out var player)
                || !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty))
            {
                return Failed("Unable to resolve the relief fixture");
            }

            if (!resolver.TryResolveSettlement(args[1], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            bool siegeActive = settlement.SiegeEvent != null;
            bool playerBesieger = siegeActive && playerParty.BesiegerCamp == settlement.SiegeEvent.BesiegerCamp;
            var mapEvent = playerParty.MapEvent;
            var reliefArmy = mapEvent?.InvolvedParties
                .Select(party => party.MobileParty?.Army)
                .FirstOrDefault(army => army?.LeaderParty.MapFaction == settlement.MapFaction);
            int involvedReliefParties = reliefArmy == null
                ? 0
                : mapEvent.InvolvedParties.Count(party => party.MobileParty?.Army == reliefArmy);
            bool reliefEncounterActive = mapEvent != null && reliefArmy != null;
            return Succeeded($"siege={siegeActive} playerBesieger={playerBesieger} " +
                $"reliefArmyParties={involvedReliefParties} reliefArmyMembers={reliefArmy?.Parties.Count ?? 0} " +
                $"reliefEncounter={reliefEncounterActive} " +
                $"playerMapEvent={mapEvent != null}");

        }
    }

    public sealed class RequestBesiegeCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public RequestBesiegeCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "request_besiege";

        public string Description => "Requests besiege for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsServer)
            {
                return Failed("This command can only be used by a client");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            MessageBroker.Instance.Publish(null, new BesiegeSettlementAttempted(MobileParty.MainParty, settlement));
            return Succeeded($"Requested that the local player party besiege {settlement.Name}");

        }
    }

    public sealed class RequestAssaultCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public RequestAssaultCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "request_assault";

        public string Description => "Requests assault for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsServer)
            {
                return Failed("This command can only be used by a client");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            MessageBroker.Instance.Publish(null, new AssaultSiegeAttempted(MobileParty.MainParty, settlement));
            return Succeeded($"Requested that the local player party assault {settlement.Name}");

        }
    }

    public sealed class JoinActiveAssaultCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public JoinActiveAssaultCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "join_active_assault";

        public string Description => "Joins active assault for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsServer)
            {
                return Failed("This command can only be used by a client");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            var mapEvent = settlement.Party.MapEvent;
            if (mapEvent?.IsSiegeAssault != true)
            {
                return Failed($"{settlement.Name} does not have an active siege assault");
            }

            bool alreadyInAssault = PartyBase.MainParty?.MapEvent == mapEvent;
            if (!alreadyInAssault && !mapEvent.CanPartyJoinBattle(PartyBase.MainParty, BattleSideEnum.Attacker))
            {
                return Failed($"The local player party cannot join the assault at {settlement.Name}");
            }

            if (alreadyInAssault)
            {
                if (!ContainerProvider.TryResolve<ISiegeEventInterface>(out var siegeEventInterface))
                {
                    return Failed("Unable to resolve SiegeEventInterface");
                }

                siegeEventInterface.PromptSiegeAssault(MobileParty.MainParty, settlement);
            }
            else
            {
                var menu = Campaign.Current?.CurrentMenuContext?.GameMenu;
                var joinOption = menu?.MenuOptions.FirstOrDefault(option => option.IdString == "join_encounter_help_attackers");
                if (PlayerEncounter.Current == null || PlayerEncounter.EncounterSettlement != settlement ||
                    PlayerEncounter.Current.GetEncounteredBattleOrNull() != mapEvent || PartyBase.MainParty.MapEvent != null ||
                    menu?.StringId != "join_encounter" || joinOption == null ||
                    !menu.GetMenuOptionConditionsHold(Game.Current, Campaign.Current.CurrentMenuContext,
                        menu.MenuOptions.ToList().IndexOf(joinOption)) || !joinOption.IsEnabled)
                {
                    return Failed("The recovered settlement encounter has no enabled attacker join choice");
                }

                var behavior = new EncounterGameMenuBehavior();
                behavior.game_menu_join_encounter_help_attackers_on_consequence(
                    new MenuCallbackArgs(Campaign.Current.CurrentMenuContext, null));
            }

            if (alreadyInAssault)
            {
                if (PlayerEncounter.Current == null)
                    return Failed($"Unable to open the local assault encounter at {settlement.Name}");
                GameMenu.SwitchToMenu("encounter");
            }
            MobileParty.MainParty.SetMoveModeHold();
            string output = alreadyInAssault
                ? $"Opened the active siege assault at {settlement.Name} for an involved player party"
                : $"Joined the active siege assault at {settlement.Name}";
            return Succeeded(output + Environment.NewLine + "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
            {
                success = true,
                settlementId = settlement.StringId,
                alreadyInAssault,
            }));

        }
    }

    public sealed class AssaultEntryStateCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.siege";

        public string Name => "assault_entry_state";

        public string Description => "Runs entry state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsServer)
            {
                return Failed("This command can only be used by a client");
            }

            if (Campaign.Current == null || PlayerEncounter.Current == null || MobileParty.MainParty == null)
            {
                return Failed("The local player encounter is unavailable");
            }

            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager))
            {
                return Failed("Unable to resolve ObjectManager");
            }

            var menuContext = Campaign.Current.CurrentMenuContext;
            var menu = menuContext?.GameMenu;
            var options = menu?.MenuOptions.ToList();
            int attackIndex = options?.FindIndex(option => option.IdString == "attack") ?? -1;
            int simulationIndex = options?.FindIndex(option => option.IdString == "str_order_attack") ?? -1;
            int joinIndex = options?.FindIndex(option => option.IdString == "join_encounter_help_attackers") ?? -1;
            bool attackShown = attackIndex >= 0 && menu.GetMenuOptionConditionsHold(Game.Current, menuContext, attackIndex);
            bool simulationShown = simulationIndex >= 0 && menu.GetMenuOptionConditionsHold(Game.Current, menuContext, simulationIndex);
            bool joinShown = joinIndex >= 0 && menu.GetMenuOptionConditionsHold(Game.Current, menuContext, joinIndex);
            bool attackEnabled = attackShown && options[attackIndex].IsEnabled;
            bool simulationEnabled = simulationShown && options[simulationIndex].IsEnabled;
            bool joinEnabled = joinShown && options[joinIndex].IsEnabled;
            var settlement = MobileParty.MainParty.BesiegedSettlement ?? MobileParty.MainParty.CurrentSettlement ?? PlayerEncounter.EncounterSettlement;
            var leader = settlement?.SiegeEvent?.BesiegerCamp?.LeaderParty;
            var mapEvent = PartyBase.MainParty?.MapEvent;
            var tracker = mapEvent?.TroopUpgradeTracker;
            var mapEventId = mapEvent != null && objectManager.TryGetId(mapEvent, out string resolvedMapEventId)
                ? resolvedMapEventId
                : "none";
            var trackerId = tracker != null && objectManager.TryGetId(tracker, out string resolvedTrackerId)
                ? resolvedTrackerId
                : "none";
            var involvedPartyCount = mapEvent?._sides?
                .Where(side => side?.Parties != null)
                .Sum(side => side.Parties.Count) ?? 0;
            bool mainPartyAttached = PartyBase.MainParty?.MapEventSide?.MapEvent == mapEvent && mapEvent != null;
            bool mainPartyTracked = tracker?._mapEventParties
                .Any(party => party?.Party == PartyBase.MainParty) == true;

            var structuredResult = JsonConvert.SerializeObject(new
            {
                menu = menu?.StringId ?? "none",
                settlementId = settlement?.StringId ?? "none",
                mapEventId,
                trackerId,
                trackerPresent = tracker != null,
                trackedPartyCount = tracker?._mapEventParties.Count ?? 0,
                involvedPartyCount,
                mainPartyAttached,
                mainPartyTracked,
                joinAttackers = new
                {
                    rendered = joinShown,
                    renderedEnabled = joinEnabled,
                },
                attack = new
                {
                    shown = attackShown,
                    enabled = attackEnabled,
                    rendered = attackShown,
                    renderedEnabled = attackEnabled,
                },
                simulation = new
                {
                    shown = simulationShown,
                    enabled = simulationEnabled,
                    rendered = simulationShown,
                    renderedEnabled = simulationEnabled,
                },
            });

            return Succeeded($"menu={menu?.StringId ?? "none"} settlement={settlement?.StringId ?? "none"} " +
                $"leader={leader?.StringId ?? "none"} localLeader={leader == MobileParty.MainParty} " +
                $"mapEvent={mapEventId} tracker={trackerId} tracked={tracker?._mapEventParties.Count ?? 0}/{involvedPartyCount} " +
                $"mainPartyAttached={mainPartyAttached} mainPartyTracked={mainPartyTracked} " +
                $"attackShown={attackShown} attackEnabled={attackEnabled} " +
                $"attackRendered={attackShown} attackRenderedEnabled={attackEnabled} " +
                $"simulationShown={simulationShown} simulationEnabled={simulationEnabled} " +
                $"simulationRendered={simulationShown} simulationRenderedEnabled={simulationEnabled}" +
                Environment.NewLine + "LIVE_TEST_JSON=" + structuredResult);

        }
    }

    public sealed class LeaveCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.siege";

        public string Name => "leave";

        public string Description => "Leaves the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsServer)
            {
                return Failed("This command can only be used by a client");
            }

            if (MobileParty.MainParty == null)
            {
                return Failed("The local player party is unavailable");
            }

            MessageBroker.Instance.Publish(null, new BreakSiegeAttempted(MobileParty.MainParty));
            return Succeeded("Requested that the local player party leave its siege");

        }
    }

    public sealed class LeaveSettlementCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.siege";

        public string Name => "leave_settlement";

        public string Description => "Leaves settlement for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsServer)
            {
                return Failed("This command can only be used by a client");
            }

            var party = MobileParty.MainParty;
            if (party == null)
            {
                return Failed("The local player party is unavailable");
            }

            if (party.CurrentSettlement == null)
            {
                return Failed("The local player party is not in a settlement encounter");
            }

            var settlementName = party.CurrentSettlement.Name;
            PlayerLeaveSettlementPatch.RequestLeave();
            return Succeeded($"Requested that the local player party leave {settlementName}");

        }
    }

    // coop.debug.siege.start
    /// <summary>
    /// Starts a siege of a settlement, led by the given party or the strongest hostile lord party when
    /// none is given. Server only; the siege replicates to clients.
    /// </summary>
    /// <param name="args">first arg : settlementId ; optional second arg : besieger partyId</param>
    /// <returns>Result of the operation as a string</returns>
    public sealed class StartSiegeCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public StartSiegeCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "start";

        public string Description => "Starts the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
            new ExpectedArgs("besiegerPartyId", "Besieger party name or id; quote names with spaces.", isRequired: false),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsClient)
            {
                return Failed("This command can only be used by the server");
            }

            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager))
            {
                return Failed("Unable to resolve ObjectManager");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            if (!settlement.IsFortification)
            {
                return Failed($"{settlement.Name} is not a fortification");
            }

            if (settlement.SiegeEvent != null)
            {
                return Failed($"{settlement.Name} is already under siege");
            }

            MobileParty besieger;
            if (args.Count == 2)
            {
                if (!resolver.TryResolveMobileParty(args[1], out besieger, out var besiegerError))
                {
                    return Failed(besiegerError);
                }
            }
            else
            {
                var connectedPlayerFactions = new List<IFaction>();
                if (!ContainerProvider.TryResolve<IPlayerManager>(out var playerManager))
                {
                    return Failed("Unable to resolve PlayerManager");
                }

                foreach (var player in playerManager.Players.Where(playerManager.IsConnected))
                {
                    if (!objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var playerParty))
                    {
                        return Failed($"Unable to resolve player party {player.MobilePartyId}");
                    }

                    if (playerParty.MapFaction == null)
                    {
                        return Failed($"Player party {player.MobilePartyId} has no map faction");
                    }

                    connectedPlayerFactions.Add(playerParty.MapFaction);
                }

                besieger = MobileParty.AllLordParties
                    .Where(party => !party.IsPlayerParty()
                        && party.MapFaction?.IsAtWarWith(settlement.MapFaction) == true
                        && connectedPlayerFactions.All(playerFaction =>
                            !party.MapFaction.IsAtWarWith(playerFaction))
                        && party.LeaderHero != null && party.CurrentSettlement == null
                        && party.MapEvent == null && party.BesiegerCamp == null && party.Army == null)
                    .OrderByDescending(party => party.Party.CalculateCurrentStrength())
                    .FirstOrDefault();
                if (besieger == null)
                {
                    return Failed($"No hostile lord party compatible with the connected players is available to besiege " +
                        $"{settlement.Name}; pass a partyId explicitly");
                }
            }

            var originalPosition = besieger.Position;

            // Put the besieger at the gate and commit its AI to the siege.
            besieger.Position = settlement.GatePosition;
            besieger.SetMoveBesiegeSettlement(settlement, MobileParty.NavigationType.Default);
            Campaign.Current.SiegeEventManager.StartSiegeEvent(settlement, besieger);

            string structuredResult = JsonConvert.SerializeObject(new
            {
                settlementId = settlement.StringId,
                besiegerPartyId = besieger.StringId,
                originalX = originalPosition.X,
                originalY = originalPosition.Y,
                originalIsOnLand = originalPosition.IsOnLand,
            });
            return Succeeded($"{besieger.Name} ({besieger.StringId}) is now besieging {settlement.Name}\n" +
                $"Restore with: coop.debug.siege.stop {settlement.StringId} " +
                $"{originalPosition.X:R} {originalPosition.Y:R} {originalPosition.IsOnLand}\n" +
                "LIVE_TEST_JSON=" + structuredResult);

        }
    }

    /// <summary>
    /// Ends an AI-led siege through the normal authoritative leave path. Server only.
    /// </summary>
    public sealed class StopSiegeCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public StopSiegeCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "stop";

        public string Description => "Stops the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
            new ExpectedArgs("originalX", "The original x."),
            new ExpectedArgs("originalY", "The original y."),
            new ExpectedArgs("originalIsOnLand", "The original is on land."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsClient)
            {
                return Failed("This command can only be used by the server");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            var camp = settlement.SiegeEvent?.BesiegerCamp;
            var leader = camp?.LeaderParty;
            if (leader == null)
            {
                return Failed($"{settlement.Name} has no active siege leader");
            }

            if (!ContainerProvider.TryResolve<ISiegeEventInterface>(out var siegeEventInterface))
            {
                return Failed("Unable to resolve SiegeEventInterface");
            }

            var activeAssault = settlement.Party.MapEvent ?? leader.MapEvent;
            if (activeAssault != null && !activeAssault.IsFinalized)
                activeAssault.FinalizeEvent();

            if (settlement.SiegeEvent == null)
            {
                string finalizedRestoreResult = PartyCommands.RestorePartyPosition(new List<string>
                {
                    leader.StringId,
                    args[1],
                    args[2],
                    args[3],
                }).Output;
                return Succeeded($"Finalized the assault and stopped the siege of {settlement.Name}\n" + finalizedRestoreResult);
            }

            var siegeParties = camp._besiegerParties.ToArray();
            foreach (var party in siegeParties)
            {
                if (party != leader)
                {
                    siegeEventInterface.BreakSiege(party);
                }
            }

            siegeEventInterface.BreakSiege(leader);
            if (settlement.SiegeEvent != null)
            {
                return Failed($"Failed to stop the siege of {settlement.Name}; " +
                    $"{settlement.SiegeEvent.BesiegerCamp?._besiegerParties.Count ?? 0} parties remain");
            }

            string restoreResult = PartyCommands.RestorePartyPosition(new List<string>
            {
                leader.StringId,
                args[1],
                args[2],
                args[3],
            }).Output;
            return Succeeded($"Stopped the siege of {settlement.Name} led by {leader.Name} ({leader.StringId})\n" +
                restoreResult);
        }
    }

    /// <summary>
    /// Joins every connected player party to an active siege on the authoritative server.
    /// </summary>
    public sealed class JoinPlayersCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public JoinPlayersCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "join_players";

        public string Description => "Joins players for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
            new ExpectedArgs("expectedPlayerCount", "The expected player count."),
            new ExpectedArgs("declareMissingWars", "Use declare-missing-wars only for a disposable debug fixture.", isRequired: false),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!int.TryParse(args[1], out int expectedPlayerCount) || expectedPlayerCount < 1)
            {
                return Failed("expectedPlayerCount must be a positive integer.");
            }

            bool declareMissingWars = false;
            if (args.Count == 3)
            {
                if (!string.Equals(args[2], "declare-missing-wars", StringComparison.Ordinal))
                {
                    return Failed("The optional fixture mode must be declare-missing-wars.");
                }

                declareMissingWars = true;
            }

            if (ModInformation.IsClient)
            {
                return Failed("This command can only be used by the server");
            }

            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager)
                || !ContainerProvider.TryResolve<IPlayerManager>(out var playerManager)
                || !ContainerProvider.TryResolve<ISiegeEventInterface>(out var siegeEventInterface))
            {
                return Failed("Unable to resolve siege fixture services");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            if (settlement.MapFaction == null)
            {
                return Failed($"{settlement.Name} has no map faction");
            }

            var camp = settlement.SiegeEvent?.BesiegerCamp;
            if (camp == null)
            {
                return Failed($"{settlement.Name} is not under siege");
            }

            var connectedPlayers = playerManager.Players.Where(playerManager.IsConnected).ToArray();
            if (connectedPlayers.Length != expectedPlayerCount)
            {
                return Failed($"Expected {expectedPlayerCount} connected players, found {connectedPlayers.Length}");
            }

            var parties = new List<(string ControllerId, string PartyId, MobileParty Party)>();
            foreach (var player in connectedPlayers)
            {
                if (!objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party))
                {
                    return Failed($"Unable to resolve player party {player.MobilePartyId}");
                }

                if (!party.IsActive || party.MapEvent != null || party.BesiegerCamp != null || party.CurrentSettlement != null)
                {
                    return Failed($"Player {player.ControllerId} is not clean for the fixture: " +
                        $"active={party.IsActive} mapEvent={party.MapEvent != null} " +
                        $"besiegerCamp={party.BesiegerCamp != null} settlement={party.CurrentSettlement?.StringId ?? "none"}");
                }

                if (party.MapFaction == null || party.MapFaction == settlement.MapFaction)
                {
                    return Failed($"Player {player.ControllerId} has no eligible attacker faction at {settlement.Name}");
                }

                parties.Add((player.ControllerId, player.MobilePartyId, party));
            }

            for (int i = 0; i < parties.Count; i++)
            {
                for (int j = i + 1; j < parties.Count; j++)
                {
                    if (parties[i].Party.MapFaction.IsAtWarWith(parties[j].Party.MapFaction))
                    {
                        return Failed($"Players {parties[i].ControllerId} and {parties[j].ControllerId} cannot join the same siege side");
                    }
                }
            }

            var declaredWarFactionIds = new List<string>();
            if (declareMissingWars)
            {
                foreach (var faction in parties.Select(item => item.Party.MapFaction).Distinct())
                {
                    if (faction.IsAtWarWith(settlement.MapFaction)) continue;

                    DeclareWarAction.ApplyByDefault(faction, settlement.MapFaction);
                    if (!faction.IsAtWarWith(settlement.MapFaction))
                    {
                        return Failed($"Unable to establish player hostility between {faction.Name} and {settlement.Name}");
                    }

                    declaredWarFactionIds.Add(faction.StringId);
                }
            }

            foreach (var item in parties)
            {
                if (!settlement.SiegeEvent.CanPartyJoinSide(item.Party.Party, BattleSideEnum.Attacker))
                {
                    return Failed($"Player {item.ControllerId} cannot join the attacking side at {settlement.Name}");
                }
            }

            var joined = new List<string>();
            foreach (var item in parties)
            {
                siegeEventInterface.JoinSiegeCamp(item.Party, settlement);
                if (item.Party.BesiegerCamp != camp)
                {
                    return Failed($"Failed to join player {item.ControllerId} to the siege");
                }

                joined.Add($"{item.ControllerId}:{item.PartyId}");
            }

            return Succeeded($"Joined {joined.Count} connected player parties to the siege of {settlement.Name}:\n" +
                string.Join(Environment.NewLine, joined) + Environment.NewLine + "LIVE_TEST_JSON=" +
                JsonConvert.SerializeObject(new
                {
                    success = true,
                    settlementId = settlement.StringId,
                    joinedControllerIds = parties.Select(item => item.ControllerId).ToArray(),
                    declaredWarFactionIds,
                }));

        }
    }

    public sealed class PlayerStateCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public PlayerStateCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "player_state";

        public string Description => "Runs state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("partyId", "Party name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager))
            {
                return Failed("Unable to resolve ObjectManager");
            }

            if (!resolver.TryResolveMobileParty(args[0], out var party, out var partyError))
            {
                return Failed(partyError);
            }

            var mapEvent = party.MapEvent;
            var mapEventId = mapEvent != null && objectManager.TryGetId(mapEvent, out string id) ? id : "none";
            var camp = party.BesiegerCamp?.SiegeEvent?.BesiegedSettlement?.StringId ?? "none";
            var army = party.Army?.LeaderParty?.StringId ?? "none";
            var settlement = party.CurrentSettlement?.StringId ?? "none";
            var heroHitPoints = party.LeaderHero?.HitPoints.ToString() ?? "none";
            bool isMainParty = party == MobileParty.MainParty;

            return Succeeded($"party={party.StringId} mapEvent={mapEventId} siegeAssault={mapEvent?.IsSiegeAssault == true} " +
                $"side={party.Party.Side} besiegerCamp={camp} army={army} settlement={settlement} heroHitPoints={heroHitPoints} " +
                $"playerSiege={isMainParty && PlayerSiege.PlayerSiegeEvent != null} encounter={isMainParty && PlayerEncounter.Current != null}");

        }
    }

    public sealed class PrepareLaddersOnlyCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public PrepareLaddersOnlyCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "prepare_ladders_only";

        public string Description => "Prepares ladders only for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsClient)
            {
                return Failed("This command can only be used by the server");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            var siegeEvent = settlement.SiegeEvent;
            var attackerEngines = siegeEvent?.BesiegerCamp?.SiegeEngines;
            var defenderEngines = settlement.SiegeEngines;
            if (siegeEvent == null || attackerEngines == null || defenderEngines == null)
            {
                return Failed($"{settlement.Name} is not under siege");
            }

            bool attackerCleared = TryClearSiegeEngines(attackerEngines);
            bool defenderCleared = TryClearSiegeEngines(defenderEngines);
            if (!attackerCleared || !defenderCleared)
            {
                return Failed($"Failed to remove the campaign siege engines from {settlement.Name}");
            }

            CompleteSiegePreparations(siegeEvent);

            return Succeeded($"Prepared a ladder-only assault at {settlement.Name} ({settlement.StringId}): " +
                $"preparation={attackerEngines.SiegePreparations.Progress:0.00} attackerEngines=0 defenderEngines=0");

        }
    }

    private static bool TryClearSiegeEngines(SiegeEnginesContainer siegeEngines)
    {
        for (int i = siegeEngines.DeployedRangedSiegeEngines.Length - 1; i >= 0; i--)
        {
            if (siegeEngines.DeployedRangedSiegeEngines[i] != null)
            {
                siegeEngines.RemoveDeployedSiegeEngine(i, isRanged: true, moveToReserve: false);
            }
        }

        for (int i = siegeEngines.DeployedMeleeSiegeEngines.Length - 1; i >= 0; i--)
        {
            if (siegeEngines.DeployedMeleeSiegeEngines[i] != null)
            {
                siegeEngines.RemoveDeployedSiegeEngine(i, isRanged: false, moveToReserve: false);
            }
        }

        while (siegeEngines.ReservedSiegeEngines.Count > 0)
        {
            var siegeEngine = siegeEngines.ReservedSiegeEngines[0];
            if (!siegeEngines.RemovedSiegeEngineFromReservedSiegeEngines(siegeEngine))
            {
                break;
            }
        }

        return siegeEngines.DeployedSiegeEngines.Count == 0 && siegeEngines.ReservedSiegeEngines.Count == 0;
    }

    // Returns null when the requested slot is missing, empty, or holds a different engine after deployment.
    private static SiegeEngineConstructionProgress DeployAndFindEngine(ISiegeEventInterface siegeEventInterface, SiegeEvent siegeEvent,
        BattleSideEnum side, SiegeEngineType type, int index)
    {
        siegeEventInterface.DeploySiegeEngine(siegeEvent, side, type, index);
        var engines = siegeEvent.GetSiegeEventSide(side).SiegeEngines;
        var slots = type.IsRanged ? engines.DeployedRangedSiegeEngines : engines.DeployedMeleeSiegeEngines;
        var engine = index < slots.Length ? slots[index] : null;
        return engine?.SiegeEngine == type ? engine : null;
    }

    private static void CompleteSiegePreparations(SiegeEvent siegeEvent)
    {
        var attacker = siegeEvent.GetSiegeEventSide(BattleSideEnum.Attacker);
        var preparations = attacker.SiegeEngines.SiegePreparations;
        if (preparations.IsConstructed) return;

        preparations.SetProgress(1f);
        siegeEvent.CreateSiegeObject(preparations, attacker);
    }

#if DEBUG
    /// <summary>Stages the unfinished-equipment case for the AI siege assault roll.</summary>
    public sealed class StageAiReadinessCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;
        private readonly ISiegeEventInterface siegeEventInterface;

        // Uses the settlement resolver to find the siege and the siege interface to deploy the fixture engines.
        public StageAiReadinessCoopCommand(ICommandObjectResolver resolver, ISiegeEventInterface siegeEventInterface)
        {
            this.resolver = resolver;
            this.siegeEventInterface = siegeEventInterface;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "stage_ai_readiness";

        public string Description => "Stages a prepared AI siege with an unfinished engine.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
                return Failed(settlementError);

            var siegeEvent = settlement.SiegeEvent;
            var camp = siegeEvent?.BesiegerCamp;
            if (camp == null)
                return Failed($"{settlement.Name} is not under siege");

            var leader = camp.LeaderParty;
            if (leader == null || leader.IsPlayerParty())
                return Failed("The assault readiness fixture needs an AI siege leader.");

            if (leader.MapEvent != null || settlement.Party.MapEvent != null)
                return Failed($"{settlement.Name} already has an active map event.");

            bool attackerCleared = TryClearSiegeEngines(camp.SiegeEngines);
            if (!attackerCleared)
                return Failed($"Failed to clear the attacker siege engines at {settlement.Name}.");

            CompleteSiegePreparations(siegeEvent);

            // 2 built engines and a half-built one give vanilla's penalty 0.5 + 0.25 * 3 = 1.25, which the cap holds at 1
            // The onager and trebuchet share the ranged slots, so the trebuchet takes slot 1.
            var machines = new (SiegeEngineType Type, int Index, float Progress)[]
            {
                (DefaultSiegeEngineTypes.Ram, 0, 1f),
                (DefaultSiegeEngineTypes.Onager, 0, 1f),
                (DefaultSiegeEngineTypes.Trebuchet, 1, 0.5f),
            };
            var staged = new List<string>();
            foreach (var machine in machines)
            {
                var engine = DeployAndFindEngine(siegeEventInterface, siegeEvent, BattleSideEnum.Attacker, machine.Type, machine.Index);
                if (engine == null)
                    return Failed($"Failed to stage {machine.Type.StringId} at {settlement.Name}.");

                engine.SetProgress(machine.Progress);
                if (engine.IsConstructed)
                    siegeEvent.CreateSiegeObject(engine, camp);

                staged.Add($"{engine.SiegeEngine.StringId}={engine.Progress:P0}");
            }

            // Age the siege past the 4-day grace so settlement advantage does not mask the equipment penalty.
            const int siegeAgeDays = 21;
            siegeEvent.SiegeStartTime = CampaignTime.DaysFromNow(-siegeAgeDays);
            return Succeeded($"Staged a {siegeAgeDays}-day AI siege at {settlement.Name}: {string.Join(", ", staged)}");
        }
    }
#endif

    public sealed class StageMachinesCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public StageMachinesCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "stage_machines";

        public string Description => "Stages machines for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
#if DEBUG
            new ExpectedArgs("profile", "Optional defender_interactables profile.", isRequired: false),
#endif
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsClient)
            {
                return Failed("This command can only be used by the server");
            }

#if DEBUG
            if (args.Count > 1 && args[1] != "defender_interactables")
                return Failed("Unknown siege machine staging profile.");
#endif
            if (!ContainerProvider.TryResolve<ISiegeEventInterface>(out var siegeEventInterface))
            {
                return Failed("Unable to resolve siege fixture services");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            var siegeEvent = settlement.SiegeEvent;
            if (siegeEvent?.BesiegerCamp == null)
            {
                return Failed($"{settlement.Name} is not under siege");
            }

            CompleteSiegePreparations(siegeEvent);

            var machines = new List<(BattleSideEnum Side, SiegeEngineType Type, int Index)>
            {
                (Side: BattleSideEnum.Attacker, Type: DefaultSiegeEngineTypes.Ram, Index: 0),
                (Side: BattleSideEnum.Attacker, Type: DefaultSiegeEngineTypes.Onager, Index: 0),
                (Side: BattleSideEnum.Defender, Type: DefaultSiegeEngineTypes.Ballista, Index: 0),
            };
#if DEBUG
            if (args.Count > 1)
                machines.Add((BattleSideEnum.Defender, DefaultSiegeEngineTypes.Catapult, 1));
#endif
            var staged = new List<string>();
            foreach (var machine in machines)
            {
                var progress = DeployAndFindEngine(siegeEventInterface, siegeEvent, machine.Side, machine.Type, machine.Index);
                if (progress == null)
                {
                    return Failed($"Failed to stage {machine.Type.StringId} for {machine.Side}");
                }

                bool needsSiegeObject = !progress.IsConstructed
                    || (machine.Type.IsRanged && progress.RangedSiegeEngine == null);
                if (!progress.IsConstructed)
                {
                    progress.SetProgress(1f);
                }
                if (progress.IsBeingRedeployed)
                {
                    progress.SetRedeploymentProgress(1f);
                }
                if (needsSiegeObject)
                {
                    siegeEvent.CreateSiegeObject(progress, siegeEvent.GetSiegeEventSide(machine.Side));
                }
                if (!progress.IsActive)
                {
                    return Failed($"Failed to activate {machine.Type.StringId} for {machine.Side}");
                }

                staged.Add($"{machine.Side}:{machine.Type.StringId}[{machine.Index}]");
            }

            return Succeeded($"Staged {staged.Count} constructed siege engines at {settlement.Name}: {string.Join(", ", staged)}");

        }
    }

    /// <summary>
    /// Starts the wall assault for an existing AI-led siege. Server only; the resulting map event uses the
    /// same authoritative action as campaign AI, and the leader's AI is held while the assault resolves.
    /// </summary>
    public sealed class StartAssaultCoopCommand : ICoopCommand
    {
        // Long enough for the battle simulation to decide the assault
        private const int AssaultAiHoldHours = 24;

        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public StartAssaultCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "assault";

        public string Description => "Runs the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsClient)
            {
                return Failed("This command can only be used by the server");
            }

            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager))
            {
                return Failed("Unable to resolve ObjectManager");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            var attacker = settlement.SiegeEvent?.BesiegerCamp?.LeaderParty;
            if (attacker == null)
            {
                return Failed($"{settlement.Name} has no active siege leader");
            }

            if (attacker.IsPlayerParty())
            {
                return Failed($"{settlement.Name} is player-led; this command only starts AI assaults");
            }

            if (attacker.MapEvent != null)
            {
                return Failed($"{attacker.Name} is already in an active map event");
            }

            if (settlement.Party.MapEvent != null)
            {
                return Failed($"{settlement.Name} already has an active map event");
            }

            StartBattleAction.ApplyStartAssaultAgainstWalls(attacker, settlement);

            var mapEvent = settlement.Party.MapEvent;
            if (mapEvent?.IsSiegeAssault != true)
            {
                return Failed($"Failed to start an AI siege assault against {settlement.Name}");
            }

            // A besieger placed by coop.debug.siege.start never picked the siege itself, so its next hourly AI think would pick
            // something else and AiPartyThinkBehavior would end the assault and the siege without a result
            attacker.Ai.DisableForHours(AssaultAiHoldHours);

            var mapEventId = objectManager.TryGetId(mapEvent, out string id) ? id : mapEvent.StringId;
            return Succeeded($"Started AI siege assault by {attacker.Name} against {settlement.Name} (MapEvent {mapEventId}), " +
                $"holding its AI for {AssaultAiHoldHours} hours" +
                Environment.NewLine + "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
                {
                    settlementId = settlement.StringId,
                    mapEventId,
                }));

        }
    }

    /// <summary>
    /// Reports the exact vanilla readiness inputs and the starvation terminal decision. Read-only.
    /// </summary>
    public sealed class TerminalStatusCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public TerminalStatusCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "terminal_status";

        public string Description => "Runs status for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (!ContainerProvider.TryResolve<IAiSiegeAssaultReadiness>(out var readiness)
                || !ContainerProvider.TryResolve<IAiSiegeTerminalPolicy>(out var terminalPolicy))
            {
                return Failed("Unable to resolve AI siege terminal services");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            var siegeEvent = settlement.SiegeEvent;
            var camp = siegeEvent?.BesiegerCamp;
            var leader = camp?.LeaderParty;
            if (siegeEvent == null || camp == null || leader == null)
            {
                return Failed($"{settlement.Name} has no active siege leader");
            }

            var result = readiness.Evaluate(camp);
            int starvingParties = 0;
            int commandGroupParties = 0;
            if (leader.Army?.LeaderParty == leader)
            {
                commandGroupParties = leader.Army.LeaderPartyAndAttachedPartiesCount;
                starvingParties = leader.Party.IsStarving ? 1 : 0;
                starvingParties += leader.AttachedParties.Count(party => party.Party.IsStarving);
            }

            bool foodProblem = commandGroupParties > 0
                && (float)starvingParties / (float)commandGroupParties > 0.5f;
            bool activeTransition = leader.MapEvent != null || settlement.Party.MapEvent != null;
            var decision = terminalPolicy.GetDecision(new AiSiegeTerminalContext(
                foodProblem,
                camp.IsPreparationComplete,
                leader.IsPlayerParty(),
                isCurrentSiege: true,
                activeTransition,
                result.IsViable));

            return Succeeded($"settlement={settlement.StringId} leader={leader.StringId} playerLed={leader.IsPlayerParty()} " +
                $"prepared={camp.IsPreparationComplete} elapsedHours={siegeEvent.SiegeStartTime.ElapsedHoursUntilNow:0.0} " +
                $"starving={starvingParties}/{commandGroupParties} foodProblem={foodProblem} activeTransition={activeTransition} " +
                $"attacker={result.AttackerStrength:0.00} defender={result.DefenderStrength:0.00} " +
                $"powerRatio={result.PowerRatioBeforeEquipment:0.000} adjustedRatio={result.PowerRatioAfterEquipment:0.000} " +
                $"assaultChance={result.AssaultChance:0.000} viable={result.IsViable} decision={decision}");

        }
    }

    /// <summary>
    /// Simulates the vanilla food-problem terminal event for an AI siege. Server only.
    /// </summary>
    public sealed class ResolveStarvationCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public ResolveStarvationCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "resolve_starvation";

        public string Description => "Resolves starvation for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsClient)
            {
                return Failed("This command can only be used by the server");
            }

            if (!ContainerProvider.TryResolve<IAiSiegeTerminalPolicy>(out var terminalPolicy))
            {
                return Failed("Unable to resolve AI siege terminal services");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            var siegeEvent = settlement.SiegeEvent;
            var leader = siegeEvent?.BesiegerCamp?.LeaderParty;
            if (siegeEvent == null || leader == null)
            {
                return Failed($"{settlement.Name} has no active siege leader");
            }

            var decision = terminalPolicy.ResolveFoodProblem(
                new AiSiegeTerminalTransitionState(leader, siegeEvent));
            return Succeeded($"Simulated starvation terminal policy at {settlement.Name} ({settlement.StringId}): {decision}");

        }
    }

    // coop.debug.siege.list
    /// <summary>
    /// Lists the active sieges with their preparation progress and deployed engine counts.
    /// </summary>
    /// <param name="args">no args</param>
    /// <returns>Result of the operation as a string</returns>
    public sealed class ListSiegesCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.siege";

        public string Name => "list";

        public string Description => "Lists the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            var siegeEvents = SiegeContainerLookup.ActiveSieges().ToList();
            if (siegeEvents.Count == 0)
            {
                return Failed("No active sieges");
            }

            var sb = new StringBuilder();
            foreach (var siegeEvent in siegeEvents)
            {
                var camp = siegeEvent.BesiegerCamp;
                sb.AppendLine($"{siegeEvent.BesiegedSettlement?.Name} ({siegeEvent.BesiegedSettlement?.StringId}): " +
                    $"leader={camp?.LeaderParty?.Name} preparation={camp?.SiegeEngines?.SiegePreparations?.Progress:0.00} " +
                    $"attackerEngines={camp?.SiegeEngines?.DeployedSiegeEngines?.Count ?? 0} " +
                    $"defenderEngines={siegeEvent.BesiegedSettlement?.SiegeEngines?.DeployedSiegeEngines?.Count ?? 0} " +
                    $"strategy={camp?.SiegeStrategy?.Name}");
            }

            return Succeeded(sb.ToString());

        }
    }

    /// <summary>
    /// Reports whether a settlement's replicated siege graph is ready for map visuals. Read-only.
    /// </summary>
    public sealed class GraphStateCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public GraphStateCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "graph";

        public string Description => "Runs the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            var siegeEvent = settlement.SiegeEvent;
            if (siegeEvent == null)
            {
                var cleanResult = JsonConvert.SerializeObject(new
                {
                    success = true,
                    settlementId = settlement.StringId,
                    siege = false,
                    graphComplete = false,
                });
                return Succeeded($"{settlement.Name} ({settlement.StringId}): siege=False graphComplete=False" +
                    Environment.NewLine + "LIVE_TEST_JSON=" + cleanResult);
            }

            var camp = siegeEvent.BesiegerCamp;
            bool graphComplete = SiegeContainerLookup.IsGraphComplete(siegeEvent);
            var structuredResult = JsonConvert.SerializeObject(new
            {
                success = true,
                settlementId = settlement.StringId,
                siege = true,
                campPresent = camp != null,
                leaderPresent = camp?.LeaderParty != null,
                attackerContainerPresent = camp?.SiegeEngines != null,
                defenderContainerPresent = settlement.SiegeEngines != null,
                graphComplete,
            });
            return Succeeded($"{settlement.Name} ({settlement.StringId}): siege=True " +
                $"camp={camp != null} leader={camp?.LeaderParty != null} " +
                $"attackerContainer={camp?.SiegeEngines != null} " +
                $"defenderContainer={settlement.SiegeEngines != null} " +
                $"graphComplete={graphComplete}" + Environment.NewLine +
                "LIVE_TEST_JSON=" + structuredResult);

        }
    }

    /// <summary>
    /// Centers the client campaign camera on a settlement for visual inspection.
    /// </summary>
    public sealed class FocusSettlementCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public FocusSettlementCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "focus";

        public string Description => "Focuses the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsServer)
            {
                return Failed("This command can only be used by a client");
            }


            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            if (MapScreen.Instance == null)
            {
                return Failed("The campaign map screen is not active");
            }

            MapScreen.Instance.FastMoveCameraToPosition(settlement.Position);
            return Succeeded($"Centered the campaign camera on {settlement.Name} ({settlement.StringId})");

        }
    }

    // coop.debug.siege.dump_party <heroNameOrPartyId|main>
    /// <summary>
    /// Dumps a party's siege-relevant state — CurrentSettlement, BesiegerCamp, BesiegedSettlement, Position —
    /// with its co-op registry id. Read-only; run on the SERVER and BOTH clients right after a siege capture and
    /// compare the co-besieger's party. A CurrentSettlement set on the server/host but null on the co-besieger's
    /// own client (party still at the camp Position, its BesiegerCamp maybe uncleared) pinpoints why it is left
    /// outside. Resolve by "main" (that client's own party), a party name or id, or a hero name or id.
    /// </summary>
    /// <param name="args">first arg: heroName | main | partyId</param>
    /// <returns>Result of the operation as a string</returns>
    public sealed class DumpPartyCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public DumpPartyCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "dump_party";

        public string Description => "Dumps party for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("heroNameOrPartyId", "Party or hero name or id, or main; quote names containing spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager))
            {
                return Failed("Unable to resolve ObjectManager");
            }

            string arg = args[0];
            MobileParty party;
            if (arg.Equals("main", StringComparison.OrdinalIgnoreCase))
            {
                party = MobileParty.MainParty;
            }
            else if (!resolver.TryResolveMobileParty(arg, out party, out var partyError))
            {
                if (!resolver.TryResolveHero(arg, out var hero, out var heroError))
                {
                    // An ambiguous hero name is more useful than the party miss.
                    return Failed(resolver.IsAmbiguous(heroError) ? heroError : partyError);
                }

                party = hero.PartyBelongedTo;
            }

            if (party == null)
            {
                return Failed($"No party found for '{arg}' (use \"main\", a party name or id, or a leader-hero name or id)");
            }

            var settlement = party.CurrentSettlement ?? party.BesiegedSettlement;

            var sb = new StringBuilder();
            sb.AppendLine($"[{(ModInformation.IsServer ? "SERVER" : "CLIENT")}] siege state: {party.Name} ({party.StringId}) coopId={IdOf(objectManager, party)}");
            sb.AppendLine($"  Leader: {party.LeaderHero?.Name?.ToString() ?? "null"}  IsActive: {party.IsActive}");
            var pos = party.GetPosition2D;
            sb.AppendLine($"  Position2D: {pos.x:0.00}, {pos.y:0.00}  IsOnLand: {party.Position.IsOnLand}");
            sb.AppendLine($"  CurrentSettlement: {Describe(party.CurrentSettlement)}");
            sb.AppendLine($"  BesiegerCamp: {(party.BesiegerCamp != null ? "present" : "null")}");
            sb.AppendLine($"  BesiegedSettlement: {Describe(party.BesiegedSettlement)}");
            sb.AppendLine($"  MapEvent: {party.MapEvent?.EventType.ToString() ?? "null"}  ShortTermBehavior: {party.ShortTermBehavior}");

            if (settlement != null)
            {
                sb.AppendLine($"  -- {settlement.Name} ({settlement.StringId}): owner={settlement.OwnerClan?.Name?.ToString() ?? "null"} " +
                    $"underSiege={settlement.IsUnderSiege} siegeEvent={(settlement.SiegeEvent != null ? "active" : "null")}");
            }

            return Succeeded(sb.ToString());

        }
    }

    // coop.debug.siege.dump_engines
    /// <summary>
    /// Dumps every active siege's engines with their co-op registry id, hitpoints, progress and aim.
    /// Read-only; run on BOTH the server and a client and compare. Matching ids with matching hitpoints
    /// means the sync works (a stale on-screen value is then a UI-refresh bug); a differing or UNREGISTERED
    /// id on the client means it is rendering a local duplicate the server's hitpoint/aim updates never reach.
    /// </summary>
    /// <param name="args">no args</param>
    /// <returns>Result of the operation as a string</returns>
    public sealed class DumpEnginesCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.siege";

        public string Name => "dump_engines";

        public string Description => "Dumps engines for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager))
            {
                return Failed("Unable to resolve ObjectManager");
            }

            var siegeEvents = SiegeContainerLookup.ActiveSieges().ToList();
            if (siegeEvents.Count == 0)
            {
                return Failed("No active sieges");
            }

            var sb = new StringBuilder();
            sb.AppendLine($"[{(ModInformation.IsServer ? "SERVER" : "CLIENT")}] siege engines:");

            foreach (var siegeEvent in siegeEvents)
            {
                sb.AppendLine($"Siege of {siegeEvent.BesiegedSettlement?.StringId} (SiegeEvent {IdOf(objectManager, siegeEvent)})");
                DumpSide(sb, objectManager, "ATTACKER", siegeEvent.BesiegerCamp?.SiegeEngines);
                DumpSide(sb, objectManager, "DEFENDER", siegeEvent.BesiegedSettlement?.SiegeEngines);
            }

            var dump = sb.ToString();
            // Into the Coop log too, so the machines' dumps can be compared from their log files.
            Logger.Information("[EngineDump]\n{Dump}", dump);
            return Succeeded(dump);

        }
    }

    private static void DumpSide(StringBuilder sb, IObjectManager objectManager, string label, SiegeEnginesContainer container)
    {
        if (container == null)
        {
            sb.AppendLine($"  {label}: no container");
            return;
        }

        DumpEngine(sb, objectManager, $"  {label} prep    ", container.SiegePreparations);
        foreach (var engine in container.DeployedSiegeEngines)
        {
            DumpEngine(sb, objectManager, $"  {label} deployed", engine);
        }
        foreach (var engine in container.ReservedSiegeEngines)
        {
            DumpEngine(sb, objectManager, $"  {label} reserve ", engine);
        }
    }

    private static void DumpEngine(StringBuilder sb, IObjectManager objectManager, string slot, SiegeEngineConstructionProgress engine)
    {
        if (engine == null) return;

        var ranged = engine.RangedSiegeEngine;
        var aim = ranged != null ? $"{ranged.CurrentTargetType}[{ranged.CurrentTargetIndex}]" : "none";
        sb.AppendLine($"{slot}: type={engine.SiegeEngine?.StringId} id={IdOf(objectManager, engine)} " +
            $"hp={engine.Hitpoints:0}/{engine.MaxHitPoints:0} prog={engine.Progress:0.00} redeploy={engine.RedeploymentProgress:0.00} aim={aim}");
    }

    private static string IdOf(IObjectManager objectManager, object obj)
    {
        return obj != null && objectManager.TryGetId(obj, out var id) ? id : "UNREGISTERED";
    }

    private static string Describe(Settlement settlement)
        => settlement != null ? $"{settlement.Name} ({settlement.StringId})" : "null";

    // coop.debug.siege.dump_machines
    /// <summary>
    /// Dumps the siege weapons and deployment points of the current mission — the exact flags the use
    /// prompt and the AI read — sorted so two clients' dumps diff line by line, and written to the Coop
    /// log for post-run comparison. Pass "all" to include every usable machine. Read-only.
    /// </summary>
    public sealed class DumpMachinesCoopCommand : ICoopCommand
    {
        private readonly ISiegeMachineAuthorityRegistry authority;

        /// <summary>Takes the siege authority the dump reports per machine.</summary>
        public DumpMachinesCoopCommand(ISiegeMachineAuthorityRegistry authority)
        {
            this.authority = authority;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "dump_machines";

        public string Description => "Dumps machines for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("includeAll", "The include all.", isRequired: false),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            var mission = TaleWorlds.MountAndBlade.Mission.Current;
            if (mission == null)
            {
                return Failed("No mission is running");
            }

            bool includeAll = args.Count > 0 && args[0] == "all";
            var lines = new List<string>();
            foreach (var missionObject in mission.MissionObjects)
            {
                if (missionObject is TaleWorlds.MountAndBlade.UsableMachine machine
                    && (includeAll || machine is TaleWorlds.MountAndBlade.SiegeWeapon))
                {
                    int deactivatedPoints = 0, usedPoints = 0;
                    foreach (var point in machine.StandingPoints)
                    {
                        if (point.IsDeactivated) deactivatedPoints++;
                        if (point.UserAgent != null) usedPoints++;
                    }

                    lines.Add($"machine {machine.Id.Id:D5} {machine.GetType().Name,-16}" +
                        $" disabled={(machine.IsDisabled ? 1 : 0)} visible={(machine.GameEntity.IsVisibleIncludeParents() ? 1 : 0)}" +
                        $" deactivated={(machine.IsDeactivated ? 1 : 0)} aiOff={(machine.IsDisabledForAI ? 1 : 0)}" +
                        $" simLocal={(authority.IsMachineSimulatedLocally(machine.Id.Id) ? 1 : 0)}" +
                        $" pts={machine.StandingPoints.Count} ptsOff={deactivatedPoints} ptsUsed={usedPoints}" +
                        DescribeMissionMachineState(machine));
                }
                else if (missionObject is TaleWorlds.MountAndBlade.DeploymentPoint deploymentPoint)
                {
                    var variants = deploymentPoint._weapons?
                        .Where(weapon => weapon != null)
                        .ToArray() ?? Array.Empty<TaleWorlds.MountAndBlade.SynchedMissionObject>();
                    var deployedWeapon = deploymentPoint.DeployedWeapon;
                    var deployedWeaponType = deployedWeapon == null
                        ? "none"
                        : TaleWorlds.MountAndBlade.Missions.MissionSiegeWeaponsController.GetWeaponType(deployedWeapon)?.Name
                            ?? deployedWeapon.GetType().Name;
                    lines.Add($"point   {deploymentPoint.Id.Id:D5} {deploymentPoint.Side,-16}" +
                        $" disabled={(deploymentPoint.IsDisabled ? 1 : 0)} deployed={(deploymentPoint.IsDeployed ? 1 : 0)}" +
                        $" weapon={deployedWeaponType}" +
                        $" weaponId={(deployedWeapon != null ? deployedWeapon.Id.Id.ToString("D5") : "none")}" +
                        $" weaponVisible={(deployedWeapon?.GameEntity.IsVisibleIncludeParents() == true ? 1 : 0)}" +
                        $" variants={variants.Length} variantsVisible={variants.Count(weapon => weapon.GameEntity.IsVisibleIncludeParents())}");
                }
            }

            lines.Sort(StringComparer.Ordinal);
            lines.Insert(0, $"siege={mission.IsSiegeBattle} authority={authority.IsLocalAuthority} known={authority.IsAuthorityKnown} entries={lines.Count}");

            var dump = string.Join(Environment.NewLine, lines);
            Logger.Information("[MachineDump]\n{Dump}", dump);
            return Succeeded(dump);

        }
    }

    private static string DescribeMissionMachineState(TaleWorlds.MountAndBlade.UsableMachine machine)
    {
        if (!(machine is TaleWorlds.MountAndBlade.SiegeLadder ladder))
        {
            return string.Empty;
        }

        int animationIndex = ladder._ladderSkeleton.GetAnimationIndexAtChannel(0);
        float animationProgress = animationIndex >= 0
            ? ladder._ladderSkeleton.GetAnimationParameterAtChannel(0)
            : 0f;

        return $" ladderState={ladder.State} ladderAnimation={ladder._animationState}" +
            $" ladderAnimationIndex={animationIndex} ladderProgress={animationProgress:0.000}";
    }
}

[HarmonyPatch(typeof(Hero), nameof(Hero.CanDie))]
internal static class PrisonerPromptFixtureHeroDeathPatch
{
    [HarmonyPrefix]
    private static bool Prefix(
        Hero __instance,
        KillCharacterAction.KillCharacterActionDetail causeOfDeath,
        ref bool __result)
    {
        if (causeOfDeath != KillCharacterAction.KillCharacterActionDetail.DiedInBattle ||
            !SiegeDebugCommand.IsPrisonerPromptFixtureHero(__instance))
            return true;

        __result = false;
        return false;
    }
}
