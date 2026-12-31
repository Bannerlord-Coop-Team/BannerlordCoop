#if DEBUG
using Coop.Api.Commands;
using Coop.Api.Messaging;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Utils.Commands;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace GameInterface.Services.Villages.Commands;

/// <summary>Records a player raid before Send troops and brings a defending lord into its continuation.</summary>
public sealed class ReinforceRaidFixtureCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;
    private readonly IObjectManager objects;
    private readonly ITimeControlInterface time;
    private readonly IMessageBroker broker;
    private RecordedRaid recordedRaid;

    public ReinforceRaidFixtureCommand(ICommandObjectResolver resolver, IObjectManager objects,
        ITimeControlInterface time, IMessageBroker broker)
    {
        this.resolver = resolver;
        this.objects = objects;
        this.time = time;
        this.broker = broker;
    }

    public string Prefix => "coop.debug.mapevent";
    public string Name => "reinforce_raid";
    public string Description => "Record the first raid battle, then reinforce the resumed raid on a disposable save.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } =
    {
        new ExpectedArgs("village", "Village name or id, such as village_A1_1."),
        new ExpectedArgs("action", "record before Send troops, join after the result screens."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveVillage(args[0], out var village, out var error))
            return CoopCommandResult.Fail(error);

        var raid = village.Settlement.Party.MapEvent;
        if (!raid.IsLiveRaid() || raid.MapEventSettlement != village.Settlement || raid.HasWinner)
            return CoopCommandResult.Fail($"No raid is running at {village.Settlement.StringId}.");
        if (time.GetTimeControl() != TimeControlEnum.Pause)
            return CoopCommandResult.Fail("Pause the server before recording or reinforcing a raid.");
        if (!MapEventConfig.AllowRaidAiIntervention)
            return CoopCommandResult.Fail("Enable coop.debug.mapevent.allow_raid_ai_intervention on first.");

        var raider = raid.AttackerSide.LeaderParty?.MobileParty;
        if (raider == null || raider.MapEvent != raid || !raider.IsPlayerParty() || !MapEventDebugCommands.IsOnLand(raider))
            return CoopCommandResult.Fail("Need a land raid led by a player.");
        if (!objects.TryGetId(raider, out var raiderId) || !objects.TryGetId(raid, out var eventId))
            return CoopCommandResult.Fail("The raider or raid is not registered.");
        if (village.MapFaction is not Kingdom kingdom || !FactionManager.IsAtWarAgainstFaction(raider.MapFaction, kingdom))
            return CoopCommandResult.Fail("The raider must be at war with the village's kingdom.");

        var current = new RecordedRaid
        {
            Battle = raid,
            Id = eventId,
            Village = village,
            Raider = raider,
            RaiderId = raiderId,
            Attacker = raider.MapFaction,
            Defender = kingdom,
        };
        return args[1] switch
        {
            "record" => Record(current),
            "join" => Join(current),
            _ => CoopCommandResult.Fail("Use record or join."),
        };
    }

    private CoopCommandResult Record(RecordedRaid current)
    {
        if (!current.Battle.HasDefenderTroops())
            return CoopCommandResult.Fail("Record the defended raid before the first Send troops.");

        recordedRaid = current;
        return CoopCommandResult.Ok($"firstBattle={current.Id} raider={current.RaiderId} " +
            $"attacker={current.Attacker.StringId} defender={current.Defender.StringId}");
    }

    private CoopCommandResult Join(RecordedRaid current)
    {
        if (recordedRaid == null)
            return CoopCommandResult.Fail("Record the first battle before Send troops.");
        if (recordedRaid.Village != current.Village || recordedRaid.Raider != current.Raider ||
            recordedRaid.Attacker != current.Attacker || recordedRaid.Defender != current.Defender)
            return CoopCommandResult.Fail("The village, raider or factions changed since the first battle.");

        // A finalized battle can still be addressed by id until it leaves the registry.
        var firstBattleClosed = recordedRaid.Battle.IsFinalized &&
            recordedRaid.Battle.BattleState == BattleState.AttackerVictory &&
            !objects.Contains(recordedRaid.Id);
        var raid = current.Battle;
        if (!firstBattleClosed || !raid.IsUnopposedVillageRaid())
            return CoopCommandResult.Fail("Wait for the first attacker victory, finish the result screens and resume unopposed raiding.");
        if (!TryFindDefender(raid, current.Defender, out var party, out var mobileId, out var partyId))
            return CoopCommandResult.Fail($"No free registered AI lord of {current.Defender.StringId} can defend raid {current.Id}.");

        party.Position = current.Raider.Position;
        party.SetMoveModeHold();
        party.ResetNavigationToHold();
        broker.Publish(this, new PartyBehaviorChangeAttempted(party, forcePosition: true, resetMovementToHold: true));
        StartBattleAction.Apply(party.Party, current.Raider.Party);

        // The second fight uses the continuation's event. The new defender entry distinguishes the join.
        var participant = raid.FindMapEventParty(party.Party, out var side);
        if (participant == null || side != raid.DefenderSide)
            return CoopCommandResult.Fail($"Party {mobileId} moved but did not join raid {current.Id} as a defender." +
                " The save has changed. Discard this test campaign.");
        if (!objects.TryGetId(participant, out var participantId))
            return CoopCommandResult.Fail($"Party {mobileId} joined raid {current.Id} but its MapEventParty is not registered." +
                " The save has changed. Discard this test campaign.");

        var firstId = recordedRaid.Id;
        recordedRaid = null;
        return CoopCommandResult.Ok($"firstBattle={firstId} continuation={current.Id} raider={current.RaiderId} " +
            $"reinforcement={mobileId} partyBase={partyId} secondBattle={current.Id} mapEventParty={participantId} " +
            $"healthy={party.MemberRoster.TotalHealthyCount}");
    }

    private bool TryFindDefender(MapEvent raid, Kingdom kingdom, out MobileParty party, out string mobileId, out string partyId)
    {
        var defenders = MobileParty.AllLordParties
            .Where(p => p.IsIdleAlliedLord(kingdom) && !p.IsPlayerParty() &&
                MapEventDebugCommands.IsOnLand(p) && p.MemberRoster.TotalHealthyCount > 0 &&
                raid.CanPartyJoinBattle(p.Party, BattleSideEnum.Defender))
            .OrderBy(p => p.MemberRoster.TotalHealthyCount)
            .ThenBy(p => p.StringId, System.StringComparer.Ordinal);
        foreach (var candidate in defenders)
        {
            if (!objects.TryGetId(candidate, out mobileId) || !objects.TryGetId(candidate.Party, out partyId))
                continue;

            party = candidate;
            return true;
        }

        party = null;
        mobileId = null;
        partyId = null;
        return false;
    }

    /// <summary>Identifies a raid and its factions at the time of the command.</summary>
    private sealed class RecordedRaid
    {
        public MapEvent Battle;
        public string Id;
        public Village Village;
        public MobileParty Raider;
        public string RaiderId;
        public IFaction Attacker;
        public Kingdom Defender;
    }
}
#endif
