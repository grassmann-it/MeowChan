using System;
using Avalonia.Layout;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Shared dialog chrome: the header and the local error strip stay on top, the action
/// footer stays at the bottom, and only the body scrolls between them.
/// </summary>
/// <remarks>
/// Layout only. Callers keep their own commands, drafts, focus and close semantics.
/// Part names are fixed so smoke checks can verify every dialog the same way; they are
/// not registered in a name scope, so several frames may live in one window.
/// <para>
/// Dialog language (modals plan MD1): the window comes from <see cref="DialogWindow"/> (kind, size step, fit), the
/// title stands in the title bar only and is never repeated here (owner decision E1). The header is for a real
/// subtitle or introduction and is left out otherwise (<c>header: null</c>); the actions come from
/// <see cref="DialogFooter"/> with the primary action right-most, and Escape from <see cref="DialogEscape"/>.
/// A dialog whose only action is Close may leave the footer out as well: × in the title bar closes it.
/// </para>
/// </remarks>
internal static class DialogFrame
{
    internal const string HeaderName = "DialogFrameHeader";
    internal const string ErrorStripName = "DialogFrameErrorStrip";
    internal const string BodyName = "DialogFrameBody";
    internal const string FooterName = "DialogFrameFooter";

    /// <summary>
    /// Builds the four-row frame. A footer that is not already a dialog footer is wrapped in one. Without a header the
    /// body (or the error strip) starts one header inset below the title bar; without a footer the body reaches the bottom.
    /// </summary>
    /// <param name="fillBody">
    /// The body gets exactly the height between header and footer instead of scrolling as a whole. For a body whose own
    /// list scrolls (and virtualizes): inside a vertically scrolling body such a list would be measured at infinite height.
    /// </param>
    /// <param name="bodyPadding">
    /// Optional inset around the body (e.g. <c>new Thickness(16, 0, 16, 16)</c>). Without a header the frame already leaves one
    /// header inset above the body, so a body that brings its own top inset (a 16 dip margin) stands 32 dip below the title bar: give the
    /// body the side and bottom inset only (<see cref="Body"/>, <c>Workspace.Inset.DialogBody</c> = 16,0,16,16).
    /// </param>
    /// <param name="subtitle">
    /// A plain introduction line for the header slot (<see cref="DialogSections.Subtitle(string)"/>), used when <paramref name="header"/> is
    /// null. It never repeats the window title (owner decision E1).
    /// </param>
    internal static Grid Build(Control? header, Control body, Control? footer, Control? errorStrip = null, bool fillBody = false,
        Thickness? bodyPadding = null, string? subtitle = null)
    {
        if (header == null && !string.IsNullOrWhiteSpace(subtitle)) header = DialogSections.Subtitle(subtitle);
        // A bare error text becomes the local strip, so it is neither unstyled nor permanently visible (LegacyTrashWindow).
        if (errorStrip is TextBlock bareText) errorStrip = ErrorStrip(bareText);
        if (bodyPadding is { } padding) body = new Border { Child = body, Padding = padding };
        ScrollViewer scroll = new()
        {
            Name = BodyName, Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = fillBody ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto
        };
        Grid layout = new() { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        if (header != null) layout.Children.Add(new Border
        {
            Name = HeaderName, Child = header,
            [!Border.PaddingProperty] = new DynamicResourceExtension("Workspace.Inset.DialogHeader")
        });
        else layout[!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogTop");
        if (errorStrip != null)
        {
            Border errorHost = new()
            {
                Name = ErrorStripName,
                [!Border.PaddingProperty] = new DynamicResourceExtension("Workspace.Inset.DialogError")
            };
            AttachErrorStrip(errorHost, errorStrip);
            Grid.SetRow(errorHost, 1); layout.Children.Add(errorHost);
        }
        Grid.SetRow(scroll, 2); layout.Children.Add(scroll);
        if (footer != null)
        {
            Border footerHost = footer is Border border && border.Classes.Contains("workspace-dialog-footer")
                ? border : new Border { Child = footer };
            footerHost.Name = FooterName;
            if (!footerHost.Classes.Contains("workspace-dialog-footer")) footerHost.Classes.Add("workspace-dialog-footer");
            Grid.SetRow(footerHost, 3); layout.Children.Add(footerHost);
        }
        KeyboardNavigation.SetTabNavigation(layout, KeyboardNavigationMode.Cycle);
        return layout;
    }

    /// <summary>
    /// The body inset of a dialog: <c>Workspace.Inset.DialogBody</c> (16 at the sides and the bottom, none above: the frame already
    /// leaves one inset below the title bar or the header). Put a body's content in it instead of giving the content a margin of its
    /// own, which doubled the top inset to 32 dip.
    /// </summary>
    internal static Border Body(Control content)
    {
        ArgumentNullException.ThrowIfNull(content);
        Border host = new() { Child = content };
        host.Classes.Add("workspace-dialog-body");
        return host;
    }

    /// <summary>
    /// Wraps an existing error text in the local strip. The strip is visible only while the
    /// text is non-empty. A height limit keeps long messages from pushing the footer away.
    /// Pass null for a short message that can remain in the frame's visual tree before it is shown.
    /// </summary>
    internal static Border ErrorStrip(TextBlock error, double? maxHeight = 120, TextBlock? reason = null)
        => ErrorStripCore(error, maxHeight, reason: reason);

    internal static Border ErrorStrip(TextBlock error, out ErrorDetails details, Button? retry = null, double? maxHeight = 120)
    {
        details = new ErrorDetails();
        return ErrorStripCore(error, maxHeight, details, retry);
    }

    internal static void AttachErrorStrip(Border host, Control strip)
    {
        host.Child = strip;
        // The host follows the strip so a hidden strip leaves no blank band above the body.
        host.IsVisible = strip.IsVisible;
        strip.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) host.IsVisible = strip.IsVisible; };
    }

