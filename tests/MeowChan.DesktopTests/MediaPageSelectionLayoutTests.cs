using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaPageSelectionLayoutTests
{
    internal static async Task WaitForSelectionRowAsync(MediaPage page)
    {
        var selection = page.SelectedTiles.ToArray();
        Assert.NotEmpty(selection);
        await BooruTestSupport.WaitAsync(() => page.GetVisualDescendants().OfType<Grid>()
            .SingleOrDefault(grid => grid.Name == "MediaSelectionRow") is { IsEffectivelyVisible: true },
            "the first Media selection row");
        Assert.Equal(selection, page.SelectedTiles.ToArray());
    }

    [Fact]
    public void TheSelectionAndSummaryShareTheTagSearchCentreAcrossWidths() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using MediaTileEnterTests.Fixture fixture = new();
        MediaPage page = fixture.Page;
        page.IsAvailable = true;
        page.ApplyLayout(page.PageLayout with { Panel = false, TagList = true, StatusLine = true }, save: false);
        page.SetBooruMode(true, save: false);
        ((Decorator)fixture.RootControl).Child = null;
        Window window = new() { Content = page, Width = 1380, Height = 750 };
        try
        {
            window.Show();
            Control Find(string name) => Assert.Single(page.GetVisualDescendants().OfType<Control>(), child => child.Name == name);
            double Y(Control row) => row.TranslatePoint(new Point(0, row.Bounds.Height / 2), page)!.Value.Y;
            Control findTag = page.TagSidebar.Search;
            Control second = Find("MediaSecondToolbar");
            Control summary = Find("MediaStatusRow");
            Control gallery = Find("MediaSelectionGallery");
            double? expectedCentre = null;
            foreach ((int width, int tagsWidth) in new[] { (1380, 256), (900, 180), (1380, 256) })
            {
                page.ApplyLayout(page.PageLayout with { TagListWidth = tagsWidth }, save: false);
                BooruReviewTestPlatform.Resize(window, width);
                fixture.Grid.SelectedIndex = -1;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.True(findTag.IsEffectivelyVisible && summary.IsEffectivelyVisible);
                Assert.InRange(Math.Abs(Y(summary) - Y(findTag)), 0, 1);
                Assert.InRange(Math.Abs(Y(summary) - Y(second)), 0, 1);
                expectedCentre ??= Y(findTag);
                Assert.InRange(Math.Abs(expectedCentre.Value - Y(findTag)), 0, 1);

                fixture.Grid.SelectedIndex = MediaTileEnterTests.Fixture.LocalIndex;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(gallery.IsEffectivelyVisible);
                Assert.InRange(Math.Abs(Y(gallery) - Y(findTag)), 0, 1);
                Assert.InRange(Math.Abs(expectedCentre.Value - Y(gallery)), 0, 1);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TrashAndTheWorkingActionStayTogetherAcrossWidthsAndSelectionCounts() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using MediaTileEnterTests.Fixture fixture = new();
        MediaPage page = fixture.Page;
        page.TagServices = new(() => new(PrivateTagLoadState.Unavailable, null, null), (_, _, _, _) => throw new InvalidOperationException(),
            (_, _, _, _, _) => throw new InvalidOperationException());
        page.AddToTagQueue = _ => throw new InvalidOperationException("No queue action is invoked.");
        page.FindSimilarPhotosRequested = (_, _) => throw new InvalidOperationException("No similarity search is invoked.");
        page.ResolveComparisonAsync = (_, _) => throw new InvalidOperationException("No comparison is invoked.");
        page.ExportOriginals = (_, _, _) => throw new InvalidOperationException("No export is invoked.");
        page.AttachMediaTrash(() => Task.CompletedTask,
            (_, _, _) => throw new InvalidOperationException("Layout must not move any files."), delete: null);
        page.IsAvailable = true;
        // Measure the selection strip without a panel on both sides of the wide threshold.
        page.ApplyLayout(page.PageLayout with
        {
            Panel = false, TagList = false,
            PanelClosedWide = page.PageLayout.PanelClosedWide.Set(WorkView.Advanced, true)
        }, save: false);
        page.ApplyWorkView(WorkView.Advanced, viewChanged: true);
        ((Decorator)fixture.RootControl).Child = null;
        Window window = new() { Content = page, Width = 1200, Height = 750 };
        try
        {
            window.Show();
            StackPanel actions = page.GetLogicalDescendants().OfType<StackPanel>().Single(control => control.Name == "MediaSelectionActions");
            Grid row = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaSelectionRow");
            Button trash = Assert.Single(actions.Children.OfType<Button>(), button => button.Name == "MediaSelectionTrash");
            Button tags = Assert.Single(actions.Children.OfType<Button>(), button => button.Name == "MediaSelectionTag");
            bool sawCompactTags = false;
            double labelledTagsWidth = 0;
            string[] priority = ["media.selection.gallery", "media.selection.trash", "media.selection.tag", "media.selection.queue"];
            string[] secondary = ["media.selection.export", "media.selection.copy-table", "media.selection.contact-sheet", "media.selection.invert"];
            string[] Visible() => actions.Children.Where(child => child.IsEffectivelyVisible && child.Name != "MediaSelectionMore")
                .Select(child => WorkViewElement.GetId(child)!).ToArray();
            Dictionary<int, (double RowWidth, string[] Actions)> fromWide = new();
            void Layout()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
            void Resize(int width)
            {
                BooruReviewTestPlatform.Resize(window, width);
                Layout();
                Assert.False(page.IsPanelShown);
                Assert.True(row.IsEffectivelyVisible && row.Bounds.Width > 0);
            }
            void CheckActions(string[] order, bool widening = false)
            {
                string[] contextual = fixture.Grid.Selection.Count switch
                {
                    1 => ["media.selection.similar"],
                    2 => ["media.selection.compare"],
                    _ => []
                };
                string[] inline = Visible();
                Assert.InRange(inline.Length, 2, 6);
                Assert.All(inline, id => Assert.Contains(id, order.Append("media.selection.export")));
                Assert.Equal(order.Take(2), inline.Take(2));
                Assert.Equal(order.Concat(secondary).Concat(contextual).Order(),
                    inline.Concat(page.SelectionMoreIds).Order());
                HoldNoFittingActionInMore(widening);
                Assert.DoesNotContain("media.toolbar.export-all", page.SelectionMoreIds);
                Assert.Contains("media.toolbar.export-all", page.HeaderMoreIds);
                Assert.DoesNotContain("media.selection.export", page.HeaderMoreIds);
                Button primary = Assert.Single(actions.Children.OfType<Button>(), button => button.Classes.Contains("primary"));
                Assert.Equal(order[0], WorkViewElement.GetId(primary));
                Assert.True(trash.IsEffectivelyVisible);
                Assert.Equal("trash-2", IconButtons.KeyOf(trash));
                Assert.Equal(Texts.T("existingMediaTrash.action"), AutomationProperties.GetName(trash));
                Assert.All(actions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible), button =>
                {
                    Assert.True(button.Bounds.Width >= WorkspaceMetrics.InputHeight, button.Name);
                    Assert.Equal(trash.Bounds.Height, button.Bounds.Height);
                });
                Grid end = Assert.Single(row.Children.OfType<Grid>(), control => control.Name == "MediaSelectionEnd");
                double labelNeed = labelledTagsWidth + 3 * (WorkspaceMetrics.InputHeight + actions.Spacing);
                double room = end.Bounds.Left - 2 * row.ColumnSpacing;
                bool tagLabelFits = fixture.Grid.Selection.Count == 1 && labelledTagsWidth > 0 && room > labelNeed + 1;
                if (tagLabelFits) Assert.True(tags.IsEffectivelyVisible);
                if (tags.IsEffectivelyVisible)
                {
                    IconLabel content = Assert.Single(tags.GetVisualDescendants().OfType<IconLabel>());
                    if (tagLabelFits) Assert.True(content.Label.IsEffectivelyVisible);
                    IconGlyph chevron = Assert.IsType<IconGlyph>(content.Children[2]);
                    Rect icon = content.Children[0].Bounds;
                    Assert.True(icon.Right < chevron.Bounds.Left && chevron.Bounds.Right <= content.Bounds.Width + 0.5);
                    if (!content.Label.IsEffectivelyVisible)
                    {
                        sawCompactTags = true;
                        Assert.True(tags.Bounds.Width >= WorkspaceMetrics.InputHeight + WorkspaceMetrics.ChevronCompact);
                        Assert.Equal(WorkspaceMetrics.ChevronCompact, chevron.Bounds.Width);
                        Assert.Equal(WorkspaceMetrics.InputHeight / 2, chevron.Bounds.Left - icon.Center.X);
                    }
                }
                if (row.Bounds.Width >= 640)
                    Assert.True(actions.Bounds.Right <= end.Bounds.Left + 0.5);
            }

            void HoldNoFittingActionInMore(bool widening)
            {
                if (page.SelectionMoreIds.Count == 0) return;
                Grid end = Assert.Single(row.Children.OfType<Grid>(), control => control.Name == "MediaSelectionEnd");
                Button more = Assert.Single(actions.Children.OfType<Button>(), button => button.Name == "MediaSelectionMore");
                double free = end.Bounds.Left - 2 * row.ColumnSpacing - actions.Bounds.Right;
                foreach (Button button in page.SelectionActionsMovedByWidth.OfType<Button>())
                {
                    bool hadIconLabel = button.Classes.Contains(ToolbarBarPresenter.IconsOnlyClass);
                    // An action the view keeps under More returns to the bar only with its words; the bar's own actions may be symbols.
                    bool symbol = WorkViewGate.Visible(button, page.CurrentWorkView);
                    try
                    {
                        if (ToolbarBarPresenter.IsLabelled(button))
                            button.Classes.Set(ToolbarBarPresenter.IconsOnlyClass, symbol);
                        button.IsVisible = true;
                        button.Measure(Size.Infinity);
                        double cost = button.DesiredSize.Width + (page.SelectionMoreIds.Count == 1 ? -more.DesiredSize.Width : actions.Spacing);
                        double returnRoom = widening ? ToolbarLabelTiers.OverflowReturnRoom : 0;
                        Assert.True(cost + returnRoom > free - 0.5, $"{button.Name} needs {cost} DIP with {free} DIP free.");
                    }
                    finally
                    {
                        button.IsVisible = false;
                        button.Classes.Set(ToolbarBarPresenter.IconsOnlyClass, hadIconLabel);
                    }
                }
            }

            Assert.False(row.IsEffectivelyVisible);
            Assert.Empty(page.SelectionMoreIds);
            Control status = page.GetLogicalDescendants().OfType<Control>().Single(control => control.Name == "MediaStatusRow");
            bool statusOnEntry = status.IsEffectivelyVisible;
            fixture.Grid.SelectedIndex = MediaTileEnterTests.Fixture.LocalIndex;
            int[] widths = [1920, 1280, 800, 650, 550, 450, 340];
            foreach (int width in widths)
            {
                Resize(width);
                string[] inline = Visible();
                if (width == 1920) labelledTagsWidth = tags.Bounds.Width;
                CheckActions(priority);
                if (width == 800)
                {
                    Assert.True(tags.IsEffectivelyVisible);
                    IconLabel content = Assert.Single(tags.GetVisualDescendants().OfType<IconLabel>());
                    Assert.True(content.Label.IsEffectivelyVisible);
                    Assert.Equal(CommandCatalog.Label("media.tags.edit"), content.Label.Text);
                }
                fromWide.Add(width, (row.Bounds.Width, inline));
            }
            // Probe the transition from labelled to compact before the action itself moves into More.
            for (int width = 340; width <= 650 && !sawCompactTags; width += 8)
            {
                Resize(width);
                CheckActions(priority);
            }
            Assert.True(sawCompactTags);
            Assert.True(fromWide[800].Actions.Length > 2);
            Assert.True(fromWide[1280].Actions.Length >= fromWide[800].Actions.Length);
            Assert.Equal(priority.Append("media.selection.export").Order(), fromWide[1920].Actions.Order());
            Assert.Contains("media.selection.copy-table", page.SelectionMoreIds);
            foreach (int width in widths.Reverse())
            {
                Resize(width);
                Assert.Equal(fromWide[width].RowWidth, row.Bounds.Width);
                CheckActions(priority, widening: true);
            }
            Assert.Equal(fromWide[1920].Actions, Visible());
            foreach (int width in widths)
            {
                Resize(width);
                Assert.Equal(fromWide[width].Actions, Visible());
                CheckActions(priority);
            }

            Resize(1920);
            int plans = page.SelectionFitPasses;
            int probes = page.ToolbarWidthProbes;
            page.ApplyToolbarLayouts();
            Layout();
            Assert.Equal(plans, page.SelectionFitPasses);
            Assert.Equal(probes, page.ToolbarWidthProbes);
            string displacedId = fromWide[1920].Actions.First(id => !fromWide[450].Actions.Contains(id));
            Button displaced = Assert.Single(actions.Children.OfType<Button>(), button => WorkViewElement.GetId(button) == displacedId);
            Button more = Assert.Single(actions.Children.OfType<Button>(), button => button.Name == "MediaSelectionMore");
            Assert.True(displaced.Focus(NavigationMethod.Tab));
            Resize(450);
            Assert.Contains(displacedId, page.SelectionMoreIds);
            Assert.True(more.IsFocused);
            Resize(1920);
            Assert.True(displaced.IsEffectivelyVisible && displaced.IsFocused);

            fixture.Grid.Selection.Select((fixture.Grid.SelectedIndex + 1) % fixture.Grid.ItemCount);
            Assert.Equal(2, fixture.Grid.Selection.Count);
            string[] multi = ["media.selection.queue", "media.selection.trash", "media.selection.gallery", "media.selection.tag"];
            int narrowCount = 0;
            foreach (int width in new[] { 800, 1280, 1920, 800 })
            {
                Resize(width);
                CheckActions(multi);
                if (width == 800 && narrowCount == 0) narrowCount = Visible().Length;
                else if (width == 800) Assert.Equal(narrowCount, Visible().Length);
                else Assert.True(Visible().Length >= narrowCount);
            }
            fixture.Grid.Selection.SelectRange(0, 2);
            Assert.True(fixture.Grid.Selection.Count > 2);
            Layout();
            CheckActions(multi);

            fixture.Grid.Selection.Clear();
            Layout();
            Assert.False(row.IsEffectivelyVisible);
            Assert.Empty(Visible());
            Assert.Empty(page.SelectionMoreIds);
            Assert.Equal(statusOnEntry, status.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(760)]
    [InlineData(1100)]
    [InlineData(1440)]
    public void CommandsLeadAndReservedLiveCountPrecedesClearAtTheRightEdge(int width)
    {
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            string previousLanguage = Texts.Language;
            Texts.SetLanguage("en");
            Window? window = null;
            try
            {
            using MediaTileEnterTests.Fixture fixture = new();
            MediaPage page = fixture.Page;
            // The bare tile fixture injects rows without applying a presentation. Finish the loaded state
            // and update the status before measuring the unselected grid, as ApplyPresent does in the app.
            typeof(MediaPage).GetField("_snapshot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(page, new MediaLibrarySnapshot(fixture.Entries, [], [], complete: true));
            page.IsAvailable = true;
            window = MountSelectionPage(fixture, width);
            Grid row = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaSelectionRow");
            StackPanel actions = page.GetLogicalDescendants().OfType<StackPanel>().Single(control => control.Name == "MediaSelectionActions");
            Grid end = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaSelectionEnd");
            Border frame = end.Children.OfType<Border>().Single(control => control.Name == "MediaSelectionEndFrame");
            Button clear = Assert.Single(end.Children.OfType<Button>());
            TextBlock reason = page.GetLogicalDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaSelectionReason");
            TextBlock matchScope = page.GetLogicalDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaMatchesScope");
            TextBlock status = page.GetLogicalDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaStatus");
            Control statusRow = page.GetLogicalDescendants().OfType<Control>().Single(control => control.Name == "MediaStatusRow");
            Control chipRow = page.GetLogicalDescendants().OfType<Control>().Single(control => control.Name == "MediaFilterChipRow");
            ReservedTextBlock count = page.GetLogicalDescendants().OfType<ReservedTextBlock>().Single(control => control.Name == "MediaSelectionStatus");
            Assert.Equal(0, Grid.GetColumn(actions));
            Assert.Equal(1, Grid.GetColumn(reason));
            Assert.Equal(2, Grid.GetColumn(end));
            Assert.Same(count, end.Children.First());
            Assert.False(count.Focusable);
            Assert.False(frame.IsHitTestVisible);
            Assert.Equal(3, Grid.GetColumnSpan(frame));
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(count));
            Assert.Equal(new Thickness(WorkspaceMetrics.Space8, 0), count.Padding);

            void Layout() => ContextGestures.Settle(window!);
            PillEdges MeasurePill() => MeasureSelectionPill(row, end, frame, count, clear);
            fixture.Grid.Selection.Clear();
            Layout();
            Assert.False(row.IsEffectivelyVisible);
            Assert.False(chipRow.IsEffectivelyVisible);
            Assert.True(status.IsEffectivelyVisible);
            Assert.Contains(CountPhrases.MediaSummary(fixture.Rows.Length, 0), status.Text);
            Assert.False(matchScope.IsEffectivelyVisible);
            Assert.Null(matchScope.Text);
            Assert.Contains(statusRow, matchScope.GetVisualAncestors());
            Assert.False(matchScope.Focusable);
            Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(matchScope));
            double before = fixture.Grid.TranslatePoint(default, page)!.Value.Y;
            fixture.Grid.SelectedIndex = 0;
            Layout();
            string[] declared = ["MediaSelectionGallery", "MediaSelectionTrash", "MediaSelectionTag", "MediaSelectionQueue",
                "MediaSelectionFindSimilar", "MediaSelectionCompare", "MediaStampApply", "MediaSelectionAddToAlbum",
                "MediaSelectionExport", "MediaSelectionContactSheet", "MediaSelectionCopyTable", "MediaCheckCollection",
                "MediaSelectionInvert", "MediaSelectionMore"];
            Assert.Equal(declared.Order(StringComparer.Ordinal), actions.Children.Select(child => child.Name).Order(StringComparer.Ordinal));
            Assert.Equal(new[] { "MediaSelectionGallery" }, actions.Children.Where(child => child.IsEffectivelyVisible && child.Name != "MediaSelectionMore")
                .Select(child => child.Name));
            Assert.Contains("media.selection.copy-table", page.SelectionMoreIds);
            Assert.Contains("media.selection.contact-sheet", page.SelectionMoreIds);
            Assert.Contains("media.selection.invert", page.SelectionMoreIds);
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
            foreach (string selectionText in new[]
            {
                Texts.T("media.selection.oneNotSaved", 1.ToString("N0", Texts.Culture)),
                Texts.T("media.selection.countNotSaved", 2.ToString("N0", Texts.Culture), 1.ToString("N0", Texts.Culture)),
                Texts.T("media.selection.countNotSaved", 99.ToString("N0", Texts.Culture), 10.ToString("N0", Texts.Culture)),
                Texts.T("media.selection.countNotSaved", 1000.ToString("N0", Texts.Culture), 1000.ToString("N0", Texts.Culture)),
                MediaLibraryCatalog.SelectionCount(1000)
            })
            {
                count.Text = selectionText;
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
            finally { window?.Close(); Texts.SetLanguage(previousLanguage); }
        });
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("pl")]
    [InlineData("ru")]
    public void SelectionPillKeepsMeasuredEdgesAcrossLocalizedStatusVariantsAndDigitChanges(string language)
    {
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            string previousLanguage = Texts.Language;
            Texts.SetLanguage(language);
            Window? window = null;
            try
            {
                using MediaTileEnterTests.Fixture fixture = new();
                MediaPage page = fixture.Page;
                typeof(MediaPage).GetField("_snapshot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(page, new MediaLibrarySnapshot(fixture.Entries, [], [], complete: true));
                page.IsAvailable = true;
                window = MountSelectionPage(fixture, 1100);

                Grid row = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaSelectionRow");
                StackPanel actions = page.GetLogicalDescendants().OfType<StackPanel>().Single(control => control.Name == "MediaSelectionActions");
                Grid end = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaSelectionEnd");
                Border frame = end.Children.OfType<Border>().Single(control => control.Name == "MediaSelectionEndFrame");
                Button clear = Assert.Single(end.Children.OfType<Button>());
                ReservedTextBlock count = page.GetLogicalDescendants().OfType<ReservedTextBlock>().Single(control => control.Name == "MediaSelectionStatus");

                void Layout() => ContextGestures.Settle(window!);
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
            finally { window?.Close(); Texts.SetLanguage(previousLanguage); }
        });
    }

    private readonly record struct PillEdges(
        double EndLeft, double FrameLeft, double CountLeft, double ClearLeft,
        double EndRight, double FrameRight, double ClearRight, double CountWidth);

    private static Window MountSelectionPage(MediaTileEnterTests.Fixture fixture, double width)
    {
        ((Decorator)fixture.RootControl).Child = null;
        Window window = new() { Content = fixture.Page, Width = width, Height = 900, Classes = { "motion-off" } };
        window.Show();
        return window;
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
