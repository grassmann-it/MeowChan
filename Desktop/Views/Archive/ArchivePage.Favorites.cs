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
    internal Func<bool>? ArchiveDialogPixelsReady { get; set; }
    internal Func<GalleryFitPreferences>? ArchiveDialogFit { get; set; }
    internal ReaderInlineVideoController? ArchiveDialogVideo { get; set; }
    internal Func<Func<ResourceId, bool>>? SnapshotArchiveDialogContent { get; set; }
    private bool CanShowArchiveDialogMedia => !_ended && !_readerView.HideMedia && ArchiveDialogPixelsReady?.Invoke() != false;

    internal static string FavoriteIdentity(FavoriteAssetKey key) =>
        key.MediaIdentifier + " · " + MediaVariantText.Label(key.Variant) + " · "
            + Texts.T("archive.media.sha256", key.Sha256);

    private enum FavoriteScope { CurrentThread, SelectedThreads, FilteredThreads, All }

    internal Task OpenFavoritesOverviewAsync() => OpenFavoritesOverviewAsync(null);

    // A native sheet may deliver Closed after the modal task has unwound during
    // owner shutdown. Stop on whichever happens first, while the caller still
    // owns the cancellation source and preview controls.
    internal static async Task RunFavoriteDialogAsync(Window dialog, Func<Task> show, Action stop)
    {
        bool stopped = false;
        void Stop(object? sender, EventArgs args)
        {
            if (stopped) return;
            stopped = true;
            dialog.Closed -= Stop;
            stop();
        }

        dialog.Closed += Stop;
        try { await show(); }
        finally { Stop(dialog, EventArgs.Empty); }
    }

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
        emptyState.MaxWidth = double.PositiveInfinity;
        emptyState.HorizontalAlignment = HorizontalAlignment.Stretch;
        clearSearch.HorizontalAlignment = HorizontalAlignment.Stretch;
        clearSearch.HorizontalContentAlignment = HorizontalAlignment.Center;
        TextBlock empty = emptyState.Sentence!;
        emptyState.IsVisible = empty.IsVisible = false;
        InspectorMediaGrid list = new() { Name = "FavoritesList" };
        list.ConfigureDialogItems(_thumbnailGate);
        list.PreviewAllowed = _ => CanShowArchiveDialogMedia;
        AutomationProperties.SetName(list, Texts.T("viewer.favorites.title"));
        AutomationProperties.SetName(scope, Texts.T("rules.scopeKind"));
        AutomationProperties.SetName(search, Texts.T("viewer.favorites.search"));
        using DialogMediaStage stage = new("FavoritesStage", list, _thumbnailGate, ArchiveDialogFit?.Invoke() ?? new(),
            "archive", ArchiveDialogVideo, openPicture: true);
        using IDisposable? privacy = _archiveLocalPreview?.AttachTo(dialog);
        DialogMediaDetails details = new("FavoriteRowDetails");
        Button view = new() { Name = "FavoritesView", Content = Texts.T("viewer.favorites.view") };
        IconButtons.WithText(view, "eye");
        list.DialogActivate = () =>
        {
            if (view.IsEnabled) view.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        };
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
        export.Classes.Add("primary");
        remove.Classes.Add("danger");
        summary.Classes.Add("workspace-meta");
        Grid filters = new() { ColumnDefinitions = new("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space8 };
        filters.Children.Add(scope); filters.Children.Add(search); Grid.SetColumn(search, 1);
        StackPanel header = new() { Spacing = WorkspaceMetrics.Space8, Children = { filters, summary } };
        Grid results = new() { Children = { list, emptyState } };
        Grid content = new()
        {
            RowDefinitions = new("0,*,Auto"), RowSpacing = WorkspaceMetrics.Space8, Children = { results, details }
        };
        Grid.SetRow(results, 1);
        Grid.SetRow(details, 2);
        stage.HostAbove(content, 0, stageWeight: 2);
        Border footer = DialogFooter.Build(export, [close],
            new ScrollViewer { Content = status, MaxHeight = 96, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
            statusAbove: true, leading: [view, remove], order: DialogButtonOrder.PrimaryRight);
        // Scope and search stay fixed; the list keeps its own virtualized scrolling and fills the body exactly (fillBody).
        Grid layout = MeowChan.Desktop.Controls.DialogFrame.Build(header, MeowChan.Desktop.Controls.DialogFrame.Body(content), footer,
            errorStrip, fillBody: true);
        MeowChan.Desktop.Controls.DialogWindow.Frame(dialog, layout, modal: true);
        close.Click += (_, _) => dialog.Close();
        clearSearch.Click += (_, _) => { search.Text = string.Empty; search.Focus(); };
        DialogEscape.Attach(dialog, stage.Dismiss);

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
        IReadOnlyDictionary<FavoriteAssetKey, GalleryEntry> previews = new Dictionary<FavoriteAssetKey, GalleryEntry>();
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
        void StopOverview()
        {
            loading.Cancel();
            list.SetDecodePaused(true);
            stage.Clear();
        }
        FavoriteEntry? SelectedFavorite() => (list.SelectedItem as InspectorDialogMediaItem)?.Value as FavoriteEntry;
        string FileName(FavoriteEntry favorite) => favorite.OriginalFileName
            ?? previews.GetValueOrDefault(favorite.Key)?.Asset.RequestedFileName ?? Texts.T("filename.search.unknown");
        string Label(FavoriteEntry favorite) =>
            $"{favorite.Key.Thread.Source} /{favorite.Key.Thread.Board}/ {favorite.Key.Thread.Thread} · {FileName(favorite)}";
        string ThreadCaption(FavoriteEntry favorite, string? title = null) =>
            ThreadTitlePresentation.WithBoard(favorite.Key.Thread, ThreadTitlePresentation.Display(favorite.Key.Thread, title));
        void Render()
        {
            bool detailsExpanded = details.IsExpanded;
            string term = search.Text?.Trim() ?? string.Empty;
            visible = term.Length == 0 ? scoped : scoped.Where(entry =>
                Label(entry).Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            selection = SelectedFavorite()?.Key ?? selection;
            InspectorDialogMediaItem[] rows = visible.Select(entry => new InspectorDialogMediaItem(entry, FileName(entry), ThreadCaption(entry),
                Status: missing.Contains(entry.Key) ? Texts.T("viewer.favorites.missing") : null)
            {
                Preview = previews.GetValueOrDefault(entry.Key),
                ReadThreadCaption = async token => await ReadArchiveDialogTitleAsync(entry.Key.Thread, null, token) is { } title
                    ? ThreadCaption(entry, title) : null
            }).ToArray();
            int selectedIndex = Array.FindIndex(visible, entry => entry.Key == selection);
            list.SetDialogItems(rows, selectedIndex);
            emptyState.IsVisible = empty.IsVisible = !scopeLoading && rows.Length == 0 && (scoped.Length > 0 || string.IsNullOrEmpty(error.Text));
            empty.Text = Texts.T(term.Length == 0 ? "viewer.favorites.emptyScope" : "viewer.favorites.noResults");
            clearSearch.IsVisible = emptyState.IsVisible && term.Length > 0;
            list.IsVisible = rows.Length > 0;
            list.SetDecodePaused(rows.Length == 0 || loading.IsCancellationRequested);
            RefreshActions();
            if (selectedIndex >= 0 && detailsExpanded) details.IsExpanded = true;
            summary.Text = Texts.T("viewer.favorites.count", scoped.Length, visible.Length);
        }
        void RefreshActions()
        {
            FavoriteEntry? selected = SelectedFavorite();
            bool selectedMissing = selected != null && missing.Contains(selected.Key);
            view.IsEnabled = !scopeLoading && !actionRunning && selected != null && !selectedMissing && OpenFavoritesGallery != null;
            string? identity = null;
            if (selected != null)
            {
                string mediaId = selected.Key.MediaIdentifier;
                string assetId = previews.GetValueOrDefault(selected.Key)?.Asset.AssetId ?? mediaId;
                identity = ThreadCaption(selected) + " · " + FileName(selected) + " · " + SizeText.Format(selected.Length) + Environment.NewLine
                    + (assetId == mediaId ? string.Empty : assetId + " · ") + FavoriteIdentity(selected.Key);
            }
            details.Present(identity, selected == null ? null : FileName(selected));
            remove.IsEnabled = !scopeLoading && !actionRunning && selected != null && RemoveFavoriteAsync != null;
            string exportLabel = Texts.T("viewer.favorites.exportShown", visible.Length);
            export.Content = exportLabel;
            AutomationProperties.SetName(export, exportLabel);
            string exportHint = Texts.Count("viewer.favorites.exportShownHint", visible.Length);
            ToolTip.SetTip(export, exportHint);
            AutomationProperties.SetHelpText(export, exportHint);
            clearSearch.IsEnabled = !actionRunning;
            export.IsEnabled = !scopeLoading && !actionRunning && visible.Length > 0;
            if (selectedMissing) Notice(Texts.Count("viewer.favorites.unavailable", 1));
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
                if (scopeChanged)
                {
                    scoped = [];
                    missing = [];
                    previews = new Dictionary<FavoriteAssetKey, GalleryEntry>();
                }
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
                    Func<ResourceId, bool>? allowsContent = SnapshotArchiveDialogContent?.Invoke();
                    CompiledPostFilters filters = _postFilter.Filters;
                    FavoriteResolutionSnapshot resolved = await ResolveFavoriteAssets(next, token);
                    var allowedPreviews = await Task.Run(() => FavoritePreviewsAsync(resolved, allowsContent, filters, token), token);
                    return new FavoriteScopeLoad(next, resolved.Missing.Select(entry => entry.Key).ToHashSet(), allowedPreviews);
                });
                // Null: a newer scope took over (it owns the state and the messages now) or the dialog closed.
                if (loaded == null || loading.IsCancellationRequested) return;
                scoped = loaded.Scoped;
                missing = loaded.Missing;
                previews = loaded.Previews;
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
        stage.IsFavorite = entry => IsArchiveFavorite?.Invoke(entry) == true;
        stage.ToggleFavoriteAsync = entry =>
        {
            var key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
            return SelectedFavorite()?.Key == key ? TrackAsync(RemoveAsync()) : Task.CompletedTask;
        };
        stage.ReadRating = entry => GetMediaRating?.Invoke(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset));
        stage.WriteRatingAsync = async (entry, rating) =>
        {
            if (SetMediaRatingAsync == null || loading.IsCancellationRequested || !CanShowArchiveDialogMedia) return;
            var key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
            if (SelectedFavorite()?.Key != key || CanChangeMediaRating?.Invoke(key) != true) return;
            try { await SetMediaRatingAsync(key, rating); }
            catch (Exception error) when (error is not OutOfMemoryException) { FailWith("media.rating.error.save", error); }
        };
        stage.EnableDecisions();
        remove.Click += async (_, _) => await TrackAsync(RemoveAsync());
        async Task RemoveAsync()
        {
            if (loading.IsCancellationRequested || scopeLoading || actionRunning || SelectedFavorite() is not { } selected || RemoveFavoriteAsync == null) return;
            int index = list.SelectedIndex;
            actionRunning = true; RefreshActions();
            Notice(string.Empty);
            try
            {
                await RemoveFavoriteAsync(selected);
                await LoadScopeAsync(scopeChanged: false);
                if (list.ItemCount > 0) list.SelectedIndex = Math.Min(index, list.ItemCount - 1);
                selection = SelectedFavorite()?.Key;
            }
            catch (Exception failure) { FailWith("viewer.favorites.removeFailed", failure); }
            finally { actionRunning = false; RefreshActions(); }
        }
        view.Click += async (_, _) => await TrackAsync(ViewAsync());
        async Task ViewAsync()
        {
            if (loading.IsCancellationRequested || scopeLoading || actionRunning || SelectedFavorite() is not { } selected || OpenFavoritesGallery == null) return;
            FavoriteEntry[] frozen = visible.ToArray();
            returnState = new FavoriteOverviewState(scope.SelectedIndex, search.Text ?? string.Empty, selected.Key);
            actionRunning = true; RefreshActions();
            try
            {
                FavoriteResolutionSnapshot resolved = await ResolveFavoriteAssets(frozen, loading.Token);
                galleryEntries = resolved.Available.Select(FavoritePreviewEntry).ToArray();
                galleryStart = galleryEntries.FirstOrDefault(entry => FavoriteAssetKey.From(entry.Key.Thread, entry.Asset) == selected.Key)?.EntryKey;
                if (galleryStart == null)
                {
                    missing.Add(selected.Key);
                    previews = previews.Where(item => item.Key != selected.Key).ToDictionary(item => item.Key, item => item.Value);
                    Render();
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
        void RefreshPixels()
        {
            list.RefreshDialogPreviews(preservePreview: false);
            stage.Refresh();
        }
        void OnPreviewRulesChanged(object? sender, EventArgs e) => RefreshPixels();
        void OnPostPreviewRulesChanged(object? sender, EventArgs e) => RefreshOverview();
        _readerView.Changed += OnPreviewRulesChanged;
        _postFilter.Changed += OnPostPreviewRulesChanged;
        FavoritePreviewRulesChanged += RefreshOverview;
        FavoriteContentChanged += RefreshOverview;
        dialog.Opened += (_, _) => search.Focus();
        try
        {
            await RunFavoriteDialogAsync(dialog, async () =>
            {
                Render();
                Task shown = dialog.ShowDialog(owner);
                await TrackAsync(LoadScopeAsync());
                await shown;
            }, StopOverview);
        }
        finally
        {
            FavoriteContentChanged -= RefreshOverview;
            FavoritePreviewRulesChanged -= RefreshOverview;
            _readerView.Changed -= OnPreviewRulesChanged;
            _postFilter.Changed -= OnPostPreviewRulesChanged;
            // Closing a window does not await its async event handlers. Drain every consumer before disposing the source.
            await Task.WhenAll(operations.ToArray());
        }
        if (galleryStart != null && galleryEntries != null && OpenFavoritesGallery != null && !_ended)
            await OpenFavoritesGallery(galleryEntries, galleryStart, () => { if (!_ended) OpenActions.Start(() => OpenFavoritesOverviewAsync(returnState), "archive.favorites.open"); });
    }

    /// <summary>What one finished scope load publishes: the favorites in the scope and which of those have no intact original.</summary>
    private sealed record FavoriteScopeLoad(FavoriteEntry[] Scoped, HashSet<FavoriteAssetKey> Missing,
        IReadOnlyDictionary<FavoriteAssetKey, GalleryEntry> Previews);

    private event Action? FavoritePreviewRulesChanged;
    internal void RefreshFavoritePreviewRules() => FavoritePreviewRulesChanged?.Invoke();

    private async Task<Dictionary<FavoriteAssetKey, GalleryEntry>> FavoritePreviewsAsync(FavoriteResolutionSnapshot resolved,
        Func<ResourceId, bool>? allowsContent, CompiledPostFilters filters, CancellationToken token)
    {
        Dictionary<FavoriteAssetKey, GalleryEntry> previews = new();
        ArchiveReader? reader = null;
        try
        {
            foreach (var group in resolved.Available.GroupBy(item => item.Key.Thread))
            {
                token.ThrowIfCancellationRequested();
                if (allowsContent?.Invoke(group.Key) == false) continue;
                if (!filters.AppliesTo(group.Key))
                {
                    foreach (FavoriteExportAsset asset in group) previews.Add(asset.Key, FavoritePreviewEntry(asset));
                    continue;
                }

                // When a rule conceals a post, use the same post association as the Downloads grid.
                if (_openReader == null) continue;
                try
                {
                    reader ??= await _openReader(token).ConfigureAwait(false);
                    if (await reader.ReadThreadAsync(group.Key, token).ConfigureAwait(false) is not { } thread) continue;
                    ReaderPostVerdict[]? verdicts = InspectorPostProjection.Classify(thread, filters, token);
                    if (verdicts?.Any(verdict => verdict.Visibility != ReaderPostVisibility.Shown) != true)
                    {
                        foreach (FavoriteExportAsset asset in group) previews.Add(asset.Key, FavoritePreviewEntry(asset));
                        continue;
                    }

                    var manifests = group.Select(asset => asset.Manifest).DistinctBy(manifest => manifest.Directory);
                    var entries = GallerySelection.BuildCancellable(thread, manifests, allSavedVersions: true, includeOtherMedia: true, token);
                    var visiblePosts = entries.Entries.Where(entry => entry.Post is { } post
                        && InspectorPostProjection.IsShown(verdicts, thread.FindPostIndex(post.PostId))).ToLookup(entry => entry.Key);
                    foreach (FavoriteExportAsset asset in group)
                    {
                        GalleryAssetKey key = new(group.Key, asset.Manifest.Directory, asset.AssetId);
                        if (visiblePosts[key].FirstOrDefault() is { } visible) previews.Add(asset.Key, visible);
                    }
                }
                catch (Exception error) when (error is System.IO.IOException or System.IO.InvalidDataException
                    or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                {
                    Serilog.Log.Debug("Could not check the post filter for a favorite ({FailureType}).", error.GetType().Name);
                }
            }
        }
        finally
        {
            if (reader != null) await reader.DisposeAsync().ConfigureAwait(false);
        }
        return previews;
    }

    private static GalleryEntry FavoritePreviewEntry(FavoriteExportAsset item)
    {
        MediaAssetReference asset = item.Manifest.FindById(item.AssetId)!;
        return new GalleryEntry(new(item.Key.Thread, item.Manifest.Directory, item.AssetId),
            item.Manifest, asset, null, null, !asset.IsCurrent, true);
    }

    internal static DialogErrorText FavoriteOverviewError(string key, Exception failure) =>
        DialogErrorText.FromException(key, failure);

    private async Task<HashSet<ResourceId>> FilteredFavoriteThreadsAsync(MeowChan.Archive.ArchiveSearchRequest query,
        IReadOnlySet<string>? eligibleUrls, CancellationToken token)
    {
        if (_openReader == null) return new HashSet<ResourceId>();
        await using var reader = await _openReader(token);
        return (await ResolveExportResultIdsAsync(reader, query, eligibleUrls, token)).ToHashSet();
    }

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
        void CancelExport()
        {
            if (!token.IsCancellationRequested) run.Cancel();
        }
        bool CanUpdateDialog() => dialog.IsVisible && !token.IsCancellationRequested;
        bool running = false;
        bool exportStarted = false;
        bool CanEditExport() => !running && !exportStarted && CanUpdateDialog();
        dialog.Closing += (_, args) =>
        {
            if (!running) return;
            args.Cancel = true;
            CancelExport();
        };
        void RevokeExport()
        {
            if (AllowsSidecarExport is null || assets.All(AllowsSidecarExport)) return;
            CancelExport();
            dialog.Content = null;
            if (!running) dialog.Close();
        }
        // Escape stops a running copy first (a local cancel), then closes the dialog.
        MeowChan.Desktop.Controls.DialogEscape.Attach(dialog, tryCancelLocal: () =>
        {
            if (!running) return false;
            CancelExport();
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
                            source = await Task.Run(read, token);
                        if (source == null) { Fail(Texts.T("booru.media.details.unavailable")); return; }
                    }
                    IReadOnlyDictionary<FavoriteAssetKey, int>? ratings = null;
                    IReadOnlyDictionary<FavoriteAssetKey, string>? labels = null;
                    if ((withRatings || withLabels) && ReadSidecarExportRatings is { } readRatings)
                        (ratings, labels) = await Task.Run(readRatings, token);
                    sidecar = new OriginalExportSidecarOptions(limit, own, source, xmp, withRatings ? ratings : null,
                        withLabels ? labels : null, AllowsSidecarExport);
                }
                exportStarted = true;
                FavoriteExportResult result = await FavoriteOriginalExporter.ExportAsync(assets, destination.Text,
                    ExportFilenameTemplate?.Invoke(), sidecar, token, PublishFavoriteOriginal, FavoriteExportContentStagingDirectory);
                List<string> summary = [Texts.T("viewer.export.result", result.Copied, result.AlreadyExists,
                    result.Missing + missingCount, result.Failed, result.Cancelled)];
                foreach (FavoriteExportItem item in result.Items)
                    if (item.PreservedSidecarPath is { } path)
                        summary.Add(Texts.T("export.sidecar.preserved", path));
                Notice(string.Join('\n', summary));
                if (!token.IsCancellationRequested)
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
            catch (OperationCanceledException) when (token.IsCancellationRequested) { Notice(Texts.T("viewer.export.cancelled")); }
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
        cancel.Click += (_, _) => { if (running) CancelExport(); else dialog.Close(); };
        dialog.Opened += (_, _) => (browse.IsEnabled ? browse : cancel).Focus();
        FavoriteContentChanged += RevokeExport;
        await RunFavoriteDialogAsync(dialog, () => dialog.ShowDialog(owner), () =>
        {
            FavoriteContentChanged -= RevokeExport;
            CancelExport();
        });
    }

    private static CheckBox OriginalExportOption(string id, string textKey)
    {
        CheckBox option = new() { Content = new TextBlock { Text = Texts.T(textKey), TextWrapping = TextWrapping.Wrap } };
        AutomationProperties.SetAutomationId(option, id);
        AutomationProperties.SetName(option, Texts.T(textKey));
        return option;
    }
}
