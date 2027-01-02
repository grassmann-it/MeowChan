using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Testing;

namespace MeowChan.DesktopTests;

// Focus mode settings, localizations and layout. The headless window exercises the floating header's pointer and activation route.
[Collection("Localization")]
public sealed class MediaFocusFullscreenTests : IDisposable
{
    public MediaFocusFullscreenTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));

    private const string Chrome = "Desktop/Shell/MainWindow.MediaFocusChrome.cs";
    private static readonly string[] CaptionButtonNames = ["WindowMinimizeButton", "WindowMaximizeButton", "WindowCloseButton"];

    private sealed class Profile : IDisposable
    {
        public string Path { get; } = TemporaryWorkspacePaths.CreateDirectory("meowchan-focus-chrome-");
        public void Dispose() => Directory.Delete(Path, true);
    }

    // ---- the setting ----

    [Fact]
    public void TheHeaderIsHiddenInFocusModeByDefaultAndTheChoiceRoundTripsThroughTheProfileAndEveryCopy()
    {
        using Profile profile = new();
        Config config = Config.LoadConfig(profile.Path);
        Assert.True(config.MediaFocusHidesHeader);
        Assert.True(new Config().Clone().MediaFocusHidesHeader);
        config.MediaFocusHidesHeader = false;
        config.SaveConfig(profile.Path);
        Config loaded = Config.LoadConfig(profile.Path);
        Assert.False(loaded.MediaFocusHidesHeader);
        Assert.False(loaded.Clone().MediaFocusHidesHeader);
        Config copy = new();
        copy.CopyFrom(loaded);
        Assert.False(copy.MediaFocusHidesHeader);
        Config settings = new();
        settings.CopySettingsFieldsFrom(loaded);
        Assert.False(settings.MediaFocusHidesHeader);
        Assert.False(SettingsTransfer.CreatePortableSnapshot(loaded).MediaFocusHidesHeader);
        Assert.True(SettingsTransfer.CreatePortableSnapshot(new Config()).MediaFocusHidesHeader);
    }

    [Fact]
    public void AMalformedSavedValueFallsBackToOnWithoutDiscardingTheOtherSettings()
    {
        using Profile profile = new();
        File.WriteAllText(Path.Combine(profile.Path, "settings.json"), "{\"RecheckTimer\":120,\"MediaFocusHidesHeader\":[]}");
        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(120, loaded.RecheckTimer);
        Assert.True(loaded.MediaFocusHidesHeader);
    }

    [Theory]
    [InlineData("{}", 600)]
    [InlineData("{\"FullscreenHeaderHideDelayMs\":null}", 600)]
    [InlineData("{\"FullscreenHeaderHideDelayMs\":[]}", 600)]
    [InlineData("{\"FullscreenHeaderHideDelayMs\":0}", 100)]
    [InlineData("{\"FullscreenHeaderHideDelayMs\":1200}", 1200)]
    [InlineData("{\"FullscreenHeaderHideDelayMs\":4000}", 3000)]
    public void FullscreenHeaderDelayLoadsAndRoundTrips(string json, int expected)
    {
        Config config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        using Profile profile = new();
        config.DownloadPath = Path.Combine(profile.Path, "Downloads");
        config.SaveConfig(profile.Path);
        Config loaded = Config.LoadConfig(profile.Path);
        Config fullCopy = new();
        fullCopy.CopyFrom(loaded);
        Config settingsCopy = new();
        settingsCopy.CopySettingsFieldsFrom(fullCopy);
        Assert.Null(loaded.LoadWarning);
        foreach (Config candidate in new[] { config, loaded, fullCopy, settingsCopy, loaded.Clone(), SettingsTransfer.CreatePortableSnapshot(loaded) })
            Assert.Equal(expected, candidate.FullscreenHeaderHideDelayMs);
    }

    [Fact]
    public void TheSettingIsASwitchOfTheReadingAndMediaGroupWithAHelpTextAndAResetAndAnAlias()
    {
        XDocument markup = XDocument.Load(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "../..", "Desktop/Views/Settings/SettingsEditor.axaml")));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement input = Assert.Single(markup.Descendants(), element => (string?)element.Attribute(x + "Name") == "MediaFocusHidesHeaderInput");
        Assert.Equal("ToggleSwitch", input.Name.LocalName);
        Assert.Equal("{Binding MediaFocusHidesHeader, Mode=TwoWay}", (string?)input.Attribute("IsChecked"));
        Assert.Contains("MediaFocusHidesHeaderHint", (string?)input.Attributes().Single(a => a.Name.LocalName == "AutomationProperties.HelpText").Value);
        XElement group = Assert.Single(markup.Descendants(), element => (string?)element.Attribute(x + "Name") == "SettingsReadingMediaGroup");
        Assert.Contains(input.Ancestors(), ancestor => ReferenceEquals(ancestor, group));
        Assert.Contains("Flag(MediaFocusHidesHeaderInput, () => MediaFocusHidesHeader, value => MediaFocusHidesHeader = value, config => config.MediaFocusHidesHeader),",
            Source("Desktop/Views/Settings/SettingsEditor.RowMenu.cs"));
        Assert.Contains("[\"MediaFocusHidesHeader\"] =", Source("Desktop/Views/Settings/SettingsSearchAliases.cs"));
        string viewer = Source("Desktop/Views/Settings/SettingsEditor.Viewer.cs");
        Assert.Contains("MediaFocusHidesHeader = config.MediaFocusHidesHeader;", viewer);       // start, discard, reset
        Assert.Contains("candidate.MediaFocusHidesHeader = MediaFocusHidesHeader;", viewer);     // save
    }

    // ---- texts ----

    public static IEnumerable<object[]> Languages() => new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).Select(code => new object[] { code });

    [Theory]
    [MemberData(nameof(Languages))]
    public void EveryLanguageTranslatesTheNewFocusAndSortTexts(string language)
    {
        Texts.SetLanguage(language);
        foreach (string key in new[] { "media.focus.headerStrip", "settings.mediaFocusHidesHeader", "settings.mediaFocusHidesHeaderHint", "media.sort" })
            Assert.False(string.IsNullOrWhiteSpace(Texts.T(key)) || Texts.T(key) == key, language + ": " + key);
        // The hint names the way back, like the exit button's tooltip does.
        Assert.Contains("Esc", Texts.T("settings.mediaFocusHidesHeaderHint").Replace("Échap", "Esc"));
        Assert.Contains(Texts.T("media.focus.exit"), Texts.T("settings.mediaFocusHidesHeaderHint")); // it quotes the button's label
        // The label is one short word (it sits next to a combo box in the toolbar row).
        Assert.True(Texts.T("media.sort").Length <= 14, language + ": " + Texts.T("media.sort"));
        if (language != "en")
        {
            Texts.SetLanguage("en");
            string[] english = new[] { "media.focus.headerStrip", "settings.mediaFocusHidesHeader", "settings.mediaFocusHidesHeaderHint", "media.sort" }.Select(key => Texts.T(key)).ToArray();
            Texts.SetLanguage(language);
            string[] own = new[] { "media.focus.headerStrip", "settings.mediaFocusHidesHeader", "settings.mediaFocusHidesHeaderHint", "media.sort" }.Select(key => Texts.T(key)).ToArray();
            for (int index = 0; index < english.Length; index++) Assert.NotEqual(english[index], own[index]);
        }
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void EveryLanguageTranslatesTheFullscreenHeaderDelay(string language)
    {
        Texts.SetLanguage("en");
        string englishLabel = Texts.T("settings.fullscreenHeaderHideDelay");
        string englishHint = Texts.T("settings.fullscreenHeaderHideDelayHint", 600, 100, 3000);
        Texts.SetLanguage(language);
        string label = Texts.T("settings.fullscreenHeaderHideDelay");
        string hint = Texts.T("settings.fullscreenHeaderHideDelayHint", 600, 100, 3000);
        Assert.NotEqual("settings.fullscreenHeaderHideDelay", label);
        Assert.Contains("600", hint);
        Assert.Contains("100", hint);
        Assert.Contains("3000", hint);
        if (language != "en")
        {
            Assert.NotEqual(englishLabel, label);
            Assert.NotEqual(englishHint, hint);
        }
    }

    [Fact]
    public void TheSortLabelIsSortInEnglishAndSortierungInGerman()
    {
        Assert.Equal("Sort", Texts.T("media.sort"));
        Texts.SetLanguage("de");
        Assert.Equal("Sortierung", Texts.T("media.sort"));
    }

    // ---- the label of the order box ----

    // UX review 17.11.2026: the "Sort" label is a muted prefix inside the closed box (PrefixedComboBox), not a separate text in front of it.
    [Fact]
    public void TheOrderBoxShowsAMutedSortPrefixAndAnActionableAccessibleName()
    {
        string toolbar = Source("Desktop/Views/Media/MediaPage.Toolbar.cs"), sorting = Source("Desktop/Views/Media/MediaPage.Sorting.cs"),
            page = Source("Desktop/Views/Media/MediaPage.cs"), box = Source("Desktop/Controls/PrefixedComboBox.cs");
        Assert.Contains("{ _sort, _sortDirection, _shuffle }", toolbar);
        Assert.Contains("private readonly PrefixedComboBox _sort = new() { Name = \"MediaSort\"", page);
        Assert.Contains("_sort.Prefix = Texts.T(\"media.sort\");", sorting);
        Assert.Contains("AutomationProperties.SetName(_sort, Texts.T(\"media.sort.by\"));", sorting);
        Assert.DoesNotContain("MediaSortLabel", sorting + toolbar + page);
        // The prefix goes with the Compact stage (N6) and whenever the row has no room for it; it is muted and not read twice by a screen reader.
        Assert.Contains("if (!Fits()) ApplySortPrefix(false, _toolbarLevel);", toolbar);
        Assert.Contains("ApplySortPrefix(MediaToolbarLayout.ShowsSortLabel(_toolbarLevel), _toolbarLevel);", toolbar);
        Assert.Contains("_sort.ShowsPrefix = show;", toolbar);
        Assert.Contains("PrefixedComboBox.MinWidthFor(MediaToolbarLayout.SortMin(level), show, _sort.PrefixRoom)", toolbar);
        Assert.Contains("new DynamicResourceExtension(\"Workspace.Muted\")", box);
        Assert.Contains("AutomationProperties.SetAccessibilityView(_prefix, AccessibilityView.Raw);", box);
        Assert.Contains("SelectionBoxItemTemplate = new FuncDataTemplate<object?>", box); // the closed box only; the list shows the values
        // The name is set in one place (on every language change), not twice.
        Assert.DoesNotContain("AutomationProperties.SetName(_sort, Texts.T(\"media.sort\"));", page);
    }

    // ---- what the page hides ----

    [Fact]
    public void FocusModeHidesPageActionsKeepsTheCountsAndTellsTheShell() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page) =>
    {
        page.ApplyLayout(page.PageLayout with { StatusLine = true }, save: false);
        PageHeader titleBar = InMedia<PageHeader>(page, "MediaTitleBar");
        TextBlock heading = InMedia<TextBlock>(page, "MediaAccessibleHeading");
        TextBlock context = InMedia<TextBlock>(page, "MediaHeaderContext");
        Button managed = InMedia<Button>(page, "MediaMore");
        TextBlock counts = InMedia<TextBlock>(page, "MediaStatus"), focusText = InMedia<TextBlock>(page, "MediaFocusText");
        // The header row (search, order, view tools, page menu) is the tool row the mode hides; the chip group shows only with chips.
        Control tools = page.ToolbarRow, status = InMedia<Control>(page, "MediaHeaderStatus");
        var selected = Assert.Single(page.SelectedTiles);
        // The first selection mounts the row and applies its visibility on separate dispatcher turns.
        await BooruTestSupport.WaitAsync(() => page.GetVisualDescendants().OfType<Control>()
            .Any(c => c.Name == "MediaSelectionRow" && c.IsEffectivelyVisible), "the first Media selection row");
        Control selection = InMedia<Control>(page, "MediaSelectionRow");
        Assert.Equal(selected, Assert.Single(page.SelectedTiles));
        page.Grid.SelectedIndex = -1;
        window.UpdateLayout();
        const string expectedCounts = "1 medium in 1 thread";
        Assert.True(status.IsEffectivelyVisible && counts.IsEffectivelyVisible && counts.Bounds.Width > 0);
        Assert.StartsWith(expectedCounts, counts.Text!);
        Assert.False(context.IsEffectivelyVisible);
        page.ApplyLayout(page.PageLayout with { StatusLine = false }, save: false);
        window.UpdateLayout();
        Assert.False(status.IsEffectivelyVisible);
        Assert.True(context.IsEffectivelyVisible);
        Assert.Equal(Texts.Count("media.count.media", 1), context.Text);
        page.ApplyLayout(page.PageLayout with { StatusLine = true }, save: false);
        page.Grid.SelectedIndex = 0;
        var changes = new List<bool>();
        page.FocusModeChanged += on =>
        {
            Assert.Equal(on, page.IsFocusMode);
            changes.Add(on);
        };

        AssertPage(focused: false);
        Assert.True(managed.Focus(NavigationMethod.Tab));

        page.SetFocusMode(true);
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return page.Grid.ContainerFromIndex(0) is Control tile
                && ReferenceEquals(tile, window.FocusManager?.GetFocusedElement());
        }, "focus to move from the hidden header to the selected media tile");
        AssertPage(focused: true);
        Assert.True(focusText.IsEffectivelyVisible && focusText.Bounds.Width > 0 && focusText.Bounds.Height > 0);
        Assert.StartsWith("Focus · " + expectedCounts, focusText.Text!);
        Assert.Equal("Focus · " + counts.Text, focusText.Text);
        Assert.Equal(counts.Text, ToolTip.GetTip(focusText));
        Assert.False(managed.Focus(NavigationMethod.Tab));

        Assert.True(Press(page.Grid, Key.Escape));
        AssertPage(focused: false);
        Assert.True(managed.Focus(NavigationMethod.Tab));
        Assert.Equal(new[] { true, false }, changes);
        page.Grid.SelectedIndex = -1;
        window.UpdateLayout();
        Assert.True(status.IsEffectivelyVisible && counts.IsEffectivelyVisible && counts.Bounds.Width > 0);
        Assert.StartsWith(expectedCounts, counts.Text!);

        void AssertPage(bool focused)
        {
            Assert.Equal(!focused, titleBar.IsEffectivelyVisible);
            Assert.False(context.IsEffectivelyVisible);
            Assert.Equal(Texts.T("nav.media"), AutomationProperties.GetName(heading));
            Assert.Equal(1, AutomationProperties.GetHeadingLevel(heading));
            Assert.True(heading.IsEffectivelyVisible);
            Assert.Equal(0, heading.Bounds.Height);
            Assert.Equal(!focused, managed.IsEffectivelyVisible);
            Assert.Equal(!focused, tools.IsEffectivelyVisible);
            // Selection actions replace the status line until the selection is cleared.
            Assert.False(counts.IsEffectivelyVisible);
            if (focused) Assert.False(status.IsEffectivelyVisible);
            Assert.Equal(focused, page.FocusRow.IsEffectivelyVisible);
            Assert.True(page.Grid.IsEffectivelyVisible && selection.IsEffectivelyVisible);
            Assert.Equal(selected, Assert.Single(page.SelectedTiles));
        }
    });

    // ---- what the shell hides ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MediaFocusHonorsTheHeaderSettingAndBothModesHideTheFooter(bool hideHeaderInMediaFocus) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Profile profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1,
            MediaFocusHidesHeader = hideHeaderInMediaFocus
        }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(Exercise());

        async Task<bool> Exercise()
        {
            await using DesktopSessionHost session = new(profile.Path, Array.Empty<IImageBoard>(),
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
            window.FindControl<Button>("MediaNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(MainWindow.WorkspacePage.Media, window.SelectedPage);
            MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
            await page.BuildTask;
            // A filtered view retains the Media toolbar even in an empty library.
            Assert.Null(page.AddFilterTerm(MediaFilterTerm.Type(MediaLibraryKindFilter.Image)));
            await page.PresentTask;
            Border header = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
            PageHeader titleBar = InMedia<PageHeader>(page, "MediaTitleBar");
            Button managed = InMedia<Button>(page, "MediaMore");
            AssertFooter(window, visible: true);
            Assert.True(header.IsEffectivelyVisible);

            // Window fullscreen alone does not hide the Media page's own title or action.
            Assert.True(Press(window, Key.F11));
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            Assert.True(titleBar.IsEffectivelyVisible && managed.IsEffectivelyVisible);
            Assert.False(page.IsFocusMode);
            Assert.True(Press(window, Key.F11));
            Assert.Equal(WindowState.Normal, window.WindowState);
            Assert.Empty(page.Grid.Items);
            Assert.True(managed.Focus(NavigationMethod.Tab));
            page.SetFocusMode(true);
            Assert.True(page.IsFocusMode);
            AssertFooter(window, visible: false);
            Assert.Equal(!hideHeaderInMediaFocus, header.IsEffectivelyVisible);
            Assert.False(titleBar.IsEffectivelyVisible || managed.IsEffectivelyVisible);
            Assert.Same(page.FocusExitButton, window.FocusManager!.GetFocusedElement());
            window.UpdateLayout();
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
            Assert.True(page.FocusFiltersButton.IsEffectivelyVisible);
            Assert.Same(page.FocusFiltersButton, window.FocusManager.GetFocusedElement());

            Assert.True(Press(window, Key.F11));
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            AssertFooter(window, visible: false);
            Assert.False(header.IsEffectivelyVisible);
            Assert.True(Press(window, Key.F11));
            Assert.Equal(WindowState.Normal, window.WindowState);
            AssertFooter(window, visible: false);
            Assert.Equal(!hideHeaderInMediaFocus, header.IsEffectivelyVisible);
            Assert.False(titleBar.IsEffectivelyVisible || managed.IsEffectivelyVisible);

            Assert.True(page.FocusExitButton.Focus(NavigationMethod.Tab));
            Assert.True(Press(page.FocusExitButton, Key.Escape));
            AssertFooter(window, visible: true);
            Assert.True(header.IsEffectivelyVisible);
            Assert.True(titleBar.IsEffectivelyVisible && managed.IsEffectivelyVisible);
            Assert.True(Assert.IsAssignableFrom<Control>(window.FocusManager.GetFocusedElement()).IsEffectivelyVisible);
            return true;
        }
    });

    [Fact]
    public void TheHeaderFloatsOverThePageBehindAHoverStripSoTheWindowControlsStayReachable() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Profile profile = new();
        new Config { DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1 }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(Exercise());

        async Task<bool> Exercise()
        {
            await using DesktopSessionHost session = new(profile.Path, Array.Empty<MeowChan.Interfaces.IImageBoard>(),
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Width = 1000, Height = 700, Classes = { MotionPolicy.OffClass } };
            const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            // Model the focus-mode notification on Media without waiting for the session startup gate.
            typeof(MainWindow).GetField("_selectedPage", privateInstance)!.SetValue(window, MainWindow.WorkspacePage.Media);
            typeof(MainWindow).GetField("_mediaFocusActive", privateInstance)!.SetValue(window, true);
            typeof(MainWindow).GetMethod("UpdateMediaFocusChrome", privateInstance)!.Invoke(window, null);
            Dispatcher.UIThread.RunJobs();
            Border strip = window.FindControl<Border>("MediaFocusHeaderStrip")!;
            Border frame = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
            Grid root = window.FindControl<Grid>("WorkspaceRoot")!;
            Assert.True(window.IsActive && window.MediaFocusHeaderHidden);
            AssertFooter(window, visible: false);
            Assert.True(strip.IsVisible);
            Assert.Equal(6, strip.Bounds.Height);
            Assert.Equal(new GridLength(0), root.RowDefinitions[0].Height);
            Assert.False(frame.IsVisible);

            Point edge = strip.TranslatePoint(new Point(strip.Bounds.Width / 2, strip.Bounds.Height / 2), window)!.Value;
            window.MouseMove(edge);
            Assert.True(window.MediaFocusHeaderRevealed);
            Assert.True(frame.IsVisible);
            Assert.False(strip.IsVisible);
            Panel host = window.FindControl<Panel>("WorkspaceTitleBarHost")!;
            Assert.Equal(2, Grid.GetRowSpan(host));
            Assert.Equal(WorkspaceMetrics.TitleBarHeight, host.Height);

            window.PlatformImpl.Deactivated?.Invoke();
            Assert.False(window.IsActive);
            Assert.True(frame.IsVisible);
            await BooruTestSupport.WaitAsync(() => !frame.IsVisible, "the media focus header to hide after deactivation");
            Assert.False(window.MediaFocusHeaderRevealed);
            Assert.False(frame.IsVisible);
            Assert.True(strip.IsVisible);
            window.WindowState = WindowState.FullScreen;
            window.WindowState = WindowState.Normal;
            AssertFooter(window, visible: false);
            typeof(MainWindow).GetField("_mediaFocusActive", privateInstance)!.SetValue(window, false);
            typeof(MainWindow).GetMethod("UpdateMediaFocusChrome", privateInstance)!.Invoke(window, null);
            AssertFooter(window, visible: true);
            return true;
        }
    });

    [Fact]
    public void LeavingTheModeThePageOrTheSettingReappliesTheChromeAndFullscreenUsesTheSameTitleBar()
    {
        string media = Source("Desktop/Shell/MainWindow.Media.cs"), navigation = Source("Desktop/Shell/MainWindow.Navigation.cs"),
            presentation = Source("Desktop/Shell/MainWindow.Presentation.cs"), gallery = Source("Desktop/Shell/MainWindow.Gallery.cs");
        Assert.Contains("_mediaPage.FocusModeChanged += on => { _mediaFocusActive = on; UpdateMediaFocusChrome(); };", media);
        // Only remembering the page is conditional. Chrome must update on every page change.
        Assert.Matches(@"(?m)^        _selectedPage = page;\r?\n(?:        (?:_mediaWorkspaceSelected = page == WorkspacePage\.Media|if \(rememberPage\) RememberLastWorkspacePage\(page\)|\w+\(\));\r?\n)*        UpdateMediaFocusChrome\(\);", navigation);
        // A saved setting applies to a mode that is already on.
        Assert.Contains("UpdateMediaFocusChrome();", presentation);
        // A gallery covering Media recomputes media focus. Window fullscreen controls the shared title bar independently.
        Assert.Contains("UpdateMediaFocusChrome();", gallery);
        Assert.DoesNotContain("WorkspaceTitleBarFrame", gallery);
        Assert.Contains("_mediaFocusHeaderHidden || WindowState == WindowState.FullScreen", Source(Chrome));
    }

    [Theory]
    [InlineData(0, 25, 1, 65)]
    [InlineData(0, 50, 2, 65)]
    [InlineData(-2160, -2084, 2, 78)]
    [InlineData(1080, 1116, 1.5, 64)]
    [InlineData(1080, 1080, 1, 0)]
    [InlineData(0, -1, 1, 0)]
    public void FullscreenMenuInsetAddsOneCaptionInDipsOnlyBelowAReservedMenu(int top, int workTop, double scale, double expected)
    {
        PixelRect bounds = new(0, top, 1920, 1080);
        PixelRect work = new(0, workTop, 1920, 970);
        Assert.Equal(expected, MainWindow.FullscreenMenuInset(bounds, work, scale));
    }

    [Fact]
    public void FullscreenHeaderStaysReachableAndHidesWhenHoverFocusAndMenusEnd() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Profile profile = new();
        new Config { DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1 }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, Array.Empty<IImageBoard>(),
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session);
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        TextBox content = window.FindControl<TextBox>("UrlInput")!;
        Border strip = window.FindControl<Border>("MediaFocusHeaderStrip")!;
        Border frame = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
        Button fullscreen = window.FindControl<Button>("FullscreenButton")!;
        Button theme = window.FindControl<Button>("ThemeToggleButton")!;
        Control[] targets =
        [
            window.FindControl<Button>("BrandAboutButton")!,
            window.FindControl<MenuItem>("WorkspaceMenuItem")!,
            fullscreen
        ];
        window.UpdateLayout();
        Point fullscreenCenter = Center(fullscreen);
        window.MouseMove(fullscreenCenter);
        window.MouseDown(fullscreenCenter, MouseButton.Left);
        Assert.Same(fullscreen, window.FocusManager!.GetFocusedElement());
        window.MouseUp(fullscreenCenter, MouseButton.Left);
        window.UpdateLayout();
        Assert.Equal(WindowState.FullScreen, window.WindowState);
        Assert.False(frame.IsVisible);
        Assert.True(strip.IsVisible);
        Assert.False(frame.IsKeyboardFocusWithin);
        Assert.True(content.Focus());

        List<bool> visibility = [];
        frame.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty) visibility.Add(frame.IsVisible);
        };
        Point edge = strip.TranslatePoint(new Point(strip.Bounds.Width / 3, 0), window)!.Value;
        Point page = new(120, 110);
        int delay = session.Config.FullscreenHeaderHideDelayMs;
        window.MouseMove(page);
        window.MouseMove(edge);
        window.UpdateLayout();
        Assert.Equal(new[] { true }, visibility);
        Assert.Same(content, window.FocusManager!.GetFocusedElement());

        foreach (Control target in targets)
        {
            window.MouseMove(edge);
            window.UpdateLayout();
            window.MouseMove(Center(target));
            Assert.True(target.IsPointerOver && target.IsEffectivelyEnabled && target.IsEffectivelyVisible, target.Name);
        }

        window.MouseMove(page);
        Assert.True(frame.IsVisible);
        window.MouseMove(edge);
        await Task.Delay(delay + 50, BooruComponentDispatcher.Cancellation);
        Assert.Equal(new[] { true }, visibility);

        var departure = System.Diagnostics.Stopwatch.StartNew();
        window.MouseMove(page);
        Assert.True(frame.IsVisible);
        await BooruTestSupport.WaitAsync(() => !frame.IsVisible, "the fullscreen header to hide after the pointer leaves");
        Assert.True(departure.ElapsedMilliseconds >= delay - 20);
        Assert.Equal(new[] { true, false }, visibility);

        Assert.True(Press(content, Key.F10));
        Assert.Same(targets[0], window.FocusManager.GetFocusedElement());
        await Task.Delay(delay + 50, BooruComponentDispatcher.Cancellation);
        Assert.Equal(new[] { true, false, true }, visibility);
        Assert.True(Press(targets[0], Key.F10));
        Assert.Same(content, window.FocusManager.GetFocusedElement());
        await BooruTestSupport.WaitAsync(() => !frame.IsVisible, "the fullscreen header to hide after focus leaves");
        Assert.Equal(new[] { true, false, true, false }, visibility);

        foreach (bool alreadyFocused in new[] { false, true })
        {
            window.MouseMove(edge);
            window.UpdateLayout();
            if (alreadyFocused) Assert.True(theme.Focus(NavigationMethod.Tab));
            Point themeCenter = Center(theme);
            window.MouseMove(themeCenter);
            window.MouseDown(themeCenter, MouseButton.Left);
            Assert.Same(theme, window.FocusManager.GetFocusedElement());
            window.MouseUp(themeCenter, MouseButton.Left);
            ContextGestures.Settle(window);
            Assert.True(frame.IsKeyboardFocusWithin);
            Assert.True(frame.IsVisible);
            // MouseMove can drain the entire theme relayout, including the hide
            // timer. Measure the first actual hide instead of sampling on return.
            long? hiddenAt = null;
            bool? visibleOnDeparture = null;
            void RecordDeparture(object? sender, PointerEventArgs move)
            {
                // The window's tunnel handler has already processed the exit.
                if (move.GetPosition(window) == page) visibleOnDeparture ??= frame.IsVisible;
            }
            void RecordHide(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                if (change.Property == Visual.IsVisibleProperty && !frame.IsVisible)
                    hiddenAt ??= departure.ElapsedMilliseconds;
            }
            frame.PropertyChanged += RecordHide;
            window.AddHandler(InputElement.PointerMovedEvent, RecordDeparture, RoutingStrategies.Bubble, handledEventsToo: true);
            try
            {
                departure.Restart();
                window.MouseMove(page);
                Assert.True(visibleOnDeparture, "The header must still be visible as the pointer leaves it.");
                await BooruTestSupport.WaitAsync(() => !frame.IsVisible, "the fullscreen header to hide after a button click");
                Assert.True(hiddenAt >= delay - 20, $"Header hidden after {hiddenAt} ms, configured delay {delay} ms.");
            }
            finally
            {
                window.RemoveHandler(InputElement.PointerMovedEvent, RecordDeparture);
                frame.PropertyChanged -= RecordHide;
            }
            Assert.Same(content, window.FocusManager.GetFocusedElement());
        }

        window.MouseMove(edge);
        window.UpdateLayout();
        Point menuAnchor = Center(theme);
        window.MouseMove(menuAnchor);
        window.MouseDown(menuAnchor, MouseButton.Right);
        window.MouseUp(menuAnchor, MouseButton.Right);
        ContextMenu menu = Assert.IsType<ContextMenu>(window.HeaderThemeMenuHost!.OpenMenu);
        window.MouseMove(page);
        await Task.Delay(delay + 50, BooruComponentDispatcher.Cancellation);
        Assert.True(menu.IsOpen);
        Assert.True(frame.IsVisible);
        menu.Close();
        Assert.False(menu.IsOpen);
        departure.Restart();
        await BooruTestSupport.WaitAsync(() => !frame.IsVisible, "the fullscreen header to hide after the menu closes");
        Assert.True(departure.ElapsedMilliseconds >= delay - 20);
        Assert.True(strip.IsVisible);

        Point Center(Control target) =>
            target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
    });

    [Fact]
    public void FullscreenHidesTheFooterAcrossWorkspacePagesWithoutDisablingPageShortcuts() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Profile profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1,
            WorkspaceMode = "Advanced", WindowWidth = 1200, WindowHeight = 700,
            MediaFocusHidesHeader = false,
            ShortcutBindings = new ShortcutBindingsSection().Set("navigation.media", [ShortcutGesture.Parse("Alt+3")])
        }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(Exercise());

        async Task<bool> Exercise()
        {
            await using DesktopSessionHost session = new(profile.Path, Array.Empty<IImageBoard>(),
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
            ComboBox mode = window.FindControl<ComboBox>("WorkspaceModeComboBox")!;
            Border navigation = window.FindControl<Border>("WorkspaceNavigation")!;
            Button downloads = window.FindControl<Button>("DownloadsNavigationButton")!;
            Border title = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
            Assert.True(mode.Focus());
            mode.IsDropDownOpen = true;
            Assert.True(mode.IsDropDownOpen);
            // Exercise the state-change route used by native fullscreen without a shell command.
            window.WindowState = WindowState.FullScreen;
            AssertFooter(window, visible: false);
            Assert.False(mode.IsDropDownOpen);
            Assert.False(title.IsVisible);
            Control pageFocus = Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());
            Assert.True(pageFocus.IsEffectivelyVisible);
            Assert.False(navigation.IsKeyboardFocusWithin);
            Assert.False(downloads.Focus());
            Assert.False(mode.Focus());

            // Start Tab and Shift+Tab from real content, with the footer and both rows collapsed.
            TextBox url = window.FindControl<TextBox>("UrlInput")!;
            foreach (RawInputModifiers modifiers in new[] { RawInputModifiers.None, RawInputModifiers.Shift })
            {
                Assert.True(url.Focus());
                window.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, "\t");
                Assert.NotSame(url, Assert.IsAssignableFrom<Control>(window.FocusManager.GetFocusedElement()));
                Assert.False(navigation.IsKeyboardFocusWithin);
            }

            Assert.True(pageFocus.Focus());
            Press(pageFocus, Key.LeftAlt, KeyModifiers.Alt);
            Assert.True(Press(pageFocus, Key.D3, KeyModifiers.Alt));
            var release = new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.LeftAlt };
            window.RaiseEvent(release);
            Assert.False(release.Handled);
            Assert.Equal(MainWindow.WorkspacePage.Media, window.SelectedPage);
            Assert.False(title.IsVisible);
            AssertFooter(window, visible: false);
            Assert.True(Press(window, Key.Escape));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WindowState.Normal, window.WindowState);
            AssertFooter(window, visible: true);
            Assert.True(mode.Focus());

            Border strip = window.FindControl<Border>("MediaFocusHeaderStrip")!;
            Grid pages = window.FindControl<Grid>("WorkspacePages")!;
            var windowedDecorations = window.WindowDecorationsTheme;
            foreach (MainWindow.WorkspacePage page in Enum.GetValues<MainWindow.WorkspacePage>()
                .Where(page => page != MainWindow.WorkspacePage.Booru)) // ShellPresentationChecks uses a composed Booru fixture.
            {
                string command = "navigation." + page.ToString().ToLowerInvariant();
                KeyGesture gesture = CommandBindings.Gesture(command)!;
                Assert.True(Press(window, gesture.Key, gesture.KeyModifiers), command);
                Assert.Equal(page, window.SelectedPage);
                AssertFooter(window, visible: true);
                Assert.True(Press(window, Key.F11));
                Assert.Equal(WindowState.FullScreen, window.WindowState);
                AssertFooter(window, visible: false);
                Assert.NotSame(windowedDecorations, window.WindowDecorationsTheme);
                window.UpdateLayout();
                Assert.False(title.IsVisible);
                window.MouseMove(new Point(120, 110));
                Rect pageBounds = pages.Bounds;
                window.MouseMove(strip.TranslatePoint(new Point(strip.Bounds.Width / 2, 0), window)!.Value);
                window.UpdateLayout();
                Assert.True(title.IsVisible && title.IsHitTestVisible);
                Assert.Equal(pageBounds, pages.Bounds);
                Assert.True(Press(window, Key.F11));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.Same(windowedDecorations, window.WindowDecorationsTheme);
                AssertFooter(window, visible: true);
                Assert.Equal(page, window.SelectedPage);
            }
            return true;
        }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ReaderFullscreenRevealsTheTitleBarWithoutMovingTheReaderOrLosingFocus(bool sidebarShown, bool fromArchive) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Profile profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1,
            WorkspaceMode = "Advanced", WindowWidth = 1200, WindowHeight = 700,
            ReaderMediaSidebar = sidebarShown, ReaderMediaSidebarMinimumWidth = Config.ReaderMediaSidebarMinimumWidthMinimum
        }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(Exercise());

        async Task<bool> Exercise()
        {
            await using DesktopSessionHost session = new(profile.Path, Array.Empty<IImageBoard>(),
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
            if (fromArchive)
                window.FindControl<Button>("ArchiveNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(fromArchive ? MainWindow.WorkspacePage.Archive : MainWindow.WorkspacePage.Downloads, window.SelectedPage);
            typeof(MainWindow).GetMethod("OpenLargeReader", BindingFlags.Instance | BindingFlags.NonPublic,
                [typeof(Control), typeof(IReadOnlyList<ResourceId>)])!.Invoke(window, [null, Array.Empty<ResourceId>()]);
            Layout();

            ContentControl reader = window.FindControl<ContentControl>("ReaderHost")!;
            Grid pane = window.ArchivePage.FindControl<Grid>("ArchiveReaderPane")!;
            Button fullscreen = window.ArchivePage.FindControl<Button>("ArchiveReaderFullscreen")!;
            Button shellFullscreen = window.FindControl<Button>("FullscreenButton")!;
            Button readerFocus = window.ArchivePage.FindControl<Button>("ArchiveCloseReader")!;
            Border strip = window.FindControl<Border>("MediaFocusHeaderStrip")!;
            Border frame = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
            Grid root = window.FindControl<Grid>("WorkspaceRoot")!;
            Assert.Equal(sidebarShown, window.ArchivePage.MediaSidebar?.IsEffectivelyVisible == true);
            Assert.True(fullscreen.IsEffectivelyVisible);
            Assert.False(shellFullscreen.IsEffectivelyVisible);
            Assert.True(readerFocus.Focus());
            fullscreen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            AssertFooter(window, visible: false);
            Assert.Equal(new GridLength(0), root.RowDefinitions[0].Height);
            Assert.False(frame.IsVisible);
            Assert.False(frame.IsHitTestVisible);
            Assert.Equal(6, strip.Bounds.Height);
            Rect readerBounds = reader.Bounds, paneBounds = pane.Bounds;
            Rect? sidebarBounds = window.ArchivePage.MediaSidebar?.Bounds;

            window.MouseMove(strip.TranslatePoint(new Point(strip.Bounds.Width / 2, 3), window)!.Value);
            Layout();
            Assert.True(frame.IsVisible && frame.IsHitTestVisible);
            AssertFooter(window, visible: false);
            Assert.False(strip.IsVisible);
            Assert.Same(readerFocus, window.FocusManager!.GetFocusedElement());
            bool ownCaptionButtons = WindowChrome.ShowsOwnCaptionButtons(WindowChrome.Mode);
            Button theme = window.FindControl<Button>("ThemeToggleButton")!;
            Assert.True(fullscreen.IsEffectivelyVisible);
            Assert.False(shellFullscreen.IsEffectivelyVisible);
            foreach (Button button in CaptionButtonNames.Select(name => window.FindControl<Button>(name)!).Prepend(theme))
            {
                // The app's theme action is available with both native and custom captions.
                if (!ownCaptionButtons && button != theme)
                {
                    Assert.False(button.IsEffectivelyVisible);
                    continue;
                }
                Point point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point);
                Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.IsPointerOver, button.Name);
            }
            window.MouseMove(new Point(300, 250));
            Layout();
            Assert.True(frame.IsVisible);
            await BooruTestSupport.WaitAsync(() => !frame.IsVisible, "the reader header to hide after the pointer leaves");
            Assert.True(strip.IsVisible);
            Assert.Equal(readerBounds, reader.Bounds);
            Assert.Equal(paneBounds, pane.Bounds);
            Assert.Equal(sidebarBounds, window.ArchivePage.MediaSidebar?.Bounds);

            Assert.True(Press(readerFocus, Key.F6));
            Layout();
            Button brand = window.FindControl<Button>("BrandAboutButton")!;
            Assert.Same(brand, window.FocusManager.GetFocusedElement());
            Button headerAction = ownCaptionButtons ? window.FindControl<Button>("WindowCloseButton")! : theme;
            Assert.True(headerAction.Focus(NavigationMethod.Tab));
            Layout();
            Assert.True(frame.IsVisible);
            Assert.True(Press(headerAction, Key.F6));
            Layout();
            Assert.Same(readerFocus, window.FocusManager.GetFocusedElement());
            Assert.True(frame.IsVisible);
            await BooruTestSupport.WaitAsync(() => !frame.IsVisible, "the reader header to hide after focus returns");

            Press(readerFocus, Key.LeftAlt, KeyModifiers.Alt);
            var release = new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.LeftAlt };
            readerFocus.RaiseEvent(release);
            Assert.True(release.Handled);
            Assert.Same(brand, window.FocusManager.GetFocusedElement());
            Assert.True(Press(brand, Key.Escape));
            Layout();
            Assert.Equal(WindowState.Normal, window.WindowState);
            AssertFooter(window, visible: true);
            Assert.Equal(WorkspaceMetrics.TitleBarRow, root.RowDefinitions[0].Height);
            Assert.Equal(1, Grid.GetRowSpan(window.FindControl<Panel>("WorkspaceTitleBarHost")!));
            Assert.True(frame.IsVisible && frame.IsHitTestVisible && reader.IsVisible);
            Assert.False(strip.IsVisible);
            Assert.Same(readerFocus, window.FocusManager.GetFocusedElement());
            Assert.Equal(sidebarShown, window.ArchivePage.MediaSidebar?.IsEffectivelyVisible == true);

            Assert.True(Press(readerFocus, Key.F11));
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            Assert.True(Press(readerFocus, Key.F11));
            Layout();
            Assert.Equal(WindowState.Normal, window.WindowState);
            return true;

            void Layout()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GalleryFullscreenSharesTheRevealWithoutMovingTheGallery(bool mediaFocus) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Profile profile = new();
        new Config { DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1 }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(Exercise());

        async Task<bool> Exercise()
        {
            await using DesktopSessionHost session = new(profile.Path, Array.Empty<IImageBoard>(),
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
            window.FindControl<Button>("MediaNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(MainWindow.WorkspacePage.Media, window.SelectedPage);
            MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
            if (mediaFocus)
            {
                await page.BuildTask;
                Assert.Null(page.AddFilterTerm(MediaFilterTerm.Type(MediaLibraryKindFilter.Image)));
                await page.PresentTask;
                page.SetFocusMode(true);
                Assert.True(page.IsFocusMode);
            }
            GalleryEntryKey unavailable = new(new(new ResourceId("offline", "gallery", "1"), profile.Path, "missing"), null, null);
            await window.OpenMediaGalleryAsync(Array.Empty<GalleryEntry>(), unavailable);
            ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
            GalleryViewer gallery = Assert.IsType<GalleryViewer>(host.Content);
            Layout();
            gallery.GetGalleryVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryFullscreen")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            AssertFooter(window, visible: false);
            Assert.True(host.IsVisible);
            Assert.Equal(0, host.Bounds.Y);
            Rect galleryBounds = host.Bounds;
            Border frame = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
            Border strip = window.FindControl<Border>("MediaFocusHeaderStrip")!;
            Assert.False(frame.IsVisible);
            window.MouseMove(new Point(300, 250));
            window.MouseMove(strip.TranslatePoint(new Point(strip.Bounds.Width / 2, 3), window)!.Value);
            Layout();
            Assert.True(frame.IsVisible);
            Assert.Equal(galleryBounds, host.Bounds);
            window.MouseMove(new Point(300, 250));
            Assert.True(frame.IsVisible);
            await BooruTestSupport.WaitAsync(() => !frame.IsVisible, "the gallery header to hide after the pointer leaves");
            Assert.True(gallery.Focus());
            Assert.True(Press(gallery, Key.F6));
            Layout();
            Button brand = window.FindControl<Button>("BrandAboutButton")!;
            Assert.Same(brand, window.FocusManager!.GetFocusedElement());
            Assert.True(Press(brand, Key.F6));
            Assert.Same(gallery, window.FocusManager.GetFocusedElement());
            Press(gallery, Key.F6, KeyModifiers.Shift);
            Assert.Same(gallery, window.FocusManager.GetFocusedElement());
            Assert.Equal(galleryBounds, host.Bounds);
            Assert.True(Press(gallery, Key.Escape));
            Assert.Equal(WindowState.Normal, window.WindowState);
            AssertFooter(window, visible: true);
            Assert.True(host.IsVisible && frame.IsVisible);
            Assert.False(strip.IsVisible);
            Assert.Same(gallery, host.Content);
            Assert.Equal(mediaFocus, page.IsFocusMode);
            gallery.GetGalleryVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryClose")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Assert.False(host.IsVisible);
            AssertFooter(window, visible: !mediaFocus);
            Assert.Equal(mediaFocus, page.IsFocusMode);
            Assert.Equal(mediaFocus ? 1 : 0, page.ActiveFilterCount);
            Assert.Equal(!mediaFocus, InMedia<Button>(page, "MediaMore").IsEffectivelyVisible);
            return true;

            void Layout()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
    });

    private static T InMedia<T>(MediaPage page, string name) where T : Control =>
        Assert.Single(page.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void AssertFooter(MainWindow window, bool visible)
    {
        Grid root = window.FindControl<Grid>("WorkspaceRoot")!;
        Assert.Equal(visible, window.FindControl<Border>("WorkspaceNavigation")!.IsEffectivelyVisible);
        Assert.Equal(2, window.FindControl<Grid>("WorkspaceBandGrid")!.Children.Count);
        Assert.Equal(3, root.RowDefinitions.Count);
        Assert.Equal(visible ? WorkspaceMetrics.FooterBandRow : new GridLength(0), root.RowDefinitions[2].Height);
    }

    private static bool Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };
        target.RaiseEvent(args);
        return args.Handled;
    }

    [Fact]
    public void TheShellCodeDoesNotTouchThePagesOwnStateOrTheFilterAndChipCode()
    {
        string chrome = Source(Chrome);
        Assert.DoesNotContain("IsFocusMode", chrome);
        Assert.DoesNotContain("SetFocusMode", chrome);
        foreach (string chipCode in new[] { "MediaPage.FilterChips.cs", "MediaPage.Filters.cs", "MediaPage.FilterSurface.cs" })
            Assert.DoesNotContain("_sortLabel", Source("Desktop/Views/Media/" + chipCode));
        // The state is a working state: it is not saved, and neither is the header's floating state.
        foreach (string word in new[] { "SaveConfig", "SaveViewPreferences", "Persist" })
            Assert.DoesNotContain(word, chrome);
    }

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
