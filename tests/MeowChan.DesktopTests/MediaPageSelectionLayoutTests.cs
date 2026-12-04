using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaPageSelectionLayoutTests
{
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
            Texts.SetLanguage("en");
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
            Assert.Equal(new[] { "MediaSelectionQueue", "MediaSelectionTag", "MediaSelectionGallery", "MediaSelectionCompare", "MediaStampApply", "MediaSelectionAddToAlbum", "MediaSelectionExport", "MediaSelectionContactSheet", "MediaSelectionCopyTable", "MediaSelectionMore" },
                actions.Children.Select(child => child.Name));
            Assert.Equal(0, Grid.GetColumn(actions));
            Assert.Equal(1, Grid.GetColumn((Control)reason.Parent!));
            Assert.Equal(2, Grid.GetColumn(end));
            Assert.Same(count, end.Children.First());
            Assert.False(count.Focusable);
            Assert.False(frame.IsHitTestVisible);
            Assert.Equal(3, Grid.GetColumnSpan(frame));
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(count));

            void Layout()
            {
                foreach (Layoutable child in page.GetVisualDescendants().OfType<Layoutable>().Reverse()) child.InvalidateMeasure();
                page.InvalidateMeasure();
                page.Measure(new Size(width, 900));
                page.Arrange(new Rect(0, 0, width, 900));
            }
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
            Assert.Contains(row, matchScope.GetVisualAncestors());
            if (matchScope.IsEffectivelyVisible)
            {
                Assert.InRange(matchScope.TranslatePoint(default, row)!.Value.X, actions.Bounds.Right, end.Bounds.X - matchScope.Bounds.Width);
            }
            Assert.Equal(0, actions.Bounds.X);
            Assert.True(actions.Bounds.Right <= end.Bounds.X);
            Assert.Equal(row.Bounds.Width, clear.TranslatePoint(new Point(clear.Bounds.Width, 0), row)!.Value.X, 0);
            Assert.Equal(MediaLibraryCatalog.SelectionCount(MediaPage.CounterReserveSample(fixture.Rows.Length)), count.ReserveText);
            double reserved = count.DesiredSize.Width;
            fixture.Grid.Selection.SelectRange(0, 2);
            Layout();
            Assert.Equal(reserved, count.DesiredSize.Width);
            Assert.Equal(32, row.Bounds.Height);
            // Exercise digit boundaries on the actual status control with the four-digit
            // reservation used for larger libraries, without manufacturing thousands of tiles.
            count.ReserveText = MediaLibraryCatalog.SelectionCount(MediaPage.CounterReserveSample(1000));
            count.Text = MediaLibraryCatalog.SelectionCount(1);
            Layout();
            double fourDigitWidth = count.DesiredSize.Width;
            double clearX = clear.TranslatePoint(default, row)!.Value.X;
            foreach (int selected in new[] { 9, 10, 99, 100, 999, 1000 })
            {
                count.Text = MediaLibraryCatalog.SelectionCount(selected);
                Layout();
                Assert.Equal(fourDigitWidth, count.DesiredSize.Width);
                Assert.Equal(32, row.Bounds.Height);
                Assert.Equal(clearX, clear.TranslatePoint(default, row)!.Value.X);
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
        });
    }
}
