using Common.Messaging;
using GameInterface.Services.UI.Messages;
using System;
using System.Collections.Generic;
using TaleWorlds.Library;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>
/// Backs the main menu notices card: the selected notice's image and caption, prev/next arrows, a dot per
/// notice, a click that opens the notice's link, and a move to the next notice every 10 seconds.
/// </summary>
public class MainMenuNoticesVM : ViewModel
{
    public const float AdvanceSeconds = 10f;

    private readonly Func<MainMenuNotice, PlatformFilePath> getImagePath;
    private readonly IMessageBroker broker;
    private MBBindingList<MainMenuNoticeItemVM> notices = new MBBindingList<MainMenuNoticeItemVM>();
    private int selectedIndex;
    private float secondsShown;
    private bool isVisible;
    private bool hasMultipleNotices;
    private string caption = string.Empty;

    public MainMenuNoticesVM(Func<MainMenuNotice, PlatformFilePath> getImagePath, IMessageBroker broker)
    {
        this.getImagePath = getImagePath;
        this.broker = broker;
    }

    [DataSourceProperty]
    public MBBindingList<MainMenuNoticeItemVM> Notices
    {
        get => notices;
        set
        {
            if (value == notices) return;
            notices = value;
            OnPropertyChangedWithValue(value, nameof(Notices));
        }
    }

    /// <summary>The selected notice's position, which the card's slide animation moves to.</summary>
    [DataSourceProperty]
    public int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            if (value == selectedIndex) return;
            selectedIndex = value;
            OnPropertyChangedWithValue(value, nameof(SelectedIndex));
        }
    }

    [DataSourceProperty]
    public bool IsVisible
    {
        get => isVisible;
        set
        {
            if (value == isVisible) return;
            isVisible = value;
            OnPropertyChangedWithValue(value, nameof(IsVisible));
        }
    }

    [DataSourceProperty]
    public bool HasMultipleNotices
    {
        get => hasMultipleNotices;
        set
        {
            if (value == hasMultipleNotices) return;
            hasMultipleNotices = value;
            OnPropertyChangedWithValue(value, nameof(HasMultipleNotices));
        }
    }

    [DataSourceProperty]
    public string Caption
    {
        get => caption;
        set
        {
            if (value == caption) return;
            caption = value;
            OnPropertyChangedWithValue(value, nameof(Caption));
        }
    }

    public void SetNotices(IReadOnlyList<MainMenuNotice> loaded)
    {
        var items = new MBBindingList<MainMenuNoticeItemVM>();
        foreach (var notice in loaded)
        {
            items.Add(new MainMenuNoticeItemVM(notice, getImagePath(notice), Select));
        }

        Notices = items;
        HasMultipleNotices = items.Count > 1;
        IsVisible = items.Count > 0;
        if (items.Count > 0) Select(0);
    }

    public void Tick(float dt)
    {
        if (!HasMultipleNotices) return;

        secondsShown += dt;
        if (secondsShown >= AdvanceSeconds) ExecuteNext();
    }

    public void ExecuteNext()
    {
        if (notices.Count == 0) return;
        Select((selectedIndex + 1) % notices.Count);
    }

    public void ExecutePrevious()
    {
        if (notices.Count == 0) return;
        Select((selectedIndex + notices.Count - 1) % notices.Count);
    }

    public void ExecuteOpenLink()
    {
        if (notices.Count == 0) return;
        broker.Publish(this, new OpenLink(notices[selectedIndex].Notice.LinkUrl.AbsoluteUri));
    }

    private void Select(MainMenuNoticeItemVM notice)
    {
        var index = notices.IndexOf(notice);
        if (index >= 0) Select(index);
    }

    private void Select(int index)
    {
        SelectedIndex = index;
        secondsShown = 0f;
        for (int i = 0; i < notices.Count; i++)
        {
            notices[i].IsSelected = i == index;
        }

        Caption = notices[index].Notice.Caption;
    }
}
