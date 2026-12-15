using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

/// <summary>Criteria and direction controls for the archive-wide media presentation.</summary>
public sealed partial class MediaPage
{
    private readonly Button _sortDirection = new() { Name = "MediaSortDirection" };
    private string? _sortIcon;
    private MediaLibrarySortDirection _sortDirectionValue = MediaLibrarySortDirection.Default;

    internal sealed record SortChoice(MediaLibrarySort Value, string Label)
    {
        public override string ToString() => Label;
    }

    internal MediaLibrarySortDirection SortDirection => _sortDirectionValue;
    internal Button SortDirectionButton => _sortDirection;

    internal bool CanSort => !_lifetime.IsCancellationRequested && _headerBody.IsVisible
        && _toolbar is { IsEffectivelyVisible: true } && _sort.IsEffectivelyEnabled;
    internal bool CanShuffle => CanSort && Sort == MediaLibrarySort.Random && _shuffle.IsEffectivelyEnabled;

    internal void OpenSortByShortcut()
    {
        if (!CanSort) return;
        if (_sort.IsEffectivelyVisible)
        {
            CommandBindings.InvokeAction(_sort);
            return;
        }
        if (!_more.IsEffectivelyVisible || _more.Flyout is not MenuFlyout menu) return;
        menu.ShowAt(_more);
        Dispatcher.UIThread.Post(() =>
        {
            if (!menu.IsOpen || !CanSort) return;
            MenuItem? item = _headerMenuSources.FirstOrDefault(pair => pair.Value == _sort).Key;
            if (item == null || !item.Focus(NavigationMethod.Directional)) return;
            item.IsSubMenuOpen = true;
            item.Items.OfType<MenuItem>().FirstOrDefault(entry => entry.IsChecked == true)?.Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Input);
    }

    internal void ShuffleByShortcut()
    {
        if (CanShuffle) CommandBindings.InvokeAction(_shuffle);
    }

    private MediaLibrarySort _selectedSort = MediaSortPreference.DefaultSort;
    private MediaLibrarySort SelectedSort => _selectedSort;

    private static MediaLibrarySort VisibleSort(MediaLibrarySort sort) =>
        sort == MediaLibrarySort.ByThread ? MediaLibrarySort.Captured : sort;

    private static readonly MediaLibrarySort[] SortChoices =
    [
        MediaLibrarySort.Captured, MediaLibrarySort.Newest, MediaLibrarySort.Random,
        MediaLibrarySort.Name, MediaLibrarySort.Size, MediaLibrarySort.References,
        MediaLibrarySort.TagCount, MediaLibrarySort.Rating, MediaLibrarySort.NaturalName
    ];

    private static string SortLabel(MediaLibrarySort sort) => sort switch
    {
        MediaLibrarySort.Newest => Texts.T("media.sort.newest"),
        MediaLibrarySort.Random => Texts.T("media.sort.random"),
        MediaLibrarySort.Captured => Texts.T("media.sort.captured"),
        MediaLibrarySort.NaturalName => Texts.T("media.sort.naturalName"),
        MediaLibrarySort.Name => Texts.T("media.sort.name"),
        MediaLibrarySort.Size => Texts.T("media.sort.size"),
        MediaLibrarySort.References => Texts.T("media.sort.references"),
        MediaLibrarySort.TagCount => Texts.T("media.sort.tagCount"),
        MediaLibrarySort.Rating => Texts.T("media.sort.rating"),
        _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, "Unknown media sort.")
    };

    // The order is kept in the settings (MediaSortPreference): the shell saves what the user chose and hands it back when the page is made.
    // The random order is not kept, so it reads back as the default order.
    private bool _restoringSort;

    /// <summary>Saves the criterion and direction the user just chose (the shell writes them to the settings). Null: not kept.</summary>
    internal Func<MediaLibrarySort, MediaLibrarySortDirection, Task>? SaveSortAsync { get; set; }

    /// <summary>
    /// Starts the page with a saved order, before it presents anything; nothing is saved again. The random order and a direction for an
    /// order without one are not restored (the default order is).
    /// </summary>
    internal void RestoreSort(MediaLibrarySort sort, MediaLibrarySortDirection direction)
    {
        // A random or unknown order falls back as a whole (its direction belonged to it, not to the default order).
        (sort, direction) = MediaSortPreference.Applicable(sort, direction);
        _restoringSort = true;
        try
        {
            _sortDirectionValue = direction;
            _selectedSort = sort;
            SelectSortChoice();
        }
        finally { _restoringSort = false; }
        UpdateSortDirection();
        RefreshWorkView();
    }

    private void OnSortChanged()
    {
        if (_localizing || _restoringSort || _sort.SelectedItem is not SortChoice choice) return;
        _selectedSort = choice.Value;
        UpdateSortDirection();
        RefreshWorkView();
        Present();
        KeepSortChoice();
    }

    private void ToggleSortDirection()
    {
        if (_scopedAlbum is not null || !MediaLibraryView.HasDirection(Sort)) return;
        _sortDirectionValue = _sortDirectionValue == MediaLibrarySortDirection.Default
            ? MediaLibrarySortDirection.Reversed : MediaLibrarySortDirection.Default;
        UpdateSortDirection();
        Present();
        KeepSortChoice();
    }

