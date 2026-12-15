using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ToolbarWidthRegressionTests
{
    [Theory]
    [InlineData("ReaderThreadOpen")]
    [InlineData("ReaderSettingsOpen")]
    [InlineData("ReaderThreadInfoOpen")]
    [InlineData("ReaderThreadDayOpen")]
    [InlineData("ArchiveReaderPageMenu")]
    public void ReaderFlyoutKeepsItsAnchorAndDismissesOnSecondOrOutsideClick(string name) =>
        SavedMediaReaderTests.Run((page, window) =>
        {
            TransientPopupPolicy.Install();
            Config config = new();
            page.QuickSettingsHost = new() { CurrentConfig = () => config, SaveAsync = _ => Task.CompletedTask };
            string saved = ToolbarCustomization.Current.Format();
            var readerLayout = new ToolbarLayout(ToolbarLabels.Text, [],
            [
                new("reader.toolbar.thread-info", ToolbarPlacement.Bar, false),
                new("reader.toolbar.thread-day", ToolbarPlacement.Bar, false)
            ]);
            ToolbarCustomization.Load(ToolbarLayoutSet.Empty.With("ReaderToolbar", readerLayout).Format());
            try
            {
                page.ApplyToolbarLayouts();
                page.ArchiveColumnModePreference = WorkViewSetting.AdvancedName;
                page.FindControl<TabControl>("ArchiveContentTabs")!.SelectedIndex = 0;
                BooruReviewTestPlatform.Resize(window, 1920);
                ContextGestures.Settle(window);

                var bar = page.FindControl<ActionToolBar>("ReaderToolbar")!;
                var anchor = page.FindControl<Button>(name)!;
                // Offer the archive menu's toolbar copy in this detached-reader fixture.
                if (name == "ArchiveReaderPageMenu")
                {
                    anchor.IsVisible = true;
                    ToolBar.SetOverflowMode(anchor, OverflowMode.AsNeeded);
                }
                ContextGestures.Settle(window);
                var inline = bar.DirectHost!;
                Assert.Contains(anchor, inline.Children);
                Assert.True(anchor.IsEffectivelyVisible && anchor.IsEffectivelyEnabled);
                Control[] initial = inline.Children.ToArray();
                var positions = Positions();
                int step = bar.SpaceStep;
                int fits = inline.FitPassCount;

                ContextGestures.Click(anchor);
                Popup popup = Assert.Single(window.OpenedPopups, item => ReferenceEquals(item.PlacementTarget, anchor));
                Assert.True(popup.IsOpen);
                Assert.True(anchor.Classes.Contains("popup-open"));
                Assert.Equal(initial, inline.Children);
                Assert.Equal(positions, Positions());
                Assert.Equal(step, bar.SpaceStep);
                Assert.Equal(fits, inline.FitPassCount);
                int closes = 0;
                popup.Closed += (_, _) => closes++;

                BooruReviewTestPlatform.Resize(window, 1200);
                BooruComponentDispatcher.Wait(Task.Delay(TimeSpan.FromSeconds(1)));
                ContextGestures.Settle(window);
                Assert.Equal(0, closes);
                Assert.True(popup.IsOpen);
                Assert.Same(anchor, popup.PlacementTarget);
                Assert.Equal(initial, inline.Children);
                BooruReviewTestPlatform.Resize(window, 1920);
                ContextGestures.Settle(window);
                Assert.Equal(0, closes);

                ContextGestures.Click(anchor);
                Assert.Equal(1, closes);
                Assert.False(anchor.Classes.Contains("popup-open"));
                Assert.DoesNotContain(window.OpenedPopups, item => ReferenceEquals(item.PlacementTarget, anchor));

                ContextGestures.Click(anchor);
                Assert.Contains(window.OpenedPopups, item => ReferenceEquals(item.PlacementTarget, anchor));
                ContextGestures.Click(window, point: new Point(2, window.ClientSize.Height - 2));
                Assert.False(anchor.Classes.Contains("popup-open"));
                Assert.DoesNotContain(window.OpenedPopups, item => ReferenceEquals(item.PlacementTarget, anchor));

                Rect[] Positions() => inline.Children.Append(bar.More!).Where(item => item.IsEffectivelyVisible)
                    .Select(item => new Rect(Assert.IsType<Point>(item.TranslatePoint(default, bar)), item.Bounds.Size)).ToArray();
            }
            finally { ToolbarCustomization.Load(saved); }
        });

    [Fact]
    public void TheReaderFitsRankedStepsAndSelectionActionsKeepTheirLabelsOrMoveToMore() =>
        SavedMediaReaderTests.Run((page, window) =>
        {
            page.ArchiveColumnModePreference = WorkViewSetting.AdvancedName;
            page.OpenGallery = (_, _, _) => Task.CompletedTask;
            page.OpenMediaGallery = (_, _, _) => Task.CompletedTask;
            page.AddToTagQueue = _ => Task.FromResult(string.Empty);
            page.FindSimilarMediaRequested = _ => { };
            page.MediaTilesPreference = true;
            var tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
            var reader = page.FindControl<ActionToolBar>("ReaderToolbar")!;
            var selection = page.FindControl<ActionToolBar>("ReaderMediaActions")!;
            foreach (int width in new[] { 1920, 1280, 800, 1280, 1920 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                tabs.SelectedIndex = 0;
                ContextGestures.Settle(window);
                Assert.Contains(reader.DirectHost!.Children, item => item.Name == "ReaderThreadOpen");
                CheckFit(reader);

                tabs.SelectedItem = page.FindControl<TabItem>("ArchiveMediaTab");
                ContextGestures.Settle(window);
                var tiles = page.FindControl<ListBox>("ArchiveMediaTiles")!;
                tiles.SelectedIndex = 0;
                ContextGestures.Settle(window);
                Assert.Contains(selection.DirectHost!.Children, item => item.Name == "ArchiveMediaSelectionGallery");
                Assert.Contains(selection.GeneratedItems, item => item.IsVisible && item.Name == "ArchiveMediaSelectionQueue");
                CheckFit(selection);
                Control[] paired = selection.GeneratedItems.Where(item => item.IsVisible
                    && WorkViewPolicy.ReaderMediaActionLabels.Always!.Contains(WorkViewElement.GetId(item))
                    && ToolBar.GetOverflowMode(item) != OverflowMode.Never).ToArray();
                Assert.Contains(paired, item => item.Name == "ArchiveMediaSelectionQueue");
                Assert.Contains(paired, item => item.Name == "ArchiveMediaSelectionSimilar");
                Assert.All(paired, item =>
                {
                    if (selection.DirectHost.Children.Contains(item))
                        Assert.True(ReaderToolbarProgressiveLabelsTests.HasLabel(item), item.Name);
                });
                if (width == 1920) Assert.All(paired, item => Assert.Contains(item, selection.DirectHost.Children));
                if (width == 800) Assert.Contains(paired, selection.IsInOverflow);
            }
        });

    [Fact]
    public void TheDownloadsDetailHeadKeepsFittingActionsInlineAndMovesOnlyUnfittingActions() =>
        DownloadWindowFixture.Run(fixture =>
        {
            var thread = DownloadWindowFixture.Thread(1, directory: "offline-fixture");
            fixture.ShowThreads([thread with
            {
                Snapshot = thread.Snapshot with { Content = new ThreadContentStatus(true, DateTimeOffset.UnixEpoch, null, null, 2) }
            }]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.SelectInspectorTab("InspectorPostTab");
            var row = fixture.Find<ActionLabelRow>("InspectorActionRow");
            var more = fixture.Find<Button>("InspectorMoreActions");
            MenuFlyout menu = Assert.IsType<MenuFlyout>(more.Flyout);
            (Button Inline, MenuItem Entry)[] actions =
            [
                Pair("InspectorReadPosts", "InspectorReadMenu"),
                Pair("InspectorCheckButton", "InspectorCheckMenu"),
                Pair("InspectorFolderAction", "InspectorOpenFolderButton"),
                Pair("InspectorBrowserAction", "InspectorOpenBrowserButton")
            ];
            MenuItem gallery = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "InspectorGallery");
            Button read = fixture.Find<Button>("InspectorReadPosts");
            Assert.Same(fixture.Find<StackPanel>("InspectorHeaderButtons"), read.Parent);
            foreach (int width in new[] { 800, 1280, 1920 })
            {
                BooruReviewTestPlatform.Resize(fixture.Window, width);
                fixture.Layout();
                Assert.True(row.IsEffectivelyVisible);
                Assert.True(read.IsEffectivelyVisible);
                Assert.True(gallery.IsVisible);
                Assert.All(actions, action => Assert.True(ActionLabelRow.GetOffered(action.Inline)));
                CheckFit();
            }

            row.MaxWidth = 128;
            fixture.Layout();
            Assert.Contains(actions, action => action.Inline.IsEffectivelyVisible);
            Assert.Contains(actions, action => action.Entry.IsVisible);
            CheckFit();
            row.MaxWidth = double.PositiveInfinity;
            fixture.Layout();
            CheckFit();
            return Task.CompletedTask;

            void CheckFit()
            {
                var shown = row.Children.Where(child => child.IsVisible).ToArray();
                double free = row.Bounds.Width - shown.Sum(child => child.DesiredSize.Width) - ActionLabelRow.ItemGap * (shown.Length - 1);
                foreach ((Button inline, MenuItem entry) in actions)
                {
                    Assert.NotEqual(inline.IsEffectivelyVisible, entry.IsVisible);
                    if (!entry.IsVisible)
                    {
                        Control owner = ReferenceEquals(inline, read) ? fixture.Find<StackPanel>("InspectorHeaderButtons") : row;
                        Assert.True(inline.TranslatePoint(new Point(inline.Bounds.Width, 0), owner)!.Value.X <= owner.Bounds.Width + 0.5);
                        continue;
                    }
                    var content = Assert.IsType<GalleryToolbarActionContent>(inline.Content);
                    Assert.True(MeasureInlineWidth(inline, content) + ActionLabelRow.ItemGap > free - 0.5);
                }
            }

            (Button, MenuItem) Pair(string button, string item) =>
                (fixture.Find<Button>(button), Assert.Single(menu.Items.OfType<MenuItem>(), entry => entry.Name == item));
        });

    private static double MeasureInlineWidth(Button button, GalleryToolbarActionContent content)
    {
        bool showLabel = content.ShowLabel;
        try
        {
            button.IsVisible = true;
            content.ShowLabel = false;
            button.Measure(Size.Infinity);
            return button.DesiredSize.Width;
        }
        finally
        {
            button.IsVisible = false;
            content.ShowLabel = showLabel;
        }
    }

    internal static void CheckFit(ActionToolBar bar)
    {
        Assert.True(bar.IsEffectivelyVisible);
        var host = bar.DirectHost!;
        Assert.InRange(bar.LabelDecisionWidth, host.Bounds.Width - 0.5, host.Bounds.Width + 0.5);
        Control[] actions = bar.GeneratedItems.Where(item => item.IsVisible && !ActionToolBar.IsOmitted(item)).ToArray();
        Panel menu = bar.OverflowHost!;
        Control[] parked = menu.Children.Where(item => item.IsVisible).ToArray();
        Assert.Equal(parked.Length > 0, bar.More!.IsVisible);
        Assert.All(actions, item => Assert.NotEqual(host.Children.Contains(item), bar.IsInOverflow(item)));
        Assert.All(host.Children.Where(child => child.IsVisible), child => Assert.True(child.Bounds.Right <= host.Bounds.Width + 0.5));

        if (bar.UsesLabelPlan)
        {
            Assert.True(bar.StepNeeds[bar.SpaceStep] <= bar.LabelBudget + 0.5);
            Assert.InRange(bar.UnusedWidth, -ActionToolBarPanel.SlotTolerance, double.PositiveInfinity);
            double clearance = Math.Max(bar.OverflowHysteresis, ToolbarLabelTiers.OverflowReturnRoom);
            for (int step = bar.SpaceStep + 1; step <= bar.Steps.Count; step++)
            {
                if (bar.Steps[step - 1].Operation != ToolbarSpaceOperation.Show)
                    clearance = Math.Max(clearance, ToolbarLabelTiers.LabelReturnRoom);
                Assert.True(bar.StepNeeds[step] + clearance > bar.LabelBudget - 0.5);
            }
        }

        foreach (Control candidate in actions.Where(item => bar.IsInOverflow(item)
            && (ToolBar.GetOverflowMode(item) == OverflowMode.AsNeeded || item.GetValue(ActionToolBar.PreferOverflowProperty))))
        {
            double? candidateWidth = null;
            double returnRoom = 0;
            if (bar.UsesLabelPlan)
            {
                int itemIndex = Array.IndexOf(bar.GeneratedItems, candidate);
                int showStep = bar.Steps.ToList().FindIndex(step => step.Item == itemIndex && step.Operation != ToolbarSpaceOperation.Label);
                if (showStep < 0 || !bar.CanBackfillStep(showStep)) continue;
                if (WorkViewElement.GetId(candidate) == "reader.toolbar.copy-post-link"
                    && !actions.Any(other => WorkViewElement.GetId(other) == "archive.header.post-link"
                        && host.Children.Contains(other) && ReaderToolbarProgressiveLabelsTests.HasLabel(other))) continue;
                var widths = bar.GetActionWidths(TopLevel.GetTopLevel(bar)!.RenderScaling)[itemIndex];
                bool paired = bar.Steps[showStep].Operation == ToolbarSpaceOperation.ShowAndLabel;
                candidateWidth = paired ? widths.Text : widths.Icon;
                returnRoom = Math.Max(bar.OverflowHysteresis,
                    paired ? ToolbarLabelTiers.LabelReturnRoom : ToolbarLabelTiers.OverflowReturnRoom);
            }
            double width = 0;
            Control? previous = null;
            foreach (Control item in actions.Where(item => host.Children.Contains(item) || item == candidate))
            {
                double itemWidth;
                if (candidateWidth.HasValue) itemWidth = item == candidate ? candidateWidth.Value : item.DesiredSize.Width;
                else
                {
                    if (item == candidate) ActionToolBarPanel.MarkReduced(item, false);
                    try
                    {
                        item.Measure(Size.Infinity);
                        itemWidth = item.DesiredSize.Width;
                    }
                    finally
                    {
                        if (item == candidate) ActionToolBarPanel.MarkReduced(item, true);
                    }
                }
                width += ActionToolBarPanel.LeadingGap(previous, item) + itemWidth;
                previous = item;
            }
            if (parked.Length > 1) width += bar.MoreWidth();
            Assert.True(width + returnRoom > host.Bounds.Width - 0.5,
                $"{bar.Name}: {candidate.Name} needs a {width} DIP row and {returnRoom} DIP return room in a {host.Bounds.Width} DIP slot.");
        }
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(parked, menu.Children.Where(item => item.IsVisible));
    }
}
