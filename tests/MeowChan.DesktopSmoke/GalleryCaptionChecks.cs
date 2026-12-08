using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using Texts = MeowChan.Desktop.Localization.Texts;

namespace MeowChan.DesktopSmoke;

internal static class GalleryCaptionChecks
{
    internal static async Task RunAsync(MainWindow window, GalleryViewer viewer, bool video)
    {
        double width = window.Width, height = window.Height;
        double minimumWidth = window.MinWidth;
        ThemeVariant? theme = Application.Current!.RequestedThemeVariant;
        string language = Texts.Language;
        bool contextOpen = viewer.CaptureState().ContextOpen;
        string warnings = Find<TextBlock>(viewer, "GalleryWarnings").Text ?? string.Empty;
        Exception? failureBeforeCleanup = null;
        try
        {
            // Exercise the media component's 640-DIP contract without changing
            // the product shell's separate 760-DIP minimum.
            if (video) window.MinWidth = 640;
            if (!video) await CheckLiveThemeAsync(window, viewer);
            foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = variant;
                foreach (string testedLanguage in video ? new[] { "en", "de" } : new[] { language })
                {
                    Texts.SetLanguage(testedLanguage);
                    foreach (double testedWidth in video ? new[] { 640d, 849d, 850d, 851d } : new[] { 849d, 850d, 851d })
                    {
                        window.Width = testedWidth; window.Height = 530;
                        // Adjacent widths straddle the context breakpoint. A one-DIP
                        // general resize tolerance would accept the previous width
                        // before the native resize/layout has even happened.
                        await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - testedWidth) < .5 / window.RenderScaling
                            && Math.Abs(window.Bounds.Height - 530) < .5 / window.RenderScaling
                            && Math.Abs(viewer.Bounds.Width - window.Bounds.Width) < .5 / window.RenderScaling);
                        foreach (bool open in new[] { false, true })
                        {
                            SetContext(viewer, open);
                            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                            if (open && testedWidth == 850 && !video)
                                await CheckContextSelectorAsync(window, viewer, variant);
                            Check(window, viewer, video, variant.ToString(), testedWidth, open, "normal");
                            if (video && testedWidth == 640 && !open)
                                Program.CaptureWindow(window, $"video-transport-{testedLanguage}-{variant}-640.png");
                            if (open)
                            {
                                viewer.SetWarnings("Saved local fixture media. This deliberately long explanatory status wraps onto multiple lines beside the visible post context; all text and the Show in thread action must remain reachable.");
                                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                                Check(window, viewer, video, variant.ToString(), testedWidth, open, "wrapped");
                                viewer.SetWarnings(warnings);
                            }
                        }
                    }
                }
            }
            SetContext(viewer, false);
            viewer.Focus();
            Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
            await Task.Delay(4200); // Tools must remain available beyond the former auto-hide timeout.
            if (!chrome.IsEffectivelyVisible)
                throw new InvalidOperationException("Gallery tools disappeared while the pointer was idle.");
            Check(window, viewer, video, "Dark", 851, false, "tools-idle-visible");
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                viewer.SetWarnings(warnings);
                SetContext(viewer, contextOpen);
                Application.Current.RequestedThemeVariant = theme;
                Texts.SetLanguage(language);
                window.Width = width; window.Height = height;
                window.MinWidth = minimumWidth;
                viewer.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.LeftShift });
                await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in GalleryCaptionChecks: " + exception));
        }
        Console.WriteLine($"SMOKE gallery caption: {(video ? "real video, EN/DE,640/849/850/851" : "decoded image,849/850/851")},D/L,context open/closed,wrapped status,persistent tools below media passed.");
    }

    private static void Check(MainWindow window, GalleryViewer viewer, bool video, string theme,
        double width, bool contextOpen, string state)
    {
        window.UpdateLayout();
        Border info = Find<Border>(viewer, "GalleryOverlayInfo");
        Border context = Find<Border>(viewer, "GalleryContext");
        Grid viewport = Find<Grid>(viewer, "GalleryViewport");
        Rect infoBounds = Bounds(info, viewer);
        Rect contextBounds = Bounds(context, viewer);
        Rect viewportBounds = Bounds(viewport, viewer);
        Border tools = Find<Border>(viewer, "GalleryOverlayControls");
        Rect toolsBounds = Bounds(tools, viewer);
        Console.WriteLine("SMOKE gallery tools geometry: " + JsonSerializer.Serialize(new { video, theme, width, contextOpen, state,
            viewer = viewer.Bounds.ToString(), tools = toolsBounds.ToString(), info = infoBounds.ToString(),
            viewport = viewportBounds.ToString(), viewport.IsVisible, tools.IsEffectivelyVisible }));
        if (!tools.IsEffectivelyVisible || toolsBounds.Height <= 0 || toolsBounds.Left < 0
            || toolsBounds.Right > viewer.Bounds.Width || toolsBounds.Bottom > infoBounds.Top + 1
            || viewport.IsVisible && (toolsBounds.Top < viewportBounds.Bottom - 1 || viewportBounds.Height < 100))
            throw new InvalidOperationException("Gallery tools cover media, leave the gallery, or consume its usable height.");
        // The "Gallery tool" check protects user-facing targets. A slider's track buttons can have zero area at an endpoint.
        foreach (Control tool in tools.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible
            && (control is Slider || control is Button && control.TemplatedParent is not Slider)))
        {
            Rect bounds = Bounds(tool, viewer), visible = VisibleBounds(tool, viewer);
            if (bounds.Width <= 0 || bounds.Height <= 0 || visible.Width < bounds.Width - 1 || visible.Height < bounds.Height - 1)
            {
                List<string> clippingAncestors = new();
                _ = VisibleBounds(tool, viewer, clippingAncestors);
                Slider? slider = tool as Slider ?? tool.TemplatedParent as Slider
                    ?? tool.GetVisualAncestors().OfType<Slider>().FirstOrDefault();
                Console.WriteLine("SMOKE gallery tool clipping: " + JsonSerializer.Serialize(new
                {
                    video, theme, language = Texts.Language, width, state, tool = ControlName(tool),
                    logicalParent = ControlName(tool.Parent as Control), templateOwner = ControlName(tool.TemplatedParent as Control),
                    bounds = bounds.ToString(), visible = visible.ToString(), clippingAncestors,
                    slider = slider == null ? null : new
                    {
                        owner = ControlName(slider), slider.Value, slider.Minimum, slider.Maximum,
                        bounds = Bounds(slider, viewer).ToString(), visible = VisibleBounds(slider, viewer).ToString()
                    }
                }));
                throw new InvalidOperationException("Gallery tool is clipped: " + tool.Name);
            }
        }
        if (video && viewport.IsVisible)
        {
            Border transport = Find<Border>(viewer, "GalleryVideoTransport");
            Color background = Solid(transport.Background);
            Rect transportBounds = Bounds(transport, viewer);
            Control surface = viewer.GetGalleryVisualDescendants().OfType<Control>()
                .Single(control => control.Name is "GalleryNativeVideo" or "GallerySoftwareVideo");
            Rect surfaceBounds = Bounds(surface, viewer);
            // GL2: docked, the video bar is the dock's first row (inside the tools surface, directly under the picture, no gap);
            // in the Windows transparency fallback it stays under the picture inside the media viewport.
            bool inDock = transport.GetVisualAncestors().OfType<Control>().Any(ancestor => ancestor.Name == "GalleryDockTransportHost");
            // GL1+GL2: a bottom filmstrip shown in the dock is its first row; it touches the picture and the tools surface follows it.
            Control? band = viewer.GetGalleryVisualDescendants().OfType<Control>()
                .FirstOrDefault(control => control.Name == "GalleryFilmstrip" && control.IsEffectivelyVisible && control.Parent is Control { Name: "GalleryDock" });
            Rect? bandBounds = band == null ? null : Bounds(band, viewer);
            double dockTop = bandBounds?.Top ?? toolsBounds.Top;
            if (surfaceBounds.Height < 100 || transportBounds.Top < surfaceBounds.Bottom - 1
                || (inDock ? transportBounds.Top < viewportBounds.Bottom - 1 || transportBounds.Top < toolsBounds.Top - 1
                    || transportBounds.Bottom > toolsBounds.Bottom + 1 || transportBounds.Left < toolsBounds.Left - 1
                    || transportBounds.Right > toolsBounds.Right + 1 || dockTop - viewportBounds.Bottom > 1
                    || bandBounds is { } strip && (toolsBounds.Top - strip.Bottom > 1 || strip.Top < viewportBounds.Bottom - 1)
                    : transportBounds.Bottom > viewportBounds.Bottom + 1))
                throw new InvalidOperationException("Video transport covers its picture, leaves the dock, or leaves a gap above it.");
            Control[] actions = transport.GetVisualDescendants().OfType<Control>()
                .Where(control => control.IsEffectivelyVisible && control.Name is "GalleryVideoSeek" or "GalleryVideoVolume"
                    or "GalleryVideoPlayPause" or "GalleryVideoMute" or "GalleryVideoLoop" or "GalleryVideoTime").ToArray();
            foreach (Control action in actions)
            {
                Rect bounds = Bounds(action, viewer), visible = VisibleBounds(action, viewer);
                if (bounds.Width <= 0 || bounds.Height <= 0 || visible.Width < bounds.Width - 1 || visible.Height < bounds.Height - 1)
                    throw new InvalidOperationException("Video transport action is clipped: " + action.Name);
                if (action is Button && (!action.Focusable || string.IsNullOrWhiteSpace(AutomationProperties.GetName(action))
                    || string.IsNullOrWhiteSpace(ToolTip.GetTip(action)?.ToString())))
                    throw new InvalidOperationException("Video action lacks keyboard focus, accessible name or tooltip: " + action.Name);
            }
            for (int first = 0; first < actions.Length; first++)
                for (int second = first + 1; second < actions.Length; second++)
                    if (Bounds(actions[first], viewer).Intersect(Bounds(actions[second], viewer)) is { Width: > 1, Height: > 1 })
                        throw new InvalidOperationException("Video transport targets overlap: " + actions[first].Name + " / " + actions[second].Name);
            if (transport.GetVisualDescendants().OfType<Button>().Count(button => button.Name == "GalleryVideoPlayPause") != 1
                || transport.GetVisualDescendants().OfType<Button>().Any(button => button.Name is "GalleryVideoPlay" or "GalleryVideoPause" or "GalleryVideoStop"))
                throw new InvalidOperationException("Video requires one stateful playback button and no visible Stop.");
            foreach (string name in new[] { "GalleryVideoTime", "GalleryVideoStatus" })
            {
                TextBlock text = Find<TextBlock>(viewer, name);
                if (text.IsEffectivelyVisible && Contrast(text.Foreground, background) < 4.5)
                    throw new InvalidOperationException(name + " lost readable contrast on its themed transport.");
            }
        }
        bool contextOverlap = contextOpen && infoBounds.Intersects(contextBounds);
        bool outsideMediaWidth = contextOpen && viewport.IsVisible && infoBounds.Intersects(viewportBounds)
            && (infoBounds.Left < viewportBounds.Left || infoBounds.Right > viewportBounds.Right);
        Button? readPost = viewer.GetGalleryVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "GalleryReadPost");
        Rect actionBounds = readPost == null ? default : Bounds(readPost, viewer);
        Rect visibleActionBounds = readPost == null ? default : VisibleBounds(readPost, viewer);
        string[] actionClips = readPost == null ? Array.Empty<string>() : readPost.GetVisualAncestors()
            .OfType<Control>().Where(control => control.ClipToBounds)
            .Select(control => control.GetType().Name + ": " + Bounds(control, viewer)).ToArray();
        bool rawActionOverlap = contextOpen && readPost != null && infoBounds.Intersects(actionBounds);
        // A scrolled-out action can have layout bounds underneath the caption,
        // while the ScrollContentPresenter clips every one of those pixels.
        bool actionOverlap = contextOpen && visibleActionBounds.Width > 0 && visibleActionBounds.Height > 0
            && infoBounds.Intersects(visibleActionBounds);
        Console.WriteLine("SMOKE gallery caption geometry: " + JsonSerializer.Serialize(new { video, theme, width, state,
            contextOpen, contextOverlap, actionOverlap, rawActionOverlap,
            action = actionBounds.ToString(), visibleAction = visibleActionBounds.ToString(), actionClips,
            outsideMediaWidth, info = infoBounds.ToString(), context = contextBounds.ToString(),
            viewport = viewportBounds.ToString(), info.Margin, window.RenderScaling,
            transportInset = viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().FirstOrDefault()?.TransportBottomInset }));
        Program.CaptureWindow(window, $"smoke-gallery-caption-{(video ? "video" : "image")}-{theme.ToLowerInvariant()}-{width}-{contextOpen}-{state}.png");
        if (contextOverlap || actionOverlap || outsideMediaWidth)
            throw new InvalidOperationException("Gallery caption overlaps the post context or extends beyond its media viewport.");
        foreach (Control transport in viewer.GetGalleryVisualDescendants().OfType<Control>()
            .Where(control => control.IsEffectivelyVisible && control.Name is "GalleryVideoSeek" or "GalleryVideoPlayPause" or "GalleryVideoMute" or "GalleryVideoLoop"))
            if (infoBounds.Intersects(Bounds(transport, viewer)))
                throw new InvalidOperationException("Gallery caption covers video transport: " + transport.Name);
        if (!info.IsEffectivelyVisible || infoBounds.Height <= 0 || infoBounds.Left < 0 || infoBounds.Right > viewer.Bounds.Width
            || infoBounds.Bottom > viewer.Bounds.Height)
            throw new InvalidOperationException("Gallery caption is outside the visible gallery.");
        if (contextOpen && context.Child is ScrollViewer scroll)
        {
            scroll.ScrollToEnd();
            window.UpdateLayout();
            Rect reachedAction = readPost == null ? default : Bounds(readPost, viewer);
            Rect reachedVisibleAction = readPost == null ? default : VisibleBounds(readPost, viewer);
            Console.WriteLine("SMOKE gallery caption action after scroll: " + JsonSerializer.Serialize(new
            {
                video, theme, width, state, action = reachedAction.ToString(),
                visibleAction = reachedVisibleAction.ToString(), context = contextBounds.ToString(),
                offset = scroll.Offset.ToString(), viewport = scroll.Viewport.ToString(), extent = scroll.Extent.ToString()
            }));
            if (readPost == null || !readPost.IsEffectivelyVisible || reachedAction.Bottom > contextBounds.Bottom
                || infoBounds.Intersects(reachedAction)
                || reachedVisibleAction.Width <= 0 || reachedVisibleAction.Height <= 0
                || reachedVisibleAction.Left > reachedAction.Left || reachedVisibleAction.Top > reachedAction.Top
                || reachedVisibleAction.Right < reachedAction.Right || reachedVisibleAction.Bottom < reachedAction.Bottom)
                throw new InvalidOperationException("Show in thread cannot be reached clear of the gallery caption.");
            scroll.ScrollToHome();
        }
    }

    internal static async Task CheckLiveThemeAsync(MainWindow window, GalleryViewer viewer, int? expectedAssociations = null)
    {
        ThemeVariant? originalTheme = Application.Current!.RequestedThemeVariant;
        bool originalContext = viewer.CaptureState().ContextOpen;
        bool selectorChecked = false;
        Dictionary<string, Color>? firstLight = null, previous = null;
        try
        {
            SetContext(viewer, true);
            GalleryViewerState held = viewer.CaptureState();
            ThemeVariant[] variants = ThemePresetChecks.ExtraEvidence
                ? [ThemeVariant.Light, .. ThemePresetChecks.WorkspaceVariants, ThemeVariant.Light]
                : [ThemeVariant.Light, ThemeVariant.Dark, ThemeVariant.Light];
            foreach (ThemeVariant variant in variants)
            {
                Application.Current.RequestedThemeVariant = variant;
                await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant && viewer.ActualThemeVariant == variant);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
                Dictionary<string, Color> colors = new();
                foreach (string name in new[] { "GalleryContext", "GalleryOverlayControls", "GalleryOverlayInfo" })
                {
                    Border panel = Find<Border>(viewer, name);
                    // Visibility and theme are separate contracts: an idle overlay can hide with a correct palette.
                    // Report both before failing so a docked-caption fixture mismatch is not diagnosed as a theme regression.
                    string state = JsonSerializer.Serialize(new
                    {
                        panel = name, requestedTheme = variant.ToString(), actualTheme = panel.ActualThemeVariant.ToString(),
                        windowTheme = window.ActualThemeVariant.ToString(), viewerTheme = viewer.ActualThemeVariant.ToString(),
                        panel.IsVisible, panel.IsEffectivelyVisible,
                        hiddenAncestors = panel.GetVisualAncestors().OfType<Control>()
                            .Where(control => !control.IsVisible).Select(control => control.Name ?? control.GetType().Name).ToArray()
                    });
                    Console.WriteLine("SMOKE gallery live theme panel: " + state);
                    if (!panel.IsEffectivelyVisible || panel.ActualThemeVariant != variant)
                        throw new InvalidOperationException(name + " lost its visible host theme during live theme change: " + state);
                    Color background = Solid(panel.Background);
                    // The docked info line deliberately uses the gallery surface as its backdrop.
                    if (name == "GalleryOverlayInfo" && background.A == 0)
                        background = Solid(viewer.Background);
                    colors.Add(name + ".background", background);
                    // Native button/selector text has its own state surfaces; its contrast
                    // is checked separately against the actual rendered template brushes.
                    int index = 0;
                    foreach (TextBlock text in panel.GetVisualDescendants().OfType<TextBlock>()
                        .Where(text => !text.GetVisualAncestors().Any(parent => parent is Button or ComboBox)))
                    {
                        colors.Add(name + ".text" + index++, Solid(text.Foreground));
                        double contrast = Contrast(text.Foreground, background);
                        if (contrast < 4.5)
                            throw new InvalidOperationException(FormattableString.Invariant(
                                $"{name} metadata/help text '{text.Text}' lost 4.5:1 contrast ({contrast:F2}:1 on {background})."));
                    }
                }
                TextBlock status = Find<TextBlock>(viewer, "GalleryStatus");
                Border statusPlate = (Border)status.Parent!;
                colors.Add("status.background", Solid(statusPlate.Background));
                colors.Add("status.foreground", Solid(status.Foreground));
                if (Contrast(status.Foreground, Solid(statusPlate.Background)) < 4.5)
                    throw new InvalidOperationException("Gallery status lost 4.5:1 contrast.");
                if (previous != null && (colors.Count != previous.Count || colors.Any(pair => !previous.TryGetValue(pair.Key, out Color old) || old == pair.Value)))
                    throw new InvalidOperationException("Gallery live theme change left a panel or metadata color unchanged.");
                if (variant == ThemeVariant.Light)
                {
                    if (firstLight != null && (colors.Count != firstLight.Count || colors.Any(pair => !firstLight.TryGetValue(pair.Key, out Color first) || first != pair.Value)))
                        throw new InvalidOperationException("Gallery did not restore its original Light palette.");
                    firstLight ??= colors;
                }
                GalleryViewerState current = viewer.CaptureState();
                if (current.Key != held.Key || current.PostId != held.PostId || current.AttachmentPosition != held.AttachmentPosition
                    || current.ManualZoom != held.ManualZoom || !current.ContextOpen)
                    throw new InvalidOperationException("Live theme change lost the gallery asset, zoom mode or context.");
                if (expectedAssociations != null || ContextSelector(viewer) != null)
                {
                    await CheckContextSelectorAsync(window, viewer, variant, expectedAssociations);
                    selectorChecked = true;
                }
                Console.WriteLine("SMOKE gallery live theme: " + JsonSerializer.Serialize(new
                { theme = variant.ToString(), colors = colors.ToDictionary(pair => pair.Key, pair => pair.Value.ToString()), asset = current.Key?.ToString() }));
                Program.CaptureWindow(window, "smoke-gallery-live-theme-" + (previous == null ? "first-" : "return-") + variant.ToString().ToLowerInvariant() + ".png");
                previous = colors;
            }
            if (selectorChecked)
                await CheckHighContrastSelectorAsync(window, viewer, expectedAssociations);
        }
        finally
        {
            SetContext(viewer, originalContext);
            Application.Current.RequestedThemeVariant = originalTheme;
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
    }

    private static Color Solid(IBrush? brush) => brush is ISolidColorBrush solid
        ? solid.Color : throw new InvalidOperationException("Gallery theme did not resolve a solid brush.");

    private static ComboBox? ContextSelector(GalleryViewer viewer) =>
        Find<Border>(viewer, "GalleryContext").GetVisualDescendants().OfType<ComboBox>()
            .SingleOrDefault(control => control.Name == "GalleryPostAssociation");

    private static async Task CheckHighContrastSelectorAsync(MainWindow window, GalleryViewer viewer, int? expectedAssociations)
    {
        Application app = Application.Current!;
        ResourceDictionary resources = new();
        ThemeRuntimeHost host = new(resources, ThemeRuntime.ReadBase(app.Styles, ThemeTokenTheme.Dark),
            ThemeRuntime.ReadBase(app.Styles, ThemeTokenTheme.Light));
        if (!host.TryApplyConfiguration(null, ThemeColorOverrides.Empty, PersonalDesignOverrides.Empty,
                new SystemDesignSignals(HighContrast: true), out _))
            throw new InvalidOperationException("The gallery test could not publish the high-contrast palette.");
        app.Resources.MergedDictionaries.Add(resources);
        try
        {
            foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                app.RequestedThemeVariant = variant;
                Color text = host.Current(ThemeRuntime.Base(variant))!.Colors["Workspace.Text"];
                await CheckContextSelectorAsync(window, viewer, variant, expectedAssociations, text);
            }
        }
        finally { app.Resources.MergedDictionaries.Remove(resources); }
    }

    private static async Task CheckContextSelectorAsync(MainWindow window, GalleryViewer viewer, ThemeVariant workspaceTheme,
        int? expectedAssociations = null, Color? highContrastText = null)
    {
        ComboBox? selector = null;
        bool originalEnabled = true;
        int? selected = null;
        string captureTheme = workspaceTheme.ToString().ToLowerInvariant();
        if (highContrastText != null) captureTheme = "high-contrast-" + captureTheme;

        void RestoreProbe()
        {
            if (selector == null) return;
            selector.IsDropDownOpen = false;
            selector.IsEnabled = originalEnabled;
        }

        string SelectorState() => $"workspace={workspaceTheme}, window={window.ActualThemeVariant}, viewer={viewer.ActualThemeVariant}, " +
            $"selector={selector?.ActualThemeVariant}, attached={selector?.IsAttachedToVisualTree()}, " +
            $"root={(selector == null ? null : TopLevel.GetTopLevel(selector)?.GetType().Name)}, " +
            $"bounds={selector?.Bounds}, count={selector?.ItemCount}, selection={selector?.SelectedIndex}.";

        async Task<ComboBox> SettleSelectorAsync(bool enabled)
        {
            long changed = Stopwatch.GetTimestamp();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
            await Program.WaitUntilAsync(() =>
            {
                ComboBox? current = ContextSelector(viewer);
                if (current is not { IsEffectivelyVisible: true, IsArrangeValid: true }
                    || !current.IsAttachedToVisualTree() || TopLevel.GetTopLevel(current) == null)
                    return false;
                if (!ReferenceEquals(selector, current))
                {
                    RestoreProbe();
                    selector = current;
                    originalEnabled = current.IsEnabled;
                    changed = Stopwatch.GetTimestamp();
                }
                if (current.IsEnabled != enabled)
                {
                    current.IsEnabled = enabled;
                    changed = Stopwatch.GetTimestamp();
                }
                return Stopwatch.GetElapsedTime(changed) >= TimeSpan.FromMilliseconds(220)
                    && current.ActualThemeVariant == workspaceTheme && window.ActualThemeVariant == workspaceTheme
                    && viewer.ActualThemeVariant == workspaceTheme;
            }, () => "The current attached post selector did not adopt the workspace theme. " + SelectorState());
            ComboBox settled = selector!;
            selected ??= settled.SelectedIndex;
            if (settled.SelectedIndex != selected || expectedAssociations is int count && settled.ItemCount != count)
                throw new InvalidOperationException("The post selector changed the association or its inventory. " + SelectorState());
            return settled;
        }

        try
        {
            foreach (bool enabled in new[] { true, false })
            {
                ComboBox current = await SettleSelectorAsync(enabled);
                TextBlock label = current.GetVisualDescendants().OfType<TextBlock>()
                    .First(text => text.IsEffectivelyVisible && text.Text?.StartsWith("#") == true);
                IconGlyph arrow = current.GetVisualDescendants().OfType<IconGlyph>().Single(icon => icon.Name == "DropDownGlyph");
                Border selectorBackground = current.GetTemplateDescendants().OfType<Border>().Single(border => border.Name == "Background");
                Color background = Composite(selectorBackground.Background, Solid(Find<Border>(viewer, "GalleryContext").Background));
                double textContrast = Contrast(label.Foreground, background), arrowContrast = Contrast(arrow.Foreground, background);
                Console.WriteLine($"SMOKE gallery context selector: {SelectorState()} enabled={enabled}, " +
                    $"text={Solid(label.Foreground)} on {background} ({textContrast:0.###}), " +
                    $"arrow={Solid(arrow.Foreground)} on {background} ({arrowContrast:0.###}), palette={captureTheme}");
                if (enabled && (textContrast < 4.5 || arrowContrast < 3
                    || highContrastText is Color expectedText && Solid(label.Foreground) != expectedText))
                    throw new InvalidOperationException("Post selector label or chevron is unreadable against its themed context. " + SelectorState());
                Program.CaptureWindow(window, $"smoke-gallery-context-selector-{captureTheme}-{(enabled ? "enabled" : "disabled")}.png");
            }
            ComboBox enabledSelector = await SettleSelectorAsync(true);
            enabledSelector.IsDropDownOpen = true;
            Popup popup = enabledSelector.GetTemplateDescendants().OfType<Popup>().Single();
            await Program.WaitUntilAsync(() => popup.IsOpen && popup.Child is { Bounds.Width: > 0, Bounds.Height: > 0 } popupChild
                && popupChild.IsAttachedToVisualTree() && TopLevel.GetTopLevel(popupChild) is { IsVisible: true },
                () => "The current selector popup did not present its child. " + SelectorState());
            Control child = popup.Child!;
            if (!ReferenceEquals(ContextSelector(viewer), enabledSelector) || !enabledSelector.IsAttachedToVisualTree()
                || child.ActualThemeVariant != workspaceTheme || enabledSelector.SelectedIndex != selected)
                throw new InvalidOperationException("Post selector popup lost its current host, theme resources or association. " + SelectorState());
            CheckContextPopupRows(child, workspaceTheme, Solid(Find<Border>(viewer, "GalleryContext").Background), highContrastText);
            Program.CaptureWindow(window, $"smoke-gallery-context-selector-{captureTheme}-open.png");
            CaptureContextPopup(window, enabledSelector, child, workspaceTheme, captureTheme);
        }
        finally { RestoreProbe(); }
    }

    private static void CheckContextPopupRows(Control child, ThemeVariant workspaceTheme, Color backdrop, Color? highContrastText)
    {
        child.UpdateLayout();
        Color popupBackground = Composite(((Border)child).Background, backdrop);
        ComboBoxItem[] items = child.GetVisualDescendants().OfType<ComboBoxItem>().ToArray();
        // The 55-association fixture is virtualized; inspect the visible popup rows.
        if (items.Length == 0 || items.Any(item => item.ActualThemeVariant != workspaceTheme))
            throw new InvalidOperationException("Post selector popup rows lost the host theme.");
        ComboBoxItem[] visible = items.Where(item => VisibleBounds(item, child) is { Width: > 0, Height: > 0 }).ToArray();
        if (visible.Length == 0) throw new InvalidOperationException("Post selector popup has no visible association row.");
        foreach (ComboBoxItem item in visible)
        {
            Border row = item.GetTemplateDescendants().OfType<Border>().Single(border => border.Name == "RowBackground");
            TextBlock label = item.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.IsEffectivelyVisible && Equals(text.Text, item.Content));
            Color background = Composite(row.Background, popupBackground);
            double contrast = Contrast(label.Foreground, background);
            Console.WriteLine($"SMOKE gallery selector popup: theme={child.ActualThemeVariant}, root={TopLevel.GetTopLevel(child)?.GetType().Name}, " +
                $"row={item.ActualThemeVariant}, text={Solid(label.Foreground)} on {background} ({contrast:0.###}).");
            if (contrast < 4.5 || highContrastText is Color expected && Solid(label.Foreground) != expected)
                throw new InvalidOperationException("A visible post selector popup row lost its themed text contrast.");
        }
    }

    private static void CaptureContextPopup(MainWindow owner, ComboBox selector, Control child, ThemeVariant workspaceTheme, string captureTheme)
    {
        // Native popups have their own top level and are absent from owner captures.
        TopLevel popupRoot = TopLevel.GetTopLevel(child)
            ?? throw new InvalidOperationException("Post selector popup has no render root.");
        child.UpdateLayout();
        double scale = popupRoot.RenderScaling;
        PixelSize pixels = PixelSize.FromSize(child.Bounds.Size, scale);
        string stem = "smoke-gallery-context-selector-" + captureTheme + "-popup";
        using RenderTargetBitmap image = new(pixels, new Vector(96 * scale, 96 * scale));
        image.Render(child);
        image.Save(Path.Combine(AppContext.BaseDirectory, stem + ".png"), PngBitmapEncoderOptions.Default);
        string metadata = JsonSerializer.Serialize(new
        {
            capture = "popup-child", workspaceTheme = workspaceTheme.ToString(),
            popupTheme = child.ActualThemeVariant.ToString(), popupRootType = popupRoot.GetType().FullName,
            popupRootBounds = popupRoot.Bounds.ToString(), childBounds = child.Bounds.ToString(),
            popupScale = scale, ownerScale = owner.RenderScaling,
            pixelWidth = pixels.Width, pixelHeight = pixels.Height,
            selectedIndex = selector.SelectedIndex, totalAssociations = selector.ItemCount,
            realizedItems = child.GetVisualDescendants().OfType<ComboBoxItem>()
                .Select(item => new { label = item.Content?.ToString(), bounds = item.Bounds.ToString(), item.IsEffectivelyVisible })
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, stem + ".json"), metadata);
        Console.WriteLine("SMOKE gallery context popup capture: " + stem + ", scale=" + scale + ", pixels=" + pixels);
    }

    private static double Contrast(IBrush? foreground, Color background)
    {
        if (foreground is not ISolidColorBrush brush) throw new InvalidOperationException("Post selector did not resolve a solid template brush.");
        Color color = Composite(brush, background);
        static double Linear(byte channel) { double value = channel / 255d; return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4); }
        static double Luminance(Color value) => .2126 * Linear(value.R) + .7152 * Linear(value.G) + .0722 * Linear(value.B);
        double first = Luminance(color), second = Luminance(background);
        return (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
    }

    private static Color Composite(IBrush? foreground, Color background)
    {
        if (foreground == null) return background;
        if (foreground is not ISolidColorBrush brush) throw new InvalidOperationException("Post selector did not resolve a solid background brush.");
        double alpha = brush.Color.A / 255d * brush.Opacity;
        return Color.FromRgb((byte)Math.Round(brush.Color.R * alpha + background.R * (1 - alpha)),
            (byte)Math.Round(brush.Color.G * alpha + background.G * (1 - alpha)),
            (byte)Math.Round(brush.Color.B * alpha + background.B * (1 - alpha)));
    }

    private static void SetContext(GalleryViewer viewer, bool open)
    {
        if (viewer.CaptureState().ContextOpen != open)
            Find<Button>(viewer, "GalleryToggleContext").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        viewer.GetGalleryVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static string? ControlName(Control? control) => control == null ? null
        : AutomationProperties.GetAutomationId(control) ?? control.Name ?? control.GetType().Name;

    private static Rect VisibleBounds(Control control, Control root, List<string>? clippingAncestors = null)
    {
        if (!control.IsEffectivelyVisible) return default;
        Rect visible = Bounds(control, root);
        foreach (Control ancestor in control.GetVisualAncestors().OfType<Control>())
        {
            if (ancestor.ClipToBounds)
            {
                Rect clip = Bounds(ancestor, root);
                Rect clipped = visible.Intersect(clip);
                if (clippingAncestors != null && clipped != visible)
                    clippingAncestors.Add($"{ControlName(ancestor)} ({ancestor.GetType().Name}) {clip}");
                visible = clipped;
            }
            if (ReferenceEquals(ancestor, root)) break;
        }
        return visible;
    }

    private static Rect Bounds(Control control, Control root)
    {
        if (control.TranslatePoint(default, root) is Point translated) return new Rect(translated, control.Bounds.Size);
        // Windows video chrome can belong to an owned native overlay window.
        PixelPoint point = control.PointToScreen(default), origin = root.PointToScreen(default);
        double scale = TopLevel.GetTopLevel(root)!.RenderScaling;
        double controlScale = TopLevel.GetTopLevel(control)!.RenderScaling;
        return new Rect((point.X - origin.X) / scale, (point.Y - origin.Y) / scale,
            control.Bounds.Width * controlScale / scale, control.Bounds.Height * controlScale / scale);
    }
}
