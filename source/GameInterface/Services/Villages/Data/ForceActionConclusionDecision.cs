namespace GameInterface.Services.Villages.Data;

/// <summary>Decision for whether an undefended village force-action Continue should conclude, return to encounter, or be ignored.</summary>
public enum ForceActionConclusionDecision
{
    Ignore,
    ReturnToEncounter,
    Conclude
}
