using Avalonia.Controls.Primitives;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

internal static class ReaderSettingsProbe
{
    internal static QuickSettingsHost StandIn(Config? config = null)
    {
        Config current = config ?? new Config();
        return new QuickSettingsHost
        {
            CurrentConfig = () => current,
            SaveAsync = change => { change(current); return Task.CompletedTask; },
            ShowAllSettings = _ => { }
        };
    }

    /// <summary>Opens the popover under the gear (or keeps it open) and waits until it has its size.</summary>
    internal static async Task<ViewFlyout> OpenAsync(ArchivePage page)
    {
        page.QuickSettingsHost ??= StandIn();
        string State()
        {
            Button? gear = page.FindControl<Button>("ReaderSettingsOpen");
            ActionToolBar? bar = page.FindControl<ActionToolBar>("ReaderToolbar");
            Control? anchor = page.ReaderQuickSettings?.Flyout.Target;
            Control? surface = page.ReaderQuickSettings?.Surface;
            string ControlState(Control? control) => control == null ? "null" : $"{control.Name ?? control.GetType().Name}: visible={control.IsEffectivelyVisible}, bounds={control.Bounds}, root={TopLevel.GetTopLevel(control)?.GetType().Name ?? "null"}, parent={control.Parent?.GetType().Name ?? "null"}";
            return $"dialog={page.IsReaderDialogOpen}, open={page.IsQuickSettingsOpen}; gear=[{ControlState(gear)}]; more=[{ControlState(bar?.More)}]; anchor=[{ControlState(anchor)}]; surface=[{ControlState(surface)}]";
        }
        Console.WriteLine("SMOKE reader settings before open: " + State());
        if (!page.IsQuickSettingsOpen) page.OpenReaderQuickSettings();
        Console.WriteLine("SMOKE reader settings after open: " + State());
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Console.WriteLine("SMOKE reader settings after layout: " + State());
        await Program.WaitUntilAsync(() => page.IsQuickSettingsOpen && page.ReaderQuickSettings!.Surface.Bounds.Width > 0,
            () => "the reader settings popover did not open; " + State());
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        return page.ReaderQuickSettings!;
    }

    internal static async Task CheckGearRoutesAsync(ArchivePage page, Window window)
    {
        string previous = page.ArchiveColumnModePreference;
        double width = window.Width, height = window.Height;
        ActionToolBar bar = page.FindControl<ActionToolBar>("ReaderToolbar")!;
        Button button = page.FindControl<Button>("ReaderSettingsOpen")!;
        try
        {
            foreach ((string mode, double testWidth) in new[] { ("Advanced", 1600d), ("Simple", 760d), ("Barebones", 760d) })
            {
                page.ArchiveColumnModePreference = mode;
                window.Width = testWidth;
                window.Height = 850;
                await Program.WaitUntilAsync(() => { window.UpdateLayout(); return PresentationChecks.MatchesRequestedSize(window, testWidth, 850); });
                Require(button.IsEffectivelyVisible && !bar.IsInOverflow(button), "View is missing from " + mode);
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Program.WaitUntilAsync(() => page.IsQuickSettingsOpen && page.ReaderQuickSettings!.Surface.Bounds.Height > 0);
                Require(ReferenceEquals(page.ReaderQuickSettings!.Flyout.Target, button), "View is anchored to the wrong control.");
                await CloseAsync(page);
            }
        }
        finally
        {
            await CloseAsync(page);
            page.ArchiveColumnModePreference = previous;
            window.Width = width;
            window.Height = height;
        }
    }

    // A separate page owns this disposal check: ending the shared sidebar page here
    // would invalidate the rest of that scenario (and the harness's close checks).
    internal static async Task CheckDisposalAsync(Window owner)
    {
        ArchivePage page = new() { QuickSettingsHost = StandIn(), ArchiveColumnModePreference = "Barebones" };
        Window? window = null;
        try
        {
            window = new Window { Width = 760, Height = 960, Content = page.DetachReader(), Title = "Reader settings lifetime probe" };
            window.Show(owner);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            ViewFlyout popover = await OpenAsync(page);
            Control surface = popover.Surface;
            Require(surface.IsAttachedToVisualTree(), "The lifetime fixture never hosted its popover.");
            // A second open request is the production toggle's cancellation path.
            page.OpenReaderQuickSettings();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Require(!page.IsQuickSettingsOpen && !surface.IsAttachedToVisualTree(), "Toggling the popover closed left a delayed open behind.");
            // Reopen and end in the same dispatcher turn, before the popover's queued
            // FocusFirst callback runs. The page must own/dispose it, not leave an orphan.
            page.OpenReaderQuickSettings();
            Require(page.IsQuickSettingsOpen && ReferenceEquals(page.ReaderQuickSettings, popover), "The lifetime fixture did not reopen the same owned popover.");
            page.EndLifetime();
            Require(page.ReaderQuickSettings == null && !popover.IsOpen && !surface.IsAttachedToVisualTree(),
                "Ending the page did not dispose and detach its owned popover.");
            page.OpenReaderQuickSettings();
            popover.Show(page.FindControl<ActionToolBar>("ReaderToolbar")!.More!);
            for (int pass = 0; pass < 3; pass++)
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Require(page.ReaderQuickSettings == null && !popover.IsOpen && !surface.IsAttachedToVisualTree(),
                "An ended page or disposed popover reopened after queued dispatcher work.");
            Console.WriteLine("SMOKE reader settings lifetime: toggle cancels open; EndLifetime disposes/detaches before queued focus; ended page and disposed popover cannot reopen after dispatcher drain.");
        }
        finally
        {
            page.EndLifetime();
            window?.Close();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static async Task CloseAsync(ArchivePage page)
    {
        if (!page.IsQuickSettingsOpen) return;
        page.ReaderQuickSettings!.Hide();
        await Program.WaitUntilAsync(() => !page.IsQuickSettingsOpen, () => "the reader settings popover did not close");
    }

    internal static ToggleSwitch Switch(ViewFlyout view, string id) =>
        view.EditorOf(id) as ToggleSwitch ?? throw new InvalidOperationException(id + " is not a View switch.");
}
