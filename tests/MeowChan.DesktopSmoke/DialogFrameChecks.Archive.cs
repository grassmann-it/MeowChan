using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Interfaces;
using MeowChan.Storage;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

// Archive group: cleanup, HTML export overlay, URL text export, favorites overview, original
// export and read-only metadata. Private fixtures only; no profile data is changed or deleted.
internal static partial class DialogFrameChecks
{
    private static partial async Task RunArchiveAsync(MainWindow owner)
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-dialog-frame-archive-");
        try
        {
            await CleanupFrameAsync(owner);
            await UrlTextFrameAsync(owner, root);
            ArchivePage page = new(_ => Task.FromException<ArchiveReader>(new IOException("fixture archive reader failure")),
                (_, _) => Task.CompletedTask, _ => { }) { IsAvailable = true, LastExportDirectoryPreference = root };
            Window host = new() { Title = "Archive dialog frame fixture", Width = 1000, Height = 750, Content = page };
            try
            {
                host.Show(owner);
                await Program.WaitUntilAsync(() => host.IsVisible && page.Bounds.Height > 0);
                await ExportOverlayFrameAsync(owner, host, page);
                await MetadataFrameAsync(host, page);
                await FavoritesFrameAsync(host, page, root);
                await OriginalExportFrameAsync(host, page, root);
            }
            finally { host.Close(); }
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    private static async Task CleanupFrameAsync(MainWindow owner)
    {
        const string rawFailure = "fixture cleanup inventory failure";
        int previews = 0;
        ArchiveCleanupDialog dialog = new((ids, token) => ++previews == 1
                ? Task.FromException<ArchiveCleanupPreview>(new IOException(rawFailure))
                : owner.SessionHost.PrepareArchiveCleanupAsync(ids, token),
            (_, _, _) => Task.FromException<ArchiveCleanupExecutionPlan>(new InvalidOperationException("No cleanup plan in frame smoke.")),
            (_, _) => Task.FromException<ArchiveCleanupExecutionResult>(new InvalidOperationException("No cleanup execution in frame smoke.")),
            () => []);
        Button refresh = dialog.FindControl<Button>("ArchiveCleanupRefresh")!;
        Task closed = dialog.ShowDialog(owner);
        await Program.WaitUntilAsync(() => dialog.IsVisible && previews == 1 && refresh.IsEnabled);
        string expected = Texts.T("archive.cleanup.error.inventory") + "\n" + Texts.T("error.detail", Texts.T("error.cause.io"));
        await VerifyErrorStripAsync(dialog, "archive cleanup inventory failure", expected);
        TextBlock summary = dialog.FindControl<TextBlock>("ArchiveCleanupError")!;
        TextBlock reason = dialog.FindControl<TextBlock>("ArchiveCleanupErrorReason")!;
        Require(summary.Text == Texts.T("archive.cleanup.error.inventory") && reason.IsEffectivelyVisible
            && reason.Text == Texts.T("error.detail", Texts.T("error.cause.io"))
            && AutomationProperties.GetHelpText(summary) == reason.Text
            && BoundsIn(summary, dialog).Bottom < BoundsIn(reason, dialog).Top,
            "Cleanup did not show the short failure above the separate reason.");
        Require(summary.Text?.Contains(rawFailure, StringComparison.Ordinal) == false
            && reason.Text?.Contains(rawFailure, StringComparison.Ordinal) == false,
            "Cleanup displayed the raw inventory error.");
        VerifyCleanupSelectShownLayout(dialog);
        Capture(dialog, "archive-cleanup-error");
        Click(refresh);
        await Program.WaitUntilAsync(() => previews == 2 && refresh.IsEnabled);
        Require(string.IsNullOrEmpty(summary.Text) && string.IsNullOrEmpty(reason.Text) && !reason.IsEffectivelyVisible,
            "Cleanup kept a stale inventory error after a clean check.");
        await VerifyFrameAsync(dialog, "archive cleanup", "archive-cleanup");
        await ResizeAsync(dialog, dialog.MinWidth, dialog.MinHeight);
        await VerifyFrameAsync(dialog, "archive cleanup minimum", "archive-cleanup-min");
        VerifyCleanupSelectShownLayout(dialog);
        Escape(dialog);
        await closed;
    }

    private static void VerifyCleanupSelectShownLayout(ArchiveCleanupDialog dialog)
    {
        Button select = dialog.FindControl<Button>("ArchiveCleanupSelectShown")!;
        ComboBox filter = dialog.FindControl<ComboBox>("ArchiveCleanupFilter")!;
        Rect button = BoundsIn(select, dialog), field = BoundsIn(filter, dialog);
        Require(button.Width > 0 && Math.Abs(button.Left - field.Left) <= 1 && Math.Abs(button.Right - field.Right) <= 1,
            "Cleanup selection must fill the same width as the filter.");
        IconLabel content = select.GetVisualDescendants().OfType<IconLabel>().Single();
        Rect mark = BoundsIn(content.IconSlot, dialog), label = BoundsIn(content.Label, dialog);
        Require(mark.Width > 0 && label.Width > 0 && mark.Right < label.Left
            && Math.Abs((mark.Left + label.Right) / 2 - button.Center.X) <= 1,
            "Cleanup selection must center the icon and label together.");
        Require(AutomationProperties.GetName(select) == Texts.T("archive.cleanup.selectShown"),
            "Cleanup selection needs its full accessible name.");
    }

    private static async Task UrlTextFrameAsync(MainWindow owner, string root)
    {
        ResourceId id = new("4chan", "g", "123");
        ArchiveThreadSummary summary = new(id, "https://boards.4chan.org/g/thread/123", "Dialog frame fixture",
            "", ThreadSourceState.Archived, false, DateTimeOffset.UnixEpoch, null, 1, 1);
        ArchiveUrlTextExportPlan plan = ArchiveUrlTextExportPlan.TryCreate(id, summary, out _)
            ?? throw new InvalidOperationException("URL text fixture plan was rejected.");
        string target = Path.Combine(root, "urltext-target.txt");
        int writes = 0;
        await using UrlTextExportDialog dialog = new(plan, () => Task.FromResult<string?>(target), (_, _, _) =>
        {
            writes++;
            return Task.FromResult(new UrlTextExportFileWriteResult(UrlTextExportFileWriteStatus.Failed, UrlTextExportFileWriteError.DestinationExists));
        }, CancellationToken.None);
        Task closed = dialog.ShowDialog(owner);
        await Program.WaitUntilAsync(() => dialog.IsVisible);
        await VerifyFrameAsync(dialog, "url text export", "urltext-export");
        await ResizeAsync(dialog, dialog.MinWidth, dialog.MinHeight);
        await VerifyFrameAsync(dialog, "url text export minimum", "urltext-export-min");
        Click(Find<Button>(dialog, "UrlTextExportSave")!);
        await Program.WaitUntilAsync(() => writes == 1 && dialog.Operation.StatusKey == "urltext.export.error.exists");
        await VerifyErrorStripAsync(dialog, "url text export failure", Texts.T("urltext.export.error.exists"));
        Require(string.IsNullOrEmpty(Find<TextBlock>(dialog, "UrlTextExportStatus")!.Text), "URL text failure was repeated in the footer status.");
        Capture(dialog, "urltext-export-error");
        Require(!File.Exists(target), "URL text frame fixture wrote a file.");
        Escape(dialog);
        await closed;
    }

    private static async Task ExportOverlayFrameAsync(MainWindow owner, Window host, ArchivePage page)
    {
        await page.OpenExportForThreadAsync(new ResourceId("4chan", "g", "123"), null);
        Border overlay = page.FindControl<Border>("ArchiveExportDialog")!;
        Button start = page.FindControl<Button>("ArchiveExportStart")!;
        await Program.WaitUntilAsync(() => overlay.IsEffectivelyVisible && overlay.Child is Border && start.IsEnabled);
        Border card = (Border)overlay.Child!;
        await VerifyFrameAsync(card, "archive html export", "archive-export");
        Click(start);
        await Program.WaitUntilAsync(() => !page.IsExportRunning
            && page.FindControl<TextBlock>("ArchiveExportError")!.Text?.Contains("fixture archive reader failure") == true);
        MeowChan.Desktop.Controls.WorkspaceBanner banner = page.FindControl<MeowChan.Desktop.Controls.WorkspaceBanner>("ArchiveExportErrorBanner")!;
        Require(banner.IsEffectivelyVisible && card.GetVisualDescendants().Contains(banner), "Export failure banner is not shown in the card.");
        await VerifyErrorStripAsync(card, "archive html export failure", "fixture archive reader failure");
        Capture(card, "archive-export-error");
        await ResizeAsync(host, owner.MinWidth, owner.MinHeight);
        await VerifyErrorStripAsync(card, "archive html export minimum", "fixture archive reader failure");
        Capture(card, "archive-export-min");
        Escape(page.FindControl<TextBox>("ArchiveExportDestination")!);
        await Program.WaitUntilAsync(() => !overlay.IsVisible);
        await ResizeAsync(host, 1000, 750);
    }

    private static async Task FavoritesFrameAsync(Window host, ArchivePage page, string root)
    {
        List<MediaAssetReference> assets = new();
        for (int index = 0; index < 40; index++)
        {
            string name = $"dialog-frame-{index}.png";
            string path = Path.Combine(root, name);
            byte[] png = ReviewFixtureData.Image(index, 3);
            await File.WriteAllBytesAsync(path, png);
            string id = "asset" + index;
            assets.Add(new(id, id, "original", name, path, png.Length, ReviewFixtureData.Hex(png), "", name, true));
        }
        ResourceId thread = new("4chan", "g", "123");
        MediaAssetSnapshot manifest = new(root, MediaManifestStatus.Available, null, null, assets);
        FavoriteExportAsset[] available = assets.Select(asset => FavoriteExportAsset.From(thread, manifest, asset)).ToArray();
        FavoriteEntry[] entries = available.Select(asset => new FavoriteEntry(asset.Key, asset.Length, asset.OriginalFileName)).ToArray();
        bool fail = true;
        page.GetFavorites = () => entries;
        page.ResolveFavoriteAssets = (requested, _) => fail
            ? Task.FromException<FavoriteResolutionSnapshot>(new IOException("fixture favorite resolution failure"))
            : Task.FromResult(new FavoriteResolutionSnapshot(available, Array.Empty<FavoriteEntry>()));
        Task shown = page.OpenFavoritesOverviewAsync();
        await Program.WaitUntilAsync(() => host.OwnedWindows.Any(window => window.Name == "FavoritesOverviewDialog"));
        Window dialog = host.OwnedWindows.Single(window => window.Name == "FavoritesOverviewDialog");
        string summary = Texts.T("viewer.favorites.loadFailed") + " " + Texts.T("dialog.error.fileAccess");
        await Program.WaitUntilAsync(() => Find<TextBlock>(dialog, "FavoritesError")?.Text == summary);
        await VerifyErrorStripAsync(dialog, "favorites overview failure", summary);
        Capture(dialog, "favorites-overview-error");
        await VerifyErrorDetailsAsync(dialog, "favorites overview failure", "IOException: fixture favorite resolution failure");
        fail = false;
        SmokeActionClick.Execute(Part<Button>(dialog, "FavoritesReload", "favorites overview failure"));
        ListBox list = Find<ListBox>(dialog, "FavoritesList")!;
        await Program.WaitUntilAsync(() => list.ItemCount == entries.Length && string.IsNullOrEmpty(Find<TextBlock>(dialog, "FavoritesError")!.Text));
        await VerifyFrameAsync(dialog, "favorites overview", "favorites-overview");
        var tile = (Control)list.ContainerFromIndex(0)!;
        Require(Equals(ToolTip.GetTip(tile), "dialog-frame-0.png")
            && AutomationProperties.GetName(tile) == "dialog-frame-0.png",
            "favorites overview: tile did not expose only the filename in its tooltip and accessible name.");
        list.SelectedIndex = 0;
        var stage = Part<DialogMediaStage>(dialog, "FavoritesStage", "favorites overview");
        var stagePicture = Part<ReaderMediaSidebar>(stage, "FavoritesStagePicture", "favorites overview");
        await Program.WaitUntilAsync(() => stagePicture.Picture is { IsEffectivelyVisible: true, Source: not null });
        await Settle();
        if (DialogGallery.Active)
            DialogGallery.Record(dialog, "favorites-overview-stage", "default size", "Selected local favorite above the preview grid");
        stage.Dismiss();
        await Settle();
        var firstDetails = Part<SelectableTextBlock>(dialog, "FavoriteRowDetails", "favorites overview");
        var firstToggle = Part<Expander>(dialog, "FavoriteRowDetailsToggle", "favorites overview");
        bool DetailsVisible() => TopLevel.GetTopLevel(firstDetails) == dialog && firstDetails.IsEffectivelyVisible;
        Require(!firstToggle.IsExpanded && !DetailsVisible(), "favorites overview: Details was initially open.");
        firstToggle.IsExpanded = true;
        await Settle();
        Require(DetailsVisible()
            && (firstDetails.Text ?? string.Empty).Contains("asset0", StringComparison.Ordinal)
            && (firstDetails.Text ?? string.Empty).Contains(entries[0].Key.Sha256, StringComparison.Ordinal),
            "favorites overview: Details did not reveal the asset ID and SHA-256 checksum.");
        firstToggle.IsExpanded = false;
        await Settle();
        Require(!DetailsVisible(), "favorites overview: closing Details did not hide the checksum.");
        await ResizeAsync(dialog, dialog.MinWidth, dialog.MinHeight);
        await VerifyFrameAsync(dialog, "favorites overview minimum", "favorites-overview-min");
        Escape(dialog);
        await shown;
        page.GetFavorites = null; page.ResolveFavoriteAssets = null;
    }

    private static async Task OriginalExportFrameAsync(Window host, ArchivePage page, string root)
    {
        int launches = 0;
        page.OpenExportFolder = _ => { launches++; return Task.FromException(new IOException("fixture folder launch failure")); };
        Task shown = page.OpenOriginalExportAsync(Array.Empty<FavoriteExportAsset>(), null, missingCount: 2, scopeLabel: "Dialog frame fixture");
        await Program.WaitUntilAsync(() => host.OwnedWindows.Any(window => Find<Button>(window, "OriginalExportClose") != null));
        Window dialog = host.OwnedWindows.Single(window => Find<Button>(window, "OriginalExportClose") != null);
        await VerifyFrameAsync(dialog, "original export", "original-export");
        string openLabel = CommandCatalog.Label("location.open-folder");
        Button open = dialog.GetVisualDescendants().OfType<Button>().First(button =>
            AutomationProperties.GetName(button) == openLabel || Equals(button.Content, openLabel));
        Require(open.IsEnabled, "Original export folder action is unavailable for an existing destination " + root);
        Click(open);
        await Program.WaitUntilAsync(() => launches == 1
            && Find<TextBlock>(dialog, "OriginalExportError")?.Text == Texts.T("export.openFailed", "fixture folder launch failure"));
        await VerifyErrorStripAsync(dialog, "original export failure", "fixture folder launch failure");
        Capture(dialog, "original-export-error");
        await ResizeAsync(dialog, dialog.MinWidth, dialog.MinHeight);
        await VerifyFrameAsync(dialog, "original export minimum", "original-export-min");
        Escape(dialog);
        await shown;
        page.OpenExportFolder = null;
    }

    private static async Task MetadataFrameAsync(Window host, ArchivePage page)
    {
        const string title = "Dialog frame metadata fixture";
        IReadOnlyList<DialogSections.FactGroup> groups =
        [
            new(Texts.T("gallery.thread"),
            [
                (Texts.T("archive.textScope.title"), "Hardware thread"),
                (Texts.T("gallery.thread"), "4chan /g/ 123456")
            ]),
            new(Texts.T("detail.status"),
            [
                (Texts.T("detail.status"), "Archived · 42 posts"),
                (Texts.T("archive.filter.state"), "Active"),
                (Texts.T("archive.columns.lastCapture"), "2026-12-10 21:30")
            ]),
            new(Texts.T("archive.details.group.storage"),
            [
                (Texts.T("detail.url"), "https://boards.4chan.org/g/thread/123456"),
                (Texts.T("detail.folder"), "/srv/archive/4chan/g/123456"),
                (Texts.T("media.fact.sha256"), "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF"),
                (Texts.T("archive.details.path"), "/srv/archive/4chan/g/123456/diagram-overview-final.png")
            ])
        ];
        MethodInfo show = typeof(ArchivePage).GetMethod("ShowArchiveMetadataAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Archive metadata dialog entry is missing.");
        Task shown = (Task)show.Invoke(page, [title, groups])!;
        await Program.WaitUntilAsync(() => host.OwnedWindows.Any(window => window.Title == title));
        Window dialog = host.OwnedWindows.Single(window => window.Title == title);
        List<Grid> lists = dialog.GetVisualDescendants().OfType<Grid>().Where(grid => grid.Name == DialogSections.FactListName).ToList();
        Require(lists.Count == 3, $"Archive metadata did not render three grouped fact tables (found {lists.Count}).");
        Require(lists.SelectMany(list => list.Children.OfType<SelectableTextBlock>()).All(value => value.Focusable),
            "Archive metadata values must stay focusable and selectable.");
        await VerifyFrameAsync(dialog, "archive metadata", "archive-metadata");
        await ResizeAsync(dialog, dialog.MinWidth, dialog.MinHeight);
        await VerifyFrameAsync(dialog, "archive metadata minimum", "archive-metadata-min");
        Escape(dialog);
        await shown;
    }

    private static async Task ResizeAsync(Window window, double width, double height)
    {
        window.Width = width; window.Height = height;
        DateTime deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && (Math.Abs(window.ClientSize.Width - width) > 1 || Math.Abs(window.ClientSize.Height - height) > 1))
            await Settle();
        await Settle();
        Console.WriteLine("SMOKE dialog frame resize: requested=" + width + "x" + height + "; client=" + window.ClientSize);
    }

    private static void Click(Button button)
    {
        Require(button.IsEffectivelyEnabled, "Cannot click disabled " + button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Escape(Control target) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = target });
}
