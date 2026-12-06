using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Layout;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using SkiaSharp;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop.Commands;

/// <summary>UI wiring for the shared action inventory. Targets are captured by the caller.</summary>
public static class CommandBindings
{
    // Catalog icons are immutable app resources. Keep one decoded mask per icon;
    // controls/brushes remain separate so foreground and theme bindings stay local.
    private static readonly Dictionary<string, Bitmap> IconMasks = new(StringComparer.Ordinal);
    // Application-owned immutable native images, shared by menu items (which borrow their Icon).
    // Only CommandCatalog.Get can supply a mask name: at most two tones per distinct catalog mask,
    // never per command/label/shortcut or arbitrary caller key. Do not dispose on menu/window close.
    private static readonly Dictionary<(string Mask, bool Dark), Bitmap> NativeIcons = new();
    private static readonly ConditionalWeakTable<Button, ButtonContent> ButtonContents = new();
    private static readonly ConditionalWeakTable<AvaloniaObject, RefreshCallback> Presentations = new();
    // One callback holder per owner. Observe swaps Refresh in place and registers the owner with the ShortcutService once per
    // snapshot (Revision): re-applying a presentation many times must not add an observer entry each time. The service only
    // invokes an entry after taking it out of its list, so an invoked holder counts as unregistered again, whatever the revision.
    private sealed class RefreshCallback
    {
        private readonly Dispatcher _dispatcher;
        public Action Refresh;
        public readonly Action Invoke;
        public long RegisteredRevision = -1;

        public RefreshCallback(AvaloniaObject owner, Action refresh)
        {
            _dispatcher = owner.Dispatcher;
            Refresh = refresh;
            Invoke = RefreshFromSnapshot;
        }

        private void RefreshFromSnapshot()
        {
            if (_dispatcher.CheckAccess())
            {
                ApplySnapshot();
                return;
            }

            // A window's presentation belongs to its own dispatcher. A queued refresh must not keep a closed window alive.
            long revision = ShortcutService.Revision;
            var pending = new WeakReference<RefreshCallback>(this);
            _dispatcher.Post(() =>
            {
                if (pending.TryGetTarget(out RefreshCallback? callback) && callback.RegisteredRevision < revision)
                    ShortcutService.RefreshObserver(callback.Invoke);
            });
        }

        private void ApplySnapshot()
        {
            RegisteredRevision = -1;
            Refresh();
        }
    }
    private static readonly ConditionalWeakTable<Control, ActionPresentation> Actions = new();
    private sealed record ActionPresentation(string Id, bool PreserveHelp);
    private static void Track(Control control, string id, bool preserveHelp = false)
    { Actions.Remove(control); Actions.Add(control, new(id, preserveHelp)); }
    private static void Observe(AvaloniaObject owner, Action refresh)
    {
        if (!Presentations.TryGetValue(owner, out RefreshCallback? callback))
        {
            callback = new RefreshCallback(owner, refresh);
            Presentations.Add(owner, callback);
        }
        else callback.Refresh = refresh;
        // Publish clears the observer list and bumps the revision, so an entry of an older revision is gone.
        if (callback.RegisteredRevision == ShortcutService.Revision) return;
        callback.RegisteredRevision = ShortcutService.Revision;
        ShortcutService.Observe(callback.Invoke);
    }

