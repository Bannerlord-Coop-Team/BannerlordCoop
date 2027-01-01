using Autofac;
using Common;
using Coop.Api.Commands;
using Common.Network;
using GameInterface.Services.Clans.Extensions;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.Heroes;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Utils.Commands;
using SandBox.GauntletUI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace GameInterface.Services.GameDebug.Commands
{
    public class ClanDebugCommands
    {
        private static CoopCommandResult Succeeded(string output) =>
            new CoopCommandResult(true, output);

        private static CoopCommandResult Failed(string output) =>
            new CoopCommandResult(false, output, "command_failed");

        /// <summary>
        /// Attempts to get the ObjectManager
        /// </summary>
        /// <param name="objectManager">Resolved ObjectManager, will be null if unable to resolve</param>
        /// <returns>True if ObjectManager was resolved, otherwise False</returns>
        private static bool TryGetObjectManager(out IObjectManager objectManager)
        {
            objectManager = null;
            if (ContainerProvider.TryGetContainer(out var container) == false) return false;

            return container.TryResolve(out objectManager);
        }

            public sealed class ClanOpenCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "open";

        public string Description => "Opens the clan screen on a client.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (!ModInformation.IsClient) return Failed("Command can only be run on a client.");
                if (Game.Current?.GameStateManager == null) return Failed("The game-state manager is unavailable.");
                if (Game.Current.GameStateManager.ActiveState is ClanState) return Succeeded("CLAN_SCREEN_ALREADY_OPEN");
                if (Hero.MainHero == null || Hero.MainHero.IsDead)
                    return Failed("The local main hero is unavailable.");

                Game.Current.GameStateManager.PushState(
                    Game.Current.GameStateManager.CreateState<ClanState>(), 0);
                return Succeeded("CLAN_SCREEN_OPENED");
        }
    }

            public sealed class ClanCloseCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "close";

        public string Description => "Closes the clan screen on a client.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (!ModInformation.IsClient) return Failed("Command can only be run on a client.");
                if (!(Game.Current?.GameStateManager?.ActiveState is ClanState))
                    return Failed("No active Clan screen.");

                Game.Current.GameStateManager.PopState(0);
                return Succeeded("CLAN_SCREEN_CLOSED");
        }
    }

            public sealed class ClanScreenStateCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "screen_state";

        public string Description => "Reports clan screen state.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (!ModInformation.IsClient) return Failed("Command can only be run on a client.");

                var clanScreen = ScreenManager.TopScreen as GauntletClanScreen;
                var selectedParty = clanScreen?._dataSource?.ClanParties?.CurrentSelectedParty;
                return Succeeded($"CLAN_SCREEN_STATE active={Game.Current?.GameStateManager?.ActiveState is ClanState} " +
                    $"topScreen={clanScreen != null} dataSource={clanScreen?._dataSource != null} " +
                    $"parties={clanScreen?._dataSource?.ClanParties?._parties?.Count ?? -1} " +
                    $"partiesSelected={clanScreen?._dataSource?.IsPartiesSelected ?? false} " +
                    $"mainHero={Hero.MainHero?.StringId ?? "none"} " +
                    $"heroClan={Hero.MainHero?.Clan?.StringId ?? "none"} playerClan={Clan.PlayerClan?.StringId ?? "none"} " +
                    $"partyVm={selectedParty?.GetType().Name ?? "none"} selectedParty={selectedParty?.Party?.MobileParty?.StringId ?? "none"} " +
                    $"heroMembers={string.Join(",", selectedParty?.HeroMembers.Select(member => member.HeroObject.StringId) ?? Enumerable.Empty<string>())} " +
                    $"hasCompanion={selectedParty?.HasCompanion ?? false} " +
                    $"roles={selectedParty?.Roles.Count ?? -1} enabledRoles={selectedParty?.Roles.Count(role => role.IsEnabled) ?? -1}");
        }
    }

            public sealed class ClanSelectPartiesCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "select_parties";

        public string Description => "Selects the parties tab on the clan screen.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (!ModInformation.IsClient) return Failed("Command can only be run on a client.");

                var clanScreen = ScreenManager.TopScreen as GauntletClanScreen;
                if (clanScreen?._dataSource == null) return Failed("The Clan screen is unavailable.");

                clanScreen._dataSource.SetSelectedCategory(1);
                return Succeeded($"CLAN_PARTIES_SELECTED parties={clanScreen._dataSource.ClanParties?._parties?.Count ?? -1}");
        }
    }

            public sealed class ClanWageStateCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "wage_state";

        public string Description => "Reports clan party wage state.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The optional clan name or id; quote names with spaces.", false),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanWageStateCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (!ModInformation.IsClient) return Failed("Command can only be run on a client.");
                if (Campaign.Current?.Models?.PartyWageModel == null) return Failed("The party wage model is unavailable.");
                if (!TryGetObjectManager(out var objectManager)) return Failed("Unable to resolve ObjectManager.");

                Clan clan = Clan.PlayerClan;
                if (args.Count == 1 && !resolver.TryResolveClan(args[0], out clan, out var error))
                    return Failed(error);
                if (clan == null) return Failed("The target clan is unavailable.");

                var parties = new List<(string Type, MobileParty Party)>();
                parties.AddRange(clan.WarPartyComponents.Select(component => ("war-party", component.MobileParty)));
                parties.AddRange(clan.Heroes
                    .SelectMany(hero => hero.OwnedCaravans)
                    .Select(component => ("caravan", component.MobileParty)));
                parties.AddRange(clan.Settlements
                    .Where(settlement => settlement.Town != null)
                    .Select(settlement => ("garrison", settlement.Town.GarrisonParty)));

                var seen = new HashSet<MobileParty>();
                var output = new StringBuilder();
                foreach (var (type, party) in parties)
                {
                    if (party == null || !seen.Add(party)) continue;
                    AppendWageState(output, objectManager, type, party);
                }

                return output.Length == 0
                    ? Failed("No Clan-screen parties were found.")
                    : Succeeded(output.ToString());
        }
    }

        private static void AppendWageState(
            StringBuilder output,
            IObjectManager objectManager,
            string type,
            MobileParty party)
        {
            var issues = new List<string>();
            var roster = party.MemberRoster;
            if (roster == null)
            {
                issues.Add("member-roster-null");
            }
            else
            {
                for (int index = 0; index < roster.Count; index++)
                {
                    var element = roster.GetElementCopyAtIndex(index);
                    CharacterObject character = element.Character;
                    if (character == null)
                    {
                        issues.Add($"roster[{index}]-character-null");
                    }
                    else if (character.IsHero && character.HeroObject == null)
                    {
                        issues.Add($"roster[{index}]-hero-object-null:{character.StringId}");
                    }
                    else if (!character.IsHero && character.Culture == null)
                    {
                        issues.Add($"roster[{index}]-culture-null:{character.StringId}");
                    }
                }
            }

            Hero leader = party.LeaderHero;
            if (leader != null && leader.Clan == null) issues.Add("leader-clan-null");
            if (leader != null && leader.CharacterObject == null) issues.Add("leader-character-null");
            if (party.IsGarrison && party.CurrentSettlement == null) issues.Add("garrison-settlement-null");
            if (party.IsGarrison && party.CurrentSettlement?.Owner == null) issues.Add("garrison-owner-null");
            if (party.IsGarrison && party.CurrentSettlement?.Owner?.Culture == null) issues.Add("garrison-owner-culture-null");
            if (party.SiegeEvent != null && party.SiegeEvent.BesiegerCamp == null) issues.Add("besieger-camp-null");
            if (party.EffectiveQuartermaster != null && party.EffectiveQuartermaster.CharacterObject == null)
                issues.Add("quartermaster-character-null");

            string partyId = objectManager.TryGetId(party, out string registeredId)
                ? registeredId
                : party.StringId;
            string wage;
            try
            {
                wage = roster == null
                    ? "not-run"
                    : Campaign.Current.Models.PartyWageModel.GetTotalWage(party, roster).ResultNumber.ToString();
            }
            catch (Exception ex)
            {
                wage = $"exception:{ex.GetType().Name}";
            }

            output.AppendLine(
                $"CLAN_WAGE_STATE type={type} party={partyId} leader={leader?.StringId ?? "none"} " +
                $"roster={roster?.Count ?? -1} wage={wage} issues={(issues.Count == 0 ? "none" : string.Join(",", issues))}");
        }

            public sealed class ClanRefreshBurstCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "refresh_burst";

        public string Description => "Sends repeated party role refresh messages.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("party_id", "The mobile party name or id; quote names with spaces."),
            new ExpectedArgs("count", "A message count from 1 through 500."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanRefreshBurstCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (!ModInformation.IsServer) return Failed("Command can only be run on the server.");
                if (!int.TryParse(args[1], out var count) || count < 1 || count > 500)
                    return Failed($"Refresh count must be an integer from 1 through 500: {args[1]}.");
                if (!TryGetObjectManager(out var objectManager)) return Failed("Unable to resolve ObjectManager.");
                if (!resolver.TryResolveMobileParty(args[0], out var party, out var error))
                    return Failed(error);
                if (!objectManager.TryGetId(party, out string partyId))
                    return Failed($"Party {party.Name} has no registered id.");
                if (!ContainerProvider.TryResolve<INetwork>(out var network))
                    return Failed("Unable to resolve Network.");

                for (int i = 0; i < count; i++)
                {
                    network.SendAll(new NetworkRefreshAfterRoleAssignment(partyId));
                }

                return Succeeded($"REFRESH_BURST_SENT party={partyId} count={count}");
        }
    }

        public sealed class ClanAddHeirsCoopCommand : ICoopCommand
        {
            public string Prefix => "coop.debug.clan";

            public string Name => "add_heirs";

            public string Description => "Creates eligible heirs for a registered player clan on the server.";

            public CoopCommandSide Side => CoopCommandSide.Server;

            public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
            {
                new ExpectedArgs("clan_id", "The player clan name or id; quote names with spaces."),
                new ExpectedArgs("count", "The number of heirs to create, from 1 through 10."),
                new ExpectedArgs("parent", "Optional player hero name or id; quote names with spaces. Defaults to the clan leader.", false),
                new ExpectedArgs("female", "Optional true to create female heirs. Defaults to false.", false),
            };

            private readonly ICommandObjectResolver resolver;
            private readonly IRelativeCreator relativeCreator;

            public ClanAddHeirsCoopCommand(ICommandObjectResolver resolver, IRelativeCreator relativeCreator)
            {
                this.resolver = resolver;
                this.relativeCreator = relativeCreator;
            }

            public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
            {
                if (!CommandHelpers.IsServerOnlyCommand(out var error, "coop.debug.clan.add_heirs"))
                    return Failed(error);

                if (!int.TryParse(args[1], out int count) || count < 1 || count > 10)
                    return Failed($"Heir count must be an integer from 1 through 10: {args[1]}.");

                if (!resolver.TryResolveClan(args[0], out Clan playerClan, out error))
                    return Failed(error);

                if (!playerClan.IsPlayerClan())
                    return Failed("Targeted clan is not a player clan. Only add new heirs to player clans.");

                bool isFemale = false;
                if (args.Count == 4 && !bool.TryParse(args[3], out isFemale))
                    return Failed($"Female must be true or false: {args[3]}.");

                Hero playerHero = playerClan.Leader;
                if (args.Count >= 3)
                {
                    if (!resolver.TryResolve(args[2], playerClan.Heroes.Where(hero => hero.IsPlayerHero()), hero => hero.Name?.ToString(), out playerHero, out error))
                        return Failed(error);
                }

                var templates = isFemale
                    ? relativeCreator.GetFemaleWandererTemplates(playerHero.Culture)
                    : relativeCreator.GetLordTemplates(playerHero.Culture);

                int minimumAge = Campaign.Current.Models.AgeModel.HeroComesOfAge;
                int maximumAge = Math.Max(minimumAge, 40);
                var createdHeroes = new List<Hero>();

                for (int i = 0; i < count; i++)
                {
                    int age = MBRandom.RandomInt(minimumAge, maximumAge + 1);
                    var relative = relativeCreator.CreateRelative(playerHero, templates, age);
                    if (playerHero.IsFemale)
                    {
                        relative.Mother = playerHero;
                        relative.Father = playerHero.Spouse;
                    }
                    else
                    {
                        relative.Father = playerHero;
                        relative.Mother = playerHero.Spouse;
                    }
                    relative.ChangeState(Hero.CharacterStates.Active);
                    createdHeroes.Add(relative);
                }

                Dictionary<Hero, int> eligibleHeirs = playerClan.GetHeirApparents();
                var output = new StringBuilder();
                int eligibleCount = 0;
                foreach (var relative in createdHeroes)
                {
                    bool eligible = eligibleHeirs.TryGetValue(relative, out int selectionPoints);
                    if (eligible) eligibleCount++;

                    output.AppendLine(
                        $"HEIR hero={resolver.DisplayId(relative)} name='{relative.Name}' age={relative.Age:F0} female={relative.IsFemale} " +
                        $"relation=child eligible={eligible} points={(eligible ? selectionPoints : 0)}");
                }

                output.Insert(
                    0,
                    $"ADD_HEIRS clan={resolver.DisplayId(playerClan)} player={playerHero.StringId} " +
                    $"created={createdHeroes.Count} eligible={eligibleCount}\n");
                return Succeeded(output.ToString());
            }
        }

        // coop.debug.clan.list
        /// <summary>
        /// Lists all the clans
        /// </summary>
        /// <param name="args">actually none are being used..</param>
        /// <returns>strings of all the clans</returns>
            public sealed class ClanListCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "list";

        public string Description => "Lists campaign clans.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                StringBuilder stringBuilder = new StringBuilder();

                List<Clan> clans = Campaign.Current.CampaignObjectManager.Clans.ToList();

                clans.ForEach((clan) =>
                {
                    stringBuilder.AppendLine(string.Format("ID: '{0}' Name: '{1}'", clan.StringId, clan.Name));
                });

                return Succeeded(stringBuilder.ToString());
        }
    }

        // coop.debug.clan.field_dump <clanId>
        /// <summary>
        /// Reflection-dumps every field of a Clan so a server screenshot and a client screenshot can be
        /// compared field-for-field to confirm Clan field syncs still replicate.
        /// </summary>
            public sealed class ClanFieldDumpCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "field_dump";

        public string Description => "Dumps every field of a registered clan.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanFieldDumpCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (!resolver.TryResolveClan(args[0], out Clan clan, out var error)) return Failed(error);

                var stringBuilder = new StringBuilder();
                foreach (var field in typeof(Clan).GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance))
                {
                    stringBuilder.AppendLine($"{field.Name} = {field.GetValue(clan)}");
                }
                return Succeeded(stringBuilder.ToString());
        }
    }

        // coop.debug.clan.add_influence <clanId> <amount>   (SERVER only)
        /// <summary>
        /// Authoritatively changes a clan's influence by the given amount via ChangeClanInfluenceAction so
        /// the _influence scalar-field store replicates; verify on both sides with coop.debug.clan.info.
        /// </summary>
            public sealed class ClanAddInfluenceCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "add_influence";

        public string Description => "Adds influence to a registered clan.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
            new ExpectedArgs("amount", "The numeric influence amount."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanAddInfluenceCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (ModInformation.IsClient)
                    return Failed("Command is only available to run on the server");

                if (!resolver.TryResolveClan(args[0], out Clan clan, out var error)) return Failed(error);
                if (!float.TryParse(args[1], out float amount)) return Failed($"'{args[1]}' is not a valid number");

                ChangeClanInfluenceAction.Apply(clan, amount);
                return Succeeded($"Applied {amount} influence to '{clan.Name}'; clan is now at {clan.Influence} influence");
        }
    }

            public sealed class ClanChangeLeaderCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "change_clan_leader";

        public string Description => "Changes the leader of a registered clan.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
            new ExpectedArgs("hero_id", "The new leader hero name or id; quote names with spaces."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanChangeLeaderCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (ModInformation.IsClient)
                    return Failed("Command is only available to run on the server");

                if (!resolver.TryResolveClan(args[0], out Clan clan, out var error))
                {
                    return Failed(error);
                }

                if (!resolver.TryResolveHero(args[1], out Hero newLeader, out error))
                {
                    return Failed(error);
                }

                ChangeClanLeaderAction.ApplyWithSelectedNewLeader(clan, newLeader);

                return Succeeded(clan.Name.ToString() + " has a new leader: " + newLeader.Name.ToString());
        }
    }

            public sealed class ClanChangeKingdomCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "change_clan_kingdom";

        public string Description => "Moves a registered clan to a kingdom.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
            new ExpectedArgs("kingdom_id", "The kingdom name or id; quote names with spaces."),
            new ExpectedArgs("join", "normal, defection or mercenary."),
            new ExpectedArgs("actor_controller_id", "The registered acting player for native diplomacy callbacks."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanChangeKingdomCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (ModInformation.IsClient)
                    return Failed("Command is only available to run on the server");

                if (!TryGetObjectManager(out IObjectManager objectManager))
                {
                    return Failed("Unable to resolve ObjectManager");
                }

                if (!resolver.TryResolveClan(args[0], out Clan clan, out var error))
                {
                    return Failed(error);
                }

                if (!resolver.TryResolveKingdom(args[1], out Kingdom newKingdom, out error))
                {
                    return Failed(error);
                }

                if (args.Count < 4 ||
                    !ContainerProvider.TryResolve<IPlayerManager>(out var players) ||
                    !players.TryGetPlayer(args[3], out var player) ||
                    !objectManager.TryGetObject<Hero>(player.HeroId, out var hero) ||
                    !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party))
                    return Failed("An acting player's registered hero and party are required.");
                using (new MainHeroSubstitutionScope(hero, party))
                {
                    switch (args[2])
                    {
                        case "normal":
                            ChangeKingdomAction.ApplyByJoinToKingdom(clan, newKingdom);
                            break;
                        case "defection":
                            if (clan.Kingdom == null || clan.Kingdom == newKingdom)
                                return Failed("Defection requires a current kingdom and a different destination.");
                            ChangeKingdomAction.ApplyByJoinToKingdomByDefection(clan, clan.Kingdom, newKingdom);
                            break;
                        case "mercenary":
                            if (clan.Kingdom != null)
                                return Failed("Leave the current kingdom before joining as a mercenary.");
                            ChangeKingdomAction.ApplyByJoinFactionAsMercenary(clan, newKingdom);
                            break;
                        default:
                            return Failed("Join must be normal, defection or mercenary.");
                    }
                }

                return Succeeded(clan.Name.ToString() + " has join the kingdom : " + newKingdom.Name.ToString());
        }
    }

            public sealed class ClanDestroyCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "destroy_clan";

        public string Description => "Destroys a registered clan.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanDestroyCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (ModInformation.IsClient)
                    return Failed("Command is only available to run on the server");

                if (!resolver.TryResolveClan(args[0], out Clan clan, out var error))
                {
                    return Failed(error);
                }

                DestroyClanAction.Apply(clan);

                return Succeeded(clan.Name.ToString() + " has been destroyed");
        }
    }

            public sealed class ClanAddCompanionCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "add_companion";

        public string Description => "Adds a registered companion to a clan.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
            new ExpectedArgs("hero_id", "The companion hero name or id; quote names with spaces."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanAddCompanionCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (ModInformation.IsClient)
                    return Failed("Command is only available to run on the server");

                if (!resolver.TryResolveClan(args[0], out Clan clan, out var error))
                {
                    return Failed(error);
                }

                if (!resolver.TryResolveHero(args[1], out Hero companion, out error))
                {
                    return Failed(error);
                }

                AddCompanionAction.Apply(clan, companion);

                return Succeeded(companion.Name.ToString() + " has joined " + clan.Name.ToString());
        }
    }

            public sealed class ClanRemoveCompanionCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "remove_companion";

        public string Description => "Removes a registered companion from a clan.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("hero_id", "The companion hero name or id; quote names with spaces."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanRemoveCompanionCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (ModInformation.IsClient)
                    return Failed("Command is only available to run on the server");

                if (!resolver.TryResolveHero(args[0], out Hero companion, out var error))
                {
                    return Failed(error);
                }

                if (companion.Clan == null) return Failed("Wanderer/companion is not in a clan.");

                var clanName = companion.Clan.Name;
                RemoveCompanionAction.ApplyByFire(companion.Clan, companion);

                return Succeeded(companion.Name.ToString() + " has left " + clanName.ToString());
        }
    }

            public sealed class ClanAddRenownCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "add_renown";

        public string Description => "Adds renown to a registered clan.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
            new ExpectedArgs("renown", "The integer renown amount."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanAddRenownCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (ModInformation.IsClient)
                    return Failed("Command is only available to run on the server");

                string renownStr = args[1];

                if (!resolver.TryResolveClan(args[0], out Clan clan, out var error))
                {
                    return Failed(error);
                }

                if (!int.TryParse(renownStr, out int renown))
                {
                    return Failed($"Argument2: Renown {renownStr} is not a valid integer value.");
                }

                clan.AddRenown(renown);

                return Succeeded(clan.Name.ToString() + " given renown");
        }
    }

    /// <summary>Sets a clan's tier, up or down, by moving its renown to that tier's minimum.</summary>
    public sealed class ClanSetTierCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "set_tier";

        public string Description => "Raises or lowers a clan to a tier and sets its renown to that tier's minimum.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
            new ExpectedArgs("tier", "The whole-number clan tier to set."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanSetTierCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        /// <summary>Validates the clan and tier, then applies the tier through the synced renown methods.</summary>
        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!resolver.TryResolveClan(args[0], out Clan clan, out var error)) return Failed(error);

            var tierModel = Campaign.Current.Models.ClanTierModel;
            if (!int.TryParse(args[1], out int tier) || tier < tierModel.MinClanTier || tier > tierModel.MaxClanTier)
            {
                return Failed($"Tier must be a whole number from {tierModel.MinClanTier} to {tierModel.MaxClanTier}.");
            }

            // AddRenown ignores negative amounts and never lowers the tier, so start again from zero.
            clan.ResetClanRenown();
            clan.AddRenown(tierModel.GetRequiredRenownForTier(tier), shouldNotify: false);

            return Succeeded($"{clan.Name} is now tier {clan.Tier} with {clan.Renown} renown");
        }
    }

        // coop.debug.clan.economy
        /// <summary>
        /// Read-only: prints a clan's battle-economy values (renown, influence, leader-party morale, and
        /// total troop xp). Run it on the host and on a client with the same clan id to compare the two.
        /// </summary>
            public sealed class ClanEconomyCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "economy";

        public string Description => "Reports battle-economy values for a clan.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id_or_name", "The optional clan name or id. Quote multi-word names.", false),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanEconomyCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                Clan clan;
                if (args.Count >= 1)
                {
                    // Quote a multi-word display name so it arrives as one command argument.
                    if (!resolver.TryResolveClan(args[0], out clan, out var error))
                    {
                        return Failed(error);
                    }
                }
                else
                {
                    // No argument: use this instance's main hero clan (works on a client). The host has no main
                    // hero, so pass the clan id or name printed by a client's output.
                    clan = Hero.MainHero?.Clan;
                    if (clan == null)
                    {
                        return Failed("No main hero on this instance; pass a clan id or name: coop.debug.clan.economy <clanIdOrName>");
                    }
                }

                StringBuilder stringBuilder = new StringBuilder();
                stringBuilder.AppendLine($"Clan '{clan.Name}' ({clan.StringId})");
                stringBuilder.AppendLine($"  Renown:    {clan.Renown}");
                stringBuilder.AppendLine($"  Influence: {clan.Influence}");

                var leaderParty = clan.Leader?.PartyBelongedTo;
                if (leaderParty != null)
                {
                    int totalTroopXp = 0;
                    var roster = leaderParty.MemberRoster;
                    for (int i = 0; i < roster.Count; i++)
                    {
                        totalTroopXp += roster.GetElementXp(i);
                    }

                    stringBuilder.AppendLine($"  Leader party '{leaderParty.Name}':");
                    stringBuilder.AppendLine($"    RecentEventsMorale: {leaderParty.RecentEventsMorale}");
                    stringBuilder.AppendLine($"    Total troop xp:     {totalTroopXp}");
                }

                return Succeeded(stringBuilder.ToString());
        }
    }
        // coop.debug.clan.join_kingdom Player12 empire

            public sealed class ClanJoinKingdomCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "join_kingdom";

        public string Description => "Joins a registered clan to a kingdom.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
            new ExpectedArgs("kingdom_id", "The kingdom name or id; quote names with spaces."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanJoinKingdomCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (ModInformation.IsClient)
                    return Failed("Command is only available to run on the server");

                if (!resolver.TryResolveClan(args[0], out var clan, out var error))
                    return Failed(error);

                if (!resolver.TryResolveKingdom(args[1], out var kingdom, out error))
                    return Failed(error);

                ChangeKingdomAction.ApplyByJoinToKingdom(clan, kingdom);

                return Succeeded($"{clan.Name} joined {kingdom.Name}");
        }
    }

        // coop.debug.clan.leave_kingdom Player12

            public sealed class ClanLeaveKingdomCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "leave_kingdom";

        public string Description => "Removes a registered clan from its kingdom.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
            new ExpectedArgs("leave", "normal or rebellion."),
            new ExpectedArgs("actor_controller_id", "The registered acting player for native diplomacy callbacks."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanLeaveKingdomCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (ModInformation.IsClient)
                    return Failed("Command is only available to run on the server");

                if (!TryGetObjectManager(out IObjectManager objectManager))
                    return Failed("Unable to resolve ObjectManager");

                if (!resolver.TryResolveClan(args[0], out var clan, out var error))
                    return Failed(error);

                if (clan.Kingdom == null)
                    return Failed($"{clan.Name} does not belong to a kingdom");

                if (!ContainerProvider.TryResolve<IKingdomMembershipState>(out var kingdomMembershipState))
                    return Failed($"Unable to get {nameof(IKingdomMembershipState)}");

                Kingdom previousKingdom = clan.Kingdom;
                string kingdomName = previousKingdom.Name.ToString();
                var leave = args.Count > 1 ? args[1] : "normal";
                if (leave != "normal" && leave != "rebellion")
                    return Failed("Leave must be normal or rebellion.");
                if (leave == "rebellion" && clan.IsUnderMercenaryService)
                    return Failed("A mercenary clan must leave normally.");
                if (args.Count < 3 ||
                    !ContainerProvider.TryResolve<IPlayerManager>(out var players) ||
                    !players.TryGetPlayer(args[2], out var player) ||
                    !objectManager.TryGetObject<Hero>(player.HeroId, out var hero) ||
                    !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party))
                    return Failed("An acting player's registered hero and party are required.");
                using (new MainHeroSubstitutionScope(hero, party))
                {
                    if (leave == "rebellion")
                        ChangeKingdomAction.ApplyByLeaveWithRebellionAgainstKingdom(clan);
                    else if (clan.IsUnderMercenaryService)
                        ChangeKingdomAction.ApplyByLeaveKingdomAsMercenary(clan);
                    else
                        ChangeKingdomAction.ApplyByLeaveKingdom(clan);

                    kingdomMembershipState.MoveClanToKingdom(
                        previousKingdom,
                        kingdom: null,
                        clan: clan,
                        publishCollectionChanges: true,
                        republishExistingCollections: true);
                }

                return Succeeded($"{clan.Name} left {kingdomName}");
        }
    }

        // coop.debug.clan.membership Player12

            public sealed class ClanMembershipCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "membership";

        public string Description => "Reports kingdom membership for a clan.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanMembershipCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (!resolver.TryResolveClan(args[0], out var clan, out var error))
                    return Failed(error);

                var sb = new StringBuilder();
                sb.AppendLine($"ClanId={clan.StringId}");
                sb.AppendLine($"KingdomId={clan.Kingdom?.StringId ?? "none"}");
                sb.AppendLine($"IsUnderMercenaryService={clan.IsUnderMercenaryService}");
                sb.AppendLine($"Tier={clan.Tier}");
                sb.AppendLine($"VassalEligibleTier={Campaign.Current.Models.ClanTierModel.VassalEligibleTier}");
                sb.AppendLine($"Influence={clan.Influence}");
                return Succeeded(sb.ToString());
        }
    }

        // coop.debug.clan.give_influence Player12 500

            public sealed class ClanGiveInfluenceCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "give_influence";

        public string Description => "Gives influence to a registered clan.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
            new ExpectedArgs("amount", "The numeric influence amount."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanGiveInfluenceCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (ModInformation.IsClient)
                    return Failed("Command is only available to run on the server");

                if (!resolver.TryResolveClan(args[0], out var clan, out var error))
                    return Failed(error);

                if (!float.TryParse(args[1], out float amount))
                    return Failed($"Unable to parse {args[1]} as float");

                ChangeClanInfluenceAction.Apply(clan, amount);

                return Succeeded($"Gave {amount} influence to {clan.Name}");
        }
    }
        // coop.debug.clan.info

            public sealed class ClanInfoCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "info";

        public string Description => "Reports a curated summary for a registered clan.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanInfoCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (!resolver.TryResolveClan(args[0], out var clan, out var error))
                    return Failed(error);

                var sb = new StringBuilder();
                sb.AppendLine($"Name: {clan.Name}");
                sb.AppendLine($"StringId: {clan.StringId}");
                sb.AppendLine($"Leader: {clan.Leader?.Name.ToString() ?? "none"}");
                sb.AppendLine($"Kingdom: {clan.Kingdom?.Name.ToString() ?? "none"}");
                sb.AppendLine($"Influence: {clan.Influence}");
                sb.AppendLine($"Renown: {clan.Renown}");
                sb.AppendLine($"Tier: {clan.Tier}");
                sb.AppendLine($"IsEliminated: {clan.IsEliminated}");
                sb.AppendLine($"Members: {string.Join(", ", clan.Heroes.Select(h => h.Name))}");
                return Succeeded(sb.ToString());
        }
    }

            public sealed class ClanDailyGoldChangeCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.clan";

        public string Name => "daily_gold_change";

        public string Description => "Reports predicted daily gold changes for a clan.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("clan_id", "The clan name or id; quote names with spaces."),
        };

        private readonly ICommandObjectResolver resolver;

        public ClanDailyGoldChangeCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
                if (!resolver.TryResolveClan(args[0], out var clan, out var error))
                    return Failed(error);

                var goldChange = Campaign.Current.Models.ClanFinanceModel.CalculateClanGoldChange(clan, true, false, true);

                var sb = new StringBuilder();
                foreach (var explanation in goldChange._explainer.Lines)
                {
                    sb.AppendLine($"{explanation.Name}: {explanation.Number}");
                }
                sb.AppendLine($"Total: {goldChange.ResultNumber}");

                return Succeeded(sb.ToString());
        }
    }
    }
}
//coop.debug.clan.add_renown Player 1000
//coop.debug.clan.set_tier Player 3
// coop.debug.clan.join_kingdom Player empire
//coop.debug.clan.give_influence Player 500
