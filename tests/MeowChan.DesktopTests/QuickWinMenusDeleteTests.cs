using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop.MediaActions;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// Quick-win package "menus, Delete, Esc" (interaction audit 1.1.0, V8, V9, V14): the pure parts (which media Delete may remove from the queue, the
// catalog contexts, the revision-20 yield) are tested on plain objects; the wiring of the pages (Diagnostics key, Booru cards, Reader strip, filmstrip tile)
// is GUI, so its source is the contract here, as in the other page tests. The Esc behaviour of the Media search field has its page tests in
// MediaTextBreakdownPageTests.
[Collection("Localization")]
public sealed class QuickWinMenusDeleteTests : IDisposable
{
    public QuickWinMenusDeleteTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static string Read(string relative, [CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));

    private static readonly DateTimeOffset Day = DateTimeOffset.UnixEpoch;

    private static MediaLibraryEntry Entry(string thread, char hash, string? directory = "/dir", string? asset = "asset") =>
        new(new ResourceId("4chan", "g", thread), "T" + thread, 1, Day, Day, thread, long.Parse(thread), null, 0, "att-v1:" + new string(hash, 64),
            directory, asset == null ? null : asset + thread, new string(hash, 64), 1, "m" + thread, "original", "n" + thread + ".webm", SavedMediaKind.Video,
            MediaLibraryPresence.Present, false, false);

    // ---- V9: Delete on the media page ----------------------------------------------------------------------------------------

    [Fact]
    public void DeleteRemovesOnlyQueuedMediaAndNamesNothingElse()
    {
        MediaLibraryEntry queued = Entry("1", 'a'), other = Entry("2", 'b'), unsaved = Entry("3", 'c', directory: null, asset: null);
        TagQueueKey key = TagQueueKeys.Of(queued)!.Value;
        HashSet<TagQueueKey> queue = [key];
        Assert.Equal([key], TagQueueActions.RemovableKeys([other, queued, unsaved, queued], queue)); // once each, only queued
        Assert.Empty(TagQueueActions.RemovableKeys([other, unsaved], queue)); // not queued: Delete does nothing
        Assert.Empty(TagQueueActions.RemovableKeys([queued], new HashSet<TagQueueKey>())); // empty queue
        Assert.Empty(TagQueueActions.RemovableKeys([queued], null)); // unreadable queue
        Assert.Empty(TagQueueActions.RemovableKeys([], queue));
    }

    [Fact]
    public void TheSameCommandNowActsInTheMediaGridAndStaysYieldingFromRevisionTwenty()
    {
        CommandDefinition command = CommandCatalog.Get("tagging.remove");
        Assert.Equal("Delete", command.Shortcut);
        Assert.Contains("tagging-list-menu", command.Contexts);
        Assert.Contains("media-grid-keys", command.Contexts);
        Assert.Contains("media", command.ActiveContexts!);
        Assert.Contains("tagging", command.ActiveContexts!);
        Assert.True(EffectiveShortcutBindings.DefaultsRevision >= 20);
        Assert.Contains("tagging.remove", EffectiveShortcutBindings.YieldingDefaultCommandIds);
        foreach (ShortcutPlatform platform in Enum.GetValues<ShortcutPlatform>())
        {
            Assert.True(EffectiveShortcutBindings.YieldsOn("tagging.remove", platform));
            Assert.Empty(EffectiveShortcutBindings.Build(null, platform).Issues);
            Assert.NotEmpty(EffectiveShortcutBindings.Build(null, platform).Display("tagging.remove"));
        }
    }

