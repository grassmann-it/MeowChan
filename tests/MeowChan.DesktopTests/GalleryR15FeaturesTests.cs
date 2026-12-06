using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Avalonia;
using Avalonia.Input;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

public sealed class GalleryR15FeaturesTests
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly ResourceId Thread = new("4chan", "g", "123");

    public GalleryR15FeaturesTests() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static MediaMenuTarget Target() => new(Thread, "dir", "asset", "43", 0, "rev", "ab12", null);

    private static void Set(GalleryViewer viewer, string field, object? value) =>
        typeof(GalleryViewer).GetField(field, Fields)!.SetValue(viewer, value);

    private static void WithViewer(Action<GalleryViewer> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        test(new GalleryViewer());
    });

    [Fact]
    public void CopyFileAppearsInTheGalleryMenuOnly()
    {
        var gallery = MediaMenuComposition.Compose(new MediaMenuFacts(MediaMenuSurface.Gallery, Target()) { CopyFileWired = true });
        MediaMenuItemModel copy = Assert.Single(gallery.Items, item => item.Action == MediaMenuAction.CopyFile);
        Assert.Equal("media.copy-file", copy.CommandId);
        Assert.Equal(1, copy.Group);
        Assert.True(copy.Available);

        var mediaPage = MediaMenuComposition.Compose(new MediaMenuFacts(MediaMenuSurface.MediaPage, Target()) { CopyFileWired = true });
        Assert.DoesNotContain(mediaPage.Items, item => item.Action == MediaMenuAction.CopyFile);

        CommandDefinition command = CommandCatalog.Get("media.copy-file");
        Assert.Equal(CommandScope.Gallery, command.Scope);
        Assert.Null(command.Shortcut);
        Assert.Equal(new[] { "gallery" }, command.ExecutionContexts);
    }

    [Theory]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void FirstAndLastCommandsBuildWithoutIssuesAndReachTheGallery(ShortcutPlatform platform)
    {
        Assert.Empty(EffectiveShortcutBindings.Build(platform: platform).Issues);
        Assert.Equal("Home", CommandCatalog.Get("gallery.first").Shortcut);
        Assert.Equal("End", CommandCatalog.Get("gallery.last").Shortcut);
        Assert.Equal(new[] { "gallery" }, CommandCatalog.Get("gallery.first").ExecutionContexts);
        Assert.Equal(new[] { "gallery" }, CommandCatalog.Get("gallery.last").ExecutionContexts);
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
}