    /// <summary>
    /// Re-runs <paramref name="refresh"/> whenever the bindings change, in place of the catalog refresh an <c>Apply</c> on the same control registered: for a
    /// control that builds its own tooltip from several commands (a favourite star), so it has one tooltip source and a rebinding never restores a stale one.
    /// </summary>
    internal static void ObservePresentation(Control owner, Action refresh)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(refresh);
        Observe(owner, () => { refresh(); ObservePresentation(owner, refresh); });
    }

    /// <summary>Number of presentations currently registered for a shortcut-snapshot refresh (tests: it must not grow on re-apply).</summary>
    internal static int ObserverCount => ShortcutService.ObserverCount;

    private sealed record ButtonContent(string Id, int Size, bool WithLabel, bool WrapLabel, Control Root, TextBlock? Label);

    public static MenuItem CreateMenuItem(string id, Action execute, Func<bool>? canExecute = null,
        Func<string?>? unavailableReason = null, Func<string>? label = null, bool showShortcut = true) =>
        CreateMenuItem(id, execute, canExecute, unavailableReason, label, showShortcut, null);

    internal static MenuItem CreateMenuItem(string id, Action execute, Func<bool>? canExecute,
        Func<string?>? unavailableReason, Func<string>? label, bool showShortcut, string? keyContext)
    {
        var item = new MenuItem { Command = new DelegateCommand(execute, canExecute) };
        Apply(item, id, unavailableReason, label, showShortcut, keyContext);
        item.IsEnabled = canExecute?.Invoke() ?? true;
        return item;
    }

    public static NativeMenuItem CreateNativeMenuItem(string id, Action execute, Func<bool>? canExecute = null,
        Func<string>? label = null, Func<string?>? shortcut = null)
    {
        var item = new NativeMenuItem { Command = new DelegateCommand(execute, canExecute) };
        Apply(item, id, label, shortcut);
        return item;
    }

    public static Button CreateButton(string id, Action execute, Func<bool>? canExecute = null,
        Func<string?>? unavailableReason = null, bool iconOnly = false, int iconSize = 16,
        bool iconWithLabel = false)
    {
        var button = new Button { Command = new DelegateCommand(execute, canExecute) };
        Apply(button, id, unavailableReason, iconOnly, iconSize, iconWithLabel);
        return button;
    }

    /// <param name="showShortcut">False for a menu whose surface does not run the command's default gesture (the reader's
    /// "Thread" menu offers commands whose shortcuts act in the lists): no gesture column and no shortcut in the tip.</param>
    public static void Apply(MenuItem item, string id, Func<string?>? unavailableReason = null, Func<string>? label = null,
        bool showShortcut = true) =>
        Apply(item, id, unavailableReason, label, showShortcut, null);

    internal static void ApplyStateful(MenuItem item, string id, Func<string> state, Func<string> label) =>
        Apply(item, id, null, label, true, null, state);

    private static void Apply(MenuItem item, string id, Func<string?>? unavailableReason, Func<string>? label,
        bool showShortcut, string? keyContext, Func<string>? state = null)
    {
        Track(item, id);
        Observe(item, () => Apply(item, id, unavailableReason, label, showShortcut, keyContext, state));
        var definition = CommandCatalog.Get(id);
        string visibleLabel = label?.Invoke() ?? CommandCatalog.Label(id);
        item.Header = visibleLabel;
        item.Icon = Icon(id, state: state?.Invoke());
        EffectiveShortcutBindings bindings = ShortcutService.Current;
        SetMenuGesture(item, showShortcut
            ? bindings.For(definition.Id).FirstOrDefault(gesture => keyContext == null || ShortcutHelp.ActsHere(id, gesture, keyContext, bindings))
            : null, bindings.Platform);
        string? reason = unavailableReason?.Invoke();
        var tip = showShortcut ? Tooltip(id, reason, visibleLabel, keyContext)
            : string.IsNullOrWhiteSpace(reason) ? visibleLabel : visibleLabel + " · " + reason;
        ToolTip.SetTip(item, tip);
        // A disabled entry explains itself: the reason is part of its tip and help text, so it must show while disabled.
        ToolTip.SetShowOnDisabled(item, true);
        AutomationProperties.SetName(item, visibleLabel);
        AutomationProperties.SetHelpText(item, tip);
    }

    /// <summary>A native menu entry. <paramref name="label"/> and <paramref name="shortcut"/> let the menu bar show its own
    /// title and only the chords it may advertise; both are read again whenever the bindings or the language change.
    /// Set <paramref name="applyIcon"/> to false when the caller owns its icon (such as the tray's platform-specific tones).
    /// Otherwise Icon borrows an immutable application-owned bitmap; callers must not dispose it.</summary>
    public static void Apply(NativeMenuItem item, string id, Func<string>? label = null, Func<string?>? shortcut = null, bool applyIcon = true)
    {
        Observe(item, () => Apply(item, id, label, shortcut, applyIcon));
        var definition = CommandCatalog.Get(id);
        string? display = shortcut != null ? shortcut() : CommandCatalog.ShortcutDisplay(id);
        item.Header = (label?.Invoke() ?? CommandCatalog.Label(id)) + (string.IsNullOrEmpty(display) ? "" : "  " + display);
        // Clipboard import is a Downloads shortcut. The native tray action remains
        // explicit and must not register an application-wide paste accelerator.
        item.Gesture = null; // Routed context checks own execution; native accelerators cannot enforce them.
        if (applyIcon)
        {
            Bitmap icon = NativeIcon(id);
            if (!ReferenceEquals(item.Icon, icon)) item.Icon = icon;
        }
    }

    /// <summary>Applies a shared catalog native menu icon (re-applied on theme/binding refreshes) without replacing the caller's label.</summary>
    internal static void ApplyNativeIcon(NativeMenuItem item, string id)
    {
        Observe(item, () => ApplyNativeIcon(item, id));
        Bitmap icon = NativeIcon(id);
        if (!ReferenceEquals(item.Icon, icon)) item.Icon = icon;
    }

    public static void Apply(Button button, string id, Func<string?>? unavailableReason = null,
        bool iconOnly = false, int iconSize = 16, bool iconWithLabel = false, string? keyContext = null)
    {
        Track(button, id);
        Observe(button, () => Apply(button, id, unavailableReason, iconOnly, iconSize, iconWithLabel, keyContext));
        PresentButton(button, id, unavailableReason, iconOnly, iconSize, iconWithLabel, keyContext);
    }

    // The owning view routes this key from its working control. A visible sibling's button must never claim it.
    internal static void ApplyLocallyRoutedButton(Button button, string id)
    {
        Observe(button, () => ApplyLocallyRoutedButton(button, id));
        PresentButton(button, id, null, iconOnly: false, iconSize: 16, iconWithLabel: true);
    }

    private static void PresentButton(Button button, string id, Func<string?>? unavailableReason,
        bool iconOnly, int iconSize, bool iconWithLabel, string? keyContext = null)
    {
        string label = CommandCatalog.Label(id);
        button.Classes.Set("command-icon", iconOnly || iconWithLabel);
        if (iconOnly || iconWithLabel)
            ApplyButtonContent(button, id, iconSize, iconWithLabel ? CompactLabel(id) : null);
        else
        {
            ButtonContents.Remove(button);
            button.Content = label;
        }
        string tip = Tooltip(id, unavailableReason?.Invoke(), keyContext: keyContext);
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetHelpText(button, tip);
    }

    /// <summary>Uses a context-specific visible label while retaining the catalog icon and shortcut.</summary>
    public static void ApplyLabeled(Button button, string id, string visibleLabel, int iconSize = 16) =>
        ApplyLabeled(button, id, visibleLabel, null, iconSize);

    internal static void ApplyLabeled(Button button, string id, string visibleLabel, Func<string, string>? describe,
        int iconSize = 16, string? keyContext = null, bool wrapLabel = false)
    {
        Track(button, id);
        Observe(button, () => ApplyLabeled(button, id, visibleLabel, describe, iconSize, keyContext, wrapLabel));
        button.Classes.Set("command-icon", true);
        ApplyButtonContent(button, id, iconSize, visibleLabel, wrapLabel);
        string tip = CommandCatalog.ShortcutTooltipDisplay(id, keyContext) is string shortcut
            ? visibleLabel + " · " + shortcut : visibleLabel;
        tip = describe?.Invoke(tip) ?? tip;
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, visibleLabel);
        AutomationProperties.SetHelpText(button, tip);
    }

    private static void ApplyButtonContent(Button button, string id, int iconSize, string? label, bool wrapLabel = false)
    {
        bool withLabel = label != null;
        if (ButtonContents.TryGetValue(button, out ButtonContent? current)
            && current.Id == id && current.Size == iconSize && current.WithLabel == withLabel && current.WrapLabel == wrapLabel
            && ReferenceEquals(button.Content, current.Root))
        {
            if (current.Label != null) current.Label.Text = label;
            return;
        }

        TextBlock? text = withLabel
            ? new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } : null;
        Control content = ButtonIcon(id, iconSize, text);
        if (text != null && wrapLabel)
        {
            content = WrappingIconLabel(content, text);
        }
        else if (text != null)
        {
            StackPanel panel = new()
            {
                Orientation = Orientation.Horizontal,
                Classes = { "command-icon-label" },
                VerticalAlignment = VerticalAlignment.Center,
                Children = { content, text }
            };
            panel.SetValue(StackPanel.SpacingProperty, 4, Avalonia.Data.BindingPriority.Style);
            content = panel;
        }
        button.Content = content;
        ButtonContents.Remove(button);
        ButtonContents.Add(button, new ButtonContent(id, iconSize, withLabel, wrapLabel, content, text));
    }

    private static Grid WrappingIconLabel(Control icon, TextBlock label)
    {
        label.TextWrapping = TextWrapping.Wrap;
        label.TextAlignment = TextAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 1);
        return new Grid
        {
            ColumnDefinitions = new("Auto,*"),
            ColumnSpacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, label }
        };
    }

    private static string CompactLabel(string id)
    {
        return id switch
        {
            "reader.close" => MeowChan.Desktop.Localization.Texts.T("command.reader.close.compact"),
            "reader.expand" => MeowChan.Desktop.Localization.Texts.T("command.reader.expand.compact"),
            "gallery.open" => MeowChan.Desktop.Localization.Texts.T("command.gallery.open.compact"),
            "window.fullscreen" => MeowChan.Desktop.Localization.Texts.T("command.window.fullscreen.compact"),
            "reader.history-back" => MeowChan.Desktop.Localization.Texts.T("command.reader.history-back.compact"),
            "reader.history-forward" => MeowChan.Desktop.Localization.Texts.T("command.reader.history-forward.compact"),
            _ => CommandCatalog.Label(id)
        };
    }

    public static void Refresh(MenuItem item)
    {
        // Live menu eligibility also changes counts and unavailable explanations.
        // Refresh in place without invalidating the existing shortcut observer:
        // only a published shortcut snapshot consumes that registration.
        if (Presentations.TryGetValue(item, out RefreshCallback? presentation))
            presentation.Refresh();
        if (item.Command is not DelegateCommand command) return;
        item.IsEnabled = command.CanExecute(null);
        command.RaiseCanExecuteChanged();
    }
    public static void Refresh(Button button)
    {
        if (button.Command is not DelegateCommand command) return;
        button.IsEnabled = command.CanExecute(null);
        command.RaiseCanExecuteChanged();
    }
    public static void Refresh(NativeMenuItem item) => (item.Command as DelegateCommand)?.RaiseCanExecuteChanged();

    /// <summary>
    /// The tooltip of a command: line 1 is "Label · shortcut" (the label alone without a key), line 2 the page description or specific scope and the
    /// reason it is unavailable, joined by " · " (HB1: no more row of four middle dots). The tooltip style wraps a line that is still too
    /// long at 360 dip; a command without a hint or reason has one line. The shortcut names every effective gesture; <paramref name="keyContext"/> is the execution context
    /// of the control that shows the tip, for a command that runs in several (a default that gave way there is not named).
    /// </summary>
    public static string Tooltip(string id, string? unavailableReason = null, string? visibleLabel = null, string? keyContext = null)
    {
        string label = visibleLabel ?? CommandCatalog.Label(id);
        string? shortcut = CommandCatalog.ShortcutTooltipDisplay(id, keyContext);
        string headline = shortcut is null ? label : label + " · " + shortcut;
        List<string> notes = [];
        if (MainPageOrder.Contains(id) || id == "navigation.settings")
            notes.Add(Localization.Texts.T("command." + id + ".tip"));
        else if (!CommandCatalog.HasGenericScope(id) && CommandCatalog.ScopeHint(id) is string scope)
            notes.Add(scope);
        if (CommandCatalog.DialogHint(id) is string dialog) notes.Add(dialog);
        if (!string.IsNullOrWhiteSpace(unavailableReason)) notes.Add(unavailableReason);
        return notes.Count == 0 ? headline : headline + "\n" + string.Join(" · ", notes);
    }

    /// <summary>The first line of <see cref="Tooltip"/> only ("Label · shortcut"), for a text that lists several commands in one line.</summary>
    internal static string TooltipHeadline(string id, string? visibleLabel = null)
    {
        string tip = Tooltip(id, null, visibleLabel);
        int lineBreak = tip.IndexOf('\n');
        return lineBreak < 0 ? tip : tip[..lineBreak];
    }

    public static Control Icon(string id, int size = 16, string? state = null) =>
        IconFromKey(CommandCatalog.IconForState(id, state), size);

    /// <summary>
    /// A catalog icon by its file name (<c>sliders</c>, <c>refresh-cw</c>) for a control that has no command of its own. Needs the
    /// platform's asset loader, so owners create it when they are shown. It follows the foreground of the control that holds it.
    /// </summary>
    public static Control NamedIcon(string icon, int size = 16) => IconFromKey(icon, size);

    /// <summary>
    /// The catalog mask <paramref name="icon"/> (a file name of Assets/icons/feather/masks, e.g. "search") as a themed icon. This is the one
    /// place that colours a catalog icon: it is drawn in the text colour of the surface that holds it (the inherited foreground), so an icon
    /// on an accent surface, in a badge, a checked toggle or a disabled button has the colour of the text beside it in Light and Dark. It was
    /// the fixed Workspace.Text, which left a dark icon beside white text on the accent (Tom, 26.11.2026).
    /// </summary>
    internal static Control IconFromKey(string icon, int size = 16, bool deferMask = false)
    {
        var mask = new ImageBrush { Stretch = Stretch.Uniform };
        var visual = new Border
        {
            Width = size,
            Height = size,
            OpacityMask = mask,
            IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(visual, AccessibilityView.Raw);
        visual.Bind(Border.BackgroundProperty, visual.GetObservable(TextElement.ForegroundProperty));
        if (deferMask)
        {
            // Menu items can reserve the icon column before the rendering platform is available.
            visual.AttachedToVisualTree += LoadMask;

            void LoadMask(object? sender, VisualTreeAttachmentEventArgs e)
            {
                mask.Source = IconMask(icon);
                visual.AttachedToVisualTree -= LoadMask;
            }
        }
        else mask.Source = IconMask(icon);
        MenuIcons.Record(visual, icon);
        return visual;
    }

    internal static Bitmap IconMask(string icon)
    {
        lock (IconMasks)
        {
            if (IconMasks.TryGetValue(icon, out Bitmap? bitmap)) return bitmap;
            try
            {
                using Stream stream = AssetLoader.Open(new Uri(IconUri(icon)));
                bitmap = new Bitmap(stream);
            }
            catch (IOException error)
            {
                // A name without a mask file is a bug of the caller (the icon-catalog guard test fails for it), but it must not take a page
                // down: the icon stays empty (a fully transparent mask) and the missing name is logged once.
                Serilog.Log.Warning(error, "The icon mask {Icon} does not exist in the catalog; an empty icon is shown instead.", icon);
                bitmap = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            }
            IconMasks.Add(icon, bitmap);
            return bitmap;
        }
    }

    /// <summary>
    /// Shows the catalog icon <paramref name="icon"/> before the text of a button whose content is a string, without replacing that
    /// string: the content template draws the icon and the text, so code that sets or reads <c>Content</c> keeps working and every
    /// action of a toolbar carries an icon (the Reader toolbar rule) whatever sets its label. A button that holds a control as
    /// content (a button of <see cref="ApplyLabeled"/>) is not templated.
    /// </summary>
    internal static void ShowIconBeforeText(ContentControl control, string icon, int size = 16, bool closeWhenChecked = false,
        IObservable<bool>? showLabel = null, bool wrapLabel = false)
    {
        if (control is Button button) MeowChan.Desktop.Controls.IconButtons.Record(button, icon);
        control.ContentTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<object>((content, _) =>
        {
            TextBlock text = new() { Text = content?.ToString(), VerticalAlignment = VerticalAlignment.Center };
            if (showLabel != null) text.Bind(Visual.IsVisibleProperty, showLabel);
            Control visual = ButtonIcon(icon, size, text, byKey: true);
            if (wrapLabel) return WrappingIconLabel(visual, text);
            StackPanel panel = new()
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { visual, text }
            };
            // F17: a toggle tool shows a small x inside its own button while it is on (the bar it opened closes with it).
            if (closeWhenChecked)
            {
                Avalonia.Controls.Shapes.Path close = MeowChan.Desktop.Controls.WorkspaceIcons.Create(MeowChan.Desktop.Controls.WorkspaceIcons.CloseSmall);
                close.Margin = new Thickness(4, 0, 0, 0);
                close.VerticalAlignment = VerticalAlignment.Center;
                close.Name = "ToolActiveClose";
                // Follows the owner's IsChecked through the captured button (no ancestor lookup, which is not resolvable while the template
                // content is still detached); the subscription ends with the content (a new label builds a new content).
                Avalonia.Controls.Primitives.ToggleButton owner = (Avalonia.Controls.Primitives.ToggleButton)control;
                close.IsVisible = owner.IsChecked == true;
                WeakReference<Avalonia.Controls.Shapes.Path> weak = new(close);
                void Follow(object? sender, AvaloniaPropertyChangedEventArgs e)
                {
                    if (e.Property != Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty) return;
                    if (weak.TryGetTarget(out Avalonia.Controls.Shapes.Path? target)) target.IsVisible = owner.IsChecked == true;
                    else owner.PropertyChanged -= Follow; // a rebuilt content replaced this one
                }
                owner.PropertyChanged += Follow;
                panel.Children.Add(close);
            }
            return panel;
        });
    }

    /// <summary>
    /// <see cref="ShowIconBeforeText"/> once: for a button whose string label is set again with every language refresh, so the template
    /// is not rebuilt each time and a template that is already there (an icon chosen earlier) stays.
    /// </summary>
    internal static void EnsureIconBeforeText(ContentControl control, string icon, int size = 16, bool wrapLabel = false)
    {
        if (control.ContentTemplate == null) ShowIconBeforeText(control, icon, size, wrapLabel: wrapLabel);
    }

    internal static Control ButtonIcon(string id, int size, TextBlock? label = null, bool byKey = false)
    {
        Border icon = (Border)(byKey ? IconFromKey(id, size) : Icon(id, size));
        // Follow the rendered label, including Semi's TextBlock-specific disabled
        // opacity. Icon-only content inherits the presenter's state foreground.
        if (label != null) FollowLabel(icon, label);
        return icon;
    }

    /// <summary>
    /// A catalog icon in a theme colour of its own instead of the text colour: the favourite heart (<c>Workspace.Favorite</c>) and the rating
    /// star (<c>Workspace.Rating</c>) where they are catalog masks.
    /// </summary>
    internal static Control TintedIcon(string icon, int size, string token)
    {
        Control visual = IconFromKey(icon, size);
        visual[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(token);
        return visual;
    }

    /// <summary>Draws <paramref name="icon"/> in the colour of the text it stands beside, when that text has a colour of its own (muted, a state style).</summary>
    internal static Control FollowLabel(Control icon, TextBlock label)
    {
        icon.Bind(Border.BackgroundProperty, label.GetObservable(TextBlock.ForegroundProperty));
        return icon;
    }

    public static string IconUri(string icon) => "avares://MeowChan/Assets/icons/feather/masks/" + icon + ".png";

    internal static bool UseDarkNativeIcons(bool isMacOS, PlatformThemeVariant? platformTheme, Avalonia.Styling.ThemeVariant? appTheme) =>
        isMacOS && platformTheme is { } system
            ? system == PlatformThemeVariant.Dark
            : MeowChan.Desktop.Theming.ThemePreference.IsDark(appTheme);

    internal static void RefreshNativeIcon(NativeMenuItem item, string id)
    {
        Bitmap icon = NativeIcon(id);
        if (!ReferenceEquals(item.Icon, icon)) item.Icon = icon;
    }

    private static Bitmap NativeIcon(string id)
    {
        string maskName = CommandCatalog.Get(id).Icon;
        bool dark = UseDarkNativeIcons(OperatingSystem.IsMacOS(),
            Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant,
            Application.Current?.ActualThemeVariant);
        lock (NativeIcons)
        {
            if (NativeIcons.TryGetValue((maskName, dark), out Bitmap? cached)) return cached;
            using Stream source = AssetLoader.Open(new Uri(IconUri(maskName)));
            using SKBitmap mask = SKBitmap.Decode(source);
            byte tone = dark ? (byte)240 : (byte)30;
            for (int y = 0; y < mask.Height; y++)
                for (int x = 0; x < mask.Width; x++)
                    mask.SetPixel(x, y, new SKColor(tone, tone, tone, mask.GetPixel(x, y).Alpha));
            using SKImage image = SKImage.FromBitmap(mask);
            using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
            using Stream output = png.AsStream();
            Bitmap icon = new(output);
            NativeIcons.Add((maskName, dark), icon);
            return icon;
        }
    }

    internal static void BindExisting(Control control, string id, bool preserveHelp = false)
    {
        if (Actions.TryGetValue(control, out var current) && current.Id == id)
        {
            if (!preserveHelp || current.PreserveHelp) return;
            // A richer owner binding may be installed after a generic adapter. Rebind
            // the observer policy without touching the existing Name/Help binding.
        }
        Track(control, id, preserveHelp);
        void RefreshHint()
        {
            string tip = Tooltip(id);
            ToolTip.SetTip(control, tip);
            if (!preserveHelp) AutomationProperties.SetHelpText(control, tip);
            Observe(control, RefreshHint);
        }
        RefreshHint();
    }

    /// <summary>Continuation of the owning context's routed handler for visible actions without custom key logic.
    /// Invokes the existing button/menu executor. Multiple contextual targets require an explicit registration.</summary>
    public static bool RouteVisibleActions(Control context, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || CommandRouter.IsNativeInput(e.Source, e.Key)
            || !CommandRouter.IsRoutingContextActive(context, e.Source)) return false;
        LegacyCommandAdapters.Register(context);
        var controls = context.GetVisualDescendants().Prepend(context).OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && Actions.TryGetValue(c, out var a) && !CommandRouter.HasExplicitRegistration(a.Id, context) && Matches(e, a.Id))
            .Where(c => c is Button or MenuItem or ComboBox or TabItem or Expander or Ursa.Controls.ClosableTag).ToArray();
        // R2 of the work views: a matching action the view or a narrow window moved off its bar keeps its shortcut.
        if (controls.Length == 0) return MeowChan.Desktop.WorkViews.WorkViewShortcuts.RouteReduced(context, e);
        Control? focused = controls.FirstOrDefault(c => e.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(c));
        // Do not invent a target when several per-post/per-media actions are materialized.
        if (focused == null && (controls.Length > 1 || controls[0] is Ursa.Controls.ClosableTag))
        { e.Handled = true; return true; }
        var target = focused ?? controls[0];
        e.Handled = true;
        if (!target.IsEffectivelyEnabled) return true;
        InvokeExistingControl(target);
        return true;
    }
    /// <summary>
    /// Whether a visible-action command of <paramref name="context"/> matches <paramref name="e"/> only behind <paramref name="host"/>, which is
    /// hidden now (the auto-hidden overlay footer): the owner shows it before <see cref="RouteVisibleActions"/> looks for visible controls.
    /// </summary>
    internal static bool HasActionBehind(Control context, Control host, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || host.IsEffectivelyVisible || CommandRouter.IsNativeInput(e.Source, e.Key)) return false;
        return host.GetVisualDescendants().OfType<Control>().Any(c => c.IsVisible && c is Button or MenuItem or ComboBox or TabItem or Expander
            && Actions.TryGetValue(c, out var a) && !CommandRouter.HasExplicitRegistration(a.Id, context) && Matches(e, a.Id));
    }
    internal static bool RouteMenuAction(ContextMenu menu, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || CommandRouter.IsNativeInput(e.Source, e.Key)) return false;
        var matches = menu.Items.OfType<MenuItem>().Where(item => Actions.TryGetValue(item, out var a) && Matches(e, a.Id)).ToArray();
        if (matches.Length == 0) return false;
        e.Handled = true;
        if (matches.Length == 1 && matches[0].IsEnabled) InvokeExistingControl(matches[0]);
        return true;
    }
    /// <summary>The catalog command a control presents (Apply/ApplyLabeled/BindExisting), if any.</summary>
    internal static string? ActionId(Control control) => Actions.TryGetValue(control, out var action) ? action.Id : null;

    /// <summary>Runs a control's existing executor exactly as a routed shortcut would.</summary>
    internal static void InvokeAction(Control target) => InvokeExistingControl(target);

    private static void InvokeExistingControl(Control target)
    {
        switch (target)
        {
            case Button button when button.Command != null:
                if (button.Command.CanExecute(button.CommandParameter)) button.Command.Execute(button.CommandParameter);
                break;
            case ToggleButton toggle:
                toggle.IsChecked = toggle.IsChecked != true;
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); break;
            case Button button: button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); break;
            case MenuItem item when item.Command != null:
                if (item.Command.CanExecute(item.CommandParameter)) item.Command.Execute(item.CommandParameter);
                break;
            case MenuItem item:
                if (item.ItemCount > 0) item.IsSubMenuOpen = true;
                else item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); break;
            case Ursa.Controls.ClosableTag tag:
                if (tag.Command?.CanExecute(null) == true) tag.Command.Execute(null);
                break;
            case ComboBox combo: combo.Focus(); combo.IsDropDownOpen = true; break;
            case TabItem tab: tab.IsSelected = true; tab.Focus(); break;
            case Expander expander: expander.IsExpanded = !expander.IsExpanded; break;
        }
    }

    /// <summary>Resolves the same platform gesture used by menu and help presentations.</summary>
    internal static void SetMenuGesture(MenuItem item, ShortcutGesture? gesture, ShortcutPlatform platform)
    {
        item.InputGesture = gesture?.Resolve(platform);
        MenuShortcutText.SetText(item, gesture?.Display(platform));
    }

    public static bool Matches(KeyEventArgs e, string id)
    {
        if (ShortcutService.IsCapturing) return false;
        if (CommandRouter.IsNativeInput(e.Source, e.Key) && !AllowsInputShortcut(id, e)) return false;
        return ShortcutService.Current.Matches(e, id);
    }

    // The caller first checks the active gallery/window/dialog context. Only these two
    // owned transport controls opt into media navigation/volume; generic sliders stay native.
    internal static bool MatchesGalleryTransport(KeyEventArgs e, string id, Control seek, Control volume)
    {
        if (e.Handled || ShortcutService.IsCapturing) return false;
        bool transportAction = id is "gallery.previous" or "gallery.next" or "video.volume-up" or "video.volume-down"
            or "video.seek-back" or "video.seek-forward" or "video.seek-back-far" or "video.seek-forward-far";
        if (transportAction && e.Source is Visual visual)
        {
            foreach (var parent in visual.GetSelfAndVisualAncestors())
            {
                // Stop at the actual owned slider before applying native-input policy:
                // the slider itself intentionally reserves these keys from generic routing.
                if (ReferenceEquals(parent, seek) || ReferenceEquals(parent, volume))
                    return ShortcutService.Current.Matches(e, id);
                // Check each nearer node, not IsNativeInput(source): that predicate also
                // sees the owned slider above decorative template children.
                if (PointerFocusReclaim.IsTextInput(parent) || parent is ScrollBar or MenuItem)
                    return false;
                if (parent is Slider && (e.Key is Key.Left or Key.Right or Key.Up or Key.Down
                    or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Enter or Key.Escape))
                    return false;
                if (parent is SelectableTextBlock text && text.SelectionStart != text.SelectionEnd)
                    return false;
                if ((e.Key is Key.Enter or Key.Space) && (parent is Button or Ursa.Controls.ClosableTag or Ursa.Controls.Rating or Expander))
                    return false;
                if ((e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
                    && (parent is SelectingItemsControl or DataGrid))
                    return false;
            }
        }
        return Matches(e, id);
    }

    /// <summary>A gesture that types no text: a function key or a chord with Ctrl/⌘. A bare letter, a Shift or Alt+letter (AltGr) stays text.</summary>
    internal static bool IsTextSafeChord(KeyEventArgs e) =>
        e.Key >= Key.F1 && e.Key <= Key.F24 || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;

    /// <summary>The commands that move between the main pages (and pause everything): the window's own, with no meaning inside a text field, so a
    /// chord that types no text reaches them there too (Ctrl+3 in the search box opens Media). Their page footer shows these chords.</summary>
    internal static bool IsShellNavigationCommand(string id) =>
        MainPageOrder.Contains(id) || MainPageOrder.StatusSegmentCommandIds.Contains(id, StringComparer.Ordinal)
        || id is "navigation.plugins" or "session.pause";

    private static bool AllowsInputShortcut(string id, KeyEventArgs e)
    {
        bool functionKey = e.Key >= Key.F1 && e.Key <= Key.F24;
        bool primaryModifier = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (IsShellNavigationCommand(id) && IsTextSafeChord(e)) return true;
        if (id is "window.close" or "window.minimize" && e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return true;
        // macOS full screen (⌃⌘F) and help (⌘?) have no F-key: two or more modifiers, one of them Ctrl/⌘, cannot be typed text.
        bool chorded = primaryModifier && System.Numerics.BitOperations.PopCount(
            (uint)(e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt | KeyModifiers.Shift))) >= 2;
        return (id is "input.focus-url" or "input.focus-search" or "input.focus-download-search" or "input.focus-media-search" or "input.focus-settings-search" or "input.focus-diagnostics-search" or "navigation.settings")
            && (primaryModifier || functionKey)
            || (id is "window.fullscreen" or "viewer.shortcut-help") && (functionKey || chorded);
    }

    public static KeyGesture? Gesture(string id) => Gesture(CommandCatalog.Get(id));
    private static KeyGesture? Gesture(CommandDefinition definition) =>
        ShortcutService.Current.For(definition.Id).FirstOrDefault()?.Resolve(ShortcutService.Current.Platform);

}

public sealed class DelegateCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;
    public void Execute(object? parameter)
    {
        if (CanExecute(parameter)) execute();
    }
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
