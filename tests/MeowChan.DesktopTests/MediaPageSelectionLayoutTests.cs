using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaPageSelectionLayoutTests
{
    [Fact]
    public void TheSameWidthKeepsTheSameActionPrefixFromEitherResizeDirection() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using MediaTileEnterTests.Fixture fixture = new();
        MediaPage page = fixture.Page;
        page.TagServices = new(() => new(PrivateTagLoadState.Unavailable, null, null), (_, _, _, _) => throw new InvalidOperationException(),
            (_, _, _, _, _) => throw new InvalidOperationException());
        page.AddToTagQueue = _ => throw new InvalidOperationException("No queue action is invoked.");
        page.IsAvailable = true;
        page.ApplyLayout(page.PageLayout with { Panel = false, TagList = false }, save: false);
        page.ApplyWorkView(WorkView.Advanced, viewChanged: true);
        ((Decorator)fixture.RootControl).Child = null;
        Window window = new() { Content = page, Width = 1200, Height = 750 };
        try
        {
            window.Show();
            fixture.Grid.SelectedIndex = MediaTileEnterTests.Fixture.LocalIndex;
            StackPanel actions = page.GetLogicalDescendants().OfType<StackPanel>().Single(control => control.Name == "MediaSelectionActions");
            Grid row = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaSelectionRow");
            string[] priority = ["media.selection.gallery", "media.selection.tag", "media.selection.queue"];
            string[] secondary = ["media.selection.contact-sheet", "media.selection.copy-table", "media.selection.invert"];
            string[] Visible() => actions.Children.Where(child => child.IsEffectivelyVisible && child.Name != "MediaSelectionMore")
                .Select(child => WorkViewElement.GetId(child)!).ToArray();
            Dictionary<int, (double RowWidth, string[] Actions)> fromWide = new();
            void Resize(int width)
            {
                BooruReviewTestPlatform.Resize(window, width);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(row.IsEffectivelyVisible && row.Bounds.Width > 0);
            }

            int[] widths = [1920, 1280, 800, 650, 550, 450, 340];
            foreach (int width in widths)
            {
                Resize(width);
                string[] inline = Visible();
                Assert.Equal(priority.Take(inline.Length), inline);
                Assert.Equal(priority.Skip(inline.Length).Concat(secondary), page.SelectionMoreIds);
                fromWide.Add(width, (row.Bounds.Width, inline));
            }
            Assert.Equal(priority.Take(1), fromWide[800].Actions);
            Assert.Equal(priority.Take(2), fromWide[1280].Actions);
            Assert.Equal(priority, fromWide[1920].Actions);
            foreach (int width in widths.Reverse())
            {
                Resize(width);
                Assert.Equal(fromWide[width].RowWidth, row.Bounds.Width);
                Assert.Equal(fromWide[width].Actions, Visible());
                Assert.Equal(priority.Skip(Visible().Length).Concat(secondary), page.SelectionMoreIds);
            }

            fixture.Grid.Selection.Select((fixture.Grid.SelectedIndex + 1) % fixture.Grid.ItemCount);
            string[] multi = ["media.selection.queue", "media.selection.gallery", "media.selection.tag"];
            foreach ((int width, int direct) in new[] { (800, 1), (1280, 2), (1920, 3) })
            {
                Resize(width);
                Assert.Equal(multi.Take(direct), Visible());
                Assert.Equal(multi.Skip(direct).Concat(secondary), page.SelectionMoreIds);
                Button primary = Assert.Single(actions.Children.OfType<Button>(), button => button.Classes.Contains("primary"));
                Assert.Equal(multi[0], WorkViewElement.GetId(primary));
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(760)]
    [InlineData(1100)]
    [InlineData(1440)]
    public void CommandsLeadAndReservedLiveCountPrecedesClearAtTheRightEdge(int width)
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable scope = AvaloniaLocator.EnterScope();
            AvaloniaLocator.CurrentMutable.Bind<Avalonia.Platform.ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
            TokenApplication.Bind();
            Texts.Initialize();
            string previousLanguage = Texts.Language;
            Texts.SetLanguage("en");
            try
            {
            using MediaTileEnterTests.Fixture fixture = new();
            MediaPage page = fixture.Page;
            // The fixture's bare visual root has no application resource parent. Supply the same
            // control token locally so the product's DynamicResource bindings resolve in this host.
            page.Resources["Workspace.Size.Control"] = 32d;
            // The bare tile fixture injects rows without applying a presentation. Finish the loaded state
            // and update the status before measuring the unselected grid, as ApplyPresent does in the app.
            typeof(MediaPage).GetField("_snapshot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(page, new MediaLibrarySnapshot(fixture.Entries, [], [], complete: true));
            page.IsAvailable = true;
            Grid row = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaSelectionRow");
            StackPanel actions = page.GetLogicalDescendants().OfType<StackPanel>().Single(control => control.Name == "MediaSelectionActions");
            Grid end = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaSelectionEnd");
            Border frame = end.Children.OfType<Border>().Single(control => control.Name == "MediaSelectionEndFrame");
            Button clear = Assert.Single(end.Children.OfType<Button>());
            TextBlock reason = page.GetLogicalDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaSelectionReason");
            TextBlock matchScope = page.GetLogicalDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaMatchesScope");
            Control statusRow = page.GetLogicalDescendants().OfType<Control>().Single(control => control.Name == "MediaStatusRow");
            Control chipRow = page.GetLogicalDescendants().OfType<Control>().Single(control => control.Name == "MediaFilterChipRow");
            ReservedTextBlock count = page.GetLogicalDescendants().OfType<ReservedTextBlock>().Single(control => control.Name == "MediaSelectionStatus");
            Assert.Equal(new[] { "MediaSelectionGallery", "MediaSelectionTag", "MediaSelectionQueue", "MediaSelectionFindSimilar", "MediaSelectionCompare", "MediaStampApply", "MediaSelectionAddToAlbum", "MediaSelectionExport", "MediaSelectionContactSheet", "MediaSelectionCopyTable", "MediaCheckCollection", "MediaSelectionInvert", "MediaSelectionMore" },
                actions.Children.Select(child => child.Name));
            Assert.Equal(0, Grid.GetColumn(actions));
            Assert.Equal(1, Grid.GetColumn(reason));
            Assert.Equal(2, Grid.GetColumn(end));
            Assert.Same(count, end.Children.First());
            Assert.False(count.Focusable);
            Assert.False(frame.IsHitTestVisible);
            Assert.Equal(3, Grid.GetColumnSpan(frame));
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(count));
            Assert.Equal(new Thickness(WorkspaceMetrics.Space8, 0), count.Padding);

            void Layout() => LayoutPage(page, width);
            PillEdges MeasurePill() => MeasureSelectionPill(row, end, frame, count, clear);
            fixture.Grid.Selection.Clear();
            Layout();
            Assert.False(row.IsEffectivelyVisible);
            Assert.False(chipRow.IsEffectivelyVisible);
            Assert.True(matchScope.IsEffectivelyVisible);
            Assert.Equal("Matches: 4", matchScope.Text);
            Assert.Contains(statusRow, matchScope.GetVisualAncestors());
            Assert.False(matchScope.Focusable);
            Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(matchScope));
            double before = fixture.Grid.TranslatePoint(default, page)!.Value.Y;
            fixture.Grid.SelectedIndex = 0;
            Layout();
            Assert.Equal(32, row.Bounds.Height);
            Assert.Equal(before, fixture.Grid.TranslatePoint(default, page)!.Value.Y);
            Assert.False(chipRow.IsEffectivelyVisible);
            Assert.False(statusRow.IsEffectivelyVisible);
            Assert.Contains(statusRow, matchScope.GetVisualAncestors());
            Assert.False(matchScope.IsEffectivelyVisible);
            Assert.Equal(0, actions.Bounds.X);
            Assert.True(actions.Bounds.Right <= end.Bounds.X);
            int fixtureSample = MediaPage.CounterReserveSample(fixture.Rows.Length);
            Assert.Equal(MediaPage.SelectionCounterReserveText(fixture.Rows.Length), count.ReserveText);
            Assert.Equal(MediaPage.SelectionNotSavedReserveTexts(fixtureSample), count.ReserveTexts);
            var savedPill = MeasurePill();
            Assert.Equal(row.Bounds.Width, savedPill.EndRight, 0);
            Assert.Equal(row.Bounds.Width, savedPill.FrameRight, 0);
            Assert.Equal(row.Bounds.Width, savedPill.ClearRight, 0);
            Assert.Equal(savedPill.EndLeft, savedPill.FrameLeft, 0);
            Assert.Equal(savedPill.EndLeft, savedPill.CountLeft, 0);

            // Switching between saved and unsaved selections must keep both edges of the pill fixed.
            fixture.Grid.Selection.Clear();
            fixture.Grid.SelectedIndex = MediaTileEnterTests.Fixture.MissingIndex;
            Layout();
            Assert.Equal(Texts.T("media.selection.oneNotSaved", 1.ToString("N0", Texts.Culture)), count.Text);
            Assert.Equal(savedPill, MeasurePill());
            Assert.Equal(32, row.Bounds.Height);

            fixture.Grid.Selection.SelectRange(0, 3);
            Layout();
            Assert.Equal(MediaPage.FormatSelectionStatus(4, 1, fixture.Entries.Take(3).Sum(entry => entry.Length ?? 0)), count.Text);
            Assert.Equal(savedPill, MeasurePill());
            Assert.Equal(32, row.Bounds.Height);

            fixture.Grid.Selection.Clear();
            fixture.Grid.Selection.SelectRange(0, 2);
            Layout();
            Assert.Equal(MediaPage.FormatSelectionStatus(3, 0, fixture.Entries.Take(3).Sum(entry => entry.Length ?? 0)), count.Text);
            Assert.Equal(savedPill, MeasurePill());
            Assert.Equal(32, row.Bounds.Height);

            // Exercise digit and size boundaries on the actual status control with the four-digit
            // reservation used for larger libraries, without manufacturing thousands of tiles.
            int sample1000 = MediaPage.CounterReserveSample(1000);
            count.ReserveText = MediaPage.SelectionCounterReserveText(1000);
            count.ReserveTexts = null;
            count.Text = MediaLibraryCatalog.SelectionCount(1);
            Layout();
            var fourDigitPill = MeasurePill();
            foreach ((int selected, long bytes) in new[] { (9, 512L), (10, 10L * 1024), (99, 500L * 1024), (100, 3L * 1024 * 1024), (999, 128L * 1024 * 1024), (1000, 999L * 1024 * 1024) })
            {
                count.Text = MediaPage.FormatSelectionStatus(selected, 0, bytes);
                Layout();
                Assert.Equal(fourDigitPill, MeasurePill());
                Assert.Equal(32, row.Bounds.Height);
            }

            // Exercise both status variants and digit boundaries together under the four-digit reservation.
            count.ReserveTexts = MediaPage.SelectionNotSavedReserveTexts(sample1000);
            count.Text = MediaLibraryCatalog.SelectionCount(1);
            Layout();
            var fourDigitNotSavedPill = MeasurePill();
            foreach (string status in new[]
            {
                Texts.T("media.selection.oneNotSaved", 1.ToString("N0", Texts.Culture)),
                Texts.T("media.selection.countNotSaved", 2.ToString("N0", Texts.Culture), 1.ToString("N0", Texts.Culture)),
                Texts.T("media.selection.countNotSaved", 99.ToString("N0", Texts.Culture), 10.ToString("N0", Texts.Culture)),
                Texts.T("media.selection.countNotSaved", 1000.ToString("N0", Texts.Culture), 1000.ToString("N0", Texts.Culture)),
                MediaLibraryCatalog.SelectionCount(1000)
            })
            {
                count.Text = status;
                Layout();
                Assert.Equal(fourDigitNotSavedPill, MeasurePill());
                Assert.Equal(32, row.Bounds.Height);
            }
            fixture.Grid.Selection.Clear();
            Layout();
            Assert.Equal(before, fixture.Grid.TranslatePoint(default, page)!.Value.Y);
            Assert.Contains(statusRow, matchScope.GetVisualAncestors());

            Control queryHint = page.GetLogicalDescendants().OfType<Control>().Single(control => control.Name == "MediaQueryHint");
            TextBlock queryNote = page.GetLogicalDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaQueryNote");
            queryNote.Text = "55 in file names";
            queryNote.IsVisible = queryHint.IsVisible = true;
            Layout();
            double withQueryHint = fixture.Grid.TranslatePoint(default, page)!.Value.Y;
            Assert.True(withQueryHint > before);
            fixture.Grid.SelectedIndex = 0;
            Layout();
            Assert.Equal(withQueryHint, fixture.Grid.TranslatePoint(default, page)!.Value.Y);
            fixture.Grid.Selection.Clear();
            Layout();
            Assert.Equal(withQueryHint, fixture.Grid.TranslatePoint(default, page)!.Value.Y);

            TextBlock selectionNote = page.GetLogicalDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaSelectionNote");
            selectionNote.Text = "Queue operation finished";
            selectionNote.IsVisible = true;
            Layout();
            Assert.True(selectionNote.IsEffectivelyVisible);
            selectionNote.IsVisible = false;
            queryNote.IsVisible = queryHint.IsVisible = false;
            page.ApplyLayout(page.PageLayout with { StatusLine = false }, save: false);
            Layout();
            Assert.False(matchScope.IsEffectivelyVisible);
            Assert.False(chipRow.IsEffectivelyVisible);
            }
            finally { Texts.SetLanguage(previousLanguage); }
        });
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("pl")]
    [InlineData("ru")]
    public void SelectionPillKeepsMeasuredEdgesAcrossLocalizedStatusVariantsAndDigitChanges(string language)
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable scope = AvaloniaLocator.EnterScope();
            AvaloniaLocator.CurrentMutable.Bind<Avalonia.Platform.ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
            TokenApplication.Bind();
            Texts.Initialize();
            string previousLanguage = Texts.Language;
            Texts.SetLanguage(language);
            try
            {
                using MediaTileEnterTests.Fixture fixture = new();
                MediaPage page = fixture.Page;
                page.Resources["Workspace.Size.Control"] = 32d;
                typeof(MediaPage).GetField("_snapshot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(page, new MediaLibrarySnapshot(fixture.Entries, [], [], complete: true));
                page.IsAvailable = true;

                Grid row = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaSelectionRow");
                StackPanel actions = page.GetLogicalDescendants().OfType<StackPanel>().Single(control => control.Name == "MediaSelectionActions");
                Grid end = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaSelectionEnd");
                Border frame = end.Children.OfType<Border>().Single(control => control.Name == "MediaSelectionEndFrame");
                Button clear = Assert.Single(end.Children.OfType<Button>());
                ReservedTextBlock count = page.GetLogicalDescendants().OfType<ReservedTextBlock>().Single(control => control.Name == "MediaSelectionStatus");

                void Layout() => LayoutPage(page, 1100);
                PillEdges MeasurePill() => MeasureSelectionPill(row, end, frame, count, clear);

                Assert.Equal(new Thickness(WorkspaceMetrics.Space8, 0), count.Padding);

                fixture.Grid.SelectedIndex = 0;
                Layout();
                var baseline = MeasurePill();
                Assert.Equal(row.Bounds.Width, baseline.EndRight, 0);
                Assert.Equal(row.Bounds.Width, baseline.FrameRight, 0);
                Assert.Equal(row.Bounds.Width, baseline.ClearRight, 0);
                Assert.True(actions.Bounds.Right <= baseline.EndLeft);

                fixture.Grid.Selection.Clear();
                fixture.Grid.SelectedIndex = MediaTileEnterTests.Fixture.MissingIndex;
                Layout();
                Assert.Equal(baseline, MeasurePill());

                fixture.Grid.Selection.SelectRange(0, 3);
                Layout();
                Assert.Equal(baseline, MeasurePill());

                fixture.Grid.Selection.Clear();
                fixture.Grid.Selection.SelectRange(0, 2);
                Layout();
                Assert.Equal(baseline, MeasurePill());

                int sample1000 = MediaPage.CounterReserveSample(1000);
                count.ReserveText = MediaPage.SelectionCounterReserveText(1000);
                count.ReserveTexts = MediaPage.SelectionNotSavedReserveTexts(sample1000);
                count.Text = MediaLibraryCatalog.SelectionCount(1);
                Layout();
                var largeBaseline = MeasurePill();
                foreach (string status in new[]
                {
                    MediaLibraryCatalog.SelectionCount(1000),
                    Texts.T("media.selection.oneNotSaved", 1.ToString("N0", Texts.Culture)),
                    Texts.T("media.selection.countNotSaved", 2.ToString("N0", Texts.Culture), 1.ToString("N0", Texts.Culture)),
                    Texts.T("media.selection.countNotSaved", 1000.ToString("N0", Texts.Culture), 1000.ToString("N0", Texts.Culture))
                })
                {
                    count.Text = status;
                    Layout();
                    Assert.Equal(largeBaseline, MeasurePill());
                }
            }
            finally { Texts.SetLanguage(previousLanguage); }
        });
    }

    private readonly record struct PillEdges(
        double EndLeft, double FrameLeft, double CountLeft, double ClearLeft,
        double EndRight, double FrameRight, double ClearRight, double CountWidth);

    private static void LayoutPage(MediaPage page, double width)
    {
        foreach (Layoutable child in page.GetVisualDescendants().OfType<Layoutable>().Reverse()) child.InvalidateMeasure();
        page.InvalidateMeasure();
        page.Measure(new Size(width, 900));
        page.Arrange(new Rect(0, 0, width, 900));
    }

    private static PillEdges MeasureSelectionPill(Control row, Control end, Control frame, Control count, Control clear) =>
        new(end.TranslatePoint(default, row)!.Value.X,
            frame.TranslatePoint(default, row)!.Value.X,
            count.TranslatePoint(default, row)!.Value.X,
            clear.TranslatePoint(default, row)!.Value.X,
            end.TranslatePoint(new Point(end.Bounds.Width, 0), row)!.Value.X,
            frame.TranslatePoint(new Point(frame.Bounds.Width, 0), row)!.Value.X,
            clear.TranslatePoint(new Point(clear.Bounds.Width, 0), row)!.Value.X,
            count.DesiredSize.Width);
}
