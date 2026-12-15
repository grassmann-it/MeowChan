using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Archive;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Ratings;
using MeowChan.Tags;
using MeowChan.Persistence;
using MeowChan.Interfaces;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.DesktopSmoke;

/// <summary>Opt-in private fixtures; real controls plus explicitly separated controlled service outcomes.</summary>
internal static class ArchiveCleanupChecks
{
    private static ResourceId Id(string thread) => new("4chan", "g", thread);
    private static string MediaRoot(string profile) => profile + "-cleanup-media";
    private static string Media(string profile, string thread) => StorageLayout.GetThreadDirectory(MediaRoot(profile), "4chan", "g", thread);
    private static readonly List<object> Evidence = [];
    private static readonly (string Thread, ArchiveCleanupReason Reason)[] Annotated = [
        ("106", ArchiveCleanupReason.MediaLabel), ("107", ArchiveCleanupReason.OpenTagQueue)
    ];
    private const string AnnotatedOriginal = "asset0.png";

    internal static async Task SeedAsync(string profile)
    {
        string root = MediaRoot(profile);
        Require(!Directory.Exists(root), "Cleanup refuses an existing fixture media root.");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, ".cleanup-smoke-owned"), "Disposable archive cleanup fixture");
        Config config = Config.LoadConfig(profile); config.DownloadPath = root;
        config.DownloadsPaused = false; config.SaveUrlsOnExit = true; config.SaveConfig(profile);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await new SessionStore(profile, lease).SaveAsync(new SessionSnapshot { SuppressedThreadUrls = ["https://offline.invalid/retain-suppression"] });
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        for (int n = 0; n < 8; n++)
        {
            string thread = (100 + n).ToString(); string directory = Media(profile, thread);
            int count = n < 4 ? n : 1;
            if (n != 5)
            {
                Directory.CreateDirectory(directory); Dictionary<string, object> entries = new();
                for (int i = 0; i < count; i++)
                {
                    byte[] bytes = [(byte)n, (byte)i, 41, 59]; string name = n >= 6 ? AnnotatedOriginal : $"asset{i}.bin";
                    await File.WriteAllBytesAsync(Path.Combine(directory, name), bytes);
                    entries[name] = new { MediaIdentifier = $"asset{i}", SourceUrl = "https://offline.invalid/" + name,
                        FileName = name, Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Md5 = Convert.ToBase64String(MD5.HashData(bytes)) };
                }
                if (entries.Count > 0) await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"), JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
            }
            else directory = Path.Combine(root, "unwitnessed-legacy-location", thread);
            await catalog.RegisterThreadAsync(new(Id(thread), $"https://boards.4chan.org/g/thread/{thread}", "Cleanup fixture " + thread, directory, true));
            await catalog.CaptureAsync(new(Id(thread), $"https://boards.4chan.org/g/thread/{thread}", "Cleanup fixture " + thread,
                ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory,
                [new CapturedPost(thread, 0, PostFieldPresence.All, Html: "<p>Disposable cleanup fixture text</p>", Attachments: [])]));
        }
        new ThreadFavoriteStore(profile, lease).Set(Id("104"), true);
        foreach (var (thread, reason) in Annotated)
        {
            string directory = Media(profile, thread);
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory, profile, CancellationToken.None);
            MediaAssetReference asset = manifest.GetPage(0, 1).Single();
            if (reason == ArchiveCleanupReason.MediaLabel)
                Require(new MediaRatingStore(profile, lease).SetLabel(FavoriteAssetKey.From(Id(thread), asset), MediaLabelColors.Red).Changed,
                    "Could not seed the color-only original.");
            else
            {
                GalleryEntry entry = new(new GalleryAssetKey(Id(thread), directory, asset.AssetId),
                    manifest, asset, null, null, false, true);
                TagQueueItem item = TagQueueItem.From(entry, DateTimeOffset.UtcNow)
                    ?? throw new InvalidOperationException("Could not derive the synthetic tagging task.");
                Require(new TagQueueStore(profile, lease).Add([item]).Added == 1, "Could not seed the open tagging task.");
            }
        }
        Directory.CreateDirectory(Path.Combine(root, "export"));
        await File.WriteAllTextAsync(Path.Combine(root, "export", "index.html"), "retained export");
    }

    internal static void Cleanup(string profile)
    {
        string root = MediaRoot(profile);
        if (File.Exists(Path.Combine(root, ".cleanup-smoke-owned"))) Directory.Delete(root, true);
    }

    internal static async Task RunAsync(MainWindow owner)
    {
        Texts.SetLanguage(Environment.GetEnvironmentVariable("MEOWCHAN_CLEANUP_LANGUAGE") ?? "en");
        Avalonia.Application.Current!.RequestedThemeVariant = Environment.GetEnvironmentVariable("MEOWCHAN_CLEANUP_THEME") == "Light"
            ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        if (int.TryParse(Environment.GetEnvironmentVariable("MEOWCHAN_CLEANUP_WIDTH"), out int width))
        { Require(width >= 640 && width <= 1520, "Cleanup fixture width must be 640–1520 DIP."); owner.Width = width; }
        if (int.TryParse(Environment.GetEnvironmentVariable("MEOWCHAN_CLEANUP_HEIGHT"), out int height))
        { Require(height >= 480 && height <= 1000, "Cleanup fixture height must be 480–1000 DIP."); owner.Height = height; }
        owner.UpdateLayout();
        ArchiveCleanupPreview preview = await owner.SessionHost.PrepareArchiveCleanupAsync([]);
        Require(preview.Complete && !preview.IsStale && preview.Rows.Count == 8, "Real fixture inventory is incomplete.");
        Require(preview.Rows.Count(row => row.Eligibility == ArchiveCleanupEligibility.Candidate) == 3, "Expected only real 0/1/2 candidates.");
        await ControlledChecksAsync(owner, preview);
        await RealPreviewAsync(owner, preview);
        await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "smoke-archive-cleanup-evidence.json"),
            JsonSerializer.Serialize(Evidence, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("SMOKE archive cleanup: private inventory, unchanged archive on reopen, and stale/cancel/failure/selection/focus checks passed.");
    }

    private static async Task ControlledChecksAsync(Window owner, ArchiveCleanupPreview preview)
    {
        int prepareCalls = 0, executionCalls = 0, previewCalls = 0;
        TaskCompletionSource<ArchiveCleanupPreview>? pendingPreview = null;
        TaskCompletionSource<CancellationToken> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ArchiveCleanupDialog dialog = new((_, token) =>
            {
                Interlocked.Increment(ref previewCalls);
                started.TrySetResult(token);
                return pendingPreview?.Task ?? Task.FromResult(preview);
            },
            (_, _, _) => { prepareCalls++; throw new InvalidOperationException("Unexpected execution preparation"); },
            (_, _) => { executionCalls++; throw new InvalidOperationException("Unexpected execution"); }, () => []);
        Task closed = Show(dialog, owner);
        await Ready(dialog); await CheckFocusAsync(dialog, "Refresh", "open");
        await CheckSelectionSummaryAsync(dialog, 0, 0);
        RequirePreviewOnlyControls(dialog);
        Capture(dialog, "initial-controlled");
        await SearchAsync(dialog, "100", [Id("100")]); Click(dialog, "SelectShown");
        await SearchAsync(dialog, "102", [Id("102")]); Click(dialog, "SelectShown");
        await CheckSelectionSummaryAsync(dialog, 2, 1);
        await InspectSelectionAsync(dialog, [Id("100"), Id("102")]);
        Capture(dialog, "selection");
        C<Button>(dialog, "Back").RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await CheckFocusAsync(dialog, "InspectSelection", "selection-escape");
        Require(C<TextBox>(dialog, "Search").Text == "102" && ListedIds(dialog).SequenceEqual([Id("102")]),
            "Returning from selection inspection lost the search.");
        await CheckSelectionSummaryAsync(dialog, 2, 1);
        await SearchAsync(dialog, "103", [Id("103")], selectShownEnabled: false); Require(!C<Button>(dialog, "SelectShown").IsEnabled, "More than two assets became selectable.");
        C<ComboBox>(dialog, "Filter").SelectedIndex = 2; await SearchAsync(dialog, "104", [Id("104")], selectShownEnabled: false);
        Require(!C<Button>(dialog, "SelectShown").IsEnabled, "Protected rows became selectable.");
        await CheckSelectionSummaryAsync(dialog, 2, 2);
        await InspectSelectionAsync(dialog, [Id("100"), Id("102")]);
        Click(dialog, "Back"); await CheckFocusAsync(dialog, "InspectSelection", "selection-back");
        Require(C<ComboBox>(dialog, "Filter").SelectedIndex == 2 && ListedIds(dialog).SequenceEqual([Id("104")]),
            "Returning from selection inspection lost the eligibility filter.");
        pendingPreview = new(TaskCreationOptions.RunContinuationsAsynchronously);
        started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(dialog, "Refresh");
        Require(!C<Button>(dialog, "InspectSelection").IsEnabled && !C<ListBox>(dialog, "List").IsEnabled,
            "Refresh retained a usable selection.");
        await Program.WaitUntilAsync(() => started.Task.IsCompletedSuccessfully);
        Require(previewCalls == 2, "Refresh did not request a new inventory.");
        Click(dialog, "Cancel");
        Require(started.Task.Result.IsCancellationRequested, "Cancel did not reach the preview token.");
        pendingPreview.SetResult(preview); await Ready(dialog);
        await CheckSelectionSummaryAsync(dialog, 0, 0);
        Require(!C<Button>(dialog, "InspectSelection").IsEnabled && !C<Button>(dialog, "SelectShown").IsEnabled,
            "Canceled late preview was adopted.");
        Require(C<TextBlock>(dialog, "Status").Text == Texts.T("archive.cleanup.status.checkCanceled")
            && !C<Button>(dialog, "Cancel").IsVisible, "Canceled inventory retained an in-progress status or busy action.");
        await CheckFocusAsync(dialog, "Refresh", "preview-cancel"); Capture(dialog, "preview-canceled");
        pendingPreview = null; Click(dialog, "Refresh"); await Ready(dialog);
        C<ComboBox>(dialog, "Filter").SelectedIndex = 0; await SearchAsync(dialog, "100", [Id("100")]); Click(dialog, "SelectShown");
        await InspectSelectionAsync(dialog, [Id("100")]);
        string language = Texts.Language;
        Texts.SetLanguage(language == "en" ? "de" : "en");
        await InspectRowsAsync(dialog, [Id("100")]);
        Texts.SetLanguage(language);
        dialog.InvalidatePreview();
        await CheckFocusAsync(dialog, "Refresh", "selection-invalidated");
        await CheckSelectionSummaryAsync(dialog, 0, 0);
        Require(!C<Button>(dialog, "InspectSelection").IsEnabled, "Invalidating an inspected selection left stale actions available.");

        pendingPreview = new(TaskCreationOptions.RunContinuationsAsynchronously);
        started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(dialog, "Refresh");
        await Program.WaitUntilAsync(() => started.Task.IsCompletedSuccessfully);
        dialog.InvalidatePreview();
        Require(started.Task.Result.IsCancellationRequested, "Invalidation left the inventory running.");
        pendingPreview.SetResult(preview); await Ready(dialog);
        await CheckSelectionSummaryAsync(dialog, 0, 0);
        Require(!C<Button>(dialog, "SelectShown").IsEnabled, "Invalidation adopted a late inventory.");
        await CheckFocusAsync(dialog, "Refresh", "profile-stale"); Capture(dialog, "stale");

        pendingPreview = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingPreview.SetException(new IOException("fixture inventory failure"));
        Click(dialog, "Refresh"); await Ready(dialog);
        Require(!C<Button>(dialog, "InspectSelection").IsEnabled, "A failed refresh offered selection inspection.");
        await CheckOutcomeVisibleAsync(dialog, "inventory-failure");
        Capture(dialog, "inventory-failure");

        pendingPreview = new(TaskCreationOptions.RunContinuationsAsynchronously);
        started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(dialog, "Refresh");
        await Program.WaitUntilAsync(() => started.Task.IsCompletedSuccessfully);
        dialog.CancelForShutdown();
        Require(started.Task.Result.IsCancellationRequested, "Shutdown did not cancel the inventory.");
        pendingPreview.SetResult(preview); await Ready(dialog);
        Require(dialog.IsVisible && !dialog.ArchiveChanged && prepareCalls == 0 && executionCalls == 0,
            "The preview flow changed the archive, attempted deletion, or closed during shutdown cancellation.");
        RequirePreviewOnlyControls(dialog);
        Click(dialog, "Close"); await closed;
    }

    private static async Task RealPreviewAsync(MainWindow owner, ArchiveCleanupPreview baseline)
    {
        DesktopSessionHost host = owner.SessionHost; string profile = host.ProfileDirectory;
        var before = host.GetView(); bool paused = host.IsPaused;
        string root = MediaRoot(profile);
        Dictionary<string, byte[]> mediaBefore = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes, StringComparer.Ordinal);
        Click(owner.FindControl<Button>("ArchiveNavigationButton")!);
        await Program.WaitUntilAsync(() => !owner.ArchivePage.IsBusy);
        // Visiting the Archive answers the one-time Archive hint and stores that preference (4b79032e, AP1): it is the visit, not
        // the cleanup, so the durable baseline is taken once that write has landed.
        await Program.WaitUntilAsync(() => HintSeenStored(profile), () => "Archive hint preference not stored yet");
        var protectedBefore = Durable(profile);
        Button entry = owner.ArchivePage.FindControl<Button>("ArchivePageMenu")
            ?? throw new InvalidOperationException("The Archive page menu is missing.");
        void OpenCleanup()
        {
            Require(entry.IsEffectivelyVisible && entry.IsEnabled && entry.Focus(NavigationMethod.Tab), "The Archive page menu is unavailable.");
            SmokeActionClick.Execute(entry);
            ContextMenu menu = entry.ContextMenu is { IsOpen: true } opened ? opened
                : throw new InvalidOperationException("The Archive page menu did not open.");
            MenuItem action = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "archive.cleanup"));
            Require(action.IsEffectivelyEnabled, "The Archive cleanup command is unavailable.");
            SmokeActionClick.Execute(action);
        }
        OpenCleanup();
        await Program.WaitUntilAsync(() => owner.OwnedWindows.OfType<ArchiveCleanupDialog>().Any());
        ArchiveCleanupDialog dialog = owner.OwnedWindows.OfType<ArchiveCleanupDialog>().Single(); await Ready(dialog);
        await CheckSelectionSummaryAsync(dialog, 0, 0);
        RequirePreviewOnlyControls(dialog);
        Capture(dialog, "real-preview"); Click(dialog, "Close");
        await Program.WaitUntilAsync(() => !owner.OwnedWindows.Contains(dialog));
        Require(File.Exists(Path.Combine(Media(profile, "102"), "asset0.bin")), "Closing preview deleted real media.");
        Require(ReferenceEquals(owner.ArchivePage.ActionOriginFocusTarget(entry), entry), "The page menu must take focus back.");
        await Program.WaitUntilAsync(() => entry.IsEnabled && ReferenceEquals(owner.FocusManager?.GetFocusedElement(), entry),
            () => "Cleanup focus after close: " + (owner.FocusManager?.GetFocusedElement() as Control)?.Name);
        await CheckFocusAsync(owner, entry, "entry-return");
        OpenCleanup();
        await Program.WaitUntilAsync(() => owner.OwnedWindows.OfType<ArchiveCleanupDialog>().Any());
        dialog = owner.OwnedWindows.OfType<ArchiveCleanupDialog>().Single(); await Ready(dialog);
        foreach (var (thread, reason) in Annotated)
            await CheckAnnotatedRowAsync(dialog, thread, reason);
        await SearchAsync(dialog, "100", [Id("100")], selectShownEnabled: false);
        await SearchAsync(dialog, "101", [Id("101")]); Click(dialog, "SelectShown");
        await SearchAsync(dialog, "102", [Id("102")]); Click(dialog, "SelectShown");
        await CheckSelectionSummaryAsync(dialog, 2, 1);
        Click(dialog, "InspectSelection");
        await CheckFocusAsync(dialog, "Back", "real-file-review");
        ListBox reviewedFiles = C<ListBox>(dialog, "ReviewFiles");
        await Program.WaitUntilAsync(() => reviewedFiles.GetVisualDescendants().OfType<CheckBox>()
            .Any(choice => choice.Name == "ArchiveCleanupChooseFile" && choice.IsChecked == true
                && VisibilityOf(choice, dialog).FullyVisible));
        var reviewItems = reviewedFiles.Items.Cast<ArchiveCleanupTrashFile>().ToArray();
        Require(reviewItems.Length == 3 && reviewItems.Select(file => file.Occurrence.Thread)
            .ToHashSet().SetEquals([Id("101"), Id("102")]), "The review did not retain the selection across filters.");
        Require(C<TextBlock>(dialog, "MoveSummary").Text == Texts.T("archive.cleanup.trash.selection", 3, SizeText.Format(12)),
            "The review did not include all three unprotected files.");
        Require(C<Button>(dialog, "Move").IsEnabled, "The verified files did not offer a move to trash.");
        Click(dialog, "Back"); await CheckFocusAsync(dialog, "InspectSelection", "real-selection-back");
        Capture(dialog, "real-selection");
        Require(!dialog.ArchiveChanged, "Selection inspection changed the archive.");
        Require(host.IsPaused == paused && before.Threads.SequenceEqual(host.GetView().Threads) && before.Boards.SequenceEqual(host.GetView().Boards),
            "Preview changed global pause or watches.");
        Click(dialog, "Close"); await Program.WaitUntilAsync(() => !owner.OwnedWindows.Contains(dialog));
        string[] mediaAfter = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
        Require(mediaBefore.Keys.Order(StringComparer.Ordinal).SequenceEqual(mediaAfter), "Preview changed the media file inventory.");
        foreach (string path in mediaAfter)
        {
            byte[] current = await File.ReadAllBytesAsync(path);
            Require(mediaBefore[path].SequenceEqual(current), "Preview changed " + Path.GetRelativePath(root, path));
        }
        var after = Durable(profile);
        Require(protectedBefore.Keys.Order().SequenceEqual(after.Keys.Order()) && protectedBefore.All(pair => pair.Value.SequenceEqual(after[pair.Key])),
            "Cleanup changed durable watches/suppression/protection/settings: " + string.Join(", ", protectedBefore.Keys.Union(after.Keys)
                .Where(key => !protectedBefore.TryGetValue(key, out byte[]? old) || !after.TryGetValue(key, out byte[]? now) || !old.SequenceEqual(now))));
        await using (ArchiveReader reopened = await ArchiveReader.OpenAsync(profile))
        {
            foreach (ArchiveCleanupPreviewRow row in baseline.Rows)
                Require((await reopened.ReadThreadAsync(row.Id))?.Summary == row.Summary,
                    "Fresh reader returned a changed or missing catalog row for " + row.Id.Thread);
        }
        Evidence.Add(new { stage = "real-private-preview", retained = baseline.Rows.Select(row => row.Id.Thread).ToArray(),
            unchangedMedia = mediaAfter.Select(path => Path.GetRelativePath(root, path)).ToArray(), freshCatalogReader = true,
            unchangedFiles = after.Keys.Order().ToArray(), globalPause = host.IsPaused });
        Control resultTarget = owner.ArchivePage.ActionOriginFocusTarget(entry) ?? entry;
        await Program.WaitUntilAsync(() => entry.IsEnabled && ReferenceEquals(owner.FocusManager?.GetFocusedElement(), resultTarget),
            () => "expected " + resultTarget.Name + ", focused " + ((owner.FocusManager?.GetFocusedElement() as Control)?.Name ?? "none"));
        await CheckFocusAsync(owner, resultTarget, "real-result-return");
    }

    private static async Task CheckAnnotatedRowAsync(Window dialog, string thread, ArchiveCleanupReason reason)
    {
        ResourceId id = Id(thread);
        bool canOptIn = reason == ArchiveCleanupReason.MediaLabel;
        await SearchAsync(dialog, thread, [id], selectShownEnabled: canOptIn);
        ListBox list = C<ListBox>(dialog, "List");
        ArchiveCleanupPreviewRow row = list.Items.Cast<ArchiveCleanupPreviewRow>().Single();
        Require(row.Id == id && row.Eligibility == ArchiveCleanupEligibility.Protected && row.Media.SavedAssetCount == 1
            && row.Reasons.SequenceEqual([reason]), "The unique protection or original count differs for " + thread);
        string visibleText = ArchiveCleanupText.State(row.Eligibility) + " · " + ArchiveCleanupText.Reason(reason);
        TextBlock? reasonLabel = null;
        CheckBox? checkbox = null;
        await Program.WaitUntilAsync(() =>
        {
            reasonLabel = list.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(control => control.Text == visibleText);
            checkbox = list.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault(control => control.Name == "ArchiveCleanupChoose"
                && AutomationProperties.GetName(control)?.StartsWith(ArchiveCleanupText.Identity(id) + " · ", StringComparison.Ordinal) == true);
            return reasonLabel is not null && VisibilityOf(reasonLabel, dialog).FullyVisible
                && checkbox is { IsChecked: false } && checkbox.IsEffectivelyEnabled == canOptIn
                && VisibilityOf(checkbox, dialog).FullyVisible;
        }, () => "Protection label or disabled checkbox not visible for " + thread);
        Require(!C<Button>(dialog, "InspectSelection").IsEnabled, "Protected row enabled selection inspection for " + thread);
        await CheckSelectionSummaryAsync(dialog, 0, 0);
        TextBlock displayedReason = reasonLabel ?? throw new InvalidOperationException("The protection reason disappeared.");
        CheckBox displayedChoice = checkbox ?? throw new InvalidOperationException("The protected checkbox disappeared.");
        Evidence.Add(new { stage = "protected-annotation-" + thread, identity = ArchiveCleanupText.Identity(id),
            reason = reason.ToString(), text = displayedReason.Text, originalCount = row.Media.SavedAssetCount,
            selectable = displayedChoice.IsEffectivelyEnabled, checkboxChecked = displayedChoice.IsChecked,
            reasonGeometry = VisibilityOf(displayedReason, dialog), checkboxGeometry = VisibilityOf(displayedChoice, dialog) });
        Capture(dialog, "protected-annotation-" + thread);
        if (!canOptIn) return;

        Click(dialog, "SelectShown");
        Click(dialog, "InspectSelection");
        var review = C<ListBox>(dialog, "ReviewFiles");
        await Program.WaitUntilAsync(() => review.GetVisualDescendants().OfType<CheckBox>().Any(choice =>
            choice.Name == "ArchiveCleanupChooseFile" && !choice.IsEffectivelyEnabled && choice.IsChecked == false
            && VisibilityOf(choice, dialog).FullyVisible));
        Require(!C<Button>(dialog, "Move").IsEnabled, "The review selected a protected file by default.");
        var include = C<CheckBox>(dialog, "IncludeProtected");
        include.IsChecked = true;
        await Program.WaitUntilAsync(() => C<Button>(dialog, "Move").IsEnabled);
        include.IsChecked = false;
        Require(!C<Button>(dialog, "Move").IsEnabled, "Turning off protection override retained a protected selection.");
        Click(dialog, "Back");
        Click(dialog, "ClearSelection");
    }

    private static Task Show(ArchiveCleanupDialog dialog, Window owner)
    {
        dialog.Width = Math.Max(360, Math.Min(820, owner.ClientSize.Width - 32));
        dialog.Height = Math.Max(380, Math.Min(700, owner.ClientSize.Height - 32));
        return dialog.ShowDialog(owner);
    }

    private static void RequirePreviewOnlyControls(Window dialog)
    {
        foreach (string suffix in new[] { "Review", "Confirm", "ConfirmAcknowledgement", "LossSummary" })
            Require(dialog.FindControl<Control>("ArchiveCleanup" + suffix) == null, "Preview contains a deletion control: " + suffix);
    }
    // Read-only: the stored settings file, not Config.LoadConfig (which may repair or rewrite it while the host owns the profile).
    private static bool HintSeenStored(string profile)
    {
        try
        {
            using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(profile, "settings.json")));
            return settings.RootElement.EnumerateObject().Any(property => property.NameEquals(nameof(Config.ArchiveBridgeHintSeen))
                && property.Value.ValueKind == JsonValueKind.True);
        }
        catch (Exception error) when (error is IOException or JsonException) { return false; }
    }

    private static Dictionary<string, byte[]> Durable(string profile)
    {
        var files = Directory.EnumerateFiles(profile).Where(path =>
        Path.GetFileName(path).Replace(".bak", "", StringComparison.Ordinal) is "settings.json" or "saved_urls.json" or "work-state.json" or "thread-favorites.json" or "media-favorites.json"
            or "media-ratings.json" or "reader-groups.json" or "reading-position.json" or "post-bookmarks.json" or TagQueueStore.FileName)
        .ToDictionary(path => Path.GetFileName(path), File.ReadAllBytes);
        string journalPath = Path.Combine(profile, "work-state.sqlite");
        if (File.Exists(journalPath))
        {
            using SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = journalPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            db.Open(); List<string> rows = [];
            foreach (string table in new[] { "work_resources", "work_media" })
            {
                using var command = db.CreateCommand(); command.CommandText = "SELECT payload FROM " + table + " ORDER BY payload";
                using var reader = command.ExecuteReader(); while (reader.Read()) rows.Add(table + ":" + reader.GetString(0));
            }
            files["work-state.logical"] = JsonSerializer.SerializeToUtf8Bytes(rows);
        }
        return files;
    }
    private static T C<T>(Window dialog, string suffix) where T : Control => dialog.FindControl<T>("ArchiveCleanup" + suffix)
        ?? throw new InvalidOperationException("Missing ArchiveCleanup" + suffix);
    private static ResourceId[] ListedIds(Window dialog) => C<ListBox>(dialog, "List").Items
        .Cast<ArchiveCleanupPreviewRow>().Select(row => row.Id).ToArray();
    private static async Task CheckSelectionSummaryAsync(Window dialog, int selected, int hidden)
    {
        TextBlock summary = C<TextBlock>(dialog, "SelectionSummary");
        Button inspect = C<Button>(dialog, "InspectSelection");
        string expected = Texts.T("archive.cleanup.selection.visibility", selected, hidden);
        await Program.WaitUntilAsync(() => summary.Text == expected && (selected == 0
            ? !inspect.IsEffectivelyVisible && !inspect.IsEnabled
            : VisibilityOf(summary, dialog).FullyVisible && VisibilityOf(inspect, dialog).FullyVisible),
            () => $"Selection count or action is out of view for {expected}; actual count: {summary.Text}");
    }
    private static async Task InspectSelectionAsync(Window dialog, ResourceId[] expected)
    {
        Click(dialog, "InspectSelection");
        await InspectRowsAsync(dialog, expected);
    }
    private static async Task InspectRowsAsync(Window dialog, ResourceId[] expected)
    {
        ListBox list = C<ListBox>(dialog, "List");
        await CheckFocusAsync(dialog, "Back", "selection-view");
        await Program.WaitUntilAsync(() => AutomationProperties.GetName(list) == Texts.T("archive.cleanup.selection.heading")
            && list.GetVisualDescendants().OfType<ListBoxItem>().Any(item => VisibilityOf(item, dialog).FullyVisible),
            () => $"Selection list bounds: {list.Bounds}; visible: {list.IsEffectivelyVisible}; name: {AutomationProperties.GetName(list)}");
        Require(ListedIds(dialog).SequenceEqual(expected), "Inspection showed different IDs.");
        Require(!list.GetVisualDescendants().OfType<CheckBox>().Any(), "Inspection allowed changing the selection.");
        RequirePreviewOnlyControls(dialog);
    }
    private static async Task SearchAsync(Window dialog, string text, ResourceId[] expectedIds, bool selectShownEnabled = true)
    {
        // Avalonia TextChanged is asynchronous, after rendering. Observe the actual list and action
        // rather than assuming Text assignment has already run the product's RenderRows handler.
        C<TextBox>(dialog, "Search").Text = text;
        try
        {
            await Program.WaitUntilAsync(() => ListedIds(dialog).SequenceEqual(expectedIds)
                && C<Button>(dialog, "SelectShown").IsEnabled == selectShownEnabled);
        }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException("Cleanup search did not settle for '" + text + "': expected rows "
                + string.Join(",", expectedIds.Select(id => id.Thread)) + "; actual rows "
                + string.Join(",", ListedIds(dialog).Select(id => id.Thread)) + "; SelectShown expected="
                + selectShownEnabled + ", actual=" + C<Button>(dialog, "SelectShown").IsEnabled, error);
        }
        Console.WriteLine("SMOKE cleanup search settled: text=" + text + "; visible="
            + string.Join(",", ListedIds(dialog).Select(id => id.Thread)) + "; SelectShown=" + selectShownEnabled);
    }
    private static void Click(Window dialog, string suffix) => Click(C<Button>(dialog, suffix));
    private static void Click(Button button)
    { Require(button.IsEnabled, "Cannot click disabled " + button.Name); button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
    private static Task Ready(Window dialog) => Program.WaitUntilAsync(() => dialog.IsVisible && C<Button>(dialog, "Refresh").IsEnabled);
    private static Task CheckFocusAsync(Window dialog, string suffix, string stage) => CheckFocusAsync(dialog, C<Control>(dialog, suffix), stage);
    private static async Task CheckFocusAsync(Window dialog, Control expected, string stage)
    {
        // Observe the product's focus/reveal after layout. The harness must not scroll or focus for it.
        try
        {
            await Program.WaitUntilAsync(() => ReferenceEquals(dialog.FocusManager?.GetFocusedElement(), expected)
                && VisibilityOf(expected, dialog).FullyVisible);
        }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException(stage + " focus target is not visibly focused: expected=" + expected.Name
                + "; actual=" + (dialog.FocusManager?.GetFocusedElement() as Control)?.Name
                + "; geometry=" + JsonSerializer.Serialize(VisibilityOf(expected, dialog)), error);
        }
        string? actual = (dialog.FocusManager?.GetFocusedElement() as Control)?.Name;
        VisibilityEvidence geometry = VisibilityOf(expected, dialog);
        Evidence.Add(new { stage, expectedFocus = expected.Name, actualFocus = actual, scale = dialog.RenderScaling, geometry });
        Console.WriteLine("SMOKE cleanup focus: " + stage + "; expected=" + expected.Name + "; actual=" + actual
            + "; geometry=" + JsonSerializer.Serialize(geometry));
        Require(ReferenceEquals(dialog.FocusManager?.GetFocusedElement(), expected) && geometry.FullyVisible,
            stage + " focus expected visible " + expected.Name + ", got " + actual);
    }
    private static async Task CheckOutcomeVisibleAsync(Window dialog, string stage)
    {
        TextBlock status = C<TextBlock>(dialog, "Status");
        TextBlock errorText = C<TextBlock>(dialog, "Error");
        Button refresh = C<Button>(dialog, "Refresh");
        Control[] required = [errorText, refresh];
        // No test-side scrolling: result/error text and the focused next action must be visible together.
        try
        {
            await Program.WaitUntilAsync(() => !string.IsNullOrWhiteSpace(errorText.Text)
                && ReferenceEquals(dialog.FocusManager?.GetFocusedElement(), refresh) && refresh.IsEnabled
                && required.All(control => VisibilityOf(control, dialog).FullyVisible));
        }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException(stage + " outcome text and next action are not visible together: "
                + JsonSerializer.Serialize(required.Select(control => new { control.Name, geometry = VisibilityOf(control, dialog) })), error);
        }
        var observed = new { stage = "visible-outcome-" + stage, status = status.Text, error = errorText.Text,
            controls = required.Select(control => new { control.Name, geometry = VisibilityOf(control, dialog) }).ToArray() };
        Evidence.Add(observed);
        Console.WriteLine("SMOKE cleanup visible outcome: " + JsonSerializer.Serialize(observed));
    }
    private sealed record VisibilityEvidence(bool FullyVisible, string Bounds, string ClippedBounds, string[] ClipParents);
    private static VisibilityEvidence VisibilityOf(Control control, Window dialog)
    {
        Point? origin = control.TranslatePoint(default, dialog);
        if (!control.IsEffectivelyVisible || origin == null || control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
            return new(false, control.Bounds.ToString(), "not visible or detached", []);
        Rect target = new(origin.Value, control.Bounds.Size);
        Rect clipped = target.Intersect(new Rect(dialog.ClientSize));
        List<string> parents = ["Window:" + new Rect(dialog.ClientSize)];
        foreach (var parent in control.GetVisualAncestors().Where(parent => parent.ClipToBounds || parent is ScrollViewer))
        {
            Point? position = parent.TranslatePoint(default, dialog);
            if (position == null) return new(false, target.ToString(), "detached ancestor", parents.ToArray());
            Rect viewport = new(position.Value, parent.Bounds.Size);
            clipped = clipped.Intersect(viewport);
            parents.Add(parent.GetType().Name + ":" + viewport);
        }
        bool fullyVisible = clipped.Width > 0 && clipped.Height > 0
            && Math.Abs(clipped.Left - target.Left) <= 0.5 && Math.Abs(clipped.Top - target.Top) <= 0.5
            && Math.Abs(clipped.Right - target.Right) <= 0.5 && Math.Abs(clipped.Bottom - target.Bottom) <= 0.5;
        return new(fullyVisible, target.ToString(), clipped.ToString(), parents.ToArray());
    }
    private static void Capture(Window dialog, string stage)
    {
        string name = "smoke-archive-cleanup-" + stage + ".png"; Program.CaptureWindow(dialog, name);
        Evidence.Add(new { stage, image = name, focus = (dialog.FocusManager?.GetFocusedElement() as Control)?.Name,
            width = dialog.Bounds.Width, height = dialog.Bounds.Height, scale = dialog.RenderScaling, language = Texts.Language,
            status = C<TextBlock>(dialog, "Status").Text, error = C<TextBlock>(dialog, "Error").Text,
            selection = C<TextBlock>(dialog, "SelectionSummary").Text });
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
