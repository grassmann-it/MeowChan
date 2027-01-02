using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan.DesktopSmoke;

internal static class ShellPresentationChecks
{
    internal static async Task CheckFullscreenFooterAsync(MainWindow window)
    {
        WindowState origin = window.WindowState;
        ComboBox mode = window.FindControl<ComboBox>("WorkspaceModeComboBox")!;
        Border titleFrame = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
        Thickness originalPadding = titleFrame.Padding;
        RequireFooter(window, visible: true);
        Require(mode.Focus(), "The work-view chooser could not take focus in windowed mode.");
        Press(mode, Key.F11);
        await WaitForSettledGeometryAsync(window, () => IsNativeFullscreen(window), "fullscreen footer");
        RequireFooter(window, visible: false);
        Require(!mode.Focus(), "The hidden work-view chooser could still take focus.");
        if (Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1"
            || Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_NATIVE_ALLOWED") == "1")
        {
            using MediaNativeInput native = new(window);
            await CheckFullscreenHeaderNativeAsync(window, native);
        }
        Control? focused = window.FocusManager?.GetFocusedElement() as Control;
        Require(focused is { IsEffectivelyVisible: true }, "Entering fullscreen left no visible focus target.");
        Press(focused!, Key.Escape);
        await WaitForSettledGeometryAsync(window, () => window.WindowState == origin, "windowed footer");
        Require(titleFrame.Padding == originalPadding
            && window.FindControl<Panel>("WorkspaceTitleBarHost")!.Height == WorkspaceMetrics.TitleBarHeight,
            "The title bar kept its fullscreen inset in windowed mode.");
        RequireFooter(window, visible: true);
        Require(mode.Focus(), "The restored work-view chooser could not take focus.");
        if (Environment.GetEnvironmentVariable("MEOWCHAN_SHELL_BOORU_SETTINGS") == "1")
            await CheckBooruSettingsAsync(window);
    }

    private static async Task CheckFullscreenHeaderNativeAsync(MainWindow window, MediaNativeInput native)
    {
        await Program.WaitUntilAsync(native.OwnerHasInputFocus);
        bool mac = OperatingSystem.IsMacOS();
        Grid pages = window.FindControl<Grid>("WorkspacePages")!;
        Border frame = window.FindControl<Border>("WorkspaceTitleBarFrame")!;
        Border strip = window.FindControl<Border>("MediaFocusHeaderStrip")!;
        Point pagePoint = new(120, 110);
        await native.MoveAsync(pages, pagePoint, requireHitTest: false);
        await Program.WaitUntilAsync(() => !frame.IsVisible && Arranged(strip));
        Rect pageBounds = pages.Bounds;
        Control? contentFocus = window.FocusManager?.GetFocusedElement() as Control;
        Task Move(Control target, Point? point = null, bool requireHitTest = true) => mac
            ? native.MoveInMacFullscreenAsync(target, point, requireHitTest)
            : native.MoveAsync(target, point, requireHitTest: requireHitTest);

        List<bool> visibility = [];
        void Observe(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty) visibility.Add(frame.IsVisible);
        }
        frame.PropertyChanged += Observe;
        try
        {
            // Approach from the client and exercise the strip inside Cocoa's fullscreen menu-bar edge.
            await Move(strip, new Point(strip.Bounds.Width / 2, mac ? 3 : 0));
            await Program.WaitUntilAsync(() => Arranged(frame));
            foreach (string name in new[] { "BrandAboutButton", "WorkspaceMenuItem", "FullscreenButton" })
            {
                Control target = window.FindControl<Control>(name)!;
                // The frame can be arranged one compositor turn before the
                // owner starts hit-testing its newly revealed controls.
                await Program.WaitUntilAsync(() => native.OwnerHasInputFocus() && TopLevel.GetTopLevel(target) == window
                    && MediaInteractionSmokeHelpers.IsPointerTargetReady(target), State);
                Point point = new Rect(target.Bounds.Size).Center;
                if (mac)
                {
                    var screen = window.Screens.ScreenFromWindow(window)
                        ?? throw new InvalidOperationException("The fullscreen window has no screen.");
                    int menuPixels = Math.Max(0, screen.WorkingArea.Y - screen.Bounds.Y);
                    double inset = menuPixels > 0 ? menuPixels / screen.Scaling + WorkspaceMetrics.TitleBarHeight : 0;
                    Require(frame.Padding.Top == inset
                        && window.FindControl<Panel>("WorkspaceTitleBarHost")!.Height == WorkspaceMetrics.TitleBarHeight + inset
                        && target.PointToScreen(default).Y >= screen.Bounds.Y + Math.Round(inset * screen.Scaling),
                        $"The fullscreen {name} must clear the macOS menu and caption ({inset} DIP). {State()}");
                }
                Point expected = window.PointToClient(target.PointToScreen(point));
                double pixel = 1 / window.RenderScaling;
                bool received = false;
                string? source = null;
                string? capture = null;
                void ObserveMove(object? _, PointerEventArgs e)
                {
                    if (e.Pointer.Type != PointerType.Mouse) return;
                    source = (e.Source as Control)?.Name ?? e.Source?.GetType().Name;
                    capture = (e.Pointer.Captured as Control)?.Name ?? e.Pointer.Captured?.GetType().Name;
                    Point actual = e.GetPosition(window);
                    received |= Math.Abs(actual.X - expected.X) <= pixel && Math.Abs(actual.Y - expected.Y) <= pixel
                        && e.Source is Visual hit && (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit));
                }
                window.AddHandler(InputElement.PointerMovedEvent, ObserveMove, RoutingStrategies.Tunnel, handledEventsToo: true);
                try { await Move(target, point); }
                finally { window.RemoveHandler(InputElement.PointerMovedEvent, ObserveMove); }
                Require(received && target.IsPointerOver,
                    $"The fullscreen header did not receive native hover on {name}. {State()} source={source}; capture={capture}.");

                // Leaving the top edge retracts Cocoa's menu bar. During that
                // transition Quartz and the client can disagree about Y even
                // though the previous button received the exact native move.
                if (mac && name == "BrandAboutButton")
                    await WaitForSettledGeometryAsync(window, () => IsNativeFullscreen(window)
                        && native.OwnerHasInputFocus() && Arranged(frame) && frame.IsPointerOver
                        && target.PointToScreen(point) == window.PointToScreen(expected),
                        "fullscreen header after leaving the menu edge");

                string State() => $"active={native.OwnerHasInputFocus()}; frame={frame.IsVisible}; "
                    + System.Text.Json.JsonSerializer.Serialize(MediaInteractionSmokeHelpers.DescribeTarget(target));
            }
            await Task.Delay(window.SessionHost.Config.FullscreenHeaderHideDelayMs + 50);
            Require(visibility.SequenceEqual(new[] { true }) && pages.Bounds == pageBounds,
                "The fullscreen header oscillated under the pointer or moved the page.");
            var departure = System.Diagnostics.Stopwatch.StartNew();
            await Move(pages, pagePoint, requireHitTest: false);
            await Program.WaitUntilAsync(() => !frame.IsVisible && Arranged(strip));
            Require(visibility.SequenceEqual(new[] { true, false })
                && departure.ElapsedMilliseconds >= window.SessionHost.Config.FullscreenHeaderHideDelayMs - 20,
                "The fullscreen header did not hide once after its configured delay.");
        }
        finally { frame.PropertyChanged -= Observe; }

