using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class WorkspacePaneCycleTests
{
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

            using DockLayoutCycleProbe cycles = new();
            Expect(window, RawInputModifiers.None, stage, tile);
            Expect(window, RawInputModifiers.Shift, stage, tile);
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
            object? selection = threads.SelectedItem;
            using DockLayoutCycleProbe cycles = new();
            Assert.True(threads.Focus());
            Expect(window, RawInputModifiers.None, dock, stage, threads);
            Expect(window, RawInputModifiers.Shift, stage, dock, threads);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LargeReaderCyclesToTheThreadListOnEitherSideAndSkipsItWhenHidden(bool listOnRight) =>
        RateAndTagWindowFixture.RunMediaPage(async (window, _, _) =>
        {
            window.FindControl<Button>("ArchiveNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ArchivePage archive = window.ArchivePage;
            archive.ArchiveThreadListRightPreference = listOnRight;
            archive.ArchiveThreadListHiddenPreference = false;
            archive.ApplyReaderMediaPreferences(archive.ReaderMedia with { Sidebar = false });
            ListBox threads = Assert.IsAssignableFrom<ListBox>(archive.ThreadListFocusTarget);
            await BooruTestSupport.WaitAsync(() =>
            {
                Layout(window);
                return threads.ItemCount == 1 && threads.IsEffectivelyEnabled;
            }, "the selectable archive thread");
            threads.SelectedIndex = 0;
            var thread = Assert.IsType<ArchiveThreadRow>(threads.SelectedItem);
            await archive.OpenReaderOnThreadAsync(thread.Summary.Id, () => archive.OpenReaderRequested?.Invoke(threads));
            Assert.True(archive.IsLargeReader);
            await BooruTestSupport.WaitAsync(() =>
            {
                Layout(window);
                return threads.IsEffectivelyVisible && archive.ReaderTabFocusTarget?.IsEffectivelyVisible == true;
            }, "the large reader and its thread list");
            TabItem reader = Assert.IsType<TabItem>(archive.ReaderTabFocusTarget);
            Assert.True(reader.Focus());

            Expect(window, RawInputModifiers.None, threads, reader);
            Expect(window, RawInputModifiers.Shift, threads, reader);
            Assert.Same(thread, threads.SelectedItem);

            archive.ToggleThreadList();
            Layout(window);
            Assert.False(threads.IsEffectivelyVisible);
            Expect(window, RawInputModifiers.None, reader);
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
