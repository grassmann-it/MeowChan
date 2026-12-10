using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Data;
using Avalonia.Threading;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Ratings;

namespace MeowChan.Desktop;

/// <summary>Metadata only: no archive lookup, thumbnail, filesystem resolution or network.</summary>
internal sealed class MediaRatingsManagerDialog : Window, IDisposable
{
    private sealed record Row(MediaRatingEntry Entry) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public string ValueText => MediaRatingText.LocalizedValue(Entry.Value);
        public string AccessibleText => ToString();
        public void RefreshTexts()
        {
            PropertyChanged?.Invoke(this, new(nameof(ValueText)));
            PropertyChanged?.Invoke(this, new(nameof(AccessibleText)));
        }
        public override string ToString() => MediaRatingText.Row(Entry);
    }
    private readonly DesktopSessionHost _host;
    private readonly Func<MediaContentBoundary> _readBoundary;
    private readonly CommandRouter _router;
    private IReadOnlyList<MediaRatingEntry> _entries = Array.Empty<MediaRatingEntry>();
    private readonly MeowChan.Desktop.Controls.SearchBox _search = new() { Name = "MediaRatingsSearch" };
    private readonly ListBox _list = new() { Name = "MediaRatingsList" };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("MediaRatingsEmpty", string.Empty, sentenceName: "MediaRatingsEmptyText");
    private readonly Button _clearSearch = new() { Name = "MediaRatingsClearSearch" };
    private readonly TextBlock _identityHeading = new() { Classes = { "workspace-field-label" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _identityDetailsLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly IconGlyph _identityDetailsChevron = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight, compact: true);
    private readonly DisclosureButton _identityDetailsToggle;
    private readonly TextBlock _identitySummary = new()
    {
        Name = "MediaRatingsIdentitySummary",
        TextWrapping = TextWrapping.Wrap,
        Classes = { "tnum" }
    };
    private readonly TextBox _identity = new()
    {
        Name = "MediaRatingsIdentity",
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Padding = new Thickness(0),
        MinHeight = 0,
        Classes = { "tnum" },
        IsVisible = false
    };
    private readonly Border _identityCard;
    private readonly TextBlock _summary = new() { Name = "MediaRatingsSummary", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { Name = "MediaRatingsError", TextWrapping = TextWrapping.Wrap };
    private readonly DialogFrame.ErrorDetails _errorDetails;
    private readonly Button _retry = new() { Name = "MediaRatingsReload", IsVisible = false };
    private readonly Button _remove;
    private readonly Button _confirm = new() { Name = "MediaRatingsConfirmRemove", IsVisible = false, IsEnabled = false };
    private readonly Button _cancel = new() { IsVisible = false };
    private readonly Button _close = new();
    private MediaRatingEntry? _frozen;
    private Control? _confirmationOrigin;
    private bool _closed;
    private bool _loaded;
    private bool _loadError;
    private DialogErrorText? _failure;
    private bool _busy;
    private bool _pendingBoundaryRefresh;
    internal MediaRatingsManagerDialog(DesktopSessionHost host, Func<MediaContentBoundary>? readBoundary = null)
    {
        _host = host; _readBoundary = readBoundary ?? _host.ReadLocalMediaBoundary;
        // A window title names the place, without the menu ellipsis of the command that opens it.
        Title = CommandCatalog.Label("media.rating.manage").TrimEnd('…', '.'); Name = "MediaRatingsManager";
        // Modals plan MD2: a modal list dialog on the form step (fitted to the screen); the title stands in the title bar only.
        DialogWindow.Configure(this, DialogSize.M, modal: true);
        _remove = CommandBindings.CreateButton("media.rating.remove-selected", BeginRemove, CanRemoveSelected, RemoveUnavailableReason);
        _remove.Name = "MediaRatingsRemove"; _remove.IsEnabled = false;
        ToolTip.SetShowOnDisabled(_remove, true);
        _clearSearch.Click += (_, _) => _search.ClearAndFocus();
        _search.PlaceholderText = MediaRatingText.Catalog("media.rating.search");
        AutomationProperties.SetName(_search, _search.PlaceholderText);
        _search.TextChanged += (_, _) => Filter();
        _summary.Classes.Add("workspace-meta");
        _list.ItemTemplate = new FuncDataTemplate<Row>((row, _) =>
        {
            if (row == null) return new TextBlock();
            TextBlock value = new();
            value.Bind(TextBlock.TextProperty, new Binding(nameof(Row.ValueText)) { Source = row });
            value.Classes.Add("section-title");
            TextBlock target = new() { Text = MediaRatingText.Target(row.Entry.Key), TextWrapping = TextWrapping.Wrap };
            target.Classes.Add("workspace-meta");
            StackPanel item = new() { Spacing = 4, Margin = new Thickness(4, 8), Children = { value, target } };
            item.Bind(AutomationProperties.NameProperty, new Binding(nameof(Row.AccessibleText)) { Source = row });
            item.Bind(ToolTip.TipProperty, new Binding(nameof(Row.AccessibleText)) { Source = row });
            return item;
        });
        _list.SelectionChanged += (_, _) =>
        {
            if (!_loaded || _frozen != null) return;
            Row? selected = _list.SelectedItem as Row;
            SetIdentity(selected?.Entry);
            RefreshRemoveState();
        };
        _confirm.Content = MediaRatingText.Catalog("media.rating.removeThis");
        _cancel.Content = MediaRatingText.Catalog("media.rating.cancel");
        _close.Content = Texts.T("action.close");
        _confirm.Click += async (_, _) => await ConfirmAsync();
        _cancel.Click += (_, _) => EndConfirmation();
        _close.Click += (_, _) => Close();
        _retry.Click += (_, _) =>
        {
            if (!_loadError || _busy) return;
            (Reload() ? (Control)_search : _retry).Focus();
        };
        _remove.Classes.Add("danger"); _confirm.Classes.Add("danger");
        _identityDetailsToggle = new DisclosureButton
        {
            Name = "MediaRatingsIdentityDetailsToggle",
            Classes = { "disclosure" },
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = WorkspaceMetrics.Space4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _identityDetailsLabel, _identityDetailsChevron }
            }
        };
        _identityDetailsToggle.PropertyChanged += (_, e) =>
        {
            if (e.Property != ToggleButton.IsCheckedProperty) return;
            bool expanded = _identityDetailsToggle.IsChecked == true;
            _identityDetailsChevron.Role = expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
            _identity.IsVisible = expanded && _identityCard.IsVisible && !string.IsNullOrEmpty(_identity.Text);
        };
        Grid identityHeader = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { _identityHeading, _identityDetailsToggle }
        };
        Grid.SetColumn(_identityDetailsToggle, 1);
        _identity.MaxHeight = 120;
        _identity[!TextBox.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Meta");
        _identity[!TextBox.ForegroundProperty] = new DynamicResourceExtension("Workspace.Muted");
        AutomationProperties.SetLabeledBy(_identitySummary, _identityHeading);
        AutomationProperties.SetLabeledBy(_identity, _identityDetailsToggle);
        _identityCard = new Border
        {
            Name = "MediaRatingsIdentityCard",
            Classes = { "dialog-section-card" },
            Margin = new Thickness(0, WorkspaceMetrics.Space8, 0, 0),
            IsVisible = false,
            Child = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { identityHeader, _identitySummary, _identity } }
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_identity, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        // Normal mode: Remove leads on the left and Close stands right-most; confirmation hides both so only Cancel and Remove-this remain.
        Border buttons = DialogFooter.Build(_confirm, new Control[] { _close, _cancel }, leading: new Control[] { _remove });
        // R15 modal pass: fillBody gives the virtualized list exact height without a post-build ScrollViewer override.
        StackPanel header = new() { Spacing = WorkspaceMetrics.Space8, Children = { _search, _summary } };
        Grid body = new() { RowDefinitions = new RowDefinitions("*,Auto") };
        _empty.IsVisible = false;
        body.Children.Add(_list); body.Children.Add(_empty); body.Children.Add(_identityCard); Grid.SetRow(_identityCard, 1);
        Grid frame = DialogFrame.Build(header, DialogFrame.Body(body), buttons, DialogFrame.ErrorStrip(_error, out _errorDetails, _retry), fillBody: true);
        DialogWindow.Frame(this, frame, modal: true);
        _router = new(this);
        _router.RegisterOwned(new("media.rating.remove-selected", this, () => IsVisible,
            CanRemoveSelected, BeginRemove, Priority: 300));
        KeyDown += (_, e) => _router.Route(e);
        Texts.Changed += OnLanguageChanged;
        ApplyTexts();
        Closing += (_, e) => e.Cancel = _busy;
        DialogEscape.Attach(this, () =>
        {
            if (_busy || _frozen == null) return false;
            EndConfirmation(); return true;
        }, isBusy: () => _busy);
        Opened += (_, _) => { Reload(); (_search.IsEnabled ? (Control)_search : _close).Focus(); };
    }

    protected override void OnClosed(EventArgs e)
    {
        try { Dispose(); }
        finally { base.OnClosed(e); }
    }

    public void Dispose()
    {
        if (Volatile.Read(ref _closed)) return;
        Volatile.Write(ref _closed, true); Texts.Changed -= OnLanguageChanged;
        _router.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (Volatile.Read(ref _closed)) return;
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(ApplyTexts); return; }
        ApplyTexts();
    }

    private void ApplyTexts()
    {
        if (Volatile.Read(ref _closed)) return;
        Title = CommandCatalog.Label("media.rating.manage").TrimEnd('…', '.');
        _search.PlaceholderText = MediaRatingText.Catalog("media.rating.search");
        AutomationProperties.SetName(_search, _search.PlaceholderText);
        AutomationProperties.SetName(_list, Title);
        _identityHeading.Text = MediaRatingText.LocalizedLabel;
        _identityDetailsLabel.Text = Texts.T("action.details");
        AutomationProperties.SetName(_identityDetailsToggle, Texts.T("action.details"));
        AutomationProperties.SetName(_identitySummary, MediaRatingText.LocalizedLabel);
        AutomationProperties.SetName(_identity, Texts.T("action.details"));
        CommandBindings.Apply(_remove, "media.rating.remove-selected", RemoveUnavailableReason);
        _confirm.Content = MediaRatingText.Catalog("media.rating.removeThis");
        _cancel.Content = MediaRatingText.Catalog("media.rating.cancel");
        _close.Content = Texts.T("action.close");
        _retry.Content = Texts.T("action.reload");
        // Refresh presentations in place: no refilter, reload, selection or focus changes.
        foreach (Row row in _list.Items.OfType<Row>()) row.RefreshTexts();
        RefreshSummary();
        MediaRatingEntry? active = _frozen ?? (_list.SelectedItem as Row)?.Entry;
        _identitySummary.Text = _frozen is MediaRatingEntry entry
            ? MediaRatingText.Catalog("media.rating.confirmRemove") + "\n" + MediaRatingText.Summary(entry)
            : active is not null ? MediaRatingText.Summary(active) : string.Empty;
        _identity.Text = active is not null ? MediaRatingText.Checksum(active.Key) : string.Empty;
        ToolTip.SetTip(_identityCard, active is not null ? MediaRatingText.Row(active) : null);
        RefreshErrorText();
    }

    private void RefreshErrorText()
    {
        _error.Text = _failure?.Render() ?? string.Empty;
        _errorDetails.Update(_failure?.Details);
        _retry.IsVisible = _loadError;
    }

    private void RefreshSummary()
    {
        int count = _list.Items.Count;
        bool emptyQuery = string.IsNullOrEmpty(_search.Text);
        _summary.Text = count == 0
            ? MediaRatingText.Catalog(emptyQuery ? "media.rating.noSaved" : "media.rating.noMatching")
            : MediaRatingText.Catalog("media.rating.summary", count, _entries.Count);
        _clearSearch.Content = Texts.T("search.clear");
        if (count == 0)
            _empty.Show(MediaRatingText.Catalog(_entries.Count == 0 ? "media.rating.noSaved" : "media.rating.noMatching"),
                _entries.Count > 0 && !emptyQuery ? _clearSearch : null);
    }

    private bool CanRemoveSelected() => _loaded && !_busy && _frozen == null && _list.SelectedItem is Row;

    private string? RemoveUnavailableReason() => _busy ? Texts.T("menu.unavailable.busy")
        : !_loaded ? Texts.T(_failure?.Key ?? "menu.unavailable.selection")
        : _frozen != null || _list.SelectedItem is Row ? null
        : Texts.T("menu.unavailable.selection");

    private void UpdateRemoveTooltip()
    {
        string tip = CommandBindings.Tooltip("media.rating.remove-selected", _remove.IsEnabled ? null : RemoveUnavailableReason());
        ToolTip.SetTip(_remove, tip);
        AutomationProperties.SetHelpText(_remove, tip);
    }

    private void RefreshRemoveState()
    {
        CommandBindings.Refresh(_remove);
        UpdateRemoveTooltip();
    }

    private bool ReadAllowedEntries(out IReadOnlyList<MediaRatingEntry> allowed)
    {
        try
        {
            // The manager reads metadata only, but a blocked provider medium is not listed and cannot be selected for removal.
            IReadOnlyList<MediaRatingEntry> all = _host.GetMediaRatings();
            MediaContentBoundary? boundary = all.Any(entry => BooruMediaIdentity.IsBooruThread(entry.Key.Thread))
                ? _readBoundary() : null;
            allowed = boundary is null ? all
                : all.Where(entry => !BooruMediaIdentity.IsBooruThread(entry.Key.Thread) || boundary.Allows(entry.Key.Thread)).ToArray();
            _loaded = true;
            if (_loadError)
            {
                _loadError = false;
                _failure = null;
                RefreshErrorText();
            }
            return true;
        }
        catch (Exception error)
        {
            ClearOnLoadError(error);
            allowed = Array.Empty<MediaRatingEntry>();
            return false;
        }
    }

    private void ClearOnLoadError(Exception error)
    {
        _loaded = false;
        _loadError = true;
        _entries = Array.Empty<MediaRatingEntry>();
        _frozen = null;
        _confirmationOrigin = null;
        _confirm.IsVisible = _cancel.IsVisible = false;
        _confirm.IsEnabled = false;
        _remove.IsVisible = _close.IsVisible = true;
        _failure = DialogErrorText.FromException("media.rating.error.load", error);
        _list.SelectedItem = null;
        _list.ItemsSource = Array.Empty<Row>();
        _list.IsEnabled = false;
        _search.IsEnabled = false;
        _identityDetailsToggle.IsChecked = false;
        SetIdentity(null);
        SetIdentityConfirmationStyle(false);
        _empty.IsVisible = false;
        _list.IsVisible = true;
        _summary.IsVisible = false;
        RefreshErrorText();
        RefreshRemoveState();
        if (IsVisible) _close.Focus();
    }

    private bool Reload(int? selectIndex = null)
    {
        if (!ReadAllowedEntries(out IReadOnlyList<MediaRatingEntry> allowed)) return false;
        _entries = allowed;
        _list.IsEnabled = _search.IsEnabled = _frozen == null;
        Filter(selectIndex);
        return true;
    }
    private void Filter(int? selectIndex = null)
    {
        if (!_loaded || _frozen != null || _busy) return;
        string query = _search.Text ?? string.Empty;
        Row[] visible = _entries.Select(entry => new Row(entry)).Where(row => row.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        _list.ItemsSource = visible;
        bool showEmpty = _loaded && visible.Length == 0;
        _empty.IsVisible = showEmpty;
        _list.IsVisible = !showEmpty;
        _summary.IsVisible = _loaded && !showEmpty;
        RefreshSummary();
        if (selectIndex is int index && visible.Length > 0)
        {
            int nextIndex = Math.Clamp(index, 0, visible.Length - 1);
            _list.SelectedIndex = nextIndex;
            SetIdentity(visible[nextIndex].Entry);
        }
        else
        {
            _list.SelectedItem = null;
            SetIdentity(null);
        }
        RefreshRemoveState();
    }
    private void SetIdentity(MediaRatingEntry? entry, bool confirming = false)
    {
        bool visible = entry != null;
        _identityCard.IsVisible = visible;
        _identitySummary.Text = entry == null ? string.Empty
            : confirming ? MediaRatingText.Catalog("media.rating.confirmRemove") + "\n" + MediaRatingText.Summary(entry)
            : MediaRatingText.Summary(entry);
        _identity.Text = entry == null ? string.Empty : MediaRatingText.Checksum(entry.Key);
        _identity.IsVisible = visible && _identityDetailsToggle.IsChecked == true;
        ToolTip.SetTip(_identityCard, entry == null ? null : MediaRatingText.Row(entry));
    }
    private void SetIdentityConfirmationStyle(bool confirming)
    {
        _identityCard.Classes.Set("dialog-section-card", !confirming);
        _identityCard.Classes.Set("workspace-warning", confirming);
        _identityCard.Classes.Set("dialog-banner", confirming);
    }

    private void BeginRemove()
    {
        if (!CanRemoveSelected() || _list.SelectedItem is not Row selected) return;
        _confirmationOrigin = FocusManager?.GetFocusedElement() as Control;
        _frozen = selected.Entry;
        SetIdentityConfirmationStyle(true);
        SetIdentity(selected.Entry, confirming: true);
        _list.IsEnabled = _search.IsEnabled = _remove.IsEnabled = false;
        _remove.IsVisible = _close.IsVisible = false;
        _confirm.IsEnabled = _cancel.IsEnabled = true;
        _confirm.IsVisible = _cancel.IsVisible = true; _cancel.Focus();
    }
    private void EndConfirmation(bool restoreFocus = true)
    {
        _frozen = null; _confirm.IsVisible = _cancel.IsVisible = false;
        _confirm.IsEnabled = false;
        _remove.IsVisible = _close.IsVisible = true;
        _list.IsEnabled = _search.IsEnabled = _loaded;
        SetIdentityConfirmationStyle(false);
        Row? selected = _loaded ? _list.SelectedItem as Row : null;
        SetIdentity(selected?.Entry);
        RefreshRemoveState();
        Control? origin = _confirmationOrigin; _confirmationOrigin = null;
        if (!restoreFocus || !IsVisible) return;
        if (origin?.IsEffectivelyVisible == true && origin.IsEffectivelyEnabled && TopLevel.GetTopLevel(origin) == this)
            origin.Focus();
        else if (_remove.IsEnabled) _remove.Focus();
        else if (_search.IsEnabled) _search.Focus();
        else _close.Focus();
    }
    private void FocusSelectedRowOrSearch()
    {
        if (_list.IsVisible && _list.SelectedIndex is int selectedIndex and >= 0 && _list.SelectedItem is Row targetRow)
        {
            _list.ScrollIntoView(selectedIndex);
            if (_list.ContainerFromIndex(selectedIndex) is Control immediate && immediate.Focus()) return;
            _list.Focus();
            object? pendingFocus = FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() =>
            {
                if (Volatile.Read(ref _closed) || !IsVisible || _frozen != null || !_list.IsEffectivelyVisible) return;
                if (_list.SelectedIndex != selectedIndex || !ReferenceEquals(_list.SelectedItem, targetRow)) return;
                object? current = FocusManager?.GetFocusedElement();
                if (current != null && !ReferenceEquals(current, pendingFocus) && !ReferenceEquals(current, _list)
                    && !ReferenceEquals(current, this)) return;
                _list.ScrollIntoView(selectedIndex);
                (_list.ContainerFromIndex(selectedIndex) as Control ?? _list).Focus();
            }, DispatcherPriority.Loaded);
        }
        else _search.Focus();
    }
    private async Task ConfirmAsync()
    {
        if (!_loaded || _busy || _frozen is not MediaRatingEntry entry) return;
        int removedIndex = _list.SelectedIndex;
        if (removedIndex < 0)
            removedIndex = _list.Items.OfType<Row>().ToList().FindIndex(row => row.Entry == entry);
        _busy = true; _loadError = false; _confirm.IsEnabled = _cancel.IsEnabled = _close.IsEnabled = false; _failure = null; RefreshErrorText();
        bool success = false;
        try { await _host.SetMediaRatingAsync(entry.Key, null); success = true; }
        catch (Exception error)
        {
            _loadError = false;
            _failure = DialogErrorText.FromException("media.rating.error.remove", error);
            RefreshErrorText();
        }
        finally { _busy = false; _confirm.IsEnabled = _loaded && _frozen != null; _cancel.IsEnabled = true; _close.IsEnabled = true; }
        if (success)
        {
            _pendingBoundaryRefresh = false;
            EndConfirmation(restoreFocus: false);
            if (Reload(removedIndex >= 0 ? removedIndex : 0) && IsVisible)
                FocusSelectedRowOrSearch();
            else if (IsVisible)
                (_search.IsEnabled ? (Control)_search : _close).Focus();
        }
        else if (_pendingBoundaryRefresh) RefreshContentBoundary();
    }

    internal void RefreshContentBoundary()
    {
        if (Volatile.Read(ref _closed)) return;
        if (_busy) { _pendingBoundaryRefresh = true; return; }
        _pendingBoundaryRefresh = false;
        if (_frozen is { } frozen)
        {
            if (!ReadAllowedEntries(out IReadOnlyList<MediaRatingEntry> allowed)) return;
            if (!allowed.Contains(frozen))
            {
                EndConfirmation(restoreFocus: false);
                _entries = allowed;
                Filter();
                if (IsVisible) _search.Focus();
                return;
            }
            _entries = allowed;
            string query = _search.Text ?? string.Empty;
            Row[] visible = _entries.Select(entry => new Row(entry))
                .Where(row => row.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            _list.ItemsSource = visible;
            _list.SelectedItem = visible.FirstOrDefault(row => row.Entry == frozen);
            RefreshSummary();
            return;
        }
        Reload();
    }
}
