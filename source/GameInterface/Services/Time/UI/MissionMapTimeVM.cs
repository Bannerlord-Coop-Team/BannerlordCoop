using GameInterface.Services.Heroes.Enum;
using System;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.Time.UI;

/// <summary>
/// Provides the campaign map time control state displayed by the mission map time overlay.
/// </summary>
public sealed class MissionMapTimeVM : ViewModel
{
    private string mapTimeText;

    [DataSourceProperty]
    public string MapTimeText
    {
        get =>  mapTimeText;
        private set
        {
            if (mapTimeText == value) return;
            mapTimeText = value;
            OnPropertyChanged(nameof(MapTimeText));
        }
    }

    public MissionMapTimeVM(TimeControlEnum initialMode)
    {
        SetTimeControlMode(initialMode);
    }

    public void SetTimeControlMode(TimeControlEnum mode)
    {
        MapTimeText = new TextObject("{=str_coop_time_map_time_label}Map Time: {MODE}")
            .SetTextVariable("MODE", GetModeText(mode))
            .ToString();
    }
    
    internal static string GetModeText(TimeControlEnum mode)
    {
        return mode switch
        {
            TimeControlEnum.Pause => new TextObject("{=str_coop_time_map_mode_paused}Paused").ToString(),
            TimeControlEnum.Play_1x => new TextObject("{=str_coop_time_map_mode_normal}Normal").ToString(),
            TimeControlEnum.Play_2x => new TextObject("{=str_coop_time_map_mode_fast_forward}Fast Forward").ToString(),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
    }
}