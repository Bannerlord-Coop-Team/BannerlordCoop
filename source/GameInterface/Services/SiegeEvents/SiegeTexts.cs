using TaleWorlds.Localization;

namespace GameInterface.Services.SiegeEvents;

/// <summary>Siege text shared by menu tooltips and server refusals.</summary>
public static class SiegeTexts
{
    public static TextObject SiegeChanged =>
        new TextObject("{=str_coop_siege_camp_changed}The siege has changed. Choose how to help the defenders again.");

    public static TextObject OnlyLeaderCommandsAssault => new TextObject("{=str_coop_siege_only_leader_commands_assault}Only the siege leader can command the assault.");
}
