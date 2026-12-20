using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class WorkspacePaneCycleTests
{
    [Fact]
    public void EmptyAndLoadingMediaStageKeepOneKeyboardFocusRingAndANeutralFrameName() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page) =>
        {
            if (!page.IsPanelShown) page.TogglePanelByShortcut();
            await BooruTestSupport.WaitAsync(() => page.Panel?.IsEffectivelyVisible == true, "the Media stage");
            ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            await BooruTestSupport.WaitAsync(() => stage.CanUseMediaActions && stage.Load.ShownKey == stage.DescribedMediumKey,
                "the initial selection to finish decoding");
            await page.PanelTask;
            var tile = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(0));
            Assert.True(tile.Focus());
            page.Grid.SelectedIndex = -1;
            Layout(window);
            await page.PanelTask;
            stage.ShowNoMedia("Empty fixture");
            Layout(window);
            Assert.Null(stage.SectionFocusTarget);
            var ring = Assert.Single(stage.FrameArea.Children.OfType<DockPictureChrome>(), c => c.Child is Border);
            foreach (var modifiers in new[] { RawInputModifiers.None, RawInputModifiers.Shift })
            {
                Expect(window, modifiers, stage);
                Assert.True(ring.IsEffectivelyVisible);
                Assert.Equal(stage.Frame.Bounds.Size, ring.Child!.Bounds.Size);
                Assert.True(tile.Focus());
                Assert.False(ring.IsVisible);
            }

            Assert.True(stage.Focus(NavigationMethod.Pointer));
            Assert.False(ring.IsVisible);
            Assert.True(stage.Frame.Focus(NavigationMethod.Tab));
            stage.Dim("Loading");
            Layout(window);
            Assert.True(ring.IsEffectivelyVisible);
            Assert.Equal(stage.Frame.Bounds.Size, ring.Child!.Bounds.Size);
            Assert.Equal(Texts.T(stage.TitleKey), ControlAutomationPeer.CreatePeerForElement(stage.Frame).GetName());
        });

    [Fact]
    public void MediaCyclesRasterAndStageAndSkipsTheHiddenStage() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page) =>
        {
            if (!page.IsPanelShown) page.TogglePanelByShortcut();
            await BooruTestSupport.WaitAsync(() =>
            {
                Layout(window);
                return page.Panel?.IsEffectivelyVisible == true;
            }, "the Media stage");
            ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            ListBox grid = page.Grid;
            ListBoxItem tile = Assert.IsType<ListBoxItem>(grid.ContainerFromIndex(0));
            Assert.True(tile.Focus());
            object? selection = grid.SelectedItem;
            ScrollViewer scroll = grid.GetVisualDescendants().OfType<ScrollViewer>().First();
            var offset = scroll.Offset;
            await BooruTestSupport.WaitAsync(() => stage.SectionFocusTarget != null, "the Media stage sections");
            Control sections = Assert.IsAssignableFrom<Control>(stage.SectionFocusTarget);

            using DockLayoutCycleProbe cycles = new();
            Expect(window, RawInputModifiers.None, stage, sections, tile);
            Expect(window, RawInputModifiers.Shift, sections, stage, tile);
            Assert.Same(selection, grid.SelectedItem);
            Assert.Equal(offset, scroll.Offset);
            Assert.Equal(MainWindow.WorkspacePage.Media, window.SelectedPage);
            cycles.AssertNoCycles("Media F6");

            page.TogglePanelByShortcut();
            Layout(window);
            Assert.False(stage.IsEffectivelyVisible);
            ListBoxItem remainingTile = Assert.IsType<ListBoxItem>(grid.ContainerFromIndex(0));
            Assert.True(remainingTile.Focus());
            Expect(window, RawInputModifiers.None, remainingTile);
            Expect(window, RawInputModifiers.Shift, remainingTile);
            Assert.Same(selection, grid.SelectedItem);
        });

    [Fact]
    public void ArchiveCyclesThreadListReaderTabAndStageAndSkipsTheHiddenStage() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, _, _) =>
        {
            window.FindControl<Button>("ArchiveNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(MainWindow.WorkspacePage.Archive, window.SelectedPage);
            ArchivePage archive = window.ArchivePage;
            ListBox threads = Assert.IsAssignableFrom<ListBox>(archive.ThreadListFocusTarget);
            await BooruTestSupport.WaitAsync(() =>
            {
                Layout(window);
                return threads.ItemCount == 1 && threads.IsEffectivelyEnabled;
            }, "the selectable archive thread");
            threads.SelectedIndex = 0;
            await BooruTestSupport.WaitAsync(() =>
            {
                Layout(window);
                return archive.ReaderTabFocusTarget?.IsEffectivelyVisible == true;
            }, "the active archive reader tab");
            TabItem dock = Assert.IsType<TabItem>(archive.ReaderTabFocusTarget);
            if (!archive.IsMediaSidebarShown) archive.ToggleMediaSidebar();
            await BooruTestSupport.WaitAsync(() =>
            {
                Layout(window);
                return archive.MediaSidebar?.IsEffectivelyVisible == true;
            }, "the archive stage alongside the reader");
            ReaderMediaSidebar stage = Assert.IsType<ReaderMediaSidebar>(archive.MediaSidebar);
            await BooruTestSupport.WaitAsync(() => stage.SectionFocusTarget != null, "the archive stage sections");
            Control sections = Assert.IsAssignableFrom<Control>(stage.SectionFocusTarget);
            object? selection = threads.SelectedItem;
            using DockLayoutCycleProbe cycles = new();
            Assert.True(threads.Focus());
            Expect(window, RawInputModifiers.None, dock, stage, sections, threads);
            Expect(window, RawInputModifiers.Shift, sections, stage, dock, threads);
            Assert.Same(selection, threads.SelectedItem);
            Assert.Same(dock, archive.ReaderTabFocusTarget);
            Assert.Equal(MainWindow.WorkspacePage.Archive, window.SelectedPage);
            cycles.AssertNoCycles("Archive F6");

            archive.ToggleMediaSidebar();
            Layout(window);
            Assert.False(stage.IsEffectivelyVisible);
            Expect(window, RawInputModifiers.None, dock, threads);
            Expect(window, RawInputModifiers.Shift, dock, threads);
        }, duplicateBytes: false, width: 1920);

    [Fact]
    public void TheLargeReaderCyclesToTheThreadListOnlyWhileShown() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, _, _) =>
        {
            window.FindControl<Button>("ArchiveNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ArchivePage archive = window.ArchivePage;
            ListBox threads = Assert.IsAssignableFrom<ListBox>(archive.ThreadListFocusTarget);
            await BooruTestSupport.WaitAsync(() => threads.ItemCount == 1 && threads.IsEffectivelyEnabled, "the archive thread");
            threads.SelectedIndex = 0;
            await BooruTestSupport.WaitAsync(() => archive.ReaderTabFocusTarget?.IsEffectivelyVisible == true, "the reader tab");
            archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = false });
            Assert.NotNull(archive.OpenReaderRequested);
            archive.OpenReaderRequested(threads);
            Layout(window);
            TabItem posts = Assert.IsType<TabItem>(archive.ReaderTabFocusTarget);
            Assert.True(posts.Focus());
            Assert.False(threads.IsEffectivelyVisible);
            Expect(window, RawInputModifiers.None, posts);

            archive.ToggleThreadList();
            Layout(window);
            Expect(window, RawInputModifiers.None, threads, posts);
            Expect(window, RawInputModifiers.Shift, threads);

            archive.ToggleThreadList();
            Layout(window);
            Assert.False(threads.IsEffectivelyVisible);
            Assert.True(posts.Focus());
            Expect(window, RawInputModifiers.None, posts);
        }, duplicateBytes: false, width: 1920);

    [Fact]
    public void TheLargeReadersThreadListKeepsItsArchiveShortcuts() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, _, session) =>
        {
            window.FindControl<Button>("ArchiveNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ArchivePage archive = window.ArchivePage;
            archive.ArchiveLayoutPreference = "List";
            archive.ArchiveThreadListHiddenPreference = false;
            archive.ReaderLargeThreadListShownPreference = true;
            ListBox threads = Assert.IsAssignableFrom<ListBox>(archive.ThreadListFocusTarget);
            await BooruTestSupport.WaitAsync(() =>
            {
                Layout(window);
                return threads.ItemCount == 1 && threads.IsEffectivelyEnabled;
            }, "the archive list");
            threads.SelectedIndex = 0;
            var thread = Assert.IsType<ArchiveThreadRow>(threads.SelectedItem);
            await archive.OpenReaderOnThreadAsync(thread.Summary.Id, () => archive.OpenReaderRequested?.Invoke(threads));
            Assert.True(archive.IsLargeReader);
            Layout(window);
            Assert.True(threads.Focus());

            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            string[]? copied = null;
            archive.CopySelectedUrls = urls => { copied = urls.ToArray(); return Task.CompletedTask; };
            window.KeyPress(Key.C, primary, PhysicalKey.C, null);
            window.KeyRelease(Key.C, primary, PhysicalKey.C, null);
            Assert.Equal(new[] { thread.Summary.Url }, copied);

            window.KeyPress(Key.D, primary, PhysicalKey.D, null);
            window.KeyRelease(Key.D, primary, PhysicalKey.D, null);
            await BooruTestSupport.WaitAsync(() => session.GetPublishedThreadFavoriteSnapshot().Snapshot?.Threads.Contains(thread.Summary.Id) == true,
                "the favorite saved from the docked thread list");

            window.KeyPress(Key.F, primary, PhysicalKey.F, null);
            window.KeyRelease(Key.F, primary, PhysicalKey.F, null);
            Assert.True(archive.FindControl<Control>("ArchiveSearchText")!.IsKeyboardFocusWithin);
            Assert.True(archive.IsLargeReader);
        }, duplicateBytes: false, width: 1920);

    private static void Expect(MainWindow window, RawInputModifiers modifiers, params Control[] targets)
    {
        foreach (Control target in targets)
        {
            window.KeyPress(Key.F6, modifiers, PhysicalKey.None, null);
            window.KeyRelease(Key.F6, modifiers, PhysicalKey.None, null);
            Layout(window);
            Assert.Same(target, window.FocusManager!.GetFocusedElement());
            Assert.False(string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(target).GetName()));
        }
    }

    private static void Layout(MainWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
