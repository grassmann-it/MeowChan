using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

public sealed class MediaStampBarLayoutTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ListOptInPreservesStringLabelsAndInsertsPreparingActionBeforeApply(bool list)
    {
        MediaStampBar bar = list
            ? new("Fixture", "gallery", (_, _) => { }, () => { }, MediaStampBarLayout.List)
            : new("Fixture", "media", (_, _) => { }, () => { });
        Button prepare = new() { Name = "FixtureSelect", Content = "Select all" };
        if (list) bar.AddPreparingAction(prepare, "media.select-all");
        bar.Show("3 media", 0, null, "Select media first", null, false);

        Panel panel = list ? Assert.IsType<StackPanel>(bar.Children[1]) : Assert.IsType<WrapPanel>(bar.Children[0]);
        Button[] actions = panel.Children.Cast<Button>().ToArray();
        string[] names = list ? ["FixtureTagAll", "FixtureStampAll", "FixtureSelect", "FixtureApply", "FixtureUndo"]
            : ["FixtureTagAll", "FixtureStampAll", "FixtureApply", "FixtureUndo"];
        Assert.Equal(names, actions.Select(button => button.Name));
        Assert.All(actions, button =>
        {
            Assert.IsType<string>(button.Content);
            Assert.Equal(list, button.Classes.Contains("bar-flat"));
            Assert.Equal(list, button.Classes.Contains("panel-row"));
            Assert.Equal(list || button.Name == "FixtureTagAll", button.ContentTemplate != null);
        });
        if (!list) Assert.Equal(CommandCatalog.Get(MediaStampBar.TagAll).Icon, IconButtons.KeyOf(actions[0]));
        Assert.False(actions[^1].IsVisible);
    }

    [Fact]
    public void ListLayoutRowsShareOneRasterOnTheColumnEdge()
    {
        MediaStampBar bar = new("Fixture", "gallery", (_, _) => { }, () => { }, MediaStampBarLayout.List);
        Button prepare = new() { Name = "FixtureSelect", Content = "Select all" };
        bar.AddPreparingAction(prepare, "media.select-all");
        bar.Show("3 media", 0, null, null, null, false);
        bar.ShowStampPreview([]);

        StackPanel rows = Assert.IsType<StackPanel>(bar.Children[1]);
        Assert.Equal(WorkspaceMetrics.Space4, rows.Spacing);
        Assert.All(rows.Children.Cast<Button>(), button =>
        {
            Assert.Equal(WorkspaceMetrics.InputHeight, button.MinHeight);
            Assert.Equal(0, button.Padding.Left);
            Assert.Equal(0, button.Padding.Right);
            Assert.Equal(default, button.Margin);
        });
        TextBlock preview = Assert.IsAssignableFrom<TextBlock>(bar.Children[0]);
        Assert.Equal(default, preview.Margin);
    }
}
