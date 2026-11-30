using Avalonia.Controls;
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
            Assert.Equal(list, button.ContentTemplate != null);
        });
        Assert.False(actions[^1].IsVisible);
    }
}
