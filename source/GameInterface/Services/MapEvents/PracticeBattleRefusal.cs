using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents;

/// <summary>Why a party can't start or join a practice battle.</summary>
internal enum PracticeBattleRefusal { None, HostOff, AtWar, Unavailable }

/// <summary>The text for a <see cref="PracticeBattleRefusal"/>.</summary>
internal static class PracticeBattleRefusalExtensions
{
    /// <summary>What the player reads on the disabled option.</summary>
    public static TextObject GetText(this PracticeBattleRefusal refusal) => GameTexts.FindText(refusal switch
    {
        PracticeBattleRefusal.HostOff => "str_coop_practice_battle_host_off",
        PracticeBattleRefusal.AtWar => "str_coop_practice_battle_at_war",
        _ => "str_coop_practice_battle_unavailable",
    });
}
