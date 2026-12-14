using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.BattleWreckages.Data;

public enum WreckageEncounterStartResult
{
    NotStarted,
    Started,
    Resumed,
    Denied,
}

/// <summary>
/// How a start request went, with the investigation time the client loads when the encounter started or resumed
/// </summary>
public class WreckageEncounterStart
{
    private WreckageEncounterStart(WreckageEncounterStartResult result, CampaignTime requiredInvestigationDuration)
    {
        Result = result;
        RequiredInvestigationDuration = requiredInvestigationDuration;
    }

    public WreckageEncounterStartResult Result { get; }
    // Zero unless the encounter started or resumed
    public CampaignTime RequiredInvestigationDuration { get; }

    public static WreckageEncounterStart NotStarted()
    {
        return new WreckageEncounterStart(WreckageEncounterStartResult.NotStarted, CampaignTime.Zero);
    }

    public static WreckageEncounterStart Denied()
    {
        return new WreckageEncounterStart(WreckageEncounterStartResult.Denied, CampaignTime.Zero);
    }

    public static WreckageEncounterStart Started(CampaignTime requiredInvestigationDuration)
    {
        return new WreckageEncounterStart(WreckageEncounterStartResult.Started, requiredInvestigationDuration);
    }

    public static WreckageEncounterStart Resumed(CampaignTime requiredInvestigationDuration)
    {
        return new WreckageEncounterStart(WreckageEncounterStartResult.Resumed, requiredInvestigationDuration);
    }
}
