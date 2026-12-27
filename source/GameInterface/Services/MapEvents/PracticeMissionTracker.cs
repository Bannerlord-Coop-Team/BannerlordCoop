using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents;

/// <summary>[Client] The practice battle whose mission the player is in.</summary>
public interface IPracticeMissionTracker
{
    /// <summary>The id of that practice battle, or null. It stays set when the server ends the battle before the mission
    /// closes, and is set as well when the mark only comes after the mission opened.</summary>
    string PracticeMissionMapEventId { get; }

    /// <summary>Whether the player is in the mission of a practice battle.</summary>
    bool IsInPracticeMission { get; }

    /// <summary>Remembers the battle whose mission the player opened.</summary>
    void EnterMission(string mapEventId, MapEvent mapEvent);

    /// <summary>Forgets the battle once its mission closed; does nothing for any other battle.</summary>
    void LeaveMission(string mapEventId);
}

/// <inheritdoc cref="IPracticeMissionTracker"/>
internal sealed class PracticeMissionTracker : IPracticeMissionTracker
{
    private readonly IPracticeBattleRegistry practiceBattleRegistry;

    // Both, because the battle's id can't be looked up any more once the server ended it.
    private string missionMapEventId;
    private MapEvent missionBattle;

    public PracticeMissionTracker(IPracticeBattleRegistry practiceBattleRegistry)
    {
        this.practiceBattleRegistry = practiceBattleRegistry;
    }

    public string PracticeMissionMapEventId
        => practiceBattleRegistry.IsPractice(missionBattle) ? missionMapEventId : null;

    public bool IsInPracticeMission => PracticeMissionMapEventId != null;

    public void EnterMission(string mapEventId, MapEvent mapEvent)
    {
        missionMapEventId = mapEventId;
        missionBattle = mapEvent;
    }

    public void LeaveMission(string mapEventId)
    {
        if (missionMapEventId != mapEventId) return;

        missionMapEventId = null;
        missionBattle = null;
    }
}
