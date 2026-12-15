using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using Texts = MeowChan.Desktop.Localization.Texts;
using MeowChan.Persistence;
using MeowChan.Testing;
using Ursa.Controls;

namespace MeowChan.DesktopSmoke;

internal static class ArchivePaginationFocusChecks
{
    internal static async Task RunAsync(MainWindow owner, Action<bool, string, object?> check)
    {
        string directory = Path.Combine(TemporaryWorkspacePaths.TempRoot, "archive-pagination-focus-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        ArchivePage? page = null;
        Window? host = null;
        TaskCompletionSource? release = null, entered = null;
        Exception? failureBeforeCleanup = null;
        try
        {
            using ProfileLease lease = ProfileLease.Acquire(directory);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory, lease);
            ResourceId anchorId = new("focus", "x", "0");
            await catalog.CaptureAsync(new CapturedThreadSnapshot(anchorId, "https://pagination.fixture.invalid/0",
                "000", ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory,
                [new CapturedPost("1", 0, PostFieldPresence.Html, Html: "<p>Open reader while paging the archive.</p>")]));
            for (int i = 1; i < 559; i++)
                await catalog.RegisterThreadAsync(new ArchiveThreadRegistration(new ResourceId("focus", "x", i.ToString()),
                    "https://pagination.fixture.invalid/" + i, i.ToString("D3"), directory, true));
            page = new ArchivePage(async token =>
            {
                Task? pending = release?.Task;
                if (pending != null)
                {
                    entered!.TrySetResult();
                    await pending.WaitAsync(token);
                }
                return await ArchiveReader.OpenAsync(directory, token);
            }, (_, _) => Task.CompletedTask, _ => { }) { IsAvailable = true };
            host = new Window
            {
                Title = "Archive pagination focus — diagnostic", Width = 1100, Height = 800,
                Content = page, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            host.Show(owner);
            host.Activate();
            await Program.WaitUntilAsync(() => host.IsActive && page.IsEffectivelyVisible && page.Bounds.Width > 0);
            if (!await page.ApplySearchSpecAsync(new ArchiveSearchSpec(sort: ArchiveThreadSort.Title)))
                throw new InvalidOperationException("Pagination focus setup query failed.");
            Pagination navigation = page.FindControl<Pagination>("ArchiveResultsPagination")!;
            TextBox search = page.FindControl<TextBox>("ArchiveSearchText")!;
            await Program.WaitUntilAsync(() => navigation.IsEffectivelyVisible && navigation.CurrentPage == 1);
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);

            object State(string phase, int target) => new
            {
                phase, target, page.IsSearchLoading, page.IsBusy, currentPage = navigation.CurrentPage,
                paginationFocusWithin = navigation.IsKeyboardFocusWithin, searchFocused = search.IsFocused,
                searchEnabled = search.IsEffectivelyEnabled, searchText = search.Text,
                focused = host.FocusManager?.GetFocusedElement() is Control focused
                    ? new { type = focused.GetType().Name, focused.Name, page = (focused as PaginationButton)?.Page }
                    : null,
                host.IsActive
            };
            void Trace(string phase, int target) => Console.WriteLine("SMOKE pagination-focus " + JsonSerializer.Serialize(State(phase, target)));
            async Task Case(string name, string partName, int target, bool moveFocus, Key? activationKey = null, bool programmatic = false, bool holdPointer = false)
            {
                PaginationButton? action = null;
                await Program.WaitUntilAsync(() => (action = navigation.GetVisualDescendants().OfType<PaginationButton>()
                    .FirstOrDefault(button => button.Name == partName && button.IsEffectivelyVisible && button.IsEffectivelyEnabled)) != null);
                if (!action!.Focus()) throw new InvalidOperationException(name + ": native pagination action refused focus.");
                await Program.WaitUntilAsync(() => action.IsFocused && navigation.IsKeyboardFocusWithin);
                Trace(name + ": before action", target);
                release = new(TaskCreationOptions.RunContinuationsAsynchronously);
                entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                // Exercise actual activation before Ursa disables the origin.
                // The final property-set case deliberately has no input origin.
                if (programmatic) navigation.CurrentPage = target;
                else if (activationKey is { } key)
                {
                    action.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
                    InputElement releaseTarget = host.FocusManager?.GetFocusedElement() as InputElement ?? host;
                    releaseTarget.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
                }
                else await PointerClick(host, action, holdPointer ? entered.Task : null, name);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (!page.IsSearchLoading) throw new InvalidOperationException(name + ": gated paging did not become busy.");
                Trace(name + ": query held", target);
                if (moveFocus)
                {
                    if (!search.Focus()) throw new InvalidOperationException(name + ": enabled search input refused focus.");
                    search.Text = "authored while pagination awaited";
                    await Program.WaitUntilAsync(() => search.IsFocused);
                    Trace(name + ": deliberate search focus", target);
                }
                release.TrySetResult();
                await Program.WaitUntilAsync(() => !page.IsBusy && navigation.CurrentPage == target);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                Trace(name + ": after Loaded and Background", target);
                bool currentPageFocused = host.FocusManager?.GetFocusedElement() is PaginationButton selected
                    && selected.Page == target && !selected.Classes.Contains(PaginationButton.PC_Left)
                    && !selected.Classes.Contains(PaginationButton.PC_Right);
                check(programmatic ? host.FocusManager?.GetFocusedElement() == null
                    : moveFocus ? search.IsFocused && search.Text == "authored while pagination awaited" : currentPageFocused,
                    "pagination-focus-" + name, State("assertion", target));
                Program.CaptureWindow(host, "smoke-pagination-focus-" + name + ".png");
                release = null; entered = null;
            }
            await Case("retain-without-new-focus", Pagination.PART_NextButton, 2, moveFocus: false);
            await Case("respect-new-search-focus", Pagination.PART_PreviousButton, 1, moveFocus: true);
            await Case("return-retain-origin", Pagination.PART_NextButton, 2, moveFocus: false, activationKey: Key.Enter);
            await Case("return-respect-search", Pagination.PART_PreviousButton, 1, moveFocus: true, activationKey: Key.Enter);
            await Case("space-retain-origin", Pagination.PART_NextButton, 2, moveFocus: false, activationKey: Key.Space);
            await Case("space-respect-search", Pagination.PART_PreviousButton, 1, moveFocus: true, activationKey: Key.Space);
            await Case("pointer-hold-retain-origin", Pagination.PART_NextButton, 2, moveFocus: false, holdPointer: true);
            await Case("programmatic-no-focus-request", Pagination.PART_PreviousButton, 1, moveFocus: false, programmatic: true);

            var rows = page.FindControl<ListBox>("ArchiveThreads")!;
            var footer = page.FindControl<StackPanel>("ArchiveResultsFooter")!;
            var markerLabel = page.FindControl<TextBlock>("ArchiveSelectionSummary")!;
            ArchivePagerPanel.ArchivePagerButton[] VisibleButtons() => navigation.GetVisualDescendants()
                .OfType<ArchivePagerPanel.ArchivePagerButton>().Where(button => button.IsEffectivelyVisible).ToArray();
            ArchivePagerPanel.ArchivePagerButton Button(ArchivePagerPanel.ButtonKind kind, int target = 0) => VisibleButtons()
                .Single(button => button.Slot.Kind == kind && (target == 0 || button.Slot.Target == target));
            void CheckGeometry(string phase)
            {
                var buttons = VisibleButtons();
                Rect first = new(buttons[0].TranslatePoint(default, navigation)!.Value, buttons[0].Bounds.Size);
                Rect last = new(buttons[^1].TranslatePoint(default, navigation)!.Value, buttons[^1].Bounds.Size);
                check(Math.Abs(footer.Bounds.Width - navigation.Bounds.Width) < 1
                    && Math.Abs(first.Left) < 1 && Math.Abs(last.Right - navigation.Bounds.Width) < 1
                    && buttons.All(button => Math.Abs(button.Bounds.Width - first.Width) < 1.5
                        && button.Bounds.Width <= ArchivePagerPanel.MaximumButtonWidth + 1)
                    && page.FindControl<TextBlock>("ArchiveThreadPage") == null,
                    "archive-pager-geometry-" + phase, new { navigation.Bounds.Width, count = buttons.Length, first, last });
            }
            async Task Activate(ArchivePagerPanel.ArchivePagerButton button)
            {
                if (!button.Focus()) throw new InvalidOperationException("Archive pager target refused focus.");
                int target = button.Slot.Target;
                await PointerClick(host, button, null, "archive-pager-" + target);
                await Program.WaitUntilAsync(() => !page.IsBusy && navigation.CurrentPage == target);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                var destination = Button(ArchivePagerPanel.ButtonKind.Page, target);
                check(destination.IsFocused, "archive-pager-focus-page-" + target, new
                {
                    state = State("after pager activation", target), destination.Focusable, destination.IsEffectivelyEnabled,
                    destination.IsEffectivelyVisible, destination.Page, destinationBounds = destination.Bounds.ToString()
                });
            }

            host.Width = 1280;
            page.ArchiveSplitPreference = 560;
            ArchiveThreadRow anchor = (ArchiveThreadRow)rows.Items[0]!;
            rows.SelectedItem = anchor;
            await Program.WaitUntilAsync(() => !page.IsBusy && navigation.Bounds.Width >= 392
                && page.CurrentThread is { PostCount: 1 } thread && thread.Summary.Id == anchorId,
                () => $"Selected anchor {anchor.Summary.Id.Thread}, reader {page.CurrentThread?.Summary.Id.Thread}, posts {page.CurrentThread?.PostCount}.");
            check(!markerLabel.IsVisible && markerLabel.Text == string.Empty,
                "archive-pager-single-selection-has-no-footer-label", State("wide-single", 1));
            rows.SelectedItems!.Add(rows.Items[1]!);
            await Program.WaitUntilAsync(() => !page.IsBusy && markerLabel.IsVisible);
            var shownThread = page.CurrentThread;
            string markedCount = Texts.T("archive.selectionCount", 2);
            string markedAnchor = Texts.T("archive.selectionPage", 2, anchor.Summary.Id.Thread) + " · " + anchor.TitleOrId;
            check(markerLabel.Text == markedCount && Equals(ToolTip.GetTip(markerLabel), markedAnchor)
                && AutomationProperties.GetHelpText(markerLabel) == markedAnchor
                && VisibleButtons().Count(button => button.Page > 0) == 12
                && !Button(ArchivePagerPanel.ButtonKind.Previous).IsEffectivelyEnabled,
                "archive-pager-wide-first-all-pages-with-marker", State("wide", 1));
            CheckGeometry("wide");
            Program.CaptureWindow(host, "smoke-archive-pager-wide-first.png");

            Button(ArchivePagerPanel.ButtonKind.Page, 1).Focus();
            // Keep the selected thread and its list visible beside the reader while shrinking the list pane.
            page.ArchiveSplitPreference = 376;
            await Program.WaitUntilAsync(() => navigation.IsEffectivelyVisible && navigation.Bounds.Width < 392
                && VisibleButtons().Count(button => button.Page > 0) < 12);
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
            check(markerLabel.IsVisible && markerLabel.Text == markedCount && Equals(ToolTip.GetTip(markerLabel), markedAnchor)
                && ReferenceEquals(rows.SelectedItem, anchor) && rows.SelectedItems!.Count == 2
                && Button(ArchivePagerPanel.ButtonKind.Page, 1).IsFocused,
                "archive-pager-narrow-first-preserves-anchor-and-focus", State("narrow", 1));
            CheckGeometry("narrow");
            Program.CaptureWindow(host, "smoke-archive-pager-narrow-first.png");

            var gap = Button(ArchivePagerPanel.ButtonKind.ForwardGap);
            int middle = gap.Slot.Target;
            check(middle is > 1 and < 12 && AutomationProperties.GetName(gap) == Texts.T("archive.jumpForward"),
                "archive-pager-gap-is-labelled-and-targets-omitted-page", State("gap", middle));
            await Activate(gap);
            check(!markerLabel.IsVisible && rows.ItemCount == 50 && ReferenceEquals(page.CurrentThread, shownThread)
                && Button(ArchivePagerPanel.ButtonKind.Previous).IsEffectivelyEnabled
                && AutomationProperties.GetName(Button(ArchivePagerPanel.ButtonKind.Page, middle))?.Contains(Texts.T("archive.currentPage")) == true,
                "archive-pager-middle-clears-prior-page-marker", State("middle", middle));
            Program.CaptureWindow(host, "smoke-archive-pager-narrow-middle.png");

            await Activate(Button(ArchivePagerPanel.ButtonKind.Page, 12));
            check(rows.ItemCount == 9 && ReferenceEquals(page.CurrentThread, shownThread)
                && !Button(ArchivePagerPanel.ButtonKind.Next).IsEffectivelyEnabled,
                "archive-pager-last-page-size-and-boundary", State("last", 12));
            CheckGeometry("last");
            Program.CaptureWindow(host, "smoke-archive-pager-narrow-last.png");
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                release?.TrySetCanceled();
                page?.EndLifetime();
                host?.Close();
                owner.Activate();
                await Program.WaitUntilAsync(() => owner.IsActive);
                try { Directory.Delete(directory, true); } catch (IOException) { }
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in ArchivePaginationFocusChecks: " + exception));
        }
    }

