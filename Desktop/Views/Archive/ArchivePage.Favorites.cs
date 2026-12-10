using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Automation;
using Avalonia.Controls.Templates;
using Avalonia.Styling;
using MeowChan.Gallery;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan;

public partial class ArchivePage
{
    private event Action? FavoriteContentChanged;
    internal void RefreshFavoriteContentBoundary() => FavoriteContentChanged?.Invoke();

    internal Func<IReadOnlyList<FavoriteEntry>>? GetFavorites { get; set; }
    internal Func<IReadOnlyList<FavoriteEntry>?, CancellationToken, Task<FavoriteResolutionSnapshot>>? ResolveFavoriteAssets { get; set; }

    internal Func<FavoriteEntry, Task>? RemoveFavoriteAsync { get; set; }
    internal Func<IReadOnlyList<GalleryEntry>, GalleryEntryKey, Action, Task>? OpenFavoritesGallery { get; set; }
    private sealed record FavoriteOverviewState(int Scope, string Search, FavoriteAssetKey? Selected);
    internal static string FavoriteIdentity(FavoriteAssetKey key) =>
        key.MediaIdentifier + " · " + MediaVariantText.Label(key.Variant) + " · "
            + Texts.T("archive.media.sha256", key.Sha256);

    private sealed record FavoriteOverviewRow(FavoriteEntry Entry, bool Missing)
    {
        public string Label => (Missing ? Texts.T("viewer.favorites.missing") + " · " : string.Empty) + FavoriteLabel(Entry);
        public string Identity => FavoriteIdentity(Entry.Key);
    }

    private enum FavoriteScope { CurrentThread, SelectedThreads, FilteredThreads, All }

    internal Task OpenFavoritesOverviewAsync() => OpenFavoritesOverviewAsync(null);