        if (mac)
        {
            Require(contentFocus is { IsEffectivelyVisible: true }
                && ReferenceEquals(window.FocusManager?.GetFocusedElement(), contentFocus),
                "Native fullscreen hover did not preserve content focus.");
            Control about = window.FindControl<Control>("BrandAboutButton")!;
            Press(contentFocus!, Key.F10);
            Require(about.IsFocused && frame.IsVisible, "F10 did not move focus into the fullscreen header.");
            Press(about, Key.F10);
            Require(contentFocus!.IsFocused, "F10 did not restore focus from the fullscreen header.");
            await Program.WaitUntilAsync(() => !frame.IsVisible && Arranged(strip));
            Require(pages.Bounds == pageBounds, "The fullscreen header changed page geometry during the focus round trip.");
        }
    }

    internal static async Task CheckBooruSettingsAsync(MainWindow owner)
    {
        string runnerProfile = owner.SessionHost.ProfileDirectory;
        Require(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1"
            && runnerProfile == Environment.GetEnvironmentVariable("MEOWCHAN_PROFILE"),
            "The Booru Settings probe requires the private Xvfb smoke runner and its temporary profile.");
        string profile = Path.Combine(runnerProfile, "p7-booru-settings");
        await ReviewFixtureData.GenerateAsync(profile, 100, seed: 20261117);
        Config config = Config.LoadConfig(profile);
        config.FirstRunSetupVersion = 1;
        config.Theme = "Light";
        config.StatsHeaderGraph = IoStatsDisplay.HeaderGraphNetworkAndDisk;
        config.SaveConfig(profile);

        await using DesktopSessionHost session = new(profile, []);
        await using MainWindow shell = new(session) { Width = 1440, Height = 850 };
        shell.Show(owner);
        await shell.StartupTimingRestoreTask;
        Require(shell.SessionHost.State == DesktopSessionState.Ready && shell.ActualThemeVariant == ThemeVariant.Light,
            "The 100-media shell fixture did not restore in Light mode.");
        await SmokeNavigation.GoToAsync(shell, MainWindow.WorkspacePage.Media);
        await Program.WaitUntilAsync(() => shell.MediaPageForTests?.Snapshot is { Complete: true, Entries.Count: 100 });
        await using WorkViewBooruChecks booru = new(shell);
        await booru.InitializeAsync();
        await WorkViewBooruChecks.EnterAsync(shell);
        await booru.MaterializeAsync();

        using MediaNativeInput native = new(shell);
        ContentControl booruHost = shell.FindControl<ContentControl>("BooruPageHost")!;
        ContentControl settingsHost = shell.FindControl<ContentControl>("SettingsPageHost")!;
        TextBox search = booruHost.GetVisualDescendants().OfType<TextBox>().Single(input => input.Name == BooruWorkbenchView.InputName);
        Button footer = shell.FindControl<Button>("SettingsNavigationButton")!;
        string settingsTitle = Texts.T("nav.settings") + " – MeowChan";
        await Program.WaitUntilAsync(() => native.OwnerHasInputFocus() && Arranged(search));
        Require(search.Focus() && search.IsFocused && shell.SelectedPage == MainWindow.WorkspacePage.Booru
            && !settingsHost.IsEffectivelyVisible, "The Settings chord must start in the active Booru search field.");

        WindowState origin = shell.WindowState;
        Press(search, Key.F11);
        await WaitForSettledGeometryAsync(shell, () => IsNativeFullscreen(shell), "Booru fullscreen header");
        await CheckFullscreenHeaderNativeAsync(shell, native);
        Press(search, Key.F11);
        await WaitForSettledGeometryAsync(shell, () => shell.WindowState == origin, "Booru windowed header");
        Require(search.Focus(), "The Booru search field could not retake focus after fullscreen.");

        int delivered = 0;
        int footerClicks = 0;
        void ObserveKey(object? _, KeyEventArgs e)
        {
            if (e.Key == Key.OemComma && e.KeyModifiers == KeyModifiers.Control && ReferenceEquals(e.Source, search)) delivered++;
        }
        void ObserveFooter(object? _, RoutedEventArgs e) => footerClicks++;
        shell.AddHandler(InputElement.KeyDownEvent, ObserveKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        footer.AddHandler(Button.ClickEvent, ObserveFooter, RoutingStrategies.Bubble, handledEventsToo: true);
        try
        {
            await native.ChordAsync(',', MediaNativeInput.ControlLeft);
            Require(delivered == 1 && footerClicks == 0, $"Expected one Ctrl+, from Booru, received {delivered} with {footerClicks} footer clicks.");
            await RequireSettingsAsync("shortcut", "SettingsInterfaceHeading", "WorkspaceModeInput");

            // Return to Booru for the separate control case and retain a Settings category without the workspace chooser.
            shell.SettingsEditor.SelectCategory("settings.downloads");
            await WorkViewBooruChecks.EnterAsync(shell);
            await Program.WaitUntilAsync(() => native.OwnerHasInputFocus() && Arranged(search) && !settingsHost.IsEffectivelyVisible);
            await native.ClickButtonAsync(footer);
            Require(delivered == 1 && footerClicks == 1, "The Settings footer control case did not deliver exactly one click.");
            await RequireSettingsAsync("footer", "SettingsDownloadsHeading", "SettingsSearchBox");
        }
        finally
        {
            shell.RemoveHandler(InputElement.KeyDownEvent, ObserveKey);
            footer.RemoveHandler(Button.ClickEvent, ObserveFooter);
        }
        await CheckChromeHitTargetsAsync(shell, native);

        async Task RequireSettingsAsync(string route, string headingName, string focusName)
        {
            string State() => $"route={route}, active={native.OwnerHasInputFocus()}, page={shell.SelectedPage}, title={shell.Title}, "
                + $"settings={settingsHost.IsEffectivelyVisible}, Booru input={search.IsEffectivelyVisible}, "
                + $"focus={(shell.FocusManager?.GetFocusedElement() as Control)?.Name}, key={delivered}, footer={footerClicks}";
            await Program.WaitUntilAsync(() => native.OwnerHasInputFocus()
                && shell.SelectedPage == MainWindow.WorkspacePage.Settings && shell.Title == settingsTitle
                && !booruHost.IsEffectivelyVisible && !search.IsEffectivelyVisible && Arranged(settingsHost)
                && settingsHost.Content is SettingsEditor editor && Arranged(editor)
                && editor.FindControl<TextBlock>(headingName) is { Text.Length: > 0 } heading && Arranged(heading)
                && shell.FocusManager?.GetFocusedElement() is Control focused && focused.Name == focusName
                && Arranged(focused) && editor.IsVisualAncestorOf(focused), State);
            Program.CaptureWindow(shell, $"smoke-p7-settings-{route}.png");
            Console.WriteLine("SMOKE P7 Settings " + State());
        }
    }

    private static bool Arranged(Control control) => control.IsEffectivelyVisible && control.IsArrangeValid
        && control.Bounds.Width > 0 && control.Bounds.Height > 0;

    private static async Task CheckChromeHitTargetsAsync(MainWindow shell, MediaNativeInput native)
    {
        Border navigation = shell.FindControl<Border>("WorkspaceNavigation")!;
        await RightClickAsync(navigation, new Point(6, navigation.Bounds.Height / 2));
        ContextMenu? footerMenu = navigation.ContextMenu;
        Require(footerMenu?.IsOpen == true, "The free footer area did not open the footer menu.");
        MenuItem icons = footerMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "footer.iconsOnly"));
        int previousPlan = shell.PageNavigationPlans;
        await native.ClickAsync(icons);
        await Program.WaitUntilAsync(() => shell.SessionHost.Config.FooterIconsOnly && shell.PageNavigationPlans > previousPlan
            && !footerMenu!.IsOpen && native.OwnerHasInputFocus());
        await WorkViewCaptures.ResizeAsync(shell, 1700, 850);
        await Dispatcher.UIThread.InvokeAsync(shell.UpdateLayout, DispatcherPriority.Background);

        Button media = shell.FindControl<Button>("MediaNavigationButton")!;
        ContextMenu child = new() { Items = { new MenuItem { Header = Texts.T("nav.media") } } };
        media.ContextMenu = child;
        try
        {
            await RightClickAsync(media);
            Require(child.IsOpen && navigation.ContextMenu?.IsOpen != true, "The Media tab did not open its own context menu.");
        }
        finally { child.Close(); media.ContextMenu = null; }
        await Program.WaitUntilAsync(native.OwnerHasInputFocus);
        await RightClickAsync(navigation, new Point(6, navigation.Bounds.Height / 2));
        Require(navigation.ContextMenu?.IsOpen == true, "The free footer area lost its menu after the icon toggle and resize.");
        navigation.ContextMenu!.Close();
        await Program.WaitUntilAsync(native.OwnerHasInputFocus);

        await RightClickAsync(shell.FindControl<Button>("TitleBarActiveDownloads")!);
        Require(shell.HeaderIoMenuHost?.OpenMenu?.IsOpen == true, "The Downloads badge did not open the title-bar menu.");
        shell.HeaderIoMenuHost!.Close();

        async Task RightClickAsync(Control target, Point? point = null)
        {
            Visual[] path = [];
            void Observe(object? _, PointerPressedEventArgs e)
            {
                if (e.GetCurrentPoint(shell).Properties.IsRightButtonPressed && e.Source is Visual source)
                    path = source.GetSelfAndVisualAncestors().ToArray();
            }
            shell.AddHandler(InputElement.PointerPressedEvent, Observe, RoutingStrategies.Tunnel, handledEventsToo: true);
            try { await native.RightClickAsync(target, point); }
            finally { shell.RemoveHandler(InputElement.PointerPressedEvent, Observe); }
            Visual? receiver = path.FirstOrDefault(visual => visual == target || visual is Button or ComboBox);
            string result = $"width={shell.ClientSize.Width}, target={target.Name}, path={string.Join(" > ", path.Select(visual => visual.Name ?? visual.GetType().Name))}";
            Console.WriteLine("SMOKE P7 right click " + result);
            Require(receiver == target, "Wrong native context-gesture receiver. " + result);
        }
    }

    internal static void RequireFooter(MainWindow window, bool visible)
    {
        Grid root = window.FindControl<Grid>("WorkspaceRoot")!;
        Grid band = window.FindControl<Grid>("WorkspaceBandGrid")!;
        Border navigation = window.FindControl<Border>("WorkspaceNavigation")!;
        Require(navigation.IsEffectivelyVisible == visible
            && band.Children.Count == 2 && band.ColumnDefinitions.Count == 2
            && root.RowDefinitions.Count == 3
            && (root.RowDefinitions[2].Height.Value > 0) == visible,
            $"Expected shell footer visibility {visible} on {window.SelectedPage} in {window.WindowState}.");
    }

    internal static async Task RunAsync(MainWindow window)
    {
        Size target = new(1000, 668);
        Size stale = new(850, 530);
        Size[] staleFrames = [stale];
        Require(MainWindow.ShouldRepairKnownMaximizedExitFrame(stale, target, staleFrames),
            "A known native exit frame was not marked for repair after unmaximize.");
        Require(!MainWindow.ShouldRepairKnownMaximizedExitFrame(target, target, staleFrames)
            && !MainWindow.ShouldRepairKnownMaximizedExitFrame(new Size(1280, 684), target, staleFrames)
            && !MainWindow.ShouldRepairKnownMaximizedExitFrame(new Size(640, 480), target, staleFrames),
            "Normal or later deliberate window sizes were marked as stale exit frames.");
        window.WindowState = WindowState.Normal;
        await Program.WaitUntilAsync(() => window.WindowState == WindowState.Normal);
        Avalonia.Platform.Screen screen = window.Screens.ScreenFromWindow(window)
            ?? throw new InvalidOperationException("Fullscreen resize probe has no native screen.");
        Size currentClient = window.ClientSize;
        Size currentFrame = window.FrameSize ?? currentClient;
        Size desired = new(1000, 700);
        PixelRect reservedArea = new(screen.WorkingArea.X, screen.WorkingArea.Y,
            screen.WorkingArea.Width - (int)Math.Ceiling(17 * window.RenderScaling),
            screen.WorkingArea.Height - (int)Math.Ceiling(13 * window.RenderScaling));
        WindowStartupFit baseline = WindowStartupGeometry.Fit(desired,
            new Size(desired.Width + Math.Max(0, currentFrame.Width - currentClient.Width),
                desired.Height + Math.Max(0, currentFrame.Height - currentClient.Height)),
            new Size(window.MinWidth, window.MinHeight), reservedArea, window.RenderScaling, window.Position,
            WindowStartupGeometry.NormalFrameInsetPixels);
        window.Width = baseline.Client.Width; window.Height = baseline.Client.Height;
        window.Position = baseline.Position;
        await WaitForSettledGeometryAsync(window, () => window.WindowState == WindowState.Normal
            && Math.Abs(window.ClientSize.Width - baseline.Client.Width) <= 2
            && Math.Abs(window.ClientSize.Height - baseline.Client.Height) <= 2
            && window.FrameSize is Size frame
            && (frame.Width + 17) * window.RenderScaling <= screen.WorkingArea.Width + 1
            && (frame.Height + 13) * window.RenderScaling <= screen.WorkingArea.Height + 1,
            "normal baseline settled");
        Size size = window.ClientSize;
        TraceGeometry(window, "normal baseline");
        PixelPoint position = window.Position;
        window.FindControl<Button>("FullscreenButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForSettledGeometryAsync(window, () => IsNativeFullscreen(window), "native fullscreen");
        RequireFooter(window, visible: false);
        Size[] observedEntryFrames = OperatingSystem.IsMacOS()
            ? FullscreenField<List<Size>>(window, "_fullscreenExitStaleNativeClients").ToArray() : [];
        if (OperatingSystem.IsMacOS())
            Require(observedEntryFrames.Length > 0, "Native fullscreen entry produced no recorded resize observations.");
        await MacScreenCapture.TryCaptureAsync("shell-fullscreen-on");
        Press(window, Key.F1);
        Require(MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(window) is { IsVisible: true }, "F1 did not open the shortcuts window over fullscreen.");
        Press(window, Key.Escape);
        await Program.WaitUntilAsync(() => MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(window) == null);
        Require(window.WindowState == WindowState.FullScreen, "Escape dismissed more than the topmost fullscreen help layer.");
        Press(window, Key.Escape);
        try
        {
            await Program.WaitUntilAsync(() => window.WindowState == WindowState.Normal && Math.Abs(window.ClientSize.Width - size.Width) <= 2);
        }
        catch { TraceGeometry(window, "normal restore failure"); throw; }
        TraceGeometry(window, "normal restored");
        if (OperatingSystem.IsMacOS())
            Console.WriteLine("SMOKE native fullscreen entry observations PASS: nonempty real-entry history; bounded FIFO eviction permitted; entry="
                + string.Join(";", observedEntryFrames) + "; after-exit="
                + string.Join(";", FullscreenField<List<Size>>(window, "_fullscreenExitStaleNativeClients")));

        Require(Math.Abs(window.ClientSize.Height - size.Height) <= 2 && Math.Abs(window.Position.X - position.X) <= 2
            && Math.Abs(window.Position.Y - position.Y) <= 2, "Fullscreen did not restore normal window geometry.");
        RequireFooter(window, visible: true);
        await MacScreenCapture.TryCaptureAsync("shell-fullscreen-off");
        // A completed transition must also release ordinary resize behavior.
        window.RequestNormalWindowSize(new Size(size.Width + 17, size.Height + 13));
        try
        {
            await Program.WaitUntilAsync(() => Math.Abs(window.ClientSize.Width - size.Width - 17) <= 2
                && Math.Abs(window.ClientSize.Height - size.Height - 13) <= 2);
        }
        catch { TraceGeometry(window, "ordinary resize growth failure"); throw; }
        TraceGeometry(window, "ordinary resize grown");
        window.RequestNormalWindowSize(size);
        try
        {
            await Program.WaitUntilAsync(() => Math.Abs(window.ClientSize.Width - size.Width) <= 2
                && Math.Abs(window.ClientSize.Height - size.Height) <= 2);
        }
        catch { TraceGeometry(window, "ordinary resize return failure"); throw; }
        TraceGeometry(window, "ordinary resize returned");

        // Two user commands may arrive before Cocoa acknowledges native entry.
        // A delayed native FullScreen report must not undo the requested exit.
        if (OperatingSystem.IsMacOS())
        {
            Button fullscreen = window.FindControl<Button>("FullscreenButton")!;
            fullscreen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            fullscreen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // Let the queued managed restore run, then resize before Cocoa's
            // asynchronous entry acknowledgement has necessarily arrived.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            window.RequestNormalWindowSize(new Size(size.Width + 11, size.Height + 9));
            await WaitForSettledGeometryAsync(window, () => window.WindowState == WindowState.Normal
                && Math.Abs(window.ClientSize.Width - size.Width - 11) <= 2
                && Math.Abs(window.ClientSize.Height - size.Height - 9) <= 2, "rapid enter-exit ordinary resize");
            window.RequestNormalWindowSize(size);
            await WaitForSettledGeometryAsync(window, () => window.WindowState == WindowState.Normal
                && Math.Abs(window.ClientSize.Width - size.Width) <= 2, "rapid enter-exit resize returned");
        }

        window.WindowState = WindowState.Maximized;
        // The requested managed state precedes the Cocoa zoom animation. Do not
        // send the next command while native resize/state acknowledgements from
        // the preceding command are still arriving.
        await WaitForSettledGeometryAsync(window, () => IsNativeMaximized(window), "maximized baseline");
        TextBox input = window.FindControl<TextBox>("UrlInput")!;
        input.Focus();
        Press(input, Key.F11);
        await WaitForSettledGeometryAsync(window, () => IsNativeFullscreen(window), "maximized to fullscreen");
        RequireFooter(window, visible: false);
        Press(input, Key.Escape);
        await WaitForSettledGeometryAsync(window, () => IsNativeMaximized(window), "maximized restored");
        RequireFooter(window, visible: true);
        window.WindowState = WindowState.Normal;
        await WaitForSettledGeometryAsync(window, () => window.WindowState == WindowState.Normal
            && Math.Abs(window.ClientSize.Width - size.Width) <= 2
            && Math.Abs(window.ClientSize.Height - size.Height) <= 2, "final normal restored");
    }

    // Synthetic feedback ordering is tested by FullscreenFeedbackReplayTests
    // against the same production decisions and a deterministic command queue.
    // Never fabricate PlatformImpl.Resized notifications on a Cocoa window:
    // Avalonia forwards them into real native application-resize commands.
    private static T FullscreenField<T>(MainWindow window, string name) =>
        (T)typeof(MainWindow).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(window)!;

    private static bool IsNativeFullscreen(MainWindow window) => window.WindowState == WindowState.FullScreen
        && window.Screens.ScreenFromWindow(window) is { } screen
        && Math.Abs(window.Bounds.Width * window.RenderScaling - screen.Bounds.Width) <= 2
        && Math.Abs(window.Bounds.Height * window.RenderScaling - screen.Bounds.Height) <= 2;

    private static bool IsNativeMaximized(MainWindow window)
    {
        Size frame = window.FrameSize ?? window.ClientSize;
        if (window.WindowState != WindowState.Maximized || window.Screens.ScreenFromWindow(window) is not { } screen)
            return false;
        if (OperatingSystem.IsMacOS()) return WindowChromeChecks.MacMaximizedBoundsMatch(window);
        if (OperatingSystem.IsWindows())
        {
            // Windows maximizes the client to the work area while its invisible
            // resize borders extend equally beyond each edge of that area.
            double scale = window.RenderScaling;
            double insetX = (frame.Width - window.ClientSize.Width) * scale / 2;
            double insetY = (frame.Height - window.ClientSize.Height) * scale / 2;
            return insetX >= 0 && insetY >= 0
                && Math.Abs(window.ClientSize.Width * scale - screen.WorkingArea.Width) <= 2
                && Math.Abs(window.ClientSize.Height * scale - screen.WorkingArea.Height) <= 2
                && Math.Abs(window.Bounds.Width * scale - screen.WorkingArea.Width) <= 2
                && Math.Abs(window.Bounds.Height * scale - screen.WorkingArea.Height) <= 2
                && Math.Abs(window.Position.X + insetX - screen.WorkingArea.X) <= 2
                && Math.Abs(window.Position.Y + insetY - screen.WorkingArea.Y) <= 2;
        }
        return Math.Abs(frame.Width * window.RenderScaling - screen.WorkingArea.Width) <= 2
            && Math.Abs(frame.Height * window.RenderScaling - screen.WorkingArea.Height) <= 2;
    }

    private static async Task WaitForSettledGeometryAsync(MainWindow window, Func<bool> ready, string stage)
    {
        (Size Client, Size? Frame, PixelPoint Position)? previous = null;
        DateTime stableSince = DateTime.UtcNow;
        try
        {
            await Program.WaitUntilAsync(() =>
            {
                var current = (window.ClientSize, window.FrameSize, window.Position);
                if (!ready() || previous != current)
                {
                    previous = current;
                    stableSince = DateTime.UtcNow;
                    return false;
                }
                return DateTime.UtcNow - stableSince >= TimeSpan.FromMilliseconds(350);
            });
        }
        catch { TraceGeometry(window, stage + " failure"); throw; }
        TraceGeometry(window, stage);
    }

    private static void TraceGeometry(MainWindow window, string stage) => Console.WriteLine(
        $"SMOKE fullscreen {stage}: state={window.WindowState}; requested={window.Width}x{window.Height}; bounds={window.Bounds}; client={window.ClientSize}; frame={window.FrameSize}; position={window.Position}; screen={window.Screens.ScreenFromWindow(window)?.Bounds}; working-area={window.Screens.ScreenFromWindow(window)?.WorkingArea}; scale={window.RenderScaling}.");

    private static void Press(Control target, Key key) => target.RaiseEvent(new KeyEventArgs
        { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = KeyModifiers.None });
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
