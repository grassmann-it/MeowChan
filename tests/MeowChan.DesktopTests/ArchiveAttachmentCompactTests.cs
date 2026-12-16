using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ArchiveAttachmentCompactTests
{
    [Fact]
    public void CompactRowsSkipHiddenFavoriteRebuildsAndDetachReaderCallbacksOnSwitch() => RunWithEnglish(() =>
    {
        int compactChecks = 0, readerWrites = 0, secondReaderWrites = 0;
        bool readerFavorite = true;
        string? readerError = "Favorite write failed";

        ArchiveAttachmentRow compact1 = new(new CapturedAttachment(0, "c1", OriginalFileName: "first.png"))
        {
            Compact = true,
            FavoriteAvailable = () => { compactChecks++; return true; },
            IsFavorite = () => { compactChecks++; return true; },
            ToggleFavoriteAsync = () => { compactChecks++; return Task.CompletedTask; }
        };
        ArchiveAttachmentRow compact2 = new(new CapturedAttachment(0, "c2", OriginalFileName: "second.png"))
        {
            Compact = true,
            FavoriteAvailable = () => { compactChecks++; return true; },
            IsFavorite = () => { compactChecks++; return true; },
            ToggleFavoriteAsync = () => { compactChecks++; return Task.CompletedTask; }
        };
        ArchiveAttachmentRow reader1 = new(new CapturedAttachment(0, "r1", OriginalFileName: "reader-one.png"))
        {
            FavoriteAvailable = () => true,
            IsFavorite = () => readerFavorite,
            FavoriteError = () => readerError,
            ToggleFavoriteAsync = () => { readerWrites++; readerFavorite = !readerFavorite; return Task.CompletedTask; }
        };
        ArchiveAttachmentRow reader2 = new(new CapturedAttachment(0, "r2", OriginalFileName: "reader-two.png"))
        {
            FavoriteAvailable = () => true,
            IsFavorite = () => false,
            ToggleFavoriteAsync = () => { secondReaderWrites++; return Task.CompletedTask; }
        };

        ArchiveAttachmentView view = new();
        ArchiveFavoriteButton star = Assert.Single(view.GetLogicalDescendants().OfType<ArchiveFavoriteButton>());
        object? initialContent = star.Content;

        Window window = new() { Width = 400, Height = 300, Content = new ScrollViewer { Content = view }, ShowInTaskbar = false };
        try
        {
            view.DataContext = compact1;
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);

            Assert.False(star.IsVisible);
            Assert.Same(initialContent, star.Content);
            Assert.Equal(0, compactChecks);

            view.DataContext = compact2;
            ContextGestures.Settle(window);
            Assert.False(star.IsVisible);
            Assert.Same(initialContent, star.Content);

            view.RefreshFavorite();
            Assert.False(star.IsVisible);
            Assert.Same(initialContent, star.Content);
            Assert.Equal(0, compactChecks);

            // Switch Compact -> Reader: star becomes visible, configured and reflects error state.
            view.DataContext = reader1;
            ContextGestures.Settle(window);
            Assert.True(star.IsVisible);
            Assert.True(star.IsEnabled);
            Assert.True(star.IsChecked);
            Assert.NotSame(initialContent, star.Content);
            Assert.Contains(readerError, Assert.IsType<string>(ToolTip.GetTip(star)));

            // Switch Reader -> Compact: old reader callbacks and error state are detached.
            view.DataContext = compact1;
            ContextGestures.Settle(window);
            Assert.False(star.IsVisible);
            Assert.False(star.IsEnabled);
            Assert.False(star.IsChecked);
            Assert.DoesNotContain(readerError, ToolTip.GetTip(star) as string ?? string.Empty);
            star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, readerWrites);
            Assert.Equal(0, compactChecks);

            object? clearedContent = star.Content;
            view.DataContext = compact2;
            view.RefreshFavorite();
            Assert.False(star.IsVisible);
            Assert.Same(clearedContent, star.Content);
            Assert.Equal(0, compactChecks);

            // Switch Compact -> Reader again: new reader callbacks are wired cleanly.
            view.DataContext = reader2;
            ContextGestures.Settle(window);
            Assert.True(star.IsVisible);
            Assert.True(star.IsEnabled);
            Assert.False(star.IsChecked);
            star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, readerWrites);
            Assert.Equal(1, secondReaderWrites);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void CompactRowRelabelsWhenShownAttachmentProvenanceOrLanguageChanges() => RunWithEnglish(() =>
    {
        CapturedAttachment primary = new(0, "m0", OriginalFileName: "first.png");
        CapturedAttachment fallback = new(1, "m1", OriginalFileName: "fallback.webm");
        MediaAttachmentBinding passiveImport = new(
            new AttachmentRevisionReference(new ResourceId("offline", "archive", "1"), "1", 1, "rev-1"),
            "acq-1",
            "asset-1",
            new MediaProviderMetadata("m1", "original", "https://offline.invalid/fallback.webm", "fallback.webm", null, null, null),
            new MediaActualIntegrity(16, "AAAAAAAAAAAAAAAAAAAAAA==", new string('a', 64)),
            new MediaAcceptanceRecord(MediaAcceptanceKind.PassiveImport, false, false, DateTimeOffset.UnixEpoch));

        int loadCount = 0;
        TaskCompletionSource<Bitmap?> pendingSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ArchiveAttachmentRow row = null!;
        row = new ArchiveAttachmentRow(primary)
        {
            Compact = true,
            LoadSized = (_, _, token) =>
            {
                if (Interlocked.Increment(ref loadCount) == 1)
                {
                    row.ShownAttachment = fallback;
                    row.Binding = passiveImport;
                    row.IsPreviewOnly = true;
                    return Task.FromResult<Bitmap?>(MakeBitmap());
                }
                return pendingSecond.Task.WaitAsync(token);
            }
        };

        ArchiveAttachmentView view = new() { DataContext = row };
        Window window = new() { Width = 400, Height = 300, Content = new ScrollViewer { Content = view }, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return view.Thumbnail.IsVisible && view.Thumbnail.Source is Bitmap;
            }, "compact fallback attachment preview to load");

            string englishPreviewOnly = Texts.T("media.provenance.previewOnly");
            string tipAfterLoad = Assert.IsType<string>(ToolTip.GetTip(view.PreviewButton));
            string nameAfterLoad = AutomationProperties.GetName(view.PreviewButton) ?? string.Empty;
            Assert.Contains("fallback.webm", tipAfterLoad);
            Assert.Contains(englishPreviewOnly, tipAfterLoad);
            Assert.Contains("fallback.webm", nameAfterLoad);
            Assert.Contains(englishPreviewOnly, nameAfterLoad);
            Assert.True(view.Badges.State.PreviewOnly);

            // Hide, mutate shown attachment and switch language before re-entering the viewport.
            // The second load stays pending so this directly verifies SetViewportVisible(true) relabeling.
            view.IsVisible = false;
            ContextGestures.Settle(window);
            CapturedAttachment replacement = new(2, "m2", OriginalFileName: "later.gif");
            row.ShownAttachment = replacement;
            Texts.SetLanguage("de");
            string germanPreviewOnly = Texts.T("media.provenance.previewOnly");
            Assert.NotEqual(englishPreviewOnly, germanPreviewOnly);

            view.IsVisible = true;
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return Volatile.Read(ref loadCount) >= 2;
            }, "compact preview to re-enter viewport and start reload");

            string germanTip = Assert.IsType<string>(ToolTip.GetTip(view.PreviewButton));
            string germanName = AutomationProperties.GetName(view.PreviewButton) ?? string.Empty;
            Assert.Contains("later.gif", germanTip);
            Assert.Contains(germanPreviewOnly, germanTip);
            Assert.DoesNotContain(englishPreviewOnly, germanTip);
            Assert.Contains("later.gif", germanName);
            Assert.Contains(germanPreviewOnly, germanName);
            Assert.DoesNotContain(englishPreviewOnly, germanName);
        }
        finally
        {
            pendingSecond.TrySetResult(null);
            window.Close();
        }
    });

    [Fact]
    public void CompactRowRecoversLabelsAndBadgesAfterTrashAndMissingErrors() => RunWithEnglish(() =>
    {
        int attempt = 0;
        ArchiveAttachmentRow row = new(new CapturedAttachment(0, "t1", OriginalFileName: "trashed.png"))
        {
            Compact = true,
            LoadSized = (_, _, _) => Interlocked.Increment(ref attempt) switch
            {
                1 => Task.FromException<Bitmap?>(new ArchiveAttachmentNotSavedException("mediaTrash.inTrash")),
                2 => Task.FromResult<Bitmap?>(MakeBitmap()),
                3 => Task.FromException<Bitmap?>(new ArchiveAttachmentNotSavedException("mediaTrash.inTrash")),
                4 => Task.FromException<Bitmap?>(new FileNotFoundException("gone", "trashed.png")),
                _ => Task.FromResult<Bitmap?>(MakeBitmap())
            }
        };

        ArchiveAttachmentView view = new() { DataContext = row };
        Window window = new() { Width = 400, Height = 300, Content = new ScrollViewer { Content = view }, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return view.Badges.State.Rejected;
            }, "trash badge after mediaTrash.inTrash failure");

            string trashText = Texts.T("mediaTrash.inTrash");
            Assert.True(view.Badges.State.Rejected);
            Assert.False(view.Badges.State.Missing);
            Assert.Equal(trashText, view.PreviewStatus);
            Assert.Contains(trashText, AutomationProperties.GetName(view.PreviewButton) ?? string.Empty);

            // Resume in place via LoadingSuspended toggle so recovery runs directly through LoadAsync.
            ArchiveAttachmentView.SetLoadingSuspended(window, true);
            ArchiveAttachmentView.SetLoadingSuspended(window, false);
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return view.Thumbnail.IsVisible && view.Thumbnail.Source is Bitmap;
            }, "compact preview recovery after trash restore");

            Assert.False(view.Badges.State.Rejected);
            Assert.False(view.Badges.State.Missing);
            Assert.DoesNotContain(trashText, AutomationProperties.GetName(view.PreviewButton) ?? string.Empty);

            // Second trash failure, then leave viewport: Reset/ClearPreviewStatus must clear the rejected badge.
            view.IsVisible = false;
            ContextGestures.Settle(window);
            view.IsVisible = true;
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return view.Badges.State.Rejected;
            }, "second trash badge");

            view.IsVisible = false;
            ContextGestures.Settle(window);
            Assert.False(view.Badges.State.Rejected);
            Assert.DoesNotContain(trashText, AutomationProperties.GetName(view.PreviewButton) ?? string.Empty);

            // Missing-file failure and recovery across viewport exit/re-entry.
            view.IsVisible = true;
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return view.Badges.State.Missing;
            }, "missing badge after FileNotFoundException");

            Assert.True(view.Badges.State.Missing);
            Assert.False(view.Badges.State.Rejected);
            Assert.Contains(Texts.T("media.badge.missing"), AutomationProperties.GetName(view.PreviewButton) ?? string.Empty);

            view.IsVisible = false;
            ContextGestures.Settle(window);
            Assert.False(view.Badges.State.Missing);

            view.IsVisible = true;
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return view.Thumbnail.IsVisible && view.Thumbnail.Source is Bitmap;
            }, "compact preview recovery after missing file restore");

            Assert.False(view.Badges.State.Missing);
            Assert.False(view.Badges.State.Rejected);
            Assert.DoesNotContain(Texts.T("media.badge.missing"), AutomationProperties.GetName(view.PreviewButton) ?? string.Empty);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void CompactRowKeepsLocalPreviewPrivacyActiveWhenLoading() => RunWithEnglish(() =>
    {
        using LocalPreviewScope privacy = new();
        privacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });

        ArchiveAttachmentRow row = new(new CapturedAttachment(0, "p1", OriginalFileName: "private.png"))
        {
            Compact = true,
            LoadSized = (_, _, _) => Task.FromResult<Bitmap?>(MakeBitmap())
        };
        ArchiveAttachmentView view = new() { DataContext = row };
        ScrollViewer host = new() { Content = view };
        using IDisposable privacyRoot = privacy.For(LocalPreviewArea.Archive).AttachTo(host);
        Window window = new() { Width = 400, Height = 300, Content = host, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return view.Thumbnail.IsVisible && view.Thumbnail.Source is Bitmap;
            }, "compact preview under local privacy mask");

            Assert.True(DownloadsLocalPreviewPrivacyTests.Masked(view.Thumbnail));
        }
        finally
        {
            window.Close();
        }
    });

    private static Bitmap MakeBitmap() => new WriteableBitmap(new PixelSize(16, 16), new Vector(96, 96));

    private static void RunWithEnglish(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            test();
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previous);
        }
    });
}
