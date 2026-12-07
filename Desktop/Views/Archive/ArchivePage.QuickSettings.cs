using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// The reader's settings popover (R7, RL1): the gear "Settings" of the reader toolbar opens one popover with the view switches of this
// session (the former View menu), the display options readers reach for most often, and "All reader settings" at the bottom. The fields
// are those of ReaderQuickSettings (the same settings as the settings page); the shell supplies how a change is saved
// (QuickSettingsHost), this page supplies the session rows (QuickSettingsSession). The popover exists from the first use on.
public partial class ArchivePage
{
    private QuickSettingsPopover? _readerQuickSettings;
    private QuickSettingsSession? _readerSettingsSession;
    private readonly ReaderSettingsDot _readerSettingsDot = new();

    /// <summary>How the popover reads and saves the settings; set by the shell. Without it the gear does nothing.</summary>
    internal QuickSettingsHost? QuickSettingsHost { get; set; }

    internal bool IsQuickSettingsOpen => _readerQuickSettings?.IsOpen == true;
    internal QuickSettingsPopover? ReaderQuickSettings => _readerQuickSettings;
    /// <summary>The session rows the popover shows (what a bare page or the post filters being absent leaves out is not in the list).</summary>
    internal QuickSettingsSession ReaderSettingsSession => _readerSettingsSession ??= new QuickSettingsSession
    {
        Items = ReaderSettingsSessionItems,
        ActiveCount = () => _readerView.ActiveCount,
        Reset = () => { if (!_ended) _readerView.Reset(); }
    };
    /// <summary>The gear is marked: a switch of the session's view is on (smoke and test seam).</summary>
    internal bool IsReaderSettingsMarked => _readerSettingsDot.Active;

    /// <summary>Opens (or, when open, closes) the reader's settings under the gear; under "More" when the gear is folded away.</summary>
    internal void OpenReaderQuickSettings()
    {
        if (_ended || IsReaderDialogOpen || QuickSettingsHost is not { } host) return;
        if (DismissReaderQuickSettings()) return;
        _readerQuickSettings ??= CreateReaderQuickSettings(host);
        Control anchor = ToolbarPopupAnchor(ReaderSettingsOpen, ReaderToolbar, ReaderToolbar);
        if (ReferenceEquals(anchor, ReaderToolbar.More)) ReaderToolbar.More!.IsChecked = false;
        _readerQuickSettings.Flyout.OverlayInputPassThroughElement = anchor;
        _readerQuickSettings.Show(anchor);
    }