    private static async Task PointerClick(Window host, Control control, Task? heldUntilActivation, string scenario)
    {
        // Focus can queue BringIntoView/layout after the earlier layout flush.
        // Wait for the same strict visible hit ownership used by the pointer
        // action, rather than assuming IsFocused also means hit-test-ready.
        (Point? Point, IInputElement? Hit, bool Ready) ProbeHit()
        {
            Point? center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host);
            IInputElement? candidate = center.HasValue ? host.InputHitTest(center.Value) : null;
            bool ready = host.IsActive && control.IsFocused && control.IsEffectivelyVisible && control.IsEffectivelyEnabled
                && control.Bounds.Width > 0 && control.Bounds.Height > 0 && center.HasValue
                && new Rect(host.ClientSize).Contains(center.Value)
                && candidate is InputElement && candidate is Visual visual
                && visual.GetSelfAndVisualAncestors().Contains(control);
            return (center, candidate, ready);
        }
        void TraceHit(string phase)
        {
            var state = ProbeHit();
            Console.WriteLine("SMOKE pagination-hit " + JsonSerializer.Serialize(new
            {
                scenario, phase, state.Ready, center = state.Point?.ToString(),
                clientSize = host.ClientSize.ToString(), windowBounds = host.Bounds.ToString(),
                position = host.Position.ToString(), host.RenderScaling, host.IsActive,
                control = control.Name ?? control.GetType().Name, controlBounds = control.Bounds.ToString(),
                topLeft = control.TranslatePoint(default, host)?.ToString(), control.IsFocused,
                control.IsEffectivelyVisible, control.IsEffectivelyEnabled, control.IsHitTestVisible,
                hit = state.Hit is Control hitControl ? new { type = hitControl.GetType().Name, hitControl.Name }
                    : state.Hit == null ? null : new { type = state.Hit.GetType().Name, Name = (string?)null },
                hitAncestors = state.Hit is Visual hitVisual
                    ? hitVisual.GetSelfAndVisualAncestors().OfType<Control>().Select(node => node.GetType().Name + ":" + node.Name).ToArray() : [],
                sourceAncestors = control.GetSelfAndVisualAncestors().OfType<Control>().Select(node => new
                {
                    type = node.GetType().Name, node.Name, bounds = node.Bounds.ToString(), node.ClipToBounds,
                    node.IsEffectivelyVisible, node.IsHitTestVisible
                }).ToArray()
            }));
        }
        TraceHit("before readiness wait");
        try { await Program.WaitUntilAsync(() => ProbeHit().Ready); }
        catch (TimeoutException error)
        {
            TraceHit("readiness timeout");
            try { Program.CaptureWindow(host, "smoke-pagination-hitblocked-" + scenario + ".png"); }
            catch (Exception captureError) { Console.WriteLine("SMOKE pagination-hit capture failed: " + captureError); }
            throw new InvalidOperationException("Pagination action never owned its visible hit target: " + scenario, error);
        }
        var ready = ProbeHit();
        TraceHit("ready before single activation");
        if (!ready.Ready || ready.Point is not { } point || ready.Hit is not InputElement hit)
            throw new InvalidOperationException("Pagination hit ownership changed before activation: " + scenario);
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        hit.RaiseEvent(new PointerPressedEventArgs(hit, pointer, host, point, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        // Wait for the actual RepeatButton timer to enter the gated query;
        // releasing first would only exercise the ordinary click again.
        if (heldUntilActivation != null) await heldUntilActivation.WaitAsync(TimeSpan.FromSeconds(5));
        hit.RaiseEvent(new PointerReleasedEventArgs(hit, pointer, host, point, 1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        pointer.Capture(null);
    }
}
