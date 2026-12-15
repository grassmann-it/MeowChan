using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

/// <summary>r271: the Downloads media stage autoplays once its lazy slot is ready, and the ⋯ menu survives a grid refresh that keeps its entry.</summary>
[Collection("Localization")]
public sealed class InspectorAutoplayMenuRegressionTests
{
    // ---- Bug 1: autoplay once the slot is ready ----

    [Fact]
    public void StagePictureLoadRetriesAutoplayOnceThePictureIsReady()
    {
        string source = File.ReadAllText(Path.Combine(Root(), "Desktop/Shell/MainWindow.InspectorMediaStage.cs"));
        string method = source[source.IndexOf("private void LoadInspectorStagePicture()", StringComparison.Ordinal)..];
        method = method[..method.IndexOf("private void OnInspectorStageMotionChanged", StringComparison.Ordinal)];
        int present = method.IndexOf("PresentInspectorStageBar();", StringComparison.Ordinal);
        int retry = method.IndexOf("PlayInspectorStageVideo();", StringComparison.Ordinal);
        Assert.True(present >= 0 && retry > present,
            "the stage picture load must retry autoplay after presenting the bar, once the lazy slot is arranged");
    }

    // ---- Bug 2: the ⋯ menu survives a refresh of its entry ----

    [Fact]
    public async Task SameInspectorEntryComparesByEntryKeyAndFileInsteadOfReference()
    {
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        GalleryEntry entry = EntryFor(fixture.Snapshot, fixture.Attachment, "1");
        GalleryEntry refreshed = entry with { SourceTitle = "updated title" };
        GalleryEntry other = entry with { Key = new(entry.Key.Thread, entry.Key.Directory, "other-asset") };

        Assert.NotSame(entry, refreshed);
        Assert.True(MainWindow.SameInspectorEntry(entry, refreshed));
        Assert.True(MainWindow.SameInspectorEntry(null, null));
        Assert.False(MainWindow.SameInspectorEntry(entry, null));
        Assert.False(MainWindow.SameInspectorEntry(entry, other));
    }

    [Fact]
    public void TileMenuStaysOpenWhileItsEntrySurvivesAnItemsSourceRefresh() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        GalleryEntry entry = EntryFor(fixture.Snapshot, fixture.Attachment, "1");
        GalleryEntry refreshed = entry with { SourceTitle = "updated title" };

        InspectorMediaGrid grid = new() { Classes = { "inspector-media-grid" } };
        grid.FitCellsToViewport();
        grid.MediaMenuFactory = (_, _, _, _, _) => new ContextMenu { Items = { new MenuItem { Header = "action" } } };
        grid.SetEntries([entry], 1);
        grid.SetDecodePaused(false);

        Window window = new() { Width = 480, Height = 360, Content = grid };
        try
        {
            window.Show();
            Layout(window);
            Button more = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "InspectorMediaTileMore");
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout(window);
            Assert.True(OpenMenu(window) is { IsOpen: true });

            grid.SetEntries([refreshed], 1);
            Layout(window);
            Assert.True(OpenMenu(window) is { IsOpen: true },
                "the open tile menu stays open while its target entry still exists");
        }
        finally { window.Close(); }

        static ContextMenu? OpenMenu(Window window) =>
            window.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault()?.ContextMenu;
    });

    private static GalleryEntry EntryFor(MediaAssetSnapshot manifest, CapturedAttachment attachment, string id)
    {
        ResourceId thread = new("fixture", "g", "1");
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        return new(new(thread, manifest.Directory, asset.AssetId), manifest, asset,
            new CapturedPost(id, 1, PostFieldPresence.All), attachment, false, false)
        {
            SourceTitle = "fixture", ThreadUrl = "https://fixture.invalid/thread/1"
        };
    }

    private static void Layout(Window window)
    {
        BooruComponentDispatcher.DrainJobs();
        window.UpdateLayout();
        BooruComponentDispatcher.DrainJobs();
    }

    private static string Root([CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../.."));
}
