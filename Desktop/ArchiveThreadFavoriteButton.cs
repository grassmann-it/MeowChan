using System;
using System.ComponentModel;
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
    private ArchiveThreadRow? _row;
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
        DataContextChanged += (_, _) => SetRow();
        AttachedToVisualTree += (_, _) =>
        {
            _attached = true;
            if (this.FindAncestorOfType<MountedListBox>() != null)
                Content = (_mountedHeart ??= new()).View;
            SetRow();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _attached = false;
            if (_row != null) _row.PropertyChanged -= OnRowChanged;
        };
        Click += async (_, e) =>
        {
            e.Handled = true;
            ArchiveThreadRow? row = _row;
            if (row?.CanToggleThreadFavorite != true || row.ToggleThreadFavoriteAsync == null) return;
            bool restoreFocus = IsFocused;
            await row.ToggleThreadFavoriteAsync();
            if (restoreFocus && _attached && IsEffectivelyVisible && IsEnabled && ReferenceEquals(DataContext, row)) Focus();
        };
        Refresh();
    }

    private void SetRow()
    {
        if (_row != null) _row.PropertyChanged -= OnRowChanged;
        _row = DataContext as ArchiveThreadRow;
        if (_attached && _row != null) _row.PropertyChanged += OnRowChanged;
        Refresh();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(ArchiveThreadRow.ThreadFavorite)) Refresh();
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
        bool marked = _row?.ThreadFavorite == true;
        IsEnabled = _row?.CanToggleThreadFavorite == true;
        // Dim the outline heart while its state is loading.
        bool loading = _row?.ThreadFavorite == null;
        if (_mountedHeart is { } mounted) mounted.Show(marked, loading);
        else
        {
            if (FavoriteStar.MarkOf(Content) != marked) Content = FavoriteStar.Create(marked);
            if (Content is Border heart) heart.Opacity = loading ? 0.5 : 1;
        }
        string label = ThreadFavoriteText.Action(marked);
        if (_toolbarLabel != null) _toolbarLabel.Text = label;
        string description = loading && _row?.ThreadFavoriteError == null && _row != null
            ? Texts.T("archive.threadFavorite.loading") : ThreadFavoriteText.Hint(marked);
        ToolTip.SetShowOnDisabled(this, true);
        if (CommandCatalog.ShortcutTooltipDisplay("thread.favorite-toggle") is string shortcut)
            description += " · " + shortcut;
        if (_row?.ThreadFavoriteError is string error) description += "\n" + error;
        ToolTip.SetTip(this, description);
        AutomationProperties.SetName(this, label + (_row?.ThreadFavoriteError is string problem ? ": " + problem : ""));
        AutomationProperties.SetHelpText(this, description);
    }
}
