using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Gallery;

namespace MeowChan.DesktopSmoke;

internal static partial class MediaPageChecks
{
    internal static async Task RunWorkspaceKeyboardFocusAsync(MainWindow window)
    {
        await WorkViewCaptures.ResizeAsync(window, 1440, 900);
        using MediaNativeInput native = new(window);
        await native.ChordAsync('3', MediaNativeInput.ControlLeft);
        await UntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Media && window.MediaPageForTests != null);
        MediaPage page = window.MediaPageForTests!;
        await WaitForPresentationAsync();
        Require(page.Tiles.Count == 3 && page.IsPanelShown && page.PageLayout.PanelSide == MediaPanelSide.Right,
            "The workspace focus fixture needs three tiles and a right-hand inspector.");

        MediaLibraryTileKey preview = MediaLibraryTileKey.Of(page.Tiles[1]);
        MediaLibraryTileKey next = MediaLibraryTileKey.Of(page.Tiles[2]);
        MediaLibraryTileKey? FocusedTile() => page.Grid.IsKeyboardFocusWithin &&
            window.FocusManager?.GetFocusedElement() is ListBoxItem { DataContext: MediaLibraryTileRow row }
            ? MediaLibraryTileKey.Of(row.Tile) : null;

        async Task WaitForPresentationAsync()
        {
            await page.BuildTask.WaitAsync(Deadline);
            await page.PresentTask.WaitAsync(Deadline);
            await SmokeDispatcher.SettleAsync();
        }

