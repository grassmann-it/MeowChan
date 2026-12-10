using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using static MeowChan.DesktopTests.DownloadsLocalPreviewPrivacyTests;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveLocalPreviewPrivacyTests
{
    [Fact]
    public void TheArchiveMenuShowsTheSessionToggleOnlyForAnOptedInArea() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using LocalPreviewScope privacy = new();
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        page.InstallLocalPreviewPrivacy(privacy);
        try
        {
            string label = Texts.T("mediaPrivacy.session");
            MenuItem? SessionToggle() => page.BuildArchivePageMenu()?.Items.OfType<MenuItem>()
                .SingleOrDefault(item => Equals(item.Header, label));

            Assert.Null(SessionToggle());
            privacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
            Assert.True(Assert.IsType<MenuItem>(SessionToggle()).IsChecked);
            privacy.ToggleSession(LocalPreviewArea.Archive);
            Assert.False(Assert.IsType<MenuItem>(SessionToggle()).IsChecked);
            privacy.Apply(new Config());
            Assert.Null(SessionToggle());
        }
        finally { page.EndLifetime(); }
        return Task.CompletedTask;
    });

    [Fact]
    public void AQuoteAndSavedMediaShareOnlyTheDisplayedAssetVersion() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var source = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false);
        GalleryEntry original = Entry(source);
        GalleryEntry earlier = original with { Asset = original.Asset with { Sha256 = new string('b', 64) } };
        using LocalPreviewScope privacy = new();
        privacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
        ArchiveAssetRow saved = new(source.Snapshot, source.Asset) { Thread = original.Key.Thread };
        ArchiveMediaTileView tile = new()
        {
            DataContext = saved,
            ThumbnailDecoder = (_, _) => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(Picture(source))
        };
        QuotePreviewMedia quote = new() { Autoplay = false };
        StackPanel root = new() { Children = { tile, quote.View } };
        using IDisposable privacyRoot = privacy.For(LocalPreviewArea.Archive).AttachTo(root);
        Window window = new() { Content = root, Width = 480, Height = 650 };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        try
        {
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.Settle(window);
                return tile.HasThumbnail;
            }, "the saved-media thumbnail");
            var savedPicture = tile.GetVisualDescendants().OfType<Image>().Single(image => image.Source != null);

            await OpenQuote(earlier);
            Assert.True(Masked(savedPicture));
            Assert.True(Masked(quote.Picture));
            Assert.True(quote.Frame.Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.False(Masked(quote.Picture));
            Assert.True(Masked(savedPicture));
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);

            await OpenQuote(original);
            Assert.True(Masked(quote.Picture));
            Assert.True(quote.Frame.Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.False(Masked(quote.Picture));
            Assert.False(Masked(savedPicture));
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.True(Masked(quote.Picture));
            Assert.True(Masked(savedPicture));
        }
        finally
        {
            quote.Clear();
            window.Close();
        }

        async Task OpenQuote(GalleryEntry entry)
        {
            ArchiveAttachmentRow row = new(source.Attachment)
            {
                LoadSized = (_, _, _) => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(Picture(source))
            };
            row.SetDisplayEntry(entry);
            quote.Show(row, 1, new Size(200, 150), 1, ReaderInlineVideoOptions.Default);
            await quote.LoadTask;
            ContextGestures.Settle(window);
        }
    });

    [Fact]
    public void ReleasingRevealRejectsALateQuoteVideoOffer() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var source = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false);
        GalleryEntry still = Entry(source);
        GalleryEntry video = still with
        {
            Attachment = source.Attachment with { OriginalFileName = "clip.webm" },
            Asset = still.Asset with { OriginalFileName = "clip.webm" }
        };
        using LocalPreviewScope privacy = new();
        privacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
        TaskCompletionSource<GalleryEntry?> resolve = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool resolving = false;
        CancellationToken resolvingToken = default;
        int created = 0;
        QuotePreviewMedia quote = new()
        {
            CreatePlayer = (_, _, _, _) =>
            {
                created++;
                throw new InvalidOperationException("The released quote must not open a player.");
            }
        };
        ArchiveAttachmentRow row = new(video.Attachment!)
        {
            LoadSized = (_, _, _) => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(Picture(source)),
            ResolveEntry = token =>
            {
                resolving = true;
                resolvingToken = token;
                return resolve.Task;
            }
        };
        row.SetDisplayEntry(video);
        using IDisposable privacyRoot = privacy.For(LocalPreviewArea.Archive).AttachTo(quote.View);
        Window window = new() { Content = quote.View, Width = 480, Height = 440 };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        try
        {
            quote.Show(row, 1, new Size(200, 150), 1, ReaderInlineVideoOptions.Default);
            await quote.LoadTask;
            ContextGestures.Settle(window);
            Assert.False(resolving);
            Assert.True(Masked(quote.Picture));
            Assert.True(quote.Frame.Focus());
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            await BooruTestSupport.WaitAsync(() => resolving, "the revealed quote video offer");
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.True(Masked(quote.Picture));
            Assert.True(resolvingToken.IsCancellationRequested);
            resolve.TrySetResult(video);
            await quote.CloseForShutdownAsync();
            Assert.Equal(0, created);
        }
        finally
        {
            resolve.TrySetResult(video);
            await quote.CloseForShutdownAsync();
            window.Close();
        }
    });
}
