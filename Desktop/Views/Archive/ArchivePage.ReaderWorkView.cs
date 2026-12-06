using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan;

// WV3 (plan AP5 §1.5): the reader's toolbars follow WorkViewPolicy.Reader. The page receives the window's view through
// ArchiveColumnModePreference (MainWindow pushes it whenever it applies a view, the same value as MainWindow.WorkViews.Current);
// a standalone page keeps Simple. Each item owns its visibility, and reduced controls still provide their shortcuts.
public partial class ArchivePage
{
    /// <summary>The view the reader toolbars were last laid out for (smokes compare it with the window's view).</summary>
    internal WorkView ReaderWorkView => ArchiveWorkView;

    // The inputs of the three toolbars' placement (view, the R6 states below, and the language of the "More" labels): the work
    // is repeated only when one of them changed, not on every selection, busy or search change that reaches UpdateActions.
    private ChangeGate<(WorkView View, bool Favorites, bool Rating, bool LatestOnly, string Language)> _readerWorkViewGate;

    private void ApplyReaderWorkView()
    {
        if (ReaderToolbar == null) return; // before InitializeComponent
        WorkView view = ArchiveWorkView;
        if (!_readerWorkViewGate.Changed((view, _archiveFavoritesOnly, _mediaRatingFilter > 0, !_allVersions,
                Texts.Language))) return;
        CloseReaderThreadMenu();
        LocalizeReaderFindOptions();
        WorkViewPresenter.ApplyToolBar(ReaderToolbar, view);
        foreach (Button button in new Button[] { ReaderFindOpen, ReaderThreadOpen })
            if (WorkViewElement.GetId(button) is { } id && !ToolbarCustomization.IsForcedMenu(ToolbarCustomization.Current, id))
                ToolBar.SetOverflowMode(button, OverflowMode.Never);
        foreach (Button button in new Button[] { ReaderThreadInfoOpen, ReaderThreadDayOpen, ReaderTagsOpen, ArchiveCurrentThreadFavorite, ExportArchiveButton })
            ActionToolBar.SetOmitted(button, InReaderThreadMenu(button));
        RefreshReaderToolbarLabels();
        ReaderToolbar.DirectHost?.InvalidateMeasure();
        ReaderToolbar.InvalidateMeasure();
        RefreshMediaSidebarToggle();
        // R6: a filter that narrows the saved media, or the latest-versions-only scope, is a state and stays on the bar.
        WorkViewPresenter.ApplyToolBar(ReaderMediaTools, view, nonDefaultState: item =>
            ReferenceEquals(item, ArchiveFavoritesFilter) ? _archiveFavoritesOnly
            : ReferenceEquals(item, ArchiveRatingFilter) ? _mediaRatingFilter > 0
            : ReferenceEquals(item, ArchiveVersionScope) && !_allVersions);
        WorkViewPresenter.ApplyToolBar(ReaderMediaActions, view);
        foreach (ActionToolBar toolbar in new[] { ReaderToolbar, ReaderMediaTools, ReaderMediaActions })
            toolbar.RefreshOverflowLabel();
    }

    private static bool InReaderThreadMenu(Button button) => WorkViewElement.GetId(button) is { } id
        && !PinnedToBar("ReaderToolbar", id);

    private void RefreshReaderToolbarLabels()
    {
        double width = ReaderToolbar.Bounds.Width;
        ToolbarLayout layout = ToolbarCustomization.Current.For("ReaderToolbar");
        bool allIcons = layout.Labels == ToolbarLabels.Icons;
        bool changed = false;
        foreach (Button button in new Button[] { ReaderFindOpen, ReaderThreadOpen, ArchiveOpenGallery, ArchiveReadPosts, ReaderSettingsOpen, ArchiveReaderFullscreen })
        {
            bool core = ReferenceEquals(button, ReaderFindOpen) || ReferenceEquals(button, ReaderThreadOpen) || ReferenceEquals(button, ArchiveOpenGallery);
            bool icons = allIcons || width > 0 && width < (core ? 500 : 680);
            if (button.Classes.Contains(ToolbarBarPresenter.IconsOnlyClass) == icons) continue;
            button.Classes.Set(ToolbarBarPresenter.IconsOnlyClass, icons);
            ActionToolBarPanel.ForgetBarWidth(button);
            changed = true;
        }
        if (changed) ReaderToolbar.DirectHost?.InvalidateMeasure();
    }

    private Button _readerSearchOptions = null!;
    private StackPanel _readerSearchOptionRows = null!;
    private TextBlock _readerSearchActiveFilters = null!;

