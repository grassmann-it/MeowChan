using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Platform;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsActionLayoutTests
{
    [Theory]
    [InlineData(1380, "de")]
    [InlineData(1920, "en")]
    public void AccountAndWorkViewSectionsKeepTheSameNavigationAndHeaderGeometry(double width, string language) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using SettingsEditor editor = new(new Config { DownloadPath = profile.Path }) { IsAvailable = true };
        editor.SetBooruAccountsSource(() => [], null);
        Window window = new() { Width = width, Height = 850, Content = editor };
        string previousLanguage = Texts.Language;
        try
        {
            Texts.SetLanguage(language);
            window.Show();
            ContextGestures.Settle(window);
            Rect search = Box("SettingsSearchHost");
            Rect navigation = Box("SettingsCategories");
            Rect heading = Box("SettingsInterfaceHeading");
            Rect scroll = Box("SettingsScrollViewer");
            Rect reset = Box("ResetInterfaceButton");
            Panel links = editor.FindControl<Panel>("SettingsCategoryLinks")!;

            Verify("settings.booru-accounts", "SettingsBooruAccountsHeading");
            Rect accountReset = Box("ResetBooruAccountsButton");
            AssertAligned(reset.Right, accountReset.Right);
            AssertAligned(reset.Center.Y, accountReset.Center.Y);
            Verify("settings.workviews", "SettingsWorkViewsHeading");
            Verify("settings.interface", "SettingsInterfaceHeading");

            void Verify(string id, string headingName)
            {
                ContextGestures.Click(Assert.Single(links.Children.OfType<ToggleButton>(), button => Equals(button.Tag, id)));
                ContextGestures.Settle(window);
                Assert.Equal(search, Box("SettingsSearchHost"));
                Assert.Equal(navigation, Box("SettingsCategories"));
                AssertAligned(heading.Left, Box(headingName).Left);
                AssertAligned(heading.Center.Y, Box(headingName).Center.Y);
                AssertAligned(scroll.Top, Box("SettingsScrollViewer").Top);
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }

        Rect Box(string name)
        {
            Control control = editor.FindControl<Control>(name)!;
            Assert.True(control.IsEffectivelyVisible, name);
            return new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        }

        static void AssertAligned(double expected, double actual) => Assert.InRange(actual, expected - 1, expected + 1);
    });

    [Fact]
    public void GrowingSettingsRowsOnlyMovesTheirSuccessors() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using SettingsEditor editor = new(new Config { DownloadPath = profile.Path }) { IsAvailable = true };
        Window window = new() { Width = 1920, Height = 850, Content = editor };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Grid content = editor.FindControl<Grid>("SettingsContentLayout")!;
            Control language = editor.FindControl<Control>("LanguageInput")!;
            Control theme = editor.FindControl<Control>("ThemeInput")!;
            Control icons = editor.FindControl<Control>("AccentColorPickerButton")!;
            theme.Focus();
            Rect languageBefore = Box(language);
            Rect themeBefore = Box(theme);
            Rect iconsBefore = Box(icons);
            Border row = theme.GetLogicalAncestors().OfType<Border>().First(border => border.Classes.Contains("settings-divider"));
            row.MinHeight = row.Bounds.Height + 80;
            foreach (double height in new[] { 1050d, 710d, 920d })
            {
                window.Height = height;
                ContextGestures.Settle(window);
                Assert.Equal(languageBefore, Box(language));
                Assert.Equal(themeBefore.X, Box(theme).X, 1);
                Assert.Equal(iconsBefore.X, Box(icons).X, 1);
                Assert.Equal(iconsBefore.Y + 80, Box(icons).Y, 1);
                Assert.Same(theme, editor.FindControl<Control>("ThemeInput"));
                Assert.True(theme.IsKeyboardFocusWithin);
            }

            Rect Box(Control control) => new(control.TranslatePoint(default, content)!.Value, control.Bounds.Size);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(550, false)]
    [InlineData(800, true)]
    [InlineData(960, true)]
    [InlineData(1380, true)]
    public void FolderPickersShareTheValueColumnAndKeepTheirActionsBelowThePath(double width, bool inline) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using SettingsEditor editor = new(new Config
        {
            DownloadPath = profile.Path,
            GalleryFrameDirectory = Path.Combine(profile.Path, "frames")
        }) { IsAvailable = true };
        editor.ConnectDownloadStorage((_, _) => null);
        Window window = new() { Width = width, Height = 850, Content = editor };
        try
        {
            window.Show();
            editor.SelectCategory("settings.downloads");
            ContextGestures.Settle(window);
            Rect downloadsRow = Box("DownloadPathRow");
            Rect downloadsPath = Box("DownloadPathInput");
            Rect downloadsActions = Box("DownloadPathActions");
            Rect downloadsLabel = Box("DownloadPathFieldLabel");
            AssertAligned(downloadsRow.Right, downloadsPath.Right);
            AssertAligned(downloadsRow.Right, downloadsActions.Right);
            AssertAligned(WorkspaceTokens.Space(8), downloadsActions.Top - downloadsPath.Bottom);
            if (inline)
            {
                AssertAligned(280, downloadsRow.Width);
                Assert.True(downloadsLabel.Right < downloadsRow.Left);
                Assert.InRange(downloadsLabel.Center.Y, downloadsRow.Top, downloadsRow.Bottom);
            }
            else
                Assert.True(downloadsLabel.Bottom < downloadsRow.Top);
            Button manage = editor.FindControl<Button>("ManageDownloadStorageButton")!;
            Assert.True(manage.IsEffectivelyVisible);
            Rect manageBounds = Box(manage.Name!);
            Assert.True(manageBounds.Left <= downloadsRow.Left);
            Assert.True(manageBounds.Right < downloadsRow.Right);
            IconLabel manageLabel = Assert.Single(manage.GetVisualDescendants().OfType<IconLabel>());
            double contentCenter = manageLabel.TranslatePoint(default, window)!.Value.X + manageLabel.Bounds.Width / 2;
            AssertAligned(manageBounds.Center.X, contentCenter);

            editor.SelectCategory("settings.reading-media");
            editor.FindControl<Expander>("SettingsReadingMediaGroup")!.IsExpanded = true;
            ContextGestures.Settle(window);
            TextBox frames = editor.FindControl<TextBox>("GalleryFrameDirectoryInput")!;
            Rect framesRow = Box("GalleryFrameDirectoryRow");
            Rect framesPath = Box("GalleryFrameDirectoryInput");
            Rect framesActions = Box("GalleryFrameDirectoryActions");
            Rect framesBrowse = Box("GalleryFrameDirectoryBrowseButton");
            AssertAligned(downloadsRow.Left, framesRow.Left);
            AssertAligned(downloadsRow.Right, framesRow.Right);
            AssertAligned(framesRow.Right, framesPath.Right);
            AssertAligned(framesActions.Left, framesBrowse.Left);
            AssertAligned(framesActions.Right, framesBrowse.Right);
            AssertAligned(WorkspaceTokens.Space(8), framesActions.Top - framesPath.Bottom);
            Border resetSlot = Assert.Single(Assert.IsType<DockPanel>(frames.Parent).Children.OfType<Border>());
            AssertAligned(36, resetSlot.Bounds.Width);
            Button reset = Assert.IsType<Button>(resetSlot.Child);
            Assert.Equal("rotate-ccw", IconButtons.KeyOf(reset));
            Assert.True(reset.IsEffectivelyVisible);
            reset.BringIntoView();
            ContextGestures.Settle(window);
            ContextGestures.Click(reset);
            ContextGestures.Settle(window);
            Assert.Equal(new Config().GalleryFrameDirectory, editor.GalleryFrameDirectory);
            Assert.False(reset.IsVisible);
        }
        finally { window.Close(); }

        Rect Box(string name)
        {
            Control control = editor.FindControl<Control>(name)!;
            return new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        }

        static void AssertAligned(double expected, double actual) => Assert.InRange(actual, expected - 1, expected + 1);
    });

    [Theory]
    [InlineData(800)]
    [InlineData(960)]
    [InlineData(1380)]
    [InlineData(1920)]
    public void NumberFieldIsCompactAndEndsAtTheValueColumn(double width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using SettingsEditor editor = new(new Config { DownloadPath = profile.Path }) { IsAvailable = true };
        Window window = new() { Width = width, Height = 850, Content = editor };
        try
        {
            window.Show();
            editor.SelectCategory("settings.reading-media");
            editor.FindControl<Expander>("SettingsReadingMediaGroup")!.IsExpanded = true;
            ContextGestures.Settle(window);
            NumericUpDown number = editor.FindControl<NumericUpDown>("ReaderFontDipInput")!;
            var label = Assert.IsType<TextBlock>(AutomationProperties.GetLabeledBy(number));
            Button spinner = Assert.Single(number.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "PART_IncreaseButton");
            Assert.Equal(120d, number.Bounds.Width, precision: 1);
            Grid row = number.GetLogicalAncestors().OfType<Grid>().First(grid => grid.Classes.Contains("settings-row"));
            Assert.InRange(Right(number) - Right(row), -1, 1);
            Assert.True(Right(label) < Left(number));
            Assert.InRange(Right(spinner), Left(number), Right(number) + 1);

            editor.SelectCategory("settings.downloads");
            NumericUpDown bandwidth = editor.FindControl<NumericUpDown>("BandwidthInput")!;
            bandwidth.Value = 100000;
            ContextGestures.Settle(window);
            TextBox text = Assert.Single(bandwidth.GetVisualDescendants().OfType<TextBox>());
            ScrollViewer textScroll = Assert.Single(text.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.Equal("100000", text.Text);
            Assert.True(textScroll.Viewport.Width > 0);
            Assert.InRange(textScroll.Extent.Width - textScroll.Viewport.Width, -1, 1);
        }
        finally { window.Close(); }

        double Left(Control control) => control.TranslatePoint(default, window)!.Value.X;
        double Right(Control control) => Left(control) + control.Bounds.Width;
    });

    [Fact]
    public void WorkViewTableGainsTheAvailableHeightAndKeepsItsOwnScrollbar() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using SettingsEditor editor = new(new Config { DownloadPath = profile.Path }) { IsAvailable = true };
        Window window = new() { Width = 1280, Height = 600, Content = editor };
        try
        {
            window.Show();
            editor.SelectCategory("settings.workviews");
            ContextGestures.Settle(window);
            DataGrid table = Assert.Single(editor.GetVisualDescendants().OfType<DataGrid>(),
                grid => grid.Name == "WorkViewOverviewTable");
            Grid overview = Assert.Single(table.GetVisualAncestors().OfType<Grid>(),
                grid => grid.Name == "SettingsWorkViewsPage");
            ScrollViewer scroll = editor.FindControl<ScrollViewer>("SettingsScrollViewer")!;
            double smallTableHeight = table.Bounds.Height;
            double smallViewport = scroll.Viewport.Height;
            Assert.True(smallTableHeight > 0);

            window.Height = 850;
            window.PlatformImpl!.Resize(new Size(1280, 850), WindowResizeReason.User);
            ContextGestures.Settle(window);
            double growth = scroll.Viewport.Height - smallViewport;
            Assert.True(growth > 200);
            Assert.InRange(table.Bounds.Height - smallTableHeight, growth - 1, growth + 1);
            Assert.Equal(ScrollBarVisibility.Disabled, scroll.VerticalScrollBarVisibility);
            Assert.Equal(ScrollBarVisibility.Auto, table.VerticalScrollBarVisibility);
            Assert.InRange(scroll.Extent.Height - scroll.Viewport.Height, -1, 1);

            editor.SelectCategory("settings.interface");
            ContextGestures.Settle(window);
            // A detached DataGrid can report its own visibility after its presenter leaves
            // the tree. Check both the page state and the actual window contents.
            Assert.False(overview.IsVisible);
            Assert.Null(TopLevel.GetTopLevel(table));
            Assert.False(table.IsAttachedToVisualTree());
            Assert.DoesNotContain(table, window.GetVisualDescendants());
            Assert.Equal(ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);
            Assert.True(scroll.Viewport.Height > 0);

            editor.SelectCategory("settings.workviews");
            ContextGestures.Settle(window);
            Assert.Same(window, TopLevel.GetTopLevel(table));
            Assert.True(overview.IsEffectivelyVisible);
            Assert.Same(table, Assert.Single(editor.GetVisualDescendants().OfType<DataGrid>(),
                grid => grid.Name == "WorkViewOverviewTable"));
            Assert.True(table.IsEffectivelyVisible);
            Assert.Equal(ScrollBarVisibility.Disabled, scroll.VerticalScrollBarVisibility);
            Assert.Equal(ScrollBarVisibility.Auto, table.VerticalScrollBarVisibility);
            Assert.InRange(table.Bounds.Height - smallTableHeight, growth - 1, growth + 1);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1920)]
    public void SectionResetStaysAboveTheViewportWhenTheFormScrolls(double width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using SettingsEditor editor = new(new Config { DownloadPath = profile.Path, WorkspaceMode = "Advanced" }) { IsAvailable = true };
        Window window = new() { Width = width, Height = 480, Content = editor };
        string previousLanguage = Texts.Language;
        try
        {
            window.Show();
            foreach (string language in new[] { "en", "de" })
            {
                Texts.SetLanguage(language);
                editor.SelectCategory("settings.interface");
                BooruReviewTestPlatform.Resize(window, width);
                ScrollViewer scroll = Find<ScrollViewer>("SettingsScrollViewer");
                scroll.Offset = default;
                window.UpdateLayout();
                TextBlock pageHeading = Assert.Single(editor.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && AutomationProperties.GetHeadingLevel(text) == 1);
                Assert.Equal(editor.SettingsTitle, pageHeading.Text);

                StackPanel header = Find<StackPanel>("SettingsSectionHeaders");
                Button reset = Find<Button>("ResetInterfaceButton");
                ComboBox theme = Find<ComboBox>("ThemeInput");
                Button color = Find<Button>("AccentColorPickerButton");
                Button resetColor = Find<Button>("AccentColorResetButton");
                double gap = WorkspaceTokens.Space(8);
                Assert.True(reset.IsEffectivelyVisible && theme.IsEffectivelyVisible && color.IsEffectivelyVisible && resetColor.IsEffectivelyVisible);
                Rect resetBounds = Box(reset);
                Assert.True(resetBounds.Width > 0 && resetBounds.Height > 0);
                Assert.True(resetBounds.Top >= Box(header).Top + gap - 1);
                Assert.True(resetBounds.Bottom <= Box(scroll).Top - gap + 1);
                AssertAligned(Box(theme).Left, Box(color).Left);
                Assert.InRange(Box(theme).Width, 1, 400);
                Assert.True(resetBounds.Left >= Box(header).Left && resetBounds.Right <= Box(header).Right);
                AssertAligned(gap, Box(color).Left - Box(resetColor).Right);
                AssertAligned(Box(color).Center.Y, Box(resetColor).Center.Y);

                double maxOffset = scroll.Extent.Height - scroll.Viewport.Height;
                Assert.True(maxOffset > resetBounds.Height);
                scroll.Offset = new Vector(0, maxOffset);
                window.UpdateLayout();
                Assert.True(scroll.Offset.Y > resetBounds.Height);
                Assert.Equal(resetBounds, Box(reset));

                editor.SelectCategory("settings.downloads");
                window.UpdateLayout();
                Button downloadsReset = Assert.Single(header.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == "DownloadsSectionMenuButton");
                Assert.False(reset.IsEffectivelyVisible);
                Assert.True(downloadsReset.IsEffectivelyVisible && Box(downloadsReset).Bottom <= Box(scroll).Top - gap + 1);
                Assert.Equal(0d, scroll.Offset.Y);
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }

        T Find<T>(string name) where T : Control => editor.FindControl<T>(name)!;
        Rect Box(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        static void AssertAligned(double expected, double actual) => Assert.InRange(actual, expected - 1, expected + 1);
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void ThemeActionsFlowAtContentWidthAndKeepBothLabelsVisible(string language) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        Texts.Initialize();
        Texts.SetLanguage(language);
        Config config = new() { DownloadPath = profile.Path };
        Assert.Equal(UserThemeError.None, config.UserThemes.TryAdd("Ocean", ThemeTokenTheme.Dark, ThemeColorOverrides.Empty,
            out UserThemeLibrary library, out UserTheme? customTheme));
        config.UserThemes = library;
        using SettingsEditor editor = new(config, _ => throw new InvalidOperationException("The layout check must not save."))
        {
            IsAvailable = true
        };
        Window window = new() { Width = 1100, Height = 800, Content = editor };
        try
        {
            window.Show();
            Settle();
            Button colors = Button("ThemeColorsButton");
            Button create = Button("CreateThemeButton");
            Button import = Button("ImportThemeButton");
            Button export = Button("ExportThemeButton");
            Button remove = Button("RemoveThemeButton");
            Assert.False(export.IsEffectivelyVisible);
            Assert.False(remove.IsEffectivelyVisible);

            foreach (int width in new[] { 1100, 800, 420 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                Rect colorBounds = Box(colors);
                Assert.True(create.IsEffectivelyVisible && import.IsEffectivelyVisible);
                Rect createBounds = Box(create), importBounds = Box(import);
                Assert.Equal(colorBounds.X, createBounds.X, precision: 1);
                if (Math.Abs(importBounds.Top - createBounds.Top) <= 1)
                    Assert.Equal(8d, importBounds.Left - createBounds.Right, precision: 1);
                else
                {
                    Assert.Equal(createBounds.X, importBounds.X, precision: 1);
                    Assert.Equal(8d, importBounds.Top - createBounds.Bottom, precision: 1);
                }
                AssertLabel(colors, editor.ThemeColorsOpenLabel);
                AssertLabel(create, editor.CreateThemeLabel);
                AssertLabel(import, editor.ImportThemeLabel);
                Assert.False(Assert.Single(import.GetVisualDescendants().OfType<TextBlock>()
                    .Single(label => label.Text == editor.ImportThemeLabel).TextLayout.TextLines).HasCollapsed);
            }

            editor.FindControl<ComboBox>("ThemeInput")!.SelectedItem =
                editor.ThemeChoices.Single(choice => choice.Value == customTheme!.Preference);
            Settle();
            Assert.True(export.IsEffectivelyVisible && remove.IsEffectivelyVisible);
            AssertLabel(export, editor.ExportThemeLabel);
            AssertLabel(remove, editor.RemoveThemeLabel);

            Assert.True(editor.RevealSetting(nameof(Config.DownloadPath)));
            Settle();
            var path = editor.FindControl<TextBox>("DownloadPathInput")!;
            Button browse = Button("BrowseButton");
            Button check = Button("CheckDestinationButton");
            Rect actions = AssertPair(browse, check);
            Assert.True(Box(path).Bottom <= actions.Y);
            Assert.Equal(Box(path).Right, actions.Right, precision: 1);
            AssertLabel(browse, editor.BrowseLabel);
            AssertLabel(check, editor.CheckDestinationLabel);
            AssertPair(Button("CancelSettingsButton"), Button("SaveSettingsButton"));
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }

        Button Button(string name) => editor.FindControl<Button>(name)!;
        Rect Box(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        Rect AssertPair(Button left, Button right)
        {
            Assert.True(left.IsEffectivelyVisible && right.IsEffectivelyVisible);
            Rect first = Box(left), second = Box(right);
            Assert.True(first.Width > 0);
            Assert.Equal(first.Width, second.Width, precision: 1);
            Assert.Equal(first.Y, second.Y, precision: 1);
            Assert.Equal(first.Bottom, second.Bottom, precision: 1);
            Assert.Equal(8d, second.X - first.Right, precision: 1);
            return first.Union(second);
        }

        static void AssertLabel(Button button, string expected)
        {
            TextBlock label = Assert.Single(button.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == expected);
            Point origin = label.TranslatePoint(default, button)!.Value;
            Assert.All(label.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
            Assert.InRange(origin.X + label.TextLayout.Width, 0, button.Bounds.Width + 1);
            Assert.InRange(origin.Y + label.TextLayout.Height, 0, button.Bounds.Height + 1);
        }
    });
}
