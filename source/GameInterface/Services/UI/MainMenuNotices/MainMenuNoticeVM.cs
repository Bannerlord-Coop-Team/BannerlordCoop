using System;
using TaleWorlds.Library;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>
/// Backs both the notice image in the sliding row and its selection dot below the card.
/// </summary>
public class MainMenuNoticeVM : ViewModel
{
    private readonly Action<MainMenuNoticeVM> select;
    private bool isSelected;

    public MainMenuNoticeVM(MainMenuNotice notice, PlatformFilePath imagePath, Action<MainMenuNoticeVM> select)
    {
        Notice = notice;
        ImagePath = imagePath;
        this.select = select;
    }

    public MainMenuNotice Notice { get; }

    /// <summary>The cached image, relative to the game's user folder.</summary>
    [DataSourceProperty]
    public PlatformFilePath ImagePath { get; }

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
