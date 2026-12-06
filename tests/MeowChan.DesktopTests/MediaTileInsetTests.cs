using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaTileInsetTests
{
    // UI-H7 (Opus review r14, item 13): the selection surface ran into the container frame and kept 9 dip above the picture against 23 beside it.
    // The card now keeps one inset from the frame and the tile content one inset inside the card, all on the WorkspaceMetrics.Space8 grid.
    [Fact]
    public void TheSelectionCardKeepsOneInsetFromTheFrameAndTheTileKeepsOneInsetInsideTheCard() => BooruComponentDispatcher.Run(() =>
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
        page.ApplyWorkView(WorkView.Barebones, viewChanged: true);
        ((Decorator)fixture.RootControl).Child = null;
        Window window = new() { Content = page, Width = 1200, Height = 750 };
        try
        {
            window.Show();
            fixture.Grid.SelectedIndex = MediaTileEnterTests.Fixture.LocalIndex;
            window.UpdateLayout();

            ListBoxItem item = (ListBoxItem)fixture.Container(MediaTileEnterTests.Fixture.LocalIndex);
            Assert.Equal(new Thickness(0), item.Padding);
            Assert.Equal(new Thickness(WorkspaceMetrics.Space8, 0, WorkspaceMetrics.Space8, 0), item.Margin);

            Border surface = page.GetLogicalDescendants().OfType<Border>().Single(control => control.Name == "MediaGridSurface");
            MediaLibraryTileView tile = item.GetLogicalDescendants().OfType<MediaLibraryTileView>().Single();
            MediaTileView block = tile.GetLogicalDescendants().OfType<MediaTileView>().Single();
            Point card = item.TranslatePoint(default, surface)!.Value;
            Point content = block.TranslatePoint(default, surface)!.Value;
            double frame = surface.BorderThickness.Left;

            // The selection card is inset from the container frame on every anchor edge ("Auswahl eingerückt").
            Assert.Equal(WorkspaceMetrics.Space8, card.X - frame, 0.5);
            Assert.Equal(WorkspaceMetrics.Space8, card.Y - frame, 0.5);
            // The tile content keeps the designed 8 dip on every side of the card ("einheitlicher Innenabstand"),
            // the reserved 3 dip selection bar included in the start side.
            Assert.Equal(WorkspaceMetrics.Space8, content.X - card.X, 0.5);
            Assert.Equal(WorkspaceMetrics.Space8, content.Y - card.Y, 0.5);
            Assert.Equal(WorkspaceMetrics.Space8, card.X + item.Bounds.Width - (content.X + block.Bounds.Width), 0.5);
            Assert.Equal(WorkspaceMetrics.Space8, card.Y + item.Bounds.Height - (content.Y + block.Bounds.Height), 0.5);
        }
        finally { window.Close(); }
    });
}
