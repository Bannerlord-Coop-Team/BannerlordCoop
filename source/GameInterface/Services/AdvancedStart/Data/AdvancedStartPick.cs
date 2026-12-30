namespace GameInterface.Services.AdvancedStart.Data;

/// <summary>What the server gives a joining player from the starting options they sent.</summary>
internal sealed class AdvancedStartPick
{
    /// <summary>The start to run, or null when the hero keeps the default start.</summary>
    public readonly IAdvancedStartType StartType;
    /// <summary>The kingdom picked for a kingdom start. Other starts ignore it.</summary>
    public readonly string KingdomId;
    /// <summary>The modifiers to run after the start, each with its picked value capped at the host's limit.</summary>
    public readonly (IAdvancedStartModifier Modifier, int Value)[] Modifiers;
    /// <summary>The hero gets the start the player picked. False when it was refused and they keep the default start.</summary>
    public readonly bool StartApplies;

    public AdvancedStartPick(IAdvancedStartType startType, string kingdomId,
        (IAdvancedStartModifier Modifier, int Value)[] modifiers, bool startApplies)
    {
        StartType = startType;
        KingdomId = kingdomId;
        Modifiers = modifiers;
        StartApplies = startApplies;
    }
}
