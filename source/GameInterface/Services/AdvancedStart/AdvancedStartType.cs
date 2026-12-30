using GameInterface.Configuration;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;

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

/// <summary>A start type run by <typeparamref name="TBehavior"/>, the game's own campaign behavior for it.</summary>
public sealed class AdvancedStartType<TBehavior> : IAdvancedStartType where TBehavior : CampaignBehaviorBase
{
    private readonly Func<AdvancedStartConfigData, bool?> isEnabled;
    private readonly Action<TBehavior, string> run;
    private readonly bool needsFreeWanderer;

    public AdvancedStartType(string id, bool changesWorld, bool needsKingdom,
        Func<AdvancedStartConfigData, bool?> isEnabled, Action<TBehavior, string> run, bool needsFreeWanderer = false)
    {
        Id = id;
        ChangesWorld = changesWorld;
        NeedsKingdom = needsKingdom;
        this.isEnabled = isEnabled;
        this.run = run;
        this.needsFreeWanderer = needsFreeWanderer;
    }

    public string Id { get; }
    public bool ChangesWorld { get; }
    public bool NeedsKingdom { get; }

    // A missing key offers it.
    public bool IsOffered(AdvancedStartConfigData config) => isEnabled(config) != false;

    // A start with a caravan picks its leader from the companions it just handed out, and throws when earlier joiners'
    // starts left no free wanderer to hand out.
    public bool CanRunInWorld() =>
        !needsFreeWanderer ||
        Hero.AllAliveHeroes.Any(candidate => candidate.IsWanderer && candidate.IsActive && candidate.CompanionOf == null);

    public void Run(Hero hero, string kingdomId)
    {
        var behavior = Campaign.Current.GetCampaignBehavior<TBehavior>();
        if (behavior == null)
            throw new InvalidOperationException($"No {typeof(TBehavior).Name} to run start type {Id}");

        run(behavior, kingdomId);
    }
}