    private async Task OpenFavoritesOverviewAsync(FavoriteOverviewState? restore)
    {
        if (_ended || GetFavorites == null || ResolveFavoriteAssets == null
            || (TopLevel.GetTopLevel(ArchiveReaderPane) ?? TopLevel.GetTopLevel(this)) is not Window owner) return;
        // An unreadable favorites file is refused with its own sentence (never an exception out of the click handler); the file is left as it is.
        try { _ = GetFavorites(); }
        catch (System.IO.InvalidDataException) { CaptureActionErrorReporter()(Texts.T("archive.favoritesUnreadable")); return; }
        ResourceId? currentThread = _selectedThread;
        ResourceId[] selectedThreads = FrozenArchiveSelection();
        var query = _appliedSearch ?? ArchiveSearchRequest.Create(_query);
        var eligibleUrls = CaptureExportWorkUrls(_workFilter, GetWorkSnapshots?.Invoke() ?? Array.Empty<ThreadWorkSnapshot>());
        // Modals plan MD3: the list-and-detail step; the title stands in the title bar only.
        Window dialog = MeowChan.Desktop.Controls.DialogWindow.Create(Texts.T("viewer.favorites.title"), DialogSize.L, modal: true);
        dialog.Name = "FavoritesOverviewDialog";
        ComboBox scope = new() { Name = "FavoritesScope", ItemsSource = new[]
        {
            Texts.T("viewer.favorites.current"), Texts.T("viewer.favorites.selected"),
            Texts.T("viewer.favorites.filtered"), Texts.T("viewer.favorites.all")
        }, SelectedIndex = restore?.Scope ?? 3, MinWidth = 210 };
        TextBox search = new MeowChan.Desktop.Controls.SearchBox { Text = restore?.Search, Name = "FavoritesSearch", PlaceholderText = Texts.T("viewer.favorites.search"), MinWidth = 180 };
        TextBlock summary = new() { Name = "FavoritesSummary", TextWrapping = TextWrapping.Wrap };
        Button clearSearch = new() { Name = "FavoritesClearSearch", Content = Texts.T("viewer.favorites.clearSearch"), IsVisible = false };
        // The empty state stands in the area of the list (rule 2.6); its sentence keeps the name FavoritesEmpty.
        MeowChan.Desktop.Controls.WorkspaceEmptyState emptyState = MeowChan.Desktop.Controls.WorkspaceEmptyState.Create("FavoritesEmptyState", string.Empty, clearSearch, sentenceName: "FavoritesEmpty");
        TextBlock empty = emptyState.Sentence!;
        emptyState.IsVisible = empty.IsVisible = false;
        ListBox list = new() { Name = "FavoritesList", SelectionMode = SelectionMode.Single };
        list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters = { new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) }
        });
        HashSet<FavoriteAssetKey> expandedDetails = new();
        list.ItemTemplate = new FuncDataTemplate<FavoriteOverviewRow>((row, _) =>
        {
            if (row == null) return new Panel();
            bool open = expandedDetails.Contains(row.Entry.Key);
            TextBlock label = new()
            {
                Name = "FavoriteRowLabel",
                Text = row.Label,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            MeowChan.Desktop.Controls.IconGlyph chevron = MeowChan.Desktop.Controls.WorkspaceIcons.CreateChevron(
                open ? MeowChan.Desktop.Controls.WorkspaceIcons.ChevronDown : MeowChan.Desktop.Controls.WorkspaceIcons.ChevronRight,
                compact: true);
            string detailsText = Texts.T("action.details");
            MeowChan.Desktop.Controls.DisclosureButton detailsToggle = new()
            {
                Name = "FavoriteRowDetailsToggle",
                Classes = { "disclosure" },
                IsChecked = open,
                VerticalAlignment = VerticalAlignment.Center,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = WorkspaceMetrics.Space4,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { new TextBlock { Text = detailsText, VerticalAlignment = VerticalAlignment.Center }, chevron }
                }
            };
            AutomationProperties.SetName(detailsToggle, detailsText + ", " + row.Label);
            SelectableTextBlock identity = new()
            {
                Name = "FavoriteRowDetails",
                Text = row.Identity,
                TextWrapping = TextWrapping.Wrap,
                Focusable = true,
                IsVisible = open,
                Margin = new Thickness(0, WorkspaceMetrics.Space4, 0, 0),
                Classes = { "workspace-meta", "tnum" }
            };
            AutomationProperties.SetLabeledBy(identity, detailsToggle);
            detailsToggle.PropertyChanged += (_, change) =>
            {
                if (change.Property != Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty) return;
                bool expanded = detailsToggle.IsChecked == true;
                if (expanded) expandedDetails.Add(row.Entry.Key);
                else expandedDetails.Remove(row.Entry.Key);
                identity.IsVisible = expanded;
                chevron.Role = expanded
                    ? MeowChan.Desktop.Controls.WorkspaceIcons.ChevronDown
                    : MeowChan.Desktop.Controls.WorkspaceIcons.ChevronRight;
            };
            Grid headerRow = new()
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = WorkspaceMetrics.Space8,
                Children = { label, detailsToggle }
            };
            Grid.SetColumn(detailsToggle, 1);
            StackPanel item = new() { Margin = new Thickness(4, 4), Children = { headerRow, identity } };
            AutomationProperties.SetName(item, row.Label);
            ToolTip.SetTip(item, row.Identity);
            return item;
        });
        Button view = new() { Name = "FavoritesView", Content = Texts.T("viewer.favorites.view") };
        MeowChan.Desktop.Controls.IconButtons.WithText(view, "eye");
        // A double click or Enter on a row runs the "View" button, refused exactly when the button is disabled.
        MeowChan.Desktop.Controls.ListRowActions.OnActivate(list, () =>
        {
            if (view.IsEnabled) view.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        });
        Button remove = new() { Name = "FavoritesRemove", Content = Texts.T("viewer.favorite.remove") };
        AutomationProperties.SetName(view, Texts.T("viewer.favorites.view"));
        AutomationProperties.SetName(remove, Texts.T("viewer.favorite.remove"));
        SelectableTextBlock status = new() { Name = "FavoritesStatus", TextWrapping = TextWrapping.Wrap, Focusable = true };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Assertive);
        TextBlock error = new() { Name = "FavoritesError", TextWrapping = TextWrapping.Wrap };
        Button retry = new() { Name = "FavoritesReload", Content = Texts.T("action.reload"), IsVisible = false };
        Border errorStrip = DialogFrame.ErrorStrip(error, out DialogFrame.ErrorDetails errorDetails, retry);
        // One message at a time, as before: failures in the local strip, notices in the footer.
        void Notice(string text)
        {
            status.Text = text; error.Text = string.Empty;
            errorDetails.Update(null);
            retry.IsVisible = false;
        }
        void FailWith(string key, Exception failure, bool canReload = false)
        {
            DialogErrorText presentation = FavoriteOverviewError(key, failure);
            status.Text = string.Empty; error.Text = presentation.Render();
            errorDetails.Update(presentation.Details);
            retry.IsVisible = canReload;
        }
        Button export = CommandBindings.CreateButton("favorites.export-originals", () => { });
        export.Name = "FavoritesExportOriginals";
        MeowChan.Desktop.Controls.IconButtons.WithText(export, CommandCatalog.Get("favorites.export-originals").Icon);
        Button close = new() { Content = Texts.T("action.close") };
        remove.Classes.Add("danger"); summary.Classes.Add("workspace-meta");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        // The search field takes the rest of the row up to the right column edge.
        Grid filters = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space8 };
        filters.Children.Add(scope); filters.Children.Add(search); Grid.SetColumn(search, 1);
        // Selection actions stay with the list; export always targets the shown set.
        WrapPanel selectionActions = new() { ItemSpacing = 8, LineSpacing = 8 };
        selectionActions.Children.Add(view); selectionActions.Children.Add(remove);
        StackPanel header = new() { Spacing = 12 };
        header.Children.Add(filters); header.Children.Add(summary);
        Grid content = new() { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = WorkspaceMetrics.Space12 };
        Grid results = new();
        results.Children.Add(list); results.Children.Add(emptyState);
        content.Children.Add(results);
        content.Children.Add(selectionActions); Grid.SetRow(selectionActions, 1);
        // Close is the way out (primary); the managing export action stands at the left edge (rule 2.1); the status keeps the full width above.
        Border footer = MeowChan.Desktop.Controls.DialogFooter.Build(close, null,
            new ScrollViewer { Content = status, MaxHeight = 96, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
            statusAbove: true, leading: new Control[] { export });
        // Scope and search stay fixed; the list keeps its own virtualized scrolling and fills the body exactly (fillBody).
        Grid layout = MeowChan.Desktop.Controls.DialogFrame.Build(header, MeowChan.Desktop.Controls.DialogFrame.Body(content), footer,
            errorStrip, fillBody: true);
        MeowChan.Desktop.Controls.DialogWindow.Frame(dialog, layout, modal: true);
        close.Click += (_, _) => dialog.Close();
        clearSearch.Click += (_, _) => { search.Text = string.Empty; search.Focus(); };
        MeowChan.Desktop.Controls.DialogEscape.Attach(dialog);

        // Nothing is listed until the first scope has loaded: the restored scope's name must not stand over the full list.
        FavoriteEntry[] scoped = Array.Empty<FavoriteEntry>();
        // A failed load is not an empty scope: the error strip stands alone, without the "no favorites" sentence under it.
        error.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBlock.TextProperty && !string.IsNullOrEmpty(error.Text) && scoped.Length == 0)
                emptyState.IsVisible = empty.IsVisible = clearSearch.IsVisible = false;
        };
        FavoriteEntry[] visible = Array.Empty<FavoriteEntry>();
        bool scopeLoading = true;
        bool actionRunning = false;
        FavoriteAssetKey? selection = restore?.Selected;
        GalleryEntry[]? galleryEntries = null;
        GalleryEntryKey? galleryStart = null;
        FavoriteOverviewState? returnState = null;
        HashSet<FavoriteAssetKey> missing = new();
        using CancellationTokenSource loading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        // The newest scope wins: changing the scope cancels the load that runs, waits until it has unwound and then loads the new one.
        LatestWinsLoad scopeLoads = new(loading.Token);
        HashSet<Task> operations = new();
        async Task TrackAsync(Task task)
        {
            operations.Add(task);
            try { await task; }
            finally { operations.Remove(task); }
        }
        dialog.Closed += (_, _) => loading.Cancel();
        void Render()
        {
            string term = search.Text?.Trim() ?? string.Empty;
            visible = string.IsNullOrEmpty(term) ? scoped : scoped.Where(entry =>
                FavoriteLabel(entry).Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            selection = (list.SelectedItem as FavoriteOverviewRow)?.Entry.Key ?? selection;
            FavoriteOverviewRow[] rows = visible.Select(entry => new FavoriteOverviewRow(entry, missing.Contains(entry.Key))).ToArray();
            list.ItemsSource = rows;
            list.SelectedItem = rows.FirstOrDefault(row => row.Entry.Key == selection);
            emptyState.IsVisible = empty.IsVisible = !scopeLoading && rows.Length == 0 && (scoped.Length > 0 || string.IsNullOrEmpty(error.Text));
            empty.Text = Texts.T(term.Length == 0 ? "viewer.favorites.emptyScope" : "viewer.favorites.noResults");
            clearSearch.IsVisible = emptyState.IsVisible && term.Length > 0;
            list.IsVisible = !emptyState.IsVisible;
            RefreshActions();
            summary.Text = Texts.T("viewer.favorites.count", scoped.Length, visible.Length);
        }
        void RefreshActions()
        {
            FavoriteOverviewRow? selected = list.SelectedItem as FavoriteOverviewRow;
            view.IsEnabled = !scopeLoading && !actionRunning && selected is { Missing: false } && OpenFavoritesGallery != null;
            remove.IsEnabled = !scopeLoading && !actionRunning && selected != null && RemoveFavoriteAsync != null;
            string exportLabel = Texts.T("viewer.favorites.exportShown", visible.Length);
            export.Content = exportLabel;
            AutomationProperties.SetName(export, exportLabel);
            string exportHint = Texts.Count("viewer.favorites.exportShownHint", visible.Length);
            ToolTip.SetTip(export, exportHint);
            AutomationProperties.SetHelpText(export, exportHint);
            clearSearch.IsEnabled = !actionRunning;
            export.IsEnabled = !scopeLoading && !actionRunning && visible.Length > 0;
            if (selected?.Missing == true) Notice(Texts.Count("viewer.favorites.unavailable", 1));
        }
        list.SelectionChanged += (_, _) => RefreshActions();
        // scopeChanged: the list of the scope that was shown is dropped at once (it must never stand under another scope's name while the new
        // one loads); a reload of the same scope (after a Remove) keeps its rows until the new ones are there.
        async Task LoadScopeAsync(bool scopeChanged = true)
        {
            if (loading.IsCancellationRequested) return;
            try
            {
                scopeLoading = true;
                if (scopeChanged) { scoped = Array.Empty<FavoriteEntry>(); missing = new HashSet<FavoriteAssetKey>(); }
                Render();
                Notice(Texts.T("viewer.favorites.loading"));
                FavoriteScope choice = (FavoriteScope)Math.Clamp(scope.SelectedIndex, 0, 3);
                FavoriteScopeLoad? loaded = await scopeLoads.RunAsync(async token =>
                {
                    HashSet<ResourceId>? threadIds = choice switch
                    {
                        FavoriteScope.CurrentThread => currentThread == null ? new HashSet<ResourceId>() : new HashSet<ResourceId> { currentThread },
                        FavoriteScope.SelectedThreads => selectedThreads.ToHashSet(),
                        FavoriteScope.FilteredThreads => await FilteredFavoriteThreadsAsync(query, eligibleUrls, token),
                        _ => null
                    };
                    FavoriteEntry[] current = GetFavorites().ToArray();
                    FavoriteEntry[] next = threadIds == null ? current : current.Where(entry => threadIds.Contains(entry.Key.Thread)).ToArray();
                    FavoriteResolutionSnapshot resolved = await ResolveFavoriteAssets(next, token);
                    return new FavoriteScopeLoad(next, resolved.Missing.Select(entry => entry.Key).ToHashSet());
                });
                // Null: a newer scope took over (it owns the state and the messages now) or the dialog closed.
                if (loaded == null || loading.IsCancellationRequested) return;
                scoped = loaded.Scoped;
                missing = loaded.Missing;
                Notice(missing.Count == 0 ? string.Empty : Texts.Count("viewer.favorites.unavailable", missing.Count));
                scopeLoading = false;
                Render();
            }
            catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
            catch (Exception ex) { FailWith("viewer.favorites.loadFailed", ex, canReload: true); scopeLoading = false; Render(); }
        }
        retry.Click += async (_, _) =>
        {
            if (!retry.IsVisible || scopeLoading || actionRunning || loading.IsCancellationRequested) return;
            scope.Focus();
            await TrackAsync(LoadScopeAsync(scopeChanged: false));
        };
        scope.SelectionChanged += async (_, _) => await TrackAsync(LoadScopeAsync());
        search.PropertyChanged += (_, args) => { if (args.Property == TextBox.TextProperty) Render(); };
        export.Click += async (_, _) => await TrackAsync(ExportAsync());
        async Task ExportAsync()
        {
            if (loading.IsCancellationRequested || scopeLoading || actionRunning || visible.Length == 0 || ResolveFavoriteAssets == null) return;
            FavoriteEntry[] frozen = visible.ToArray();
            string label = scope.SelectedItem?.ToString() ?? Texts.T("viewer.favorites.all");
            if (!string.IsNullOrWhiteSpace(search.Text)) label += " · " + Texts.T("viewer.favorites.searchApplied");
            actionRunning = true; RefreshActions();
            try
            {
                FavoriteResolutionSnapshot resolved = await ResolveFavoriteAssets(frozen, loading.Token);
                await OpenOriginalExportAsync(resolved.Available, export, resolved.Missing.Count, label);
            }
            catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
            catch (Exception ex) { FailWith("viewer.favorites.exportFailed", ex); }
            finally { actionRunning = false; RefreshActions(); }
        }
        remove.Click += async (_, _) => await TrackAsync(RemoveAsync());
        async Task RemoveAsync()
        {
            if (loading.IsCancellationRequested || scopeLoading || actionRunning || list.SelectedItem is not FavoriteOverviewRow selected || RemoveFavoriteAsync == null) return;
            int index = list.SelectedIndex;
            actionRunning = true; RefreshActions();
            Notice(string.Empty);
            try
            {
                await RemoveFavoriteAsync(selected.Entry);
                expandedDetails.Remove(selected.Entry.Key);
                await LoadScopeAsync(scopeChanged: false);
                if (list.ItemCount > 0) list.SelectedIndex = Math.Min(index, list.ItemCount - 1);
                selection = (list.SelectedItem as FavoriteOverviewRow)?.Entry.Key;
            }
            catch (Exception failure) { FailWith("viewer.favorites.removeFailed", failure); }
            finally { actionRunning = false; RefreshActions(); }
        }
        view.Click += async (_, _) => await TrackAsync(ViewAsync());
        async Task ViewAsync()
        {
            if (loading.IsCancellationRequested || scopeLoading || actionRunning || list.SelectedItem is not FavoriteOverviewRow selected || OpenFavoritesGallery == null) return;
            FavoriteEntry[] frozen = visible.ToArray();
            returnState = new FavoriteOverviewState(scope.SelectedIndex, search.Text ?? string.Empty, selected.Entry.Key);
            actionRunning = true; RefreshActions();
            try
            {
                FavoriteResolutionSnapshot resolved = await ResolveFavoriteAssets(frozen, loading.Token);
                galleryEntries = resolved.Available.Select(item =>
                {
                    MediaAssetReference asset = item.Manifest.FindById(item.AssetId)!;
                    return new GalleryEntry(new GalleryAssetKey(item.Key.Thread, item.Manifest.Directory, item.AssetId),
                        item.Manifest, asset, null, null, !asset.IsCurrent, true);
                }).ToArray();
                galleryStart = galleryEntries.FirstOrDefault(entry => FavoriteAssetKey.From(entry.Key.Thread, entry.Asset) == selected.Entry.Key)?.EntryKey;
                if (galleryStart == null)
                {
                    missing.Add(selected.Entry.Key); Render();
                    Notice(Texts.Count("viewer.favorites.unavailable", 1));
                    return;
                }
                dialog.Close();
            }
            catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
            catch (Exception failure) { FailWith("viewer.favorites.openFailed", failure); }
            finally { actionRunning = false; RefreshActions(); }
        }
        void RefreshOverview()
        {
            if (loading.IsCancellationRequested) return;
            scoped = [];
            visible = [];
            Render();
            OpenActions.Start(() => TrackAsync(LoadScopeAsync()), "archive.favorites.refresh");
        }
        FavoriteContentChanged += RefreshOverview;
        Render();
        try
        {
            Task shown = dialog.ShowDialog(owner);
            await TrackAsync(LoadScopeAsync());
            await shown;
        }
        finally
        {
            FavoriteContentChanged -= RefreshOverview;
            // Closing a window does not await its async event handlers. Drain every consumer before disposing the source.
            loading.Cancel();
            await Task.WhenAll(operations.ToArray());
        }
        if (galleryStart != null && galleryEntries != null && OpenFavoritesGallery != null && !_ended)
            await OpenFavoritesGallery(galleryEntries, galleryStart, () => { if (!_ended) OpenActions.Start(() => OpenFavoritesOverviewAsync(returnState), "archive.favorites.open"); });
    }

    /// <summary>What one finished scope load publishes: the favorites in the scope and which of those have no intact original.</summary>
    private sealed record FavoriteScopeLoad(FavoriteEntry[] Scoped, HashSet<FavoriteAssetKey> Missing);

    internal static DialogErrorText FavoriteOverviewError(string key, Exception failure) =>
        DialogErrorText.FromException(key, failure);

    private async Task<HashSet<ResourceId>> FilteredFavoriteThreadsAsync(MeowChan.Archive.ArchiveSearchRequest query,
        IReadOnlySet<string>? eligibleUrls, CancellationToken token)
    {
        if (_openReader == null) return new HashSet<ResourceId>();
        await using var reader = await _openReader(token);
        return (await ResolveExportResultIdsAsync(reader, query, eligibleUrls, token)).ToHashSet();
    }

    private static string FavoriteLabel(FavoriteEntry entry) =>
        entry.Key.Thread.Source + " /" + entry.Key.Thread.Board + "/ " + entry.Key.Thread.Thread + " · " +
        (entry.OriginalFileName ?? entry.Key.MediaIdentifier) + " · " + SizeText.Format(entry.Length);

    internal Func<(IReadOnlyDictionary<FavoriteAssetKey, int> Ratings, IReadOnlyDictionary<FavoriteAssetKey, string> Labels)>? ReadSidecarExportRatings { get; set; }
    internal Func<FavoriteExportAsset, bool>? AllowsSidecarExport { get; set; }
    internal Action<FavoriteExportAsset, Action?>? PublishFavoriteOriginal { get; set; }
    internal string? FavoriteExportContentStagingDirectory { get; set; }

    internal async Task OpenOriginalExportAsync(IReadOnlyList<FavoriteExportAsset> frozenAssets, Control? origin = null,
        int missingCount = 0, string? scopeLabel = null)
    {
        Window? owner = TopLevel.GetTopLevel(origin ?? ArchiveReaderPane) as Window
            ?? TopLevel.GetTopLevel(this) as Window;
        if (owner == null) return;
        FavoriteExportAsset[] distinct = frozenAssets.DistinctBy(asset => asset.Key)
            .Where(asset => AllowsSidecarExport?.Invoke(asset) != false).ToArray();
        FavoriteExportAsset[] assets = distinct
            .Where(asset => string.Equals(asset.Key.Variant, "original", StringComparison.Ordinal)
                && asset.Manifest.FindById(asset.AssetId)?.PreviewOnly != true)
            .ToArray();
        missingCount += distinct.Length - assets.Length;
        // Modals plan MD3: the form step; the title stands in the title bar only.
        Window dialog = MeowChan.Desktop.Controls.DialogWindow.Create(Texts.T("export.dialog.title"), DialogSize.M, modal: true, maximize: false);
        // The same Export header as the thread dialog: files have one format, so both choices show as text.
        ExportChoiceField format = new("OriginalExportFormat");
        format.Set(Texts.T("export.format"), new[] { new ExportChoiceField.Option("originals", Texts.T("export.format.originals")) }, "originals", true);
        ExportChoiceField scope = new("OriginalExportScope");
        string scopeText = Texts.Count("viewer.export.scope", assets.Length + missingCount, scopeLabel ?? Texts.T("viewer.export.single"), assets.Length + missingCount);
        scope.Set(Texts.T("export.scope"), new[] { new ExportChoiceField.Option("files", scopeText) }, "files", true);
        WrapPanel choices = new() { Name = "OriginalExportChoices", ItemSpacing = WorkspaceMetrics.Space16, LineSpacing = WorkspaceMetrics.Space8 };
        choices.Children.Add(format); choices.Children.Add(scope);
        TextBox destination = new() { Name = "OriginalExportDestination", IsReadOnly = true, PlaceholderText = Texts.T("viewer.export.destination") };
        TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
        TextBlock error = new() { Name = "OriginalExportError", TextWrapping = TextWrapping.Wrap };
        // One message at a time, as before: failures in the local strip, notices in the footer.
        void Notice(string text) { status.Text = text; error.Text = string.Empty; }
        void Fail(string text) { status.Text = string.Empty; error.Text = text; }
        // Unavailable originals are named once, in the warning banner; the footer only says when there is nothing at all to export.
        if (assets.Length == 0 && missingCount == 0) status.Text = Texts.T("viewer.export.empty");
        Button browse = CommandBindings.CreateButton("export.browse-parent", () => { }, iconWithLabel: true);
        browse.Name = "OriginalExportBrowse";
        browse.IsEnabled = assets.Length > 0;
        Button openFolder = CommandBindings.CreateButton("location.open-folder", () => { }, iconWithLabel: true);
        Button start = CommandBindings.CreateButton("export.start-originals", () => { });
        start.Name = "OriginalExportStart";
        if (System.IO.Directory.Exists(LastExportDirectoryPreference)) destination.Text = LastExportDirectoryPreference;
        start.IsEnabled = assets.Length > 0 && !string.IsNullOrEmpty(destination.Text);
        openFolder.IsEnabled = !string.IsNullOrEmpty(destination.Text);
        Button cancel = CommandBindings.CreateButton("export.close", () => { });
        cancel.Name = "OriginalExportClose";
        cancel.Classes.Add("subtle"); start.Classes.Add("primary");
        TextBlock hint = new() { Text = Texts.T("export.originalHint"), TextWrapping = TextWrapping.Wrap };
        hint.Classes.Add("workspace-help");
        CheckBox writeSidecar = OriginalExportOption("OriginalExportHydrusSidecar", "export.sidecar.write");
        CheckBox privateTags = OriginalExportOption("OriginalExportPrivateTags", "export.sidecar.privateTags");
        privateTags.IsEnabled = _loadPrivateTags != null;
        CheckBox sourceTags = OriginalExportOption("OriginalExportSourceTags", "export.sidecar.sourceTags");
        sourceTags.IsEnabled = _sourceTagSuggestions.Read != null && assets.Any(asset => BooruMediaIdentity.IsBooruThread(asset.Key.Thread));
        writeSidecar.IsEnabled = assets.Length > 0 && (privateTags.IsEnabled || sourceTags.IsEnabled);
        bool sidecarAvailable = writeSidecar.IsEnabled;
        CheckBox writeXmp = OriginalExportOption("OriginalExportDigiKamXmp", "export.sidecar.digikam");
        bool xmpAvailable = assets.Length > 0;
        writeXmp.IsEnabled = xmpAvailable;
        CheckBox ratingsOption = OriginalExportOption("OriginalExportRating", "export.sidecar.rating");
        CheckBox labelsOption = OriginalExportOption("OriginalExportColorLabel", "export.sidecar.label");
        ratingsOption.IsEnabled = labelsOption.IsEnabled = ReadSidecarExportRatings != null;
        TextBlock sidecarHint = new() { Text = Texts.T("export.sidecar.chooseTags"), TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
        TextBlock pairLimitLabel = new() { Text = Texts.T("export.sidecar.pairLimit"), TextWrapping = TextWrapping.Wrap };
        pairLimitLabel.Classes.Add("workspace-field-label");
        SettingsNumberInput pairLimit = new()
        {
            Minimum = OriginalExportSidecarOptions.MinPairLimit, Maximum = OriginalExportSidecarOptions.MaxPairLimit,
            Value = OriginalExportSidecarOptions.DefaultPairLimit, Increment = 1, FormatString = "0"
        };
        AutomationProperties.SetAutomationId(pairLimit, "OriginalExportSidecarPairLimit");
        AutomationProperties.SetLabeledBy(pairLimit, pairLimitLabel);
        StackPanel sidecarFields = new() { Spacing = WorkspaceMetrics.Space4, IsVisible = false, Children = { sidecarHint, privateTags, sourceTags, ratingsOption, labelsOption, pairLimitLabel, pairLimit } };
        void RefreshSidecarFields()
        {
            bool xmp = writeXmp.IsChecked == true;
            sidecarFields.IsVisible = xmp || writeSidecar.IsChecked == true;
            ratingsOption.IsVisible = labelsOption.IsVisible = xmp;
            sidecarHint.Text = Texts.T(xmp ? "export.sidecar.xmpHint" : "export.sidecar.chooseTags");
        }
        writeSidecar.IsCheckedChanged += (_, _) =>
        {
            if (writeSidecar.IsChecked == true) writeXmp.IsChecked = false;
            RefreshSidecarFields();
        };
        writeXmp.IsCheckedChanged += (_, _) =>
        {
            if (writeXmp.IsChecked == true) writeSidecar.IsChecked = false;
            RefreshSidecarFields();
        };
        Border unavailable = MeowChan.Desktop.Controls.DialogSections.WarningBanner(Texts.Count("viewer.favorites.unavailable", missingCount));
        unavailable.IsVisible = missingCount > 0;
        StackPanel content = new() { Spacing = WorkspaceMetrics.Space12 };
        // Said before the export starts: a filename template renames the copies (a file it cannot name safely keeps its name).
        if (ExportFilenameTemplate?.Invoke() is { Length: > 0 } activeTemplate)
        {
            TextBlock templateNote = new() { Name = "OriginalExportFilenameTemplateNote", Text = Texts.T("export.filenameTemplateNote", activeTemplate),
                TextWrapping = TextWrapping.Wrap };
            templateNote.Classes.Add("workspace-help");
            content.Children.Add(templateNote);
        }
        RefreshSidecarFields();
        content.Children.Add(hint); content.Children.Add(unavailable);
        // Hydrus and digiKam sidecars exclude each other (checking one clears the other): one options card, its detail fields below.
        content.Children.Add(MeowChan.Desktop.Controls.DialogSections.Section(null, new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { writeSidecar, writeXmp, sidecarFields } }));
        Grid targetRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8, Children = { destination, browse } };
        Grid.SetColumn(browse, 1);
        StackPanel targetField = MeowChan.Desktop.Controls.DialogSections.Field(Texts.T("export.target"), targetRow);
        AutomationProperties.SetLabeledBy(destination, (TextBlock)targetField.Children[0]);
        content.Children.Add(MeowChan.Desktop.Controls.DialogSections.Section(null, targetField));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        // Start is the primary action; Close stays beside it; Open folder is a managing action at the left edge (rule 2.1); the status keeps the full width above.
        Border footer = MeowChan.Desktop.Controls.DialogFooter.Build(start, new Control[] { cancel },
            new ScrollViewer { Content = status, MaxHeight = 140, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
            statusAbove: true, leading: new Control[] { openFolder });
        MeowChan.Desktop.Controls.DialogWindow.Frame(dialog, MeowChan.Desktop.Controls.DialogFrame.Build(choices, MeowChan.Desktop.Controls.DialogFrame.Body(content), footer,
            MeowChan.Desktop.Controls.DialogFrame.ErrorStrip(error)), modal: true);
        using CancellationTokenSource run = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken token = run.Token;
        bool CanUpdateDialog() => dialog.IsVisible && !token.IsCancellationRequested;
        bool running = false;
        bool exportStarted = false;
        bool CanEditExport() => !running && !exportStarted && CanUpdateDialog();
        dialog.Closing += (_, args) =>
        {
            if (!running) return;
            args.Cancel = true;
            run.Cancel();
        };
        void RevokeExport()
        {
            if (AllowsSidecarExport is null || assets.All(AllowsSidecarExport)) return;
            run.Cancel();
            dialog.Content = null;
            if (!running) dialog.Close();
        }
        FavoriteContentChanged += RevokeExport;
        dialog.Closed += (_, _) => { FavoriteContentChanged -= RevokeExport; run.Cancel(); };
        // Escape stops a running copy first (a local cancel), then closes the dialog.
        MeowChan.Desktop.Controls.DialogEscape.Attach(dialog, tryCancelLocal: () =>
        {
            if (!running) return false;
            run.Cancel();
            return true;
        });
        openFolder.Click += async (_, _) =>
        {
            string? path = destination.Text;
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                if (OpenExportFolder != null) await OpenExportFolder(path);
                else _openFolder?.Invoke(path);
            }
            catch (Exception ex) { Fail(Texts.T("export.openFailed", ex.Message)); }
        };
        browse.Click += async (_, _) =>
        {
            if (!browse.IsEnabled || !CanEditExport()) return;
            bool canStart = start.IsEnabled;
            browse.IsEnabled = start.IsEnabled = false;
            try
            {
                LocalFolderPickResult result;
                try { result = await LocalFolderPicker.PickAsync(owner.StorageProvider, Texts.T("viewer.export.destination")); }
                catch (Exception ex) { result = new(LocalFolderPickStatus.Failed, Error: ex.Message); }
                if (!CanEditExport()) return;
                switch (result.Status)
                {
                    case LocalFolderPickStatus.Unavailable: Fail(Texts.T("settings.pickerUnavailable")); return;
                    case LocalFolderPickStatus.NonLocal: Fail(Texts.T("settings.pickerLocalOnly")); return;
                    case LocalFolderPickStatus.Failed: Fail(Texts.T("settings.pickerFailed", result.Error)); return;
                }
                if (result is not { Status: LocalFolderPickStatus.Selected, Path: { } path }) return;
                try { await RememberExportDirectoryAsync(path); }
                catch (Exception ex)
                {
                    if (CanEditExport()) Fail(Texts.T("export.rememberDirectoryFailed", ex.Message));
                    return;
                }
                if (!CanEditExport()) return;
                destination.Text = path;
                canStart = true;
                openFolder.IsEnabled = true;
                error.Text = string.Empty;
            }
            finally
            {
                if (CanEditExport())
                {
                    browse.IsEnabled = true;
                    start.IsEnabled = canStart;
                }
            }
        };
        start.Click += async (_, _) =>
        {
            if (!CanEditExport() || !start.IsEnabled || string.IsNullOrWhiteSpace(destination.Text)) return;
            bool xmp = writeXmp.IsChecked == true;
            bool withSidecar = xmp || writeSidecar.IsChecked == true;
            bool withRatings = xmp && ratingsOption.IsChecked == true;
            bool withLabels = xmp && labelsOption.IsChecked == true;
            if (withSidecar && privateTags.IsChecked != true && sourceTags.IsChecked != true && !withRatings && !withLabels)
            {
                Fail(Texts.T(xmp ? "export.sidecar.chooseXmpFields" : "export.sidecar.chooseTags"));
                (privateTags.IsEnabled ? privateTags : sourceTags.IsEnabled ? sourceTags : ratingsOption).Focus();
                return;
            }
            int limit = OriginalExportSidecarOptions.DefaultPairLimit;
            if (withSidecar && (!int.TryParse(pairLimit.Text, System.Globalization.NumberStyles.Integer, pairLimit.NumberFormat, out limit)
                || limit is < OriginalExportSidecarOptions.MinPairLimit or > OriginalExportSidecarOptions.MaxPairLimit))
            {
                Fail(Texts.T("budgets.range", pairLimitLabel.Text, OriginalExportSidecarOptions.MinPairLimit, OriginalExportSidecarOptions.MaxPairLimit));
                pairLimit.Focus();
                return;
            }
            running = true; start.IsEnabled = browse.IsEnabled = openFolder.IsEnabled = false;
            writeSidecar.IsEnabled = writeXmp.IsEnabled = sidecarFields.IsEnabled = false;
            CommandBindings.Apply(cancel, "export.cancel");
            cancel.Focus();
            Notice(Texts.T("viewer.export.running"));
            try
            {
                OriginalExportSidecarOptions? sidecar = null;
                if (withSidecar)
                {
                    PrivateTagStoreSnapshot? own = null;
                    if (privateTags.IsChecked == true)
                    {
                        if (_loadPrivateTags?.Invoke() is not { State: PrivateTagLoadState.Ready, Snapshot: { } snapshot })
                        { Fail(Texts.T("tags.unavailable")); return; }
                        own = snapshot;
                    }
                    BooruCatalogSnapshot? source = null;
                    if (sourceTags.IsChecked == true)
                    {
                        if (_sourceTagSuggestions.Read is { } read)
                            source = await Task.Run(read, run.Token);
                        if (source == null) { Fail(Texts.T("booru.media.details.unavailable")); return; }
                    }
                    IReadOnlyDictionary<FavoriteAssetKey, int>? ratings = null;
                    IReadOnlyDictionary<FavoriteAssetKey, string>? labels = null;
                    if ((withRatings || withLabels) && ReadSidecarExportRatings is { } readRatings)
                        (ratings, labels) = await Task.Run(readRatings, run.Token);
                    sidecar = new OriginalExportSidecarOptions(limit, own, source, xmp, withRatings ? ratings : null,
                        withLabels ? labels : null, AllowsSidecarExport);
                }
                exportStarted = true;
                FavoriteExportResult result = await FavoriteOriginalExporter.ExportAsync(assets, destination.Text,
                    ExportFilenameTemplate?.Invoke(), sidecar, run.Token, PublishFavoriteOriginal, FavoriteExportContentStagingDirectory);
                List<string> summary = [Texts.T("viewer.export.result", result.Copied, result.AlreadyExists,
                    result.Missing + missingCount, result.Failed, result.Cancelled)];
                foreach (FavoriteExportItem item in result.Items)
                    if (item.PreservedSidecarPath is { } path)
                        summary.Add(Texts.T("export.sidecar.preserved", path));
                Notice(string.Join('\n', summary));
                if (!run.IsCancellationRequested)
                {
                    BackgroundNotification?.Invoke(new SystemNotificationRequest(
                        SystemNotificationKind.Export,
                        Texts.T("systemNotify.export.title"),
                        Texts.T("systemNotify.export.originalsBody", result.Copied),
                        Tag: "export:originals"));
                }
                // As in the thread dialog: after the copy Close is the primary action (Start stays spent).
                start.Classes.Set("primary", false);
                cancel.Classes.Set("subtle", false);
                cancel.Classes.Set("primary", true);
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested) { Notice(Texts.T("viewer.export.cancelled")); }
            catch (Exception ex) { Fail(ex.Message); }
            finally
            {
                running = false;
                if (dialog.Content is null) dialog.Close();
                CommandBindings.Apply(cancel, "export.close");
                bool canEdit = CanEditExport();
                sidecarFields.IsEnabled = canEdit;
                writeSidecar.IsEnabled = sidecarAvailable && sidecarFields.IsEnabled;
                writeXmp.IsEnabled = xmpAvailable && sidecarFields.IsEnabled;
                start.IsEnabled = canEdit;
                browse.IsEnabled = assets.Length > 0 && canEdit;
                openFolder.IsEnabled = !string.IsNullOrWhiteSpace(destination.Text);
            }
        };
        cancel.Click += (_, _) => { if (running) run.Cancel(); else dialog.Close(); };
        dialog.Opened += (_, _) => (browse.IsEnabled ? browse : cancel).Focus();
        await dialog.ShowDialog(owner);
    }

    private static CheckBox OriginalExportOption(string id, string textKey)
    {
        CheckBox option = new() { Content = new TextBlock { Text = Texts.T(textKey), TextWrapping = TextWrapping.Wrap } };
        AutomationProperties.SetAutomationId(option, id);
        AutomationProperties.SetName(option, Texts.T(textKey));
        return option;
    }
}
