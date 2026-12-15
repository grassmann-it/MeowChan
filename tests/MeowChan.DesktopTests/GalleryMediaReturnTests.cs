using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Gallery;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests;

/// <summary>
/// Sweep S7 (16.11.2026) F4/F7/F8: a gallery opened on the Media page closes back to the page through the page's own return (restore now and
/// once more after the activation's rebuild), keyed on the way back the gallery named rather than on its origin control; the restore is an
/// observed run and an empty page after it still gets a focus. The MEDIA_PAGE smoke covers late presentation and tile focus.
/// These tests pin the shell's wiring and exercise the empty-page focus path in a headless window.
/// </summary>
[Collection("Booru exact navigation")]
public sealed class GalleryMediaReturnTests
{
    private const string Gallery = "Desktop/Shell/MainWindow.Gallery.cs";
    private const BindingFlags InstanceAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // ---- F4/F7: the shell's wiring ----

    [Fact]
    public void AGalleryFromTheMediaPageTakesItsReturnPointBeforeTheViewerCoversThePage()
    {
        Assert.Contains("await StartClaimedGalleryAsync(", Body(Gallery, "StartGalleryAsync"));
        string start = Body(Gallery, "StartClaimedGalleryAsync");
        int capture = start.IndexOf("_galleryMediaReturn = CaptureGalleryMediaReturn(GalleryReturnTargetFor(origin, readerOrigin, originPage));", StringComparison.Ordinal);
        int retire = start.IndexOf("await _galleryCleanupTask;", StringComparison.Ordinal);
        Assert.True(capture >= 0, "The claimed gallery start must capture the Media return point.");
        Assert.True(capture < start.IndexOf("new GalleryViewer", StringComparison.Ordinal), "The point is taken while the page is still in front.");
        Assert.True(retire >= 0 && retire < capture, "The point belongs to this open, after the retired viewer.");

        string capturing = Body(Gallery, "CaptureGalleryMediaReturn");
        Assert.Contains("target != GalleryReturnTarget.Media", capturing);
        Assert.Contains("_selectedPage != WorkspacePage.Media", capturing);
        Assert.Contains("CaptureGalleryReturnPoint()", capturing);
        Assert.DoesNotContain("EndPendingReturn", capturing); // would revoke a Booru handoff guard of this very open
    }

    [Fact]
    public void ClosingToMediaRestoresThroughThePageReturnKeyedOnTheReturnTarget()
    {
        string close = Body(Gallery, "CloseGalleryCore");
        // F7: no identity test against the grid; a tag-queue walk from the page's header has no origin control.
        Assert.DoesNotContain("ReferenceEquals(closedOrigin, _mediaPage?.Grid)", close);
        Assert.Contains("closingTarget == GalleryReturnTarget.Media && _mediaPage != null && _selectedPage == WorkspacePage.Media", close);
        // F4: the page's return (restore, wait for the rebuild and presentation, restore again), not a single posted FocusGrid.
        int ret = close.IndexOf("StartMediaPageReturn(mediaReturn, \"gallery.mediaReturn\")", StringComparison.Ordinal);
        Assert.True(ret >= 0);
        Assert.True(ret > close.IndexOf("NavigateWorkspace(_galleryOriginPage", StringComparison.Ordinal), "The restore follows the page activation.");
        Assert.True(ret > close.IndexOf("RefreshMediaPageUserData();", StringComparison.Ordinal), "The restore follows the own-state refresh it must outlast.");
        Assert.Contains("else _mediaPage.FocusGrid();", close); // no tile was shown: the grid keeps its plain focus
        // The point is the closing gallery's own and never outlives it.
        Assert.True(close.IndexOf("_galleryMediaReturn = null;", StringComparison.Ordinal) < close.IndexOf("_gallery = null;", StringComparison.Ordinal));
    }

    // ---- F8: the restore is observed ----

    [Fact]
    public void BothMediaReturnsStartTheRestoreAsAnObservedRun()
    {
        string start = Body(Gallery, "StartMediaPageReturn");
        Assert.Contains("MediaReturnTask = OpenActions.StartObserved(() => page.ReturnToAsync(point), operation);", start);
        string back = Body("Desktop/Shell/MainWindow.MediaReturn.cs", "ReturnToMedia");
        Assert.Contains("StartMediaPageReturn(media.Point, \"media.return\")", back); // the Media case of the shared return point (Back to Tagging is the other)
        Assert.DoesNotContain("MediaReturnTask = _mediaPage", back);
    }

