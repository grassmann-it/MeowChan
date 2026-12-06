using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaSelectionTagSessionTests
{
    private static readonly DateTimeOffset Day = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static MediaLibraryEntry Entry(string thread, char hash, int captured = 0, bool missing = false) =>
        new(new ResourceId("s", "b", thread), "T" + thread, 1, Day, Day.AddHours(captured), "1", 1, null, 0,
            "att-v1:" + new string(hash, 64), missing ? null : "/dir/" + thread, missing ? null : "asset-" + thread,
            missing ? null : new string(hash, 64), missing ? null : 1, "m1", "original", "f" + thread + ".png", SavedMediaKind.Image,
            missing ? MediaLibraryPresence.Missing : MediaLibraryPresence.Present, false, false);

    private static MediaSelectionTagSession Session(PrivateTagStore store, IReadOnlyList<MediaTagCandidate> candidates,
        Func<PrivateTagLoadSnapshot>? load = null) => new(candidates,
        load ?? (() => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null)),
        (name, subjects, revision, token) => Task.FromResult(store.DefineAndSetMediaSubjects(name, subjects.ToArray(), revision, token)),
        (tag, subjects, assigned, revision, token) => Task.FromResult(store.SetMediaSubjects(tag, subjects.ToArray(), assigned, revision, token)));

    // A tile of equal bytes in three threads (e, d, c by capture time) plus one unsaved tile.
    private static (IReadOnlyList<MediaTagCandidate> Candidates, MediaLibraryEntry[] Group) Selection()
    {
        MediaLibraryEntry a = Entry("a", 'e', 3), b = Entry("b", 'e', 2), c = Entry("c", 'e', 1), gone = Entry("d", 'd', missing: true);
        MediaLibraryEntry[] all = [a, b, c, gone];
        IReadOnlyList<MediaLibraryTile> tiles = MediaLibraryGrouping.Build(all, all, MediaLibrarySort.ByThread, includeMissing: true);
        return (MediaLibraryTagging.Candidates(tiles), [a, b, c]);
    }

    [Fact]
    public void OccurrenceRowsAreLazyAndUseTheCurrentSessionOnEveryExpansion() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        (IReadOnlyList<MediaTagCandidate> candidates, MediaLibraryEntry[] group) = Selection();
        TaskCompletionSource allowWrite = new();
        int writes = 0;
        MediaSelectionTagSession session = new(candidates, () => new(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
            async (name, subjects, revision, token) =>
            {
                writes++;
                await allowWrite.Task;
                return store.DefineAndSetMediaSubjects(name, subjects.ToArray(), revision, token);
            },
            (tag, subjects, assigned, revision, token) => Task.FromResult(store.SetMediaSubjects(tag, subjects.ToArray(), assigned, revision, token)));
        using MediaSelectionTagDialog dialog = new(session, tiles: 2);
        Expander frame = Assert.Single(dialog.GetLogicalDescendants().OfType<Expander>(), item => item.Name == "MediaSelectionOccurrencesExpander");
        int[] indices = Enumerable.Range(0, candidates.Count).ToArray();
        int blocked = indices.Single(index => candidates[index].Subject == null);
        int[] initiallyChosen = indices.Where(session.IsChosen).ToArray();
        int first = initiallyChosen[0], second = initiallyChosen[1];

        Assert.False(frame.IsExpanded);
        Assert.Empty(dialog.OccurrenceBoxes); // The eager dialog already has four CheckBoxes here.
        Assert.Equal(Texts.T("media.selection.tag.occurrences", 3, 4), frame.Header);
        Assert.True(dialog.AddButton.IsEnabled);
        try
        {
            dialog.Input.Text = "picked";
            dialog.AddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(session.Busy);
            Assert.False(dialog.AddButton.IsEnabled);
            Assert.Equal(1, writes);
            Assert.Empty(dialog.OccurrenceBoxes);

            frame.IsExpanded = true;
            IReadOnlyList<CheckBox> rows = dialog.OccurrenceBoxes;
            Assert.Equal(candidates.Count, rows.Count);
            for (int index = 0; index < rows.Count; index++) Assert.Equal(index != blocked, rows[index].IsChecked == true);
            Assert.All(rows, box => Assert.False(box.IsEnabled));

            frame.IsExpanded = false;
            allowWrite.SetResult();
            await BooruTestSupport.WaitAsync(() => dialog.AddButton.IsEnabled, "the batch tag write to finish");
            PrivateTagStoreSnapshot stored = store.ReadSnapshot();
            Assert.Equal(3, stored.MediaAssignments.Count);
            Assert.All(group, entry => Assert.Equal("picked", Assert.Single(stored.TagsOf(MediaLibraryFilterEngine.TagTarget(entry)!)).Name.Display));
            Assert.Empty(stored.ThreadAssignments);
            Assert.All(rows, box => Assert.False(box.IsEnabled)); // Hidden rows were not refreshed.

            frame.IsExpanded = true;
            Assert.False(rows[blocked].IsEnabled);
            Assert.True(rows[first].IsEnabled);
            rows[first].IsChecked = false;
            frame.IsExpanded = false;
            session.Choose(second, false);
            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("media.selection.tag.occurrences", 1, 4), frame.Header);
            Assert.True(rows[second].IsChecked == true); // The session changed, but its hidden checkbox did not.

            frame.IsExpanded = true;
            IReadOnlyList<CheckBox> reopened = dialog.OccurrenceBoxes;
            Assert.Equal(rows.Count, reopened.Count);
            for (int index = 0; index < rows.Count; index++)
            {
                Assert.Same(rows[index], reopened[index]);
                Assert.Equal(index != blocked && index != first && index != second, rows[index].IsChecked == true);
                Assert.Equal(index != blocked, rows[index].IsEnabled);
                Assert.Equal(MediaSelectionTagDialog.Describe(candidates[index]), AutomationProperties.GetName(rows[index]));
            }
            Assert.Single(session.Chosen);
            Assert.Equal(1, writes);
        }
        finally { allowWrite.TrySetCanceled(); }
    });

    [Fact]
    public async Task EveryTaggableOccurrenceIsChosenByDefaultAndADeselectedOneIsLeftAlone()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        (IReadOnlyList<MediaTagCandidate> candidates, MediaLibraryEntry[] group) = Selection();
        MediaSelectionTagSession session = Session(store, candidates);

        Assert.Equal(4, candidates.Count);
        Assert.Equal(3, session.Chosen.Count); // the unsaved tile cannot be tagged and is not chosen
        session.Choose(candidates.Count - 1, true);
        Assert.Equal(3, session.Chosen.Count); // ... and cannot be chosen either
        int middle = candidates.ToList().FindIndex(item => item.Entry == group[1]);
        session.Choose(middle, false);

        await session.AddAsync(" cute ");

        PrivateTagStoreSnapshot stored = store.ReadSnapshot();
        Assert.Null(session.MessageKey);
        Assert.True(session.Changed);
        Assert.Equal("cute", Assert.Single(stored.TagsOf(MediaLibraryFilterEngine.TagTarget(group[0])!)).Name.Display);
        Assert.Empty(stored.TagsOf(MediaLibraryFilterEngine.TagTarget(group[1])!));
        Assert.Equal("cute", Assert.Single(stored.TagsOf(MediaLibraryFilterEngine.TagTarget(group[2])!)).Name.Display);
        Assert.Equal(2, stored.MediaAssignments.Count);
        Assert.Equal(2, Assert.Single(session.Removable()).Count);
    }

    [Fact]
    public async Task RemovingTouchesOnlyChosenOccurrencesThatHaveTheTag()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        (IReadOnlyList<MediaTagCandidate> candidates, MediaLibraryEntry[] group) = Selection();
        TagId red = store.Define("red").Tag;
        store.SetMedia(red, MediaLibraryFilterEngine.TagTarget(group[0])!, true);
        store.SetMedia(red, MediaLibraryFilterEngine.TagTarget(group[1])!, true);
        store.SetThread(red, group[2].Thread, true);
        MediaSelectionTagSession session = Session(store, candidates);
        session.Choose(candidates.ToList().FindIndex(item => item.Entry == group[1]), false);

        Assert.Equal(1, Assert.Single(session.Removable()).Count); // only the first occurrence is chosen and carries it
        await session.RemoveAsync(red);

        PrivateTagStoreSnapshot stored = store.ReadSnapshot();
        Assert.Empty(stored.TagsOf(MediaLibraryFilterEngine.TagTarget(group[0])!));
        Assert.Equal(red, Assert.Single(stored.TagsOf(MediaLibraryFilterEngine.TagTarget(group[1])!)).Id); // deselected, so it keeps the tag
        Assert.Equal(red, Assert.Single(stored.TagsOf(group[2].Thread)).Id); // thread tags are never touched
    }

    [Fact]
    public async Task AStaleViewAndAVanishedTagAreExplainedAndWriteNothing()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        (IReadOnlyList<MediaTagCandidate> candidates, MediaLibraryEntry[] group) = Selection();
        TagId red = store.Define("red").Tag, doomed = store.Define("doomed").Tag;
        MediaSelectionTagSession session = Session(store, candidates);

        store.Define("other"); // tags changed after the dialog looked
        await session.AddExistingAsync(red);
        Assert.Equal("tags.error.stale", session.MessageKey);
        Assert.Empty(store.ReadSnapshot().MediaAssignments);
        Assert.False(session.Changed);

        await session.AddExistingAsync(red); // the dialog reloaded; the retry works
        Assert.Null(session.MessageKey);
        Assert.Equal(3, store.ReadSnapshot().MediaAssignments.Count);

        store.Delete(doomed); // the deletion is also a change after the dialog looked ...
        await session.AddExistingAsync(doomed);
        Assert.Equal("tags.error.stale", session.MessageKey);
        await session.AddExistingAsync(doomed); // ... and a click on its leftover button on the fresh view finds no such tag
        Assert.Equal("tags.manage.error.gone", session.MessageKey);
        Assert.Equal(3, store.ReadSnapshot().MediaAssignments.Count);
    }

    [Fact]
    public async Task AnUnavailableTagIndexAndAnEmptyChoiceChangeNothing()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        (IReadOnlyList<MediaTagCandidate> candidates, _) = Selection();
        int writes = 0;
        MediaSelectionTagSession unavailable = new(candidates, () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Unavailable, null, "broken"),
            (name, subjects, revision, token) => { writes++; return Task.FromResult(store.DefineAndSetMediaSubjects(name, subjects.ToArray(), revision, token)); },
            (tag, subjects, assigned, revision, token) => { writes++; return Task.FromResult(store.SetMediaSubjects(tag, subjects.ToArray(), assigned, revision, token)); });

        await unavailable.AddAsync("red");
        Assert.Null(unavailable.Snapshot);
        Assert.Equal(0, writes);

        MediaSelectionTagSession session = Session(store, candidates);
        session.ChooseAll(false);
        await session.AddAsync("red");
        Assert.Equal("media.selection.tag.noneChosen", session.MessageKey);
        Assert.Empty(store.ReadSnapshot().Tags);
    }
}
