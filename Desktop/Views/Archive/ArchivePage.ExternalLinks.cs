using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// External links in post text open only after a confirmation that shows the full address, with its host (in ASCII form,
// so look-alike hosts are visible) highlighted. The choice not to ask again lasts for this session and is never saved.
public partial class ArchivePage
{
    private enum TrustedLinkDestination { Browser, Booru }
    private Uri? _pendingExternalLink;
    private OverlayFrame.Scope? _externalLinkScope;
    private TrustedLinkDestination? _trustedLinkDestination;

    /// <summary>Test seam: receives the validated address instead of the system launcher and answers whether it started. Nothing is opened when it is set.</summary>
    internal Func<Uri, Task<bool>>? ExternalLinkLauncher { get; set; }
    /// <summary>Optional host resolver: identifies whether a post link points at an installed Booru source.</summary>
    internal Func<Uri, (string SourceName, bool IsDisabled)?>? ResolveBooruLink { get; set; }
    /// <summary>Optional host action: opens a recognized Booru post/search link inside the Booru workbench (with inline enable if disabled).</summary>
    internal Func<Uri, Task<bool>>? OpenBooruLinkAsync { get; set; }
    internal bool IsExternalLinkDialogOpen => ReaderLinkDialog.IsVisible;
    internal Uri? PendingExternalLink => ReaderLinkDialog.IsVisible ? _pendingExternalLink : null;
    internal bool ExternalLinksTrusted => _trustedLinkDestination != null;
    private (string SourceName, bool IsDisabled)? _pendingBooruLink;

    private void OnInlineLinkInvoked(object? sender, ReaderLinkInvokedEventArgs e)
    {
        e.Handled = true;
        RequestExternalLink(e.Uri, sender as Control);
    }

