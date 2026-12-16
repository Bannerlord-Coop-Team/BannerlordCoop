using GameInterface.Configuration;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using StartOptionIds = TaleWorlds.CampaignSystem.AdvancedStartOptions.DefaultAdvancedStartOptions;

namespace GameInterface.Services.AdvancedStart;

/// <summary>
/// One start type a joining player can pick in the starting options window, listed under its item id in vanilla's
/// StartType option. Register an implementation to offer it; vanilla's default start needs none.
/// </summary>
public interface IAdvancedStartType
{
    /// <summary>The start type's item id in vanilla's StartType option.</summary>
    string Id { get; }

    /// <summary>Hands out fiefs, workshops, kingdoms or wars, so it's only offered before the campaign is first resumed.</summary>
    bool ChangesWorld { get; }

    /// <summary>Joins the kingdom picked in the KingdomId option.</summary>
    bool NeedsKingdom { get; }

    bool IsOffered(AdvancedStartConfigData config);

    /// <summary>Server, game thread: whether the world can still run this start. One that can't is left out of the policy.</summary>
    bool CanRunInWorld();

    /// <summary>Server, game thread: gives <paramref name="hero"/> the start. It runs with the hero standing in as the
    /// main hero, so vanilla start code can run unchanged.</summary>
    void Run(Hero hero, string kingdomId);
}

/// <inheritdoc cref="IAdvancedStartType"/>
public sealed class VanillaAdvancedStartType : IAdvancedStartType
{
    internal static readonly VanillaAdvancedStartType[] All =
    {
        new VanillaAdvancedStartType(StartOptionIds.StartTypeOutlawId, changesWorld: false, needsKingdom: false,
            config => config?.Outlaw, (behavior, _) => behavior.StartGameAsOutlaw()),
        new VanillaAdvancedStartType(StartOptionIds.StartTypeBeggarId, changesWorld: false, needsKingdom: false,
            config => config?.Beggar, (behavior, _) => behavior.StartGameAsBeggar()),
        new VanillaAdvancedStartType(StartOptionIds.StartTypeTraderId, changesWorld: true, needsKingdom: false,
            config => config?.Trader, (behavior, _) => behavior.StartGameAsTrader(),
            canRunInWorld: HasFreeWanderer),
        new VanillaAdvancedStartType(StartOptionIds.StartTypeMercenaryId, changesWorld: true, needsKingdom: true,
            config => config?.Mercenary, (behavior, kingdomId) => behavior.StartGameAsMercenary(kingdomId)),
        new VanillaAdvancedStartType(StartOptionIds.StartTypeVassalId, changesWorld: true, needsKingdom: true,
            config => config?.Vassal, (behavior, kingdomId) => behavior.StartGameAsVassal(kingdomId)),
        new VanillaAdvancedStartType(StartOptionIds.StartTypeKingId, changesWorld: true, needsKingdom: true,
            config => config?.King, (behavior, kingdomId) => behavior.StartGameAsRuler(kingdomId)),
    };

    private readonly Func<AdvancedStartConfigData, bool?> isEnabled;
    private readonly Action<CampaignAdvancedStartingPlayerOptionsCampaignBehavior, string> run;
    private readonly Func<bool> canRunInWorld;

    private VanillaAdvancedStartType(string id, bool changesWorld, bool needsKingdom,
        Func<AdvancedStartConfigData, bool?> isEnabled,
        Action<CampaignAdvancedStartingPlayerOptionsCampaignBehavior, string> run,
        Func<bool> canRunInWorld = null)
    {
        Id = id;
        ChangesWorld = changesWorld;
        NeedsKingdom = needsKingdom;
        this.isEnabled = isEnabled;
        this.run = run;
        this.canRunInWorld = canRunInWorld;
    }

    public string Id { get; }
    public bool ChangesWorld { get; }
    public bool NeedsKingdom { get; }

    public bool IsOffered(AdvancedStartConfigData config) => isEnabled(config) != false;

    public bool CanRunInWorld() => canRunInWorld?.Invoke() ?? true;

    // A trader-like start picks its caravan leader from the companions it just handed out, and throws when earlier
    // joiners' starts left no free wanderer to hand out.
    public static bool HasFreeWanderer() =>
        Hero.AllAliveHeroes.Any(candidate => candidate.IsWanderer && candidate.IsActive && candidate.CompanionOf == null);

    public void Run(Hero hero, string kingdomId)
    {
        var behavior = Campaign.Current.GetCampaignBehavior<CampaignAdvancedStartingPlayerOptionsCampaignBehavior>();
        if (behavior == null)
            throw new InvalidOperationException($"No {nameof(CampaignAdvancedStartingPlayerOptionsCampaignBehavior)} to run start type {Id}");

        run(behavior, kingdomId);
    }
}
