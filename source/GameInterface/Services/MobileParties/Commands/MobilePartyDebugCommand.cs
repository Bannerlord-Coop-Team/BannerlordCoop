using Common.Commands;
using Common;
using Common.Logging;
using GameInterface.Services.MobileParties.Audit;
using GameInterface.Services.MobileParties.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Utils.Commands;
using Helpers;
using Newtonsoft.Json;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
namespace GameInterface.Services.MobileParties.Commands;

internal class MobilePartyDebugCommand
{
    private static CoopCommandResult Succeeded(string output) =>
        new CoopCommandResult(true, output);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

    private static readonly ILogger Logger = LogManager.GetLogger<MobilePartyDebugCommand>();

    public sealed class SetDisorganizedCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public SetDisorganizedCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.mobileparty";
        public string Name => "set_disorganized";
        public string Description => "Calls the authoritative disorganization action for a registered party.";
        public CoopCommandSide Side => CoopCommandSide.Server;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("partyId", "Party name or id; quote names with spaces."),
            new ExpectedArgs("value", "True or false."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsClient) return Failed("Command can only be run on the server.");
            if (args.Count != 2 || !bool.TryParse(args[1], out var value))
                return Failed("Expected a party name or id and true or false.");
            if (!resolver.TryResolveMobileParty(args[0], out var party, out var error))
                return Failed(error);

