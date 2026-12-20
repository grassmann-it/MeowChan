using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruResultViewerContractTests
{
    [Fact]
    public void MacWindowShortcutsFromTheFocusedPictureKeepTheSearchTabOpen() => WithMacBooru(async (host, view) =>
    {
        int[] tabs = view.SearchTabs.Ids.ToArray();
        BooruResultViewerWindow viewer = OpenViewer(host, view);
        GalleryViewer picture = Assert.Single(viewer.GetVisualDescendants().OfType<GalleryViewer>());
        Assert.Same(picture, viewer.FocusManager?.GetFocusedElement());
        await WaitForPicture(picture);

        List<GalleryFitMode> modes = [];
        picture.FitModeChanged += modes.Add;
        viewer.KeyPressQwerty(PhysicalKey.F7, RawInputModifiers.None);
        viewer.KeyPressQwerty(PhysicalKey.F8, RawInputModifiers.None);
        viewer.KeyPressQwerty(PhysicalKey.Digit0, RawInputModifiers.Meta);
        Assert.Equal(new[] { GalleryFitMode.Width, GalleryFitMode.Height, GalleryFitMode.Fit }, modes);

        viewer.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Assert.Equal("102", viewer.CurrentPostId);
        viewer.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        Assert.Equal("101", viewer.CurrentPostId);
        viewer.KeyPressQwerty(PhysicalKey.F11, RawInputModifiers.None);
        Assert.Equal(WindowState.FullScreen, viewer.WindowState);
        viewer.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Equal(WindowState.Normal, viewer.WindowState);
        Assert.True(viewer.IsVisible);
        viewer.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(viewer.IsVisible);
        await viewer.Cleanup;

        viewer = OpenViewer(host, view);
        picture = Assert.Single(viewer.GetVisualDescendants().OfType<GalleryViewer>());
        await WaitForPicture(picture);
        Assert.Same(picture, viewer.FocusManager?.GetFocusedElement());
        viewer.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.Meta);
        Assert.Equal(WindowState.Minimized, viewer.WindowState);
        Assert.Equal(WindowState.Normal, host.WindowState);
        Assert.Equal(tabs, view.SearchTabs.Ids);

        viewer.WindowState = WindowState.Normal;
        viewer.Activate();
        Assert.True(picture.Focus());
        viewer.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.Meta);
        Assert.False(viewer.IsVisible);
        Assert.DoesNotContain(viewer, host.OwnedWindows);
        Assert.True(host.IsVisible);
        Assert.Equal(tabs, view.SearchTabs.Ids);
        await viewer.Cleanup;

        static Task WaitForPicture(GalleryViewer picture) => BooruTestSupport.WaitAsync(
            () => picture.GetVisualDescendants().OfType<Image>()
                .Any(image => image.Name == "GalleryImage" && image.Source is Bitmap), "the viewer picture");
    });

    [Fact]
    public void MacWindowShortcutsFromTheRefocusedBooruTabTargetTheHostAndTab() => WithMacBooru(async (host, view) =>
    {
        int[] tabs = view.SearchTabs.Ids.ToArray();
        Assert.Equal(2, tabs.Length);
        BooruResultViewerWindow viewer = OpenViewer(host, view);
        TabItem tab = Assert.IsType<TabItem>(view.Tabs.SelectedItem);
        Assert.Equal(tabs[1], tab.Tag);
        FocusTab();
        host.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.Meta);
        Assert.Equal(WindowState.Minimized, host.WindowState);
        Assert.Equal(WindowState.Normal, viewer.WindowState);
        Assert.Equal(tabs, view.SearchTabs.Ids);

        host.WindowState = WindowState.Normal;
        FocusTab();
        host.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.Meta);
        Assert.Equal(tabs[0], Assert.Single(view.SearchTabs.Ids));
        Assert.Equal(tabs[0], view.SearchTabs.ActiveId);
        Assert.True(host.IsVisible);
        Assert.Equal(WindowState.Normal, host.WindowState);
        Assert.False(viewer.IsVisible);
        await viewer.Cleanup;

        void FocusTab()
        {
            host.Activate();
            Assert.True(tab.Focus());
            Assert.Same(tab, host.FocusManager?.GetFocusedElement());
            Assert.True(viewer.IsVisible);
        }
    });

    private static void WithMacBooru(Func<MainWindow, BooruWorkbenchView, Task> exercise) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: true);
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1,
            WorkspaceMode = "Advanced", Language = "en", ShowBooruTools = true
        }.SaveConfig(profile.Path);
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 2);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        session.BooruServices = harness.Services;
        await using MainWindow host = new(session) { Width = 1280, Height = 800, Classes = { MotionPolicy.OffClass } };
        host.Show();
        host.PlatformImpl!.Activated?.Invoke();
        await host.StartupTimingRestoreTask;

        ShortcutBindingsSection shortcuts = new ShortcutBindingsSection()
            .Set("gallery.fit-width", [ShortcutGesture.Parse("F7")])
            .Set("gallery.fit-height", [ShortcutGesture.Parse("F8")]);
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(shortcuts, ShortcutPlatform.MacOS);
        Assert.Empty(bindings.Issues);
        typeof(ShortcutService).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, bindings);

        Button booru = host.FindControl<Button>("BooruNavigationButton")!;
        await BooruTestSupport.WaitAsync(() => booru.IsEffectivelyEnabled, "the Booru navigation button");
        booru.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruPage page = Assert.IsType<BooruPage>(host.BooruPageForTests);
        await page.SearchTabsReady;
        BooruWorkbenchView view = page.View;
        Assert.True(view.TryShowQueryInNewTab("dog"));
        Assert.True(view.TryShowQueryInNewTab("cat"));
        await view.Model.Search.SubmitAsync();
        await BooruTestSupport.SettleAsync(view.Model.Search);
        host.UpdateLayout();
        await exercise(host, view);
    });

    private static BooruResultViewerWindow OpenViewer(MainWindow host, BooruWorkbenchView view)
    {
        Assert.True(view.OpenResultViewer("101"));
        BooruResultViewerWindow viewer = Assert.Single(host.OwnedWindows.OfType<BooruResultViewerWindow>());
        viewer.PlatformImpl!.Activated?.Invoke();
        return viewer;
    }

    [Fact]
    public void TheMacGalleryUsesPlainFLocallyAndKeepsMissionControlFree()
    {
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(null, ShortcutPlatform.MacOS);
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.F11 }, "window.fullscreen", "gallery"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.F, KeyModifiers = KeyModifiers.Control | KeyModifiers.Meta },
            "window.fullscreen", "gallery"));
        var plain = new KeyEventArgs { Key = Key.F };
        Assert.False(EffectiveShortcutBindings.IsMacSystemKey(Key.F, KeyModifiers.None));
        Assert.True(bindings.Matches(plain, "window.fullscreen", "gallery"));
        Assert.False(bindings.Matches(plain, "favorites.toggle", "gallery"));
        foreach (string context in new[] { "booru", CommandCatalog.BooruInlineGallery, CommandCatalog.BooruViewer })
        {
            Assert.False(bindings.Matches(plain, "window.fullscreen", context));
            Assert.False(bindings.Matches(plain, "favorites.toggle", context));
        }
        var missionControl = new KeyEventArgs { Key = Key.Up, KeyModifiers = KeyModifiers.Control };
        Assert.False(bindings.Matches(missionControl, "gallery.previous", "gallery"));
    }

    [Fact]
    public void PopoutPlacementRoundTripsThroughTheProfilePreferences()
    {
        Config config = new();
        var bounds = (new Size(864.5, 672), new PixelPoint(-128, 64));
        config.WriteBooruViewerBounds(bounds);
        string json = JsonSerializer.Serialize(config.Clone(), ConfigJsonContext.Default.Config);
        Config loaded = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.Equal(bounds, loaded.ReadBooruViewerBounds());
    }

    [Fact]
    public void SyntheticPreviewEntryRetainsThePostProviderIdentity()
    {
        BooruPostView post = BooruPostView.From(new BooruPost(
            new BooruPostId("fixture-provider", "42"),
            BooruFieldPresence.Media,
            Media: [new MeowChan.PluginSdk.BooruMediaVariant(BooruMediaRole.Preview,
                new Uri("https://cdn.example.test/preview/42.jpg"), "jpg", Width: 96, Height: 96)]));
        BooruResultRowView row = new(post, Preview: BooruPreviewState.Ready, PreviewBytes: BooruUiFixtures.Png(42));

        GalleryEntry entry = BooruResultViewerWindow.CreatePreviewEntry(row);

        Assert.Equal("fixture-provider", entry.Key.Thread.Source);
        Assert.Equal("preview", entry.Key.Thread.Board);
        Assert.Equal("42", entry.Key.Thread.Thread);
        Assert.Equal("booru-preview", entry.Key.Directory);
        Assert.Equal("42", entry.Asset.AssetId);
    }
}
