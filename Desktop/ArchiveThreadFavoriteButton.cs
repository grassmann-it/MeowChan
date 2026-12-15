using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>A normal button: the displayed mark only changes after a successful persistent commit.</summary>
public sealed class ArchiveThreadFavoriteButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);
    private FavoriteStar.MountedMark? _mountedHeart;
    private IconLabel? _toolbarLabel;
    private ThreadFavoriteAction? _action;
    private bool _attached;
    private readonly Action _shortcutRefresh;

    public ArchiveThreadFavoriteButton()
    {
        _shortcutRefresh = RefreshForShortcuts;
        ShortcutService.Observe(_shortcutRefresh);
        Classes.Add(WorkspaceIcons.SquareClass);
        Classes.Add("ghost");
        Width = MinWidth = 32;
        Height = MinHeight = 32;
        Padding = new Thickness(4);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        DataContextChanged += (_, _) => BindAction();
        AttachedToVisualTree += (_, _) =>
        {
            _attached = true;
            if (this.FindAncestorOfType<MountedListBox>() != null)
                Content = (_mountedHeart ??= new()).View;
            BindAction();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _attached = false;
            if (_action != null) _action.Changed -= Refresh;
        };
        Click += async (_, e) =>
        {
            e.Handled = true;
            ThreadFavoriteAction? action = _action;
            if (action?.Available != true || action.ToggleAsync is not { } toggle) return;
            TopLevel? focusOwner = IsFocused ? TopLevel.GetTopLevel(this) : null;
            await toggle();
            if (_attached && IsEffectivelyVisible && IsEnabled && ReferenceEquals(_action, action)
                && focusOwner?.FocusManager is { } focus && ReferenceEquals(focusOwner, TopLevel.GetTopLevel(this))
                && (focus.GetFocusedElement() is null || IsFocused)) Focus();
        };
        Refresh();
    }

    private void BindAction()
    {
        if (_action != null) _action.Changed -= Refresh;
        _action = (DataContext as ArchiveThreadRow)?.FavoriteAction ?? DataContext as ThreadFavoriteAction;
        if (_attached && _action != null) _action.Changed += Refresh;
        Refresh();
    }

    public bool UseTitlePresentation
    {
        get;
        set
        {
            field = value;
            if (value)
            {
                Width = MinWidth = Height = MinHeight = 24;
                Padding = new Thickness(0);
                Focusable = IsTabStop = true;
            }
            Refresh();
        }
    }

    private void RefreshForShortcuts()
    {
        Refresh();
        ShortcutService.Observe(_shortcutRefresh);
    }

    internal void UseToolbarLabel()
    {
        _mountedHeart ??= new();
        _toolbarLabel = new IconLabel(_mountedHeart.View, new TextBlock());
        Classes.Remove(WorkspaceIcons.SquareClass);
        ClearValue(WidthProperty);
        Content = _toolbarLabel;
        Refresh();
    }

    private void Refresh()
    {
        bool marked = _action?.Marked == true;
        IsEnabled = _action?.Available == true;
        // Dim the outline heart while its state is loading.
        bool loading = _action?.Marked == null;
        if (_mountedHeart is { } mounted) mounted.Show(marked, loading);
        else
        {
            if (FavoriteStar.MarkOf(Content) != marked) Content = FavoriteStar.Create(marked);
            if (Content is Border heart) heart.Opacity = loading ? 0.5 : 1;
        }
        string label = UseTitlePresentation ? ThreadFavoriteText.TitleAction(marked) : ThreadFavoriteText.Action(marked);
        if (_toolbarLabel != null) _toolbarLabel.Text = label;
        string description = loading && _action is { Error: null }
            ? Texts.T("archive.threadFavorite.loading")
            : UseTitlePresentation ? label : ThreadFavoriteText.Hint(marked);
        ToolTip.SetShowOnDisabled(this, true);
        if (!UseTitlePresentation && CommandCatalog.ShortcutTooltipDisplay("thread.favorite-toggle") is string shortcut)
            description += " · " + shortcut;
        if (_action?.Error is string error) description += "\n" + error;
        ToolTip.SetTip(this, description);
        AutomationProperties.SetName(this, label + (_action?.Error is string problem ? ": " + problem : ""));
        AutomationProperties.SetHelpText(this, description);
    }
}