    private void InitializeReaderFindOptions()
    {
        _readerSearchOptions = new Button { VerticalAlignment = VerticalAlignment.Center };
        PopupToggle.Prepare(_readerSearchOptions, "ReaderSearchOptions");
        _readerSearchOptions.Focusable = true;
        _readerSearchOptions.Click += (_, _) =>
        {
            if (!CloseReaderFindOptions(restoreFocus: false))
            {
                _readerSearchOptionRows.IsVisible = true;
                PopupToggle.Present(_readerSearchOptions, true);
            }
        };

        ReaderFindInputGroup.Children.Remove(ReaderFindHistoryButton);
        ReaderFindInputGroup.Children.Remove(ReaderFindOptionToggles);
        ReaderFindBar.Children.Remove(ReaderFindFilters);
        WrapPanel togglesAndHistory = new() { ItemSpacing = 8, LineSpacing = 4, Children = { ReaderFindOptionToggles, ReaderFindHistoryButton } };
        _readerSearchOptionRows = new StackPanel { IsVisible = false, Spacing = 8, Children = { togglesAndHistory, ReaderFindFilters } };
        ReaderFindBar.Children.Add(_readerSearchOptionRows);
        Grid.SetColumn(_readerSearchOptions, 1);
        ReaderFindInputGroup.Children.Add(_readerSearchOptions);
        _readerSearchActiveFilters = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Classes = { "workspace-meta" } };
        Grid.SetColumn(_readerSearchActiveFilters, 2);
        ReaderFindInputGroup.Children.Add(_readerSearchActiveFilters);
        ReaderFindInputGroup.ColumnDefinitions[0].MinWidth = 0;
        ReaderFindInputGroup.HorizontalAlignment = HorizontalAlignment.Stretch;
        foreach (SearchBox field in new[] { ReaderFindQuery, ReaderFilenameQuery, ReaderHashQuery }) field.MinWidth = 0;
        ReaderFindMainRow.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        ReaderFindMainRow.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        ReaderFindMainRow.RowSpacing = 4;

        // Keep the text box in the same visual tree and leave its selection and focus alone during a resize.
        ReaderFindMainRow.PropertyChanged += (_, e) =>
        {
            if (e.Property != BoundsProperty) return;
            bool compact = ReaderFindMainRow.Bounds.Width < 540;
            Grid.SetRow(ReaderFindActions, compact ? 1 : 0);
            Grid.SetColumn(ReaderFindActions, compact ? 0 : 1);
            Grid.SetColumnSpan(ReaderFindInputGroup, compact ? 2 : 1);
        };
        ReaderFindBar.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !ReaderFindBar.IsVisible) CloseReaderFindOptions(restoreFocus: false);
        };
        ReaderFindScope.ScopeChanged += (_, _) =>
        {
            _readerSearchOptions.IsVisible = ReaderScope == SearchScope.Text;
            if (!_readerSearchOptions.IsVisible) CloseReaderFindOptions(restoreFocus: false);
            UpdateReaderSearchActiveFilters();
        };
        foreach (var toggle in new[] { ReaderFindMatchCase, ReaderFindWholeWord, ReaderFindRegex,
                     ReaderFindFilterMedia, ReaderFindFilterReplies, ReaderFindFilterOwnTags })
            toggle.IsCheckedChanged += (_, _) => UpdateReaderSearchActiveFilters();
        ReaderFindAuthor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) UpdateReaderSearchActiveFilters();
        };
        // The find bar owns Enter for hit navigation. Give the option opener its normal button activation first.
        ReaderToolsRow.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter && _readerSearchOptions.IsKeyboardFocusWithin)
            {
                _readerSearchOptions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && IsThreadFindSource(e.Source))
                e.Handled = CloseReaderFindOptions(restoreFocus: true);
        }, RoutingStrategies.Tunnel);
        LocalizeReaderFindOptions();
    }

    private void LocalizeReaderFindOptions()
    {
        if (_readerSearchOptions == null) return;
        string label = Texts.T("booru.search.options");
        IconButtons.Apply(_readerSearchOptions, "sliders", label);
        PopupToggle.Present(_readerSearchOptions, _readerSearchOptionRows.IsVisible);
        UpdateReaderSearchActiveFilters();
    }

    private void UpdateReaderSearchActiveFilters()
    {
        ReaderFindOptions options = CurrentThreadFindOptions();
        bool[] active = [options.MatchCase, options.WholeWord, options.UseRegex, options.HasMedia, options.HasReplies,
            options.OwnTagsOnly, options.Author != null];
        int count = System.Array.FindAll(active, enabled => enabled).Length;
        _readerSearchActiveFilters.Text = Texts.T("quicksettings.reader.activeFilters", count);
        _readerSearchActiveFilters.IsVisible = ReaderScope == SearchScope.Text && count > 0;
    }

    private bool CloseReaderFindOptions(bool restoreFocus)
    {
        if (_readerSearchOptionRows is not { IsVisible: true }) return false;
        // A history popup is the topmost surface when it is open.
        if (restoreFocus && ReaderFindHistoryButton.Flyout is { IsOpen: true } history)
        {
            history.Hide();
            ReaderFindHistoryButton.Focus();
            return true;
        }
        ReaderFindHistoryButton.Flyout?.Hide();
        _readerSearchOptionRows.IsVisible = false;
        PopupToggle.Present(_readerSearchOptions, false);
        if (restoreFocus) _readerSearchOptions.Focus();
        return true;
    }
}