        async Task ReturnToMediaAsync(MediaLibraryTileKey target, int selected, Control? takeFocus = null)
        {
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource presenting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            page.PresentGate = (_, token) =>
            {
                presenting.TrySetResult();
                return release.Task.WaitAsync(token);
            };
            try
            {
                await native.ChordAsync('1', MediaNativeInput.ControlLeft);
                await UntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Downloads);
                await native.ChordAsync('3', MediaNativeInput.ControlLeft);
                await UntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Media);
                await presenting.Task.WaitAsync(Deadline);
                await UntilAsync(() => FocusedTile() == target);
                Require(page.Grid.Selection.Count == selected, "Keyboard activation changed the existing selection.");
                if (takeFocus != null) Require(takeFocus.Focus(NavigationMethod.Tab), "Could not move focus while the update was pending.");
                release.TrySetResult();
                await WaitForPresentationAsync();
                Require(page.Grid.Selection.Count == selected, "The activation refresh changed the existing selection.");
                Require(takeFocus == null ? FocusedTile() == target : ReferenceEquals(window.FocusManager?.GetFocusedElement(), takeFocus),
                    takeFocus == null ? "The activation refresh lost the returned tile focus." : "The activation refresh reclaimed focus from the inspector.");
            }
            finally
            {
                release.TrySetResult();
                page.PresentGate = null;
            }
        }

        await UntilAsync(() => page.Grid.ContainerFromIndex(1) is ListBoxItem { IsArrangeValid: true });
        ListBoxItem tile = (ListBoxItem)page.Grid.ContainerFromIndex(1)!;
        await native.ClickAsync(tile, new Point(tile.Bounds.Width / 2, 55));
        await UntilAsync(() => FocusedTile() == preview && page.Grid.Selection.Count == 1 && page.PanelRow?.Index == 1);
        page.BackgroundPresentEntries = 0;
        await ReturnToMediaAsync(preview, selected: 1);

        await native.ChordAsync('a', MediaNativeInput.ControlLeft);
        await UntilAsync(() => page.Grid.Selection.Count == 3 && page.PanelRow?.Index == 1);
        Button selectionMore = C<Button>(page, "MediaSelectionMore");
        Button selectionAction = selectionMore.IsEffectivelyVisible ? selectionMore : C<Button>(page, "MediaSelectionQueue");
        Require(selectionAction.Focus(NavigationMethod.Tab) && !page.Grid.IsKeyboardFocusWithin,
            "The multiple-selection return must start with focus on the selection toolbar.");
        await ReturnToMediaAsync(preview, selected: 3);
        Program.CaptureWindow(window, "smoke-media-workspace-focus-return.png");
        await native.KeyAsync(MediaNativeInput.Right);
        await UntilAsync(() => FocusedTile() == next && page.Grid.SelectedItem is MediaLibraryTileRow { Index: 2 });
        Program.CaptureWindow(window, "smoke-media-workspace-focus-right.png");

        GridSplitter splitter = C<GridSplitter>(page, "MediaPanelHandle");
        Require(splitter.IsEffectivelyVisible && splitter.IsEffectivelyEnabled && splitter.Focusable,
            "The right-hand inspector fixture needs a visible, keyboard-focusable splitter.");
        // The selection toolbar grows when more commands fit inline. Follow native Tab until the
        // splitter or a repeated focus stop rather than assuming a fixed number of toolbar items.
        List<string> tabPath = [];
        HashSet<IInputElement> visited = new(ReferenceEqualityComparer.Instance);
        for (int step = 0; step < 64 && !splitter.IsFocused; step++)
        {
            IInputElement? focused = window.FocusManager?.GetFocusedElement();
            tabPath.Add(focused is Control { Name: { Length: > 0 } name } ? name : focused?.GetType().Name ?? "<no focus>");
            if (focused == null || !visited.Add(focused)) break;
            await native.KeyAsync(MediaNativeInput.Tab);
        }
        Require(splitter.IsFocused, "Tab from the media grid must still reach the inspector splitter. Focus path: " + string.Join(" → ", tabPath));

        Control inspector = page.Panel!;
        int originalWidth = page.PageLayout.PanelWidth;
        double initialWidth = inspector.Bounds.Width;
        bool TargetStillSelected() => page.Grid.Selection.Count == 1 && page.Grid.SelectedItem is MediaLibraryTileRow row
            && MediaLibraryTileKey.Of(row.Tile) == next;
        await native.KeyAsync(MediaNativeInput.Left);
        await UntilAsync(() => page.PageLayout.PanelWidth > originalWidth && inspector.Bounds.Width > initialWidth + 0.5);
        double widenedWidth = inspector.Bounds.Width;
        Require(splitter.IsFocused && TargetStillSelected(),
            "Resize Left must keep keyboard focus on the splitter and preserve the selected tile.");
        await native.KeyAsync(MediaNativeInput.Right);
        await UntilAsync(() => page.PageLayout.PanelWidth == originalWidth && Math.Abs(inspector.Bounds.Width - initialWidth) <= 0.5);
        Require(splitter.IsFocused && TargetStillSelected(),
            "Resize Right must restore the inspector width without moving focus or selection.");
        Console.WriteLine($"SMOKE media inspector splitter: {native.Backend}, Tab reached {splitter.Name} in {tabPath.Count} presses, "
            + $"Left/Right measured {F(initialWidth)} → {F(widenedWidth)} → {F(inspector.Bounds.Width)} DIP; selection and splitter focus preserved.");

        Control frame = page.Panel!.Frame;
        await ReturnToMediaAsync(next, selected: 1, takeFocus: frame);
        Require(page.NameFilter.Focus(NavigationMethod.Tab), "The Media search box must accept focus.");
        await native.ChordAsync('3', MediaNativeInput.ControlLeft); // Already in Media.
        await WaitForPresentationAsync();
        Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), page.NameFilter),
            "Reactivating the current Media page must leave the search focused.");
        await native.ChordAsync('1', MediaNativeInput.ControlLeft);
        await UntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Downloads);
        Button mediaTab = window.FindControl<Button>("MediaNavigationButton")!;
        Require(mediaTab.IsEffectivelyVisible, "The pointer focus check needs the Media footer tab.");
        await native.ClickButtonAsync(mediaTab);
        await UntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Media && page.Grid.IsKeyboardFocusWithin);
        await native.KeyAsync(MediaNativeInput.Left);
        await UntilAsync(() => FocusedTile() == preview && page.Grid.SelectedItem is MediaLibraryTileRow { Index: 1 });
        Console.WriteLine("SMOKE media workspace focus: Ctrl+1/Ctrl+3 on single and multiple selection, preview anchor, refresh retention, Right, Tab to splitter, inspector and search focus preserved.");
    }
}
