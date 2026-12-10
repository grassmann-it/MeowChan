using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

/// <summary>
/// Verification of the three Ursa VirtualizingUniformGrid workarounds in <see cref="MediaTilePanel"/> against Ursa 2.3.1
/// (PR #1060 added EffectiveColumns only; _isWaitingForViewportUpdate, depth-dependent arrange and mutation indices remain unfixed).
/// </summary>
[Collection("Avalonia global state")]
public sealed class MediaTilePanelUrsa231AuditTests
{
    private const BindingFlags DeclaredInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    [Fact]
    public void CrossingRowsRealizesTheTargetAndPreservesNativeSelectionModifiers() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: false);
        ListBox list = CreateGridList(new(Enumerable.Range(0, 40).Select(index => $"Item {index}")),
            () => new MediaTilePanel { CacheLength = 0 });
        list.SelectionMode = SelectionMode.Multiple;
        Window window = new() { Width = 430, Height = 150, Content = list, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            Assert.Equal(2, Assert.IsType<MediaTilePanel>(list.ItemsPanelRoot).Columns);
            ScrollViewer scroll = Assert.IsType<ScrollViewer>(list.Scroll);
            scroll.BringIntoViewOnFocusChange = false;
            list.SelectedIndex = 1;
            Assert.True(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1)).Focus());
            Assert.Null(list.ContainerFromIndex(2));

            GridRowNavigationAssertions.Press(window, PhysicalKey.ArrowRight, RawInputModifiers.Control);
            Assert.Equal(1, Assert.Single(list.Selection.SelectedIndexes));
            AssertFocused(2);
            Assert.True(scroll.Offset.Y > 0);

            GridRowNavigationAssertions.Press(window, PhysicalKey.ArrowLeft, RawInputModifiers.Control);
            AssertFocused(1);
            GridRowNavigationAssertions.Press(window, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Assert.Equal(new[] { 1, 2 }, list.Selection.SelectedIndexes);
            AssertFocused(2);

            GridRowNavigationAssertions.Press(window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
            Assert.Equal(1, Assert.Single(list.Selection.SelectedIndexes));
            AssertFocused(1);
        }
        finally { window.Close(); }

        void AssertFocused(int index)
        {
            ListBoxItem tile = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index));
            Assert.Same(tile, window.FocusManager!.GetFocusedElement());
            Assert.True(PopupContentAssertions.VisibleBounds(tile, window).Height > 0);
        }
    });

    [Fact]
    public void MediaTilePanelRetainsAllWorkaroundOverridesAgainstUrsa231()
    {
        Version? ursaVersion = typeof(VirtualizingUniformGrid).Assembly.GetName().Version;
        Assert.NotNull(ursaVersion);
        Assert.True(ursaVersion >= new Version(2, 3, 1), "Expected Ursa >= 2.3.1, found " + ursaVersion);

        // PR #1060 added EffectiveColumns to guard against zero-column bindings; verify the fix is present in this assembly.
        PropertyInfo? effectiveColumns = typeof(VirtualizingUniformGrid).GetProperty("EffectiveColumns", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(effectiveColumns);

        foreach (string method in new[] { "MeasureOverride", "ArrangeOverride", "OnItemsChanged", "ScrollIntoView", "GetControl" })
            Assert.NotNull(typeof(MediaTilePanel).GetMethod(method, DeclaredInstance));
    }

    [Fact]
    public void ArrangeSkipsAnAnchorOutsideThePresenterDuringAPanelChange() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ListBox list = CreateGridList(["First", "Second"], () => new MediaTilePanel());
        Window window = new() { Width = 835, Height = 590, Content = list, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            Settle(window);
            MediaTilePanel panel = Assert.Single(list.GetVisualDescendants().OfType<MediaTilePanel>());
            Control tile = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
            FieldInfo anchorProvider = typeof(MediaTilePanel).GetField("_scrollAnchors", DeclaredInstance)!;
            FieldInfo viewport = typeof(MediaTilePanel).GetField("_viewport", DeclaredInstance)!;
            ScrollContentPresenter current = Assert.IsAssignableFrom<ScrollContentPresenter>(anchorProvider.GetValue(panel));
            ScrollContentPresenter former = new();
            Assert.True(current.IsVisualAncestorOf(tile));
            Assert.True(tile.IsVisible);
            Assert.True(Assert.IsType<Rect>(viewport.GetValue(panel)).Intersects(tile.Bounds));
            Assert.Throws<InvalidOperationException>(() => ((IScrollAnchorProvider)former).RegisterAnchorCandidate(tile));

            // Recreate the stale provider seen if arrange runs across a panel change.
            anchorProvider.SetValue(panel, former);
            try
            {
                typeof(MediaTilePanel).GetMethod("ArrangeOverride", DeclaredInstance)!.Invoke(panel, [panel.Bounds.Size]);
            }
            finally { anchorProvider.SetValue(panel, current); }
            Assert.Same(tile, list.ContainerFromIndex(0));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Ursa231VirtualizingUniformGridStillSticksPendingScrollFlagWhileMediaTilePanelRealizesRepeatedJumps() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ObservableCollection<string> data = new(Enumerable.Range(0, 200).Select(i => "Item " + i));

        // 1. Raw Ursa 2.3.1 VirtualizingUniformGrid still latches _isWaitingForViewportUpdate = true on off-viewport ScrollIntoView.
        ListBox rawList = CreateGridList(data, () => new VirtualizingUniformGrid
        {
            Columns = 4,
            ItemWidth = MediaTilePanel.CellWidth,
            ItemHeight = MediaTilePanel.CellHeight,
            UniformItemHeight = true,
            CacheLength = 0.5
        });
        Window rawWindow = new() { Width = 835, Height = 590, Content = rawList, Classes = { MotionPolicy.OffClass } };
        try
        {
            rawWindow.Show();
            Settle(rawWindow);
            VirtualizingUniformGrid rawPanel = rawList.GetVisualDescendants().OfType<VirtualizingUniformGrid>().Single();
            FieldInfo waitingField = typeof(VirtualizingUniformGrid).GetField("_isWaitingForViewportUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.False((bool)waitingField.GetValue(rawPanel)!);
            Assert.Null(rawList.ContainerFromIndex(190));

            rawList.ScrollIntoView(data[190]);
            Settle(rawWindow);

            Assert.True((bool)waitingField.GetValue(rawPanel)!,
                "Ursa VirtualizingUniformGrid cleared _isWaitingForViewportUpdate; re-audit MediaTilePanel.ScrollIntoView.");
        }
        finally
        {
            rawWindow.Close();
        }

        // 2. MediaTilePanel synchronously realizes targets across repeated off-viewport jumps.
        ListBox panelList = CreateGridList(data, () => new MediaTilePanel());
        Window panelWindow = new() { Width = 835, Height = 590, Content = panelList, Classes = { MotionPolicy.OffClass } };
        try
        {
            panelWindow.Show();
            Settle(panelWindow);
            MediaTilePanel panel = panelList.GetVisualDescendants().OfType<MediaTilePanel>().Single();

            foreach (int target in new[] { 190, 0, 120, 199 })
            {
                panelList.ScrollIntoView(data[target]);
                Control? container = panelList.ContainerFromIndex(target);
                Assert.NotNull(container);
                Assert.Equal(data[target], container.DataContext);
                Settle(panelWindow);
                Assert.NotNull(panelList.ContainerFromIndex(target));
            }

            // Deep arrange uses absolute row arithmetic (row * ItemHeight) rather than accumulating rows from 0.
            Control deep = panelList.ContainerFromIndex(199)!;
            int expectedRow = 199 / panel.Columns;
            Assert.True(Math.Abs(deep.Bounds.Top - expectedRow * panel.ItemHeight) <= 1.0,
                $"Expected deep row top near {expectedRow * panel.ItemHeight}, got {deep.Bounds.Top}.");
        }
        finally
        {
            panelWindow.Close();
        }
    });

    [Fact]
    public void Ursa231VirtualizingUniformGridStillDesyncsRealizedIndicesOnInsertWhileMediaTilePanelStaysAligned() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();

        // 1. Raw Ursa 2.3.1 VirtualizingUniformGrid leaves _realizedElements[0] pointing at the old item after Insert(0, ...).
        ObservableCollection<string> rawData = new(Enumerable.Range(0, 60).Select(i => "Item " + i));
        ListBox rawList = CreateGridList(rawData, () => new VirtualizingUniformGrid
        {
            Columns = 4,
            ItemWidth = MediaTilePanel.CellWidth,
            ItemHeight = MediaTilePanel.CellHeight,
            UniformItemHeight = true,
            CacheLength = 0.5
        });
        Window rawWindow = new() { Width = 835, Height = 590, Content = rawList, Classes = { MotionPolicy.OffClass } };
        try
        {
            rawWindow.Show();
            Settle(rawWindow);
            Assert.Equal("Item 0", rawList.ContainerFromIndex(0)?.DataContext);

            rawData.Insert(0, "Inserted");
            Settle(rawWindow);

            Assert.NotEqual("Inserted", rawList.ContainerFromIndex(0)?.DataContext);
        }
        finally
        {
            rawWindow.Close();
        }

        // 2. MediaTilePanel keeps every realized container bound to its actual index across insert, remove, move and replace.
        ObservableCollection<string> panelData = new(Enumerable.Range(0, 60).Select(i => "Item " + i));
        ListBox panelList = CreateGridList(panelData, () => new MediaTilePanel());
        Window panelWindow = new() { Width = 835, Height = 590, Content = panelList, Classes = { MotionPolicy.OffClass } };
        try
        {
            panelWindow.Show();
            Settle(panelWindow);

            panelData.Insert(0, "Inserted");
            Settle(panelWindow);
            AssertRealizedAlignment(panelList, panelData);

            panelData.RemoveAt(0);
            panelData.Move(0, panelData.Count - 1);
            panelData[2] = "Replaced";
            Settle(panelWindow);
            AssertRealizedAlignment(panelList, panelData);
        }
        finally
        {
            panelWindow.Close();
        }
    });

    private static ListBox CreateGridList(ObservableCollection<string> data, Func<Panel?> panelFactory)
    {
        ListBox list = new()
        {
            AutoScrollToSelectedItem = false,
            ItemsSource = data,
            ItemsPanel = new FuncTemplate<Panel?>(panelFactory),
            ItemTemplate = new FuncDataTemplate<string>((item, _) => new TextBlock { Text = item })
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        return list;
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void AssertRealizedAlignment(ListBox list, IReadOnlyList<string> data)
    {
        ListBoxItem[] realized = list.GetVisualDescendants().OfType<ListBoxItem>().Where(item => item.IsVisible).ToArray();
        Assert.NotEmpty(realized);
        foreach (ListBoxItem item in realized)
        {
            int index = list.IndexFromContainer(item);
            Assert.InRange(index, 0, data.Count - 1);
            Assert.Equal(data[index], item.DataContext);
        }
    }
}
