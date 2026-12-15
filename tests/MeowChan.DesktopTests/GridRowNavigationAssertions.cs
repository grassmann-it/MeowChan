using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

internal static class GridRowNavigationAssertions
{
    internal static void CrossFirstRow(ListBox grid, Window window)
    {
        ContextGestures.Settle(window);
        int firstOfSecondRow = Assert.IsType<MediaTilePanel>(grid.ItemsPanelRoot).Columns;
        Assert.InRange(firstOfSecondRow, 2, grid.ItemCount - 1);
        int lastOfFirstRow = firstOfSecondRow - 1;

        grid.SelectedIndex = lastOfFirstRow;
        grid.ScrollIntoView(lastOfFirstRow);
        ContextGestures.Settle(window);
        Assert.True(Assert.IsType<ListBoxItem>(grid.ContainerFromIndex(lastOfFirstRow)).Focus());

        Press(window, PhysicalKey.ArrowRight);
        AssertSelectedAndFocused(firstOfSecondRow);
        Press(window, PhysicalKey.ArrowLeft);
        AssertSelectedAndFocused(lastOfFirstRow);

        void AssertSelectedAndFocused(int index)
        {
            Assert.Equal(index, grid.SelectedIndex);
            Assert.Same(Assert.IsType<ListBoxItem>(grid.ContainerFromIndex(index)), window.FocusManager!.GetFocusedElement());
        }
    }

    internal static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        ContextGestures.Settle(window);
    }
}
