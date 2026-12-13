using Avalonia.Layout;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using System.Collections.Immutable;
using AvaloniaPath = Avalonia.Controls.Shapes.Path;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

// UIX-15: optional title/mascot form, one action, compact first-run band and shared theme bitmaps.
[Collection("Avalonia global state")]
public sealed class WorkspaceEmptyStateThemedTests
{
    [Theory]
    [InlineData(280)]
    [InlineData(320)]
    public void InlineSentenceWrapsInTheWidthLeftByTheIcon(int width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string hint = "Type a name to add a tag, or choose one of the suggestions for the selected file.";
        WorkspaceEmptyState state = WorkspaceEmptyState.CreateInline("InlineHint", "InlineSentence", "tag");
        state.Show(hint);
        Window window = new() { Width = 640, Height = 480,
            Content = new Border { Width = width, Child = state } };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            TextBlock sentence = state.Sentence!;
            var lines = sentence.TextLayout.TextLines;
            Assert.True(lines.Count > 1);
            Assert.Equal(hint, string.Concat(lines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>()
                .Select(run => run.Text.ToString())));
            Assert.All(lines, line => Assert.False(line.HasCollapsed));
            Rect bounds = new(sentence.TranslatePoint(default, state)!.Value, sentence.Bounds.Size);
            Assert.InRange(bounds.Left, state.Spacing, width);
            Assert.InRange(bounds.Right, bounds.Left, width);
            Assert.InRange(bounds.Bottom, lines.Sum(line => line.Height) - 1, state.Bounds.Height + 1);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheThemedStateKeepsOneMascotOneTitleOneSentenceAndOneAction() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            int clicks = 0;
            Button action = new() { Name = "EmptyAction", Content = "Open reader" };
            action.Click += (_, _) => clicks++;
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("ThemedEmpty", "Choose a thread to read it.", action);
            state.Title = "Open a thread";
            Window window = new() { Width = 900, Height = 600, Content = state, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.NotNull(state.Mascot);
                Assert.NotNull(state.TitleText);
                Assert.Equal("Open a thread", state.TitleText!.Text);
                Assert.Equal("Open a thread", AutomationProperties.GetName(state));
                Assert.Equal("Choose a thread to read it.", AutomationProperties.GetHelpText(state));
                Assert.Same(action, state.Action);
                Assert.Single(state.GetVisualDescendants().OfType<Image>(), image => ReferenceEquals(image, state.Mascot));
                Assert.Single(state.GetVisualDescendants().OfType<Button>(), button => ReferenceEquals(button, action));
                Assert.Equal(new Control[] { state.Mascot, state.TitleText, state.Sentence, action }, state.Children.Where(child => child.IsVisible));

                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, clicks);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void RefreshingTheSentenceUpdatesTheAccessibilityHelpText()
    {
        WorkspaceEmptyState state = WorkspaceEmptyState.Create("AccessibleEmpty", "First sentence.");
        state.Title = "Empty";
        Assert.Equal("First sentence.", AutomationProperties.GetHelpText(state));

        state.Sentence!.Text = "Second sentence.";
        state.RefreshAutomation();

        Assert.Equal("Second sentence.", AutomationProperties.GetHelpText(state));
    }

    [Fact]
    public void TheCompactStateFitsTheFirstRunBandAndCanReturnToTheVerticalForm() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button action = new() { Name = "FolderPath", Content = "Enter folder path", HorizontalAlignment = HorizontalAlignment.Left };
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("SetupEmpty", "Choose a download folder to get started.", action);
            state.Title = "Welcome to MeowChan";
            state.IsCompact = true;
            Window window = new() { Width = 544, Height = 400, Content = state, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.True(state.IsCompact);
                Assert.Equal(Orientation.Horizontal, state.Orientation);
                Assert.Equal(2, state.Children.Count(child => child.IsVisible));
                Assert.Same(state.Mascot, state.Children[0]);
                Assert.True(state.Bounds.Height <= 104, $"the first-run band is {state.Bounds.Height} dip high");
                Assert.True(state.Sentence!.Bounds.Bottom <= action.Bounds.Top + 0.5);
                Assert.True(action.Bounds.Bottom <= state.Bounds.Bottom + 0.5);
                Assert.Equal(HorizontalAlignment.Left, state.HorizontalAlignment);
                Assert.Equal(TextAlignment.Left, state.TitleText!.TextAlignment);
                Assert.Equal(TextAlignment.Left, state.Sentence.TextAlignment);

                state.IsCompact = false;
                window.UpdateLayout();
                Assert.Equal(Orientation.Vertical, state.Orientation);
                Assert.Equal(new Control[] { state.Mascot, state.TitleText, state.Sentence, action }, state.Children.Where(child => child.IsVisible));
            }
            finally { window.Close(); }
        });

    [Fact]
    public void TheMascotFollowsTheThemeAndReusesTheSharedDecodedBitmap() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            WorkspaceEmptyState first = WorkspaceEmptyState.Create("FirstEmpty", "First.");
            WorkspaceEmptyState second = WorkspaceEmptyState.Create("SecondEmpty", "Second.");
            first.Title = second.Title = "Themed";
            Window window = new()
            {
                Width = 900, Height = 600, Content = new StackPanel { Children = { first, second } },
                RequestedThemeVariant = ThemeVariant.Light, Classes = { MotionPolicy.OffClass }
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.Same(ThemeLogo.BitmapFor(ThemeVariant.Light), first.Mascot!.Source);
                Assert.Same(first.Mascot.Source, second.Mascot!.Source);

                window.RequestedThemeVariant = ThemeVariant.Dark;
                window.UpdateLayout();
                Assert.Same(ThemeLogo.BitmapFor(ThemeVariant.Dark), first.Mascot.Source);
                Assert.NotSame(ThemeLogo.BitmapFor(ThemeVariant.Light), first.Mascot.Source);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData("eye", 239, 340)]
    [InlineData("search", 400, 199)]
    [InlineData("image", 180, 160)]
    [InlineData("clock", 400, 120)]
    public void AShortOrNarrowSurfaceKeepsTheMascotInsideTheAvailableHeight(string role, double width, double height) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("Empty", "Choose a thread.", iconRole: role);
            Grid area = new() { Width = width, Height = height, Children = { state } };
            Window window = new() { Width = 900, Height = 600, Content = area };
            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.True(state.Mascot.IsEffectivelyVisible);
                Assert.Same(ThemeLogo.BitmapFor(state.Mascot.ActualThemeVariant), state.Mascot.Source);
                var mascot = new Rect(state.Mascot.TranslatePoint(default, window)!.Value, state.Mascot.Bounds.Size);
                Assert.True(new Rect(window.ClientSize).Contains(mascot));
                Assert.True(state.Sentence!.IsEffectivelyVisible);
                Assert.True(state.Bounds.Height <= height);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void TheMeasuredVerticalHeightDeterminesWhenTheMascotMovesBesideTheCopy() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button action = new() { Content = "Select first image" };
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("Empty", "Choose a saved image to preview here.", action);
            state.Title = "No picture selected";
            Grid area = new() { Width = 520, Height = 300, Children = { state } };
            Window window = new() { Width = 640, Height = 400, Content = area };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                double cutoff = state.Bounds.Height + state.Margin.Top + state.Margin.Bottom;
                Assert.True(state.Mascot.Bounds.Bottom <= state.TitleText!.Bounds.Top);

                area.Height = Math.Ceiling(cutoff) - 2;
                ContextGestures.Settle(window);
                Rect mascot = new(state.Mascot.TranslatePoint(default, area)!.Value, state.Mascot.Bounds.Size);
                Rect title = new(state.TitleText.TranslatePoint(default, area)!.Value, state.TitleText.Bounds.Size);
                Rect sentence = new(state.Sentence!.TranslatePoint(default, area)!.Value, state.Sentence.Bounds.Size);
                Rect button = new(action.TranslatePoint(default, area)!.Value, action.Bounds.Size);
                Assert.Contains("workspace-empty-horizontal", state.Classes);
                Assert.True(new Rect(area.Bounds.Size).Contains(mascot));
                Assert.True(mascot.Right <= title.Left && mascot.Right <= sentence.Left && mascot.Right <= button.Left);
                Assert.True(title.Bottom <= sentence.Top && sentence.Bottom <= button.Top);

                area.Height = Math.Ceiling(cutoff) + 2;
                ContextGestures.Settle(window);
                Assert.DoesNotContain("workspace-empty-horizontal", state.Classes);
                Assert.True(state.Mascot.Bounds.Bottom <= state.TitleText.Bounds.Top);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void AShortScrollViewportKeepsTheMascotWhenThePaneGrows() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string originalMode = MascotStore.Mode;
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("Empty", "No results.", iconRole: "search");
            ScrollViewer scroll = new() { Content = state, Height = 160 };
            Window window = new() { Width = 900, Height = 600, Content = scroll };
            try
            {
                MascotStore.SetMode(Config.MascotModeBuiltin);
                window.Show();
                window.UpdateLayout();
                Assert.True(state.Mascot.IsEffectivelyVisible);
                var mascot = new Rect(state.Mascot.TranslatePoint(default, window)!.Value, state.Mascot.Bounds.Size);
                Assert.True(new Rect(window.ClientSize).Contains(mascot));
                scroll.Height = 300;
                window.UpdateLayout();
                Assert.True(state.Mascot.IsEffectivelyVisible);
                Assert.Same(ThemeLogo.BitmapFor(state.Mascot.ActualThemeVariant), state.Mascot.Source);
            }
            finally
            {
                window.Close();
                MascotStore.SetMode(originalMode);
            }
        });

    [Fact]
    public void AnOwnMascotAndTheWarningSurviveThemeAndModeChanges() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            string originalMode = MascotStore.Mode;
            string root = Path.Combine(profile.Path, MascotStore.DirectoryName);
            Directory.CreateDirectory(root);
            File.WriteAllBytes(Path.Combine(root, "cat.png"), MascotStoreTests.Png(48, 48, SkiaSharp.SKColors.Red));
            File.WriteAllBytes(Path.Combine(root, MascotStore.ManifestFileName), MascotStore.SerializeManifest(
                new MascotManifest("test", "Test", "1.0.0", "Tester", "CC0-1.0", string.Empty,
                    ImmutableDictionary<MascotSlot, string>.Empty.Add(MascotSlot.Light, "cat.png"))));
            Button action = new() { Name = "Retry", Content = "Retry" };
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("Unavailable", "The image could not be opened.", action, iconRole: "image");
            state.Title = "Unavailable";
            state.IsError = true;
            Window window = new() { Width = 900, Height = 600, Content = state, RequestedThemeVariant = ThemeVariant.Light };
            try
            {
                MascotStore.Bind(profile.Path, Config.MascotModeCustom);
                window.Show();
                window.UpdateLayout();

                var custom = MascotStore.TryBitmap(MascotSlot.Light);
                Assert.NotNull(custom);
                Assert.Same(custom, state.Mascot.Source);
                Assert.True(state.Mascot.IsEffectivelyVisible);
                Assert.NotSame(ThemeLogo.BuiltInBitmapFor(ThemeVariant.Light), state.Mascot.Source);
                AssertGlyph(state, WorkspaceIcons.SeverityWarning);

                window.RequestedThemeVariant = ThemeVariant.Dark;
                window.UpdateLayout();
                Assert.Same(custom, state.Mascot.Source);

                MascotStore.SetMode(Config.MascotModeHidden);
                window.UpdateLayout();
                Assert.False(state.Mascot.IsEffectivelyVisible);
                Assert.Null(state.Mascot.Source);
                AssertGlyph(state, WorkspaceIcons.SeverityWarning);
                Assert.Same(action, state.Action);
                Assert.True(action.IsEffectivelyVisible);
                Assert.Equal("The image could not be opened.", AutomationProperties.GetHelpText(state));

                MascotStore.SetMode(Config.MascotModeBuiltin);
                window.UpdateLayout();
                Assert.Same(ThemeLogo.BitmapFor(ThemeVariant.Dark), state.Mascot.Source);
            }
            finally
            {
                window.Close();
                MascotStore.Unbind();
                MascotStore.SetMode(originalMode);
            }
        });

    [Theory]
    [InlineData("eye")]
    [InlineData("archive")]
    [InlineData("search")]
    [InlineData("image")]
    public void AFullSurfacePrefersTheMascotButSwitchesToItsOwnGlyphWhenDisabled(string role) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string originalMode = MascotStore.Mode;
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("Empty", "Nothing to show.", iconRole: role);
            Window window = new() { Width = 900, Height = 600, Content = state };
            try
            {
                MascotStore.SetMode(Config.MascotModeBuiltin);
                window.Show();
                window.UpdateLayout();
                Assert.True(state.Mascot.IsEffectivelyVisible);
                Assert.Same(ThemeLogo.BitmapFor(state.Mascot.ActualThemeVariant), state.Mascot.Source);

                MascotStore.SetMode(Config.MascotModeHidden);
                window.UpdateLayout();
                Assert.False(state.Mascot.IsEffectivelyVisible);
                Assert.Null(state.Mascot.Source);
                AssertGlyph(state, role);
            }
            finally
            {
                window.Close();
                MascotStore.SetMode(originalMode);
            }
        });

    public static IEnumerable<object[]> StartupPages() => Enum.GetValues<MainWindow.WorkspacePage>().Select(page => new object[] { page.ToString() });

    [Theory]
    [MemberData(nameof(StartupPages))]
    public void PageStartupShowsTheSharedPhaseAndOnePrimaryStatusAction(string pageName) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string originalMode = MascotStore.Mode;
            MainWindow.WorkspacePage page = Enum.Parse<MainWindow.WorkspacePage>(pageName);
            int opened = 0;
            using StartupPagePlaceholder placeholder = new(page, StartupCapabilities.Initial, () => opened++);
            Window window = new() { Width = 900, Height = 600, Content = placeholder };
            try
            {
                MascotStore.SetMode(Config.MascotModeBuiltin);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                WorkspaceEmptyState state = Assert.Single(placeholder.GetVisualDescendants().OfType<WorkspaceEmptyState>());
                Assert.True(state.Mascot.IsEffectivelyVisible);
                Assert.Null(state.Title);
                Assert.Equal("StartupPlaceholderPhase", state.Sentence!.Name);
                Assert.False(string.IsNullOrWhiteSpace(state.Sentence.Text));
                Button status = Assert.IsType<Button>(state.Action);
                Assert.Contains("primary", status.Classes);
                Assert.Equal(HorizontalAlignment.Center, status.HorizontalContentAlignment);
                Assert.InRange(Math.Abs(status.Bounds.Width - state.Bounds.Width), 0, 1);
                Assert.True(status.IsEffectivelyVisible);
                status.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, opened);
            }
            finally
            {
                window.Close();
                MascotStore.SetMode(originalMode);
            }
        });

    private static void AssertGlyph(WorkspaceEmptyState state, string role)
    {
        IconGlyph icon = Assert.Single(state.GetVisualDescendants().OfType<IconGlyph>(), glyph =>
            glyph.Classes.Contains("workspace-empty-glyph") && glyph.IsEffectivelyVisible);
        Assert.Equal(role, icon.Role);
        AvaloniaPath path = Assert.IsType<AvaloniaPath>(icon.Child);
        Assert.NotNull(path.Stroke);
        Assert.True(path.Data?.Bounds.Width > 0);
        Assert.True(path.Bounds.Width > 0);
    }
}
