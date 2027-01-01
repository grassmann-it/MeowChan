using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaStampScopeTests
{
    // The gallery's album dialog edits the albums while the media grid is filtered by one of them (D7): the grid follows the stored album.
    [Fact]
    public void AnAlbumEditedBehindTheScopedGridIsFollowedAndAGoneAlbumEndsTheScope() => WithProfile(async (window, _, _) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        MediaAlbumMemberKey first = new(new string('a', 64), 10, null, null), second = new(new string('b', 64), 20, null, null);
        SavedMediaAlbum album = new(Guid.NewGuid(), "Scoped album", [first, second]);
        typeof(MediaPage).GetMethod("ChangeAlbumScope", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(page, [album]);
        await page.PresentTask;
        Button scope = Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == "MediaAlbumScope");
        Assert.True(scope.IsVisible);

        Assert.False(page.RefreshAlbumScope([album]));
        Assert.True(page.RefreshAlbumScope([album with { Members = [first] }]));
        await page.PresentTask;
        Assert.Equal([first], page.ScopedAlbumForTests!.Members);
        Assert.True(scope.IsVisible);

        Assert.True(page.RefreshAlbumScope([]));
        await page.PresentTask;
        Assert.Null(page.ScopedAlbumForTests);
        Assert.False(scope.IsVisible);
        Assert.False(page.RefreshAlbumScope([]));
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ShowOnlyThreadsPresentsTheFinalFilterOnce(bool background, bool emptySet) => WithProfile(async (window, _, fixture) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        page.BackgroundPresentEntries = background ? 0 : int.MaxValue;
        typeof(MediaPage).GetMethod("ChangeAlbumScope", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(page, [new SavedMediaAlbum(Guid.NewGuid(), "Scoped album", [])]);
        await page.PresentTask;
        Button album = Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == "MediaAlbumScope");
        Assert.True(album.IsVisible);

        page.NameFilter.Text = "in:title type:image old search";
        Assert.True(page.SubmitQuery());
        await page.PresentTask;
        Assert.Contains(page.FilterTerms, term => term.Field == MediaFilterField.In);
        Assert.Contains(page.FilterTerms, term => term.Field == MediaFilterField.Type);
        Assert.Contains(page.FilterTerms, term => term.Field == MediaFilterField.Name);
        page.NameFilter.Debounce = TimeSpan.FromMinutes(1);
        page.NameFilter.Text = "pending edit";
        Assert.True(page.NameFilter.IsQueryPending);

        int started = page.PresentRunCount, published = page.PresentCount;
        ResourceId thread = fixture.Entries[0].Key.Thread;
        MediaThreadSet target = new(emptySet ? [] : [thread], MediaThreadSetOrigin.ArchiveSearch);
        page.ShowOnlyThreads(target);
        await page.PresentTask;

        Assert.Equal(background ? 1 : 0, page.PresentRunCount - started);
        Assert.Equal(1, page.PresentCount - published);
        Assert.False(album.IsVisible);
        Assert.Equal(string.Empty, page.NameFilter.Text);
        Assert.False(page.NameFilter.IsQueryPending);
        MediaFilterTerm only = Assert.Single(page.FilterTerms);
        Control chip = Assert.Single(page.FilterChips.Children);
        Assert.Equal(MediaFilterField.Threads, only.Field);
        Assert.Same(target, only.ThreadSet);
        Assert.Contains(MediaPage.ThreadSetChipText(target), AutomationProperties.GetName(chip));
        if (emptySet) Assert.Empty(page.Tiles);
        else Assert.Equal(thread, Assert.Single(page.Tiles).Entry.Thread);

        ResourceId imageboard = new("4chan", "g", "123");
        foreach (string title in new[] { "Explicit title", string.Empty })
        {
            started = page.PresentRunCount;
            published = page.PresentCount;
            page.ShowOnlyThread(imageboard, title);
            await page.PresentTask;
            Assert.Equal(background ? 1 : 0, page.PresentRunCount - started);
            Assert.Equal(1, page.PresentCount - published);
            Assert.Equal(imageboard, Assert.Single(page.FilterTerms).Resource);
            string label = title.Length > 0 ? title : Texts.T("reader.postNumber", imageboard.Thread);
            Assert.Contains(Texts.T("media.filter.threadChip", label), AutomationProperties.GetName(Assert.Single(page.FilterChips.Children)));
        }
        page.NameFilter.Text = "new search";
        Assert.DoesNotContain(page.FilterTerms, term => term.Field == MediaFilterField.In);
    });

    [Fact]
    public void LiveContentWithdrawalClearsTheOpenGalleryAndThreadDock() => WithProfile(async (window, session, fixture) =>
    {
        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, fixture.Entries[2], fixture.Entries[0]);
        GalleryThreadTagSection section = Assert.Single(viewer.GetVisualDescendants().OfType<GalleryThreadTagSection>());
        Assert.NotNull(section.Model);
        Image picture = ById<Image>(viewer, "GalleryImage");
        await BooruTestSupport.WaitAsync(() => picture.Source != null, "the admitted gallery image");

        SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
        session.LocalMediaContent.Publish(session.ReadLocalMediaContentProfile());
        await viewer.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Null(picture.Source);
        Assert.Null(section.Model);
        await BooruTestSupport.WaitAsync(() => !ById<ContentControl>(window, "GalleryHost").IsVisible, "the revoked gallery to close");
        await window.GalleryCleanupTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        Assert.Null(picture.Source);
    }, ceiling: BooruPostClaimRating.Explicit);

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void OpenGalleryThreadDockChecksCurrentContentForAddAndRemove(bool add, bool revoked) => WithProfile(async (window, session, fixture) =>
    {
        GalleryEntry target = fixture.Entries[2];
        ResourceId thread = target.Key.Thread;
        TagId existing = (await session.DefinePrivateTagAsync("existing thread tag")).Tag;
        await session.SetThreadTagAsync(existing, thread, true);
        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, target, fixture.Entries[0]);
        GalleryThreadTagSection section = Assert.Single(viewer.GetVisualDescendants().OfType<GalleryThreadTagSection>());
        GalleryThreadTagModel model = Assert.IsType<GalleryThreadTagModel>(section.Model);
        Assert.Equal(thread, model.Thread);
        Assert.True(section.Input.IsEffectivelyEnabled && section.Input.IsEffectivelyVisible);
        long revision = Snapshot(session).Revision;

        if (revoked) SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
        Assert.Same(model, section.Model);
        Assert.Equal(2, viewer.Filmstrip.Count);
        TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void Updated()
        {
            if (!model.Busy) finished.TrySetResult();
        }
        model.Updated += Updated;
        try
        {
            if (add)
            {
                TextBox editor = Assert.Single(section.Input.GetVisualDescendants().OfType<TextBox>());
                Assert.True(editor.Focus());
                section.Input.Text = "new-thread-tag";
                section.Input.Dismiss();
                editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = editor });
            }
            else Click(Assert.Single(section.ChipButtons));
            await finished.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
        }
        finally { model.Updated -= Updated; }

        PrivateTagStoreSnapshot after = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
        Assert.Equal(revoked ? "tags.media.error.unavailable" : null, model.MessageKey);
        Assert.Equal(revoked ? revision : revision + 1, after.Revision);
        Assert.Equal(add || revoked, after.TagsOf(thread).Any(tag => tag.Id == existing));
        Assert.Equal(add && !revoked, after.TagsOf(thread).Any(tag => tag.Name.Display == "new-thread-tag"));
        Assert.Equal(add && !revoked, after.Tags.Any(tag => tag.Name.Display == "new-thread-tag"));
        Assert.Empty(after.TagsOf(fixture.Entries[0].Key.Thread));
    }, ceiling: BooruPostClaimRating.Explicit);

    [Fact]
    public void MediaPageUsesTheFilteredAndAdmittedTilesAndUndoesOneFrozenRun() => WithProfile(async (window, session, fixture) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        page.ApplyWorkView(WorkView.Barebones, viewChanged: true);
        Assert.Contains("media.toolbar.tag-all", page.HeaderMoreIds);
        page.ApplyWorkView(WorkView.Simple, viewChanged: true);
        TextBlock scope = ById<TextBlock>(page, "MediaMatchesScope");
        Assert.Equal(5, page.StampScopeTotal);
        Assert.Equal(Texts.T("media.matches.taggable", "3", "5"), scope.Text);
        Button more = ById<Button>(page, "MediaMore");
        Assert.True(more.IsEffectivelyVisible);
        page.SetFocusMode(true);
        Assert.True(page.IsFocusMode);
        Assert.False(more.IsEffectivelyVisible);
        page.SetFocusMode(false);
        Assert.True(more.IsEffectivelyVisible);
        Assert.Null(page.AddFilterTerm(MediaFilterTerm.Flag(MediaFilterField.Favorite)));
        await page.PresentTask;
        ListBox grid = ById<ListBox>(page, "MediaGrid");
        Assert.Equal(2, grid.ItemCount);
        grid.SelectedIndex = 0;
        Assert.Equal(3, page.StampScopeTotal);
        Assert.Equal(Texts.T("media.matches.taggable", "2", "3"), scope.Text);
        string[] admittedPosts = ["101", "102"];
        Assert.Equal(admittedPosts, page.Tiles.Select(tile => tile.Entry.BooruPostId).Order(StringComparer.Ordinal));
        await MediaPageSelectionLayoutTests.WaitForSelectionRowAsync(page);
        Button selectionMore = ById<Button>(page, "MediaSelectionMore");
        Assert.StartsWith(Texts.T("workview.pageActions", Texts.T("nav.media")) + " · ", AutomationProperties.GetName(more));
        int overflowCount = page.SelectionMoreIds.Count;
        string selectionLabel = Texts.T("media.selection.menu");
        Assert.Equal(overflowCount > 0, selectionMore.IsEffectivelyVisible);
        Assert.Equal(overflowCount == 0 ? selectionLabel : selectionLabel + " · " + Texts.Count("workview.moreCount", overflowCount),
            AutomationProperties.GetName(selectionMore));
        Assert.Contains("media.toolbar.tag-all", page.HeaderMoreIds);
        Assert.DoesNotContain("media.toolbar.tag-all", page.SelectionMoreIds);

        InvokeMediaMatchAction(page, "MediaStampTagAll");
        QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
        Assert.Equal(2, popover.Surface!.Session.Target.Coverage().Total);
        Assert.Contains("2 of 3", popover.Surface.TargetLabel);
        popover.Close();
        Assert.Equal(0, grid.SelectedIndex);
        grid.Selection.Clear();
        await AssertStampAndUndoAsync(page, session, fixture, "MediaStamp");
        grid.SelectedIndex = 0;

        PrivateTagStoreSnapshot before = Snapshot(session);
        MediaLibraryTileRow selected = Assert.IsType<MediaLibraryTileRow>(grid.SelectedItem);
        MediaTagSubject.Local target = Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(selected.Entry));
        int newAssignments = 2 - before.TagsOf(target).Count;
        TaskCompletionSource<LocalMediaObservation> validating = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.LocalMediaChecksForTests = async (observations, token) =>
        {
            validating.TrySetResult(Assert.Single(observations));
            await release.Task.WaitAsync(token);
            return await LocalMediaTagRevalidation.CheckAsync(observations, session.OpenArchiveReaderAsync,
                MediaAssetReader.OpenAsync, verifyBytes: true, token, readBooru: session.ReadBooruCatalog);
        };
        try
        {
            PressMediaStamp(grid);
            Assert.Equal(target.Observation, await validating.Task.WaitAsync(BooruComponentDispatcher.Cancellation));
            grid.SelectedIndex = 1;
            Assert.NotSame(selected, grid.SelectedItem);
        }
        finally { release.TrySetResult(); }
        Button undo = ById<Button>(page, "MediaStampUndo");
        await BooruTestSupport.WaitAsync(() => undo.IsEffectivelyVisible && undo.IsEnabled, "Undo after the selection stamp");
        session.LocalMediaChecksForTests = null;
        Assert.Equal(before.Revision + newAssignments, Snapshot(session).Revision);
        Assert.Equal(2, Snapshot(session).TagsOf(target).Count);
        Assert.All(fixture.Subjects.Where(subject => subject != target),
            subject => Assert.Equal(before.TagsOf(subject).Select(tag => tag.Id), Snapshot(session).TagsOf(subject).Select(tag => tag.Id)));
        Click(undo);
        await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "the selection stamp to be undone");
        Assert.Equal(before.Revision + 2 * newAssignments, Snapshot(session).Revision);
        Assert.Equal(before.TagsOf(target).Select(tag => tag.Id), Snapshot(session).TagsOf(target).Select(tag => tag.Id));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepeatingTheSameStampKeepsUndoForTheNewAssignment(bool gallery) => WithProfile(async (window, session, fixture) =>
    {
        Visual view;
        Action apply;
        string prefix;
        if (gallery)
        {
            view = await OpenGalleryWithTwoEntriesAsync(window, fixture.Entries[0], fixture.Entries[1]);
            Button stamp = ById<Button>(view, "GalleryStampStampAll");
            apply = () => { Assert.True(stamp.IsEffectivelyVisible && stamp.IsEnabled); Click(stamp); };
            prefix = "GalleryStamp";
        }
        else
        {
            Click(ById<Button>(window, "MediaNavigationButton"));
            MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
            await page.BuildTask;
            await page.PresentTask;
            page.ApplyWorkView(WorkView.Simple, viewChanged: true);
            Assert.Null(page.AddFilterTerm(MediaFilterTerm.Flag(MediaFilterField.Favorite)));
            await page.PresentTask;
            Assert.Equal(2, ById<ListBox>(page, "MediaGrid").ItemCount);
            view = page;
            apply = () => ConfirmMediaMatchStamp(page);
            prefix = "MediaStamp";
        }

        AssertInitialTags(session, fixture);
        PrivateTagStoreSnapshot before = Snapshot(session);
        Button undo = ById<Button>(view, prefix + "Undo");
        TextBlock status = ById<TextBlock>(view, prefix + "Status");
        apply();
        await BooruTestSupport.WaitAsync(() => undo.IsEffectivelyVisible && undo.IsEnabled, "Undo after the first stamp");
        PrivateTagStoreSnapshot first = Snapshot(session);
        Assert.Equal(before.Revision + 1, first.Revision);
        Assert.All(fixture.Subjects[..2], subject => Assert.Equal("cat", Assert.Single(first.TagsOf(subject)).Name.Display));
        Assert.All(fixture.Subjects[2..], subject => Assert.Empty(first.TagsOf(subject)));

        apply();
        string complete = Texts.T("tags.quick.stamp.complete");
        await BooruTestSupport.WaitAsync(() => status.IsEffectivelyVisible && status.Text?.EndsWith(complete, StringComparison.Ordinal) == true,
            "the second stamp to report already complete");
        PrivateTagStoreSnapshot second = Snapshot(session);
        Assert.Equal(first.Revision, second.Revision);
        Assert.Equal(first.Fingerprint, second.Fingerprint);
        Assert.True(undo.IsEffectivelyVisible && undo.IsEnabled);

        Click(undo);
        await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "Undo of the first stamp");
        Assert.Equal(second.Revision + 1, Snapshot(session).Revision);
        AssertInitialTags(session, fixture);
    }, stamp: ["cat"]);

    [Fact]
    public void MediaPageDisablesStampingAnUnavailableOriginal() => WithProfile(async (window, session, fixture) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        Assert.Null(page.AddFilterTerm(MediaFilterTerm.InThread(BooruMediaIdentity.Thread("105"))));
        Assert.Null(page.AddFilterTerm(MediaFilterTerm.Flag(MediaFilterField.Missing)));
        await page.PresentTask;

        ListBox grid = ById<ListBox>(page, "MediaGrid");
        MediaLibraryTileRow row = Assert.IsType<MediaLibraryTileRow>(Assert.Single(grid.Items));
        Assert.Equal(MediaLibraryPresence.Missing, row.Entry.Presence);
        grid.SelectedIndex = 0;
        MenuFlyout flyout = OpenMediaMatchMenu(page);
        Assert.False(MatchItem(flyout, "MediaStampTagAll").IsEnabled);
        Assert.False(MatchItem(flyout, "MediaStampStampAll").IsEnabled);
        flyout.Hide();
        await MediaPageSelectionLayoutTests.WaitForSelectionRowAsync(page);
        Assert.False(ById<Button>(page, "MediaStampApply").IsEnabled);
        PressMediaStamp(grid);
        Assert.False(ById<Button>(page, "MediaStampUndo").IsEffectivelyVisible);
        AssertInitialTags(session, fixture);
    });

    [Fact]
    public void MediaPageStampConfirmationCannotWriteAfterCancelOrFilterChange() => WithProfile(async (window, session, _) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        long revision = Snapshot(session).Revision;
        Button yes = ById<Button>(page, "MediaStampConfirmYes");
        Button no = ById<Button>(page, "MediaStampConfirmNo");
        InvokeMediaMatchAction(page, "MediaStampStampAll");
        Assert.True(yes.IsEffectivelyVisible);
        Assert.Equal(revision, Snapshot(session).Revision);
        await BooruTestSupport.WaitAsync(() => no.IsFocused, "Cancel to receive focus");
        no.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.False(yes.IsEffectivelyVisible);
        Assert.True(ById<Button>(page, "MediaMore").IsFocused);
        Assert.Equal(revision, Snapshot(session).Revision);

        InvokeMediaMatchAction(page, "MediaStampStampAll");
        Assert.True(yes.IsEffectivelyVisible);
        Assert.Null(page.AddFilterTerm(MediaFilterTerm.Flag(MediaFilterField.Favorite)));
        Assert.False(yes.IsEffectivelyVisible);
        await page.PresentTask;
        Click(yes); // An already queued activation cannot confirm the retired question.
        Assert.Equal(revision, Snapshot(session).Revision);
        InvokeMediaMatchAction(page, "MediaStampStampAll");
        Assert.Contains("2 of 3", ById<TextBlock>(page, "MediaStampConfirmText").Text);
        Assert.Equal(revision, Snapshot(session).Revision);
        QuickTagStamp stamp = Assert.IsType<QuickTagStamp>(page.TagPopoverOptions?.Invoke(TagContext.Empty).Stamp);
        Assert.True(stamp.Clear());
        Assert.False(yes.IsEffectivelyVisible);
        Click(yes);
        Assert.Equal(revision, Snapshot(session).Revision);

        MenuFlyout flyout = OpenMediaMatchMenu(page);
        MenuItem emptyStamp = MatchItem(flyout, "MediaStampStampAll");
        Assert.False(emptyStamp.IsEnabled);
        Assert.Contains(Texts.T("tags.quick.archive.emptyStamp"), AutomationProperties.GetHelpText(emptyStamp));
        Assert.Contains(Texts.T("media.matches.taggable", "2", "3"), AutomationProperties.GetHelpText(emptyStamp));
        flyout.Hide();
    });

    [Theory]
    [InlineData("matches")]
    [InlineData("selection-button")]
    [InlineData("selection-shortcut")]
    [InlineData("match-editor")]
    public void FilteredGroupedTileWritesOnlyTheMatchingOccurrence(string action) =>
        RateAndTagWindowFixture.RunMediaPage(async (_, page, session) =>
        {
            await page.PresentTask;
            await BooruTestSupport.WaitAsync(() => page.PublishedFilterRevision == page.FilterRevision
                && page.Tiles is [{ Occurrences.Count: 2 }], "the published group with both saved occurrences");
            MediaLibraryTile group = Assert.Single(page.Tiles);
            MediaLibraryEntry a = Assert.Single(group.Occurrences, entry => entry.Thread.Thread == "42");
            MediaLibraryEntry b = Assert.Single(group.Occurrences, entry => entry.Thread.Thread == "41");
            Assert.Equal(a.Sha256, b.Sha256);
            MediaTagSubject subjectA = Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(a));
            MediaTagSubject subjectB = Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(b));
            Assert.NotEqual(subjectA, subjectB);
            TagId tag = (await session.DefinePrivateTagAsync("filtered-stamp")).Tag;
            Assert.IsType<QuickTagStamp>(page.TagPopoverOptions?.Invoke(TagContext.Empty).Stamp).Replace(["filtered-stamp"]);
            Assert.Null(page.AddFilterTerm(MediaFilterTerm.InThread(a.Thread)));
            await page.PresentTask;
            Assert.Equal(page.FilterRevision, page.PublishedFilterRevision);
            MediaLibraryTile filtered = Assert.Single(page.Tiles);
            Assert.Equal(a.Thread, filtered.Entry.Thread);
            Assert.Equal(2, filtered.Occurrences.Count);
            page.Grid.Selection.Clear();
            long revision = Snapshot(session).Revision;

            if (action == "matches")
            {
                InvokeMediaMatchAction(page, "MediaStampStampAll");
                Assert.Contains("1 of 1", ById<TextBlock>(page, "MediaStampConfirmText").Text);
                Assert.Empty(Snapshot(session).TagsOf(subjectA));
                Click(ById<Button>(page, "MediaStampConfirmYes"));
            }
            else if (action == "match-editor")
            {
                InvokeMediaMatchAction(page, "MediaStampTagAll");
                QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
                QuickTagSurface surface = Assert.IsType<QuickTagSurface>(popover.Surface);
                Assert.Equal(1, surface.Session.Target.Coverage().Total);
                await surface.Session.AddAsync("filtered-stamp", surface.WriteToken);
                popover.Close();
            }
            else
            {
                page.Grid.SelectedIndex = 0;
                if (action == "selection-shortcut") PressMediaStamp(page.Grid);
                else
                {
                    await MediaPageSelectionLayoutTests.WaitForSelectionRowAsync(page);
                    Button apply = ById<Button>(page, "MediaStampApply");
                    Assert.True(apply.IsEffectivelyEnabled);
                    Click(apply);
                }
            }

            Button undo = ById<Button>(page, "MediaStampUndo");
            if (action != "match-editor")
                await BooruTestSupport.WaitAsync(() => undo.IsEffectivelyVisible && undo.IsEnabled, "Undo for the filtered stamp");
            PrivateTagStoreSnapshot saved = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
            Assert.Equal(revision + 1, saved.Revision);
            Assert.Equal(tag, Assert.Single(saved.TagsOf(subjectA)).Id);
            Assert.Empty(saved.TagsOf(subjectB));
            if (action == "match-editor") return;
            Click(undo);
            await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "the filtered stamp to be undone");
            saved = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
            Assert.Empty(saved.TagsOf(subjectA));
            Assert.Empty(saved.TagsOf(subjectB));
        }, duplicateBytes: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MatchEditorHandoffUsesTheRefreshedTagSubjects(bool withoutTags) => WithProfile(async (window, session, _) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        Assert.Null(page.AddFilterTerm(withoutTags ? MediaFilterTerm.Flag(MediaFilterField.Untagged)
            : MediaFilterTerm.Type(MediaLibraryKindFilter.Image)));
        await page.PresentTask;

        InvokeMediaMatchAction(page, "MediaStampTagAll");
        QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(popover.Surface);
        int files = surface.Session.Target.Coverage().Total;
        Assert.True(files >= 2);
        PrivateTagStoreSnapshot before = Snapshot(session);
        await surface.Session.AddAsync("manual-review", surface.WriteToken);
        TagDialogChange change = Assert.Single(surface.Session.UndoSteps);
        Assert.Equal("manual-review", change.Name);
        Assert.Equal(files, change.Subjects.Count);
        PrivateTagStoreSnapshot tagged = Snapshot(session);
        Assert.Equal(before.Revision + 1, tagged.Revision);
        Assert.All(change.Subjects, subject => Assert.Contains(tagged.TagsOf(subject), tag => tag.Id == change.Tag));
        int presented = page.PresentCount;
        page.BackgroundPresentEntries = 0;
        Click(withoutTags ? surface.AdvancedButton : surface.StampButton);
        await BooruTestSupport.WaitAsync(() => page.PresentCount > presented, "the filter to pick up the manual tags");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (withoutTags)
        {
            Assert.Empty(page.Tiles);
            Assert.Null(page.SelectionTagWindow);
        }
        else
        {
            Button yes = ById<Button>(page, "MediaStampConfirmYes");
            await BooruTestSupport.WaitAsync(() => yes.IsEffectivelyVisible, "confirmation for the unchanged subjects");
            Assert.Contains($"{files} of {page.StampScopeTotal}", ById<TextBlock>(page, "MediaStampConfirmText").Text);
        }
        Assert.Equal(tagged.Revision, Snapshot(session).Revision);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchEditorCancelsAWaitingBatchOrUndoWhenTheQueryIsEdited(bool undo) => WithProfile(async (window, session, _) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        MediaSelectionTagServices services = Assert.IsType<MediaSelectionTagServices>(page.TagServices);
        var add = services.AddEntry;
        var undoEntry = services.UndoEntry;
        Assert.NotNull(add);
        Assert.NotNull(undoEntry);
        TaskCompletionSource<(Func<bool> Current, CancellationToken Token)> blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        async Task HoldAsync(Func<bool> current, CancellationToken ct)
        {
            blocked.SetResult((current, ct));
            await release.Task.WaitAsync(deadline);
        }
        page.TagServices = services with
        {
            AddEntry = undo ? add : async (names, subjects, revision, current, ct) =>
            {
                await HoldAsync(current, ct);
                return await add(names, subjects, revision, current, ct);
            },
            UndoEntry = !undo ? undoEntry : async (entry, current, ct) =>
            {
                await HoldAsync(current, ct);
                return await undoEntry(entry, current, ct);
            }
        };

        InvokeMediaMatchAction(page, "MediaStampTagAll");
        QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
        Click(Assert.IsType<QuickTagSurface>(popover.Surface).AdvancedButton);
        await BooruTestSupport.WaitAsync(() => page.SelectionTagWindow is { IsVisible: true }, "the advanced match editor");
        MediaSelectionTagDialog dialog = Assert.IsType<MediaSelectionTagDialog>(page.SelectionTagWindow);
        Assert.True(dialog.Session.Count >= 2);
        PrivateTagStoreSnapshot before = Snapshot(session);
        dialog.Input.Text = "query-batch-one, query-batch-two";
        if (undo)
        {
            Click(dialog.AddButton);
            await BooruTestSupport.WaitAsync(() => dialog.UndoButton.IsEffectivelyVisible && dialog.UndoButton.IsEffectivelyEnabled,
                "the successful batch to offer undo");
            await page.PresentTask;
            PrivateTagStoreSnapshot added = Snapshot(session);
            Assert.Equal(before.Revision + 1, added.Revision);
            Assert.All(dialog.Session.Subjects(), subject =>
            {
                Assert.Contains(added.TagsOf(subject), tag => tag.Name.Display == "query-batch-one");
                Assert.Contains(added.TagsOf(subject), tag => tag.Name.Display == "query-batch-two");
            });
            before = added;
        }
        string file = Path.Combine(session.ProfileDirectory, PrivateTagStore.FileName);
        byte[] original = File.ReadAllBytes(file);
        try
        {
            Click(undo ? dialog.UndoButton : dialog.AddButton);
            var (current, writeToken) = await blocked.Task.WaitAsync(deadline);
            Assert.True(current());
            page.NameFilter.Debounce = TimeSpan.FromMinutes(1);
            page.NameFilter.Text = "no-fixture-matches";
            Assert.True(page.NameFilter.IsQueryPending);
            Assert.True(dialog.IsVisible); // The posted close has yet to cancel the dialog lifetime.
            Assert.True(writeToken.IsCancellationRequested);
            Assert.False(current());
        }
        finally { release.TrySetResult(); }

        await BooruTestSupport.WaitAsync(() => !dialog.Session.Busy && !dialog.IsVisible, "the cancelled batch to finish");
        Assert.Equal(before.Revision, Snapshot(session).Revision);
        Assert.Equal(original, File.ReadAllBytes(file));
    });

    [Fact]
    public void ConfirmedMatchStampStopsAtANameEditBeforeTheFirstWrite() => WithProfile(async (window, session, fixture) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        var (entered, release) = HoldStampWrite(session, Assert.IsType<MediaTagSubject.Local>(fixture.Subjects[1]));
        PrivateTagStoreSnapshot before = Snapshot(session);
        try
        {
            ConfirmMediaMatchStamp(page);
            CancellationToken write = await entered.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            page.NameFilter.Debounce = TimeSpan.FromMinutes(1);
            page.NameFilter.Text = "no-fixture-matches";
            Assert.True(page.NameFilter.IsQueryPending);
            await BooruTestSupport.WaitAsync(() => write.IsCancellationRequested, "the name edit to cancel validation during debounce");
        }
        finally { release.TrySetResult(); }
        await BooruTestSupport.WaitAsync(() => session.AcceptedCommandCount == 0, "the cancelled stamp to finish");
        Assert.Equal(before.Fingerprint, session.GetPrivateTagSnapshot().Snapshot?.Fingerprint);
        Assert.False(ById<Button>(page, "MediaStampUndo").IsEffectivelyVisible);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void MatchStampCancelledByANameEditPreservesOnlyTheProvenUndo(bool firstTagApplied, bool lostAcknowledgement) =>
        WithProfile(async (window, session, fixture) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        page.ApplyWorkView(WorkView.Simple, viewChanged: true);
        page.ShowOnlyThread(fixture.Entries[0].Key.Thread, string.Empty);
        await page.PresentTask;
        ListBox grid = ById<ListBox>(page, "MediaGrid");
        Assert.Equal("101", Assert.IsType<MediaLibraryTileRow>(Assert.Single(grid.Items)).Entry.BooruPostId);
        grid.SelectedIndex = 0;
        PressMediaStamp(grid);
        Button undo = ById<Button>(page, "MediaStampUndo");
        await BooruTestSupport.WaitAsync(() => undo.IsEffectivelyVisible && undo.IsEnabled, "Undo for the original selection");
        PrivateTagStoreSnapshot original = Snapshot(session);
        Assert.Equal(new[] { "cat", "dog" }, original.TagsOf(fixture.Subjects[0]).Select(tag => tag.Name.Display));
        MediaTagSubject.Local next = Assert.IsType<MediaTagSubject.Local>(fixture.Subjects[1]);
        Assert.Empty(original.TagsOf(next));

        page.ShowOnlyThread(fixture.Entries[1].Key.Thread, string.Empty);
        await page.PresentTask;
        Assert.Equal("102", Assert.IsType<MediaLibraryTileRow>(Assert.Single(grid.Items)).Entry.BooruPostId);
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        TaskCompletionSource<CancellationToken> entered;
        TaskCompletionSource release;
        MediaSelectionTagServices services = Assert.IsType<MediaSelectionTagServices>(page.TagServices);
        if (lostAcknowledgement)
        {
            entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            page.TagServices = services with
            {
                SetMany = async (tag, subjects, assigned, revision, token) =>
                {
                    await services.SetMany(tag, subjects, assigned, revision, token);
                    entered.TrySetResult(token);
                    await release.Task.WaitAsync(deadline);
                    throw new OperationCanceledException(); // No acknowledgement of the already published write.
                }
            };
        }
        else
        {
            (entered, release) = HoldStampWrite(session, next, matchingWrite: firstTagApplied ? 2 : 1);
        }

        try
        {
            ConfirmMediaMatchStamp(page);
            CancellationToken write = await entered.Task.WaitAsync(deadline);
            Assert.False(undo.IsEnabled);
            page.NameFilter.Debounce = TimeSpan.FromMinutes(1);
            page.NameFilter.Text = "no-fixture-matches";
            Assert.True(page.NameFilter.IsQueryPending);
            await BooruTestSupport.WaitAsync(() => write.IsCancellationRequested, "the edit to cancel the confirmed stamp");
        }
        finally { release.TrySetResult(); }

        page.ShowOnlyThread(fixture.Entries[1].Key.Thread, string.Empty);
        await page.PresentTask;
        Button stamp = MediaMatchStampSource(page);
        await BooruTestSupport.WaitAsync(() => stamp.IsEnabled, "the cancelled stamp to finish");
        page.TagServices = services;
        session.LocalMediaChecksForTests = null;
        PrivateTagStoreSnapshot cancelled = Snapshot(session);
        bool newTagWritten = firstTagApplied || lostAcknowledgement;
        Assert.Equal(original.Revision + (newTagWritten ? 1 : 0), cancelled.Revision);
        Assert.Equal(new[] { "cat", "dog" }, cancelled.TagsOf(fixture.Subjects[0]).Select(tag => tag.Name.Display));
        Assert.Equal(newTagWritten ? new[] { "cat" } : Array.Empty<string>(), cancelled.TagsOf(next).Select(tag => tag.Name.Display));
        if (!newTagWritten) Assert.Equal(original.Fingerprint, cancelled.Fingerprint);
        if (lostAcknowledgement)
        {
            Assert.False(undo.IsEffectivelyVisible);
            return;
        }

        Assert.True(undo.IsEffectivelyVisible && undo.IsEnabled);
        Click(undo);
        await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "the proven stamp change to be undone");
        PrivateTagStoreSnapshot restored = Snapshot(session);
        Assert.Equal(cancelled.Revision + 1, restored.Revision);
        Assert.Equal(firstTagApplied ? new[] { "cat", "dog" } : new[] { "cat" },
            restored.TagsOf(fixture.Subjects[0]).Select(tag => tag.Name.Display));
        Assert.Empty(restored.TagsOf(next));
        Assert.All(fixture.Subjects[2..], subject => Assert.Empty(restored.TagsOf(subject)));
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void EscapeCancelsMediaBulkConfirmationOpenedFromMore(bool queue, bool focusMode) => WithProfile(async (window, _, _) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        page.Grid.Selection.SelectAll();
        int selected = page.Grid.Selection.Count;
        Assert.True(selected > 1);
        int writes = 0;
        page.AddToTagQueue = _ => { writes++; return Task.FromResult(string.Empty); };
        page.ExportOriginals = (_, _, _) => { writes++; return Task.CompletedTask; };
        page.TagQueueConfirmAbove = 0;
        page.ExportAllConfirmAbove = (0, 0);

        MenuFlyout flyout = OpenMediaMatchMenu(page);
        MenuItem item = Assert.Single(flyout.Items.OfType<MenuItem>(), candidate => queue
            ? CommandBindings.ActionId(candidate) == "media.queue.all"
            : Equals(candidate.Tag, "media.toolbar.export-all"));
        Assert.True(item.IsEnabled && item.Command!.CanExecute(null));
        item.Command!.Execute(null);
        flyout.Hide();

        string prefix = queue ? "MediaQueueConfirm" : "MediaExportAllConfirm";
        Button cancel = Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == prefix + "No");
        await BooruTestSupport.WaitAsync(() => cancel.IsFocused, "Cancel to receive focus after More closes");
        Button escapeSource = cancel;
        if (focusMode)
        {
            page.SetFocusMode(true);
            escapeSource = Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == prefix + "Yes");
            Assert.True(escapeSource.Focus(NavigationMethod.Tab));
        }
        bool? expanded = page.PostDock?.IsExpanded;
        KeyEventArgs key = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
        escapeSource.RaiseEvent(key);

        Assert.True(key.Handled);
        Assert.Equal(expanded, page.PostDock?.IsExpanded);
        Assert.False(queue ? page.QueueAsking : page.ExportAllAsking);
        Assert.Equal(focusMode, page.IsFocusMode);
        Assert.Equal(selected, page.Grid.Selection.Count);
        Assert.Equal(0, writes);
        if (focusMode)
            await BooruTestSupport.WaitAsync(() => page.Grid.IsKeyboardFocusWithin, "the grid to regain focus while More is hidden");
        else
            Assert.True(ById<Button>(page, "MediaMore").IsFocused);
    });

    [Fact]
    public void QueueAllOffersCancelEvenBeforeTheFirstSelection() => WithProfile(async (window, _, _) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        Assert.Empty(page.SelectedTiles);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Control>(), control => control.Name == "MediaSelectionRow");
        page.TagQueueConfirmAbove = 0;
        int writes = 0;
        page.AddToTagQueue = _ => { writes++; return Task.FromResult(string.Empty); };

        await page.AddAllShownToQueueAsync();

        Button cancel = Assert.Single(page.GetVisualDescendants().OfType<Button>(), b => b.Name == "MediaQueueConfirmNo");
        await BooruTestSupport.WaitAsync(() => cancel.IsFocused, "Cancel before the first selection");
        Assert.True(cancel.IsEffectivelyVisible && cancel.IsEffectivelyEnabled);
        Click(cancel);
        Assert.False(page.QueueAsking);
        Assert.Empty(page.SelectedTiles);
        Assert.Equal(0, writes);
    });

    [Fact]
    public void QueueGroupAndEntryListWaysAskAtTheSameThresholdAsQueueAll() => WithProfile(async (window, _, _) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        MediaLibraryEntry[] entries = page.Tiles.Take(2).Select(tile => tile.Entry).ToArray();
        Assert.Equal(2, entries.Length);
        List<(int Count, string? Group)> writes = new();
        page.AddToTagQueue = values => { writes.Add((values.Count, null)); return Task.FromResult(string.Empty); };
        page.AddToTagQueueInGroup = (values, group) => { writes.Add((values.Count, group)); return Task.FromResult(string.Empty); };

        // Exactly the threshold: no question. One above: the question, nothing written until it is confirmed, and the group is kept.
        page.TagQueueConfirmAbove = 2;
        await page.AddEntriesToQueueInGroupAsync(entries, "g1");
        await page.AddEntriesToQueueAsync(entries);
        Assert.False(page.QueueAsking);
        Assert.Equal(new[] { (2, (string?)"g1"), (2, (string?)null) }, writes);

        writes.Clear();
        page.TagQueueConfirmAbove = 1;
        await page.AddEntriesToQueueInGroupAsync(entries, "g1");
        Assert.True(page.QueueAsking);
        Assert.Empty(writes);
        Click(Assert.Single(page.GetVisualDescendants().OfType<Button>(), b => b.Name == "MediaQueueConfirmNo"));
        Assert.False(page.QueueAsking);
        Assert.Empty(writes);

        await page.AddEntriesToQueueAsync(entries);
        Assert.True(page.QueueAsking);
        Assert.Empty(writes);
        Click(Assert.Single(page.GetVisualDescendants().OfType<Button>(), b => b.Name == "MediaQueueConfirmNo"));
        Assert.Empty(writes);

        await page.AddEntriesToQueueInGroupAsync(entries, "g2");
        Click(Assert.Single(page.GetVisualDescendants().OfType<Button>(), b => b.Name == "MediaQueueConfirmYes"));
        await BooruTestSupport.WaitAsync(() => writes.Count == 1, "the confirmed group write");
        Assert.Equal((2, (string?)"g2"), writes[0]);
    });

    // Astra 6: the question of a queue add from the menu of selected tiles belongs to that selection.
    [Fact]
    public void AQueueQuestionOpenedForTheSelectionLapsesWhenTheSelectionChanges() => WithProfile(async (window, _, _) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        page.Grid.Selection.SelectAll();
        MediaLibraryEntry[] entries = page.SelectedTiles.Select(tile => tile.Entry).ToArray();
        Assert.True(entries.Length > 1);
        List<(int Count, string? Group)> writes = new();
        page.AddToTagQueueInGroup = (values, group) => { writes.Add((values.Count, group)); return Task.FromResult(string.Empty); };
        page.TagQueueConfirmAbove = 1;

        await page.AddEntriesToQueueInGroupAsync(entries, "g1");
        Assert.True(page.QueueAsking);
        page.Grid.Selection.Clear();
        Dispatcher.UIThread.RunJobs();
        Assert.False(page.QueueAsking);
        Assert.Empty(writes);

        // Unchanged, the same question is answered for exactly what it named.
        page.Grid.Selection.SelectAll();
        await page.AddEntriesToQueueInGroupAsync(entries, "g1");
        Assert.True(page.QueueAsking);
        Click(Assert.Single(page.GetVisualDescendants().OfType<Button>(), b => b.Name == "MediaQueueConfirmYes"));
        await BooruTestSupport.WaitAsync(() => writes.Count == 1, "the confirmed group write");
        Assert.Equal((entries.Length, (string?)"g1"), writes[0]);
    });

    // Neon S2: a panel switch right after a window resize first settles the resize (the page decides with the width it has now).
    [Fact]
    public void ThePanelSwitchSettlesAPendingWindowResizeFirst() => WithProfile(async (window, _, _) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        const System.Reflection.BindingFlags nonPublic = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        object layout = typeof(MediaPage).GetField("_widePanelLayout", nonPublic)!.GetValue(page)!;
        System.Reflection.FieldInfo resize = typeof(WideSidebarLayout).GetField("_resize", nonPublic)!;
        // Not the drained helper: draining runs the quiet timer, and the test needs it still pending.
        window.PlatformImpl!.Resize(window.ClientSize.WithWidth(window.ClientSize.Width + 120), WindowResizeReason.User);
        // The headless window posts the resize at Send priority: deliver just that, the quiet timer stays pending.
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(Avalonia.Threading.DispatcherPriority.Send);
        Assert.NotNull(resize.GetValue(layout));
        page.TogglePanelByShortcut();
        Assert.Null(resize.GetValue(layout));
    });

    [Fact]
    public void MatchQueueAndExportCannotCaptureThePreviousProjection() => WithProfile(async (window, _, _) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        Assert.NotEmpty(page.Tiles);
        page.AddToTagQueue = _ => throw new InvalidOperationException("The queue received the stale matches.");
        page.ExportOriginals = (_, _, _) => throw new InvalidOperationException("The exporter received the stale matches.");
        page.BackgroundPresentEntries = 0;
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        page.PresentGate = (_, token) => release.Task.WaitAsync(token);
        try
        {
            Assert.Null(page.AddFilterTerm(MediaFilterTerm.Type(MediaLibraryKindFilter.Video)));
            Assert.False(page.PresentTask.IsCompleted);
            Assert.NotEmpty(page.Tiles);
            await page.AddAllShownToQueueAsync();
            await page.ExportAllAsync();
            Assert.False(page.QueueAsking);
            Assert.False(page.ExportAllAsking);
        }
        finally { release.TrySetResult(); }
        await page.PresentTask;
        Assert.Empty(page.Tiles);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectionStampRechecksTheContentBoundaryAfterFileValidation(bool shortcut) => WithProfile(async (window, session, fixture) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        Assert.Null(page.AddFilterTerm(MediaFilterTerm.InThread(fixture.Entries[2].Key.Thread)));
        await page.PresentTask;
        page.Grid.SelectedIndex = 0;
        await MediaPageSelectionLayoutTests.WaitForSelectionRowAsync(page);
        Button apply = ById<Button>(page, "MediaStampApply");
        var (entered, release) = HoldStampWrite(session, Assert.IsType<MediaTagSubject.Local>(fixture.Subjects[2]));
        PrivateTagStoreSnapshot before = Snapshot(session);
        try
        {
            if (shortcut) PressMediaStamp(page.Grid);
            else Click(apply);
            CancellationToken write = await entered.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
            Assert.False(write.IsCancellationRequested);
        }
        finally { release.TrySetResult(); }
        await BooruTestSupport.WaitAsync(() => apply.IsEnabled, "the refused selection stamp to finish");
        Assert.Equal(Texts.T("tags.media.error.unavailable"), ById<TextBlock>(page, "MediaStampStatus").Text);
        Assert.Equal(before.Fingerprint, session.GetPrivateTagSnapshot().Snapshot?.Fingerprint);
    }, ceiling: BooruPostClaimRating.Explicit);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MatchEditorRatingsStopOnCloseOrAtTheCurrentContentBoundary(bool close) => WithProfile(async (window, session, fixture) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        if (!close)
        {
            Assert.Null(page.AddFilterTerm(MediaFilterTerm.InThread(fixture.Entries[2].Key.Thread)));
            await page.PresentTask;
        }
        InvokeMediaMatchAction(page, "MediaStampTagAll");
        QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
        await popover.MetadataTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        Assert.True(popover.IsOpen);
        GalleryDecisionRow decision = Assert.IsType<GalleryDecisionRow>(popover.DecisionRow);
        Assert.Equal(close ? 4 : 1, popover.Surface!.Session.Target.Coverage().Total);
        await WithProfileLockAsync(session.ProfileLeaseForTests, _ =>
        {
            Assert.True(decision.RequestRating(5));
            Assert.Equal(1, session.AcceptedCommandCount);
            if (close) popover.Close();
            return Task.CompletedTask;
        }, beforeUnlock: close ? null : () => SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General));
        await BooruTestSupport.WaitAsync(() => session.AcceptedCommandCount == 0, "the queued rating to finish");
        Assert.All(fixture.Entries, entry => Assert.Null(session.GetMediaRating(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset))));
    }, ceiling: BooruPostClaimRating.Explicit);

    [Fact]
    public void GalleryUsesOnlyAdmittedEntriesAndKeepsUndoAcrossPanelClose() => WithProfile(async (window, session, fixture) =>
    {
        GalleryEntry[] favorites = fixture.Entries[..3];
        await window.ArchivePage.OpenFavoritesGallery!(favorites, favorites[0].EntryKey, () => { });
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(ById<ContentControl>(window, "GalleryHost").Content);
        Assert.Equal(favorites[..2].Select(entry => entry.EntryKey),
            Enumerable.Range(0, viewer.Filmstrip.Count).Select(index => viewer.Filmstrip.EntryAt(index)!.EntryKey));
        window.UpdateLayout();
        OpenGalleryTags(window, viewer);
        AssertTagAll(viewer, "GalleryStamp");
        await AssertStampAndUndoAsync(viewer, session, fixture, "GalleryStamp");

        Click(ById<Button>(viewer, "GalleryMarkAll"));
        Assert.Equal(2, viewer.Marks?.Count);
        Click(ById<Button>(viewer, "GalleryStampApply"));
        Button undo = ById<Button>(viewer, "GalleryStampUndo");
        await BooruTestSupport.WaitAsync(() => undo.IsEffectivelyVisible && undo.IsEnabled, "Undo after stamping the marked media");
        viewer.CloseTagPanel();
        Assert.False(viewer.IsTagPanelOpen);
        // The stamp makes the viewer read the medium's details again; while that read runs the key is ignored on purpose.
        // A later change notification replaces a running read, so the task seen now can end without presenting: wait for the state itself.
        await BooruTestSupport.WaitAsync(() => !GalleryDetailsPending(viewer), "the details read after the stamp to be presented");
        OpenGalleryTags(window, viewer);
        undo = ById<Button>(viewer, "GalleryStampUndo");
        Assert.True(undo.IsEffectivelyVisible && undo.IsEnabled);
        Click(undo);
        await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "the stamp to be undone after reopening Tags");
        AssertInitialTags(session, fixture);
    });

    [Fact]
    public void GalleryStampClosesTheBulkPopoverWhenAnEntryBecomesBlocked() => WithProfile(async (window, session, fixture) =>
    {
        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, fixture.Entries[0], fixture.Entries[1]);
        Click(ById<Button>(viewer, "GalleryStampTagAll"));
        QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(popover.Surface);
        Assert.Equal(2, surface.Session.Target.Coverage().Total);

        CorrectSecondGalleryRating(session);
        await BooruTestSupport.WaitAsync(() => viewer.Filmstrip.Count == 1, "the gallery to remove the blocked entry");
        Assert.Equal(QuickTagPopoverCloseReason.Stale, popover.Reason);
        Assert.True(surface.WriteToken.IsCancellationRequested);
        await surface.ApplyStampAsync();
        AssertInitialTags(session, fixture);
    });

    [Fact]
    public void GalleryStampCancelsAnInFlightWriteWhenAnEntryBecomesBlocked() => WithProfile(async (window, session, fixture) =>
    {
        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, fixture.Entries[0], fixture.Entries[1]);
        MediaTagSubject.Local blocked = Assert.IsType<MediaTagSubject.Local>(fixture.Subjects[1]);
        var (entered, release) = HoldStampWrite(session, blocked);
        Button stamp = ById<Button>(viewer, "GalleryStampStampAll");
        try
        {
            Click(stamp);
            CancellationToken write = await entered.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.False(stamp.IsEnabled);
            Assert.False(write.IsCancellationRequested);
            CorrectSecondGalleryRating(session);
            await BooruTestSupport.WaitAsync(() => viewer.Filmstrip.Count == 1, "the gallery to remove the blocked entry");
            Assert.True(write.IsCancellationRequested);
        }
        finally { release.TrySetResult(); }
        await BooruTestSupport.WaitAsync(() => viewer.GetGalleryVisualDescendants().OfType<Button>().Any(button =>
            AutomationProperties.GetAutomationId(button) == "GalleryStampStampAll" && button.IsEnabled),
            "the current gallery stamp action to become available after cancellation");
        AssertInitialTags(session, fixture);
    }, stamp: ["dog", "cat"]);

    [Fact]
    public void GalleryStampRechecksEveryTargetBeforeTheBatchIsWritten() => WithProfile(async (window, session, fixture) =>
    {
        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, fixture.Entries[0], fixture.Entries[2]);
        Click(ById<Button>(viewer, "GalleryStampTagAll"));
        QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(popover.Surface);
        Assert.Equal(2, surface.Session.Target.Coverage().Total);

        SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
        Assert.Equal(2, viewer.Filmstrip.Count);
        Assert.True(popover.IsOpen);
        Assert.False(surface.WriteToken.IsCancellationRequested);
        Assert.Equal(QuickTagStampOutcome.Refused, (await surface.ApplyStampAsync()).Outcome);
        Assert.Equal("tags.media.error.unavailable", surface.Session.Status.MessageKey);
        AssertInitialTags(session, fixture);
    }, ceiling: BooruPostClaimRating.Explicit, stamp: ["dog", "cat"]);

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public void GalleryStampChecksTheFullFrozenScopeBeforeReportingCompletion(bool footer, bool alreadyComplete, bool collapsedDock) => WithProfile(async (window, session, fixture) =>
    {
        MediaTagSubject allowed = fixture.Subjects[0];
        MediaTagSubject.Local blocked = Assert.IsType<MediaTagSubject.Local>(fixture.Subjects[2]);
        PrivateTagStoreSnapshot initial = Snapshot(session);
        TagId cat = Assert.IsType<PrivateTagDefinition>(initial.Resolve("cat", out _)).Id;
        TagId dog = Assert.IsType<PrivateTagDefinition>(initial.Resolve("dog", out _)).Id;
        await session.SetMediaSubjectTagAsync(cat, blocked, true);
        await session.SetMediaSubjectTagAsync(dog, blocked, true);
        if (alreadyComplete) await session.SetMediaSubjectTagAsync(dog, allowed, true);

        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, fixture.Entries[0], fixture.Entries[2]);
        QuickTagSurface surface;
        if (footer)
        {
            Click(ById<Button>(viewer, "GalleryMarkAll"));
            Assert.Equal(2, viewer.Marks?.Count);
            surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        }
        else
        {
            Click(ById<Button>(viewer, "GalleryStampTagAll"));
            QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
            surface = Assert.IsType<QuickTagSurface>(popover.Surface);
        }
        IQuickTagTarget target = surface.Session.Target;
        PrivateTagStoreSnapshot before = Snapshot(session);
        GalleryEntryKey[] frozen = [fixture.Entries[0].EntryKey, fixture.Entries[2].EntryKey];
        Assert.Equal(frozen, Enumerable.Range(0, viewer.Filmstrip.Count).Select(index => viewer.Filmstrip.EntryAt(index)!.EntryKey));
        if (footer)
            Assert.Equal(frozen, viewer.Marks!.Entries().Select(entry => entry.EntryKey));
        Assert.Equal(before.Revision, target.Snapshot?.Revision);
        Assert.Equal(2, target.Coverage().Total);
        Assert.Equal(TagToggleState.All, target.Coverage().StateOf(cat));
        Assert.Equal(alreadyComplete ? TagToggleState.All : TagToggleState.Some, target.Coverage().StateOf(dog));
        LocalMediaTagTarget blockedRevision = Assert.IsType<LocalMediaTagTarget>(before.ResolveLocal(blocked.Observation).Target);

        SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
        Assert.Equal(2, viewer.Filmstrip.Count);
        Assert.Same(target, surface.Session.Target);
        Assert.False(surface.WriteToken.IsCancellationRequested);
        Button stamp = surface.StampButton;
        Assert.True(stamp.IsEffectivelyVisible && stamp.IsEnabled);
        TaskCompletionSource<QuickTagStampResult> finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        surface.StampApplied += result => finished.TrySetResult(result);
        Click(stamp);
        QuickTagStampResult result = await finished.Task.WaitAsync(BooruComponentDispatcher.Cancellation);

        Assert.Equal(alreadyComplete ? QuickTagStampOutcome.Refused : QuickTagStampOutcome.Partial, result.Outcome);
        Assert.Equal(alreadyComplete ? 0 : 1, result.Given);
        Assert.True(result.Attempted);
        Assert.Same(target, result.Target);
        Assert.False(result.FinishesMedium(target));
        Assert.Equal(QuickTagStatusKind.Error, surface.Session.Status.Kind);
        const string messageKey = "menu.unavailable.selection";
        Assert.Equal(messageKey, surface.Session.Status.MessageKey);
        string? added = alreadyComplete ? null : "dog";
        Assert.Equal(TagToggleState.All, target.Coverage().StateOf(dog));
        if (alreadyComplete) Assert.Empty(surface.Session.UndoSteps);
        else
        {
            TagDialogChange change = Assert.Single(surface.Session.UndoSteps);
            Assert.Equal(dog, change.Tag);
            Assert.Equal(allowed, MediaTagSubjects.WithoutRegistration(Assert.Single(change.Subjects)));
        }

        TextBlock count = footer ? Assert.IsType<TextBlock>(surface.MarkedBadge.Child) : surface.Title;
        string ExpectedCount() => footer ? Texts.T("tags.quick.marked", 2)
            : Texts.T("tags.quick.title", Texts.Count("tags.quick.files", 2));
        Assert.True(count.IsEffectivelyVisible);
        string originalCount = ExpectedCount();
        Assert.Equal(originalCount, count.Text);
        TextBlock status = surface.Status;
        if (collapsedDock)
        {
            Assert.IsType<QuickTagPopover>(QuickTagPopover.Current).Close();
            ToggleButton dock = ById<ToggleButton>(viewer, "GalleryThreadTagsToggle");
            Click(dock);
            Assert.False(dock.IsChecked == true);
            status = Assert.Single(dock.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "GalleryThreadDockSummary");
        }
        await AssertStampStatusRelocalizesAsync(status, messageKey, added);
        await viewer.MediaDetailsTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        if (!collapsedDock)
        {
            // Language refresh can recreate a footer target from the newly published tag snapshot.
            if (footer) Assert.Equal(frozen, viewer.Marks!.Entries().Select(entry => entry.EntryKey));
            else Assert.Same(target, surface.Session.Target);
            IQuickTagTarget current = surface.Session.Target;
            Assert.True(current.IsSelection);
            Assert.Equal(2, current.Coverage().Total);
            Assert.Equal(TagToggleState.All, current.Coverage().StateOf(cat));
            Assert.Equal(TagToggleState.All, current.Coverage().StateOf(dog));
            Assert.NotEqual(originalCount, count.Text);
            Assert.Equal(ExpectedCount(), count.Text);
        }

        PrivateTagStoreSnapshot after = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
        Assert.Equal(before.Revision + (alreadyComplete ? 0 : 1), after.Revision);
        if (alreadyComplete) Assert.Equal(before.Fingerprint, after.Fingerprint);
        Assert.Equal(new[] { cat, dog }, after.TagsOf(allowed).Select(tag => tag.Id));
        Assert.Equal(before.ResolveLocal(blocked.Observation), after.ResolveLocal(blocked.Observation));
        Assert.Equal(before.TagsOf(blockedRevision).Select(tag => tag.Id), after.TagsOf(blockedRevision).Select(tag => tag.Id));
        Assert.Equal(before.LocalRegistry.Find(blockedRevision.Occurrence)!.Revisions,
            after.LocalRegistry.Find(blockedRevision.Occurrence)!.Revisions);
        Assert.Empty(after.TagsOf(fixture.Subjects[1]));
        Assert.Empty(after.TagsOf(fixture.Subjects[3]));

        if (collapsedDock) return;
        IQuickTagTarget retryTarget = surface.Session.Target;
        Assert.Equal(after.Revision, retryTarget.Snapshot?.Revision);
        Assert.Equal(alreadyComplete ? 0 : 1, surface.Session.UndoSteps.Count);
        SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.Explicit);
        QuickTagStampResult retry = await surface.ApplyStampAsync();
        Assert.True(retry.FinishesMedium(retryTarget),
            $"Expected the same frozen scope on retry. Outcome={retry.Outcome}, given={retry.Given}, status={surface.Session.Status}, " +
            $"targetCurrent={ReferenceEquals(retryTarget, surface.Session.Target)}, revision={Snapshot(session).Revision}.");
        Assert.False(retry.Attempted);
        Assert.Equal(0, retry.Given);
        Assert.Equal(QuickTagStatusKind.StampComplete, surface.Session.Status.Kind);
        Assert.Equal(after.Revision, Snapshot(session).Revision);
    }, ceiling: BooruPostClaimRating.Explicit, stamp: ["cat", "dog"]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectGalleryStampDoesNotReportSuccessForTheBlockedFrozenScope(bool alreadyComplete) => WithProfile(async (window, session, fixture) =>
    {
        MediaTagSubject allowed = fixture.Subjects[0];
        MediaTagSubject.Local blocked = Assert.IsType<MediaTagSubject.Local>(fixture.Subjects[2]);
        TagId cat = Snapshot(session).Resolve("cat", out _)!.Id;
        TagId dog = Snapshot(session).Resolve("dog", out _)!.Id;
        await session.SetMediaSubjectTagAsync(cat, blocked, true);
        await session.SetMediaSubjectTagAsync(dog, blocked, true);
        if (alreadyComplete) await session.SetMediaSubjectTagAsync(dog, allowed, true);

        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, fixture.Entries[0], fixture.Entries[2]);
        Button stamp = ById<Button>(viewer, "GalleryStampStampAll");
        Button undo = ById<Button>(viewer, "GalleryStampUndo");
        ToggleButton dock = ById<ToggleButton>(viewer, "GalleryThreadTagsToggle");
        TextBlock summary = Assert.Single(dock.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "GalleryThreadDockSummary");
        PrivateTagStoreSnapshot before = Snapshot(session);
        LocalMediaTagTarget blockedRevision = Assert.IsType<LocalMediaTagTarget>(before.ResolveLocal(blocked.Observation).Target);
        CancellationToken writeToken = viewer.TagPanelController!.WriteToken;
        Assert.True(stamp.IsEffectivelyVisible && stamp.IsEnabled);

        const string refusal = "menu.unavailable.selection";
        string expected = Texts.T(refusal);
        if (alreadyComplete)
        {
            string success = Texts.T("tags.quick.stamp.complete");
            Click(stamp);
            await BooruTestSupport.WaitAsync(() => stamp.IsEnabled && summary.Text?.EndsWith(success, StringComparison.Ordinal) == true,
                "the admitted no-op stamp");
            Assert.False(undo.IsVisible);

            await WithProfileLockAsync(session.ProfileLeaseForTests, async _ =>
            {
                Click(stamp);
                await ProcessDispatcherInputAsync();
                Assert.False(stamp.IsEnabled);
                Assert.DoesNotContain(success, summary.Text);
                Click(dock);
                Assert.False(dock.IsChecked == true);
                Assert.DoesNotContain(success, summary.Text);
                Assert.DoesNotContain(success, AutomationProperties.GetItemStatus(dock));
            }, beforeUnlock: () => SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General));
        }
        else
        {
            SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
            expected += " " + Texts.T("tags.entry.added", "dog");
            Click(stamp);
        }

        await BooruTestSupport.WaitAsync(() => stamp.IsEnabled && summary.Text == expected, "the direct stamp refusal");
        Assert.True(summary.IsEffectivelyVisible);
        Assert.Equal(2, viewer.Filmstrip.Count);
        Assert.False(writeToken.IsCancellationRequested);
        PrivateTagStoreSnapshot after = Snapshot(session);
        Assert.Equal(before.Revision + (alreadyComplete ? 0 : 1), after.Revision);
        Assert.Equal(new[] { cat, dog }, after.TagsOf(allowed).Select(tag => tag.Id));
        AssertBlockedUnchanged(after);
        Assert.Empty(after.TagsOf(fixture.Subjects[1]));
        Assert.Empty(after.TagsOf(fixture.Subjects[3]));

        if (alreadyComplete)
        {
            Assert.False(undo.IsVisible);
            Assert.Equal(before.Fingerprint, after.Fingerprint);
        }
        else
        {
            Assert.True(undo.IsEffectivelyVisible && undo.IsEnabled);
            Click(undo); // Undo still works for the admitted target while the other target remains blocked.
            await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "undo of only the admitted write");
            PrivateTagStoreSnapshot restored = Snapshot(session);
            Assert.Equal(after.Revision + 1, restored.Revision);
            Assert.Equal(cat, Assert.Single(restored.TagsOf(allowed)).Id);
            AssertBlockedUnchanged(restored);
        }

        void AssertBlockedUnchanged(PrivateTagStoreSnapshot snapshot)
        {
            Assert.Equal(before.ResolveLocal(blocked.Observation), snapshot.ResolveLocal(blocked.Observation));
            Assert.Equal(before.TagsOf(blockedRevision).Select(tag => tag.Id), snapshot.TagsOf(blockedRevision).Select(tag => tag.Id));
            Assert.Equal(before.LocalRegistry.Find(blockedRevision.Occurrence)!.Revisions,
                snapshot.LocalRegistry.Find(blockedRevision.Occurrence)!.Revisions);
        }
    }, ceiling: BooruPostClaimRating.Explicit, stamp: ["cat", "dog"]);

    [Fact]
    public void CoveredGalleryStampServesDispatcherInputAndReadsTheCeilingBeforeReporting() => WithProfile(async (window, session, fixture) =>
    {
        MediaTagSubject subject = fixture.Subjects[2];
        TagId cat = Snapshot(session).Resolve("cat", out _)!.Id;
        await session.SetMediaSubjectTagAsync(cat, subject, true);
        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, fixture.Entries[2], fixture.Entries[0]);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        IQuickTagTarget target = surface.Session.Target;
        Assert.False(target.IsSelection);
        Assert.Equal(TagToggleState.All, target.Coverage().StateOf(cat));
        Assert.True(surface.StampButton.IsEffectivelyVisible && surface.StampButton.IsEnabled);
        PrivateTagStoreSnapshot before = Snapshot(session);
        TaskCompletionSource<QuickTagStampResult> finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        surface.StampApplied += result => finished.TrySetResult(result);
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        await WithProfileLockAsync(session.ProfileLeaseForTests, async _ =>
        {
            Click(surface.StampButton);
            await ProcessDispatcherInputAsync();
            Assert.True(surface.Session.Busy);
            Assert.False(finished.Task.IsCompleted);
            Assert.NotEqual(QuickTagStatusKind.StampComplete, surface.Session.Status.Kind);
        }, beforeUnlock: () => SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General));

        QuickTagStampResult refused = await finished.Task.WaitAsync(deadline);
        Assert.Equal(QuickTagStampOutcome.Refused, refused.Outcome);
        Assert.Same(target, refused.Target);
        Assert.Equal(0, refused.Given);
        Assert.Equal("menu.unavailable.target", surface.Session.Status.MessageKey);
        await BooruTestSupport.WaitAsync(() => surface.Status.Text == Texts.T("menu.unavailable.target"), "the footer refusal");
        SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.Explicit);
        List<QuickTagStampResult> completions = [];
        surface.StampApplied += completions.Add;
        QuickTagStampResult retry = await surface.ApplyStampAsync(reportAlreadyComplete: true);
        Assert.True(retry.FinishesMedium(target));
        Assert.Same(retry, Assert.Single(completions));
        Assert.Equal(QuickTagStatusKind.StampComplete, surface.Session.Status.Kind);
        Assert.Empty(surface.Session.UndoSteps);
        PrivateTagStoreSnapshot after = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
        Assert.Equal(before.Revision, after.Revision);
        Assert.Equal(before.Fingerprint, after.Fingerprint);
    }, ceiling: BooruPostClaimRating.Explicit, stamp: ["cat"]);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void StampAndNextOpensThePanelAndWaitsForAdmissionBeforeDeciding(bool card, bool revoke) => WithProfile(async (window, session, fixture) =>
    {
        GalleryEntry[] entries = [fixture.Entries[2], fixture.Entries[1]];
        TagId cat = Snapshot(session).Resolve("cat", out _)!.Id;
        await session.SetMediaSubjectTagAsync(cat, fixture.Subjects[2], true);
        GalleryViewer viewer = await OpenStampWalkAsync(window, session, entries);
        TaggingWalk walk = Assert.IsType<TaggingWalk>(viewer.Tagging);
        viewer.SetCardMode(card, persist: false);
        viewer.CloseTagPanel();
        window.UpdateLayout();
        Assert.Null(viewer.TagSurface);
        Button stamp = card ? Assert.Single(viewer.TaggingCards.Zip(viewer.TaggingCardButtons), pair => pair.First.Kind == TaggingCardKind.Stamp).Second
            : viewer.TaggingStampButton;
        Assert.True(stamp.IsEffectivelyVisible && stamp.IsEnabled);
        PrivateTagStoreSnapshot before = Snapshot(session);
        if (!revoke) SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
        await WithProfileLockAsync(session.ProfileLeaseForTests, async _ =>
        {
            Click(stamp);
            await ProcessDispatcherInputAsync();
            QuickTagSurface reopened = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
            Assert.True(reopened.Session.Busy);
            Assert.Equal(TagToggleState.All, reopened.Session.Target.Coverage().StateOf(cat));
            Assert.NotEqual(QuickTagStatusKind.StampComplete, reopened.Session.Status.Kind);
            Assert.Equal(entries[0].EntryKey, viewer.CurrentEntry?.EntryKey);
            Assert.Equal(TagQueueState.Open, walk.StateOf(0));
            Assert.Equal(0, walk.Steps);
        }, beforeUnlock: () => SetCeiling(session.ProfileLeaseForTests,
            revoke ? BooruPostClaimRating.General : BooruPostClaimRating.Explicit));

        if (revoke)
        {
            await BooruTestSupport.WaitAsync(() => viewer.TagSurface?.Session.Status.MessageKey == "menu.unavailable.target", "the stamp refusal");
            Assert.Equal(entries[0].EntryKey, viewer.CurrentEntry?.EntryKey);
            Assert.Equal(0, walk.Steps);
        }
        else
        {
            await BooruTestSupport.WaitAsync(() => walk.StateOf(0) == TagQueueState.Done && !walk.Busy
                && viewer.CurrentEntry?.EntryKey == entries[1].EntryKey, "the admitted decision and next medium");
            Assert.Equal(1, walk.Steps);
            string rating = Texts.T("booru.rating.badge", BooruMessages.Rating(BooruPostClaimRating.General));
            await BooruTestSupport.WaitAsync(() => viewer.TagSurface!.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Any(line => line.Text == rating), "the next medium's catalog rating in the tag panel");
        }
        TagQueueSnapshot saved = await session.LoadTagQueueAsync();
        Assert.Equal(revoke ? TagQueueState.Open : TagQueueState.Done, saved.Items[saved.IndexOf(walk.Items[0].Key)].State);
        Assert.Equal(TagQueueState.Open, saved.Items[saved.IndexOf(walk.Items[1].Key)].State);
        Assert.Equal(before.Fingerprint, session.GetPrivateTagSnapshot().Snapshot?.Fingerprint);
    }, ceiling: BooruPostClaimRating.Explicit, stamp: ["cat"]);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CoveredGallerySelectionWaitsForItsOwnScopeOnTheFooterAndDock(bool dock, bool revoke) => WithProfile(async (window, session, fixture) =>
    {
        GalleryEntry marked = fixture.Entries[2], other = fixture.Entries[1];
        TagId cat = Snapshot(session).Resolve("cat", out _)!.Id;
        await session.SetMediaSubjectTagAsync(cat, fixture.Subjects[2], true);
        GalleryEntry[] entries = dock ? [marked] : [marked, other];
        await window.ArchivePage.OpenFavoritesGallery!(entries, marked.EntryKey, () => { });
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(ById<ContentControl>(window, "GalleryHost").Content);
        await viewer.MediaDetailsTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        window.UpdateLayout();
        OpenGalleryTags(window, viewer);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        if (!dock)
        {
            Assert.True(surface.Execute(new(QuickTagKeyAction.MarkNext)));
            await BooruTestSupport.WaitAsync(() => viewer.TagPanelController?.Entry.EntryKey == other.EntryKey, "paging past the single mark");
            await viewer.MediaDetailsTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.Equal(1, viewer.Marks?.Count);
            Assert.True(surface.Session.Target.IsSelection);
            Assert.Equal(1, surface.Session.Target.Coverage().Total);
            Assert.Equal(TagToggleState.All, surface.Session.Target.Coverage().StateOf(cat));
        }
        Button stamp = dock ? ById<Button>(viewer, "GalleryStampStampAll") : surface.StampButton;
        TextBlock status = dock ? ById<TextBlock>(viewer, "GalleryStampStatus") : surface.Status;
        Assert.True(stamp.IsEffectivelyVisible && stamp.IsEnabled);
        if (dock) Assert.True(string.IsNullOrEmpty(status.Text));
        PrivateTagStoreSnapshot before = Snapshot(session);
        if (!revoke) SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
        await WithProfileLockAsync(session.ProfileLeaseForTests, async _ =>
        {
            Click(stamp);
            await ProcessDispatcherInputAsync();
            if (dock)
            {
                Assert.False(stamp.IsEnabled);
                Assert.True(string.IsNullOrEmpty(status.Text));
            }
            else
            {
                Assert.True(surface.Session.Busy);
                Assert.NotEqual(QuickTagStatusKind.StampComplete, surface.Session.Status.Kind);
                Assert.Equal(other.EntryKey, viewer.CurrentEntry?.EntryKey);
            }
        }, beforeUnlock: () => SetCeiling(session.ProfileLeaseForTests,
            revoke ? BooruPostClaimRating.General : BooruPostClaimRating.Explicit));

        string expected = Texts.T(revoke ? "menu.unavailable.selection" : "tags.quick.stamp.complete");
        await BooruTestSupport.WaitAsync(() => stamp.IsEnabled && status.Text?.EndsWith(expected, StringComparison.Ordinal) == true,
            "the result for the frozen selection");
        if (dock) Assert.False(ById<Button>(viewer, "GalleryStampUndo").IsVisible);
        else
        {
            Assert.Empty(surface.Session.UndoSteps);
            Assert.Equal(other.EntryKey, viewer.CurrentEntry?.EntryKey);
            if (!revoke)
            {
                await WithProfileLockAsync(session.ProfileLeaseForTests, async _ =>
                {
                    Click(stamp);
                    await ProcessDispatcherInputAsync();
                    Assert.True(surface.Session.Busy);
                    Assert.NotEqual(expected, status.Text);
                }, beforeUnlock: () => SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General));
                await BooruTestSupport.WaitAsync(() => status.Text == Texts.T("menu.unavailable.selection"), "the renewed check's refusal");
            }
        }
        Assert.Equal(before.Fingerprint, session.GetPrivateTagSnapshot().Snapshot?.Fingerprint);
    }, ceiling: BooruPostClaimRating.Explicit, stamp: ["cat"]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStampForOneMarkCannotDecideAnotherQueueItemOrFollowNavigation(bool moveBack) => WithProfile(async (window, session, fixture) =>
    {
        GalleryEntry[] entries = [fixture.Entries[0], fixture.Entries[1]];
        GalleryViewer viewer = await OpenStampWalkAsync(window, session, entries);
        viewer.SetCardMode(true, persist: false);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        Assert.True(surface.Execute(new(QuickTagKeyAction.MarkNext)));
        await BooruTestSupport.WaitAsync(() => viewer.TagPanelController?.Entry.EntryKey == entries[1].EntryKey
            && viewer.TaggingStampButton.IsEnabled, "the unmarked queue item");
        IQuickTagTarget target = surface.Session.Target;
        Assert.True(target.IsSelection);
        Assert.Equal(1, target.Coverage().Total);
        Assert.Equal(TagToggleState.All, target.Coverage().StateOf(Snapshot(session).Resolve("cat", out _)!.Id));
        Task? stamping = null;
        await WithProfileLockAsync(session.ProfileLeaseForTests, async release =>
        {
            stamping = viewer.ApplyCardAsync(TaggingCardActions.Find("stamp")!);
            await ProcessDispatcherInputAsync();
            Assert.True(surface.Session.Busy);
            Assert.False(stamping.IsCompleted);
            if (moveBack)
            {
                release();
                Assert.True(surface.Execute(new(QuickTagKeyAction.Previous)));
            }
        });
        await stamping!.WaitAsync(BooruComponentDispatcher.Cancellation);
        Assert.Same(target, surface.Session.Target);
        Assert.Equal(entries[moveBack ? 0 : 1].EntryKey, viewer.CurrentEntry?.EntryKey);
        Assert.Equal(moveBack ? QuickTagStatusKind.None : QuickTagStatusKind.StampComplete, surface.Session.Status.Kind);
        Assert.Equal(0, viewer.Tagging!.Steps);
        Assert.All((await session.LoadTagQueueAsync()).Items, item => Assert.Equal(TagQueueState.Open, item.State));
        AssertInitialTags(session, fixture);
    }, stamp: ["cat"]);

    private static async Task<GalleryViewer> OpenStampWalkAsync(MainWindow window, DesktopSessionHost session, GalleryEntry[] entries)
    {
        TagQueueItem[] items = entries.Select(entry => Assert.IsType<TagQueueItem>(TagQueueItem.From(entry, DateTimeOffset.UnixEpoch))).ToArray();
        TagQueueAddResult added = await session.EnqueueTagQueueAsync(items);
        Assert.Equal(items.Length, added.Added);
        await window.OpenTaggingWalkAsync(added.Snapshot, items, entries, entries[0].EntryKey);
        window.UpdateLayout();
        return Assert.IsType<GalleryViewer>(ById<ContentControl>(window, "GalleryHost").Content);
    }

    private static Task ProcessDispatcherInputAsync()
    {
        TaskCompletionSource input = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() => input.SetResult(), DispatcherPriority.Input);
        return input.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
    }

    [Theory]
    [InlineData("post")]
    [InlineData("close")]
    [InlineData("next")]
    public void CoveredGalleryStampDropsItsResultWhenLeavingTheTarget(string command) => WithProfile(async (window, session, fixture) =>
    {
        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, fixture.Entries[0], fixture.Entries[1]);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        IQuickTagTarget target = surface.Session.Target;
        Assert.Equal(TagToggleState.All, target.Coverage().StateOf(Snapshot(session).Resolve("cat", out _)!.Id));
        int reports = 0;
        surface.StampApplied += _ => reports++;
        Task<QuickTagStampResult>? stamp = null;
        PrivateTagStoreSnapshot before = Snapshot(session);
        await WithProfileLockAsync(session.ProfileLeaseForTests, release =>
        {
            stamp = surface.ApplyStampAsync(reportAlreadyComplete: true);
            Assert.False(stamp.IsCompleted);
            // Let unrelated navigation work take the lease, but change the target in this dispatcher turn.
            release();
            if (command == "next")
                Click(Assert.Single(viewer.GetVisualDescendants().OfType<Button>(), b => b.Name == "GalleryNext"));
            else
            {
                Click(command == "post" ? viewer.SidePanel.PostButton : viewer.SidePanel.CloseButton);
                Assert.False(viewer.IsTagPanelOpen);
                Assert.True(surface.WriteToken.IsCancellationRequested);
            }
            return Task.CompletedTask;
        });
        Assert.False((await stamp!).FinishesMedium(target));
        if (command == "next")
        {
            await BooruTestSupport.WaitAsync(() => viewer.CurrentEntry?.EntryKey == fixture.Entries[1].EntryKey
                && !ReferenceEquals(surface.Session.Target, target), "the new gallery target");
            Assert.False(surface.WriteToken.IsCancellationRequested);
        }
        Assert.Equal(0, reports);
        Assert.Equal(QuickTagStatusKind.None, surface.Session.Status.Kind);
        Assert.Empty(surface.Session.UndoSteps);
        Assert.Equal(before.Fingerprint, session.GetPrivateTagSnapshot().Snapshot?.Fingerprint);
    }, stamp: ["cat"]);

    private static async Task WithProfileLockAsync(ProfileLease lease, Func<Action, Task> onDispatcher, Action? beforeUnlock = null)
    {
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        TaskCompletionSource locked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        Task writer = Task.Run(() => lease.RunExclusive(() =>
        {
            locked.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), deadline), "The stamp click held the dispatcher behind the profile lease.");
            beforeUnlock?.Invoke();
            return true;
        }));
        try
        {
            await locked.Task.WaitAsync(deadline);
            await onDispatcher(release.Set);
        }
        finally { release.Set(); await writer; }
    }

    [Fact]
    public void GalleryStampSingleTargetRelocalizesTheRefusalAndKeepsTheWrittenTag() => WithProfile(async (window, session, fixture) =>
    {
        MediaTagSubject subject = fixture.Subjects[2];
        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, fixture.Entries[2], fixture.Entries[0]);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        IQuickTagTarget target = surface.Session.Target;
        Assert.False(target.IsSelection);
        Assert.Equal(1, target.Coverage().Total);
        long revision = Snapshot(session).Revision;
        surface.Session.Applied += _ => SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);

        QuickTagStampResult result = await surface.ApplyStampAsync();
        Assert.Equal(QuickTagStampOutcome.Partial, result.Outcome);
        Assert.Equal(1, result.Given);
        Assert.Same(target, result.Target);
        TagDialogChange undo = Assert.Single(surface.Session.UndoSteps);
        Assert.Equal("dog", undo.Name);
        Assert.Equal(subject, MediaTagSubjects.WithoutRegistration(Assert.Single(undo.Subjects)));
        const string messageKey = "menu.unavailable.target";
        Assert.Equal(messageKey, surface.Session.Status.MessageKey);
        await AssertStampStatusRelocalizesAsync(surface.Status, messageKey, "dog");
        await viewer.MediaDetailsTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        Assert.Equal(fixture.Entries[2].EntryKey, viewer.CurrentEntry?.EntryKey);
        Assert.Equal(fixture.Entries[2].EntryKey, viewer.TagPanelController?.Entry.EntryKey);
        Assert.False(surface.Session.Target.IsSelection);
        Assert.Equal(1, surface.Session.Target.Coverage().Total);
        Assert.Equal(TagToggleState.All, surface.Session.Target.Coverage().StateOf(undo.Tag));
        Assert.Same(undo, Assert.Single(surface.Session.UndoSteps));
        PrivateTagStoreSnapshot saved = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
        Assert.Equal(revision + 1, saved.Revision);
        Assert.Equal("dog", Assert.Single(saved.TagsOf(subject)).Name.Display);
    }, ceiling: BooruPostClaimRating.Explicit, stamp: ["dog"]);

    private static async Task AssertStampStatusRelocalizesAsync(TextBlock status, string reason, string? added)
    {
        string ExpectedStatus() => added == null ? Texts.T(reason)
            : Texts.T(reason) + " " + Texts.T("tags.entry.added", added);
        string original = ExpectedStatus();
        await BooruTestSupport.WaitAsync(() => status.Text == original, "the initial stamp result");
        Assert.True(status.IsEffectivelyVisible);
        Texts.SetLanguage("de");
        string translated = ExpectedStatus();
        Assert.NotEqual(original, translated);
        await BooruTestSupport.WaitAsync(() => status.Text == translated, "the current-language stamp result");
        Assert.True(status.IsEffectivelyVisible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GalleryPanelFooterStampReadsTheCurrentCeilingAtWriteTime(bool marked) => WithProfile(async (window, session, fixture) =>
    {
        GalleryEntry[] entries = marked ? [fixture.Entries[0], fixture.Entries[2]] : [fixture.Entries[2], fixture.Entries[0]];
        GalleryViewer viewer = await OpenGalleryWithTwoEntriesAsync(window, entries[0], entries[1]);
        if (marked) Click(ById<Button>(viewer, "GalleryMarkAll"));
        Assert.Equal(marked ? 2 : 0, viewer.Marks?.Count);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        Assert.Equal(marked ? 2 : 1, surface.Session.Target.Coverage().Total);
        Button stamp = surface.StampButton;
        Assert.True(stamp.IsEffectivelyVisible);
        Assert.True(stamp.IsEnabled);

        long revision = Snapshot(session).Revision;
        MediaTagSubject.Local blocked = Assert.IsType<MediaTagSubject.Local>(fixture.Subjects[2]);
        var (entered, release) = HoldStampWrite(session, blocked);
        TaskCompletionSource<QuickTagStampResult> finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        surface.StampApplied += result => finished.TrySetResult(result);
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        try
        {
            Click(stamp);
            CancellationToken write = await entered.Task.WaitAsync(deadline);
            SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
            Assert.True(viewer.IsTagPanelOpen);
            Assert.Same(surface, viewer.TagSurface);
            Assert.False(surface.WriteToken.IsCancellationRequested);
            Assert.False(write.IsCancellationRequested);
        }
        finally { release.TrySetResult(); }

        Assert.Equal(QuickTagStampOutcome.Refused, (await finished.Task.WaitAsync(deadline)).Outcome);
        Assert.Equal("tags.media.error.unavailable", surface.Session.Status.MessageKey);
        Assert.Equal(revision, session.GetPrivateTagSnapshot().Snapshot?.Revision);
        AssertInitialTags(session, fixture);
    }, ceiling: BooruPostClaimRating.Explicit, stamp: ["dog", "cat"]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MediaPageWholeViewStampReadsTheCurrentCeilingAtWriteTime(bool direct) => WithProfile(async (window, session, fixture) =>
    {
        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        page.ApplyWorkView(WorkView.Simple, viewChanged: true);
        Assert.Null(page.AddFilterTerm(MediaFilterTerm.Flag(MediaFilterField.Favorite)));
        await page.PresentTask;
        Assert.Equal(3, ById<ListBox>(page, "MediaGrid").ItemCount);

        if (direct)
        {
            MediaTagSubject.Local blocked = Assert.IsType<MediaTagSubject.Local>(fixture.Subjects[2]);
            var (entered, release) = HoldStampWrite(session, blocked);
            Button stampSource = MediaMatchStampSource(page);
            try
            {
                ConfirmMediaMatchStamp(page);
                CancellationToken write = await entered.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.False(stampSource.IsEnabled);
                SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
                Assert.False(write.IsCancellationRequested);
            }
            finally { release.TrySetResult(); }
            await BooruTestSupport.WaitAsync(() => stampSource.IsEnabled, "the rejected media stamp to finish");
            Assert.Equal(Texts.T("tags.media.error.unavailable"), ById<TextBlock>(page, "MediaStampStatus").Text);
        }
        else
        {
            InvokeMediaMatchAction(page, "MediaStampTagAll");
            QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
            QuickTagSurface surface = Assert.IsType<QuickTagSurface>(popover.Surface);
            Assert.Equal(3, surface.Session.Target.Coverage().Total);
            long revision = Snapshot(session).Revision;
            Click(surface.StampButton);
            Button yes = ById<Button>(page, "MediaStampConfirmYes");
            await BooruTestSupport.WaitAsync(() => yes.IsEffectivelyVisible, "the popover to hand off to confirmation");
            Assert.False(popover.IsOpen);
            Assert.Equal(revision, Snapshot(session).Revision);
            SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
            Click(yes);
            await page.PresentTask;
            Assert.Equal(revision, Snapshot(session).Revision);
        }
        AssertInitialTags(session, fixture);
    }, ceiling: BooruPostClaimRating.Explicit, stamp: ["dog", "cat"]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MediaPageWholeViewStampChecksAlreadyTaggedTargetsBeforeReportingCompletion(bool alreadyComplete) => WithProfile(async (window, session, fixture) =>
    {
        MediaTagSubject allowed = fixture.Subjects[0];
        MediaTagSubject.Local blocked = Assert.IsType<MediaTagSubject.Local>(fixture.Subjects[2]);
        TagId cat = Snapshot(session).Resolve("cat", out _)!.Id;
        TagId dog = Snapshot(session).Resolve("dog", out _)!.Id;
        await session.SetMediaSubjectTagAsync(cat, blocked, true);
        await session.SetMediaSubjectTagAsync(dog, blocked, true);
        if (alreadyComplete) await session.SetMediaSubjectTagAsync(dog, allowed, true);

        Click(ById<Button>(window, "MediaNavigationButton"));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        page.ApplyWorkView(WorkView.Simple, viewChanged: true);
        Assert.Null(page.AddFilterTerm(MediaFilterTerm.Tag(cat.Value)));
        await page.PresentTask;
        ListBox grid = ById<ListBox>(page, "MediaGrid");
        Assert.Equal(new[] { "101", "103" }, grid.Items.Cast<MediaLibraryTileRow>().Select(row => row.Entry.BooruPostId).Order());
        Assert.Equal(-1, grid.SelectedIndex);
        Button stamp = MediaMatchStampSource(page);
        Button undo = ById<Button>(page, "MediaStampUndo");
        TextBlock status = ById<TextBlock>(page, "MediaStampStatus");
        Assert.False(stamp.IsEffectivelyVisible);
        Assert.True(stamp.IsEnabled);

        PrivateTagStoreSnapshot before = Snapshot(session);
        LocalMediaTagTarget blockedRevision = Assert.IsType<LocalMediaTagTarget>(before.ResolveLocal(blocked.Observation).Target);
        Func<BooruContentProfileSnapshot> readProfile = Assert.IsType<Func<BooruContentProfileSnapshot>>(page.ReadContentProfile);
        BooruContentProfileSnapshot displayed = readProfile();
        // Keep the admitted projection for the click only. The write and completion checks read the live profile.
        SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.General);
        page.ReadContentProfile = () => displayed;
        try { ConfirmMediaMatchStamp(page); }
        finally { page.ReadContentProfile = readProfile; }

        string refusal = Texts.T("menu.unavailable.selection");
        string expected = alreadyComplete ? refusal : refusal + " " + Texts.T("tags.entry.added", "dog");
        await BooruTestSupport.WaitAsync(() => stamp.IsEnabled && status.Text == expected, "the whole-view stamp refusal or partial result");
        Assert.True(status.IsEffectivelyVisible);
        PrivateTagStoreSnapshot after = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
        Assert.Equal(before.Revision + (alreadyComplete ? 0 : 1), after.Revision);
        Assert.Equal(new[] { cat, dog }, after.TagsOf(allowed).Select(tag => tag.Id));
        AssertBlockedUnchanged(after);
        Assert.Empty(after.TagsOf(fixture.Subjects[1]));
        Assert.Empty(after.TagsOf(fixture.Subjects[3]));

        if (alreadyComplete)
        {
            Assert.False(undo.IsVisible);
            Assert.Equal(before.Fingerprint, after.Fingerprint);
            SetCeiling(session.ProfileLeaseForTests, BooruPostClaimRating.Explicit);
            ConfirmMediaMatchStamp(page);
            await BooruTestSupport.WaitAsync(() => stamp.IsEnabled &&
                status.Text?.EndsWith(Texts.T("tags.quick.stamp.complete"), StringComparison.Ordinal) == true, "the admitted whole-view no-op");
            Assert.False(undo.IsVisible);
            PrivateTagStoreSnapshot retry = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
            Assert.Equal(after.Revision, retry.Revision);
            Assert.Equal(after.Fingerprint, retry.Fingerprint);
        }
        else
        {
            Assert.True(undo.IsEffectivelyVisible && undo.IsEnabled);
            Click(undo);
            await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "the single whole-view undo step");
            PrivateTagStoreSnapshot restored = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
            Assert.Equal(after.Revision + 1, restored.Revision);
            Assert.Equal(cat, Assert.Single(restored.TagsOf(allowed)).Id);
            AssertBlockedUnchanged(restored);
        }

        void AssertBlockedUnchanged(PrivateTagStoreSnapshot snapshot)
        {
            Assert.Equal(before.ResolveLocal(blocked.Observation), snapshot.ResolveLocal(blocked.Observation));
            Assert.Equal(before.TagsOf(blockedRevision).Select(tag => tag.Id), snapshot.TagsOf(blockedRevision).Select(tag => tag.Id));
            Assert.Equal(before.LocalRegistry.Find(blockedRevision.Occurrence)!.Revisions,
                snapshot.LocalRegistry.Find(blockedRevision.Occurrence)!.Revisions);
        }
    }, ceiling: BooruPostClaimRating.Explicit, stamp: ["cat", "dog"]);

    [Fact]
    public void MacStampGestureWorksInMediaAndGallery()
    {
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: ShortcutPlatform.MacOS);
        KeyEventArgs stamp = new() { Key = Key.Enter, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift };
        Assert.True(bindings.Matches(stamp, QuickTagCommands.StampApply, "media"));
        Assert.True(bindings.Matches(stamp, QuickTagCommands.StampApply, "gallery"));
        Assert.Empty(bindings.For(MediaStampBar.TagAll));
        Assert.Empty(bindings.For(MediaStampBar.StampAll));
    }

    private static void AssertTagAll(Visual view, string prefix)
    {
        Button tagAll = ById<Button>(view, prefix + "TagAll");
        Assert.True(tagAll.IsEnabled);
        Assert.Contains("2 of 3", tagAll.Content?.ToString());
        Click(tagAll);
        QuickTagPopover popover = Assert.IsType<QuickTagPopover>(QuickTagPopover.Current);
        QuickTagSurface surface = Assert.IsType<QuickTagSurface>(popover.Surface);
        Assert.Equal(2, surface.Session.Target.Coverage().Total);
        Assert.Contains("2 of 3", surface.TargetLabel);
        popover.Close();
    }

    private static async Task AssertStampAndUndoAsync(Visual view, DesktopSessionHost session, Fixture fixture, string prefix)
    {
        if (view is MediaPage page) ConfirmMediaMatchStamp(page);
        else
        {
            Button stamp = ById<Button>(view, prefix + "StampAll");
            Assert.True(stamp.IsEnabled);
            Click(stamp);
        }
        Button undo = ById<Button>(view, prefix + "Undo");
        await BooruTestSupport.WaitAsync(() => undo.IsEffectivelyVisible && undo.IsEnabled, "the joined Undo action");
        Assert.Contains("2 of 3", ById<TextBlock>(view, prefix + "Status").Text);
        PrivateTagStoreSnapshot stamped = Snapshot(session);
        Assert.All(fixture.Subjects[..2], subject => Assert.Equal(2, stamped.TagsOf(subject).Count));
        Assert.All(fixture.Subjects[2..], subject => Assert.Empty(stamped.TagsOf(subject)));
        Click(undo);
        await BooruTestSupport.WaitAsync(() => !undo.IsEffectivelyVisible, "the entire stamp to be undone");
        AssertInitialTags(session, fixture);
    }

    private static MenuFlyout OpenMediaMatchMenu(MediaPage page)
    {
        Button more = ById<Button>(page, "MediaMore");
        Assert.True(more.IsEffectivelyVisible && more.Focus());
        MenuFlyout flyout = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);
        flyout.ShowAt(more);
        Assert.True(flyout.IsOpen);
        return flyout;
    }

    private static Button MediaMatchStampSource(MediaPage page) =>
        Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == "MediaStampStampAll");

    private static MenuItem MatchItem(MenuFlyout flyout, string id) =>
        Assert.Single(flyout.Items.OfType<MenuItem>(), item => AutomationProperties.GetAutomationId(item) == id);

    private static void InvokeMediaMatchAction(MediaPage page, string id)
    {
        MenuFlyout flyout = OpenMediaMatchMenu(page);
        MenuItem item = MatchItem(flyout, id);
        Assert.True(item.IsEnabled && item.Command!.CanExecute(null));
        flyout.Hide();
        item.Command!.Execute(null);
    }

    private static void ConfirmMediaMatchStamp(MediaPage page)
    {
        InvokeMediaMatchAction(page, "MediaStampStampAll");
        Button yes = ById<Button>(page, "MediaStampConfirmYes");
        Assert.True(yes.IsEffectivelyVisible);
        Click(yes);
    }

    private static void AssertInitialTags(DesktopSessionHost session, Fixture fixture)
    {
        PrivateTagStoreSnapshot restored = Snapshot(session);
        Assert.Equal("cat", Assert.Single(restored.TagsOf(fixture.Subjects[0])).Name.Display);
        Assert.All(fixture.Subjects[1..], subject => Assert.Empty(restored.TagsOf(subject)));
    }

    private static bool GalleryDetailsPending(GalleryViewer viewer) =>
        (bool)typeof(GalleryViewer).GetField("_detailsPending", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(viewer)!;

    // Why a key that should open the panel did not (diagnosis only).
    private static string GalleryTagKeyState(GalleryViewer viewer)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        object? Field(string name) => typeof(GalleryViewer).GetField(name, flags)?.GetValue(viewer);
        return $"[detailsPending={Field("_detailsPending")}, tagNamesNull={Field("_tagNames") == null}, navigationPending={Field("_navigationPending")}, " +
            $"interactionAvailable={Field("_interactionAvailable")}, contextOpen={Field("_contextOpen")}, freeTagMode={Field("_freeTagMode")}, " +
            $"owner={Field("_taggingOwner") != null}, entryNull={Field("_entry") == null}]";
    }

    private static void OpenGalleryTags(Window window, GalleryViewer viewer)
    {
        const string shortcut = "media.tags.edit";
        Assert.True(viewer.Focus());
        KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture(shortcut));
        viewer.RouteKeyForTests(new KeyEventArgs { Key = gesture.Key, KeyModifiers = gesture.KeyModifiers, Source = viewer });
        Assert.True(viewer.IsTagPanelOpen, shortcut + " " + GalleryTagKeyState(viewer));
        window.UpdateLayout();
        ToggleButton dock = ById<ToggleButton>(viewer, "GalleryThreadTagsToggle");
        if (dock.IsChecked != true) Click(dock);
        window.UpdateLayout();
    }

    private static async Task<GalleryViewer> OpenGalleryWithTwoEntriesAsync(MainWindow window, GalleryEntry first, GalleryEntry second)
    {
        await window.ArchivePage.OpenFavoritesGallery!([first, second], first.EntryKey, () => { });
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(ById<ContentControl>(window, "GalleryHost").Content);
        Assert.Equal(2, viewer.Filmstrip.Count);
        await viewer.MediaDetailsTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        window.UpdateLayout();
        OpenGalleryTags(window, viewer);
        return viewer;
    }

    private static void CorrectSecondGalleryRating(DesktopSessionHost session) =>
        new BooruCatalogStore(session.ProfileDirectory, session.ProfileLeaseForTests).UpsertPost(
            new("danbooru", "102", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit, RawRating: "e"),
            DateTimeOffset.UnixEpoch.AddDays(1));

    private static (TaskCompletionSource<CancellationToken> Entered, TaskCompletionSource Release) HoldStampWrite(
        DesktopSessionHost session, MediaTagSubject.Local blocked, int matchingWrite = 1)
    {
        CancellationToken deadline = BooruComponentDispatcher.Cancellation;
        TaskCompletionSource<CancellationToken> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int checks = 0;
        session.LocalMediaChecksForTests = async (observations, token) =>
        {
            if (observations.Contains(blocked.Observation) && Interlocked.Increment(ref checks) >= matchingWrite)
            {
                entered.TrySetResult(token);
                await release.Task.WaitAsync(deadline);
            }
            return await LocalMediaTagRevalidation.CheckAsync(observations, session.OpenArchiveReaderAsync,
                MediaAssetReader.OpenAsync, verifyBytes: true, token, readBooru: session.ReadBooruCatalog);
        };
        return (entered, release);
    }

    private static PrivateTagStoreSnapshot Snapshot(DesktopSessionHost session) =>
        Assert.IsType<PrivateTagStoreSnapshot>(session.GetPublishedPrivateTagSnapshot().Snapshot);

    private static T ById<T>(Visual root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PressMediaStamp(ListBox grid)
    {
        KeyGesture gesture = ShortcutGesture.Parse("Primary+Shift+Enter").Resolve(EffectiveShortcutBindings.CurrentPlatform);
        KeyEventArgs key = new()
        {
            RoutedEvent = InputElement.KeyDownEvent, Source = grid, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers
        };
        grid.RaiseEvent(key);
        Assert.True(key.Handled);
    }

    private sealed record Fixture(GalleryEntry[] Entries, MediaTagSubject[] Subjects);

    private static void WithProfile(Func<MainWindow, DesktopSessionHost, Fixture, Task> exercise,
        BooruPostClaimRating ceiling = BooruPostClaimRating.General, string[]? stamp = null) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temporary = new();
            new Config
            {
                FirstRunSetupVersion = 1,
                DownloadsPaused = true,
                DownloadPath = Path.Combine(temporary.Path, "downloads"),
                Language = "en",
                SaveUrlsOnExit = false,
                TagStamp = stamp ?? ["cat", "dog"]
            }.SaveConfig(temporary.Path);
            Fixture fixture = await SeedProfileAsync(temporary.Path, ceiling);
            await using DesktopSessionHost session = new(temporary.Path, [],
                updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(session) { Width = 1500, Height = 900 };
            try
            {
                window.Show();
                await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                window.PlatformImpl!.Activated?.Invoke();
                await exercise(window, session, fixture);
            }
            finally { QuickTagPopover.Current?.Close(); }
        });

    private static void SetCeiling(ProfileLease lease, BooruPostClaimRating ceiling)
    {
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        BooruContentProfileStore profile = new(lease);
        profile.SaveAdmitted(new BooruContentSettings(ceiling, string.Empty, []), profile.Load().Revision, writer);
    }

    private static async Task<Fixture> SeedProfileAsync(string path, BooruPostClaimRating ceiling)
    {
        using ProfileLease lease = ProfileLease.Acquire(path);
        lease.Admission.CompleteStartup();
        SetCeiling(lease, ceiling);
        BooruCatalogStore catalog = new(path, lease);
        FavoriteStore favorites = new(path, lease);
        for (int index = 0; index < 5; index++)
        {
            string id = (101 + index).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string directory = Path.Combine(path, "downloads", id);
            Directory.CreateDirectory(directory);
            const string name = "fixture.png";
            string image = Path.Combine(directory, name);
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");
            byte[] bytes = [.. png, (byte)index];
            await File.WriteAllBytesAsync(image, bytes);
            string url = "https://offline.invalid/" + id;
            var record = new
            {
                MediaIdentifier = BooruMediaIdentity.MediaIdentifier(id), Variant = "original", SourceUrl = url,
                FileName = name, OriginalFileName = name, Length = bytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                Md5 = Convert.ToBase64String(MD5.HashData(bytes))
            };
            await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
                JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [name] = record } }));
            MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
            MediaAssetReference asset = Assert.Single(manifest.GetPage());
            BooruPostClaimRating rating = index == 2 ? BooruPostClaimRating.Explicit : BooruPostClaimRating.General;
            catalog.UpsertPost(new BooruPostClaim("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating, RawRating: index == 2 ? "e" : "g"),
                DateTimeOffset.UnixEpoch);
            catalog.LinkLocalAsset("danbooru", id, asset.AssetId, image);
            if (index < 3)
                favorites.SetFavorite(new FavoriteEntry(FavoriteAssetKey.From(BooruMediaIdentity.Thread(id), asset), bytes.Length, name), true);
            if (id == "105") Directory.Delete(directory, recursive: true);
        }
        catalog.UpsertPost(new BooruPostClaim("danbooru", "106", BooruPostClaimPresence.Rating,
            Rating: BooruPostClaimRating.General, RawRating: "g"), DateTimeOffset.UnixEpoch);

        BooruCatalogSnapshot saved = catalog.Read();
        (IReadOnlyList<MediaLibraryEntry> projected, int unreadable) = await BooruMediaProjection.EntriesAsync(saved, MediaAssetReader.OpenAsync);
        Assert.Equal(0, unreadable);
        Assert.Equal(new[] { "101", "102", "103", "104", "105" }, projected.Select(entry => entry.BooruPostId));
        MediaLibraryEntry unavailable = projected[4];
        Assert.Equal(MediaLibraryPresence.Missing, unavailable.Presence);
        Assert.Null(await BooruMediaGallery.ResolveAsync(unavailable, saved, MediaAssetReader.OpenAsync));

        GalleryEntry[] entries = new GalleryEntry[4];
        for (int index = 0; index < entries.Length; index++)
            entries[index] = Assert.IsType<GalleryEntry>(await BooruMediaGallery.ResolveAsync(projected[index], saved, MediaAssetReader.OpenAsync));
        MediaTagSubject[] subjects = entries.Select(entry => Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(entry))).ToArray();
        PrivateTagStore tags = new(path, lease);
        tags.DefineAndSetMediaSubjects("cat", [subjects[0]]);
        tags.Define("dog");
        return new(entries, subjects);
    }
}
