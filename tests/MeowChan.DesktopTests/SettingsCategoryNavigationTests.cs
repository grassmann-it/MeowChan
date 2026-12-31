using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsCategoryNavigationTests
{
    private static readonly (string Id, string PageName)[] CorePages =
    [
        ("settings.interface", "SettingsInterfacePage"),
        ("settings.reading-media", "SettingsReadingMediaPage"),
        ("settings.downloads", "SettingsDownloadsPage"),
        ("settings.worker-budgets", "SettingsWorkerBudgetsPage"),
        ("settings.updates", "SettingsUpdatesPage"),
        ("settings.notifications", "SettingsNotificationsSection"),
        ("settings.behavior", "SettingsBehaviorPage"),
        ("settings.workviews", "SettingsWorkViewsPage"),
        ("settings.shortcuts", "ShortcutsEditor")
    ];

    [Theory]
    [InlineData("shortcuts", "interface")]
    [InlineData("reading-media", "downloads")]
    [InlineData("downloads", "worker-budgets")]
    [InlineData("worker-budgets", "updates", "notifications")]
    [InlineData("notifications", "behavior", "workviews")]
    [InlineData("workviews", "shortcuts")]
    public void ClickingCategoriesReclickingActiveAndScrollingKeepSelectionSyncedWithDisplayedPage(params string[] transitions) =>
        InWindow((editor, window) =>
        {
            AssertSynced(editor, "settings.interface");

            // Cover every adjacent transition, mounting only the pages under test.
            string[] categories = transitions.Select(page => "settings." + page).ToArray();
            foreach (string id in categories)
            {
                ContextGestures.Click(CategoryButton(editor, id));
                AssertSynced(editor, id);
            }

            if (categories[^1] != "settings.interface") return;

            // Re-clicking the already-active category must never transiently uncheck it.
            ToggleButton active = CategoryButton(editor, "settings.interface");
            int checkedChanges = 0;
            active.IsCheckedChanged += (_, _) => checkedChanges++;
            ContextGestures.Click(active);
            Settle(window);
            Assert.Equal(0, checkedChanges);
            AssertSynced(editor, "settings.interface");

            // Scrolling within the active category keeps the left navigation pinned to that category.
            ScrollViewer scroll = editor.FindControl<ScrollViewer>("SettingsScrollViewer")!;
            foreach (Expander group in SettingsEditor.SettingsControls(editor.FindControl<Control>("SettingsInterfacePage")!).OfType<Expander>())
            {
                if (scroll.Extent.Height > scroll.Viewport.Height) break;
                group.IsExpanded = true;
                Settle(window);
            }
            double maximum = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            Assert.True(maximum > 0, "Expected SettingsInterfacePage to be scrollable at 1920x1040.");
            scroll.Offset = new Vector(0, Math.Min(maximum, 600));
            Settle(window);
            Assert.True(scroll.Offset.Y > 0);
            AssertSynced(editor, "settings.interface");

            scroll.Offset = default;
            Settle(window);
            AssertSynced(editor, "settings.interface");
        });

    [Theory]
    [InlineData(960, "Barebones")]
    [InlineData(1920, "Barebones")]
    [InlineData(960, "Simple")]
    [InlineData(1920, "Simple")]
    [InlineData(960, "Advanced")]
    [InlineData(1920, "Advanced")]
    public void ExplicitLimitsEntryShowsPlainGroupsAndRemembersTechnicalDisclosure(double width, string mode) =>
        InWindow((editor, window) =>
        {
            window.Width = width;
            window.PlatformImpl!.Resize(new Size(width, 1040), WindowResizeReason.User);
            Settle(window);
            var wrapper = editor.FindControl<Expander>("SettingsLimitsGroup")!;
            Control limits = editor.FindControl<Control>("SettingsWorkerBudgetsPage")!;
            TextBlock catalogs = editor.FindControl<TextBlock>("LimitsCatalogsHeading")!;
            NumericUpDown catalogLimit = editor.FindControl<NumericUpDown>("BooruCatalogMiBInput")!;
            Expander workers = editor.FindControl<Expander>("SettingsWorkerBudgetsHeading")!;

            ContextGestures.Click(CategoryButton(editor, "settings.worker-budgets"));
            Settle(window);
            AssertSynced(editor, "settings.worker-budgets");
            if (wrapper.Content is Control) Assert.True(wrapper.IsExpanded);
            Assert.True(catalogs.IsEffectivelyVisible);
            Assert.True(catalogLimit.IsEffectivelyVisible);
            Assert.Contains("settings-subheading", catalogs.Classes);
            Assert.DoesNotContain(catalogs.GetLogicalAncestors().OfType<Expander>(), group => group != wrapper);
            Assert.False(workers.IsExpanded);
            var disclosure = Assert.Single(workers.GetVisualDescendants().OfType<ToggleButton>(),
                button => button.TemplatedParent == workers && button.Classes.Contains("settings-more-link"));
            disclosure.BringIntoView();
            Settle(window);
            ContextGestures.Click(disclosure);
            Settle(window);
            Assert.True(workers.IsExpanded);
            Assert.Equal(Texts.T("settings.disclosure.less"), disclosure.Content);

            ContextGestures.Click(CategoryButton(editor, "settings.interface"));
            Settle(window);
            Assert.False(limits.IsEffectivelyVisible);
            // A page that was left must not stay in the tree: together the visited pages held several hundred MiB.
            Assert.Null(TopLevel.GetTopLevel(limits));
            ContextGestures.Click(CategoryButton(editor, "settings.worker-budgets"));
            Settle(window);
            Assert.True(workers.IsExpanded);
            ContextGestures.Click(CategoryButton(editor, "settings.worker-budgets"));
            Settle(window);
            Assert.True(workers.IsExpanded);
            Assert.False(editor.HasUnsavedChanges);
        }, mode);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothInvalidNumbersSurviveLeavingAndManuallyReopeningTheCategory(bool switchLanguage) =>
        InWindow((editor, window) =>
        {
            void Visit(string category)
            {
                ContextGestures.Click(CategoryButton(editor, category));
                Settle(window);
                AssertSynced(editor, category);
            }

            Visit("settings.reading-media");
            NumericUpDown first = editor.FindControl<NumericUpDown>("ReaderThumbnailWidthInput")!;
            NumericUpDown second = editor.FindControl<NumericUpDown>("ReaderPreviewLinesInput")!;
            void RevealFields()
            {
                foreach (var group in new[] { first, second }.SelectMany(field => field.GetLogicalAncestors().OfType<Expander>()).Distinct())
                    group.IsExpanded = true;
                Settle(window);
                Assert.True(first.IsEffectivelyVisible && second.IsEffectivelyVisible);
            }
            RevealFields();
            var original = (first.Value, second.Value);
            static TextBox Entry(NumericUpDown field) => Assert.Single(field.GetVisualDescendants().OfType<TextBox>(),
                text => text.Name == "PART_TextBox");
            void TypeInvalid(NumericUpDown field, string raw)
            {
                TextBox entry = Entry(field);
                entry.BringIntoView();
                Settle(window);
                Assert.True(entry.Focus());
                entry.Text = raw;
                Settle(window);
                Assert.Equal(raw, field.Text);
            }
            TypeInvalid(first, "invalid width");
            TypeInvalid(second, "invalid lines");
            Visit("settings.interface");
            Assert.False(first.IsAttachedToVisualTree() || second.IsAttachedToVisualTree());
            if (switchLanguage)
            {
                Texts.SetLanguage("de");
                Settle(window);
            }
            Visit("settings.reading-media");
            RevealFields();
            Assert.Equal(("invalid width", "invalid lines"), (first.Text, second.Text));
            Assert.Equal(("invalid width", "invalid lines"), (Entry(first).Text, Entry(second).Text));
            Assert.Equal(original, (first.Value, second.Value));
        }, "Advanced");

    [Fact]
    public void AutomationToggleProviderNavigatesAndNeverLeavesZeroOrTwoCategoriesChecked() =>
        InWindow((editor, window) =>
        {
            ToggleButton interfaceButton = CategoryButton(editor, "settings.interface");
            ToggleButton shortcutsButton = CategoryButton(editor, "settings.shortcuts");
            IToggleProvider interfaceToggle = ToggleProvider(interfaceButton);
            IToggleProvider shortcutsToggle = ToggleProvider(shortcutsButton);

            Assert.Equal(ToggleState.On, interfaceToggle.ToggleState);
            Assert.Equal(ToggleState.Off, shortcutsToggle.ToggleState);

            // AT-SPI / UIA Toggle() on an inactive category switches the page and moves the sole check mark.
            shortcutsToggle.Toggle();
            Settle(window);
            AssertSynced(editor, "settings.shortcuts");
            Assert.Equal(ToggleState.Off, interfaceToggle.ToggleState);
            Assert.Equal(ToggleState.On, shortcutsToggle.ToggleState);

            // AT-SPI / UIA Toggle() on the already-active category keeps it selected (never 0 checked).
            shortcutsToggle.Toggle();
            Settle(window);
            AssertSynced(editor, "settings.shortcuts");
            Assert.Equal(ToggleState.On, shortcutsToggle.ToggleState);

            // Switching back to Interface via Toggle() updates both page and check mark together.
            interfaceToggle.Toggle();
            Settle(window);
            AssertSynced(editor, "settings.interface");
            Assert.Equal(ToggleState.On, interfaceToggle.ToggleState);
            Assert.Equal(ToggleState.Off, shortcutsToggle.ToggleState);
        });

    [Fact]
    public void UnavailableNavigationDirectCheckedMutationAndLanguageSwitchKeepSelectionSynced() =>
        InWindow((editor, window) =>
        {
            ToggleButton interfaceButton = CategoryButton(editor, "settings.interface");
            ToggleButton shortcutsButton = CategoryButton(editor, "settings.shortcuts");
            ShortcutEditor shortcuts = editor.FindControl<ShortcutEditor>("ShortcutsEditor")!;
            Control settingsContent = editor.FindControl<Control>("SettingsContent")!;

            // The page can mount while its optional scroll target is hidden. Both category actions
            // must keep the selection and mounted page in sync even if that scroll cannot happen.
            shortcuts.SectionHeading.IsVisible = false;
            try
            {
                ContextGestures.Click(shortcutsButton);
                Settle(window);
                AssertSynced(editor, "settings.shortcuts", headingVisible: false);

                ContextGestures.Click(interfaceButton);
                Settle(window);
                AssertSynced(editor, "settings.interface");
                ToggleProvider(shortcutsButton).Toggle();
                Settle(window);
                AssertSynced(editor, "settings.shortcuts", headingVisible: false);
                ContextGestures.Click(interfaceButton);
                Settle(window);
                AssertSynced(editor, "settings.interface");
            }
            finally
            {
                shortcuts.SectionHeading.IsVisible = true;
            }

            settingsContent.IsVisible = false;
            try
            {
                ContextGestures.Click(interfaceButton);
                Settle(window);
                AssertSynced(editor, "settings.interface");

                ToggleProvider(interfaceButton).Toggle();
                Settle(window);
                AssertSynced(editor, "settings.interface");
            }
            finally
            {
                settingsContent.IsVisible = true;
            }

            // Direct programmatic IsChecked writes are immediately reconciled to the editor's active category.
            interfaceButton.IsChecked = false;
            shortcutsButton.IsChecked = true;
            shortcutsButton.IsChecked = null;
            AssertSynced(editor, "settings.interface");

            // While not editable, synthetic Click events must not desynchronize selection either.
            editor.IsAvailable = false;
            Settle(window);
            shortcutsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            interfaceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            AssertSynced(editor, "settings.interface");

            // Restoring editability and switching languages preserves exact selection sync.
            editor.IsAvailable = true;
            Settle(window);
            foreach (string language in new[] { "de", "ru", "en" })
            {
                Texts.SetLanguage(language);
                Settle(window);
                AssertSynced(editor, "settings.interface");
            }
        });

    [Theory]
    [InlineData(819, 960, 779, false)]
    [InlineData(820, 960, 780, true)]
    [InlineData(1920, 959, 960, true)]
    [InlineData(1920, 1601, 1600, true)]
    public void WidthLimitKeepsSharedAxesAndNavigation(double width, int limit, double expected, bool categories) =>
        InWindow((editor, window) =>
        {
            window.Width = width;
            window.PlatformImpl!.Resize(new Size(width, 1040), WindowResizeReason.User);
            Settle(window);
            foreach (string name in new[] { "SettingsHeader", "SettingsFormLayout", "SettingsFooter" })
                Assert.Equal(expected, editor.FindControl<Control>(name)!.Bounds.Width, 0);
            Assert.Equal(categories, editor.FindControl<Control>("SettingsCategories")!.IsVisible);
            Assert.Equal(!categories, editor.FindControl<Control>("SettingsSections")!.IsVisible);
            Assert.Equal((decimal?)Math.Clamp(limit, 960, 1600), editor.SettingsContentMaxWidth);
        }, limit: limit);

    private static void InWindow(Action<SettingsEditor, Window> run, string mode = "Barebones", int limit = 1088) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Texts.Initialize();
        Texts.SetLanguage("en");
        Config config = new() { DownloadPath = profile.Path, WorkspaceMode = mode, SettingsContentMaxWidth = limit };
        using SettingsEditor editor = new(config, _ => throw new InvalidOperationException("Navigation tests must not save."))
        {
            IsAvailable = true
        };
        Window window = new() { Width = 1920, Height = 1040, Content = editor };
        try
        {
            window.Show();
            window.Activate();
            Settle(window);
            run(editor, window);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }
    });

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Loaded);
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Loaded);
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);
    }

    private static ToggleButton CategoryButton(SettingsEditor editor, string id) =>
        editor.FindControl<StackPanel>("SettingsCategoryLinks")!.Children.OfType<ToggleButton>()
            .Single(button => Equals(button.Tag, id));

    private static IToggleProvider ToggleProvider(ToggleButton button) =>
        Assert.IsAssignableFrom<IToggleProvider>(
            ControlAutomationPeer.CreatePeerForElement(button)!.GetProvider<IToggleProvider>());

    private static void AssertSynced(SettingsEditor editor, string expectedId, bool headingVisible = true)
    {
        ToggleButton[] buttons = editor.FindControl<StackPanel>("SettingsCategoryLinks")!
            .Children.OfType<ToggleButton>().ToArray();
        Assert.Equal(CorePages.Length, buttons.Length);

        ToggleButton checkedButton = Assert.Single(buttons, button => button.IsChecked == true);
        Assert.Equal(expectedId, checkedButton.Tag as string);
        Assert.All(buttons.Where(button => !ReferenceEquals(button, checkedButton)), button => Assert.False(button.IsChecked));

        Control[] visiblePages = CorePages
            .Select(page => (page.Id, Control: editor.FindControl<Control>(page.PageName)!))
            .Where(page => page.Control.IsVisible)
            .Select(page => page.Control)
            .ToArray();
        Control expectedPage = editor.FindControl<Control>(CorePages.Single(page => page.Id == expectedId).PageName)!;
        Assert.Same(expectedPage, Assert.Single(visiblePages));

        StackPanel headers = editor.FindControl<StackPanel>("SettingsSectionHeaders")!;
        Grid[] visibleHeaders = headers.Children.OfType<Grid>().Where(header => header.IsVisible).ToArray();
        if (expectedId == "settings.shortcuts")
        {
            Assert.Empty(visibleHeaders);
            ShortcutEditor shortcuts = editor.FindControl<ShortcutEditor>("ShortcutsEditor")!;
            Assert.Equal(headingVisible, shortcuts.SectionHeading.IsEffectivelyVisible);
        }
        else
        {
            Grid visibleHeader = Assert.Single(visibleHeaders);
            Assert.Equal(expectedId, visibleHeader.Tag as string);
        }
    }
}
