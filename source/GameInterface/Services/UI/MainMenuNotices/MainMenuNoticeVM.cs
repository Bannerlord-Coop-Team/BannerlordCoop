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

    public MainMenuNoticeVM(MainMenuNotice notice, Action<MainMenuNoticeVM> select)
    {
        Notice = notice;
        this.select = select;
    }

    public MainMenuNotice Notice { get; }

    [DataSourceProperty]
    public string ImageFile => Notice.ImageFileName;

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
