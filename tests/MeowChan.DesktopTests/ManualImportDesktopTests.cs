using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// Manual import phase 1 on the desktop side: the dialog model, drop routing data and the real host (copy + batch tags
// through the loose-file tag path, revalidated against the import catalog). Temp profiles only.
[Collection("Localization")]
public sealed class ManualImportDesktopTests : IDisposable
{
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 7, 7 };
    private static readonly byte[] Jpg = { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2 };
    private readonly string _previous = Texts.Language;
    public ManualImportDesktopTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage(_previous); }

    // FB-R10: the dedupe check builds its index on the side; it reuses the Media page's snapshot, not its manifest views, and never
    // invalidates the page's shared cache (which would make the page's thumbnails and sound check prove file identities again).
    // MediaPage needs Avalonia's asset loader, which this host does not start, so this is a source contract.
    [Fact]
    public void TheDedupeCheckKeepsItsOwnManifestCacheAndNeverInvalidatesThePages()
    {
        string source = File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "../../Desktop/Shell/MainWindow.ManualImport.cs")));
        Assert.DoesNotContain(".ManifestCache", source);
        Assert.Contains("state.Manifests ??= page?.CreateManifestCache()", source);
        Assert.Contains("previous = page?.Snapshot ?? state.Last", source);
    }

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static ManualImportPlan Plan(params ManualImportCandidate[] items) =>
        new(items, ManualImportPlanStatus.Ready, true, items.Count(item => item.Importable), items.Sum(item => item.Length), false, null);

    private static ManualImportCandidate Candidate(string name, ManualImportDisposition disposition) =>
        new("/nowhere/" + name, name, 10, SavedMediaTypes.Classify(name), Path.GetExtension(name), disposition,
            disposition is ManualImportDisposition.New or ManualImportDisposition.AlreadyInLibrary or ManualImportDisposition.DuplicateInSelection
                ? new string('a', 64) : null, disposition == ManualImportDisposition.AlreadyInLibrary ? 2 : 0);

    [Fact]
    public async Task ImportProjectionAndNewestSortUseTimestampsNotLocalizedNames()
    {
        using TempDirectory folder = new();
        ManualImportBatch Batch(DateTimeOffset created)
        {
            Guid id = Guid.NewGuid();
            return new(id, ManualImportSession.DefaultBatchName(created), created, created, ManualImportBatchState.Completed,
                Path.Combine(folder.Path, id.ToString("N")), null, false, false, [], false,
                [new(Guid.NewGuid(), ManualImportItemState.Committed, new string('a', 64), 100, "photo.png", SavedMediaKind.Image, ".png", "asset")]);
        }

        ManualImportBatch earlier = Batch(new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero));
        ManualImportBatch later = Batch(new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        Assert.True(StringComparer.Ordinal.Compare(earlier.Name, later.Name) > 0);

        var (entries, _) = await ManualImportMediaProjection.EntriesAsync(new(1, [later, earlier]), (directory, _) =>
            Task.FromResult(new MediaAssetSnapshot(directory, MediaManifestStatus.Missing, null, null, [])));
        Assert.Equal(new[] { earlier.Thread, later.Thread }, entries.Select(entry => entry.Thread));
        Assert.Equal(new[] { earlier.Name, later.Name }, entries.Select(entry => entry.ThreadTitle));
        Assert.Equal(new[] { later.Thread, earlier.Thread }, MediaLibraryView.Select(entries, MediaLibrarySort.Newest, includeMissing: true)
            .Select(entry => entry.Thread));
    }

    [Fact]
    public async Task SessionChecksOnEverySelectionChangeAndImportsWithNameAndTags()
    {
        List<ManualImportRequest> requests = new();
        ManualImportOptions? used = null;
        ManualImportPlan plan = Plan(Candidate("a.png", ManualImportDisposition.New), Candidate("b.png", ManualImportDisposition.AlreadyInLibrary),
            Candidate("c.txt", ManualImportDisposition.Unsupported), Candidate("d.png", ManualImportDisposition.Unreadable));
        ManualImportBatch batch = new(Guid.NewGuid(), "x", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, ManualImportBatchState.Completed,
            "/dl/meowchan-import/x", null, false, false, new[] { "cat" }, true, Array.Empty<ManualImportItem>());
        DateTimeOffset now = new(2026, 11, 13, 10, 5, 0, TimeSpan.Zero);
        ManualImportSession session = new((request, _, _) => { requests.Add(request); return Task.FromResult(plan); },
            (_, options, _, _) => { used = options; return Task.FromResult(new ManualImportOutcome(batch, true, true, null)); },
            now);

        Assert.Equal("Import " + TimestampText.Detail(now), session.BatchName);
        Assert.False(session.CanImport);
        session.AddRoots(new[] { "/tmp/one", "/tmp/one/", "/tmp/two" });
        await session.WorkTask;
        Assert.Equal(new[] { Path.GetFullPath("/tmp/one"), Path.GetFullPath("/tmp/two") }, Assert.Single(requests).Roots);
        Assert.Equal(ManualImportStage.Ready, session.Stage);
        Assert.Equal((1, 1, 1, 1), (session.NewCount, session.LinkedCount, session.UnsupportedCount, session.UnreadableCount));
        Assert.True(session.CanImport);

        session.IncludeOtherFiles = true;
        await session.WorkTask;
        Assert.True(requests.Last().IncludeOtherFiles);
        Assert.Equal(2, requests.Count);

        Assert.False(session.AddTag("   "));
        Assert.Equal("import.tags.invalid", session.MessageKey);
        Assert.True(session.AddTag("cat"));
        Assert.True(session.AddTag("CAT"));
        Assert.Equal(new[] { "cat" }, session.Tags);
        session.BatchName = " ";
        Assert.False(session.CanImport);
        session.BatchName = "Holiday";
        await session.ImportAsync();
        Assert.Equal(ManualImportStage.Done, session.Stage);
        Assert.Equal("Holiday", used!.BatchName);
        Assert.Equal(new[] { "cat" }, used.Tags);
        // After the import the selection is frozen.
        session.AddRoots(new[] { "/tmp/three" });
        Assert.Equal(2, session.Roots.Count);
    }

    [Fact]
    public async Task RefusalsKeepTheSelectionAndExplainThemselves()
    {
        ManualImportPlan tooMany = Plan(Candidate("a.png", ManualImportDisposition.New)) with { Status = ManualImportPlanStatus.TooManyFiles, ImportableFiles = 2001 };
        ManualImportSession session = new((_, _, _) => Task.FromResult(tooMany),
            (_, _, _, _) => throw new ManualImportException(ManualImportError.NotEnoughSpace), DateTimeOffset.UnixEpoch);
        session.AddRoots(new[] { "/tmp/many" });
        await session.WorkTask;
        Assert.Equal(("import.limit.files", 2000), (session.MessageKey, (int)session.MessageArguments.Single()));
        Assert.False(session.CanImport);
        Assert.Contains("2000", ManualImportSession.MessageText(session.MessageKey!, session.MessageArguments));

        ManualImportSession full = new((_, _, _) => Task.FromResult(Plan(Candidate("a.png", ManualImportDisposition.New))),
            (_, _, _, _) => throw new ManualImportException(ManualImportError.NotEnoughSpace), DateTimeOffset.UnixEpoch);
        full.AddRoots(new[] { "/tmp/a.png" });
        await full.WorkTask;
        await full.ImportAsync();
        Assert.Equal((ManualImportStage.Ready, "import.error.space"), (full.Stage, full.MessageKey));
        Assert.Single(full.Roots);
    }

    [Fact]
    public void ALimitRefusalNamesTheSettingAndThePageInEveryLanguageAndNeverARawConfigKey()
    {
        (string Key, object[] Arguments, string Setting)[] cases =
        {
            ("import.limit.files", new object[] { 2000 }, "budgets.importFiles"),
            ("import.limit.batch", Array.Empty<object>(), "budgets.importBatchGiB"),
            ("import.error.total", Array.Empty<object>(), "budgets.importTotal"),
            ("import.error.catalogSize", Array.Empty<object>(), "budgets.importCatalogMiB"),
            ("import.error.batches", Array.Empty<object>(), "budgets.importBatches"),
            ("import.tags.tooMany", new object[] { 32 }, "budgets.importTags"),
        };
        foreach (string language in new[] { "en", "de", "es", "fr", "ru" })
        {
            Texts.SetLanguage(language);
            foreach ((string key, object[] arguments, string setting) in cases)
            {
                string text = ManualImportSession.MessageText(key, arguments);
                Assert.Contains(Texts.T(setting), text);
                Assert.Contains(Texts.T("settings.storageLimits"), text);
                Assert.DoesNotContain("ImportMax", text);
                Assert.DoesNotContain("ImportCatalogLimit", text);
                Assert.DoesNotContain("{", text);
                Assert.DoesNotContain(key, text);
            }
            Assert.Contains("2000", ManualImportSession.MessageText("import.limit.files", 2000));
            ManualImportCandidate large = Candidate("big.png", ManualImportDisposition.TooLarge);
            Assert.Contains(Texts.T("budgets.importFileMiB"), ManualImportSession.StatusText(large));
        }
        Texts.SetLanguage("de");
        Assert.DoesNotContain("setting", ManualImportSession.MessageText("import.error.total"));
        Assert.DoesNotContain("Einstellung", ManualImportSession.MessageText("import.error.total"));
    }

    [Fact]
    public async Task CancelStopsTheRunningCheck()
    {
        TaskCompletionSource started = new();
        ManualImportSession session = new(async (_, _, token) => { started.SetResult(); await Task.Delay(Timeout.Infinite, token); return null!; },
            (_, _, _, _) => throw new InvalidOperationException(), DateTimeOffset.UnixEpoch);
        session.AddRoots(new[] { "/tmp/slow" });
        await started.Task;
        Assert.True(session.Busy);
        session.Cancel();
        await session.WorkTask;
        Assert.Equal((ManualImportStage.Selecting, "import.check.cancelled"), (session.Stage, session.MessageKey));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemovingTheLastSourceRetiresItsCheckEvenIfItCompletesLate(bool finishBeforeReplacement) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            TaskCompletionSource<ManualImportPlan> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<ManualImportPlan> second = new(TaskCreationOptions.RunContinuationsAsynchronously);
            List<(string Source, IProgress<ManualImportCheckProgress> Progress, CancellationToken Token)> checks = [];
            List<ManualImportPlan> imports = [];
            ManualImportSession session = new((request, progress, token) =>
            {
                checks.Add((Path.GetFileName(Assert.Single(request.Roots)), progress, token));
                return checks.Count == 1 ? first.Task : second.Task;
            }, (plan, _, _, _) =>
            {
                imports.Add(plan);
                return Task.FromResult(new ManualImportOutcome(SummaryBatch(true, SummaryItem(ManualImportItemState.Committed)),
                    false, false, null));
            }, DateTimeOffset.UnixEpoch);
            List<int> reports = [];
            session.ProgressUpdated += () => reports.Add(session.CheckProgress!.FilesDone);
            session.AddRoots(["first.png"]);
            Task old = session.WorkTask;
            session.RemoveRoot(0);
            Assert.True(Assert.Single(checks).Token.IsCancellationRequested);
            Assert.Empty(session.Roots);
            Assert.Equal(ManualImportStage.Selecting, session.Stage);
            Assert.Null(session.Plan);
            Assert.Null(session.CheckProgress);
            Assert.False(session.CanImport);
            if (finishBeforeReplacement) await FinishFirst();

            session.AddRoots(["second.png"]);
            Assert.Equal(new[] { "first.png", "second.png" }, checks.Select(check => check.Source));
            Assert.Equal(ManualImportStage.Checking, session.Stage);
            checks[0].Progress.Report(new(1, 2, 10, 20));
            checks[1].Progress.Report(new(2, 2, 20, 20));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { 2 }, reports);
            ManualImportPlan current = Plan(Candidate("second.png", ManualImportDisposition.New));
            second.SetResult(current);
            await session.WorkTask;
            if (!finishBeforeReplacement) await FinishFirst();
            Assert.Same(current, session.Plan);
            Assert.True(session.CanImport);
            Assert.Null(session.MessageKey);
            await session.ImportAsync();
            Assert.Same(current, Assert.Single(imports));
            Assert.Equal(ManualImportStage.Done, session.Stage);

            async Task FinishFirst()
            {
                first.SetResult(Plan(Candidate("first.png", ManualImportDisposition.New)));
                await old;
            }
        });

    // S4 F4: the shutdown start cancels a running import through the dialog's session (MainWindow.CancelLongOperationsForShutdown), so the
    // session's stop does not wait for the whole copy until the time limit ends the process in its middle. The copy sees the cancellation.
    [Fact]
    public async Task SessionCancelStopsTheRunningImport()
    {
        TaskCompletionSource<CancellationToken> copying = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ManualImportSession session = new((_, _, _) => Task.FromResult(Plan(Candidate("a.png", ManualImportDisposition.New))),
            async (_, _, _, token) => { copying.SetResult(token); await Task.Delay(Timeout.Infinite, token); return null!; },
            DateTimeOffset.UnixEpoch);
        session.AddRoots(new[] { "/tmp/large-import" });
        await session.WorkTask;
        Assert.True(session.CanImport);
        Task import = session.ImportAsync();
        CancellationToken token = await copying.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(session.Busy);

        session.Cancel(); // what the shutdown start does
        await import.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(token.IsCancellationRequested);
        Assert.False(session.Busy);
        Assert.Equal((ManualImportStage.Ready, "import.run.cancelled"), (session.Stage, session.MessageKey));
    }

    [Fact]
    public void ImportGridRealizesOnlyNearbyFilesAndUsesSelectedLocalBytes() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC");
        string selectedPath = Path.Combine(folder.Path, "a.png");
        File.WriteAllBytes(selectedPath, png);
        var selected = Candidate("a.png", ManualImportDisposition.AlreadyInLibrary) with
        {
            SourcePath = selectedPath, Length = png.Length, Sha256 = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant()
        };
        var unsupported = Candidate("bad.png", ManualImportDisposition.Unsupported) with { Sha256 = selected.Sha256 };
        ManualImportPlan plan = Plan([selected, unsupported, .. Enumerable.Range(0, 4_000)
            .Select(i => Candidate($"unsupported-{i}.txt", ManualImportDisposition.Unsupported))]);
        int imports = 0;
        ManualImportSession session = new((_, _, _) => Task.FromResult(plan), (_, _, _, _) =>
        {
            imports++;
            return Task.FromResult(new ManualImportOutcome(SummaryBatch(true, SummaryItem(ManualImportItemState.Committed)),
                false, false, null));
        }, DateTimeOffset.UnixEpoch);
        using ManualImportDialog dialog = new(session, () => folder.Path, () => null);
        dialog.Show();
        try
        {
            session.AddRoots([folder.Path]);
            await session.WorkTask;
            InspectorMediaGrid grid = Assert.IsType<InspectorMediaGrid>(dialog.List);
            await BooruTestSupport.WaitAsync(() => grid.ItemCount == plan.Items.Count, "import grid populated");
            ContextGestures.Settle(dialog);
            Assert.InRange(grid.GetRealizedContainers().Count(), 2, 100);
            Assert.Equal(0, imports);
            var first = Assert.IsType<InspectorDialogMediaItem>(grid.Items[0]);
            var second = Assert.IsType<InspectorDialogMediaItem>(grid.Items[1]);
            Assert.Equal(ManualImportSession.StatusText(selected), first.Status);
            Assert.Equal(ManualImportSession.StatusText(unsupported), second.Status);
            Assert.Equal(selectedPath, first.PreviewSource?.Asset.Path);
            Assert.Null(second.PreviewSource);

            DialogMediaStage stage = Assert.Single(dialog.GetVisualDescendants().OfType<DialogMediaStage>());
            grid.SelectedIndex = 0;
            await BooruTestSupport.WaitAsync(() => stage.GetVisualDescendants().OfType<Image>().Any(image => image.Source != null),
                "stage decoded from the selected file even though its bytes are already in the library");
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.False(stage.IsVisible);
            Assert.True(dialog.IsVisible);
            grid.SelectedIndex = 1;
            Assert.False(stage.IsVisible);
            var tile = Assert.IsAssignableFrom<Control>(grid.ContainerFromIndex(1));
            Assert.Contains(ManualImportSession.StatusText(unsupported), Avalonia.Automation.AutomationProperties.GetName(tile));
            ContextGestures.KeyStroke(tile, Key.Enter, PhysicalKey.Enter);
            await BooruTestSupport.WaitAsync(() => imports == 1, "Enter ran the link-only main action");
        }
        finally { dialog.CloseForLifetime(); }
    });

    [Fact]
    public void ShortImportWindowScrollsTheBodyAndKeepsTheFooterReachable() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        ManualImportPlan plan = Plan(Enumerable.Range(1, 200)
            .Select(i => Candidate($"file-{i}.png", ManualImportDisposition.New)).ToArray());
        TaskCompletionSource<ManualImportOutcome> copy = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ManualImportSession session = new((_, _, _) => Task.FromResult(plan), (_, _, _, _) => copy.Task,
            DateTimeOffset.UnixEpoch);
        using ManualImportDialog dialog = new(session, () => folder.Path, () => null) { ShowBatch = _ => { } };
        try
        {
            dialog.Show();
            dialog.MinHeight = 300;
            dialog.PlatformImpl!.Resize(new Size(780, 400), WindowResizeReason.User);
            session.AddRoots(Enumerable.Range(1, 30).Select(i => Path.Combine(folder.Path, $"file-{i}.png")));
            await session.WorkTask;
            ContextGestures.Settle(dialog);
            var scroll = FindNamed<ScrollViewer>(dialog, DialogFrame.BodyName);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            scroll.ScrollToEnd();
            ContextGestures.Settle(dialog);
            Assert.True(scroll.Offset.Y > 0);
            Check(dialog.ImportButton);
            ContextGestures.Click(dialog.ImportButton);
            Assert.Equal(ManualImportStage.Importing, session.Stage);
            Check(dialog.CancelButton);
            copy.SetResult(new ManualImportOutcome(SummaryBatch(false, SummaryItem(ManualImportItemState.Committed)),
                false, false, null));
            await session.WorkTask;
            ContextGestures.Settle(dialog);
            Check(dialog.ShowBatchButton);
            Check(FindNamed<TextBlock>(dialog, "ManualImportStatus"));

            void Check(Control item)
            {
                Assert.True(item.IsEffectivelyVisible && item.IsEffectivelyEnabled, item.Name);
                Assert.DoesNotContain(scroll, item.GetVisualAncestors());
                Rect bounds = new(item.TranslatePoint(default, dialog)!.Value, item.Bounds.Size);
                Assert.True(bounds.Height > 0 && new Rect(dialog.ClientSize).Contains(bounds), $"{item.Name} {bounds}");
            }
        }
        finally
        {
            copy.TrySetCanceled();
            dialog.CloseForLifetime();
        }
    });

    [Fact]
    public void CopyProgressKeepsThePreviewStableAndTheDialogCanStillCancel() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        ManualImportPlan plan = Plan(Candidate("a.png", ManualImportDisposition.New),
            Candidate("b.png", ManualImportDisposition.New), Candidate("c.png", ManualImportDisposition.New));
        IProgress<ManualImportCopyProgress>? copyProgress = null;
        ManualImportSession session = new((_, _, _) => Task.FromResult(plan), async (preview, _, progress, token) =>
        {
            Assert.Same(plan, preview);
            copyProgress = progress;
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            return new ManualImportOutcome(SummaryBatch(true, SummaryItem(ManualImportItemState.Committed),
                SummaryItem(ManualImportItemState.Committed)), false, false, null);
        }, DateTimeOffset.UnixEpoch);
        using ManualImportDialog dialog = new(session, () => fixture.Path, () => null);
        session.AddRoots([fixture.Path]);
        await session.WorkTask;
        Dispatcher.UIThread.RunJobs();
        Button start = FindByAutomationId<Button>(dialog, "ManualImportStart");
        Assert.True(start.IsEnabled);
        start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        ListBox list = FindByAutomationId<ListBox>(dialog, "ManualImportList");
        ProgressBar bar = FindByAutomationId<ProgressBar>(dialog, "ManualImportProgress");
        TextBlock counter = FindByAutomationId<TextBlock>(dialog, "ManualImportProgressText");
        Button cancel = FindByAutomationId<Button>(dialog, "ManualImportCancel");
        Assert.True(cancel.IsVisible);
        Assert.True(bar.IsIndeterminate);
        var previewItems = list.ItemsSource;
        Assert.NotNull(previewItems);
        Assert.Equal(3, list.ItemCount);
        IProgress<ManualImportCopyProgress> progress = Assert.IsAssignableFrom<IProgress<ManualImportCopyProgress>>(copyProgress);

        progress.Report(new ManualImportCopyProgress(1, 3, 10, 30));
        Dispatcher.UIThread.RunJobs();
        Assert.False(bar.IsIndeterminate);
        Assert.Equal(1d / 3, bar.Value);
        Assert.Equal(Texts.T("import.run.progress", 1, 3), counter.Text);
        var firstItems = list.ItemsSource;

        progress.Report(new ManualImportCopyProgress(2, 3, 20, 30));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2d / 3, bar.Value);
        Assert.Equal(Texts.T("import.run.progress", 2, 3), counter.Text);
        var secondItems = list.ItemsSource;
        string? englishTitle = dialog.Title;
        Texts.SetLanguage("de");
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual(englishTitle, dialog.Title);
        Assert.Equal(Texts.T("import.run.progress", 2, 3), counter.Text);

        cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await session.WorkTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ManualImportStage.Done, session.Stage);
        Assert.True(session.Outcome!.Batch.Cancelled);
        Assert.False(cancel.IsVisible);
        Assert.False(bar.IsVisible);
        Assert.Empty(counter.Text!);
        Assert.Same(previewItems, firstItems);
        Assert.Same(previewItems, secondItems);
    });

    [Fact]
    public void EmptyDropZoneAndLinkedPreviewShareTheImportActions() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        string mascotMode = MascotStore.Mode;
        ManualImportSession session = new(
            (_, _, _) => Task.FromResult(Plan(Candidate("linked.png", ManualImportDisposition.AlreadyInLibrary))),
            (_, _, _, _) => throw new InvalidOperationException("The test only previews."),
            DateTimeOffset.UnixEpoch);
        using ManualImportDialog dialog = new(session, () => fixture.Path, () => null);
        try
        {
            MascotStore.SetMode(Config.MascotModeHidden);
            dialog.Show();
            dialog.PlatformImpl?.Activated?.Invoke();
            dialog.UpdateLayout();

            Border zone = FindNamed<Border>(dialog, "ManualImportDropZone");
            WorkspaceEmptyState empty = FindNamed<WorkspaceEmptyState>(dialog, "ManualImportDropEmpty");
            Button files = FindNamed<Button>(dialog, "ManualImportAddFiles");
            Button folder = FindNamed<Button>(dialog, "ManualImportAddFolder");
            Assert.True(empty.IsEffectivelyVisible);
            Assert.Equal(Texts.T("import.drop.title"), empty.Title);
            Assert.Equal(Texts.T("import.drop.text"), empty.Sentence!.Text);
            Assert.False(empty.Mascot!.IsEffectivelyVisible);
            Assert.Null(empty.Mascot.Source);
            Assert.True(files.IsEffectivelyVisible && folder.IsEffectivelyVisible);
            Assert.Same(files, dialog.FocusManager?.GetFocusedElement());
            Assert.Equal(Texts.T("import.start.idle"), dialog.ImportButton.Content);
            Assert.False(dialog.ImportButton.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(dialog.ImportButton));
            Assert.Equal(Texts.T("import.start.idle.tip"), ToolTip.GetTip(dialog.ImportButton));

            session.AddRoots([fixture.Path]);
            await session.WorkTask;
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.Contains("has-roots", zone.Classes);
            Assert.DoesNotContain(empty, dialog.GetLogicalDescendants());
            Assert.Same(files, FindNamed<Button>(dialog, "ManualImportAddFiles"));
            Assert.Same(folder, FindNamed<Button>(dialog, "ManualImportAddFolder"));
            Assert.Contains(zone.GetLogicalDescendants().OfType<TextBlock>(), label => label.Text == Texts.T("import.roots", 1));
            Assert.Equal(Texts.T("import.start.linkOnly"), dialog.ImportButton.Content);
            Assert.True(dialog.ImportButton.IsEnabled);

            ListBox roots = FindNamed<ListBox>(dialog, "ManualImportRoots");
            ContextGestures.Settle(dialog);
            Assert.Single(roots.GetVisualDescendants().OfType<Button>(), button => button.Content != null)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(session.Roots);
            Assert.True(empty.IsEffectivelyVisible);
            Assert.DoesNotContain("has-roots", zone.Classes);
            Assert.Equal(Texts.T("import.start.idle"), dialog.ImportButton.Content);
            Assert.False(dialog.ImportButton.IsEnabled);
        }
        finally
        {
            dialog.CloseForLifetime();
            MascotStore.SetMode(mascotMode);
        }
    });

    [Fact]
    public void ImportDropFeedbackFollowsAdmissionAndClearsOnLeaveAndDrop() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        using FixtureFolder folder = new(new Uri(fixture.Path));
        using DataTransfer valid = new();
        valid.Add(DataTransferItem.CreateFile(folder));
        using DataTransfer invalid = new();
        invalid.Add(DataTransferItem.CreateText("https://example.invalid/"));
        ManualImportSession session = new((_, _, _) => Task.FromResult(Plan()),
            (_, _, _, _) => throw new InvalidOperationException("The test only drops files."), DateTimeOffset.UnixEpoch);
        using ManualImportDialog dialog = new(session, () => fixture.Path, () => null);
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(dialog);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Border zone = FindNamed<Border>(dialog, "ManualImportDropZone");
            WorkspaceEmptyState empty = FindNamed<WorkspaceEmptyState>(dialog, "ManualImportDropEmpty");
            Point location = zone.TranslatePoint(new Rect(zone.Bounds.Size).Center, dialog)!.Value;
            Assert.Contains(zone, Assert.IsAssignableFrom<Visual>(dialog.InputHitTest(location)).GetSelfAndVisualAncestors());
            DroppedContent offered = DroppedLinks.Read(valid);
            Assert.True(offered.HasCompleteFilePaths);
            Assert.Equal(fixture.Path, Assert.Single(offered.Paths));
            IInputRoot root = (IInputRoot)typeof(TopLevel).GetProperty("InputRoot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
            DragDropEffects Raise(RawDragEventType type, IDataTransfer transfer)
            {
                RawDragEvent drag = new(DragDropDevice.Instance, type, root, location, transfer, DragDropEffects.Copy, RawInputModifiers.None);
                DragDropDevice.Instance.ProcessRawEvent(drag);
                return drag.Effects;
            }

            Raise(RawDragEventType.DragEnter, invalid);
            Assert.Equal(DragDropEffects.None, Raise(RawDragEventType.DragOver, invalid));
            Assert.DoesNotContain("dragover", zone.Classes);
            Assert.Equal(Texts.T("import.drop.title"), empty.Title);
            Raise(RawDragEventType.DragLeave, invalid);
            Assert.Empty(session.Roots);

            Raise(RawDragEventType.DragEnter, valid);
            Assert.Equal(DragDropEffects.Copy, Raise(RawDragEventType.DragOver, valid));
            Assert.Contains("dragover", zone.Classes);
            Assert.Equal(Texts.T("import.drop.active"), empty.Title);
            Raise(RawDragEventType.DragLeave, valid);
            Assert.DoesNotContain("dragover", zone.Classes);
            Assert.Equal(Texts.T("import.drop.title"), empty.Title);
            Assert.Empty(session.Roots);

            Raise(RawDragEventType.DragEnter, valid);
            Raise(RawDragEventType.DragOver, valid);
            Assert.Equal(DragDropEffects.Copy, Raise(RawDragEventType.Drop, valid));
            Assert.DoesNotContain("dragover", zone.Classes);
            Assert.Equal(fixture.Path, Assert.Single(session.Roots));
        }
        finally { dialog.CloseForLifetime(); }
    });

    [Fact]
    public void BatchSummaryTracksTheDraftAndDestinationIsReadAgainOnActivation() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        string target = Path.Combine(fixture.Path, "first", "meowchan-import");
        int changes = 0;
        List<string> checkedTargets = new();
        ManualImportSession session = new((_, _, _) =>
        {
            checkedTargets.Add(target);
            return Task.FromResult(Plan());
        }, (_, _, _, _) => throw new InvalidOperationException("The test only edits presentation."), DateTimeOffset.UnixEpoch);
        using ManualImportDialog dialog = new(session, () => target, () => null, changeTarget: () => changes++);
        try
        {
            dialog.Show();
            dialog.UpdateLayout();
            Expander batch = FindNamed<Expander>(dialog, "ManualImportBatchSection");
            TextBlock summary = FindNamed<TextBlock>(dialog, "ManualImportBatchSummary");
            Assert.False(batch.IsExpanded);
            Assert.Equal(session.BatchName + " · " + Texts.T("import.tags.none"), summary.Text);

            dialog.BatchNameBox.Text = "";
            Dispatcher.UIThread.RunJobs();
            Assert.True(batch.IsExpanded);
            dialog.BatchNameBox.Text = "Edited batch";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Edited batch · " + Texts.T("import.tags.none"), summary.Text);
            batch.IsExpanded = false;
            Assert.True(session.AddTag("cat"));
            Assert.True(session.AddTag("beach"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(batch.IsExpanded);
            Assert.Equal("Edited batch · cat, beach", summary.Text);

            Button change = FindNamed<Button>(dialog, "ManualImportChangeTarget");
            SelectableTextBlock path = FindNamed<SelectableTextBlock>(dialog, "ManualImportTarget");
            Assert.True(change.IsVisible);
            Assert.Equal(target, path.Text);
            change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, changes);
            session.AddRoots([fixture.Path]);
            await session.WorkTask;
            Assert.Equal(target, Assert.Single(checkedTargets));
            string previousTarget = target;
            target = Path.Combine(fixture.Path, "second", "meowchan-import");
            dialog.PlatformImpl!.Deactivated?.Invoke();
            dialog.PlatformImpl.Activated?.Invoke();
            await session.WorkTask;
            Assert.Equal(target, path.Text);
            Assert.Equal(target, ToolTip.GetTip(path));
            Assert.Equal(new[] { previousTarget, target }, checkedTargets);
            Assert.Equal("Edited batch", session.BatchName);
            Assert.Equal(new[] { "cat", "beach" }, session.Tags);
        }
        finally { dialog.CloseForLifetime(); }
    });

    private static T FindNamed<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetLogicalDescendants().OfType<T>(), control => control.Name == name);

    private static T FindByAutomationId<T>(Control root, string id) where T : Control =>
        Assert.Single(root.GetLogicalDescendants().OfType<T>(), control => ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId() == id);

    [Fact]
    public void DroppedFilesAndFoldersCarryTheirLocalPathsForTheImportDialog()
    {
        string folder = Path.Combine(Path.GetTempPath(), "dropped folder");
        string file = Path.Combine(folder, "image.png");
        using FixtureFolder droppedFolder = new(new Uri(folder));
        using FixtureFolder droppedFile = new(new Uri(file));
        using DataTransfer transfer = new();
        transfer.Add(DataTransferItem.CreateFile(droppedFolder));
        transfer.Add(DataTransferItem.CreateFile(droppedFile));
        DroppedContent content = DroppedLinks.Read(transfer);
        Assert.Equal(DroppedContentKind.Files, content.Kind);
        Assert.Equal(new[] { folder, file }, content.Paths);
        Assert.Equal(new[] { file }, DroppedLinks.Classify(new Uri(file).AbsoluteUri, []).Paths);
        Assert.Empty(DroppedLinks.Classify("https://boards.4chan.org/g/thread/1", []).Paths);
        // The overlay and notices now invite the import; the format contract keeps the count placeholder in every language.
        foreach (string language in new[] { "en", "de", "es", "fr", "ru" })
        {
            Texts.SetLanguage(language);
            Assert.Contains("3", Texts.T("drop.files.title", 3));
            Assert.Contains("X", Texts.T("import.media.tile", "X"));
        }
    }

    [Fact]
    public async Task HostImportsCopiesTagsTheNewFilesAndTheMediaIndexShowsThemAsTaggedLooseFiles()
    {
        using TempDirectory temp = new();
        string downloads = Path.Combine(temp.Path, "downloads"), source = Path.Combine(temp.Path, "source");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "a.png"), Png);
        File.WriteAllBytes(Path.Combine(source, "b.jpg"), Jpg);
        File.WriteAllBytes(Path.Combine(source, "twin.png"), Png);
        string profile = Path.Combine(temp.Path, "profile");
        new Config { DownloadPath = downloads, DownloadsPaused = true }.SaveConfig(profile);

        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        host.ManualImportFreeSpaceForTests = _ => null;
        Assert.Null(host.ManualImportBlocked());
        Assert.Equal(Path.Combine(Path.GetFullPath(downloads), "meowchan-import"), host.ManualImportFolder);
        ManualImportPlan plan = await host.PlanManualImportAsync(new ManualImportRequest(new[] { source }),
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, default);
        Assert.Equal(2, plan.Count(ManualImportDisposition.New));

        ManualImportOutcome outcome = await host.RunManualImportAsync(plan, new ManualImportOptions("Holiday", new[] { "holiday" }), null, default);
        Assert.True(outcome.TagsApplied, outcome.TagError?.ToString());
        Assert.True(outcome.Batch.TagsApplied);
        Assert.True(host.ReadManualImportCatalog()!.Batches.Single().TagsApplied);

        MediaLibrarySnapshot index = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync,
            readBooruCatalog: host.ReadBooruCatalog, readImportCatalog: host.ReadManualImportCatalog);
        Assert.Equal(2, index.Entries.Count(entry => entry.ImportItemId != null));
        PrivateTagStoreSnapshot tags = host.GetPrivateTagSnapshot().Snapshot!;
        PrivateTagDefinition holiday = Assert.Single(tags.Tags);
        Assert.Equal("holiday", holiday.Name.Display);
        foreach (MediaLibraryEntry entry in index.Entries)
        {
            MediaTagSubject.Local local = Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(entry));
            Assert.True(tags.ResolveLocal(local.Observation).IsRegistered);
        }
        // The equal-bytes twin was linked, not copied.
        Assert.Equal(2, Directory.GetFiles(outcome.Batch.Directory).Count(path => !Path.GetFileName(path).StartsWith('.')));
        Assert.True(File.Exists(Path.Combine(source, "twin.png")));

        // A second import of the same folder against the fresh index links everything and copies nothing.
        ManualImportPlan again = await host.PlanManualImportAsync(new ManualImportRequest(new[] { source }),
            _ => Task.FromResult(ManualImportKnownMedia.From(index)), null, default);
        Assert.Equal(0, again.Count(ManualImportDisposition.New));
        // Library bytes win over selection twins: all three files are already there.
        Assert.Equal(3, again.Count(ManualImportDisposition.AlreadyInLibrary));
        Assert.Equal(0, (await host.InspectLocalMediaTagOrphansAsync())!.OrphanedFiles);
    }

    [Fact]
    public async Task FavoritedManualImportsResolveFromTheImportCatalog()
    {
        using TempDirectory temp = new();
        string downloads = Path.Combine(temp.Path, "downloads"), source = Path.Combine(temp.Path, "source");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "a.png"), Png);
        File.WriteAllBytes(Path.Combine(source, "b.jpg"), Jpg);
        string profile = Path.Combine(temp.Path, "profile");
        new Config { DownloadPath = downloads, DownloadsPaused = true }.SaveConfig(profile);

        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        host.ManualImportFreeSpaceForTests = _ => null;
        ManualImportPlan plan = await host.PlanManualImportAsync(new ManualImportRequest(new[] { source }),
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, default);
        ManualImportOutcome outcome = await host.RunManualImportAsync(plan, new ManualImportOptions("Favorites", Array.Empty<string>()), null, default);

        MediaLibrarySnapshot index = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync,
            readBooruCatalog: host.ReadBooruCatalog, readImportCatalog: host.ReadManualImportCatalog);
        IReadOnlyList<GalleryEntry> entries = await MediaLibraryGallery.ResolveAsync(index.Entries, host.OpenArchiveReaderAsync,
            MediaAssetReader.OpenAsync, default, host.ReadBooruCatalog, host.ReadManualImportCatalog);
        Assert.Equal(2, entries.Count);
        foreach (GalleryEntry entry in entries)
            Assert.True(await host.SetFavoriteAsync(entry, true));
        Assert.Equal(2, host.GetFavorites().Count);

        FavoriteResolutionSnapshot resolved = await host.ResolveFavoriteAssetsAsync();
        Assert.Equal(2, resolved.Available.Count);
        Assert.Empty(resolved.Missing);
        Assert.All(resolved.Available, item => Assert.Equal(outcome.Batch.Directory, item.Manifest.Directory));

        // A damaged import catalog reports the favorites unavailable without removing them or probing legacy chan paths.
        File.WriteAllText(Path.Combine(profile, ManualImportCatalogStore.FileName), "{ not json");
        FavoriteResolutionSnapshot degraded = await host.ResolveFavoriteAssetsAsync();
        Assert.Empty(degraded.Available);
        Assert.Equal(2, degraded.Missing.Count);
        Assert.Equal(2, host.GetFavorites().Count);
    }

    private static ManualImportBatch SummaryBatch(bool cancelled, params ManualImportItem[] items) =>
        new(Guid.NewGuid(), "Trip", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, ManualImportBatchState.Completed,
            Path.Combine(Path.GetTempPath(), "meowchan-import", "x"), null, false, cancelled, new[] { "a", "b", "c" }, false, items);

    private static ManualImportItem SummaryItem(ManualImportItemState state, string? failure = null) =>
        new(Guid.NewGuid(), state, new string('a', 64), 1, "x.png", SavedMediaKind.Image, ".png",
            state == ManualImportItemState.Committed ? new string('b', 64) : null, failure);

    [Fact]
    public void TheSummaryNamesAddedAndMissingTagsWhenOnlyTheFirstTagWasStored()
    {
        ManualImportBatch batch = SummaryBatch(false, SummaryItem(ManualImportItemState.Committed));
        string partial = ManualImportDialog.Summary(new(batch, true, false, null, new[] { "a" }, new[] { "b", "c" }));
        Assert.Contains("Tags added: a.", partial);
        Assert.Contains("Not added: b, c.", partial);
        Assert.DoesNotContain("without them", partial);
        // Nothing stored: the old whole-batch wording stays true.
        string none = ManualImportDialog.Summary(new(batch, true, false, null, Array.Empty<string>(), new[] { "a", "b", "c" }));
        Assert.Contains("without them", none);
        Assert.Contains("Imported 1 file", none);
    }

    [Fact]
    public void TheSummaryNamesTheInterruptedPhaseAndASeparateTargetFailureWithARetryHint()
    {
        ManualImportBatch batch = SummaryBatch(true, SummaryItem(ManualImportItemState.Committed), SummaryItem(ManualImportItemState.Committed),
            SummaryItem(ManualImportItemState.Failed, ManualImportFailure.Store), SummaryItem(ManualImportItemState.Failed, ManualImportFailure.Changed));
        string text = ManualImportDialog.Summary(new(batch, false, false, null));
        Assert.Contains("Stopped while copying", text);
        Assert.Contains("imported (2)", text);
        Assert.Contains("the file in progress and the rest were not copied", text);
        Assert.Contains("1 could not be copied (changed or unreadable)", text);
        Assert.Contains("1 could not be saved because the batch folder or its manifest", text);
        Assert.Contains("Try the import again", text);
        Assert.DoesNotContain("after current file", Texts.T("import.cancel.run"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DedupeCheckExcludesBooruMediaWithheldByTheContentBoundary(bool blockedAfterFirstCheck)
    {
        using TempDirectory temp = new();
        string downloads = Path.Combine(temp.Path, "downloads");
        string source = Path.Combine(temp.Path, "incoming");
        Directory.CreateDirectory(downloads);
        Directory.CreateDirectory(source);
        byte[] allowedBytes = [.. Png, 1];
        byte[] blockedBytes = [.. Png, 2];
        await File.WriteAllBytesAsync(Path.Combine(source, "allowed.png"), allowedBytes);
        await File.WriteAllBytesAsync(Path.Combine(source, "blocked.png"), blockedBytes);

        string profile = Path.Combine(temp.Path, "profile");
        new Config { DownloadPath = downloads, DownloadsPaused = true }.SaveConfig(profile);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            lease.Admission.CompleteStartup();
            BooruContentProfileStore content = new(lease);
            using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
                content.SaveAdmitted(new(BooruPostClaimRating.General, "", []), content.Load().Revision, writer);
            BooruCatalogStore catalog = new(profile, lease);
            await SeedBooruOriginalAsync(catalog, downloads, "41", BooruPostClaimRating.General, "g", allowedBytes);
            await SeedBooruOriginalAsync(catalog, downloads, "42",
                blockedAfterFirstCheck ? BooruPostClaimRating.General : BooruPostClaimRating.Explicit,
                blockedAfterFirstCheck ? "g" : "e", blockedBytes);
        }

        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        host.ManualImportFreeSpaceForTests = _ => null;
        MediaLibrarySnapshot index = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync,
            readBooruCatalog: host.ReadBooruCatalog, readImportCatalog: host.ReadManualImportCatalog);
        int builds = 0;
        using ManualImportKnownMediaSource known = new(_ =>
        {
            builds++;
            return Task.FromResult(ManualImportKnownMedia.From(index));
        });
        if (blockedAfterFirstCheck)
        {
            ManualImportPlan first = await host.PlanManualImportAsync(new ManualImportRequest([Path.Combine(source, "blocked.png")]),
                known.GetAsync, null, default);
            Assert.Equal(ManualImportDisposition.AlreadyInLibrary, Assert.Single(first.Items).Disposition);
            Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog).UpsertPost(
                new("danbooru", "42", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit, RawRating: "e"),
                DateTimeOffset.UnixEpoch.AddSeconds(1));
        }
        ManualImportPlan plan = await host.PlanManualImportAsync(new ManualImportRequest([source]), known.GetAsync, null, default);

        Assert.Equal(1, builds);
        Assert.Equal(ManualImportDisposition.AlreadyInLibrary,
            Assert.Single(plan.Items, item => item.Name == "allowed.png").Disposition);
        Assert.Equal(ManualImportDisposition.New,
            Assert.Single(plan.Items, item => item.Name == "blocked.png").Disposition);

        MediaLibraryEntry missingProviderIdentity = Assert.Single(index.Entries, entry => entry.BooruPostId == "41") with { BooruPostId = null };
        var malformed = ManualImportKnownMedia.From(new([missingProviderIdentity], [], [], complete: true));
        ManualImportPlan unconfirmed = await host.PlanManualImportAsync(new ManualImportRequest([Path.Combine(source, "allowed.png")]),
            _ => Task.FromResult(malformed), null, default);
        Assert.Equal(ManualImportDisposition.New, Assert.Single(unconfirmed.Items).Disposition);
    }

    private static async Task SeedBooruOriginalAsync(BooruCatalogStore catalog, string downloads, string id,
        BooruPostClaimRating rating, string raw, byte[] bytes)
    {
        string directory = Path.Combine(downloads, "danbooru", id);
        Directory.CreateDirectory(directory);
        string name = id + ".png";
        string path = Path.Combine(directory, name);
        await File.WriteAllBytesAsync(path, bytes);
        var item = new
        {
            MediaIdentifier = BooruMediaIdentity.MediaIdentifier(id),
            Variant = "original",
            SourceUrl = "https://offline.invalid/" + id,
            FileName = name,
            OriginalFileName = name,
            Length = bytes.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            Md5 = Convert.ToBase64String(MD5.HashData(bytes))
        };
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [name] = item } }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        catalog.UpsertPost(new BooruPostClaim("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating, RawRating: raw), DateTimeOffset.UnixEpoch);
        catalog.LinkLocalAsset("danbooru", id, asset.AssetId, path);
    }

    private sealed class FixtureFolder(Uri path) : IStorageFolder
    {
        public string Name => System.IO.Path.GetFileName(path.LocalPath);
        public Uri Path => path;
        public bool CanBookmark => false;
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => Task.FromResult(new StorageItemProperties());
        public Task<string?> SaveBookmarkAsync() => Task.FromResult<string?>(null);
        public Task<IStorageFolder?> GetParentAsync() => Task.FromResult<IStorageFolder?>(null);
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
        public IAsyncEnumerable<IStorageItem> GetItemsAsync() => throw new NotSupportedException();
        public Task<IStorageFile?> CreateFileAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFolder?> CreateFolderAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFolder?> GetFolderAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFile?> GetFileAsync(string name) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
