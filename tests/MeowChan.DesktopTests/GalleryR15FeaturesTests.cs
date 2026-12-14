using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class GalleryR15FeaturesTests : IDisposable
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly ResourceId Thread = new("4chan", "g", "123");
    private readonly string _previous = Texts.Language;

    public GalleryR15FeaturesTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage(_previous); }

    private static MediaMenuTarget Target() => new(Thread, "dir", "asset", "43", 0, "rev", "ab12", null);

    private static GalleryEntry Entry(string fileName, string folder = "/media/123")
    {
        string path = Path.Combine(folder, fileName);
        MediaAssetReference asset = new("asset-1", "media-1", "original", fileName, path, 128,
            new string('a', 64), "https://offline.invalid/1", fileName, true);
        MediaAssetSnapshot snapshot = new(folder, MediaManifestStatus.Available, 3, "fixture", [asset]);
        return new GalleryEntry(new GalleryAssetKey(Thread, folder, asset.AssetId), snapshot, asset, null, null, false, false);
    }

    private static void Set(GalleryViewer viewer, string field, object? value) =>
        typeof(GalleryViewer).GetField(field, Fields)!.SetValue(viewer, value);

    private static T Get<T>(GalleryViewer viewer, string field) =>
        (T)typeof(GalleryViewer).GetField(field, Fields)!.GetValue(viewer)!;

    private static void WithViewer(Action<GalleryViewer> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        test(new GalleryViewer());
    });

    [Fact]
    public void CopyFileKeepsItsIdAndIsDisabledWithoutAHost()
    {
        var gallery = MediaMenuComposition.Compose(new MediaMenuFacts(MediaMenuSurface.Gallery, Target()) { CopyFileWired = true });
        MediaMenuItemModel copy = Assert.Single(gallery.Items, item => item.Action == MediaMenuAction.CopyFile);
        Assert.Equal("media.copy-file", copy.CommandId);
        Assert.Equal(1, copy.Group);
        Assert.True(copy.Available);

        var mediaPage = MediaMenuComposition.Compose(new MediaMenuFacts(MediaMenuSurface.MediaPage, Target()) { CopyFileWired = false });
        Assert.False(Assert.Single(mediaPage.Items, item => item.Id == copy.Id).Available);

        CommandDefinition command = CommandCatalog.Get("media.copy-file");
        Assert.Equal(CommandScope.Gallery, command.Scope);
        Assert.Null(command.Shortcut);
        Assert.Equal(new[] { "gallery" }, command.ExecutionContexts);
    }

    [Fact]
    public void TheMediaMenuKeepsItsActionsWhenTheDisplayPermissionChanges() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        bool allowsMedia = true;
        await using GalleryViewer viewer = new() { AllowsMedia = _ => allowsMedia };
        using TempDirectory folder = new();
        GalleryEntry entry = Entry("fixture.png", folder.Path);
        File.WriteAllBytes(entry.Asset.Path, new byte[128]);
        GalleryEntry? copied = null;
        viewer.CopyFileRequested += target => copied = target;
        Set(viewer, "_entry", entry);
        Window window = new() { Width = 1000, Height = 820, Content = viewer };
        try
        {
            window.Show();
            ContextMenu before = OpenMenu();
            var beforeEntries = MenuProbe.Entries(before);
            var expected = beforeEntries.Select(item => (item.Id, item.Section, item.Enabled, item.DisabledReason)).ToArray();
            var expectedCopy = Assert.Single(beforeEntries, item => item.Id == "media.menu.group.copy").Children
                .Select(item => (item.Id, item.Section, item.Enabled, item.DisabledReason)).ToArray();
            before.Close();
            ContextGestures.Settle(window);

            allowsMedia = false;
            ContextMenu after = OpenMenu();
            var entries = MenuProbe.Entries(after);
            Assert.Equal(expected, entries.Select(item => (item.Id, item.Section, item.Enabled, item.DisabledReason)));
            var copyGroup = Assert.Single(entries, item => item.Id == "media.menu.group.copy");
            Assert.Equal(expectedCopy, copyGroup.Children.Select(item => (item.Id, item.Section, item.Enabled, item.DisabledReason)));
            var copy = Assert.Single(copyGroup.Children, item => item.Id == "media.copy-file");
            Assert.True(copy.Enabled);
            copyGroup.Item.IsSubMenuOpen = true;
            ContextGestures.Settle(window);
            copy.Activate();
            Assert.Same(entry, copied);
        }
        finally { window.Close(); }

        ContextMenu OpenMenu()
        {
            viewer.RouteKeyForTests(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Apps, Source = viewer });
            ContextGestures.Settle(window);
            ContextMenu menu = Assert.IsType<ContextMenu>(viewer.MediaMenu);
            Assert.True(menu.IsOpen);
            Assert.Equal(MediaMenuTarget.Of(entry), viewer.MediaMenuSession?.Target);
            return menu;
        }
    });

    [Theory]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void FirstAndLastCommandsBuildWithoutIssuesAndReachTheGallery(ShortcutPlatform platform)
    {
        Assert.Empty(EffectiveShortcutBindings.Build(platform: platform).Issues);
        Assert.Equal("Home", CommandCatalog.Get("gallery.first").Shortcut);
        Assert.Equal("End", CommandCatalog.Get("gallery.last").Shortcut);
        Assert.Equal(new[] { "gallery", "booru-inline-gallery", "booru-viewer" }, CommandCatalog.Get("gallery.first").ExecutionContexts);
        Assert.Equal(new[] { "gallery", "booru-inline-gallery", "booru-viewer" }, CommandCatalog.Get("gallery.last").ExecutionContexts);
    }

    [Fact]
    public void FirstAndLastAreListedInTheShortcutHelp() => WithViewer(viewer =>
    {
        Assert.Contains("gallery.first", viewer.ShortcutHelp().Preferred);
        Assert.Contains("gallery.last", viewer.ShortcutHelp().Preferred);
    });

    [Fact]
    public void BoundaryMoveRequestedFiresForHomeAndEnd() => WithViewer(viewer =>
    {
        Set(viewer, "_galleryPreviousAvailable", true);
        Set(viewer, "_galleryNextAvailable", true);
        var calls = new List<bool>();
        viewer.BoundaryMoveRequested += calls.Add;

        var first = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Home, Source = viewer };
        viewer.RouteKeyForTests(first);
        Assert.True(first.Handled);
        Assert.Equal(new[] { false }, calls);

        var last = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.End, Source = viewer };
        viewer.RouteKeyForTests(last);
        Assert.True(last.Handled);
        Assert.Equal(new[] { false, true }, calls);
    });

    [Fact]
    public void SafeMediaFailureReasonKeepsDecoderTextAndMapsIoFailures()
    {
        string tooLarge = Texts.T("gallery.image.error.fileLimit");
        Assert.Equal(tooLarge, GalleryViewer.SafeMediaFailureReason(new InvalidDataException(tooLarge)));
        Assert.Equal(Texts.T("error.cause.io"), GalleryViewer.SafeMediaFailureReason(new IOException("/tmp/raw-path")));
        Assert.Equal(Texts.T("error.cause.access"), GalleryViewer.SafeMediaFailureReason(new UnauthorizedAccessException()));
    }

    [Fact]
    public void DecodeFailureShowsErrorPlateWithActionsAndRetryRaisesEvent() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        await using GalleryViewer viewer = new();
        Window window = new() { Width = 840, Height = 680, Content = viewer };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            string expectedReason = Texts.T("gallery.image.error.fileLimit");
            viewer.DecodeImageAsync = (_, _, _) =>
                Task.FromException<(Bitmap, GalleryImageInfo)>(new InvalidDataException(expectedReason));
            int retries = 0;
            viewer.RetryMediaRequested += () => retries++;
            viewer.ShowInFolderRequested += _ => { };
            GalleryEntry entry = Entry("broken.png");

            await viewer.ShowAsync(entry, CancellationToken.None);

            Assert.True(viewer.FileOnlyShown);
            Assert.Contains(expectedReason, viewer.FileOnlyTextValue, StringComparison.Ordinal);
            Assert.True(viewer.OpenExternalButton.IsVisible);
            Assert.True(viewer.FileOnlyFolderButton.IsVisible);
            Assert.True(viewer.RetryMediaButton.IsVisible);
            Assert.True(viewer.RetryMediaButton.IsEnabled);
            Assert.Equal("refresh-cw", IconButtons.KeyOf(viewer.RetryMediaButton));
            Assert.Equal(Texts.T("media.filter.retry"), AutomationProperties.GetName(viewer.RetryMediaButton));
            Assert.Equal(Texts.T("media.filter.retry"), ToolTip.GetTip(viewer.RetryMediaButton));

            Border plate = Get<Border>(viewer, "_fileOnlyPlate");
            Assert.Contains("workspace-overlay", plate.Classes);
            WorkspaceEmptyState content = Assert.IsType<WorkspaceEmptyState>(plate.Child);
            Border iconField = Assert.Single(content.Children.OfType<Border>(), element => element.Classes.Contains("workspace-empty-icon"));
            IconGlyph icon = Assert.IsType<IconGlyph>(iconField.Child);
            Assert.True(content.IsError);
            Assert.Equal(WorkspaceIcons.SeverityWarning, icon.Role);
            Assert.Equal(TextAlignment.Center, content.Sentence!.TextAlignment);
            Assert.Contains("primary", viewer.RetryMediaButton.Classes);
            Assert.DoesNotContain("primary", viewer.OpenExternalButton.Classes);
            Assert.DoesNotContain("primary", viewer.FileOnlyFolderButton.Classes);

            WrapPanel buttons = Assert.Single(content.Children.OfType<WrapPanel>());
            Assert.Equal(new Control[] { viewer.OpenExternalButton, viewer.FileOnlyFolderButton, viewer.RetryMediaButton }, buttons.Children);
            Assert.Equal(Orientation.Horizontal, buttons.Orientation);
            Assert.Equal(HorizontalAlignment.Center, buttons.HorizontalAlignment);
            Assert.Equal(WorkspaceMetrics.Space8, buttons.ItemSpacing);
            Assert.Equal(WorkspaceMetrics.Space8, buttons.LineSpacing);

            viewer.RetryMediaButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, retries);

            GalleryEntry pdf = Entry("document.pdf");
            await viewer.ShowAsync(pdf, CancellationToken.None);
            Assert.True(viewer.FileOnlyShown);
            Assert.False(content.IsError);
            Assert.Equal("file-text", icon.Role);
            Assert.Contains("primary", viewer.FileOnlyFolderButton.Classes);
            Assert.DoesNotContain("primary", viewer.OpenExternalButton.Classes);
            Assert.DoesNotContain("primary", viewer.RetryMediaButton.Classes);
            Assert.False(viewer.RetryMediaButton.IsVisible);

            viewer.OpenExternalRequested += _ => { };
            await viewer.ShowAsync(pdf, CancellationToken.None);
            Assert.True(viewer.FileOnlyShown);
            Assert.Contains("primary", viewer.OpenExternalButton.Classes);
            Assert.DoesNotContain("primary", viewer.FileOnlyFolderButton.Classes);
            Assert.DoesNotContain("primary", viewer.RetryMediaButton.Classes);

            // f-C7 compatibility: explicit showDiagnosis surfaces configured limit details on the error plate,
            // and executable extensions append the blocked-program explanation.
            GalleryEntry blocked = Entry("script.sh");
            await viewer.ShowAsync(blocked, CancellationToken.None);
            await viewer.SetMediaUnavailable("Image exceeds 128 MiB limit", viewer.MediaRequestGeneration, showDiagnosis: true);
            Assert.True(viewer.FileOnlyShown);
            Assert.Contains("Image exceeds 128 MiB limit", viewer.FileOnlyTextValue, StringComparison.Ordinal);
            Assert.Contains(Texts.T("gallery.fileOnly.blocked"), viewer.FileOnlyTextValue, StringComparison.Ordinal);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void BoundaryMoveRequestedIgnoresHomeAndEndFromNativeInputs() => WithViewer(viewer =>
    {
        Set(viewer, "_galleryPreviousAvailable", true);
        Set(viewer, "_galleryNextAvailable", true);
        var calls = new List<bool>();
        viewer.BoundaryMoveRequested += calls.Add;

        foreach (Control source in new Control[] { new TextBox(), new Slider(), new GalleryVolumeSlider() })
        {
            foreach (Key key in new[] { Key.Home, Key.End })
            {
                var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = source };
                viewer.RouteKeyForTests(args);
                Assert.False(args.Handled);
            }
        }
        Assert.Empty(calls);
    });

    [Fact]
    public void MouseXButtonsBrowsePreviousAndNextOnTheViewport() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        await using GalleryViewer viewer = new();
        Window window = new() { Width = 840, Height = 680, Content = viewer };
        try
        {
            window.Show();
            window.Activate();
            ContextGestures.Settle(window);
            viewer.SetInteractionAvailable(true);
            viewer.SetPosition("2 / 3", previous: true, next: true);

            var moves = new List<int>();
            viewer.MoveRequested += moves.Add;
            Grid viewport = Get<Grid>(viewer, "_viewport");
            Point center = viewport.TranslatePoint(new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2), window)!.Value;

            using Avalonia.Input.Pointer backPointer = new(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
            PointerPressedEventArgs back = new(viewport, backPointer, window, center, 0,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.XButton1Pressed), KeyModifiers.None);
            viewport.RaiseEvent(back);
            Assert.True(back.Handled);

            using Avalonia.Input.Pointer forwardPointer = new(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
            PointerPressedEventArgs forward = new(viewport, forwardPointer, window, center, 0,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.XButton2Pressed), KeyModifiers.None);
            viewport.RaiseEvent(forward);
            Assert.True(forward.Handled);

            Assert.Equal(new[] { -1, 1 }, moves);
        }
        finally { window.Close(); }
    });
}
