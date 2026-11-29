using System;
using TaleWorlds.Library;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>
/// One notice in the main menu card. Its image stays loaded and is only shown while selected, and it doubles
/// as the notice's dot under the card.
/// </summary>
public class MainMenuNoticeVM : ViewModel
{
    private readonly Action<MainMenuNoticeVM> select;
    private bool isSelected;

    public MainMenuNoticeVM(MainMenuNotice notice, string imagePath, Action<MainMenuNoticeVM> select)
    {
        Notice = notice;
        ImagePath = imagePath;
        this.select = select;
    }

    public MainMenuNotice Notice { get; }

    /// <summary>The cached image, relative to the game's user folder.</summary>
    [DataSourceProperty]
    public string ImagePath { get; }

    [DataSourceProperty]
    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (value == isSelected) return;
            isSelected = value;
            OnPropertyChangedWithValue(value, nameof(IsSelected));
        }
    }

    public void ExecuteSelect() => select(this);
}
