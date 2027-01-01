using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopSmoke;

// UX103 A/C: with startup held after the catalog became readable (plugins and registry restore still
// pending) the real shell lets the user open the archive and search the local catalog. Work filters are
// refused locally instead of reading as zero results, mutation gates stay closed, and Ready keeps the
// chosen page, the typed draft and the focus. In-process routed input, not OS input.
internal static class EarlyArchiveChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    internal static void Seed(string profile, bool includeThirdThread = false)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        MeowChan.Archive.ArchiveCatalog catalog = MeowChan.Archive.ArchiveCatalog.OpenAsync(profile, lease).GetAwaiter().GetResult();
        try
        {
            (string Thread, string Title)[] rows = [("1", "alpha early archive fixture"), ("2", "beta early archive fixture")];
            if (includeThirdThread) rows = [.. rows, ("3", "gamma early archive fixture")];
            foreach ((string thread, string title) in rows)
                catalog.RegisterThreadAsync(new ArchiveThreadRegistration(new ResourceId("early", "b", thread),
                    "https://offline.invalid/early/" + thread, title, Path.Combine(profile, "Downloads"), true)).GetAwaiter().GetResult();
        }
        finally { catalog.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    internal static async Task RunHeldAsync(MainWindow window, StartupPreviewBarrier readable, Func<int> sessionLoads)
    {
        Dispatcher.UIThread.VerifyAccess();
        await readable.Entered.Task.WaitAsync(Deadline);
        Button archive = C<Button>(window, "ArchiveNavigationButton");
        await Program.WaitUntilAsync(() => archive.IsEnabled);
        Require(window.SessionHost.State == DesktopSessionState.Starting && sessionLoads() == 0 && window.SessionHost.CatalogReadable,
            "The readable hold is not a pending startup.");
        Require(!C<Button>(window, "AddUrlButton").IsEnabled && C<TextBox>(window, "UrlInput").IsEnabled
            && !C<Button>(window, "PauseButton").IsEnabled, "Starting must accept a URL draft and protect Add and Resume.");
        Require(C<Button>(window, "RulesNavigationButton").IsEnabled
            && C<Button>(window, "SourcesNavigationButton").IsEnabled, "Early navigation hid Rules or Sources.");
        Require(window.FindControl<Button>("PluginsNavigationButton") == null && window.FindControl<ContentControl>("PluginsPageHost") == null,
            "The removed Plugins workspace was recreated during startup.");
        Require(!C<Border>(window, "StartupPreviewPanel").IsVisible && window.HistoricThreads.Count == 1, "Legacy display rows must remain visible without a startup banner.");

        archive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ArchivePage page = window.ArchivePage;
        await Program.WaitUntilAsync(() => C<ContentControl>(window, "ArchivePageHost").IsVisible && !page.IsBusy && Rows(page) == 2);
        Require(!C<Grid>(window, "WorkspaceBody").IsVisible && C<ContentControl>(window, "ArchivePageHost").IsVisible,
            "The Downloads table covered the archive page.");
        Require(window.SessionHost.State == DesktopSessionState.Starting && sessionLoads() == 0, "Reading the archive advanced startup.");

        TextBox search = P<TextBox>(page, "ArchiveSearchText");
        search.Text = "alpha";
        await page.ApplySearchAsync();
        await Program.WaitUntilAsync(() => !page.IsBusy);
        Require(Rows(page) == 1 && page.AppliedSearchSpec?.Text == "alpha", "A catalog text search did not run during startup.");

        // Work status does not exist yet: the filter is refused in place, not answered with "0 results".
        ComboBox work = P<ComboBox>(page, "ArchiveWorkFilter");
        work.SelectedIndex = 1;
        await page.ApplySearchAsync();
        await Program.WaitUntilAsync(() => !page.IsBusy);
        Require(P<TextBlock>(page, "ArchiveSearchError").Text == Texts.T("archive.workStatusLoading"), "The unknown work status was not explained.");
        Require(Rows(page) == 1 && page.AppliedSearchSpec?.WorkFilter == ArchiveWorkFilter.All && work.SelectedIndex == 1,
            "The refused work filter changed the result or dropped the draft.");
        Require(!page.BuildReaderThreadMenu().Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "archive.capture-toggle")).IsEnabled
            && !P<Button>(page, "ExportArchiveButton").IsEnabled
            && !P<Button>(page, "ArchiveOpenGallery").IsEnabled, "Early reading opened a mutation, export or gallery gate.");

        work.SelectedIndex = 0;
        search.Text = "alp"; // An unapplied draft with focus: Ready must not reset either.
        search.Focus();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Require(search.IsFocused, "The archive search box could not take focus during startup.");

        readable.Release.TrySetResult();
        await Program.WaitUntilAsync(() => C<Button>(window, "AddUrlButton").IsEnabled);
        await Program.WaitUntilAsync(() => !page.IsBusy);
        Require(window.SessionHost.State == DesktopSessionState.Ready && sessionLoads() == 1, "Startup did not complete after the hold.");
        Require(C<ContentControl>(window, "ArchivePageHost").IsVisible && !C<Grid>(window, "WorkspaceBody").IsVisible,
            "Ready navigated away from the page the user chose.");
        Require(search.Text == "alp" && search.IsFocused, "Ready reset the typed draft or the focus.");
        Require(Rows(page) == 1 && page.AppliedSearchSpec?.Text == "alpha", "Ready replaced the applied result with the draft.");

        // With the runtime present the same filter is a real answer (no watch exists in this fixture).
        search.Text = "alpha"; work.SelectedIndex = 1;
        await page.ApplySearchAsync();
        await Program.WaitUntilAsync(() => !page.IsBusy);
        Require(P<TextBlock>(page, "ArchiveSearchError").Text is null or "" && Rows(page) == 0
            && page.AppliedSearchSpec?.WorkFilter != ArchiveWorkFilter.All, "The work filter stayed blocked after Ready.");

        C<Button>(window, "DownloadsNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => C<Grid>(window, "WorkspaceBody").IsVisible || C<Border>(window, "StartupPreviewPanel").IsVisible);
        Console.WriteLine("SMOKE early-archive: PASS (navigation, catalog search, work filter refusal, Ready keeps page/draft/focus)");

        string fixtures = Path.Combine(window.SessionHost.ProfileDirectory, "early-catalog-cases");
        await VisitBeforeReadableAsync(window, Path.Combine(fixtures, "before-readable"));
        await PrefixMatrixAsync(window, fixtures);
        await MediaPageChecks.RunEarlyMediaChecksAsync(window, Path.Combine(fixtures, "media"));
        await MediaPageChecks.RunWarmDownloadsToMediaAsync(window, Path.Combine(fixtures, "warm-downloads"));
    }

    private static async Task VisitBeforeReadableAsync(MainWindow owner, string profile)
    {
        Directory.CreateDirectory(profile);
        Config config = new()
        {
            DownloadPath = Path.Combine(profile, "Downloads"), DownloadsPaused = true,
            CloseToTray = false, FirstRunSetupPending = false, FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        };
        config.SaveConfig(profile);
        Seed(profile);
        StartupPreviewBarrier beforeCatalog = new(), beforeReady = new();
        StartupPreviewSmokeApp app = (StartupPreviewSmokeApp)Avalonia.Application.Current!;
        await using DesktopSessionHost host = app.CreateHost(profile, beforeCatalog, false, out var store);
        long readableAt = 0;
        host.CatalogReadableChanged += () => Interlocked.Exchange(ref readableAt, Stopwatch.GetTimestamp());
        host.AfterCatalogReadableForTests = beforeReady.HoldAsync;
        await using MainWindow window = new(host);
        try
        {
            window.Show(owner);
            await beforeCatalog.Entered.Task.WaitAsync(Deadline);
            Button archive = C<Button>(window, "ArchiveNavigationButton");
            await Program.WaitUntilAsync(() => archive.IsEnabled);
            archive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ArchivePage page = window.ArchivePage;
            TextBox search = P<TextBox>(page, "ArchiveSearchText");
            search.Text = "draft before readable";
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(C<ContentControl>(window, "ArchivePageHost").IsVisible && !host.CatalogReadable
                && Rows(page) == 0 && !page.IsSearchLoading && window.ArchiveIndexForTests?.Work.FullBuilds == 0,
                "The archive attempted a catalog or index read while startup held the catalog.");

            beforeCatalog.Release.TrySetResult();
            await beforeReady.Entered.Task.WaitAsync(Deadline);
            await Program.WaitUntilAsync(() => Rows(page) == 2 && page.GetVisualDescendants().OfType<ListBoxItem>()
                .Any(item => item.IsEffectivelyVisible && item.Bounds.Height > 0 && item.DataContext is ArchiveThreadRow));
            double elapsed = Stopwatch.GetElapsedTime(Interlocked.Read(ref readableAt)).TotalMilliseconds;
            Require(store.Loads == 0 && host.State == DesktopSessionState.Starting
                && search.Text == "draft before readable" && page.AppliedSearchSpec?.Text == "",
                "The automatic load consumed the draft, required Ready, or navigated away.");
            Console.WriteLine(FormattableString.Invariant($"SMOKE early-archive: CatalogReadable to first visible row\t{elapsed:F1}\tms\t2-thread fixture"));
        }
        finally
        {
            beforeCatalog.Release.TrySetResult();
            beforeReady.Release.TrySetResult();
            await window.StartupTimingRestoreTask.WaitAsync(Deadline);
        }
    }

    private static async Task PrefixMatrixAsync(MainWindow owner, string fixtures)
    {
        foreach (int threadCount in new[] { 3, 49, 51, 200 })
        {
            string profile = Path.Combine(fixtures, $"prefix-{threadCount}");
            Directory.CreateDirectory(profile);
            using ProfileLease lease = ProfileLease.Acquire(profile);
            await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
            {
                for (int i = 1; i <= threadCount; i++)
                {
                    string id = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    await catalog.RegisterThreadAsync(new ArchiveThreadRegistration(new ResourceId("early", "b", id),
                        "https://offline.invalid/early/" + id, "Thread " + id, profile, true));
                }
            }
            ArchiveIndexSession index = OpenIndex(profile, CancellationToken.None, Config.ArchivePageSizeMaximum);
            Require((await index.RefreshAsync().WaitAsync(Deadline)).ArchiveThreads.Count == threadCount,
                "Could not seed the archive index.");
            foreach (int pageSize in new[] { 50, 100 })
                await CheckPrefixAsync(owner, profile, threadCount, pageSize, Config.ArchivePageSizeMaximum);

            if (threadCount == 200)
            {
                // Force the previous 50-row format to be rewritten. A 100-row request must show
                // those 50 rows before the full cache body or live catalog has finished.
                ArchiveIndexSession legacy = OpenIndex(profile, CancellationToken.None, ArchiveIndexPreviewLimits.DefaultThreadLimit);
                await legacy.RefreshAsync(force: true).WaitAsync(Deadline);
                await CheckPrefixAsync(owner, profile, threadCount, 100, ArchiveIndexPreviewLimits.DefaultThreadLimit);
            }
            if (threadCount == 3)
            {
                // Exercise header handoff with an actual reader, in addition to
                // the list-only startup above. Never select a provisional row.
                await CheckPrefixAsync(owner, profile, threadCount, 100, Config.ArchivePageSizeMaximum, openReader: true);
                string path = Path.Combine(profile, "cache", ArchiveIndexCache.FileName);
                using (SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
                {
                    db.Open();
                    using SqliteCommand corrupt = db.CreateCommand();
                    corrupt.CommandText = "UPDATE threads SET digest=zeroblob(32) WHERE thread='1'";
                    Require(corrupt.ExecuteNonQuery() == 1, "The fixture did not corrupt one full-cache row.");
                }
                await CheckPrefixAsync(owner, profile, threadCount, 50, Config.ArchivePageSizeMaximum, corruptBody: true);
            }
        }
    }

    private static async Task CheckPrefixAsync(MainWindow owner, string profile, int threadCount, int pageSize, int savedLimit,
        bool corruptBody = false, bool openReader = false)
    {
        StartupPreviewBarrier live = new(), body = new();
        using CancellationTokenSource lifetime = new();
        ArchiveIndexSession index = OpenIndex(profile, lifetime.Token, Config.ArchivePageSizeMaximum,
            token => body.HoldAsync(token).GetAwaiter().GetResult());
        bool holdQuery = !openReader;
        ArchivePage page = new(async token =>
        {
            if (holdQuery) await live.HoldAsync(token);
            return await ArchiveReader.OpenAsync(profile, token);
        }, (_, _) => throw new InvalidOperationException("The prefix was used for capture."), _ => { })
        {
            ArchiveIndex = index, ArchivePageSizePreference = pageSize, IsReadable = true,
            ArchiveThreadPreviewSizePreference = pageSize == 50 ? Config.ArchiveThreadPreviewSizeMinimum : Config.ArchiveThreadPreviewSizeDefault
        };
        void CacheChanged() => Dispatcher.UIThread.Post(() => page.ArchiveIndexChanged(index.Current));
        index.Changed += CacheChanged;
        bool checkHeaders = threadCount == 3 && pageSize == 100;
        Window window = new() { Content = page, ShowInTaskbar = false, Width = checkHeaders ? 1380 : 900, Height = 670,
            Classes = { MotionPolicy.OffClass } };
        TrimTipTextBlock? dockStatus = null;
        try
        {
            window.Show(owner);
            if (openReader)
            {
                ResourceId id = new("early", "b", "1");
                await page.LoadThreadAsync(id).WaitAsync(Deadline);
                await page.MediaLoadTask.WaitAsync(Deadline);
                window.UpdateLayout();
                Require(page.CurrentThread?.Summary.Id == id && page.IsThreadListVisible
                    && P<Grid>(page, "ArchiveReaderPane").IsEffectivelyVisible,
                    "The catalog thread and list must both be visible before the index refresh.");
                holdQuery = true;
            }
            Task load = page.ActivateAsync();
            Task<MediaLibrarySnapshot?> whole = index.ReadAsync(lifetime.Token);
            await Task.WhenAll(live.Entered.Task, body.Entered.Task).WaitAsync(Deadline);
            int prefixCount = Math.Min(Math.Min(threadCount, pageSize), savedLimit);
            await Program.WaitUntilAsync(() => Rows(page) == prefixCount);
            ListBox list = P<ListBox>(page, "ArchiveThreads");
            Require(!list.IsEnabled && page.IsSearchLoading && page.AppliedSearchSpec == null,
                "The cache prefix was published as a verified result.");
            await Program.WaitUntilAsync(() => FirstCard() is { Bounds.Height: > 0 });
            ArchiveThreadCard pending = FirstCard()!;
            var template = list.ItemTemplate;
            Rect pendingBounds = pending.Bounds;
            ArchiveListPreviewPlaceholder pendingPreview = pending.Children.OfType<ArchiveListPreviewPlaceholder>().Single();
            int edge = page.ArchiveThreadPreviewSizePreference;
            Require(pendingPreview.Bounds.Size == new Size(edge, edge)
                && pendingPreview.Child is TileLoadingSkeleton { IsLoading: true, IsPulseActive: false },
                "The index preview must reserve the real thumbnail slot and honor reduced motion.");
            Require(!P<DataGrid>(page, "ArchiveThreadTable").IsEffectivelyVisible && list.IsEffectivelyVisible
                && ScrollViewer.GetHorizontalScrollBarVisibility(list) == Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                "The index preview drew the table or a horizontal scroll track over the cards.");
            Require(pending.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Text == ((ArchiveThreadRow)pending.DataContext!).TitleOrId && label.TextTrimming == TextTrimming.CharacterEllipsis),
                "The cached card title does not use the live card's ellipsis.");
            string updating = Texts.T("archive.index.updating");
            TextBlock listStatus = P<TextBlock>(page, "ArchiveListLoadingStatus");
            TextBlock readerStatus = P<TextBlock>(page, "ArchiveReaderLoadingStatus");
            Border overlay = P<Border>(page, "ArchiveStatusOverlay");
            if (checkHeaders)
            {
                Require(listStatus.IsEffectivelyVisible && listStatus.Text == updating && !overlay.IsVisible,
                    "Index loading should appear in the list header while the media dock is closed.");
                page.ArchiveThreadListHiddenPreference = true;
                window.UpdateLayout();
                if (openReader)
                    Require(!page.IsThreadListVisible && readerStatus.IsEffectivelyVisible && readerStatus.Text == updating
                        && !listStatus.IsVisible && !overlay.IsVisible,
                        "Index loading should follow the reader header when the thread list is hidden.");
                else
                    Require(page.IsThreadListVisible && listStatus.IsEffectivelyVisible && listStatus.Text == updating
                        && !readerStatus.IsVisible && !overlay.IsVisible,
                        "Browsing without a thread must retain the only visible list and its loading notice.");
                page.ArchiveThreadListHiddenPreference = false;
            }
            // The fixed header is two rows. A wide overlay places status and title side by side.
            if (openReader)
            {
                foreach (bool floating in new[] { false, true })
                {
                    page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config
                    {
                        ReaderMediaSidebar = true, ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                        MediaControls = floating ? Config.MediaControlsOverlay : Config.MediaControlsFixed,
                        ReaderMediaSidebarPlacement = MediaSidebarPlacement.Bottom,
                        ReaderMediaSidebarMinimumWidth = Config.ReaderMediaSidebarMinimumWidthMinimum
                    }));
                    await Program.WaitUntilAsync(() => page.IsMediaSidebarAtBottom);
                    window.UpdateLayout();
                    ReaderMediaSidebar sidebar = page.MediaSidebar!;
                    dockStatus = sidebar.HeaderRow.GetVisualDescendants().OfType<TrimTipTextBlock>()
                        .Single(label => label.Name == "ReaderMediaSidebarLoadingStatus");
                    Point origin = dockStatus.TranslatePoint(default, sidebar.HeaderRow)!.Value;
                    double expectedHeight = floating && sidebar.HeaderRow.Bounds.Width >= 504 ? 40 : DockStageMetrics.HeaderHeight;
                    Require(dockStatus.IsEffectivelyVisible && dockStatus.Text == updating && !dockStatus.IsTrimmed
                        && dockStatus.FontSize == 11 && dockStatus.LineHeight == 14
                        && dockStatus.Bounds.Height > 0 && dockStatus.Bounds.Width > 0
                        && origin.Y >= 0 && origin.Y + dockStatus.Bounds.Height <= sidebar.HeaderRow.Bounds.Height
                        && sidebar.HeaderRow.Bounds.Height == expectedHeight
                        && !listStatus.IsVisible && !readerStatus.IsVisible && !overlay.IsVisible,
                        $"Expected the index notice in the {expectedHeight} DIP dock header (overlay={floating}). " +
                        $"Header {sidebar.HeaderRow.Bounds}, notice {dockStatus.Bounds} at {origin}, " +
                        $"visible={dockStatus.IsEffectivelyVisible}, trimmed={dockStatus.IsTrimmed}, " +
                        $"font={dockStatus.FontSize}/{dockStatus.LineHeight}, text={dockStatus.Text}.");
                }
            }
            ArchiveIndexPreview? preview = await index.ReadCachePreviewAsync(lifetime.Token).WaitAsync(Deadline);
            Require(preview != null && P<ListBox>(page, "ArchiveThreads").ItemsSource!.Cast<ArchiveThreadRow>()
                .Select(row => row.Summary).SequenceEqual(preview.Snapshot.ArchiveThreads.Take(prefixCount)),
                "The displayed rows did not match the checked prefix.");

            body.Release.TrySetResult();
            Require((await whole.WaitAsync(Deadline) == null) == corruptBody, "Unexpected cache body validation result.");
            if (corruptBody)
            {
                await Program.WaitUntilAsync(() => Rows(page) == 0);
                Require(page.IsSearchLoading, "Revoking a corrupt prefix cancelled the live query.");
            }
            live.Release.TrySetResult();
            await load.WaitAsync(Deadline);
            if (openReader) await page.MediaLoadTask.WaitAsync(Deadline);
            Require(Rows(page) == Math.Min(threadCount, pageSize) && P<ListBox>(page, "ArchiveThreads").IsEnabled,
                "The verified catalog did not replace the prefix.");
            window.UpdateLayout();
            ArchiveThreadCard finished = FirstCard()!;
            Require(ReferenceEquals(template, list.ItemTemplate) && pendingBounds == finished.Bounds
                && finished.Children.OfType<ArchiveListPreviewPlaceholder>().Single().Child == null,
                "Replacing the index preview changed the card footprint or left its loading placeholder active.");
            Require(dockStatus?.IsVisible != true && !listStatus.IsVisible && !readerStatus.IsVisible,
                "A header kept the loading notice after the index finished.");
            Console.WriteLine($"SMOKE early-archive prefix: {threadCount} threads, page {pageSize}, prefix {prefixCount}, corrupt body {corruptBody}");

            ArchiveThreadCard? FirstCard() =>
                list.ContainerFromIndex(0)?.GetVisualDescendants().OfType<ArchiveThreadCard>().FirstOrDefault();
        }
        finally
        {
            index.Changed -= CacheChanged;
            page.EndLifetime();
            window.Close();
            live.Release.TrySetResult();
            body.Release.TrySetResult();
            await index.DrainAsync().WaitAsync(Deadline);
        }
    }

    private static ArchiveIndexSession OpenIndex(string profile, CancellationToken token, int threadLimit,
        Action<CancellationToken>? beforeBody = null) =>
        new(profile, cancellation => ArchiveReader.OpenAsync(profile, cancellation), () => profile,
            () => (MediaLibraryIndexCache.DefaultLimitBytes, MediaLibraryIndexCache.DefaultEntryLimit, MediaLibraryIndexCache.DefaultThreadLimit),
            token, previewLimits: new ArchiveIndexPreviewLimits(threadLimit: threadLimit), beforeCacheBody: beforeBody);

    private static int Rows(ArchivePage page) => P<ListBox>(page, "ArchiveThreads").ItemsSource?.Cast<object>().Count() ?? 0;
    private static T C<T>(MainWindow window, string name) where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException("Missing " + name);
    private static T P<T>(ArchivePage page, string name) where T : Control =>
        page.FindControl<T>(name) ?? throw new InvalidOperationException("Missing " + name);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