    [Fact]
    public void ASavedBindingOfAnotherMediaCommandOnDeleteWinsAndDeleteNeverRemovesFiles()
    {
        // A profile that bound Delete to another command of the media grid keeps it; the new default stays unbound.
        string other = CommandCatalog.All.Select(c => c.Id).First(id => id != "tagging.remove" && id.StartsWith("media.", StringComparison.Ordinal)
            && EffectiveShortcutBindings.ContextsOverlap(id, "tagging.remove"));
        ShortcutBindingsSection section = new ShortcutBindingsSection().Set(other, [ShortcutGesture.Parse("Delete")]);
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(section, ShortcutPlatform.Linux);
        Assert.Empty(bindings.Issues.Where(issue => issue.BlocksSave));
        Assert.Equal("Delete", bindings.Display(other));
        // The key handler removes queue entries and nothing else: no file API is in its path.
        string queue = Read("Desktop/Views/Media/MediaPage.Queue.cs");
        string actions = Read("Desktop/TagQueueActions.cs");
        Assert.Contains("RemovableKeys(", queue);
        Assert.Contains("RemoveFromTagQueue", queue);
        Assert.DoesNotContain("File.Delete", queue + actions);
        Assert.DoesNotContain("Directory.Delete", queue + actions);
        Assert.Contains("CommandBindings.Matches(e, \"tagging.remove\")", Read("Desktop/Views/Media/MediaPage.cs"));
    }

    // ---- V14: Diagnostics evaluates the rebindable context-menu command ---------------------------------------------------------

    [Fact]
    public void TheDiagnosticsTablesEvaluateTheRebindableContextMenuCommand()
    {
        CommandDefinition command = CommandCatalog.Get("menu.context-open");
        Assert.Contains("diagnostics-table", command.Contexts);
        Assert.Contains("diagnostics", command.ActiveContexts!);
        string keys = Read("Desktop/Views/Diagnostics/DiagnosticsPage.Interaction.cs");
        Assert.Contains("OpenDiagnosticKeyboardMenu(", keys);
        Assert.Contains("void OpenDiagnosticKeyboardMenu(", Read("Desktop/Views/Diagnostics/DiagnosticsPage.ContextMenus.cs"));
    }

