using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;
using SkiaSharp;
using static MeowChan.DesktopTests.GalleryLocalPreviewPrivacyTests;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaTaggingLocalPreviewPrivacyTests
{
    [Fact]
    public void TheMediaTileAndPanelShareOnlyTheKnownOccurrence() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        TagQueueItem[] items = await CreateQueueItems(fixture.Path);
        using LocalPreviewScope scope = new();
        MediaPage page = new(_ => throw new InvalidOperationException("The fixture uses manifest-backed rows."))
        {
            IsAvailable = true,
            TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(Thumbnail())
        };
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
        MediaLibraryEntry[] entries = items.Select(item => item.ToLibraryEntry()).ToArray();
        page.ShowSnapshotForTests(new MediaLibrarySnapshot(entries, [], [], complete: true));
        await page.PresentTask;
        Window window = new() { Content = page, Width = 1800, Height = 920 };
        page.AttachLocalPreviewPrivacy(scope);
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            page.Grid.SelectedIndex = 0;
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.Settle(window);
                return page.Panel?.Shown != null
                    && FindTile(0)?.HasThumbnail == true && FindTile(1)?.HasThumbnail == true;
            }, "media grid and detail previews");
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            MediaLibraryTileView first = Assert.IsType<MediaLibraryTileView>(FindTile(0));
            MediaLibraryTileView second = Assert.IsType<MediaLibraryTileView>(FindTile(1));
            MediaLibraryEntry secondEntry = Assert.IsType<MediaLibraryTileRow>(second.DataContext).Entry;
            Assert.False(IsMasked(first));
            Assert.False(IsMasked(panel));

            scope.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
            Assert.True(IsMasked(first));
            Assert.True(IsMasked(second));
            Assert.True(IsMasked(panel));
            Assert.DoesNotContain(entries[0].Name!, AutomationProperties.GetName(first)!);
            Assert.Null(AutomationProperties.GetHelpText(first));
            Assert.True(Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(0)).Focus(NavigationMethod.Tab));
            window.KeyPress(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            Assert.False(IsMasked(first));
            Assert.False(IsMasked(panel));
            Assert.Contains(entries[0].Name!, AutomationProperties.GetName(first)!);
            Assert.True(IsMasked(second));
            window.KeyRelease(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            Assert.True(IsMasked(first));
            Assert.True(IsMasked(panel));

            // Recycling the focused tile onto another occurrence revokes the held reveal in both grid and panel.
            Assert.True(Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(0)).Focus(NavigationMethod.Tab));
            window.KeyPress(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            Assert.False(IsMasked(first));
            Assert.False(IsMasked(panel));
            page.ShowSnapshotForTests(new MediaLibrarySnapshot([secondEntry], [], [], complete: true));
            await page.PresentTask;
            page.Grid.SelectedIndex = 0;
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.Settle(window);
                return page.PanelRow?.Entry == secondEntry && page.Panel?.Shown != null
                    && FindTile(0) is { HasThumbnail: true, DataContext: MediaLibraryTileRow row } && row.Entry == secondEntry;
            }, "the recycled media tile and panel previews");
            MediaLibraryTileView recycled = Assert.IsType<MediaLibraryTileView>(FindTile(0));
            Assert.True(IsMasked(recycled));
            Assert.True(IsMasked(panel));
            window.KeyRelease(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            Assert.True(IsMasked(recycled));
            Assert.True(IsMasked(panel));
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }

        MediaLibraryTileView? FindTile(int index) =>
            (page.Grid.ContainerFromIndex(index) as ListBoxItem)?.Presenter?.Child as MediaLibraryTileView;
    });

    [Fact]
    public void TaggingQueueAndDetailRespectTheSharedSessionPause() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        new Config
        {
            FirstRunSetupVersion = 1, DownloadsPaused = true, DownloadPath = Path.Combine(fixture.Path, "downloads"),
            Language = "en", SaveUrlsOnExit = false, Animations = "Off", TaggingPagePanel = true,
            LocalMediaPreviewPrivacyEnabled = true
        }.SaveConfig(fixture.Path);
        TagQueueItem[] items = await CreateQueueItems(fixture.Path);
        await using DesktopSessionHost session = new(fixture.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session) { Width = 1600, Height = 920 };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        await session.EnqueueTagQueueAsync(items);
        Assert.True(window.ShowTaggingPage());
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        await BooruTestSupport.WaitAsync(() =>
        {
            ContextGestures.Settle(window);
            return page.Rows.Count == 2;
        }, "the populated local tag queue");
        Assert.True(page.SelectKey(items[0].Key));
        await BooruTestSupport.WaitAsync(() =>
        {
            ContextGestures.Settle(window);
            return page.PanelForTests?.Shown != null
                && page.GetVisualDescendants().OfType<TaggingThumbnail>().Count(tile => tile.HasPicture) == 2;
        }, "queue and detail previews");
        ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.PanelForTests);
        Assert.True(IsMasked(panel));
        Assert.All(page.GetVisualDescendants().OfType<TaggingThumbnail>().Where(tile => tile.HasPicture),
            tile => Assert.True(IsMasked(tile)));

        var item = Assert.Single(page.HeaderMenuModel()!.Sections.SelectMany(section => section),
            entry => entry.Id == "mediaPrivacy.session");
        Assert.True(item.Checked);
        item.Invoke!();
        Assert.False(IsMasked(panel));
        Assert.False(Assert.Single(page.HeaderMenuModel()!.Sections.SelectMany(section => section),
            entry => entry.Id == "mediaPrivacy.session").Checked);
        Assert.All(page.GetVisualDescendants().OfType<TaggingThumbnail>().Where(tile => tile.HasPicture),
            tile => Assert.False(IsMasked(tile)));
    });

    [Fact]
    public void PrivacyWithdrawsAnInlineTagLoadBeforeItCanPublish() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        TagQueueItem item = (await CreateQueueItems(fixture.Path))[0];
        var entry = item.ToLibraryEntry() with { LocalSlot = item.Name };
        var subject = Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(entry));
        LocalMediaOccurrenceId occurrence = new(Guid.NewGuid());
        LocalMediaRevision revision = new(new LocalMediaRevisionId(Guid.NewGuid()), item.AssetId, item.Length, item.Sha256);
        LocalMediaTagTarget assignedTo = new(occurrence, revision.Id);
        LocalMediaRegistry registry = new([new LocalMediaOccurrence(occurrence, subject.Observation.Locator, [revision])]);
        PrivateTagDefinition[] tags = Enumerable.Range(1, 72).Select(index =>
        {
            Assert.True(PrivateTagName.TryCreate($"private fixture {index:D2}", out var name, out _));
            return new PrivateTagDefinition(new TagId(Guid.NewGuid()), name!);
        }).ToArray();
        PrivateTagStoreSnapshot snapshot = new(1, string.Empty, tags, [], [], registry,
            tags.Select(tag => new PrivateLocalMediaTagAssignment(tag.Id, assignedTo)));
        var loaded = new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, snapshot, null);

        using LocalPreviewScope scope = new();
        ReaderMediaSidebar sidebar = new(keepInlineEditor: true);
        MediaStageBar bar = sidebar.AttachStageBar("TaggingStage", rate: false, favorite: false, fileOnly: true);
        sidebar.SetDockPlacement(true, 1356);
        using IDisposable attachment = scope.For(LocalPreviewArea.Tagging).AttachTo(sidebar);
        using Bitmap picture = Thumbnail();
        Window window = new() { Content = sidebar, Width = 1356, Height = 328 };
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        var services = new MediaSelectionTagServices(() =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                started.TrySetResult();
                release.Task.GetAwaiter().GetResult();
                returned.TrySetResult();
            }
            return loaded;
        }, (_, _, _, _) => throw new InvalidOperationException(), (_, _, _, _, _) => throw new InvalidOperationException());
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            sidebar.Describe("1", item.Name, string.Empty, true, mediumKey: "tag-privacy");
            sidebar.SetImageVerification(true);
            LocalPreviewIdentity identity = new(new GalleryAssetKey(item.Thread, item.Directory, item.AssetId),
                new LocalPreviewVersion(item.Sha256, item.Length));
            sidebar.BindLocalPicture(new(identity, BooruPreviewTreatment.Show, () => true));
            sidebar.SetTags(tags.Select(tag => tag.Name.Display).ToArray(), null);
            sidebar.ShowPicture(picture, _ => { }, false, 1356, 328, "tag-privacy", picture.PixelSize);
            sidebar.SetBottomTagTarget(subject, services);
            await started.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            ContextGestures.Settle(window);
            Rect before = bar.Bounds;

            scope.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
            release.TrySetResult();
            await returned.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            ContextGestures.Settle(window);
            // The protected placeholder uses the centered compact bar without an info column.
            MediaStageLayout stage = Assert.IsType<MediaStageLayout>(bar.GetVisualParent());
            Assert.Equal(new Rect((stage.Bounds.Width - 640) / 2, before.Y, 640, before.Height), bar.Bounds);
            Assert.Empty(sidebar.GetVisualDescendants().OfType<QuickTagSurface>());
            AssertNoPrivateTags();

            scope.Apply(new Config());
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.Settle(window);
                return sidebar.GetVisualDescendants().OfType<QuickTagSurface>().Any(editor => editor.AssignedButtons.Count == tags.Length);
            }, "the current Tagging editor after exposing the preview");
            scope.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
            ContextGestures.Settle(window);
            Assert.Empty(sidebar.GetVisualDescendants().OfType<QuickTagSurface>());
            AssertNoPrivateTags();
        }
        finally
        {
            release.TrySetResult();
            window.Close();
        }

        void AssertNoPrivateTags()
        {
            foreach (Control control in sidebar.GetVisualDescendants().OfType<Control>())
            {
                string metadata = string.Join(" ", AutomationProperties.GetName(control),
                    AutomationProperties.GetHelpText(control), ToolTip.GetTip(control) as string, (control as TextBlock)?.Text);
                Assert.DoesNotContain("private fixture", metadata);
            }
        }
    });

    [Theory]
    [InlineData(203, 0)]
    [InlineData(204, 0)]
    [InlineData(239, 0)]
    [InlineData(240, 1)]
    [InlineData(275, 1)]
    [InlineData(276, 2)]
    public void TheHorizontalEditorReservesOnlyWholeSuggestionRows(double height, int rows) =>
        Assert.Equal(rows, ReaderMediaSidebar.BottomTagSuggestionRows(height));

    [Fact]
    public void GroupedOccurrencesDoNotUseTheRepresentativeAsARevealIdentity()
    {
        MediaLibraryEntry entry = new(new ResourceId("offline", "media", "100"), "Fixture", 1,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null, null, null,
            "fixture", "first", new string('a', 64), 100, "medium", "original", "image.png", SavedMediaKind.Image,
            MediaLibraryPresence.Present, true, false);
        Assert.Equal(new GalleryAssetKey(entry.Thread, "fixture", "first"),
            MediaLibraryTileView.LocalPreviewAsset(new MediaLibraryTile(entry, [entry])));
        MediaLibraryEntry second = entry with { Directory = "copy", AssetId = "second" };
        Assert.Null(MediaLibraryTileView.LocalPreviewAsset(new MediaLibraryTile(entry, [entry, second])));
    }

    private static async Task<TagQueueItem[]> CreateQueueItems(string directory)
    {
        ResourceId thread = new("4chan", "g", "8200");
        Dictionary<string, object> entries = new();
        foreach ((string name, SKColor color) in new[] { ("first.png", SKColors.Red), ("second.png", SKColors.Blue) })
        {
            using SKBitmap image = new(96, 64);
            image.Erase(color);
            using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            byte[] bytes = encoded.ToArray();
            await File.WriteAllBytesAsync(Path.Combine(directory, name), bytes);
            entries.Add(name, new
            {
                MediaIdentifier = name, Variant = "original", SourceUrl = "https://offline.invalid/" + name,
                FileName = name, OriginalFileName = name, Length = bytes.Length,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)), Md5 = Convert.ToBase64String(MD5.HashData(bytes))
            });
        }
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        return manifest.GetPage().OrderBy(asset => asset.RequestedFileName).Select(asset =>
            Assert.IsType<TagQueueItem>(TagQueueItem.From(new GalleryEntry(new GalleryAssetKey(thread, manifest.Directory, asset.AssetId),
                manifest, asset, null, null, Historical: false, Unassigned: true), DateTimeOffset.UnixEpoch))).ToArray();
    }
}