    private QuickSettingsPopover CreateReaderQuickSettings(QuickSettingsHost host)
    {
        QuickSettingsPopover popover = new(QuickSettingsSurfaces.Get(QuickSettingsSurfaces.Reader), host,
            "ReaderQuickSettings", ReaderSettingsSession, restoreContentFocus: RestoreReaderSettingsFocus);
        popover.Flyout.Opened += (_, _) => Present(true);
        popover.Flyout.Closed += (_, _) => Present(false);
        popover.Surface.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || ShortcutService.IsCapturing || ReaderInputIsComposing(e.Source)
                || !(CommandBindings.IsTextSafeChord(e) || !CommandRouter.IsNativeInput(e.Source, e.Key))
                || !ShortcutService.Current.Matches(e, "reader.quick-settings")) return;
            e.Handled = DismissReaderQuickSettings();
        }, RoutingStrategies.Bubble);
        return popover;

        void Present(bool open)
        {
            PopupToggle.Present(ReaderSettingsOpen, open);
            if (ReferenceEquals(popover.Flyout.Target, ReaderToolbar.More) && ReaderToolbar.More is { } more)
                PopupToggle.Present(more, open);
        }
    }

    private void RestoreReaderSettingsFocus(Control anchor, NavigationMethod method) =>
        ReturnFocusFromToolbarPopup(anchor, ReaderToolbar, ArchiveReaderPane, () =>
        {
            if (!anchor.IsEffectivelyVisible || !anchor.Focus(method)) FocusSelectedPostOrList(method);
        });

    internal Action CaptureReaderSettingsReturn(Func<bool> isShown)
    {
        ReaderAnchor? anchor = CaptureReaderAnchor();
        int contentRequest = _contentRequest;
        bool Current() => !_ended && contentRequest == _contentRequest && isShown();
        return () => OpenActions.Start(async () =>
        {
            if (!Current()) return;
            if (anchor != null) await RestoreReaderAnchorAsync(anchor, restoreFocus: false, stillRequested: Current, preserveTab: true);
            if (!Current()) return;
            if (ArchiveReferencesTab.IsSelected) ArchiveReferences.Focus();
            else FocusSelectedPostOrList();
            EnsureLargeReaderFocus();
        }, "reader.settings.return");
    }

    private bool DismissReaderQuickSettings()
    {
        if (_readerQuickSettings is not { IsOpen: true } popover) return false;
        popover.Hide();
        return true;
    }

    private void OnReaderSettingsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => OpenReaderQuickSettings();

    /// <summary>
    /// S4 F3: saves what the reader popover and the font steps (Ctrl+wheel, Ctrl+Plus/Minus/0) still wait to save, without their pause;
    /// completes when both have nothing waiting or running. The shell calls it at the start of the shutdown, before anything closes,
    /// and waits for it with the final preferences. Never throws: a failed save is reported by the applier and dropped, as always.
    /// </summary>
    internal Task FlushQuickSettingsAsync()
    {
        try
        {
            return Task.WhenAll(_readerQuickSettings?.Surface.FlushAsync() ?? Task.CompletedTask,
                _readerFontApplier?.FlushAsync() ?? Task.CompletedTask);
        }
        catch (Exception error) { return Task.FromException(error); }
    }

    private void CloseQuickSettings()
    {
        _readerQuickSettings?.Dispose();
        _readerQuickSettings = null;
    }

    // The former View menu's entries as the popover's session rows: the same options (and the same shortcuts), enabled by the same rule.
    private System.Collections.Generic.IReadOnlyList<QuickSettingsSessionItem> ReaderSettingsSessionItems() =>
        OrderedViewOptions().Select(option => new QuickSettingsSessionItem(option.CommandId, option.IsChecked,
            () => { if (!_ended) option.Toggle(); },
            () => !_ended && !IsFilenameSearchOpen && (option.IsEnabled?.Invoke() ?? true),
            option.Note)).ToArray();

    /// <summary>The popover and the gear read the session's state again (a switch changed, a thread was opened).</summary>
    private void RefreshReaderSettings()
    {
        if (_ended) return;
        _readerSettingsSession?.RaiseChanged();
        UpdateReaderSettingsButton();
    }

    // The gear carries a dot while a view filter of the session is on, so an active filter stays visible with the popover closed (R6).
    private void UpdateReaderSettingsButton()
    {
        bool marked = !_readerView.IsDefault;
        string label = Texts.T("settings.reader.display");
        string? tip = marked ? Texts.T("reader.settings.active") : null;
        Button button = ReaderSettingsOpen;
        if (!Equals(button.Content, label)) button.Content = label;
        if (!Equals(ToolTip.GetTip(button), tip)) ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, marked ? label + ", " + Texts.T("reader.settings.active") : label);
        Avalonia.Automation.AutomationProperties.SetHelpText(button, tip);
        PopupToggle.Present(button, IsQuickSettingsOpen);
        _readerSettingsDot.Active = marked;
    }

    // The gear carries the accent dot over its corner, followed by the label and menu chevron.
    // The template keeps the button's Content a plain string like the other toolbar buttons.
    private void InitializeReaderSettingsButton()
    {
        Button button = ReaderSettingsOpen;
        PopupToggle.Prepare(button);
        button.Focusable = true;
        const string icon = "settings";
        MeowChan.Desktop.Controls.IconButtons.Record(button, icon);
        button.ContentTemplate = new FuncDataTemplate<object>((content, _) =>
        {
            TextBlock text = new() { Text = content?.ToString(), VerticalAlignment = VerticalAlignment.Center };
            Ellipse dot = new()
            {
                Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = new TranslateTransform(4, -2), IsHitTestVisible = false, // over the gear's corner without a negative margin
                Name = "ReaderSettingsDot"
            };
            dot[!Shape.FillProperty] = new DynamicResourceExtension("Workspace.Accent");
            dot.Bind(Visual.IsVisibleProperty, new Binding(nameof(ReaderSettingsDot.Active)) { Source = _readerSettingsDot });
            Grid mark = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            mark.Children.Add(CommandBindings.ButtonIcon(icon, 16, text, byKey: true));
            mark.Children.Add(dot);
            return new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.IconTextGap, VerticalAlignment = VerticalAlignment.Center,
                Children = { mark, text, WorkspaceIcons.CreateMenuChevron(text) }
            };
        });
    }

    /// <summary>The bindable state of the gear's dot.</summary>
    internal sealed class ReaderSettingsDot : INotifyPropertyChanged
    {
        private bool _active;
        public bool Active
        {
            get => _active;
            set
            {
                if (_active == value) return;
                _active = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Active)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