    private static Border ErrorStripCore(TextBlock error, double? maxHeight, ErrorDetails? details = null, Button? retry = null,
        TextBlock? reason = null)
    {
        if (!error.Classes.Contains("workspace-error")) error.Classes.Add("workspace-error");
        if (error.TextWrapping == TextWrapping.NoWrap) error.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        Control content = error;
        if (reason != null)
            content = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { error, reason } };
        if (maxHeight is { } limit)
            content = new ScrollViewer { Content = content, MaxHeight = limit, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        if (details != null)
        {
            Grid layout = new()
            {
                RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = WorkspaceMetrics.Space8
            };
            StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space8, VerticalAlignment = VerticalAlignment.Top };
            if (retry != null) actions.Children.Add(retry);
            actions.Children.Add(details.Disclosure);
            Grid.SetColumn(actions, 1);
            Grid.SetRow(details.Content, 1);
            Grid.SetColumnSpan(details.Content, 2);
            layout.Children.Add(content);
            layout.Children.Add(actions);
            layout.Children.Add(details.Content);
            content = layout;
        }
        Border strip = new WorkspaceBanner
        {
            Child = content, ShowSeverityIcon = true, IsVisible = !string.IsNullOrWhiteSpace(error.Text)
        };
        error.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) strip.IsVisible = !string.IsNullOrWhiteSpace(error.Text);
        };
        return strip;
    }

    internal sealed class ErrorDetails
    {
        internal const double DiagnosticMaxHeight = 48;
        internal DisclosureButton Disclosure { get; } = new() { Name = "DialogErrorDetails", IsVisible = false };
        internal Grid Content { get; }
        private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _diagnostic = new() { Name = "DialogErrorDiagnostic", TextWrapping = TextWrapping.Wrap };
        private readonly Button _copy = new() { Name = "DialogErrorCopy", VerticalAlignment = VerticalAlignment.Top };
        private string? _raw;

        internal ErrorDetails()
        {
            ScrollViewer scroll = new()
            {
                Content = _diagnostic, MaxHeight = DiagnosticMaxHeight,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
                Margin = new Thickness(0, WorkspaceMetrics.Space4, 0, 0), IsVisible = false, Children = { scroll, _copy }
            };
            Grid.SetColumn(_copy, 1);
            IconGlyph chevron = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight);
            Disclosure.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4, Children = { _label, chevron }
            };
            Disclosure.PropertyChanged += (_, e) =>
            {
                if (e.Property != ToggleButton.IsCheckedProperty) return;
                bool expanded = Disclosure.IsChecked == true;
                _diagnostic.Text = expanded ? _raw : null;
                Content.IsVisible = expanded;
                chevron.Role = expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
            };
            _copy.Click += async (_, _) =>
            {
                if (!Content.IsVisible || _raw is not { } raw || TopLevel.GetTopLevel(_copy)?.Clipboard is not { } clipboard) return;
                try { await clipboard.SetTextAsync(raw); }
                catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Could not copy dialog error details: {0}", error.Message); }
            };
        }

        internal void Update(string? raw)
        {
            _label.Text = Texts.T("action.details");
            AutomationProperties.SetName(Disclosure, _label.Text);
            _copy.Content = Texts.T("diagnostics.copy");
            if (string.Equals(_raw, raw, StringComparison.Ordinal)) return;
            Disclosure.IsChecked = false;
            _raw = raw;
            Disclosure.IsVisible = !string.IsNullOrWhiteSpace(raw);
        }
    }
}