    private async void KeepSortChoice()
    {
        if (SaveSortAsync is not { } save || _lifetime.IsCancellationRequested) return;
        MediaLibrarySort sort = Sort;
        MediaLibrarySortDirection direction = _sortDirectionValue;
        try { await save(sort, direction); }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "media.sort.save")) { /* Logged and shown; the choice still applies to this visit. */ }
    }

    private void UpdateSortDirection()
    {
        MediaLibrarySort sort = Sort;
        bool album = _scopedAlbum is not null;
        bool available = !album && MediaLibraryView.HasDirection(sort);
        _sortDirection.IsEnabled = available;
        string? hint = album ? Texts.T("media.sort.direction.album")
            : sort switch
            {
                MediaLibrarySort.ByThread or MediaLibrarySort.Captured => Texts.T("media.sort.captured.tip"),
                MediaLibrarySort.Newest => Texts.T("media.sort.newest.tip"),
                _ => null
            };
        ToolTip.SetTip(_sort, hint);
        AutomationProperties.SetHelpText(_sort, hint);
        ToolTip.SetShowOnDisabled(_sort, true);
        if (!available)
        {
            // Disabled: the arrow shows the direction the order would have, dimmed; the tooltip says why it is off.
            ShowSortIcon("arrow-up", Texts.T("media.sort.direction"),
                Texts.T(album ? "media.sort.direction.album" : "media.sort.direction.unavailable"));
            return;
        }

        bool descending = SortDescending;
        string key = descending ? "media.sort.direction.descending" : "media.sort.direction.ascending";
        ShowSortIcon(descending ? "arrow-down" : "arrow-up", Texts.T(key), Texts.T(key));
    }

    private bool SortDescending => MediaLibraryView.IsDescendingByDefault(Sort) != (_sortDirectionValue == MediaLibrarySortDirection.Reversed);

    private MenuItem SortSubmenu()
    {
        MenuItem menu = new() { Name = "MediaSortSubmenu", IsEnabled = CanSort };
        CommandBindings.Apply(menu, "media.sort", () => _scopedAlbum is null ? null : Texts.T("media.sort.direction.album"));
        AutomationProperties.SetAutomationId(menu, menu.Name);
        foreach (SortChoice choice in _sort.Items.OfType<SortChoice>())
        {
            menu.Items.Add(new MenuItem
            {
                Header = choice.Label, ToggleType = MenuItemToggleType.Radio, GroupName = "MediaSort",
                Classes = { "menu-choice-icon" },
                Icon = CommandBindings.NamedIcon(choice.Value switch
                {
                    MediaLibrarySort.Captured => "save",
                    MediaLibrarySort.Newest => "calendar",
                    MediaLibrarySort.Random => "shuffle",
                    MediaLibrarySort.Name => "file-text",
                    MediaLibrarySort.NaturalName => "list",
                    MediaLibrarySort.Size => "hard-drive",
                    MediaLibrarySort.References => "link",
                    MediaLibrarySort.TagCount => "tag",
                    MediaLibrarySort.Rating => "star",
                    _ => "list"
                }),
                IsChecked = choice.Value == VisibleSort(Sort),
                Command = new DelegateCommand(() => _sort.SelectedItem = choice, () => CanSort)
            });
        }
        if (MediaLibraryView.HasDirection(Sort))
        {
            menu.Items.Add(new Separator());
            AddDirection(false, "media.sort.direction.ascending");
            AddDirection(true, "media.sort.direction.descending");
        }
        return menu;

        void AddDirection(bool descending, string label)
        {
            menu.Items.Add(new MenuItem
            {
                Header = Texts.T(label), ToggleType = MenuItemToggleType.Radio, GroupName = "MediaSortDirection",
                Classes = { "menu-choice-icon" },
                Icon = CommandBindings.NamedIcon(descending ? "arrow-down" : "arrow-up"),
                IsChecked = descending == SortDescending,
                Command = new DelegateCommand(() =>
                {
                    if (descending != SortDescending) CommandBindings.InvokeAction(_sortDirection);
                }, () => CanSort && _sortDirection.IsEnabled)
            });
        }
    }

    // P6: a drawn catalog arrow in the icon-only button (the glyph arrows draw differently on every platform). The icon is created when
    // the button is shown, because it needs the platform's asset loader.
    private void ShowSortIcon(string icon, string name, string tip)
    {
        IconButtons.Apply(_sortDirection, icon, name);
        ToolTip.SetTip(_sortDirection, tip);
        ToolTip.SetShowOnDisabled(_sortDirection, true);
        AutomationProperties.SetHelpText(_sortDirection, tip);
        if (_sortIcon == icon) return;
        _sortIcon = icon;
        void Show() => _sortDirection.Content = CommandBindings.NamedIcon(icon);
        if (_sortDirection.IsAttachedToVisualTree()) Show();
        else
        {
            void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
            {
                _sortDirection.AttachedToVisualTree -= OnAttached;
                if (_sortIcon == icon) Show();
            }
            _sortDirection.AttachedToVisualTree += OnAttached;
        }
    }

    private void SelectSortChoice() =>
        _sort.SelectedItem = _sort.Items.OfType<SortChoice>().FirstOrDefault(choice => choice.Value == VisibleSort(Sort));

    private void LocalizeSortControls()
    {
        _sort.ItemsSource = SortChoices.Select(sort => new SortChoice(sort, SortLabel(sort))).ToArray();
        SelectSortChoice();
        _sort.Prefix = Texts.T("media.sort");
        AutomationProperties.SetName(_sort, Texts.T("media.sort.by"));
        UpdateSortDirection();
    }
}
