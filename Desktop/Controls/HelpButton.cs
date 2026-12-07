using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// HB1: the one help button of the workspace. A flat 32 dip high control (<c>help-round</c> in WorkspaceStyles.axaml: no outline at rest, the
/// rounded hover pill of the other icon buttons) with the drawn plain question mark (<see cref="WorkspaceIcons.Help"/>) and no text, never a
/// font glyph and never a circled icon (UX review: the "?" in a circle was ugly). The class name is historical. It opens a <see cref="HelpPopover"/> with the structured text of <see cref="HelpKey"/>
/// (<c>&lt;key&gt;.title</c>, <c>.p1..</c>, <c>.li1..</c>; see <see cref="HelpContent.FromKeys"/>) or of <see cref="Source"/>.
/// The accessible name is "Help: &lt;title&gt;"; the popover text is also the help text of the button, so assistive technology reads it
/// without opening the popover. Name, tooltip and help text follow the language while the button is shown. The icon is a drawn path
/// like the close and more icons of the header; its geometry is built when the button is shown.
/// </summary>
public sealed class HelpButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    public static readonly StyledProperty<string?> HelpKeyProperty = AvaloniaProperty.Register<HelpButton, string?>(nameof(HelpKey));
    public static readonly StyledProperty<bool> ShowFlyoutChevronProperty =
        AvaloniaProperty.Register<HelpButton, bool>(nameof(ShowFlyoutChevron));

    private readonly HelpPopover _popover = new();
    private string? _helpTextOverride;

    public HelpButton()
    {
        Classes.Add("help-round");
        _popover.Provider = Resolve;
        Flyout = _popover;
        Content = WorkspaceIcons.Create(WorkspaceIcons.Help);
        Refresh();
    }

    /// <summary>The catalog prefix of the popover text (<c>help.stats</c> reads <c>help.stats.title</c>, <c>help.stats.p1</c> ...).</summary>
    public string? HelpKey { get => GetValue(HelpKeyProperty); set => SetValue(HelpKeyProperty, value); }

    /// <summary>Shows a compact chevron beside the help icon.</summary>
    public bool ShowFlyoutChevron { get => GetValue(ShowFlyoutChevronProperty); set => SetValue(ShowFlyoutChevronProperty, value); }

    /// <summary>Content built in code instead of from <see cref="HelpKey"/> (a text that depends on the state of the page); asked every time it is needed.</summary>
    internal Func<HelpContent>? Source { get => _source; set { _source = value; Refresh(); } }
    private Func<HelpContent>? _source;

    /// <summary>A link under the popover text ("More in Help"); the owner decides where it leads.</summary>
    internal Action? More { get; set; }

    /// <summary>
    /// The help text of the button when it should not be the concatenated popover text (the Statistics page keeps its one-paragraph
    /// note for assistive technology); null uses <see cref="HelpContent.PlainText"/>. Call <see cref="Refresh"/> after a language change.
    /// </summary>
    internal string? HelpTextOverride { get => _helpTextOverride; set { _helpTextOverride = value; Refresh(); } }

    /// <summary>The popover (test and capture seam).</summary>
    internal HelpPopover Popover => _popover;

    internal void ShowMenuChevron()
    {
        Content = WorkspaceIcons.WithMenuChevron(WorkspaceIcons.Create(WorkspaceIcons.Help));
        Width = double.NaN;
    }

    /// <summary>The content in the active language, or null when neither <see cref="Source"/> nor <see cref="HelpKey"/> is set.</summary>
    internal HelpContent? Resolve() =>
        Source?.Invoke() is { } built ? built with { More = built.More ?? More }
        : string.IsNullOrEmpty(HelpKey) ? null : HelpContent.FromKeys(HelpKey, More);

    /// <summary>Applies name, tooltip and help text in the active language.</summary>
    internal void Refresh()
    {
        HelpContent? content = Resolve();
        if (content == null) return;
        string name = Texts.T("help.button.name", content.Title);
        ToolTip.SetTip(this, name);
        AutomationProperties.SetName(this, name);
        AutomationProperties.SetHelpText(this, _helpTextOverride ?? content.PlainText);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HelpKeyProperty) Refresh();
        if (change.Property == ShowFlyoutChevronProperty)
        {
            Classes.Set("flyout-chevron", ShowFlyoutChevron);
            Control icon = WorkspaceIcons.Create(WorkspaceIcons.Help);
            Content = ShowFlyoutChevron ? WorkspaceIcons.WithFlyoutChevron(icon, compact: true) : icon;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Texts.Changed += OnLanguageChanged;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Texts.Changed -= OnLanguageChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) { Avalonia.Threading.Dispatcher.UIThread.Post(Refresh); return; }
        Refresh();
        // An open popover shows the new language at once.
        if (_popover.IsOpen && Resolve() is { } content) _popover.Render(content);
    }
}
