using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using Microsoft.Extensions.Time.Testing;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class SearchCarryOfferKeepFocusTests
{
    private const BindingFlags InstanceNonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(Key.Enter)]
    [InlineData(Key.Space)]
    public void KeepCurrentOnOfferHidesRunsKeepOnceAndSkipsApply(Key key) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            SearchCarryOffer offer = new();
            Window window = new() { Width = 640, Height = 240, Content = offer };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                window.UpdateLayout();

                int applyCalls = 0, keepCalls = 0;
                bool applied = offer.Carry("Archive", "new", "existing", () => applyCalls++, () => keepCalls++);

                Assert.False(applied);
                Assert.True(offer.IsVisible);
                Assert.Equal("new", offer.PendingQuery);
                Assert.Equal(0, applyCalls);
                Assert.Equal(0, keepCalls);

                window.UpdateLayout();
                Button keep = FindButton(offer, "SearchCarryKeep");
                Assert.True(keep.Focus());
                Assert.True(keep.IsFocused);

                PressKey(window, key);

                Assert.False(offer.IsVisible);
                Assert.Null(offer.PendingQuery);
                Assert.Equal(0, applyCalls);
                Assert.Equal(1, keepCalls);

                // Hide clears the stored keepCurrent callback so a stale activation does not re-run it.
                keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0, applyCalls);
                Assert.Equal(1, keepCalls);

                // Immediate carry (empty or identical current query) runs apply and never keepCurrent.
                Assert.True(offer.Carry("Archive", "same", string.Empty, () => applyCalls++, () => keepCalls++));
                Assert.True(offer.Carry("Archive", "same", "same", () => applyCalls++, () => keepCalls++));
                Assert.False(offer.IsVisible);
                Assert.Null(offer.PendingQuery);
                Assert.Equal(2, applyCalls);
                Assert.Equal(1, keepCalls);

                // Backward-compatible call without keepCurrent still hides cleanly.
                Assert.False(offer.Carry("Archive", "other", "existing", () => applyCalls++));
                Assert.True(offer.IsVisible);
                keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(offer.IsVisible);
                Assert.Null(offer.PendingQuery);
                Assert.Equal(2, applyCalls);
            }
            finally
            {
                window.Close();
            }
        });

    [Theory]
    [InlineData(Key.Enter)]
    [InlineData(Key.Space)]
    public void ArchiveReceiveCarriedSearchKeepFocusesScopedBoxAtEndWithoutReapplyingSearch(Key key) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
            using TempDirectory profile = new();
            using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
            ArchivedThreadView thread = RateAndTagWindowFixture.View(media);
            await RateAndTagWindowFixture.SeedAsync(profile.Path, thread);

            int openReaderCalls = 0, appliedSearchChanges = 0;
            ArchivePage page = new(
                token =>
                {
                    Interlocked.Increment(ref openReaderCalls);
                    return ArchiveReader.OpenAsync(profile.Path, token);
                },
                (_, _) => Task.CompletedTask,
                _ => { },
                (_, _) => Task.FromResult(media.Snapshot))
            {
                IsAvailable = true
            };
            page.AppliedSearchChanged += () => appliedSearchChanges++;

            Window window = new() { Width = 1440, Height = 840, Content = page };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                window.UpdateLayout();

                SearchBox archiveText = Assert.IsType<SearchBox>(page.FindControl<SearchBox>("ArchiveSearchText"));
                SearchBox archiveFilename = Assert.IsType<SearchBox>(page.FindControl<SearchBox>("ArchiveFilenameQuery"));
                SearchCarryOffer archiveOffer = Assert.IsType<SearchCarryOffer>(page.FindControl<SearchCarryOffer>("ArchiveSearchCarryOffer"));

                archiveText.Text = "initial";
                await page.ApplySearchAsync();
                Assert.Equal("initial", page.AppliedSearchSpec?.Text);

                int readsBefore = Volatile.Read(ref openReaderCalls);
                int appliedBeforeCount = appliedSearchChanges;
                ArchiveSearchSpec? appliedBefore = page.AppliedSearchSpec;

                archiveText.Text = "desk";
                archiveText.SelectAll();

                bool applied = page.ReceiveCarriedSearch(SearchScope.Text, "lamp", "Media");
                Assert.False(applied);
                Assert.True(archiveOffer.IsVisible);
                Assert.Equal("lamp", archiveOffer.PendingQuery);
                Assert.Equal("desk", archiveText.Text);

                window.UpdateLayout();
                Button keep = FindButton(archiveOffer, "SearchCarryKeep");
                Assert.True(keep.Focus());
                Assert.True(keep.IsFocused);

                PressKey(window, key);

                Assert.False(archiveOffer.IsVisible);
                Assert.Null(archiveOffer.PendingQuery);
                Assert.True(archiveText.IsFocused);
                Assert.True(archiveText.IsKeyboardFocusWithin);
                Assert.Equal("desk", archiveText.Text);
                Assert.Equal(4, archiveText.CaretIndex);
                Assert.Equal(archiveText.SelectionStart, archiveText.SelectionEnd);
                Assert.Equal(4, archiveText.SelectionStart);
                Assert.False(page.IsBusy);
                Assert.Equal(readsBefore, Volatile.Read(ref openReaderCalls));
                Assert.Equal(appliedBeforeCount, appliedSearchChanges);
                Assert.Same(appliedBefore, page.AppliedSearchSpec);
                Assert.Equal("initial", page.AppliedSearchSpec?.Text);

                window.KeyTextInput("s");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("desks", archiveText.Text);

                // File name scope (Media -> Archive carry path) keeps its own scoped box focused at the end.
                archiveFilename.Text = "desk";
                archiveFilename.SelectAll();
                Assert.False(page.ReceiveCarriedSearch(SearchScope.FileName, "lamp", "Media"));
                Assert.True(archiveOffer.IsVisible);
                window.UpdateLayout();
                Assert.True(keep.Focus());

                PressKey(window, key);

                Assert.False(archiveOffer.IsVisible);
                Assert.Null(archiveOffer.PendingQuery);
                Assert.True(archiveFilename.IsFocused);
                Assert.True(archiveFilename.IsKeyboardFocusWithin);
                Assert.Equal("desk", archiveFilename.Text);
                Assert.Equal(4, archiveFilename.CaretIndex);
                Assert.Equal(archiveFilename.SelectionStart, archiveFilename.SelectionEnd);
                Assert.Equal(4, archiveFilename.SelectionStart);
                Assert.False(page.IsFilenameSearchOpen);
                Assert.Equal(readsBefore, Volatile.Read(ref openReaderCalls));

                window.KeyTextInput("s");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("desks", archiveFilename.Text);
            }
            finally
            {
                page.EndLifetime();
                window.Close();
            }
        });

    [Theory]
    [InlineData(Key.Enter)]
    [InlineData(Key.Space)]
    public void ReaderCarryToReaderKeepFocusesFindBoxAtEndWithoutRestartingThreadFind(Key key) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
            using TempDirectory profile = new();
            using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
            ArchivedThreadView thread = RateAndTagWindowFixture.View(media);
            await RateAndTagWindowFixture.SeedAsync(profile.Path, thread);

            ArchivePage page = new(
                token => ArchiveReader.OpenAsync(profile.Path, token),
                (_, _) => Task.CompletedTask,
                _ => { },
                (_, _) => Task.FromResult(media.Snapshot))
            {
                IsAvailable = true
            };

            int threadFindRuns = 0;
            page.ThreadFindIndexFactory = (view, query, token) =>
            {
                Interlocked.Increment(ref threadFindRuns);
                return ReaderThreadFindIndex.Create(view, query, cancellationToken: token);
            };

            Window window = new() { Width = 1440, Height = 840, Content = page };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.LoadThreadAsync(thread.Summary.Id, preparedThread: thread);
                await BooruTestSupport.WaitAsync(() => page.VisibleThreadProjection != null, "the thread projection");
                window.UpdateLayout();

                SearchScopeChip archiveChip = Assert.IsType<SearchScopeChip>(page.FindControl<SearchScopeChip>("ArchiveSearchScope"));
                SearchBox archiveText = Assert.IsType<SearchBox>(page.FindControl<SearchBox>("ArchiveSearchText"));
                SearchBox readerText = Assert.IsType<SearchBox>(page.FindControl<SearchBox>("ReaderFindQuery"));
                SearchCarryOffer readerOffer = Assert.IsType<SearchCarryOffer>(page.FindControl<SearchCarryOffer>("ReaderFindCarryOffer"));

                archiveChip.Scope = SearchScope.Text;
                archiveText.Text = "desk";
                CarryAction(archiveChip, "ArchiveSearchInThread").Execute();
                await page.ThreadFindTask;
                window.UpdateLayout();

                Assert.Equal("desk", readerText.Text);
                Assert.False(readerOffer.IsVisible);
                Assert.True(Volatile.Read(ref threadFindRuns) >= 1);

                readerText.SelectAll();
                archiveText.Text = "lamp";
                int runsBefore = Volatile.Read(ref threadFindRuns);
                Task taskBefore = page.ThreadFindTask;

                CarryAction(archiveChip, "ArchiveSearchInThread").Execute();
                window.UpdateLayout();

                Assert.True(readerOffer.IsVisible);
                Assert.Equal("lamp", readerOffer.PendingQuery);
                Assert.Equal("desk", readerText.Text);
                Assert.Equal(runsBefore, Volatile.Read(ref threadFindRuns));
                Assert.Same(taskBefore, page.ThreadFindTask);

                Button keep = FindButton(readerOffer, "SearchCarryKeep");
                Assert.True(keep.Focus());
                Assert.True(keep.IsFocused);

                PressKey(window, key);

                Assert.False(readerOffer.IsVisible);
                Assert.Null(readerOffer.PendingQuery);
                Assert.True(readerText.IsFocused);
                Assert.True(readerText.IsKeyboardFocusWithin);
                Assert.Equal("desk", readerText.Text);
                Assert.Equal(4, readerText.CaretIndex);
                Assert.Equal(readerText.SelectionStart, readerText.SelectionEnd);
                Assert.Equal(4, readerText.SelectionStart);
                Assert.Equal(runsBefore, Volatile.Read(ref threadFindRuns));
                Assert.Same(taskBefore, page.ThreadFindTask);

                window.KeyTextInput("s");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("desks", readerText.Text);
                await page.ThreadFindTask;
            }
            finally
            {
                page.EndLifetime();
                window.Close();
            }
        });

    [Theory]
    [InlineData(Key.Enter)]
    [InlineData(Key.Space)]
    public void MediaReceiveCarriedSearchKeepFocusesNameFilterAtEndWithoutFlushingOrRefiltering(Key key) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaPage page = new(_ => throw new InvalidOperationException("Keep current must not open archive data."))
            {
                IsAvailable = true
            };
            FakeTimeProvider clock = new();
            page.NameFilter.Clock = clock;
            page.NameFilter.Post = action => action();

            int queryChangedCalls = 0;
            page.NameFilter.QueryChanged += (_, _) => queryChangedCalls++;

            Window window = new() { Width = 1280, Height = 800, Content = page };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                window.UpdateLayout();

                SearchBox nameFilter = page.NameFilter;
                SearchCarryOffer offer = page.SearchCarryOffer;

                // Keep a pending debounced edit so an accidental FlushQuery() immediately fails the assertions.
                nameFilter.Debounce = TimeSpan.FromMilliseconds(200);
                nameFilter.Text = "desk";
                nameFilter.SelectAll();
                Assert.True(nameFilter.IsQueryPending);
                Assert.Equal(0, queryChangedCalls);

                long versionBefore = ReadMediaQueryVersion(page);
                bool applied = page.ReceiveCarriedSearch("lamp", "Archive");
                Assert.False(applied);
                Assert.True(offer.IsVisible);
                Assert.Equal("lamp", offer.PendingQuery);
                Assert.Equal("desk", nameFilter.Text);

                window.UpdateLayout();
                Button keep = FindButton(offer, "SearchCarryKeep");
                Assert.True(keep.Focus());
                Assert.True(keep.IsFocused);

                PressKey(window, key);

                Assert.False(offer.IsVisible);
                Assert.Null(offer.PendingQuery);
                Assert.True(nameFilter.IsFocused);
                Assert.True(nameFilter.IsKeyboardFocusWithin);
                Assert.Equal("desk", nameFilter.Text);
                Assert.Equal(4, nameFilter.CaretIndex);
                Assert.Equal(nameFilter.SelectionStart, nameFilter.SelectionEnd);
                Assert.Equal(4, nameFilter.SelectionStart);
                Assert.True(nameFilter.IsQueryPending);
                Assert.Equal(0, queryChangedCalls);
                Assert.Equal(versionBefore, ReadMediaQueryVersion(page));

                window.KeyTextInput("s");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("desks", nameFilter.Text);

                // Focus mode active while keeping current: exits focus mode and focuses NameFilter at the end without SelectAll/FlushQuery.
                nameFilter.CancelPendingQuery();
                nameFilter.SetTextSilently("desk");
                nameFilter.SelectAll();
                Assert.False(page.ReceiveCarriedSearch("lamp", "Archive"));
                Assert.True(offer.IsVisible);
                page.SetFocusMode(true, announce: false);
                window.UpdateLayout();
                Assert.True(page.IsFocusMode);
                Assert.False(nameFilter.IsEffectivelyVisible);

                int queriesBefore = queryChangedCalls;
                versionBefore = ReadMediaQueryVersion(page);
                keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.False(page.IsFocusMode);
                Assert.False(offer.IsVisible);
                Assert.Null(offer.PendingQuery);
                Assert.True(nameFilter.IsEffectivelyVisible);
                Assert.True(nameFilter.IsFocused);
                Assert.True(nameFilter.IsKeyboardFocusWithin);
                Assert.Equal("desk", nameFilter.Text);
                Assert.Equal(4, nameFilter.CaretIndex);
                Assert.Equal(nameFilter.SelectionStart, nameFilter.SelectionEnd);
                Assert.Equal(4, nameFilter.SelectionStart);
                Assert.Equal(queriesBefore, queryChangedCalls);
                Assert.Equal(versionBefore, ReadMediaQueryVersion(page));
            }
            finally
            {
                page.NameFilter.CancelPendingQuery();
                page.EndLifetime();
                window.Close();
            }
        });

    private static Button FindButton(SearchCarryOffer offer, string name) =>
        Assert.Single(offer.GetLogicalDescendants().OfType<Button>(), button => button.Name == name);

    private static SearchCarryAction CarryAction(SearchScopeChip chip, string name) =>
        Assert.Single(chip.CarryActions!.Invoke(), action => action.Name == name);

    private static long ReadMediaQueryVersion(MediaPage page) =>
        (long)typeof(MediaPage).GetField("_queryVersion", InstanceNonPublic)!.GetValue(page)!;

    private static void PressKey(TopLevel target, Key key)
    {
        PhysicalKey physical = key == Key.Space ? PhysicalKey.Space : PhysicalKey.Enter;
        target.KeyPress(key, RawInputModifiers.None, physical, null);
        target.KeyRelease(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
        target.UpdateLayout();
    }
}