    [Fact]
    public async Task AnObservedRunReportsAFailureUnderItsOperationAndCompletes()
    {
        List<(Exception Error, string Operation)> recovered = new();
        Task failing = OpenActions.StartObserved(() => Task.FromException(new InvalidOperationException("synthetic")), "media.return",
            (error, operation) => { recovered.Add((error, operation)); return true; });
        await failing;
        Assert.True(failing.IsCompletedSuccessfully);
        (Exception first, string name) = Assert.Single(recovered);
        Assert.IsType<InvalidOperationException>(first);
        Assert.Equal("media.return", name);

        // A synchronous throw of the open is the same failure; a cancellation (the page moved on) is none.
        Task throwing = OpenActions.StartObserved(() => throw new InvalidOperationException("sync"), "gallery.mediaReturn",
            (error, operation) => { recovered.Add((error, operation)); return true; });
        await throwing;
        Assert.Equal("gallery.mediaReturn", recovered[^1].Operation);
        bool reported = false;
        Task cancelled = OpenActions.StartObserved(() => Task.FromCanceled(new CancellationToken(true)), "media.return",
            (_, _) => reported = true);
        await cancelled;
        Assert.True(cancelled.IsCompletedSuccessfully);
        Assert.False(reported, "A cancellation must not be reported.");
        Assert.Equal(2, recovered.Count);
    }

    // ---- F8: an empty page after the return still has a focus ----

    [Fact]
    public void AReturnToAPageWithoutTilesFocusesTheEmptyStatesWayOut() => BooruComponentDispatcher.Run(async () =>
    {
        string fallback = Body("Desktop/Views/Media/MediaPage.Return.cs", "EmptyReturnFocusTarget");
        Assert.Contains("_emptyActions.Children.Append(_nameFilter).Append(_more)", fallback);
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new InvalidOperationException("The fixture must not open archive data."));
        page.GoToDownloadsRequested = () => { };
        typeof(MediaPage).GetField("_snapshot", InstanceAny)!.SetValue(page, MediaLibrarySnapshot.Empty);
        typeof(MediaPage).GetMethod("UpdateStatus", InstanceAny)!.Invoke(page, null);
        Button previousFocus = new() { Content = "Gallery return" };
        Window window = new() { Width = 1100, Height = 720, Content = new DockPanel { Children = { previousFocus, page } } };
        DockPanel.SetDock(previousFocus, Dock.Top);
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(previousFocus.Focus());
            Button downloads = Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == "MediaGoDownloads");
            Assert.True(downloads.IsEffectivelyVisible && downloads.IsEffectivelyEnabled);
            Assert.Empty(page.ShownEntries);
            MediaLibraryReturnPoint point = MediaLibraryReturn.Capture(MediaTagCountsTests.Entry(1), [], null, 0);
            Assert.False(await page.ReturnToAsync(point));
            Assert.Same(downloads, window.FocusManager!.GetFocusedElement());
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    [Fact]
    public void TheEmptyPageFallbackTakesTheFirstShownEnabledFocusableControl() => BooruComponentDispatcher.Run(() =>
    {
        Button hidden = new() { IsVisible = false }, disabled = new() { IsEnabled = false }, inert = new() { Focusable = false };
        Button reset = new(), downloads = new();
        TextBox search = new();
        Assert.Same(reset, MediaPage.PickReturnFocus([hidden, disabled, inert, reset, downloads, search], control => control.IsVisible));
        Assert.Same(search, MediaPage.PickReturnFocus([hidden, disabled, search], control => control.IsVisible));
        Assert.Null(MediaPage.PickReturnFocus([hidden, disabled, inert], control => control.IsVisible));
    });

    [Fact]
    public void AHiddenOrTilelessPageGivesNoGalleryReturnPoint() => BooruComponentDispatcher.Run(() =>
    {
        MediaPage page = new(_ => throw new InvalidOperationException("The fixture must not open archive data."));
        try
        {
            page.IsVisible = false;
            Assert.Null(page.CaptureGalleryReturnPoint());
            page.IsVisible = true;
            MethodInfo update = typeof(Visual).GetMethod("UpdateIsEffectivelyVisible", InstanceAny)
                ?? throw new MissingMethodException(typeof(Visual).FullName, "UpdateIsEffectivelyVisible");
            update.Invoke(page, [true]);
            Assert.True(page.IsEffectivelyVisible);
            Assert.Null(page.CaptureGalleryReturnPoint()); // no tile: closing focuses the grid only
        }
        finally
        {
            page.EndLifetime();
        }
    });

    // ---- helpers ----

    private static string Body(string file, string name)
    {
        MethodDeclarationSyntax method = CSharpSource.Parse(Source(file)).Method(name);
        return method.Body?.ToString() ?? Assert.IsType<ArrowExpressionClauseSyntax>(method.ExpressionBody).Expression.ToString();
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../.."));

    private static string Source(string relative) => File.ReadAllText(Path.Combine(Root(), relative));
}
