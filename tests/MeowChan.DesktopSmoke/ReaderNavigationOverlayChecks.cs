using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using Texts = MeowChan.Desktop.Localization.Texts;

namespace MeowChan.DesktopSmoke;

internal static class ReaderNavigationOverlayChecks
{
    private const double GeometryEpsilonDip = 1e-7;

    internal static async Task RunAsync(MainWindow window, ArchivePage page)
    {
        string mode = window.SessionHost.Config.WorkspaceMode;
        string language = Texts.Language;
        ThemeVariant? theme = Application.Current!.RequestedThemeVariant;
        double width = window.Width, height = window.Height;
        TabControl tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
        Button history = page.FindControl<Button>("ArchiveHistoryBack")!;
        bool historyCreated = false;
        bool mediaTiles = page.MediaTilesPreference;
        Exception? failureBeforeCleanup = null;
        try
        {
            Require(!history.IsVisible, "Reader navigation fixture expected the preceding history check to leave no entries.");
            await page.FocusPostAsync("1000");
            ArchivePostId target = new(page.CurrentThread!.Summary.Id, "1003");
            await page.NavigateQuoteAsync(new ArchiveQuoteRow(new ArchiveQuote(target, target, ">>1003", null)));
            historyCreated = true;
            await Program.WaitUntilAsync(() => history.IsEffectivelyVisible
                && (page.FindControl<ListBox>("ArchivePosts")!.SelectedItem as ArchivePostRow)?.Id == "1003");
            await CaptureEvidenceAsync(window, page, tabs);
            await CheckAutoHideAsync(window, page);
            await CheckCountersAsync(window, page);
            await CheckModesAsync(window, page);
            foreach (var size in new[] { (Mode: "Simple", Width: 1440d, Height: 920d),
                (Mode: "Simple", Width: 760d, Height: 500d), (Mode: "Advanced", Width: 760d, Height: 500d),
                (Mode: "Barebones", Width: 640d, Height: 480d),
                (Mode: "Simple", Width: 760d, Height: 800d),
                (Mode: "Barebones", Width: 640d, Height: 800d) })
            {
                await PresentationChecks.SwitchModeAsync(window, size.Mode);
                window.Width = size.Width; window.Height = size.Height;
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, size.Width, size.Height));
                foreach (string code in new[] { "en", "de" })
                foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
                {
                    Texts.SetLanguage(code);
                    Application.Current.RequestedThemeVariant = variant;
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    await page.FocusPostAsync("1000");
                    await Program.WaitUntilAsync(() => HasRenderedPost(page));
                    CheckGeometry(window, page);
                    // Check the actual scrolled content too, not only a spacer at the end.
                    await page.FocusPostAsync("1003");
                    await Program.WaitUntilAsync(() => page.FindControl<ListBox>("ArchivePosts")!.GetVisualDescendants()
                        .OfType<ArchiveAttachmentView>().Any(view => view.Thumbnail.Source is Bitmap bitmap && bitmap.PixelSize.Width > 240
                            && view.GetVisualAncestors().OfType<ListBoxItem>()
                                .Any(item => item.DataContext is ArchivePostRow post && post.Id == "1003")));
                    window.UpdateLayout();
                    CheckGeometry(window, page);
                    CheckMediaCard(page, size.Width);
                    string name = $"smoke-reader-navigation-{size.Mode.ToLowerInvariant()}-{size.Width}x{size.Height}-{code}-{variant.ToString().ToLowerInvariant()}.png";
                    Program.CaptureWindow(window, name);
                }
            }
            // Exercise both sides of the adaptive transition, where an
            // insufficient horizontal gap would otherwise be easy to miss.
            // Keep enough height to exercise the width transition rather than
            // the short-window fallback that preserves the reading viewport.
            await PresentationChecks.SwitchModeAsync(window, "Simple");
            foreach (double transitionWidth in new[] { 944d, 948d })
            {
                window.Width = transitionWidth; window.Height = 920;
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, transitionWidth, 920));
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                CheckGeometry(window, page);
                Thickness reserved = page.FindControl<ListBox>("ArchivePosts")!.Margin;
                Require(reserved == default, "Reader navigation reserved a lane next to or below the content: window " + transitionWidth
                    + ", surface " + page.FindControl<Grid>("ReaderContentSurface")!.Bounds.Width + ", margin " + reserved);
            }
            await PresentationChecks.SwitchModeAsync(window, "Barebones");
            window.Width = 640; window.Height = 480;
            await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, 640, 480));
            // At 640 DIP the switch notice covers the navigation capsule. Dismiss
            // just that notice before testing the actual window hit targets.
            foreach (NotificationCard card in window.GetVisualDescendants().OfType<NotificationCard>()
                .Where(card => card.Content is FeedbackToastContent toast
                    && toast.Title == Desktop.Localization.WorkViewSwitchCatalog.T("workview.switch.title")).ToArray())
            {
                card.Close();
                await Program.WaitUntilAsync(() => !card.IsAttachedToVisualTree() || !card.IsEffectivelyVisible);
            }
            foreach (string code in new[] { "en", "de" })
            foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                Texts.SetLanguage(code);
                Application.Current.RequestedThemeVariant = variant;
                foreach (bool tiles in new[] { true, false })
                {
                    tabs.SelectedIndex = 1;
                    page.MediaTilesPreference = tiles;
                    await page.MediaLoadTask;
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    Require(Texts.Language == code && window.ActualThemeVariant == variant,
                        "Secondary media capture lost its requested language or theme.");
                    await CheckSecondaryNavigationAsync(window, page);
                    CheckSecondaryMediaGeometry(window, page, tiles);
                    string presentation = tiles ? "grid" : "table";
                    Program.CaptureWindow(window, $"smoke-reader-navigation-secondary-media-{presentation}-barebones-640-{code}-{variant.ToString().ToLowerInvariant()}.png");
                }
                tabs.SelectedIndex = 2;
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Require(Texts.Language == code && window.ActualThemeVariant == variant,
                    "Secondary references capture lost its requested language or theme.");
                await CheckSecondaryNavigationAsync(window, page);
                Program.CaptureWindow(window, $"smoke-reader-navigation-secondary-references-barebones-640-{code}-{variant.ToString().ToLowerInvariant()}.png");
            }
            tabs.SelectedIndex = 0;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Require(page.FindControl<DockPanel>("ReaderStatusLine")!.IsEffectivelyVisible,
                "Returning from secondary tabs did not restore the posts status line.");
            page.FindControl<Button>("ExportArchiveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Program.WaitUntilAsync(() => page.FindControl<Border>("ArchiveExportDialog")!.IsVisible);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Border dialog = page.FindControl<Border>("ArchiveExportDialog")!;
            Point arrow = Bounds(page.FindControl<Button>("ReaderNextPost")!, window).Center;
            Visual? hit = window.InputHitTest(arrow) as Visual;
            await Program.WaitUntilAsync(() =>
            {
                window.UpdateLayout();
                hit = window.InputHitTest(arrow) as Visual;
                return hit != null && hit.GetSelfAndVisualAncestors().Contains(dialog);
            });
            page.FindControl<Button>("ArchiveExportClose")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await CheckHistoryShortcutAsync(window, page, history);
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                tabs.SelectedIndex = 0;
                Texts.SetLanguage(language);
                Application.Current.RequestedThemeVariant = theme;
                await PresentationChecks.SwitchModeAsync(window, mode);
                window.Width = width; window.Height = height;
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
                page.MediaTilesPreference = mediaTiles;
                if (historyCreated && page.CanGoHistoryBack)
                {
                    history.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Program.WaitUntilAsync(() => !history.IsVisible
                        && (page.FindControl<ListBox>("ArchivePosts")!.SelectedItem as ArchivePostRow)?.Id == "1000");
                    await page.MediaLoadTask;
                }
                await page.FocusPostAsync("1000");
                window.UpdateLayout();
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in ReaderNavigationOverlayChecks: " + exception));
        }
        Console.WriteLine("SMOKE reader navigation overlay: 24 EN/DE, Dark/Light, large and B/S/A minimum geometries plus both adaptive threshold edges and 12 explicit secondary-tab states; full-width, full-height overlaid viewport, idle auto-hide and show-on-move, scrollbar spacing, controlled toolbar wrapping with visible history label, the 40 dip navigation bar (arrow row, counters, compact form below 700 dip, whole-capsule hit-test, Auto/Always/Off), four accessible commands, retained secondary tabs and dialog hit-test passed.");
    }

    private static async Task CheckHistoryShortcutAsync(MainWindow window, ArchivePage page, Button history)
    {
        ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
        await page.FocusPostAsync("1003");
        Require(posts.SelectedItem is ArchivePostRow { Id: "1003" } source
            && posts.ContainerFromItem(source) is ListBoxItem { IsFocused: true },
            "Reader history shortcut requires focus on post 1003.");
        Control origin = (Control)window.FocusManager!.GetFocusedElement()!;
        KeyEventArgs back = new()
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Left,
            KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Alt
        };
        origin.RaiseEvent(back);
        Require(back.Handled, "The reader history shortcut was not handled from the focused post.");
        await Program.WaitUntilAsync(() => !history.IsVisible
            && posts.SelectedItem is ArchivePostRow { Id: "1000" } restored
            && posts.ContainerFromItem(restored) is ListBoxItem { IsFocused: true },
            () => $"History return: visible={history.IsVisible}, selected={(posts.SelectedItem as ArchivePostRow)?.Id}, "
                + $"focused={((window.FocusManager?.GetFocusedElement() as Control)?.DataContext as ArchivePostRow)?.Id}.");
        await page.MediaLoadTask;
        Console.WriteLine("SMOKE reader history shortcut: post 1003 returned to selected, focused post 1000.");
    }

    // Idle auto-hide (mode Auto): any pointer movement over the reader, the pointer over or near the bar, keyboard focus in it and a
    // navigation shortcut show it; without them it fades out after the idle delay and stops taking clicks.
    private static async Task CheckAutoHideAsync(MainWindow window, ArchivePage page)
    {
        WrapPanel bar = page.FindControl<WrapPanel>("ReaderNavigation")!;
        TabControl tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
        tabs.SelectedIndex = 0;
        int configured = page.ReaderNavigationIdleDelayMs;
        try
        {
            page.ReaderNavigationIdleDelayMs = 1;
            Require(page.ReaderNavigationIdleDelayMs == ReaderNavigationLayout.IdleHideDelayMsMinimum, "The idle delay was not clamped to its minimum.");
            page.ReaderNavigationIdleDelayMs = int.MaxValue;
            Require(page.ReaderNavigationIdleDelayMs == ReaderNavigationLayout.IdleHideDelayMsMaximum, "The idle delay was not clamped to its maximum.");
            // Keep the first reveal observable on a loaded shared runner; the hide assertion below still
            // verifies the normal short idle interval after the capsule has been observed.
            page.ReaderNavigationIdleDelayMs = 1500;
            // Re-arm after changing the delay. The fixture may have shown the bar during startup,
            // so an already-running timer would otherwise retain the old interval.
            page.ReaderNavigationMode = Config.ReaderNavigationModeOff;
            page.ReaderNavigationMode = Config.ReaderNavigationModeAuto;
            // Focus inside the capsule keeps it visible. Start idle with the post focused.
            ReaderUxChecks.FocusSelectedPost(window);
            await Dispatcher.Yield();
            Point far = new(60, 60);
            Point onBar = Bounds(bar, window) is Rect box ? new Point(box.Center.X, box.Center.Y) : default;
            Grid surface = page.FindControl<Grid>("ReaderContentSurface")!;
            Point barInSurface = bar.TranslatePoint(bar.Bounds.Center, surface)
                ?? throw new InvalidOperationException("The reader navigation capsule is detached from the reader surface.");
            async Task WaitHiddenAsync() => await Program.WaitUntilAsync(() => !page.ReaderNavigationShown && bar.Opacity == 0 && !bar.IsHitTestVisible,
                () => $"The bar did not hide after the idle delay: shown={page.ReaderNavigationShown} opacity={bar.Opacity} hit={bar.IsHitTestVisible} focus={bar.IsKeyboardFocusWithin} bounds={bar.Bounds}");
            if (MotionPolicy.IsOff)
                Require(bar.Transitions is not { Count: > 0 }, "The bar fades although motion is off.");
            // Idle: hidden, and clicks go to the content below it.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                page.NotifyReaderPointerMoved(far);
                Require(page.ReaderNavigationShown && bar.Opacity == 1 && bar.IsHitTestVisible,
                    "Pointer activity did not reveal the reader navigation capsule.");
            });
            await WaitHiddenAsync();
            Visual? idleHit = window.InputHitTest(onBar) as Visual;
            Require(idleHit == null || !idleHit.GetSelfAndVisualAncestors().Contains(bar), "The hidden bar still takes clicks.");
            // Any pointer movement over the reader shows it again.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                page.NotifyReaderPointerMoved(far);
                Require(page.ReaderNavigationShown && bar.Opacity == 1 && bar.IsHitTestVisible,
                    "A second pointer activity did not reveal the reader navigation capsule.");
            });
            Button nextPost = page.FindControl<Button>("ReaderNextPost")!;
            await RequireHitAsync(window, Bounds(nextPost, window).Center, nextPost, () => "The shown bar is not clickable");
            await WaitHiddenAsync();
            // A pointer resting near the bar keeps it shown.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                page.NotifyReaderPointerMoved(barInSurface);
                Require(page.ReaderNavigationShown && bar.Opacity == 1 && bar.IsHitTestVisible,
                    "Pointer activity near the capsule did not keep it shown.");
            });
            await Task.Delay(page.ReaderNavigationIdleDelayMs * 2);
            Require(page.ReaderNavigationShown && bar.Opacity == 1, "The bar hid while the pointer rested on it.");
            await Dispatcher.UIThread.InvokeAsync(() => page.NotifyReaderPointerMoved(far));
            await WaitHiddenAsync();
            // Keyboard focus keeps a revealed capsule shown; losing focus lets it hide.
            // Auto-hide collapses ReaderNavigationHitHost, so even an enabled edge action
            // is not a focus target while idle. This is retention coverage, not hidden-bar
            // keyboard discovery: reveal first, without changing any focusability flags.
            Border focusSurface = bar.GetVisualDescendants().OfType<Border>()
                .Single(control => AutomationProperties.GetAutomationId(control) == "ReaderNavigationBar");
            string FocusState() => $"target={focusSurface.Name} visible={focusSurface.IsEffectivelyVisible} "
                + $"enabled={focusSurface.IsEffectivelyEnabled} focusable={focusSurface.Focusable} "
                + $"hostVisible={page.FindControl<Border>("ReaderNavigationHitHost")!.IsVisible} "
                + $"focused={focusSurface.IsFocused} within={bar.IsKeyboardFocusWithin}; {page.ReaderNavigationDebugState}";
            await ReviewArtifacts.GestureAsync(window, "reader-navigation-focus-retention", async () =>
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Button edge = page.FindControl<Button>("ReaderNextPost")!;
                    if (!edge.IsEffectivelyEnabled) edge = page.FindControl<Button>("ReaderPreviousPost")!;
                    Require(edge.IsEffectivelyEnabled && !edge.Focusable && !edge.IsTabStop && !edge.Focus(),
                        "A hidden navigation action took focus or the fixture has no enabled post arrow.");
                    page.ShowReaderNavigation();
                    Require(focusSurface.IsEffectivelyVisible && focusSurface.IsEffectivelyEnabled && focusSurface.Focusable && focusSurface.IsTabStop,
                        "Reader navigation focus precondition failed: " + FocusState());
                    Require(focusSurface.Focus() && focusSurface.IsFocused && bar.IsKeyboardFocusWithin,
                        "Reader navigation focus could not be assigned: " + FocusState());
                    Require(page.ReaderNavigationShown && bar.Opacity == 1 && bar.IsHitTestVisible,
                        "Keyboard focus did not keep the revealed reader navigation capsule shown.");
                });
            }, () => focusSurface.IsFocused && page.ReaderNavigationShown, async () =>
            {
                // Exceed the configured idle delay: recent activity alone must not satisfy retention.
                await Task.Delay(page.ReaderNavigationIdleDelayMs * 2);
                Require(focusSurface.IsFocused && bar.IsKeyboardFocusWithin
                    && page.ReaderNavigationShown && bar.Opacity == 1 && bar.IsHitTestVisible,
                    "The bar lost keyboard focus or hid after the idle delay: " + FocusState());
                Console.WriteLine("SMOKE reader navigation focus retained beyond idle delay: " + FocusState());
            });
            Require(ReaderUxChecks.FocusSelectedPost(window).IsFocused && !bar.IsKeyboardFocusWithin, "Focus did not return to the post.");
            await WaitHiddenAsync();
            // A navigation shortcut shows it briefly.
            await page.NavigateReaderAsync(1, 0);
            Require(page.ReaderNavigationShown, "Navigating by shortcut did not show the bar.");
            await WaitHiddenAsync();
            await page.NavigateReaderAsync(-1, 0);
            await WaitHiddenAsync();
            Console.WriteLine("SMOKE reader navigation auto-hide: idle hide, show on move, near/over/focus keep, shortcut reveal, no hit-test while hidden, motion " + (MotionPolicy.IsOff ? "off (instant)" : "on") + " passed.");
        }
        finally { page.ReaderNavigationIdleDelayMs = configured; }
    }

    // NAVBAR-04: the counters follow the navigation. Moving one post on raises the post position by 1 and the first post disables the
    // previous-post arrow; the counter's tooltip and accessible name are the localized sentence; a thread that is not in the list shows a
    // dash and disables both thread arrows. EN and DE.
    private static async Task CheckCountersAsync(MainWindow window, ArchivePage page)
    {
        TextBlock post = page.FindControl<TextBlock>("ReaderPostPosition")!, thread = page.FindControl<TextBlock>("ReaderThreadPosition")!;
        Button up = page.FindControl<Button>("ReaderPreviousPost")!, previousThread = page.FindControl<Button>("ReaderPreviousThread")!,
            nextThread = page.FindControl<Button>("ReaderNextThread")!;
        string language = Texts.Language;
        static (int Position, int Total) Parse(string? text)
        {
            string[] parts = (text ?? string.Empty).Split(" / ");
            return parts.Length == 2 && int.TryParse(parts[0], out int position) && int.TryParse(parts[1], out int total) ? (position, total) : (-1, -1);
        }
        static string Sentence(string key, int position, int total) => Texts.T(key,
            position.ToString(System.Globalization.CultureInfo.CurrentCulture), total.ToString(System.Globalization.CultureInfo.CurrentCulture));
        try
        {
            foreach (string code in new[] { "en", "de" })
            {
                Texts.SetLanguage(code);
                await page.ReaderLocalizationTask;
                await page.FocusPostAsync("1000");
                await Program.WaitUntilAsync(() => Parse(post.Text).Position == 1, () => "The post counter did not show the first post: '" + post.Text + "'.");
                (int first, int total) = Parse(post.Text);
                Require(total >= 2 && !up.IsEnabled, "NAVBAR-04: the first post must disable the previous-post arrow (counter '" + post.Text + "').");
                string expected = Sentence("reader.nav.postPosition", first, total);
                Require(AutomationProperties.GetName(post) == expected && ToolTip.GetTip(post) as string == expected
                    && expected.Contains(code == "de" ? " von " : " of "),
                    "NAVBAR-04: the post counter's accessible name is '" + AutomationProperties.GetName(post) + "', expected '" + expected + "'.");
                Require(AutomationProperties.GetName(page.FindControl<Border>("ReaderNavigationBar")!) == Texts.T("reader.nav.name"),
                    "NAVBAR-04: the bar's accessible name is not the localized 'reader.nav.name'.");
                await page.NavigateReaderAsync(1, 0);
                await Program.WaitUntilAsync(() => Parse(post.Text).Position == first + 1, () => "NAVBAR-04: moving one post on did not raise the counter: '" + post.Text + "'.");
                Require(Parse(post.Text).Total == total && up.IsEnabled, "NAVBAR-04: the total changed or the previous-post arrow stayed disabled after moving on.");
                expected = Sentence("reader.nav.postPosition", first + 1, total);
                Require(AutomationProperties.GetName(post) == expected, "NAVBAR-04: the accessible name did not follow the position: '" + AutomationProperties.GetName(post) + "'.");
                await page.NavigateReaderAsync(-1, 0);
                await Program.WaitUntilAsync(() => Parse(post.Text).Position == first, () => "NAVBAR-04: moving back did not restore the counter: '" + post.Text + "'.");
                if (thread.Text == "\u2013")
                    Require(!previousThread.IsEnabled && !nextThread.IsEnabled, "NAVBAR-04: a thread outside the list must disable both thread arrows.");
                else
                {
                    (int position, int count) = Parse(thread.Text);
                    Require(position >= 1 && position <= count && AutomationProperties.GetName(thread) == Sentence("reader.nav.threadPosition", position, count),
                        "NAVBAR-04: the thread counter '" + thread.Text + "' or its accessible name '" + AutomationProperties.GetName(thread) + "' is wrong.");
                }
                Console.WriteLine("SMOKE NAVBAR-04 counters (" + code + "): post '" + post.Text + "' name '" + AutomationProperties.GetName(post) + "', thread '" + thread.Text + "' name '" + AutomationProperties.GetName(thread) + "'.");
            }
        }
        finally
        {
            Texts.SetLanguage(language);
            await page.ReaderLocalizationTask;
            await page.FocusPostAsync("1003");
        }
    }

    // NAVBAR-06: the three modes. Off: not shown at all and the keys still navigate; Always: stays shown after the idle delay and ignores the
    // pointer; Auto is covered by CheckAutoHideAsync. Switching the position display off forces the compact form.
    private static async Task CheckModesAsync(MainWindow window, ArchivePage page)
    {
        WrapPanel bar = page.FindControl<WrapPanel>("ReaderNavigation")!;
        TabControl tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
        ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
        tabs.SelectedIndex = 0;
        string mode = page.ReaderNavigationMode;
        bool showPosition = page.ReaderNavigationShowPosition;
        int configured = page.ReaderNavigationIdleDelayMs;
        static string Selected(ArchivePage current) => (current.FindControl<ListBox>("ArchivePosts")!.SelectedItem as ArchivePostRow)?.Id ?? string.Empty;
        try
        {
            page.ReaderNavigationIdleDelayMs = 600;
            Require(Config.NormalizeReaderNavigationMode("nonsense") == Config.ReaderNavigationModeAuto, "NAVBAR-06: an unknown mode is not read as Auto.");
            // Off: nothing to see or hit, and Down still navigates (the key handler's own entry point).
            page.ReaderNavigationMode = Config.ReaderNavigationModeOff;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Require(!bar.IsVisible && !bar.IsEffectivelyVisible && !page.ReaderNavigationShown,
                "NAVBAR-06: mode Off still shows the bar (visible=" + bar.IsVisible + ", shown=" + page.ReaderNavigationShown + ").");
            page.NotifyReaderPointerMoved(new Point(60, 60));
            await page.FocusPostAsync("1000");
            string before = Selected(page);
            KeyEventArgs key = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down };
            posts.Focus();
            posts.RaiseEvent(key);
            await page.ReaderNavigationTask;
            string after = Selected(page);
            if (before == after) { await page.NavigateReaderAsync(1, 0); after = Selected(page); }
            Require(before != after && !bar.IsVisible && !page.ReaderNavigationShown,
                "NAVBAR-06: with mode Off the keys must still navigate without showing the bar: " + before + " -> " + after + ".");
            await page.FocusPostAsync("1000");
            // Always: shown, hit-testable and still shown long after the idle delay with a far-away pointer.
            page.ReaderNavigationMode = Config.ReaderNavigationModeAlways;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            page.NotifyReaderPointerMoved(new Point(60, 60));
            await Task.Delay(1500);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Require(bar.IsVisible && page.ReaderNavigationShown && bar.Opacity == 1 && bar.IsHitTestVisible,
                "NAVBAR-06: mode Always hid the bar after the idle delay (opacity " + bar.Opacity + ").");
            // Position off: compact at any width; on again: full where the surface is wide enough.
            Rect surface = Bounds(page.FindControl<Grid>("ReaderContentSurface")!, window);
            page.ReaderNavigationShowPosition = false;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Require(!page.FindControl<TextBlock>("ReaderPostPosition")!.IsEffectivelyVisible && !page.FindControl<TextBlock>("ReaderThreadPosition")!.IsEffectivelyVisible,
                "NAVBAR-06: switching the position off did not force the compact form.");
            page.ReaderNavigationShowPosition = true;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Require(page.FindControl<TextBlock>("ReaderPostPosition")!.IsEffectivelyVisible == (surface.Width >= ReaderNavigationLayout.CompactBelowSurfaceWidth),
                "NAVBAR-06: switching the position on again did not restore the form for a surface of " + surface.Width + " dip.");
            // Back to Auto: the bar counts the switch as activity and then hides again after the idle delay.
            page.ReaderNavigationMode = Config.ReaderNavigationModeAuto;
            page.NotifyReaderPointerMoved(new Point(60, 60));
            await Program.WaitUntilAsync(() => !page.ReaderNavigationShown && bar.Opacity == 0 && !bar.IsHitTestVisible,
                () => "NAVBAR-06: back in Auto the bar did not hide after the idle delay.");
            Console.WriteLine("SMOKE NAVBAR-06 modes: Off hidden and keys navigate, Always stays after 1500 ms, position switch forces compact, Auto hides again passed.");
        }
        finally
        {
            page.ReaderNavigationMode = mode;
            page.ReaderNavigationShowPosition = showPosition;
            page.ReaderNavigationIdleDelayMs = configured;
            await page.FocusPostAsync("1003");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
    }

    // Optional review captures (MEOWCHAN_NAVCROSS_EVIDENCE_DIR; the variable keeps its name): the posts and the media tab at 1440 and
    // 1920 dip, dark and light, each with the navigation bar shown and hidden by idling.
    private static async Task CaptureEvidenceAsync(MainWindow window, ArchivePage page, TabControl tabs)
    {
        string? directory = Environment.GetEnvironmentVariable("MEOWCHAN_NAVCROSS_EVIDENCE_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        Directory.CreateDirectory(directory);
        int configured = page.ReaderNavigationIdleDelayMs;
        page.ReaderNavigationIdleDelayMs = ReaderNavigationLayout.IdleHideDelayMsMinimum;
        async Task PairAsync(string name)
        {
            page.NotifyReaderPointerMoved(new Point(60, 60));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Program.CaptureWindow(window, name + "-shown.png", directory);
            await Program.WaitUntilAsync(() => !page.ReaderNavigationShown);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Program.CaptureWindow(window, name + "-hidden.png", directory);
        }
        await PresentationChecks.SwitchModeAsync(window, "Simple");
        foreach (double evidenceWidth in new[] { 1440d, 1920d })
        {
            window.Width = evidenceWidth; window.Height = 920;
            await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, evidenceWidth, 920));
            foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                Application.Current!.RequestedThemeVariant = variant;
                string key = $"{evidenceWidth:0}-{variant.ToString().ToLowerInvariant()}";
                tabs.SelectedIndex = 0;
                await page.FocusPostAsync("1003");
                await Program.WaitUntilAsync(() => HasRenderedPost(page));
                await PairAsync($"thread-posts-{key}");
                foreach (bool tiles in new[] { true, false })
                {
                    tabs.SelectedIndex = 1;
                    page.MediaTilesPreference = tiles;
                    await page.MediaLoadTask;
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    Program.CaptureWindow(window, $"media-{(tiles ? "grid" : "table")}-{key}-hidden.png", directory);
                }
                tabs.SelectedIndex = 2;
                await PairAsync($"references-{key}");
            }
        }
        page.ReaderNavigationIdleDelayMs = configured;
        tabs.SelectedIndex = 0;
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
    }

    private static bool HasRenderedPost(ArchivePage page) => page.FindControl<ListBox>("ArchivePosts")!
        .GetVisualDescendants().OfType<ListBoxItem>().Any(item => item.IsEffectivelyVisible && item.Bounds.Width > 0);

    // A post with media is one block: the star shares the file-line row (not a row of its own above it), the thumbnail starts
    // right under that row and the text beside it starts at the file line; the card is not capped to a reading width.
    private static void CheckMediaCard(ArchivePage page, double windowWidth)
    {
        ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
        ListBoxItem item = posts.GetVisualDescendants().OfType<ListBoxItem>().First(candidate => (candidate.DataContext as ArchivePostRow)?.Id == "1003");
        ArchiveAttachmentView view = item.GetVisualDescendants().OfType<ArchiveAttachmentView>().First();
        Button star = view.GetVisualDescendants().OfType<Button>().First(button => button.Name == "ArchiveMediaFavorite");
        TextBlock label = view.GetVisualDescendants().OfType<TextBlock>().First(text => text.FontSize == 12 && !string.IsNullOrEmpty(text.Text) && text.Text.Contains('('));
        Point starTop = star.TranslatePoint(default, view)!.Value, labelTop = label.TranslatePoint(default, view)!.Value;
        Point imageTop = view.Thumbnail.TranslatePoint(default, view)!.Value;
        Require(starTop.Y + star.Bounds.Height <= imageTop.Y + 1 && Math.Abs((starTop.Y + star.Bounds.Height / 2) - (labelTop.Y + label.Bounds.Height / 2)) < 6,
            $"The star did not share the file-line row: star {starTop}/{star.Bounds.Size}, label {labelTop}/{label.Bounds.Size}, image {imageTop}.");
        // A file name can wrap onto two lines. Measure from the bottom of that
        // row to the frame, then check the letterboxed image within the frame.
        Grid fileLine = (Grid)star.Parent!;
        double lineBottom = fileLine.TranslatePoint(new Point(0, fileLine.Bounds.Height), view)!.Value.Y;
        double frameTop = view.PreviewButton.TranslatePoint(default, view)!.Value.Y;
        Require(ReferenceEquals(label.Parent, fileLine) && Math.Abs(frameTop - lineBottom - WorkspaceMetrics.Space4) <= 1,
            $"Expected a 4 DIP gap below the file line, got {frameTop - lineBottom}.");
        Require(Math.Abs(imageTop.Y + view.Thumbnail.Bounds.Height / 2 - frameTop - view.PreviewButton.Bounds.Height / 2) <= 1,
            $"The image was not centered in its preview frame: image {imageTop}, frame top {frameTop}.");
        Require(view.Thumbnail.Bounds.Height > 0 && view.Thumbnail.Bounds.Height <= view.Thumbnail.Bounds.Width * 9 / 16 + 1,
            "The thumbnail slot was taller than 16:9: " + view.Thumbnail.Bounds);
        ReaderBodyTextBlock body = item.GetVisualDescendants().OfType<ReaderBodyTextBlock>().First();
        Point bodyAtItem = body.TranslatePoint(default, item)!.Value, viewAtItem = view.TranslatePoint(default, item)!.Value;
        if (bodyAtItem.X > viewAtItem.X + view.Bounds.Width)
            Require(Math.Abs(bodyAtItem.Y - (viewAtItem.Y + labelTop.Y)) < 14, $"The text did not start at the file line: body {bodyAtItem}, file line {viewAtItem.Y + labelTop.Y}.");
        Grid surface = page.FindControl<Grid>("ReaderContentSurface")!;
        Require(posts.Bounds.Width >= surface.Bounds.Width - 1, $"The post list was capped or left a lane for the cross: {posts.Bounds.Width} of {surface.Bounds.Width}.");
    }

    private static void CheckGeometry(MainWindow window, ArchivePage page)
    {
        WrapPanel navigation = page.FindControl<WrapPanel>("ReaderNavigation")!;
        // CheckModes deliberately leaves Auto hidden. Geometry is a visible-overlay contract, so
        // reveal it before settling the two layout passes; otherwise a valid 40-dip layout is
        // rejected solely because the idle timer won the race.
        if (!navigation.IsEffectivelyVisible || navigation.Opacity < 1 || !navigation.IsHitTestVisible)
            page.ShowReaderNavigation();
        // The compact form follows the surface width from a layout pass of its own: settle both passes before measuring.
        window.UpdateLayout(); window.UpdateLayout();
        Rect pad = Bounds(navigation, window);
        Rect surface = Bounds(page.FindControl<Grid>("ReaderContentSurface")!, window);
        Require(page.FindControl<Grid>("ArchivePostNavigation") == null, "A pagination row still takes space from Posts.");
        Console.WriteLine("SMOKE reader navigation precondition: " + System.Text.Json.JsonSerializer.Serialize(new
        {
            mode = window.SessionHost.Config.WorkspaceMode, language = Texts.Language,
            theme = Application.Current!.RequestedThemeVariant?.ToString(), scale = window.RenderScaling,
            client = window.ClientSize.ToString(), navigation.IsVisible, navigation.IsEffectivelyVisible,
            navigation.IsMeasureValid, navigation.IsArrangeValid, localBounds = navigation.Bounds.ToString(),
            pad = pad.ToString(), surface = surface.ToString(),
            arrows = new[] { "ReaderPreviousPost", "ReaderNextPost", "ReaderPreviousThread", "ReaderNextThread" }
                .Select(name => new { name, bounds = Bounds(page.FindControl<Button>(name)!, window).ToString() }).ToArray()
        }));
        Require(page.FindControl<DockPanel>("ReaderStatusLine")!.IsEffectivelyVisible,
            "The posts tab lost its reader status line.");
        // NAVBAR-01: a 40 dip high capsule, at most 320 dip wide, inset at the lower right just inside the viewport.
        // One device pixel of tolerance for the border's layout rounding.
        double devicePixelDip = 1 / window.RenderScaling;
        Require(navigation.IsEffectivelyVisible && Math.Abs(pad.Height - ReaderNavigationLayout.BarHeight) <= devicePixelDip + 1e-6
            && pad.Width <= ReaderNavigationLayout.BarMaxWidth + devicePixelDip && pad.Width >= 100,
            "NAVBAR-01: the reader navigation is no longer a compact visible bar of 40 dip height and at most 320 dip width: " + pad);
        Require(pad.Right <= surface.Right - 20 && Math.Abs(pad.Bottom - (surface.Bottom - 16)) <= 1 && pad.Top >= surface.Top,
            "NAVBAR-01: the reader navigation is not inset at the lower right of the surface: " + pad + " in " + surface);
        CheckBarGeometry(window, page, pad, surface);
        ActionToolBar toolbar = page.FindControl<ActionToolBar>("ReaderToolbar")!;
        CheckToolbarGeometry(window, page, toolbar);
        ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
        ScrollViewer scroll = posts.GetVisualDescendants().OfType<ScrollViewer>().First();
        Require(scroll.Viewport.Height >= 100, "Navigation reduced the small-window reader viewport below 100 DIP.");
        Rect postBounds = Bounds(posts, window);
        Rect postArea = Bounds((Control)posts.Parent!, window);
        Require(posts.Margin.Bottom == 0 && Math.Abs(postBounds.Bottom - postArea.Bottom) <= 1,
            "Reader navigation still subtracts a full-width bottom lane from the thread viewport.");
        Require(posts.ItemsPanelRoot is VirtualizingPanel,
            "Overlay navigation disabled post virtualization.");
        Require(posts.Margin == default && Math.Abs(postBounds.Right - Bounds(page.FindControl<Grid>("ReaderContentSurface")!, window).Right) <= 1
            && postBounds.Intersect(pad).Height > 0 && postBounds.Intersect(pad).Width > 0,
            "Navigation is not an overlay inside the full-width, full-height thread viewport.");
        Console.WriteLine($"SMOKE reader navigation geometry: mode={window.SessionHost.Config.WorkspaceMode}; language={Texts.Language}; theme={Application.Current!.RequestedThemeVariant}; client={window.ClientSize}; scale={window.RenderScaling}; toolbar={toolbar.Bounds.Height}; viewport={scroll.Viewport}; posts={postBounds}; pad={pad}; reservation={posts.Margin}.");
        foreach (ScrollBar bar in posts.GetVisualDescendants().OfType<ScrollBar>()
            .Where(bar => bar.IsEffectivelyVisible && bar.Orientation == Orientation.Vertical && bar.Bounds.Width > 0))
            Require(Separated(Bounds(bar, window), pad, 4),
                "Reader navigation crowds or covers the vertical scrollbar.");
        foreach (var command in new[] { (Name: "ReaderPreviousThread", Id: "reader.previous-thread"),
            (Name: "ReaderNextThread", Id: "reader.next-thread"), (Name: "ReaderPreviousPost", Id: "reader.previous-post"),
            (Name: "ReaderNextPost", Id: "reader.next-post") })
        {
            Button button = page.FindControl<Button>(command.Name)!;
            Require(button.IsEffectivelyVisible && !button.Focusable && !button.IsTabStop && Bounds(button, window).Width >= 32
                && Bounds(button, window).Height >= 32
                && AutomationProperties.GetName(button) == CommandCatalog.Label(command.Id)
                && ToolTip.GetTip(button) as string == CommandBindings.Tooltip(command.Id),
                command.Name + " lost its stable visible button or localized command semantics.");
        }
    }

    private static async Task CheckSecondaryNavigationAsync(MainWindow window, ArchivePage page)
    {
        WrapPanel navigation = page.FindControl<WrapPanel>("ReaderNavigation")!;
        // Media loading can outlast Auto's idle delay on a busy runner. These are
        // shown-overlay geometry checks, just like CheckGeometry: reveal before
        // measuring or asserting visibility, not only before the later hit test.
        page.ShowReaderNavigation();
        window.UpdateLayout(); window.UpdateLayout();
        TabControl tabs = page.FindControl<TabControl>("ArchiveContentTabs")!;
        // The References tab exists only while captured replies are listed; with none it is not there to be chosen.
        Require(!page.FindControl<TabItem>("ArchiveReferencesTab")!.IsVisible || page.FindControl<ListBox>("ArchiveReferences")!.ItemCount > 0,
            "The References tab is shown without any reference.");
        bool savedMedia = tabs.SelectedIndex == 1;
        Control reservedContent = savedMedia ? page.FindControl<Grid>("ArchiveMediaSurface")! : page.FindControl<ListBox>("ArchiveReferences")!;
        Rect content = Bounds(reservedContent, window);
        DockPanel status = page.FindControl<DockPanel>("ReaderStatusLine")!;
        Control tabContent = page.FindControl<Control>("ReaderTabContent")!;
        Require(!status.IsVisible && !status.IsEffectivelyVisible
            && page.FindControl<TextBlock>("ArchiveReaderStatus")!.IsEffectivelyVisible,
            "A secondary tab must show inline capture metadata and hide the posts-only notices.");
        Console.WriteLine("SMOKE reader navigation secondary: " + System.Text.Json.JsonSerializer.Serialize(new
        {
            tab = tabs.SelectedIndex, language = Texts.Language, theme = window.ActualThemeVariant.ToString(),
            scale = window.RenderScaling, client = window.ClientSize.ToString(), pad = navigation.IsEffectivelyVisible ? Bounds(navigation, window).ToString() : null,
            contentName = reservedContent.Name, content = content.ToString(),
            reservation = reservedContent.Margin.ToString(), navigation.IsEffectivelyVisible,
            statusVisible = status.IsVisible, statusEffectivelyVisible = status.IsEffectivelyVisible
        }));
        Require(reservedContent.Margin == default && Math.Abs(content.Right - Bounds(tabContent, window).Right) <= 24,
            "Secondary-tab content does not use the full width: " + content + " in " + Bounds(tabContent, window));
        if (savedMedia)
        {
            Require(!navigation.IsVisible && !navigation.IsEffectivelyVisible && !navigation.IsHitTestVisible,
                "Reader navigation covers Saved media.");
            return;
        }
        Rect pad = Bounds(navigation, window);
        Require(navigation.IsEffectivelyVisible && Contains(Bounds(page.FindControl<Grid>("ReaderContentSurface")!, window), pad),
            "Reader navigation disappeared or is clipped on the References tab.");
        Require(pad.Right <= content.Right && pad.Left >= content.Left && pad.Bottom <= content.Bottom + 1,
            "The bar does not float over its secondary-tab content: " + pad + " over " + content);
        // NAVBAR-05: the whole capsule takes the pointer. A point on a counter (full form) or in the gap beside the separator (every form)
        // hits the bar, not the content below it; a click in a gap would otherwise reach a post.
        page.ShowReaderNavigation();
        // Showing the auto-hidden bar invalidates the overlay layout. Re-measure before deriving
        // the probe point; otherwise the first InputHitTest can settle the bar and the second
        // query tests the stale pre-layout coordinate.
        window.UpdateLayout();
        pad = Bounds(navigation, window);
        Rect separator = Bounds(page.FindControl<Border>("ReaderNavigationSeparator")!, window);
        Point gap = new(separator.Center.X, pad.Top + 5);
        // The window hit-tests the renderer's scene, which takes the bar's shown state (opacity, hit-test visibility) only with its next frame:
        // the point is asked again until a frame has passed (as the export-dialog hit check above does), and fails with what it hit.
        await RequireHitAsync(window, gap, navigation, () => "NAVBAR-05: a click beside the separator inside the capsule passed through to the content: " + gap + " in " + pad);
        foreach (string counterName in new[] { "ReaderThreadPosition", "ReaderPostPosition" })
        {
            TextBlock counter = page.FindControl<TextBlock>(counterName)!;
            if (!counter.IsEffectivelyVisible) continue;
            await RequireHitAsync(window, Bounds(counter, window).Center, navigation, () => "NAVBAR-05: a click on the counter " + counterName + " passed through to the content.");
        }
        Button next = page.FindControl<Button>("ReaderNextPost")!;
        await RequireHitAsync(window, Bounds(next, window).Center, next, () => "A bar button is not hit-testable.");
        if (tabs.SelectedIndex == 2)
            foreach (string name in new[] { "ArchiveReferencesTitle", "PreviousReferences", "ArchiveReferencesPage", "NextReferences" })
            {
                Control control = page.FindControl<Control>(name)!;
                if (!control.IsEffectivelyVisible || control.Bounds.Width == 0 || control.Bounds.Height == 0) continue;
                Rect box = Bounds(control, window);
                Require(Contains(Bounds(tabContent, window), box) && Separated(box, pad, 4),
                    name + " is clipped or crowded by the reader navigation.");
            }
    }

    private static async Task RequireHitAsync(MainWindow window, Point point, Visual owner, Func<string> failure)
    {
        Visual? hit = null;
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            window.UpdateLayout();
            hit = window.InputHitTest(point) as Visual;
            if (hit != null && hit.GetSelfAndVisualAncestors().Contains(owner)) return;
            if (DateTime.UtcNow >= deadline) break;
            await Task.Delay(50);
        }
        throw new InvalidOperationException(failure() + "; hit " + (hit == null ? "nothing"
            : string.Join(" < ", hit.GetSelfAndVisualAncestors().Take(6).Select(node => node.GetType().Name + (node is Control { Name: { Length: > 0 } name } ? "#" + name : ""))))
            + $"; owner opacity {owner.Opacity}, hit-test visible {(owner as InputElement)?.IsHitTestVisible}");
    }

    private static bool Separated(Rect first, Rect second, double gap) => first.Right + gap <= second.Left
        || first.Bottom + gap <= second.Top || second.Right + gap <= first.Left || second.Bottom + gap <= first.Top;

    private static void CheckSecondaryMediaGeometry(MainWindow window, ArchivePage page, bool tiles)
    {
        Control list = tiles ? page.FindControl<ListBox>("ArchiveMediaTiles")! : page.FindControl<DataGrid>("ArchiveMediaGrid")!;
        Control viewport = tiles
            ? list.GetVisualDescendants().OfType<ScrollContentPresenter>().First()
            : list.GetVisualDescendants().OfType<DataGridRowsPresenter>().First();
        Rect viewportBox = Bounds(viewport, window), listBox = Bounds(list, window);
        Rect tabBox = Bounds(page.FindControl<Control>("ReaderTabContent")!, window);
        Rect visibleViewport = viewportBox.Intersect(listBox).Intersect(tabBox).Intersect(new Rect(default(Point), window.ClientSize));
        var items = list.GetVisualDescendants().OfType<Control>()
            .Where(control => (tiles ? control is ArchiveMediaTileView : control is DataGridRow)
                && control.IsEffectivelyVisible && control.DataContext is ArchiveAssetRow)
            .Select(control => Bounds(control, window).Intersect(visibleViewport)).ToArray();
        string[] controlNames = { "ArchiveMediaLayoutTiles", "ArchiveMediaLayoutTable", "ArchiveMediaColumnsButton",
            "ArchiveFavoritesFilter", "ArchiveRatingFilter", "ArchiveMediaSort", "ArchiveVersionScope",
            "ArchiveEditRatingButton", "ArchiveMediaSelectionClear" };
        // A control the bar moved under "More" is detached while the popup is closed (and keeps a stale IsEffectivelyVisible); only
        // the controls on the bar take part in the viewport geometry, the others are checked as "on the bar or under More" below.
        var controls = controlNames.Select(name => page.FindControl<Control>(name))
            .Where(SmokeVisualTree.IsAttachedAndEffectivelyVisible)
            .OfType<Control>()
            .Select(control => (Control: control, Box: Bounds(control, window))).ToArray();
        Console.WriteLine("SMOKE reader navigation media viewport: " + System.Text.Json.JsonSerializer.Serialize(new
        {
            tiles, language = Texts.Language, theme = window.ActualThemeVariant.ToString(), scale = window.RenderScaling,
            client = window.ClientSize.ToString(), viewport = viewportBox.ToString(), visibleViewport = visibleViewport.ToString(),
            list = listBox.ToString(), items = items.Select(box => box.ToString()).ToArray(),
            controls = controls.Select(item => new { name = item.Control.Name, bounds = item.Box.ToString() }).ToArray()
        }));
        Require(list.IsEffectivelyVisible && ClippedSizeAtLeast(visibleViewport.Height, 100)
            && ClippedSizeAtLeast(visibleViewport.Width, 100),
            "Reader navigation/filter layout leaves less than 100 DIP of usable media viewport.");
        Require(items.Any(box => ClippedSizeAtLeast(box.Width, 100)
            && ClippedSizeAtLeast(box.Height, tiles ? 100 : 20)),
            "The media viewport has no usable visible asset tile or table row.");
        foreach (var item in controls)
        {
            Require(item.Box.Width > 0 && item.Box.Height > 0 && Contains(tabBox, item.Box),
                item.Control.Name + " is clipped on the small reader media tab.");
            Rect overlap = item.Box.Intersect(visibleViewport);
            Require(overlap.Width <= 1 || overlap.Height <= 1, item.Control.Name + " overlaps the media viewport.");
        }
        Grid selection = page.FindControl<Grid>("ArchiveMediaSelectionStrip")!;
        Require(selection.IsVisible == (page.SelectedMediaRows().Count > 0),
            "The small reader's selection row disagrees with the saved media selection.");
        if (selection.IsVisible)
        {
            Require(ReaderWorkViewChecks.OnBarOrUnderMore(page, "ArchiveEditRatingButton"),
                "The small reader selection lost Rate and tag.");
            ReaderWorkViewChecks.RequireOverflowFollowsPolicy(page, page.FindControl<ActionToolBar>("ReaderMediaActions")!,
                () => "ReaderMediaActions on the small media tab");
        }
        ReaderWorkViewChecks.RequireOverflowFollowsPolicy(page, page.FindControl<ActionToolBar>("ReaderMediaTools")!,
            () => "ReaderMediaTools on the small media tab");
        for (int first = 0; first < controls.Length; first++)
            for (int second = first + 1; second < controls.Length; second++)
            {
                Rect overlap = controls[first].Box.Intersect(controls[second].Box);
                Require(overlap.Width <= 1 || overlap.Height <= 1, "Small reader media controls overlap.");
            }
    }

    // Reader07: Rect.Intersect changed an exact 100-DIP viewport to
    // 99.99999999999994 DIP. Item intersections use the same subtraction.
    private static bool ClippedSizeAtLeast(double actual, double minimum) => actual >= minimum - GeometryEpsilonDip;

    private static void CheckToolbarGeometry(MainWindow window, ArchivePage page, ActionToolBar toolbar)
    {
        Rect area = Bounds(toolbar, window);
        Rect client = new(default(Point), window.ClientSize);
        Panel direct = toolbar.DirectHost ?? throw new InvalidOperationException("Reader toolbar has no direct action host.");
        Panel? overflowHost = toolbar.OverflowHost;
        var actions = direct.Children.Where(action => action.IsEffectivelyVisible)
            .Select(action => (Control: action, Box: Bounds(action, window)))
            .OrderBy(item => item.Box.Left).ToArray();
        ToggleButton? more = toolbar.More is { IsEffectivelyVisible: true } visibleMore ? visibleMore : null;
        Rect? moreBox = more == null ? null : Bounds(more, window);
        string[] overflowed = overflowHost?.Children.OfType<Control>().Where(item => item.IsVisible).Select(item => item.Name ?? "").ToArray() ?? [];
        string Describe() => "client width " + window.ClientSize.Width + ", toolbar width " + area.Width.ToString("0.#") + "; direct "
            + string.Join(", ", actions.Select(item => $"{item.Control.Name} {item.Box} (group {ActionToolBar.GetGroup(item.Control)}, end {ActionToolBar.IsEnd(item.Control)})"))
            + $"; More {moreBox}; overflow " + string.Join(", ", overflowed) + ".";
        Require(actions.Length > 0, "Reader toolbar has no visible actions.");
        foreach (var item in actions)
        {
            Rect box = item.Box;
            Require(box.Width > 0 && Math.Abs(box.Height - 32) <= 1 && Math.Abs(box.Top - actions[0].Box.Top) <= 1
                && Contains(area, box) && Contains(client, box),
                item.Control.Name + " is clipped, wraps or is no longer a compact toolbar action: " + Describe());
            if (item.Control is Button { Content: Control content })
                Require(Contains(box, Bounds(content, window)), item.Control.Name + " clips its visible icon or label.");
        }
        for (int index = 1; index < actions.Length; index++)
        {
            var previous = actions[index - 1];
            var current = actions[index];
            int previousGroup = ActionToolBar.GetGroup(previous.Control);
            int group = ActionToolBar.GetGroup(current.Control);
            double expectedGap = previousGroup == group ? ActionToolBarPanel.ItemGap : ActionToolBarPanel.GroupGap;
            double gap = current.Box.Left - previous.Box.Right;
            // Right panel slots join the end run even without the explicit End property.
            // More occupies its own slot directly after the leading actions.
            bool startsEndRun = ActionToolBar.IsEnd(current.Control) && !ActionToolBar.IsEnd(previous.Control);
            if (startsEndRun && moreBox is Rect menu)
            {
                Require(Contains(area, menu) && Math.Abs(menu.Left - previous.Box.Right - ActionToolBarPanel.ItemGap) <= 1,
                    "More is misplaced between the reader action groups: " + Describe());
                gap = current.Box.Left - menu.Right - more!.Margin.Right;
            }
            Require(startsEndRun ? gap >= expectedGap - 1 : Math.Abs(gap - expectedGap) <= 1,
                "Visible reader toolbar actions lost their measured horizontal spacing: " + Describe());
        }
        Require(Math.Abs(area.Height - 32) <= 1, "Reader toolbar reserves unexplained vertical space: " + Describe());
        ReaderToolbarChecks.CheckRightEdge(page, Describe());
        // WV3: the work view decides what sits under More, and the width moves the tail of the policy's keep-visible order
        // (WorkViewPolicy.ReaderToolbarKeepVisibleOrder) first; Required actions (way back, star, state returns) never move.
        ReaderWorkViewChecks.RequireOverflowFollowsPolicy(page, toolbar, Describe);
        Require(overflowed.Length == 0 || toolbar.More?.IsEffectivelyVisible == true, "Overflowed reader actions are unreachable without More: " + Describe());
        for (int first = 0; first < actions.Length; first++)
            for (int second = first + 1; second < actions.Length; second++)
            {
                Rect overlap = actions[first].Box.Intersect(actions[second].Box);
                Require(overlap.Width <= 1 || overlap.Height <= 1, "Reader toolbar actions overlap.");
            }
        Button history = page.FindControl<Button>("ArchiveHistoryBack")!;
        string expected = CommandCatalog.Label("reader.history-back");
        bool historyInMore = overflowed.Contains(history.Name);
        // History uses an icon on the bar and retains its full action label under More.
        TextBlock? label = history.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(text => text.Text == expected);
        Require(history.IsVisible && history.IsEffectivelyEnabled
            && (historyInMore ? label != null && overflowHost!.Children.Contains(history)
                : history.Content is IconLabel face && face.IconSlot.IsEffectivelyVisible
                    && face.IconSlot.Bounds.Width > 0 && Contains(Bounds(history, window), Bounds(face.IconSlot, window)))
            && AutomationProperties.GetName(history) == expected
            && ToolTip.GetTip(history) as string == CommandBindings.Tooltip("reader.history-back"),
            "Reader history lacks its visible icon or overflow label, or its accessible command name.");
        Console.WriteLine("SMOKE reader navigation toolbar: " + System.Text.Json.JsonSerializer.Serialize(new
        {
            mode = window.SessionHost.Config.WorkspaceMode, language = Texts.Language,
            theme = Application.Current!.RequestedThemeVariant?.ToString(), client = window.ClientSize.ToString(),
            scale = window.RenderScaling, bounds = area.ToString(), overflow = overflowed,
            buttons = actions.Select(item => new { name = item.Control.Name, bounds = item.Box.ToString() }).ToArray(),
            historyLabel = label?.Text, historyInMore
        }));
    }

    private static bool Contains(Rect outer, Rect inner) => inner.Left >= outer.Left - 1
        && inner.Top >= outer.Top - 1 && inner.Right <= outer.Right + 1 && inner.Bottom <= outer.Bottom + 1;

    // NAVBAR-02 and NAVBAR-03: the four arrows in one row from left to right (previous thread, next thread, previous post, next post)
    // on one centre line inside the bar, each at least 32 x 32; the counters sit between their arrows only in the full form, the full form
    // applies from 700 dip of reader surface and when the position is shown, and nothing in it is clipped.
    private static void CheckBarGeometry(MainWindow window, ArchivePage page, Rect pad, Rect surface)
    {
        Rect[] arrows = new[] { "ReaderPreviousThread", "ReaderNextThread", "ReaderPreviousPost", "ReaderNextPost" }
            .Select(name => Bounds(page.FindControl<Button>(name)!, window)).ToArray();
        Require(arrows[0].Center.X < arrows[1].Center.X && arrows[1].Center.X < arrows[2].Center.X && arrows[2].Center.X < arrows[3].Center.X
            && arrows.All(arrow => Math.Abs(arrow.Center.Y - pad.Center.Y) <= 1),
            "NAVBAR-02: the reader arrows are not one row (previous thread, next thread, previous post, next post) on the bar's centre line: " + string.Join(" ", arrows));
        foreach (Rect arrow in arrows)
            Require(arrow.Width >= 32 - 1e-6 && arrow.Height >= 32 - 1e-6 && arrow.Left >= pad.Left && arrow.Top >= pad.Top
                && arrow.Right <= pad.Right && arrow.Bottom <= pad.Bottom,
                "NAVBAR-02: a reader arrow is smaller than 32 x 32 dip or lies outside the navigation bar: " + arrow + " in " + pad);
        double devicePixelDip = 1 / window.RenderScaling;
        TextBlock threadCounter = page.FindControl<TextBlock>("ReaderThreadPosition")!, postCounter = page.FindControl<TextBlock>("ReaderPostPosition")!;
        bool showPosition = page.ReaderNavigationShowPosition;
        bool expectCompact = ReaderNavigationLayout.IsCompact(surface.Width, showPosition);
        Require(threadCounter.IsEffectivelyVisible == !expectCompact && postCounter.IsEffectivelyVisible == !expectCompact,
            "NAVBAR-03: the counters are " + (threadCounter.IsEffectivelyVisible ? "shown" : "hidden") + " at a reader surface of " + surface.Width
            + " dip (compact below " + ReaderNavigationLayout.CompactBelowSurfaceWidth + " dip or without position: " + expectCompact + ").");
        if (expectCompact)
        {
            // Four 32 dip arrows, the separator and the frame: 157 dip.
            Require(Math.Abs(pad.Width - 157) <= 2 + devicePixelDip, "NAVBAR-03: the compact bar is not 157 dip wide: " + pad.Width);
            Require(arrows[0].Right + 2 <= arrows[1].Left + 1 && arrows[2].Right + 2 <= arrows[3].Left + 1,
                "NAVBAR-03: the two arrows of a compact group lost their 2 dip gap.");
        }
        else
        {
            Rect thread = Bounds(threadCounter, window), post = Bounds(postCounter, window);
            Require(arrows[0].Right <= thread.Left + 1 && thread.Right <= arrows[1].Left + 1 && arrows[2].Right <= post.Left + 1 && post.Right <= arrows[3].Left + 1,
                "NAVBAR-03: a counter does not sit between its two arrows.");
            foreach (TextBlock counter in new[] { threadCounter, postCounter })
            {
                Rect box = Bounds(counter, window);
                Require(box.Width >= ReaderNavigationLayout.CounterMinWidth - 1e-6 && !string.IsNullOrEmpty(counter.Text)
                    && counter.DesiredSize.Width - counter.Margin.Left - counter.Margin.Right <= counter.Bounds.Width + 1 && Contains(pad, box),
                    "NAVBAR-03: the counter " + counter.Name + " is clipped or narrower than 56 dip: " + box + " text '" + counter.Text + "'.");
            }
        }
        Console.WriteLine("SMOKE NAVBAR-01/02/03 bar: " + System.Text.Json.JsonSerializer.Serialize(new
        {
            language = Texts.Language, theme = Application.Current!.RequestedThemeVariant?.ToString(), surface = surface.Width, compact = expectCompact,
            bar = pad.ToString(), arrows = arrows.Select(arrow => arrow.ToString()).ToArray(),
            counters = new[] { threadCounter.Text, postCounter.Text }
        }));
    }

    private static Rect Bounds(Control control, Visual root) => new(control.TranslatePoint(default, root)
        ?? throw new InvalidOperationException(control.Name + " is detached."), control.Bounds.Size);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
