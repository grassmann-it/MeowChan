using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadStorageWorkflowTests
{
    private const BindingFlags DialogState = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo ReadingStatus = typeof(DownloadStorageWindow).GetField("_reading", DialogState)!;
    private static readonly FieldInfo RunningCommand = typeof(DownloadStorageWindow).GetField("_busy", DialogState)!;
    private static readonly FieldInfo CommittingSettings = typeof(DownloadStorageWindow).GetField("_committingSettings", DialogState)!;

    [Fact]
    public void SettingsDefaultPersistsOnlyTheNewDestinationAndDownloadsReadsTheActualStatus() => DownloadWindowFixture.Run(async fixture =>
    {
        MainWindow window = fixture.Window;
        using var target = new TempDirectory();
        string profile = window.SessionHost.ProfileDirectory;
        string previous = window.SessionHost.Config.DownloadPath;
        Directory.CreateDirectory(previous);
        string oldFile = Path.Combine(previous, "original-fixture.bin");
        byte[] bytes = [1, 24, 72, 255];
        File.WriteAllBytes(oldFile, bytes);
        Click(fixture.Find<Button>("SettingsNavigationButton"));
        SettingsEditor editor = window.SettingsEditor;
        var categories = editor.FindControl<StackPanel>("SettingsCategoryLinks")!;
        Click(Assert.Single(categories.Children.OfType<ToggleButton>(), button => Equals(button.Tag, "settings.downloads")));
        await BooruTestSupport.WaitAsync(() => editor.FindControl<Button>("ManageDownloadStorageButton")!.IsEffectivelyVisible,
            "download storage command on the real settings page");
        editor.FindControl<TextBox>("DownloadPathInput")!.Text = target.Path;
        editor.FindControl<NumericUpDown>("ReserveInput")!.Value = 0;
        fixture.Layout();
        Assert.Equal(target.Path, editor.DownloadPath);

        Click(editor.FindControl<Button>("SaveSettingsButton")!);
        DownloadStorageWindow cancelled = await FindStorageAsync(window);
        try
        {
            Assert.True(Find<RadioButton>(cancelled, "DownloadStorageNewOnly").IsChecked);
            Assert.Equal(previous, window.SessionHost.Config.DownloadPath);
        }
        finally { await CloseStorageAsync(cancelled); }
        await BooruTestSupport.WaitAsync(() => !editor.IsBusy, "cancelled destination choice");
        Assert.Equal(previous, Config.LoadConfig(profile).DownloadPath);
        Assert.True(editor.HasUnsavedChanges);

        Click(editor.FindControl<Button>("ManageDownloadStorageButton")!);
        DownloadStorageWindow savedStorage = await FindStorageAsync(window);
        try
        {
            Assert.Contains(savedStorage.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == Texts.T("downloadStorage.target", previous));
        }
        finally { await CloseStorageAsync(savedStorage); }
        await BooruTestSupport.WaitAsync(() => window.IsEnabled, "return to the settings draft");
        Assert.Equal(target.Path, editor.DownloadPath);

        Click(editor.FindControl<Button>("SaveSettingsButton")!);
        DownloadStorageWindow choice = await FindStorageAsync(window);
        try
        {
            Button save = Find<Button>(choice, "DownloadStorageSave");
            await BooruTestSupport.WaitAsync(() => save.IsEffectivelyEnabled, "recorded transfer state before saving");
            Click(save);
            await BooruTestSupport.WaitAsync(() => !editor.IsBusy, "saved destination");
        }
        finally { await CloseStorageAsync(choice); }
        Assert.False(editor.HasError, editor.ErrorMessage);
        Assert.Equal(target.Path, Config.LoadConfig(profile).DownloadPath);
        Assert.Equal(target.Path, window.SessionHost.Config.DownloadPath);
        Assert.Equal(bytes, File.ReadAllBytes(oldFile));
        Assert.Empty(Directory.EnumerateFileSystemEntries(target.Path));

        Click(fixture.Find<Button>("DownloadsNavigationButton"));
        DesktopThreadEntry live = DownloadWindowFixture.Thread(1);
        DesktopThreadEntry completed = DownloadWindowFixture.Thread(2);
        DesktopThreadEntry watched = DownloadWindowFixture.Thread(3, status: MediaWorkStatus.Succeeded);
        fixture.ShowThreads([
            live,
            completed with { Snapshot = completed.Snapshot with { Activity = ThreadActivity.Finished } },
            watched with { Snapshot = watched.Snapshot with { Activity = ThreadActivity.Finished } }
        ]);
        var menu = Assert.IsType<MenuFlyout>(fixture.Find<Button>("DownloadsIntakeMenuButton").Flyout);
        MenuItem storage = Assert.Single(menu.Items.OfType<MenuItem>(), item => AutomationProperties.GetAutomationId(item) == "DownloadsManageStorage");
        storage.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        DownloadStorageWindow management = await FindStorageAsync(window);
        try
        {
            await BooruTestSupport.WaitAsync(() => Find<TextBlock>(management, "DownloadStorageStatus").Text == Texts.T("downloadStorage.noOperation"), "real journal status");
            Click(Find<Button>(management, "DownloadStorageCheckVolume"));
            await BooruTestSupport.WaitAsync(() => Find<TextBlock>(management, "DownloadStorageVolumeStatus").Text ==
                Texts.T("downloadStorage.volumeMatched"), "saved drive at the configured destination");
            Assert.False(Find<Button>(management, "DownloadStorageResume").IsVisible);
            Assert.False(Find<Button>(management, "DownloadStorageRelease").IsVisible);
            Click(Find<Button>(management, "DownloadStoragePreview"));
            ListBox threads = Find<ListBox>(management, "DownloadStorageThreads");
            await BooruTestSupport.WaitAsync(() => threads.ItemsSource != null, "eligible threads from the live projection");
            Assert.Equal(new[] { live.Snapshot.Id, watched.Snapshot.Id },
                threads.ItemsSource!.Cast<DownloadStorageThread>().Select(thread => thread.Id).OrderBy(id => id.Thread));
            Assert.DoesNotContain(Texts.T("downloadStorage.finding.UnsafePath"),
                Find<TextBlock>(management, "DownloadStoragePreview").Text ?? string.Empty);
            Assert.False(Find<Button>(management, "DownloadStorageCopy").IsVisible);
        }
        finally { await CloseStorageAsync(management); }
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void FullInventoryHidesBooruPathsForPresentAndMissingOriginals(bool present, bool unconfirmed) =>
        DownloadWindowFixture.Run(async fixture =>
        {
            using TempDirectory source = new();
            using TempDirectory target = new();
            MainWindow window = fixture.Window;
            DesktopSessionHost host = window.SessionHost;
            Directory.CreateDirectory(host.Config.DownloadPath);
            BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
            const string hiddenId = "793482125";
            string hiddenPath = Path.Combine(source.Path, "danbooru", hiddenId);
            string visiblePath = Path.Combine(source.Path, "danbooru", "109");
            byte[] bytes = [21, 33, 89, 144];
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes));
            await SeedAsync(hiddenPath, hiddenId, BooruPostClaimRating.Explicit, "e");
            await SeedAsync(visiblePath, "109", BooruPostClaimRating.General, "g");
            if (!present) Directory.Delete(hiddenPath, recursive: true);
            SetCeiling(host, BooruPostClaimRating.Explicit);

            Click(fixture.Find<Button>("SettingsNavigationButton"));
            SettingsEditor editor = window.SettingsEditor;
            var categories = editor.FindControl<StackPanel>("SettingsCategoryLinks")!;
            Click(Assert.Single(categories.Children.OfType<ToggleButton>(), button => Equals(button.Tag, "settings.downloads")));
            editor.FindControl<TextBox>("DownloadPathInput")!.Text = target.Path;
            editor.FindControl<NumericUpDown>("ReserveInput")!.Value = 0;
            BooruComponentDispatcher.RecordPhase("arranging the download storage settings draft");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background, BooruComponentDispatcher.Cancellation);
            Click(editor.FindControl<Button>("SaveSettingsButton")!);
            DownloadStorageWindow management = await FindStorageAsync(window);
            try
            {
                RadioButton all = Find<RadioButton>(management, "DownloadStorageAllManaged");
                await BooruTestSupport.WaitAsync(() => all.IsEffectivelyEnabled, "the real relocation status");
                all.IsChecked = true;
                Find<CheckBox>(management, "DownloadStorageIncludeBooru").IsChecked = true;
                Button preview = Find<Button>(management, "DownloadStoragePreview");
                TextBlock summary = Find<TextBlock>(management, "DownloadStoragePreview");
                Click(preview);
                await BooruTestSupport.WaitAsync(() => summary.Text?.Contains(hiddenPath, StringComparison.Ordinal) == true,
                    present ? "the allowed Booru source root" : "the allowed missing directory finding");
                if (!present) Assert.Contains(Texts.T("downloadStorage.finding.MissingMedia"), summary.Text);
                Assert.Contains(visiblePath, summary.Text);

                if (unconfirmed) catalog.MarkContentUnconfirmed(BooruPostKey.FromLegacy("danbooru", hiddenId), BooruPostClaimPresence.Rating);
                else SetCeiling(host, BooruPostClaimRating.General);
                await BooruTestSupport.WaitAsync(() => summary.Text == null && preview.IsEffectivelyEnabled, "the stale preview to clear");
                Click(preview);
                string hidden = Texts.T("downloadStorage.finding.contentHidden");
                await BooruTestSupport.WaitAsync(() => summary.Text?.Contains(hidden, StringComparison.Ordinal) == true,
                    "the redacted preview");
                Assert.Single(summary.Text!.Split('\n').Where(line => line == hidden));
                Assert.DoesNotContain(hiddenPath, summary.Text);
                Assert.DoesNotContain(hiddenId, summary.Text);
                Assert.Contains(visiblePath, summary.Text);
                Assert.Equal(present, Directory.Exists(hiddenPath));
                Assert.Equal(Path.Combine(hiddenPath, "original.png"), catalog.Read().TryGetPost("danbooru", hiddenId)?.LocalPath);
                Assert.False(File.Exists(Path.Combine(host.ProfileDirectory, StorageRelocationJournal.FileName)));
            }
            finally
            {
                try { await CloseStorageAsync(management); }
                finally { await BooruTestSupport.WaitAsync(() => !editor.IsBusy, "the dismissed storage settings save"); }
            }

            async Task SeedAsync(string directory, string id, BooruPostClaimRating rating, string rawRating)
            {
                using MemoryStream payload = new(bytes);
                MediaCommitResult result = await new MediaStore().CommitLocalFileAsync(directory, "original.png",
                    BooruMediaIdentity.MediaIdentifier(id), "original.png", payload, sha256, bytes.Length, BooruComponentDispatcher.Cancellation);
                catalog.UpsertPost(new("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating, RawRating: rawRating), DateTimeOffset.UtcNow);
                catalog.LinkLocalAsset("danbooru", id, result.AssetId!, result.Path);
            }
        });

    [Fact]
    public void StorageBooruVisibilityCachesUnchangedCatalogAndInvalidatesOnBoundaryOrObservationChanges() =>
        DownloadWindowFixture.Run(async fixture =>
        {
            using TempDirectory source = new();
            DesktopSessionHost host = fixture.Window.SessionHost;
            BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
            string explicitPath = Path.Combine(source.Path, "danbooru", "501");
            string generalPath = Path.Combine(source.Path, "danbooru", "502");
            byte[] bytes = [1, 2, 3, 4];
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes));
            await SeedAsync(explicitPath, "501", BooruPostClaimRating.Explicit, "e");
            await SeedAsync(generalPath, "502", BooruPostClaimRating.General, "g");
            SetCeiling(host, BooruPostClaimRating.Explicit);

            int scansBefore = host.StorageBooruVisibilityScansForTests;
            var first = await host.ReadStorageBooruVisibilityAsync([], [], default);
            var second = await host.ReadStorageBooruVisibilityAsync([], [], default);
            Assert.NotNull(first);
            Assert.Empty(first!.Value.HiddenDirectories);
            Assert.NotNull(second);
            Assert.Empty(second!.Value.HiddenDirectories);
            Assert.Equal(scansBefore + 1, host.StorageBooruVisibilityScansForTests);

            // Lowering the ceiling invalidates the cached scan and then caches the stricter result.
            SetCeiling(host, BooruPostClaimRating.General);
            var tightened = await host.ReadStorageBooruVisibilityAsync([], [], default);
            var tightenedAgain = await host.ReadStorageBooruVisibilityAsync([], [], default);
            Assert.Contains(explicitPath, tightened!.Value.HiddenDirectories);
            Assert.DoesNotContain(generalPath, tightened.Value.HiddenDirectories);
            Assert.Equal(tightened.Value.HiddenDirectories, tightenedAgain!.Value.HiddenDirectories);
            Assert.Equal(scansBefore + 2, host.StorageBooruVisibilityScansForTests);

            // An active observed page bypasses the cache so transient stricter evidence hides immediately.
            BooruPostClaim incoming = new("danbooru", "502", BooruPostClaimPresence.Rating,
                Rating: BooruPostClaimRating.Explicit, RawRating: "e");
            using (catalog.HoldObservedPage([incoming]))
            {
                var duringPage = await host.ReadStorageBooruVisibilityAsync([], [], default);
                Assert.Contains(generalPath, duringPage!.Value.HiddenDirectories);
            }
            var afterPage = await host.ReadStorageBooruVisibilityAsync([], [], default);
            Assert.DoesNotContain(generalPath, afterPage!.Value.HiddenDirectories);

            // Marking a post unconfirmed bumps LocalRatingRevision and immediately hides its directory.
            catalog.MarkContentUnconfirmed(BooruPostKey.FromLegacy("danbooru", "502"), BooruPostClaimPresence.Rating);
            var unconfirmed = await host.ReadStorageBooruVisibilityAsync([], [], default);
            Assert.Contains(generalPath, unconfirmed!.Value.HiddenDirectories);

            async Task SeedAsync(string directory, string id, BooruPostClaimRating rating, string rawRating)
            {
                using MemoryStream payload = new(bytes);
                MediaCommitResult result = await new MediaStore().CommitLocalFileAsync(directory, "original.png",
                    BooruMediaIdentity.MediaIdentifier(id), "original.png", payload, sha256, bytes.Length, BooruComponentDispatcher.Cancellation);
                catalog.UpsertPost(new("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating, RawRating: rawRating), DateTimeOffset.UtcNow);
                catalog.LinkLocalAsset("danbooru", id, result.AssetId!, result.Path);
            }
        });

    [Fact]
    public void VolumeCheckReportsForeignAndUnavailableDriveWithoutWritingToTheFolder() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var root = new TempDirectory();
        string destination = Path.Combine(root.Path, "downloads");
        Directory.CreateDirectory(destination);
        Window owner = new() { Width = 900, Height = 750 };
        owner.Show();
        using var dialog = new DownloadStorageWindow(destination, null, confirmedRoot: new(destination, "foreign-fixture-volume"));
        Task shown = dialog.ShowDialog(owner);
        try
        {
            Button check = Find<Button>(dialog, "DownloadStorageCheckVolume");
            TextBlock status = Find<TextBlock>(dialog, "DownloadStorageVolumeStatus");
            Click(check);
            await BooruTestSupport.WaitAsync(() => status.Text == Texts.T("downloadStorage.volumeMismatch"), "foreign drive");
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));

            Directory.Delete(destination);
            Click(check);
            await BooruTestSupport.WaitAsync(() => status.Text == Texts.T("downloadStorage.volumeUnavailable"), "missing destination");
            Assert.False(Directory.Exists(destination));
        }
        finally
        {
            try { await CloseStorageAsync(dialog, shown); }
            finally { owner.Close(); }
        }
    });

    [Fact]
    public void SelectedThreadsUseAnOrderedExactSelectionAndRequireExplicitCopyConfirmation() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string destination = Path.GetFullPath("destination");
        DownloadStorageThread[] threads = [Thread("1"), Thread("2"), Thread("3")];
        var requests = new List<DownloadStorageRequest>();
        var commands = new List<string>();
        var actions = new DownloadStorageActions((request, _) =>
        {
            requests.Add(request);
            return Task.FromResult(Preview(threads, (move, _) =>
            {
                commands.Add(move ? "move" : "copy");
                return Task.CompletedTask;
            }));
        }, _ => Task.FromResult<DownloadStorageStatus?>(null), _ => Task.CompletedTask, _ => Task.CompletedTask, null);
        Window owner = new() { Width = 900, Height = 750 };
        owner.Show();
        using var dialog = new DownloadStorageWindow(destination, actions, () => { commands.Add("save"); return Task.CompletedTask; });
        Task shown = dialog.ShowDialog(owner);
        try
        {
            await BooruTestSupport.WaitAsync(() => Find<RadioButton>(dialog, "DownloadStorageSelectedThreads").IsEnabled, "read status");
            Find<RadioButton>(dialog, "DownloadStorageSelectedThreads").IsChecked = true;
            Click(Find<Button>(dialog, "DownloadStoragePreview"));
            Assert.Empty(Assert.Single(requests).Threads);
            Assert.False(Find<Button>(dialog, "DownloadStorageCopy").IsVisible);
            await BooruTestSupport.WaitAsync(() => dialog.GetVisualDescendants().OfType<CheckBox>().Any(box =>
                AutomationProperties.GetAutomationId(box) == "DownloadStorageThread:test/b/2"), "the two eligible thread rows");
            CheckBox first = Find<CheckBox>(dialog, "DownloadStorageThread:test/b/1");
            CheckBox second = Find<CheckBox>(dialog, "DownloadStorageThread:test/b/2");
            first.IsChecked = true;
            second.IsChecked = true;
            Click(Find<Button>(second.GetVisualAncestors().OfType<StackPanel>().First(), "DownloadStoragePrioritize"));
            Click(Find<Button>(dialog, "DownloadStoragePreview"));
            Assert.Equal(new[] { threads[1].Id, threads[0].Id }, requests[^1].Threads);
            Assert.Equal(DownloadStorageScope.SelectedThreads, requests[^1].Scope);
            Assert.False(requests[^1].IncludeBooru);
            Assert.Equal(destination, requests[^1].Destination);

            second.IsChecked = false;
            Assert.False(Find<Button>(dialog, "DownloadStorageCopy").IsVisible);
            Click(Find<Button>(dialog, "DownloadStoragePreview"));
            Assert.Equal(threads[0].Id, Assert.Single(requests[^1].Threads));
            Assert.False(Find<Button>(dialog, "DownloadStorageMove").IsVisible);
            Click(Find<Button>(dialog, "DownloadStorageCopy"));
            Window prompt = await OwnedAsync(dialog, "DownloadStorageConfirm");
            prompt.Close();
            await BooruTestSupport.WaitAsync(() => dialog.IsEnabled, "rejected copy confirmation");
            Assert.Empty(commands);
            Click(Find<Button>(dialog, "DownloadStorageCopy"));
            Click(Find<Button>(await OwnedAsync(dialog, "DownloadStorageConfirm"), "DownloadStorageConfirm.accept"));
            await BooruTestSupport.WaitAsync(() => commands.Count == 2, "confirmed copy request");
            Assert.Equal(new[] { "save", "copy" }, commands);
            Assert.Equal(Texts.T("downloadStorage.noOperation"), Find<TextBlock>(dialog, "DownloadStorageStatus").Text);
            Click(Find<Button>(dialog, "DownloadStorageClose"));
            await shown;
        }
        finally
        {
            try { await CloseStorageAsync(dialog, shown); }
            finally { owner.Close(); }
        }
    });

    [Fact]
    public void FullInventoryRequiresBooruOptInAndMoveUsesRecordedStatusAndExplicitResume() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string destination = Path.GetFullPath("destination");
        Guid operation = Guid.NewGuid();
        DownloadStorageStatus? status = null;
        var requests = new List<DownloadStorageRequest>();
        var actions = new DownloadStorageActions((request, _) =>
        {
            requests.Add(request);
            return Task.FromResult(Preview([], (move, _) =>
            {
                Assert.True(move);
                status = new(operation, Texts.T("downloadStorage.phase.WaitingForTransfers"), destination, Texts.T("downloadStorage.allWithBooru"),
                    20, 10, 5, 5, true, ["fixture protected reference"], true, true, true, false, CanEnd: true);
                return Task.CompletedTask;
            }, canMove: true));
        }, _ => Task.FromResult(status), _ =>
        {
            Assert.Equal(operation, status?.OperationId);
            status = status! with { Phase = Texts.T("downloadStorage.phase.Blocked"), CanResume = false, CanEnd = true };
            return Task.CompletedTask;
        }, _ =>
        {
            status = status! with { Phase = Texts.T("downloadStorage.phase.Paused"), CanPause = false, CanEnd = true };
            return Task.CompletedTask;
        }, null, _ =>
        {
            status = status! with
            {
                Phase = Texts.T("downloadStorage.phase.Completed"),
                BlocksNewOperation = false,
                CanResume = false,
                CanPause = false,
                CanEnd = false,
                Findings = [.. status.Findings, Texts.T("downloadStorage.finding.StoppedByUser")]
            };
            return Task.CompletedTask;
        });
        Window owner = new() { Width = 900, Height = 750 };
        owner.Show();
        using var dialog = new DownloadStorageWindow(destination, actions);
        Task shown = dialog.ShowDialog(owner);
        try
        {
            await BooruTestSupport.WaitAsync(() => Find<RadioButton>(dialog, "DownloadStorageAllManaged").IsEnabled, "read status");
            Find<RadioButton>(dialog, "DownloadStorageAllManaged").IsChecked = true;
            Click(Find<Button>(dialog, "DownloadStoragePreview"));
            Assert.False(Assert.Single(requests).IncludeBooru);
            Find<CheckBox>(dialog, "DownloadStorageIncludeBooru").IsChecked = true;
            Find<CheckBox>(dialog, "DownloadStoragePrivateDestination").IsChecked = true;
            Assert.False(Find<Button>(dialog, "DownloadStorageMove").IsVisible);
            Click(Find<Button>(dialog, "DownloadStoragePreview"));
            DownloadStorageRequest confirmed = requests[^1];
            Assert.Equal(DownloadStorageScope.AllManaged, confirmed.Scope);
            Assert.True(confirmed.IncludeBooru);
            Assert.True(confirmed.PrivateDestination);
            Assert.Empty(confirmed.Threads);
            string summary = Find<TextBlock>(dialog, "DownloadStoragePreview").Text!;
            Assert.Contains(Texts.T("downloadStorage.free", "50 B"), summary);
            Assert.Contains("fixture finding: 2 files outside the verified inventory", summary);
            Click(Find<Button>(dialog, "DownloadStorageMove"));
            Click(Find<Button>(await OwnedAsync(dialog, "DownloadStorageConfirm"), "DownloadStorageConfirm.accept"));
            TextBlock statusText = Find<TextBlock>(dialog, "DownloadStorageStatus");
            await BooruTestSupport.WaitAsync(() => statusText.Text?.Contains("fixture protected reference", StringComparison.Ordinal) == true, "recorded phase and findings");
            Assert.Contains(Texts.T("downloadStorage.totals", "20 B", "10 B", "5 B", "5 B"), statusText.Text);
            Assert.Contains(Texts.T("downloadStorage.releaseRecorded"), statusText.Text);
            Assert.False(Find<Button>(dialog, "DownloadStorageMove").IsVisible);
            Click(Find<Button>(dialog, "DownloadStoragePause"));
            await BooruTestSupport.WaitAsync(() => statusText.Text?.Contains(Texts.T("downloadStorage.phase.Paused"), StringComparison.Ordinal) == true,
                "recorded paused state");
            await CloseStorageAsync(dialog, shown);

            using var reopened = new DownloadStorageWindow(destination, actions);
            Task reopenedShown = reopened.ShowDialog(owner);
            try
            {
                Button resume = Find<Button>(reopened, "DownloadStorageResume");
                await BooruTestSupport.WaitAsync(() => resume.IsVisible && resume.IsEffectivelyEnabled, "recorded request after reopening");
                Click(resume);
                await BooruTestSupport.WaitAsync(() => Find<TextBlock>(reopened, "DownloadStorageStatus").Text?
                    .Contains(Texts.T("downloadStorage.phase.Blocked"), StringComparison.Ordinal) == true,
                    "recorded blocked status after resume");
                Button end = Find<Button>(reopened, "DownloadStorageEnd");
                Assert.True(end.IsVisible && end.IsEffectivelyEnabled);
                Click(end);
                Click(Find<Button>(await OwnedAsync(reopened, "DownloadStorageEndConfirm"), "DownloadStorageEndConfirm.accept"));
                await BooruTestSupport.WaitAsync(() => Find<TextBlock>(reopened, "DownloadStorageStatus").Text?
                    .Contains(Texts.T("downloadStorage.finding.StoppedByUser"), StringComparison.Ordinal) == true,
                    "ended transfer unblocks new operations");
                Assert.True(Find<RadioButton>(reopened, "DownloadStorageAllManaged").IsEnabled);
            }
            finally { await CloseStorageAsync(reopened, reopenedShown); }
        }
        finally
        {
            try { await CloseStorageAsync(dialog, shown); }
            finally { owner.Close(); }
        }
    });

    private static DownloadStorageThread Thread(string id) => new(new("test", "b", id), "Thread " + id,
        "https://fixture.invalid/b/thread/" + id, 1, 10);

    private static void SetCeiling(DesktopSessionHost host, BooruPostClaimRating maximum)
    {
        ProfileLease lease = host.ProfileLeaseForTests;
        var store = new BooruContentProfileStore(lease);
        CancellationToken cancellation = BooruComponentDispatcher.Cancellation;
        BooruContentProfileSnapshot snapshot;
        using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter(cancellation))
            snapshot = store.SaveAdmitted(new(maximum, string.Empty, []), store.Load().Revision, writer, cancellation);
        host.LocalMediaContent.Publish(snapshot);
    }

    private static DownloadStoragePreview Preview(IReadOnlyList<DownloadStorageThread> threads,
        Func<bool, CancellationToken, Task> start, bool canMove = false) =>
        new(threads, [Path.GetFullPath("source")], 3, 30, 50, 1,
            ["fixture finding: 2 files outside the verified inventory"], start, CanMove: canMove);

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static T Find<T>(Control parent, string id) where T : Control => Assert.Single(parent.GetVisualDescendants().OfType<T>(),
        control => AutomationProperties.GetAutomationId(control) == id);

    private static async Task<DownloadStorageWindow> FindStorageAsync(Window owner) =>
        Assert.IsType<DownloadStorageWindow>(await OwnedAsync(owner, "DownloadStorageWindow"));

    private static async Task CloseStorageAsync(DownloadStorageWindow dialog, Task? shown = null)
    {
        foreach (Window child in dialog.OwnedWindows.Reverse().ToArray())
            if (child.PlatformImpl != null) child.Close();
        await BooruTestSupport.WaitAsync(() => !(bool)CommittingSettings.GetValue(dialog)!, "the storage settings commit");
        if (dialog.PlatformImpl != null) dialog.Close();
        if (shown != null) await shown;
        // Closing cancels reads, but their continuations still own the dialog's status and preview state.
        await BooruTestSupport.WaitAsync(() => dialog.PlatformImpl == null
            && !(bool)ReadingStatus.GetValue(dialog)! && !(bool)RunningCommand.GetValue(dialog)!,
            "the closed storage dialog and its pending work");
    }

    private static async Task<Window> OwnedAsync(Window owner, string id)
    {
        await BooruTestSupport.WaitAsync(() => owner.OwnedWindows.Any(Matches), id);
        return Assert.Single(owner.OwnedWindows, Matches);
        bool Matches(Window window) => window.IsVisible && AutomationProperties.GetAutomationId(window) == id;
    }
}