    [Fact]
    public void TheReaderSidebarStripAndTheFilmstripTileOpenTheMediaMenuOfTheirOwnMedium() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using var first = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
            byte[] alternateBytes = [.. await File.ReadAllBytesAsync(first.Asset.Path), 0];
            using var second = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false,
                image: alternateBytes, fileName: "second.png");
            ArchivedThreadView original = RateAndTagWindowFixture.View(first);
            CapturedPost post = original.Posts[0] with { Attachments = [first.Attachment, second.Attachment with { Position = 1 }] };
            ArchivedThreadView thread = new(original.Summary, [post, original.Posts[1]], [first.Directory, second.Directory], decimalPostOrder: true);
            await RateAndTagWindowFixture.SeedAsync(profile.Path, thread);
            GalleryEntry[] entries = GallerySelection.Build(thread, [first.Snapshot, second.Snapshot]).Entries
                .OrderBy(entry => entry.EntryKey.AttachmentPosition).ToArray();
            Assert.Equal(new[] { first.Asset.AssetId, second.Asset.AssetId }, entries.Select(entry => entry.Asset.AssetId));
            await CheckReaderAsync();
            await CheckGalleryAsync();

            async Task CheckReaderAsync()
            {
                ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token), (_, _) => Task.CompletedTask, _ => { },
                    (path, _) => Task.FromResult(path == first.Directory ? first.Snapshot : second.Snapshot)) { IsAvailable = true };
                page.ApplyReaderMediaPreferences(ReaderMediaPreferences.Default with { Sidebar = true });
                page.IsArchiveFavorite = entry => entry.Asset.AssetId == second.Asset.AssetId;
                List<GalleryEntry> toggles = [];
                page.ToggleArchiveFavoriteAsync = entry => { toggles.Add(entry); return Task.CompletedTask; };
                Window window = new() { Content = page, Width = 1600, Height = 880 };
                try
                {
                    window.Show();
                    window.PlatformImpl!.Activated?.Invoke();
                    await page.LoadThreadAsync(thread.Summary.Id, preparedThread: thread);
                    await page.MediaLoadTask;
                    page.FindControl<ListBox>("ArchivePosts")!.SelectedIndex = 0;
                    if (page.MediaSidebar is not { IsEffectivelyVisible: true }) page.ToggleMediaSidebar();
                    // r93: the reader's stage has no filmstrip; › on the shared bar shows the post's second file and "…" opens its menu.
                    await BooruTestSupport.WaitAsync(() =>
                    {
                        window.UpdateLayout();
                        return page.MediaSidebar is { StageBar: { } bar } && bar.Next.IsEnabled && bar.Position.Text == "1 / 2";
                    }, "the reader stage bar at the first of two files");
                    ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                    Assert.False(sidebar.StripVisible);
                    MediaStageBar stageBar = sidebar.StageBar!;
                    stageBar.Next.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await BooruTestSupport.WaitAsync(() =>
                    {
                        window.UpdateLayout();
                        return page.MediaSidebarIndex == 1 && stageBar.Position.Text == "2 / 2" && page.MediaSidebarTask.IsCompleted;
                    }, "the second file on the reader stage");
                    stageBar.More!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    ContextMenu menu = Assert.IsType<ContextMenu>(page.ArchiveMediaMenu);
                    Assert.True(menu.IsOpen);
                    Assert.Equal(MediaMenuTarget.Of(entries[1]), page.ArchiveMediaMenuSession?.Target);

                    SelectFavorite(menu);
                    await BooruTestSupport.WaitAsync(() => toggles.Count > 0, "the reader stage favorite write");
                    Assert.Equal(entries[1].EntryKey, Assert.Single(toggles).EntryKey);
                }
                finally
                {
                    page.EndLifetime();
                    window.Close();
                }

            }

            async Task CheckGalleryAsync()
            {
                GalleryViewer viewer = new() { ReadMediaMenuFavorite = entry => entry.Asset.AssetId == second.Asset.AssetId };
                Window window = new() { Content = viewer, Width = 1440, Height = 840 };
                List<GalleryEntry> toggles = [];
                List<(GalleryEntry Entry, Control Anchor)> rated = [];
                viewer.FavoriteToggleRequested += toggles.Add;
                viewer.RateAndTagTileRequested += (entry, anchor) => rated.Add((entry, anchor));
                try
                {
                    window.Show();
                    viewer.SetLayoutChoice(GalleryChromeMode.View, new GalleryLayoutChoice(Filmstrip: true));
                    viewer.SetPosition("1 / 2", previous: false, next: true);
                    await viewer.ShowAsync(entries[0], entries, revision: 1, CancellationToken.None);
                    ContextGestures.Settle(window);
                    Assert.True(viewer.Filmstrip.IsEffectivelyVisible);
                    Control tile = Assert.IsAssignableFrom<Control>(viewer.Filmstrip.TileControl(1));
                    Assert.True(viewer.Filmstrip.TryRequestTileContext(tile));
                    ContextMenu menu = Assert.IsType<ContextMenu>(viewer.MediaMenu);
                    Assert.True(menu.IsOpen);
                    Assert.Equal(MediaMenuTarget.Of(entries[1]), viewer.MediaMenuSession?.Target);
                    Assert.Same(entries[0], viewer.CurrentEntry);

                    SelectFavorite(menu);
                    Assert.Same(entries[1], Assert.Single(toggles));

                    Assert.True(viewer.Filmstrip.TryRequestTileContext(tile));
                    ContextMenu reopened = Assert.IsType<ContextMenu>(viewer.MediaMenu);
                    Assert.True(reopened.IsOpen);
                    MenuProbe.Entry rate = Assert.Single(MenuProbe.Entries(reopened), item => item.Id == "media.rating.edit");
                    Assert.True(rate.Enabled);
                    rate.Activate();
                    (GalleryEntry entry, Control anchor) = Assert.Single(rated);
                    Assert.Same(entries[1], entry);
                    Assert.Same(viewer.Filmstrip, anchor);
                    Assert.Same(entries[0], viewer.CurrentEntry);
                }
                finally
                {
                    await viewer.DisposeAsync();
                    window.Close();
                }
            }

            static void SelectFavorite(ContextMenu menu)
            {
                MenuProbe.Entry favorite = Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == "favorites.toggle");
                Assert.True(favorite.Enabled);
                Assert.Equal(Texts.T("viewer.favorite.remove"), Avalonia.Automation.AutomationProperties.GetName(favorite.Item));
                Assert.True(favorite.HasIcon(WorkspaceIcons.HeartFilled));
                favorite.Activate();
            }
        });
}