            party.SetDisorganized(value);
            var partyId = resolver.DisplayId(party);
            return Succeeded($"PartyId={partyId} IsDisorganized={party.IsDisorganized}");
        }
    }

    public sealed class DisorganizationCacheCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public DisorganizationCacheCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.mobileparty";
        public string Name => "disorganization_cache";
        public string Description => "Inspects party speed cache versions, optionally evaluating the local speed cache.";
        public CoopCommandSide Side => CoopCommandSide.Both;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("partyId", "Party name or id; quote names with spaces."),
            new ExpectedArgs("evaluate", "True to evaluate the local speed cache; false only observes."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (args.Count != 2 || !bool.TryParse(args[1], out var evaluate))
                return Failed("Expected a party name or id and true or false.");
            if (!resolver.TryResolveMobileParty(args[0], out var party, out var error))
                return Failed(error);

            var partyId = resolver.DisplayId(party);
            int beforeVersion = party.VersionNo;
            int beforeDerivedVersion = party.GetVersionNoForBaseSpeedCalculation();
            int beforeCacheVersion = party._partyPureSpeedLastCheckVersion;
            if (evaluate) party.CalculateSpeedForPartyUnified();
            return Succeeded(FormattableString.Invariant(
                $"PartyId={partyId} StringId={party.StringId} IsDisorganized={party.IsDisorganized} ExpiryDays={party._disorganizedUntilTime.ToDays:R} Evaluate={evaluate} BeforeVersion={beforeVersion} BeforeDerivedVersion={beforeDerivedVersion} BeforeCacheVersion={beforeCacheVersion} Version={party.VersionNo} DerivedVersion={party.GetVersionNoForBaseSpeedCalculation()} CacheVersion={party._partyPureSpeedLastCheckVersion} BaseSpeed={party.LastCalculatedBaseSpeed:R} Speed={party._lastCalculatedSpeed:R}"));
        }
    }

    public sealed class InfoCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;
        private readonly IObjectManager objectManager;

        public InfoCoopCommand(ICommandObjectResolver resolver, IObjectManager objectManager)
        {
            this.resolver = resolver;
            this.objectManager = objectManager;
        }

        public string Prefix => "coop.debug.mobileparty";

        public string Name => "info";

        public string Description => "Shows the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("partyStringId", "Party name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!resolver.TryResolveMobileParty(args[0], out var mobileParty, out var error))
                return Failed(error);

            var stringBuilder = new StringBuilder();
            stringBuilder.AppendLine($"MobileParty info for: {SafeToString(mobileParty)}");
            stringBuilder.AppendLine($"StringID: {SafeToString(mobileParty.StringId)}");
            stringBuilder.AppendLine($"Name: {SafeToString(mobileParty.Name)}");
            stringBuilder.AppendLine($"Morale: {mobileParty.Morale}");
            stringBuilder.AppendLine($"RecentEventsMorale: {mobileParty.RecentEventsMorale}");
            stringBuilder.AppendLine($"HasUnpaidWages: {mobileParty.HasUnpaidWages}");
            stringBuilder.AppendLine();

            stringBuilder.AppendLine("Fields:");
            AppendFields(stringBuilder, mobileParty);

            var partyResult = stringBuilder.ToString();

            stringBuilder = new StringBuilder();

            AppendFields(stringBuilder, mobileParty.Party);

            var partyBaseResults = stringBuilder.ToString();

            Logger.Debug("{Party}, {PartyBase}", partyResult, partyBaseResults);

            string GetId(object value) => value == null ? null
                : objectManager.TryGetId(value, out var id) ? id : "unregistered";
            var state = JsonConvert.SerializeObject(new
            {
                authoritative = ModInformation.IsServer,
                partyId = GetId(mobileParty),
                partyStringId = mobileParty.StringId,
                name = mobileParty.Name?.ToString(),
                active = mobileParty.IsActive,
                heroId = GetId(mobileParty.LeaderHero),
                armyId = GetId(mobileParty.Army),
                attachedToId = GetId(mobileParty.AttachedTo),
                attachedPartyIds = mobileParty.AttachedParties.Select(GetId).ToArray(),
                mapEventId = GetId(mobileParty.MapEvent),
                mapEventSidePresent = mobileParty.Party.MapEventSide != null,
                missionSide = mobileParty.Party.MapEventSide?.MissionSide.ToString(),
                defaultBehavior = mobileParty.DefaultBehavior.ToString(),
                targetPartyId = GetId(mobileParty.TargetParty),
                targetSettlementId = GetId(mobileParty.TargetSettlement),
                desiredAiNavigationType = mobileParty.DesiredAiNavigationType.ToString(),
                partyMoveMode = mobileParty.PartyMoveMode.ToString(),
                moveTargetPartyId = GetId(mobileParty.MoveTargetParty),
                shortTermBehavior = mobileParty.ShortTermBehavior.ToString(),
                shortTermTargetPartyId = GetId(mobileParty.ShortTermTargetParty),
                isCurrentlyAtSea = mobileParty.IsCurrentlyAtSea,
            });
            return Succeeded($"{partyResult}\n{partyBaseResults}\nLIVE_TEST_JSON={state}");

        }
    }

    // coop.debug.mobileparty.component_info <party name or id>
    // Dumps the party's _partyComponent fields (LordPartyComponent/Caravan/Garrison/etc.), which the plain
    // info cheat does NOT show (it dumps MobileParty + PartyBase only). e.g. LordPartyComponent._wagePaymentLimit.
    public sealed class ComponentInfoCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public ComponentInfoCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => "coop.debug.mobileparty";

        public string Name => "component_info";

        public string Description => "Runs info for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("partyStringId", "Party name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!resolver.TryResolveMobileParty(args[0], out var mobileParty, out var error))
                return Failed(error);

            var stringBuilder = new StringBuilder();
            stringBuilder.AppendLine($"PartyComponent ({mobileParty.PartyComponent?.GetType().Name ?? "null"}) for: {SafeToString(mobileParty.Name)}");
            AppendFields(stringBuilder, mobileParty.PartyComponent);
            return Succeeded(stringBuilder.ToString());

        }
    }

    // coop.debug.mobileparty.attachment_ids <party name or id>
    // Prints the network ObjectManager id THIS machine holds for a party and each of its non-MBObjectBase
    // attachments. Run on the server and on each client and compare: a party the client got via live create
    // matches the server's runtime "Created_N"/concrete-type ids, while a party re-derived at join carries
    // "{Type}_{StringId}" ids that never reconcile with the server's, so its synced updates fail to resolve.
    public sealed class AttachmentIdsCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public AttachmentIdsCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => "coop.debug.mobileparty";

        public string Name => "attachment_ids";

        public string Description => "Runs ids for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("partyStringId", "Party name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!resolver.TryResolveMobileParty(args[0], out var mobileParty, out var error))
                return Failed(error);

            if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager))
            {
                return Failed("Unable to resolve ObjectManager");
            }

            var party = mobileParty.Party;

            var sb = new StringBuilder();
            sb.AppendLine($"Attachment ids on {(ModInformation.IsServer ? "SERVER" : "CLIENT")} for {SafeToString(mobileParty.Name)} (StringId {mobileParty.StringId}):");
            AppendAttachmentId(sb, objectManager, "MobileParty", mobileParty);
            AppendAttachmentId(sb, objectManager, "PartyBase", party);
            AppendAttachmentId(sb, objectManager, "MemberRoster", party?.MemberRoster);
            AppendAttachmentId(sb, objectManager, "PrisonRoster", party?.PrisonRoster);
            AppendAttachmentId(sb, objectManager, "ItemRoster", party?.ItemRoster);
            AppendAttachmentId(sb, objectManager, "PartyComponent", mobileParty.PartyComponent);

            var result = sb.ToString();
            Logger.Debug("{AttachmentIds}", result);
            return Succeeded(result);

        }
    }

    public sealed class VerifyAiAuthorityCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public VerifyAiAuthorityCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => "coop.debug.mobileparty";

        public string Name => "verify_ai_authority";

        public string Description => "Verifies ai authority for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("mobilePartyId", "Party name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsClient)
            {
                return Failed("verify_ai_authority is server-only");
            }


            if (!ContainerProvider.TryResolve<IPlayerManager>(out var playerManager))
            {
                return Failed($"Unable to get {nameof(IPlayerManager)}");
            }

            if (!resolver.TryResolveMobileParty(args[0], out var mobileParty, out var error))
            {
                return Failed(error);
            }

            if (!playerManager.Contains(mobileParty))
            {
                return Failed($"Party {mobileParty.StringId} is not registered as a player party");
            }

            var partyAi = mobileParty.Ai;
            if (partyAi == null)
            {
                return Failed($"Party {mobileParty.StringId} has no {nameof(MobilePartyAi)}");
            }

            bool previousNeedsUpdate = partyAi.DefaultBehaviorNeedsUpdate;
            bool tickWasBlocked;
            try
            {
                partyAi.DefaultBehaviorNeedsUpdate = true;
                partyAi.Tick(0f);
                tickWasBlocked = partyAi.DefaultBehaviorNeedsUpdate;
            }
            finally
            {
                partyAi.DefaultBehaviorNeedsUpdate = previousNeedsUpdate;
            }

            return Succeeded(tickWasBlocked
                ? $"Server AI tick blocked for player party {mobileParty.StringId}"
                : $"Server AI tick ran for player party {mobileParty.StringId}");

        }
    }

    private static void AppendAttachmentId(StringBuilder sb, IObjectManager objectManager, string label, object obj)
    {
        if (obj == null)
        {
            sb.AppendLine($"  {label}: <null>");
            return;
        }

        var id = objectManager.TryGetId(obj, out var foundId) ? foundId : "NOT REGISTERED on this machine";
        sb.AppendLine($"  {label} ({obj.GetType().Name}): {id}");
    }

    private static void AppendFields(StringBuilder stringBuilder, object instance)
    {
        if (instance == null)
        {
            stringBuilder.AppendLine("<null>");
            return;
        }

        var type = instance.GetType();

        foreach (var field in GetAllInstanceFields(type))
        {
            try
            {
                object value;

                try
                {
                    value = field.GetValue(instance);
                }
                catch (Exception e)
                {
                    stringBuilder.AppendLine($"{field.Name}: <failed to get value: {e.GetType().Name}: {e.Message}>");
                    continue;
                }

                var formattedName = GetFriendlyFieldName(field);
                var formattedType = GetFriendlyTypeName(field.FieldType);
                var formattedValue = SafeToString(value);

                stringBuilder.AppendLine($"{formattedName} ({formattedType}): {formattedValue}");
            }
            catch (Exception e)
            {
                stringBuilder.AppendLine($"{field.Name}: <failed to print field: {e.GetType().Name}: {e.Message}>");
            }
        }
    }

    private static IEnumerable<FieldInfo> GetAllInstanceFields(Type type)
    {
        const BindingFlags flags =
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic |
            BindingFlags.DeclaredOnly;

        var current = type;

        while (current != null && current != typeof(object))
        {
            foreach (var field in current.GetFields(flags))
            {
                yield return field;
            }

            current = current.BaseType;
        }
    }

    private static string GetFriendlyFieldName(FieldInfo field)
    {
        // Auto-property backing field:
        // <PropertyName>k__BackingField
        if (field.Name.StartsWith("<") && field.Name.Contains(">k__BackingField"))
        {
            var endIndex = field.Name.IndexOf(">k__BackingField", StringComparison.Ordinal);
            if (endIndex > 1)
            {
                var propertyName = field.Name.Substring(1, endIndex - 1);
                return $"{field.Name} backing for property '{propertyName}'";
            }
        }

        return field.Name;
    }

    private static string SafeToString(object value)
    {
        if (value == null)
            return "<null>";

        try
        {
            return value.ToString();
        }
        catch (Exception e)
        {
            return $"<ToString failed: {e.GetType().Name}: {e.Message}>";
        }
    }

    private static string GetFriendlyTypeName(Type type)
    {
        if (type == null)
            return "<null type>";

        if (!type.IsGenericType)
            return type.FullName ?? type.Name;

        var genericTypeName = type.GetGenericTypeDefinition().FullName ?? type.Name;
        var tickIndex = genericTypeName.IndexOf('`');

        if (tickIndex >= 0)
            genericTypeName = genericTypeName.Substring(0, tickIndex);

        var genericArguments = type.GetGenericArguments()
            .Select(GetFriendlyTypeName)
            .ToArray();

        return $"{genericTypeName}<{string.Join(", ", genericArguments)}>";
    }

    // coop.debug.mobileparty.createParty lord_1_1 town_V1
    public sealed class CreateNewPartyCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public CreateNewPartyCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => "coop.debug.mobileparty";

        public string Name => "create_party";

        public string Description => "Creates party for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("heroId", "Hero name or id; quote names with spaces."),
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsClient)
            {
                return Failed("Create party is only to be called on the server");
            }


            if (!resolver.TryResolveHero(args[0], out var hero, out var error))
            {
                return Failed(error);
            }

            if (!resolver.TryResolveSettlement(args[1], out var settlement, out error))
            {
                return Failed(error);
            }

            var newParty = MobilePartyHelper.SpawnLordParty(hero, settlement);

            return Succeeded($"Created new {nameof(MobileParty)} with string id: {newParty.StringId}");

        }
    }

    // coop.debug.mobileparty.spawn_test_parties [count] [settlementId]
    // Server-only. Spawns N lord parties from currently party-less lords near the settlement
    // (default Danustica, town_ES1) to exercise mid-session party creation/replication to clients.
    public sealed class SpawnTestPartiesCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public SpawnTestPartiesCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => "coop.debug.mobileparty";

        public string Name => "spawn_test_parties";

        public string Description => "Spawns test parties for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("count", "The count.", isRequired: false),
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces.", isRequired: false),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsClient)
            {
                return Failed("spawn_test_parties is server-only");
            }

            int count = 5;
            if (args.Count >= 1 && int.TryParse(args[0], out var parsed) && parsed > 0)
            {
                count = parsed;
            }

            // Spawn near a settlement (default Danustica, town_ES1 -- a common client location).
            string settlementQuery = args.Count >= 2 ? args[1] : "town_ES1";
            if (!resolver.TryResolveSettlement(settlementQuery, out var settlement, out var error))
            {
                return Failed(error);
            }

            var candidates = Hero.AllAliveHeroes
                .Where(h => h != Hero.MainHero && h.Clan != null && !h.IsPrisoner && !h.IsChild
                            && h.IsLord && h.PartyBelongedTo == null)
                .Take(count)
                .ToList();

            if (candidates.Count == 0)
            {
                return Failed("No party-less lords available to spawn");
            }

            var sb = new StringBuilder();
            int spawned = 0;
            foreach (var hero in candidates)
            {
                try
                {
                    var party = MobilePartyHelper.SpawnLordParty(hero, settlement);
                    sb.AppendLine($"Spawned {party.StringId} for {hero.Name} at {settlement.Name} ({party.MemberRoster.TotalManCount} troops)");
                    spawned++;
                }
                catch (Exception e)
                {
                    sb.AppendLine($"Failed to spawn for {hero.Name}: {e.Message}");
                }
            }

            return Succeeded($"Spawned {spawned} test parties near {settlement.Name}:\n{sb}");

        }
    }

    // coop.debug.mobileparty.destroy_party <party name or id>
    public sealed class DestroyPartyCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public DestroyPartyCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => "coop.debug.mobileparty";

        public string Name => "destroy_party";

        public string Description => "Destroys party for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("mobilePartyId", "The mobile party id."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsClient)
            {
                return Failed("Create party is only to be called on the server");
            }

            if (!resolver.TryResolveMobileParty(args[0], out var party, out var error))
            {
                return Failed(error);
            }

            // DestroyPartyAction is the destruction path synced to clients; plain
            // RemoveParty is not. A null destroyer replicates like any other.
            DestroyPartyAction.Apply(null, party);

            return Succeeded($"Destroyed {nameof(MobileParty)} with string id: {party.StringId}");

        }
    }

    // coop.debug.mobileparty.start_disband MobileParty_Player disbanding
    public sealed class StartDisbandCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public StartDisbandCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => "coop.debug.mobileparty";

        public string Name => "start_disband";

        public string Description => "Starts a native disband on a party past the player-party guard, so a rejoin or load can be checked to cancel it.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("partyId", "Party name or id; quote names with spaces."),
            new ExpectedArgs("state", "waiting (the default) leaves it in the native one-day wait, disbanding ends the wait so it is marked disbanding.", isRequired: false),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsClient) return Failed("Command can only be run on the server.");
            if (args.Count < 1 || args.Count > 2) return Failed("Expected a party name or id and optionally waiting or disbanding.");

            var state = args.Count == 2 ? args[1] : "waiting";
            if (state != "waiting" && state != "disbanding") return Failed($"Unknown state '{state}', expected waiting or disbanding.");
            if (!resolver.TryResolveMobileParty(args[0], out var party, out var error)) return Failed(error);

            var partyId = resolver.DisplayId(party);
            var disbandBehavior = Campaign.Current.GetCampaignBehavior<DisbandPartyCampaignBehavior>();
            if (disbandBehavior == null) return Failed("The campaign has no DisbandPartyCampaignBehavior.");
            if (party.IsDisbanding || disbandBehavior.IsPartyWaitingForDisband(party)) return Failed($"{partyId} is already disbanding.");

            DisbandPartyActionPatches.StartDisbandUnguarded(party);

            if (state == "disbanding" && disbandBehavior.IsPartyWaitingForDisband(party))
            {
                // Ends the one-day wait so the native hourly tick marks the party disbanding
                disbandBehavior._partiesThatWaitingToDisband[party] = CampaignTime.Zero;
                disbandBehavior.HourlyTick();
            }

            return Succeeded($"PartyId={partyId} IsDisbanding={party.IsDisbanding} WaitingForDisband={disbandBehavior.IsPartyWaitingForDisband(party)}");
        }
    }

    // coop.debug.mobileparty.destroyAllBanditParties
    public sealed class DestroyAllBanditPartiesCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mobileparty";

        public string Name => "destroy_all_bandit_parties";

        public string Description => "Destroys all bandit parties for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsClient)
            {
                return Failed("Destroy all bandit parties is only to be called on the server");
            }

            var banditParties = MobileParty.All.Where(party => party.IsBandit).ToList();

            int destroyed = 0;
            int skipped = 0;
            foreach (var banditParty in banditParties)
            {
                if (banditParty.MapEvent != null)
                {
                    skipped++;
                    continue;
                }

                // DestroyPartyAction is the destruction path synced to clients; plain
                // RemoveParty is not. A null destroyer replicates like any other, so
                // no party needs to be credited with the kill.
                DestroyPartyAction.Apply(null, banditParty);
                destroyed++;
            }

            return Succeeded($"Destroyed {destroyed} bandit parties, skipped {skipped} in active map events");

        }
    }

    public sealed class ListMobilePartiesCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mobileparty";

        public string Name => "list";

        public string Description => "Lists the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            StringBuilder stringBuilder = new StringBuilder();

            List<MobileParty> mobileParty = Campaign.Current.CampaignObjectManager.MobileParties.ToList();

            mobileParty.ForEach((party) =>
            {
                stringBuilder.Append(string.Format("ID: '{0}'\nName: '{1}'\n", party.StringId, party.Name));
            });

            return Succeeded(stringBuilder.ToString());

        }
    }

    // coop.debug.mobileparty.set_wage_limit_updated CoopParty 45
    /// <summary>
    /// Just to set unlimited wage change test
    /// </summary>
    /// <param name="args">mobile party and value</param>
    /// <returns>success message</returns>
    public sealed class SetWagePaymentLimitCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public SetWagePaymentLimitCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => "coop.debug.mobileparty";

        public string Name => "set_wage_limit_updated";

        public string Description => "Sets wage limit updated for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("partyStringId", "Party name or id; quote names with spaces."),
            new ExpectedArgs("value", "The value."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            int newValue = 0;
            try
            {
                newValue = int.Parse(args[1]);
            }
            catch (Exception e)
            {
                return Failed($"Error setting int: {e}");
            }

            if (!resolver.TryResolveMobileParty(args[0], out var mobileParty, out var error))
            {
                return Failed(error);
            }

            var obj = new ClanFinanceExpenseItemVM(mobileParty);

            obj.OnCurrentWageLimitUpdated(newValue);

            return Succeeded($"Successfully called OnCurrentWageLimitUpdated({newValue});");

        }
    }


    // coop.debug.mobileparty.set_wage_unlimited CoopParty true
    /// <summary>
    /// Just to set unlimited wage change test
    /// </summary>
    /// <param name="args">mobile party and value</param>
    /// <returns>success message</returns>
    public sealed class SetUnlimitedWageToggleCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public SetUnlimitedWageToggleCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => "coop.debug.mobileparty";

        public string Name => "set_wage_unlimited";

        public string Description => "Sets wage unlimited for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("partyStringId", "Party name or id; quote names with spaces."),
            new ExpectedArgs("value", "The value."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            bool newValue = false;
            try
            {
                newValue = bool.Parse(args[1]);
            }
            catch (Exception e)
            {
                return Failed($"Error setting bool: {e}");
            }

            if (!resolver.TryResolveMobileParty(args[0], out var mobileParty, out var error))
            {
                return Failed(error);
            }

            var obj = new ClanFinanceExpenseItemVM(mobileParty);

            obj.OnUnlimitedWageToggled(newValue);

            return Succeeded($"Successfully called OnUnlimitedWageToggled({newValue});");

        }
    }

    // coop.debug.mobileParty.audit
    public sealed class AuditPartiesCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mobileparty";

        public string Name => "audit";

        public string Description => "Audits the relevant state for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = System.Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ContainerProvider.TryResolve<MobilePartyAuditor>(out var auditor) == false)
            {
                return Failed($"Unable to get {nameof(MobilePartyAuditor)}");
            }

            return Succeeded(auditor.Audit());

        }
    }
}
