using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaMenuLayoutTests
{
    private static MenuItem Row(string id) => new() { Header = id, Tag = id };
    private static string[] Values(IEnumerable<object> rows) =>
        rows.Select(row => row is MenuItem item ? (string)item.Tag! : "|").ToArray();

    [Theory]
    [InlineData((int)MediaMenuSurface.ArchiveInline)]
    [InlineData((int)MediaMenuSurface.ArchiveTable)]
    [InlineData((int)MediaMenuSurface.ArchiveTiles)]
    [InlineData((int)MediaMenuSurface.ArchiveThreadPreview)]
    [InlineData((int)MediaMenuSurface.QuotePreview)]
    [InlineData((int)MediaMenuSurface.MediaPage)]
    [InlineData((int)MediaMenuSurface.Inspector)]
    [InlineData((int)MediaMenuSurface.Gallery)]
    [InlineData((int)MediaMenuSurface.GalleryFilmstrip)]
    [InlineData((int)MediaMenuSurface.NativeVideoOverlay)]
    [InlineData((int)MediaMenuSurface.Watcher)]
    public void EverySharedSurfaceUsesDeclaredOrderAndRetainsItsCommands(int surfaceNumber) => Run(() =>
    {
        var surface = (MediaMenuSurface)surfaceNumber;
        MenuItem[] commands =
        [
            Row("media.copy-file-name"), Row("media.copy-file"), Row("media.show-in-folder"), Row("media.copy-path"),
            Row("media.details"), Row("media.rating.edit"), Row("media.queue.add"), Row("favorites.toggle"),
            Row("media.menu.reverseSearch.lens"), Row("media.similar.find"), Row("media.menu.reverseSearch.saucenao"),
            Row("media.menu.reverseSearch.iqdb"), Row("booru.media.openPost"), Row("media.open-external"),
            Row("gallery.open"), Row("media.export-original")
        ];
        commands[3].IsEnabled = false;
        Layout(commands, surface, MediaMenuVariant.Standard,
            ["gallery.open", "favorites.toggle", "media.rating.edit", "media.queue.add", "|", "media.export-original",
             "media.show-in-folder", "media.open-external", "media.details", "|", "booru.media.openPost",
             "|", "media.menu.group.copy", "media.menu.group.search"]);
    });

    [Fact]
    public void TaggingStartsWithTheWorkflowAndEndsWithRemoval() => Run(() =>
    {
        MenuItem[] rows = ("tagging.remove media.copy-file-name media.copy-path media.copy-file " +
            "media.details media.export-original media.show-in-folder media.open-external booru.media.openPost " +
            "tagging.move-last tagging.move-down tagging.move-up tagging.move-first tagging.group.new tagging.group.remove " +
            "tagging.mark-skipped tagging.mark-open tagging.mark-done tagging.show-in-media gallery.show-in-thread " +
            "favorites.toggle media.rating.edit tags.quick.stamp-apply tagging.continue-here gallery.open").Split().Select(Row).ToArray();
        Layout(rows, MediaMenuSurface.Tagging, MediaMenuVariant.Standard,
            ["tagging.continue-here", "gallery.open", "media.rating.edit", "tags.quick.stamp-apply", "|",
             "tagging.mark-done", "tagging.mark-open", "tagging.mark-skipped", "|", "favorites.toggle", "gallery.show-in-thread",
             "tagging.show-in-media", "|", "tagging.menu.group.order", "media.fact.file", "media.menu.group.copy", "|", "tagging.remove"]);
    });

    [Fact]
    public void BooruKeepsThePostActionsAheadOfTheSavedFile() => Run(() =>
    {
        MenuItem[] rows = ("booru.menu.load booru.menu.show-in-media gallery.open booru.media.openPost booru.media.copyPost " +
            "media.copy-booru-tags media.menu.reverseSearch.saucenao media.menu.reverseSearch.iqdb " +
            "media.menu.reverseSearch.lens booru.menu.fold-tags").Split().Select(Row).ToArray();
        Layout(rows, MediaMenuSurface.Booru, MediaMenuVariant.Standard,
            ["gallery.open", "booru.menu.load", "booru.menu.show-in-media", "|", "booru.media.openPost", "booru.media.copyPost",
             "|", "media.copy-booru-tags", "|", "media.menu.group.search", "|", "booru.menu.fold-tags"]);
        MenuItem[] saved = rows.Where(row => row.Tag is not "booru.menu.load").Select(row => Row((string)row.Tag!))
            .Concat("media.copy-file media.copy-path media.copy-file-name favorites.toggle media.rating.edit media.export-original"
                .Split().Select(Row)).ToArray();
        Layout(saved, MediaMenuSurface.Booru, MediaMenuVariant.SavedBooru,
            ["gallery.open", "booru.menu.show-in-media", "booru.media.openPost", "|", "media.menu.group.copy",
             "media.menu.group.search", "|", "favorites.toggle", "media.rating.edit", "media.export-original", "|", "booru.menu.fold-tags"]);
    });

    [Fact]
    public void StageKeepsVideoFirstAndCloseLastWhileViewGroupsThreeActions() => Run(() =>
    {
        MenuItem video = Row("media.stage.video");
        video.ItemsSource = new[] { Row("video.play-pause"), Row("video.mute"), Row("video.loop") };
        MenuItem[] rows =
        [
            video, Row("detail.stageClose"), Row("gallery.open"), Row("media.details"), Row("media.sections.info"),
            Row("media.stage.overflow.media.post.toggle"), Row("media.sidebar.showAllTags")
        ];
        Layout(rows, MediaMenuSurface.Inspector, MediaMenuVariant.Stage,
            ["media.stage.video", "|", "gallery.open", "|", "media.details", "|", "view.name", "|", "detail.stageClose"]);
    });

    [Fact]
    public void MediaSelectionStartsWithItsCountAndEndsWithTrash() => Run(() =>
    {
        MenuItem[] rows = ("media.menu.note media.copy-file-name media.selection.compare media.selection.gallery media.queue.add " +
            "media.rating.edit favorites.toggle media.export-original booru.md5.batch.selected media.trash").Split().Select(Row).ToArray();
        Layout(rows, MediaMenuSurface.MediaPage, MediaMenuVariant.MediaSelection,
            ["media.menu.note", "|", "media.selection.gallery", "favorites.toggle", "media.rating.edit", "media.queue.add",
             "media.selection.compare", "|", "media.export-original", "media.copy-file-name", "|", "booru.md5.batch.selected",
             "|", "media.trash"]);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void NamedChoicesAppearDirectlyUntilThereAreThreeTargets(int count) => Run(() =>
    {
        ContextMenuBuilder children = new();
        for (int i = 0; i < count; i++)
            children.Item("choice." + i, "target_" + i, () => { }, available: false, reason: "busy", icon: "tag");
        var builder = new ContextMenuBuilder().Choices("choices", "Group", children.ToModel(), "tag");
        var level = builder.ComposeItems().OfType<MenuItem>().ToArray();
        if (count < 3)
        {
            Assert.Equal(count, level.Length);
            Assert.All(level, row =>
            {
                string expected = Texts.T("menu.inlineChoice", "Group", "target_" + ((string)row.Tag!)[^1]);
                Assert.Equal(expected, AutomationProperties.GetName(row));
                Assert.Equal("busy", AutomationProperties.GetHelpText(row));
                Assert.Empty(row.Items);
            });
        }
        else
            Assert.Equal(new[] { "choice.0", "choice.1", "choice.2" }, Values(Assert.Single(level).Items));
    });

    [Fact]
    public void HiddenRowsDoNotCreateASubmenuAndUnknownRowsRemainDirect() => Run(() =>
    {
        MenuItem hidden = Row(MediaSourceMenu.CopyMd5Id);
        hidden.IsVisible = false;
        MenuItem unknown = Row("custom-action");
        Assert.False(MediaMenuLayout.HasDeclaredPosition(unknown));
        var layout = MediaMenuLayout.Arrange([Row("media.copy-path"), unknown, Row("media.copy-file-name"), hidden],
            MediaMenuSurface.MediaPage, MediaMenuVariant.Standard);
        Assert.Equal(new[] { "custom-action", "|", "media.copy-path", "media.copy-file-name", MediaSourceMenu.CopyMd5Id }, Values(layout));
    });

    /// <summary>Menu icons are application assets and menu items belong to the UI thread.</summary>
    private static void Run(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        test();
    });

    private static void Layout(MenuItem[] input, MediaMenuSurface surface, MediaMenuVariant variant, string[] expected)
    {
        Assert.All(input, row => Assert.True(MediaMenuLayout.HasDeclaredPosition(row), row.Tag?.ToString()));
        IReadOnlyList<Control> layout = MediaMenuLayout.Arrange(input, surface, variant);
        Assert.Equal(expected, Values(layout));
        MenuItem[] top = layout.OfType<MenuItem>().ToArray();
        MenuItem[] all = top.SelectMany(item => MediaMenuBuilder.MenuItems(item).Prepend(item)).ToArray();
        Assert.InRange(top.Count(MediaMenuLayout.IsCommand), 1, 18);
        Assert.All(all.Where(item => item.ItemCount > 0),
            item => Assert.True(item.Items.OfType<MenuItem>().Count(MediaMenuLayout.IsCommand) >= 3, item.Tag?.ToString()));
        Assert.All(input, item => Assert.Contains(item, all));
        Assert.DoesNotContain(all, row => row.Tag is "workview.more" or "media.menu.group.show" or "media.menu.group.thread");
    }
}
