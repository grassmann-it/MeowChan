using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Interfaces;
using Xunit;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaToolbarLabelsTests
{
    [Fact]
    public void TheDisplayedSidebarIconsKeepTheirParentsAndBothLabelsFollowResize() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new InvalidOperationException("This test does not read the media library."));
        Window window = new() { Width = 950, Height = 700, Content = page };
        // The toolbar's layout is independent of transitions and their process-wide animation clock.
        window.Classes.Add(MotionPolicy.OffClass);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var tags = Assert.IsType<MediaToolbarLabels.SidebarContent>(page.BooruModeButton.Content);
            var media = Assert.IsType<MediaToolbarLabels.SidebarContent>(page.PanelToggleButton.Content);
            Control tagsIcon = Assert.IsAssignableFrom<Control>(Assert.IsType<Viewbox>(tags.Children[0]).Child);
            Control mediaIcon = Assert.IsType<Border>(Assert.IsType<Viewbox>(media.Children[0]).Child);
            var tagsLabel = Assert.Single(tags.Children.OfType<TextBlock>());
            var mediaLabel = Assert.Single(media.Children.OfType<TextBlock>());
            var tagsParent = tagsIcon.GetVisualParent();
            var mediaParent = mediaIcon.GetVisualParent();
            Assert.NotNull(tagsParent);
            Assert.NotNull(mediaParent);

            var group = Assert.IsType<SidebarToggleGroup>(page.BooruModeButton.Parent);
            Assert.Same(group, page.PanelToggleButton.Parent);
            Assert.True(page.ToolbarLabelNeeds[0] > page.ToolbarLabelNeeds[1]);
            foreach ((double width, bool showsLabels) in new[] { (950d, false), (1800d, true), (640d, false), (1800d, true) })
            {
                BooruReviewTestPlatform.Resize(window, width);
                Assert.Equal(showsLabels, page.SidebarLabelsShown);
                Assert.True(page.BooruModeButton.IsEffectivelyVisible);
                Assert.True(page.PanelToggleButton.IsEffectivelyVisible);
                Assert.Equal(page.ToolbarRow.Bounds.Width,
                    group.TranslatePoint(new Point(group.Bounds.Width, 0), page.ToolbarRow)!.Value.X, precision: 0);
                Assert.Equal(showsLabels, tagsLabel.IsVisible);
                Assert.Equal(showsLabels, mediaLabel.IsVisible);
                Assert.Same(tagsParent, tagsIcon.GetVisualParent());
                Assert.Same(mediaParent, mediaIcon.GetVisualParent());
            }

            double sidebarNeed = page.ToolbarLabelNeeds[0], filterNeed = page.ToolbarLabelNeeds[1];
            At(sidebarNeed - 1, tier: 1);
            At(sidebarNeed + 15, tier: 1);
            At(sidebarNeed + 16, tier: 0);
            At(filterNeed - 1, tier: 2);
            At(filterNeed + 15, tier: 2);
            At(filterNeed + 16, tier: 1);

            void At(double width, int tier)
            {
                page.ToolbarRow.Width = width;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Equal(tier, page.ToolbarLabelTier);
                Assert.Equal(tier < 1, page.SidebarLabelsShown);
                Assert.Equal(tier < 2, page.FilterLabelShown);
            }
        }
        finally
        {
            try { window.Close(); }
            finally { page.EndLifetime(); }
        }
    });

    [Fact]
    public void SidebarKeyboardKeepsBothSwitchesIndependentAndTheFocusRingVisible() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        using var lifetime = new WindowWithToolbars();
        SidebarToggleGroup group = new();
        ToggleButton first = new(), second = new();
        group.Children.Add(first);
        group.Children.Add(second);
        group.Describe(first, "Threads", "Threads");
        group.Describe(second, "Media sidebar", "Media sidebar");
        lifetime.Window.Content = group;
        lifetime.Show();

        Assert.InRange(second.Bounds.Left - first.Bounds.Right, -1, 0);
        Assert.Equal(0, first.CornerRadius.TopLeft);
        Assert.Equal(0, first.CornerRadius.TopRight);
        Assert.Equal(0, second.CornerRadius.TopLeft);
        Assert.Equal(0, second.CornerRadius.TopRight);
        Assert.True(first.Focus(NavigationMethod.Tab));
        Press(first, Key.Space);
        Assert.True(first.IsChecked);
        Assert.False(second.IsChecked);
        Press(first, Key.Right);
        Assert.True(first.IsFocused);
        lifetime.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        lifetime.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Assert.Same(second, lifetime.Window.FocusManager!.GetFocusedElement());
        Assert.Contains(":focus-visible", second.Classes);
        Assert.NotNull(second.FocusAdorner);
        Press(second, Key.Enter);
        Assert.True(first.IsChecked);
        Assert.True(second.IsChecked);
        string state = Texts.T("window.fullscreen.on");
        Assert.Equal("Media sidebar: " + state, AutomationProperties.GetName(second));
        Assert.EndsWith(state, Assert.IsType<string>(ToolTip.GetTip(second)));
        Press(second, Key.Left);
        Assert.True(second.IsFocused);
        lifetime.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
        lifetime.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(first.IsFocused);
        Press(first, Key.Enter);
        Assert.False(first.IsChecked);
        Assert.True(second.IsChecked);

        static void Press(Control control, Key key)
        {
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
        }
    });

    [Fact]
    public void CheckedToolbarBackgroundAndForegroundRenderWithEnoughContrastInEveryTheme() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var lifetime = new WindowWithToolbars();
        SidebarToggleGroup group = new();
        Border icon = Assert.IsType<Border>(MeowChan.Desktop.Commands.CommandBindings.NamedIcon("panel-right"));
        TextBlock label = new() { Text = "Media" };
        ToggleButton segment = new() { IsChecked = true, Content = new StackPanel { Children = { icon, label } } };
        group.Children.Add(segment);
        lifetime.Window.Content = group;
        lifetime.Show();

        var host = new ThemeRuntimeHost(lifetime.Window.Resources, ThemePaletteTests.Base(ThemeTokenTheme.Dark), ThemePaletteTests.Base(ThemeTokenTheme.Light));
        foreach (ThemeTokenTheme theme in Enum.GetValues<ThemeTokenTheme>())
        {
            lifetime.Window.RequestedThemeVariant = ThemeRuntime.Variant(theme);
            foreach (ThemeAccentPreset preset in ThemeAccentPresets.All)
            {
                var overrides = new ThemeConfiguratorModel(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
                overrides.ApplyPreset(preset);
                ThemePalette palette = ThemeCustomization.Preview(ThemePaletteTests.Base(theme), overrides.Draft.ColorsFor(theme)).Palette;
                host.Use(palette);
                Dispatcher.UIThread.RunJobs();
                lifetime.Window.UpdateLayout();
                ContentPresenter presenter = Assert.Single(segment.GetVisualDescendants().OfType<ContentPresenter>());
                Color surface = Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color;
                Assert.Equal(palette.Colors["Workspace.ToolbarToggleSurface"], surface);
                Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.BorderBrush).Color);
                var segmentState = (IPseudoClasses)segment.Classes;
                segmentState.Set(":pointerover", true);
                Assert.Equal(palette.Colors["Workspace.Accent"], Assert.IsAssignableFrom<ISolidColorBrush>(presenter.BorderBrush).Color);
                segmentState.Set(":pointerover", false);
                Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.BorderBrush).Color);
                Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(label.Foreground).Color);
                Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(icon.Background).Color);
                Assert.True(ContrastRules.Contrast("#FFFFFF", ThemePalette.Hex(surface)) >= 4.5);
            }
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FreshReaderWindowSidebarTogglesHaveNoBorderAtRestAndShowBorderOnlyOnHoverOrKeyboardFocus(bool light) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeVariant theme = light ? ThemeVariant.Light : ThemeVariant.Dark;
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            page.IsReadable = true;
            page.ReaderLargeThreadListShownPreference = true;
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config
            {
                ReaderMediaSidebar = true,
                ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                ReaderMediaSidebarSide = Config.ReaderMediaSidebarSideRight
            }));

            ResourceId threadId = new("4chan", "an", "5179475");
            ArchivedThreadView view = new(
                new ArchiveThreadSummary(threadId, "https://boards.4chan.org/an/thread/5179475", "Toggle border test", "",
                    ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 1, 0),
                [new CapturedPost("5179475", 0, PostFieldPresence.All, Html: "OP body", Author: "anon")],
                decimalPostOrder: true);

            ContentControl host = new();
            Window window = new()
            {
                Content = new Grid { Children = { page, host } },
                Width = 1920,
                Height = 1080,
                RequestedThemeVariant = theme,
                Classes = { MotionPolicy.OffClass }
            };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.LoadThreadAsync(view.Summary.Id, true, view);
                await page.MediaLoadTask;
                page.HostLargeReader(host, () => page.IsVisible = false, () => page.SetReaderScope([threadId]));
                ContextGestures.Settle(window);

                ToggleButton threadsToggle = page.FindControl<ToggleButton>("ArchiveThreadListToggle")!;
                ToggleButton mediaToggle = page.FindControl<ToggleButton>("ReaderMediaSidebarToggle")!;

                static ContentPresenter Presenter(ToggleButton toggle) => Assert.Single(
                    toggle.GetVisualDescendants().OfType<ContentPresenter>(),
                    part => part.Name == "PART_ContentPresenter");
                static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
                Color Token(string key) => ColorOf(Assert.IsAssignableFrom<IBrush>(window.FindResource(theme, key)));

                // Fresh window, no hover, no keyboard focus: both active toggles keep their filled surface with NO outer border.
                foreach (ToggleButton toggle in new[] { threadsToggle, mediaToggle })
                {
                    Assert.True(toggle.IsEffectivelyVisible);
                    Assert.True(toggle.IsChecked);
                    Assert.False(toggle.IsPointerOver);
                    Assert.DoesNotContain(":focus-visible", toggle.Classes);

                    ContentPresenter presenter = Presenter(toggle);
                    Assert.Equal(Token("Workspace.ToolbarToggleSurface"), ColorOf(presenter.Background));
                    Assert.Equal(Colors.Transparent, ColorOf(presenter.BorderBrush));
                    Assert.Equal(Token("Workspace.ToolbarToggleForeground"), ColorOf(presenter.Foreground));

                    // Hover reveals the accent border; leaving hover removes it again.
                    var state = (IPseudoClasses)toggle.Classes;
                    state.Set(":pointerover", true);
                    Assert.Equal(Token("Workspace.Accent"), ColorOf(presenter.BorderBrush));
                    state.Set(":pointerover", false);
                    Assert.Equal(Colors.Transparent, ColorOf(presenter.BorderBrush));
                }

                // Unchecked at rest also has no outer border; hover adds ControlBorder.
                mediaToggle.IsChecked = false;
                ContextGestures.Settle(window);
                ContentPresenter uncheckedPresenter = Presenter(mediaToggle);
                Assert.Equal(Colors.Transparent, ColorOf(uncheckedPresenter.Background));
                Assert.Equal(Colors.Transparent, ColorOf(uncheckedPresenter.BorderBrush));
                var mediaState = (IPseudoClasses)mediaToggle.Classes;
                mediaState.Set(":pointerover", true);
                Assert.Equal(Token("Workspace.ControlBorder"), ColorOf(uncheckedPresenter.BorderBrush));
                mediaState.Set(":pointerover", false);
                Assert.Equal(Colors.Transparent, ColorOf(uncheckedPresenter.BorderBrush));

                // Keyboard focus shows the shared FocusAdorner (:focus-visible) without mutating the resting presenter border.
                Assert.True(threadsToggle.Focus(NavigationMethod.Tab));
                ContextGestures.Settle(window);
                Assert.Contains(":focus-visible", threadsToggle.Classes);
                Assert.NotNull(threadsToggle.FocusAdorner);
                Assert.Equal(Colors.Transparent, ColorOf(Presenter(threadsToggle).BorderBrush));

                // Other audited toggles (media-control, find-option) also omit resting borders when checked.
                ToggleButton mediaControl = new() { Classes = { "media-control" }, IsChecked = true };
                ((Grid)window.Content!).Children.Add(mediaControl);
                page.FindControl<StackPanel>("ReaderToolsRow")!.IsVisible = true;
                page.FindControl<StackPanel>("ReaderFindBar")!.IsVisible = true;
                ToggleButton findOption = page.FindControl<ToggleButton>("ReaderFindMatchCase")!;
                findOption.IsChecked = true;
                findOption.ApplyTemplate();
                ContextGestures.Settle(window);
                Assert.Equal(Colors.Transparent, ColorOf(Presenter(mediaControl).BorderBrush));
                ((IPseudoClasses)mediaControl.Classes).Set(":pointerover", true);
                Assert.Equal(Token("Workspace.Accent"), ColorOf(Presenter(mediaControl).BorderBrush));
                Assert.Equal(Colors.Transparent, ColorOf(Presenter(findOption).BorderBrush));
                ((IPseudoClasses)findOption.Classes).Set(":pointerover", true);
                Assert.Equal(Token("Workspace.Accent"), ColorOf(Presenter(findOption).BorderBrush));
            }
            finally
            {
                if (host.Content is Control hosted)
                {
                    host.Content = null;
                    page.AttachReader(hosted);
                }
                window.Content = null;
                window.Close();
                page.EndLifetime();
            }
        });

    private sealed class WindowWithToolbars : IDisposable
    {
        internal Window Window { get; } = new() { Width = 640, Height = 480, Classes = { MotionPolicy.OffClass } };

        internal void Show()
        {
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose() => Window.Close();
    }

    [Fact]
    public void TheSidebarWordsAreShortAndLocalizedInEnglishAndGerman()
    {
        Texts.Initialize();
        try
        {
            Texts.SetLanguage("en");
            Assert.Equal("Tags", Texts.T("media.toolbar.tagsLabel"));
            Assert.Equal("Media", Texts.T("media.toolbar.mediaLabel"));
            Texts.SetLanguage("de");
            Assert.Equal("Tags", Texts.T("media.toolbar.tagsLabel"));
            Assert.Equal("Medien", Texts.T("media.toolbar.mediaLabel"));
        }
        finally { Texts.SetLanguage("en"); }
    }
}
