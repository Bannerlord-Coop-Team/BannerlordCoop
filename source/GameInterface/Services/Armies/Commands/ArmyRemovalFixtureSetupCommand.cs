#if DEBUG
using Common;
using Coop.Api.Commands;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.Players;
using GameInterface.Utils.Commands;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Armies.Commands;

public sealed class ArmyRemovalFixtureSetupCommand : ICoopCommand
{
    private readonly IObjectManager objectManager;
    private readonly ITimeControlInterface timeControl;
    private readonly ICommandObjectResolver resolver;
    private readonly IPlayerManager playerManager;

    public ArmyRemovalFixtureSetupCommand(IObjectManager objectManager, ITimeControlInterface timeControl, ICommandObjectResolver resolver,
        IPlayerManager playerManager)
    {
        this.objectManager = objectManager;
        this.timeControl = timeControl;
        this.resolver = resolver;
        this.playerManager = playerManager;
    }

    public string Prefix => "coop.debug.army";
    public string Name => "removal_fixture_setup";
    public string Description => "Stages an army with two clean allied lord parties in a disposable paused campaign, led by one of them or by a player.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("settlementId", "Settlement name or id, such as town_ES1 or Danustica; quote names with spaces."),
        new ExpectedArgs("controllerId", "Controller id, such as testclient, whose party leads the army with both lords attached.", isRequired: false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (timeControl.GetTimeControl() != TimeControlEnum.Pause)
            return Failed("Pause the server first.");
        if (!resolver.TryResolveSettlement(args[0], out var settlement, out var error))
            return Failed(error);
        if (settlement.MapFaction is not Kingdom kingdom)
            return Failed("The settlement must resolve to a kingdom.");

        var lords = FindIdleLords(kingdom);
        if (lords.Count != 2)
            return Failed("Need two clean registered allied lord parties. No state was changed.");

        (MobileParty Party, string Id) leader;
        List<(MobileParty Party, string Id)> members;
        if (args.Count == 2)
        {
            if (!playerManager.TryGetPlayer(args[1], out var player) ||
                !objectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty))
                return Failed($"No registered party for controller {args[1]}.");
            if (!IsIdleAlliedLord(playerParty, kingdom))
                return Failed("The player must lead an idle party of the settlement's kingdom, outside an army, battle, siege and settlement.");
            leader = (playerParty, player.MobilePartyId);
            members = lords;
            // The lords join a player leader where it stands
            foreach (var lord in lords)
                lord.Party.Position = playerParty.Position;
        }
        else
        {
            leader = lords[0];
            members = lords.Skip(1).ToList();
        }

        // Setup uses vanilla with patches live so the fixture objects retain network identities.
        kingdom.CreateArmy(leader.Party.LeaderHero, settlement, Army.ArmyTypes.Defender);
        var army = leader.Party.Army;
        if (army == null || !objectManager.TryGetId(army, out var armyId))
            return Failed("Fixture army was not registered; discard this test campaign.");
        foreach (var member in members)
        {
            member.Party.Army = army;
            army.AddPartyToMergedParties(member.Party);
        }

        var firstMember = members[0];
        return new CoopCommandResult(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
        {
            armyId, armyName = army.Name.ToString(), leaderId = leader.Id, memberId = firstMember.Id,
            memberIds = members.Select(member => member.Id).ToArray(),
            leaderName = leader.Party.Name.ToString(), memberName = firstMember.Party.Name.ToString(),
            leaderHeroName = leader.Party.LeaderHero.Name.ToString(), memberHeroName = firstMember.Party.LeaderHero.Name.ToString(),
        }));
    }

    // The first two registered AI lords of the kingdom, in StringId order, that are free to join a fixture army.
    private List<(MobileParty Party, string Id)> FindIdleLords(Kingdom kingdom)
    {
        var candidates = MobileParty.AllLordParties
            .Where(party => !party.IsPlayerParty() && IsIdleAlliedLord(party, kingdom))
            .OrderBy(party => party.StringId, StringComparer.Ordinal);
        var lords = new List<(MobileParty Party, string Id)>();
        foreach (var party in candidates)
        {
            if (objectManager.TryGetId(party, out var id))
                lords.Add((party, id));
            if (lords.Count == 2)
                break;
        }
        return lords;
    }

    // A party of the kingdom that is free to lead or join a fixture army.
    internal static bool IsIdleAlliedLord(MobileParty party, Kingdom kingdom) =>
        party.IsActive && party.MapFaction == kingdom && party.LeaderHero != null &&
        party.Army == null && party.AttachedTo == null && party.AttachedParties.Count == 0 &&
        party.MapEvent == null && party.CurrentSettlement == null && party.BesiegerCamp == null;

    private static CoopCommandResult Failed(string output) => new CoopCommandResult(false, output, "command_failed");
}

public sealed class ArmyRemovalFixtureStateCommand : ICoopCommand
{
    private readonly IObjectManager objectManager;
    private readonly ICommandObjectResolver resolver;

    public ArmyRemovalFixtureStateCommand(IObjectManager objectManager, ICommandObjectResolver resolver)
    {
        this.objectManager = objectManager;
        this.resolver = resolver;
    }

    public string Prefix => "coop.debug.army";
    public string Name => "removal_fixture_state";
    public string Description => "Inspects exact army membership and attachment identities without changing state.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("armyId", "The original registered army id, also after destruction."),
        new ExpectedArgs("leaderId", "Leader party name or id; quote names with spaces."),
        new ExpectedArgs("memberId", "Member party name or id; quote names with spaces."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (args.Count != 3)
            return new CoopCommandResult(false, "Expected army, leader and member ids.", "command_failed");
        objectManager.TryGetObject<Army>(args[0], out var army);
        var ids = new[] { args[1], args[2] };
        var resolvedParties = new List<MobileParty>();
        foreach (var id in ids)
        {
            var resolved = resolver.TryResolveMobileParty(id, out var party, out var resolveError);
            if (!resolved && resolver.IsAmbiguous(resolveError))
                return new CoopCommandResult(false, resolveError, "command_failed");
            resolvedParties.Add(party);
        }
        var parties = ids.Select((id, index) =>
        {
            var party = resolvedParties[index];
            // Echo the canonical registry id when the argument was a name, the raw argument when nothing resolved.
            if (party == null || !objectManager.TryGetId(party, out var canonicalId))
                canonicalId = id;
            return new
            {
                partyId = canonicalId, exists = party != null, partyStringId = party?.StringId,
                armyId = GetId(party?.Army), attachedToId = GetId(party?.AttachedTo),
                attachedPartyIds = party?.AttachedParties.Select(p => GetId(p)).ToArray() ?? Array.Empty<string>(),
            };
        }).ToArray();
        return new CoopCommandResult(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
        {
            authoritative = ModInformation.IsServer, armyExists = army != null,
            leaderId = GetId(army?.LeaderParty), armyPartyIds = army?.Parties.Select(p => GetId(p)).ToArray() ?? Array.Empty<string>(),
            parties,
        }));
    }

    private string GetId(object obj) => obj == null ? null : objectManager.TryGetId(obj, out var id) ? id : "unregistered";
}
#endif