    // Only a click or Enter gets here (never hover, focus, a selection or a hidden spoiler: the body decides that);
    // the address is validated again before anything is shown or launched.
    internal void RequestExternalLink(Uri uri, Control? origin = null)
    {
        if (_ended || !ReaderExternalLink.IsOpenable(uri)) return;
        CloseQuotePreview();
        var booruLink = _trustedLinkDestination != TrustedLinkDestination.Browser && OpenBooruLinkAsync != null
            ? ResolveBooruLink?.Invoke(uri) : null;
        if (_trustedLinkDestination is { } destination)
        {
            if (destination == TrustedLinkDestination.Booru && booruLink != null) LaunchBooruLink(uri);
            else _ = LaunchExternalLinkAsync(uri);
            return;
        }
        _pendingBooruLink = booruLink;
        _pendingExternalLink = uri;
        // The overlay's own focus bookkeeping returns to the activated link (or whatever held focus) when it closes.
        _externalLinkScope ??= OverlayFrame.Attach(ReaderLinkDialog, CloseExternalLinkDialog);
        _externalLinkScope.ReturnTo = origin;
        (string prefix, string host, string tail) = ReaderExternalLink.Display(uri);
        InlineCollection inlines = new();
        inlines.Add(new Run(prefix) { [!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.Muted") });
        inlines.Add(new Run(host) { FontWeight = FontWeight.SemiBold, [!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.Accent") });
        inlines.Add(new Run(tail) { [!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.Muted") });
        ReaderLinkUrl.Inlines = inlines;
        ReaderLinkRemember.IsChecked = false;
        LocalizeReaderLink(prefix + host + tail);
        ReaderLinkDialog.IsVisible = true;
        // The start focus is on Cancel: the Enter (or its auto-repeat) that opened this dialog must never confirm it.
        // Opening is a conscious Tab or click.
        ReaderLinkCancel.Focus();
    }

    // The address as one string, for assistive technology: the inlines alone are not announced as text.
    private string _externalLinkAddress = string.Empty;

    private bool _readerLinkShellApplied;

    // R15 shell, in code only (the XAML stays as it is): the card takes the overlay surface and the modal card style (radius 8, the one
    // overlay shadow) instead of Card fill plus an accent frame, and the buttons stand in the platform's order (PlatformManners) with
    // "Open in Booru" at the left edge as its own action, never between Cancel and the primary Open.
    private void ApplyReaderLinkShell()
    {
        if (_readerLinkShellApplied) return;
        _readerLinkShellApplied = true;
        ReaderLinkDialog.Classes.Add("workspace-scrim");
        if (ReaderLinkDialog.Child is Border card)
        {
            card.ClearValue(Border.BackgroundProperty);
            card.ClearValue(Border.BorderBrushProperty);
            card.ClearValue(Border.BorderThicknessProperty);
            card.ClearValue(Border.CornerRadiusProperty);
            card.Classes.Add("workspace-overlay");
            card.Classes.Add("workspace-modal-card");
        }
        if (ReaderLinkCancel.Parent is WrapPanel actions && actions.Parent is Panel host)
        {
            int index = host.Children.IndexOf(actions);
            actions.Children.Clear();
            foreach (Control control in DialogFooter.Order(ReaderLinkOpen, new Control[] { ReaderLinkCancel })) actions.Children.Add(control);
            host.Children.RemoveAt(index);
            DockPanel row = new() { LastChildFill = true };
            DockPanel.SetDock(ReaderLinkOpenBooru, Avalonia.Controls.Dock.Left);
            row.Children.Add(ReaderLinkOpenBooru);
            row.Children.Add(actions);
            host.Children.Insert(index, row);
        }
    }

    private void LocalizeReaderLink(string? address = null)
    {
        ApplyReaderLinkShell();
        if (address != null) _externalLinkAddress = address;
        // The dialog is modal for the keyboard: Tab cycles inside it and never reaches the dimmed posts below.
        KeyboardNavigation.SetTabNavigation(ReaderLinkDialog, KeyboardNavigationMode.Cycle);
        string announcement = Texts.T("reader.link.dialogName", _externalLinkAddress);
        AutomationProperties.SetName(ReaderLinkDialog, announcement);
        AutomationProperties.SetName(ReaderLinkUrl, _externalLinkAddress);
        AutomationProperties.SetLiveSetting(ReaderLinkUrl, AutomationLiveSetting.Assertive);
        // Focus starts on Cancel, so the screen reader reads the address along with it; Open names its target too.
        AutomationProperties.SetHelpText(ReaderLinkCancel, announcement);
        AutomationProperties.SetName(ReaderLinkOpen, Texts.T("reader.link.openNamed", _externalLinkAddress));
        AutomationProperties.SetHelpText(ReaderLinkOpen, announcement);
        ReaderLinkTitle.Text = Texts.T("reader.link.title");
        OverlayFrame.MakeClose(ReaderLinkClose, Texts.T("action.close"));
        ReaderLinkHint.Text = Texts.T("reader.link.hint");
        ReaderLinkRemember.Content = Texts.T("reader.link.remember");
        ReaderLinkOpen.Content = Texts.T("reader.link.open");
        ReaderLinkCancel.Content = Texts.T("action.cancel");
        if (_pendingBooruLink is { } booru)
        {
            string label = Texts.T(booru.IsDisabled ? "reader.link.openInBooruDisabled" : "reader.link.openInBooru", booru.SourceName);
            ReaderLinkOpenBooru.Content = label;
            AutomationProperties.SetName(ReaderLinkOpenBooru, label);
            ReaderLinkOpenBooru.IsVisible = true;
        }
        else
        {
            ReaderLinkOpenBooru.IsVisible = false;
        }
    }

    internal void CloseExternalLinkDialog()
    {
        if (!ReaderLinkDialog.IsVisible) return;
        _pendingExternalLink = null;
        _pendingBooruLink = null;
        // Hiding the overlay is what returns the focus (OverlayFrame.Scope); the origin was named when it opened.
        ReaderLinkDialog.IsVisible = false;
    }

    private void OnReaderLinkCancel(object? sender, RoutedEventArgs e) => CloseExternalLinkDialog();

    private void OnReaderLinkOpenBooru(object? sender, RoutedEventArgs e)
    {
        Uri? uri = _pendingExternalLink;
        if (ReaderLinkRemember.IsChecked == true) _trustedLinkDestination = TrustedLinkDestination.Booru;
        CloseExternalLinkDialog();
        if (uri != null) LaunchBooruLink(uri);
    }

    private void LaunchBooruLink(Uri uri)
    {
        if (OpenBooruLinkAsync is { } open)
            OpenActions.Start(async () =>
            {
                if (!await open(uri) && !_ended) Message(Texts.T("sources.inline.unavailable"), true);
            }, "reader.link.open-booru");
    }

    private void OnReaderLinkOpen(object? sender, RoutedEventArgs e)
    {
        Uri? uri = _pendingExternalLink;
        if (ReaderLinkRemember.IsChecked == true) _trustedLinkDestination = TrustedLinkDestination.Browser;
        CloseExternalLinkDialog();
        if (uri != null) _ = LaunchExternalLinkAsync(uri);
    }

    private async Task LaunchExternalLinkAsync(Uri uri)
    {
        if (!ReaderExternalLink.IsOpenable(uri)) return;
        bool started = false;
        string? detail = null;
        try
        {
            if (ExternalLinkLauncher is { } seam) started = await seam(uri);
            else if (TopLevel.GetTopLevel(this) is { } top) started = await top.Launcher.LaunchUriAsync(uri);
        }
        catch (Exception exception)
        {
            detail = exception.Message;
        }
        // LaunchUriAsync answers false when nothing was started (no default browser, a restricted environment): say so in
        // the user's language; the system's own text, when there is one, only follows as detail.
        if (started || _ended) return;
        Message(string.IsNullOrWhiteSpace(detail) ? Texts.T("reader.link.failed") : Texts.T("reader.link.failedWith", detail), true);
    }
}
