using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// The one factory for the window of a dialog (modals plan MD1): window kind, size step, placement, screen fit and the
/// app caption. A modal dialog gets the <see cref="WindowChromeKind.Dialog"/> caption (no minimize: a minimized modal
/// would strand its blocked owner) and stays out of the taskbar; a modeless window keeps minimize and its taskbar entry.
/// </summary>
/// <remarks>
/// The dialog's title lives in the title bar only (owner decision E1): the window <see cref="Window.Title"/> is the
/// caption and the screen-reader name, and the body never repeats it. <see cref="DialogFrame"/> lays out the content,
/// <see cref="DialogFooter"/> the actions and <see cref="DialogEscape"/> the Escape key.
/// </remarks>
internal static class DialogWindow
{
    /// <summary>The caption variant for a modal or modeless window.</summary>
    internal static WindowChromeKind KindFor(bool modal) => modal ? WindowChromeKind.Dialog : WindowChromeKind.Window;

    /// <summary>A new dialog window with <paramref name="title"/>, configured by <see cref="Configure"/>.</summary>
    internal static Window Create(string title, DialogSize size, bool modal, bool heightToContent = false, bool? maximize = null)
    {
        Window window = new() { Title = title };
        Configure(window, size, modal, heightToContent, maximize);
        return window;
    }

    /// <summary>
    /// Rule 2.12 / X5 (polish plan 04.12.2026): whether a dialog offers maximize. Only content that grows with the window (lists,
    /// pictures, workbenches) earns it; a confirmation, a single question or any dialog whose height follows its content (the
    /// contact sheet, a prompt) only closes. R15: that holds for a modeless window too: a window whose height follows its content has nothing
    /// to maximize, so it offers no button either (<c>heightToContent</c> wins over modeless). Other modeless windows keep it, they are
    /// windows of their own. A dialog decides for itself with
    /// <c>maximize</c> (true for a list in a form-size dialog, false for a large dialog with a fixed task such as the first run).
    /// </summary>
    internal static bool OffersMaximize(DialogSize size, bool modal, bool heightToContent) =>
        !heightToContent && (!modal || size != DialogSize.S);

    internal static async Task<T> ShowActiveDialogAsync<T>(Window window, Window owner)
    {
        Task<T> closed = window.ShowDialog<T>(owner);
        // Request native activation once the dialog is mapped and the owner's input dispatch has completed.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (window.IsVisible && !window.IsActive) window.Activate();
        }, DispatcherPriority.Background);
        return await closed;
    }

    /// <summary>
    /// Applies the size step, centring on the owner, the taskbar policy and the fit to the screen at the first opening.
    /// With <paramref name="heightToContent"/> the height follows the content up to the step's height (a short confirmation).
    /// <paramref name="maximize"/> overrides <see cref="OffersMaximize"/>; without maximize the app caption omits the button and a
    /// double-click on the caption does nothing, while the window can still be resized by its edges (long languages).
    /// Call once, before the window is shown.
    /// </summary>
    internal static void Configure(Window window, DialogSize size, bool modal, bool heightToContent = false, bool? maximize = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        Size preferred = WorkspaceMetrics.DialogPreferredSize(size), minimum = WorkspaceMetrics.DialogMinimumSize(size);
        window.Width = preferred.Width;
        window.MinWidth = minimum.Width;
        if (heightToContent)
        {
            window.SizeToContent = SizeToContent.Height;
            window.MaxHeight = preferred.Height;
            window.MinHeight = WorkspaceMetrics.DialogContentMinimumHeight;
        }
        else
        {
            window.Height = preferred.Height;
            window.MinHeight = minimum.Height;
        }
        window.CanMaximize = maximize ?? OffersMaximize(size, modal, heightToContent);
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (modal)
        {
            window.ShowInTaskbar = false;
            window.Opened += ShowOwnerScrim;
        }
        DialogFit.OnOpen(window);
    }

    private static void ShowOwnerScrim(object? sender, EventArgs e)
    {
        if (sender is not Window { Owner: Window { Content: Control content } } dialog
            || OverlayLayer.GetOverlayLayer(content) is not { } layer) return;
        Border scrim = new() { Name = "DialogOwnerScrim", IsHitTestVisible = false };
        void Fit(object? source, SizeChangedEventArgs args)
        {
            scrim.Width = args.NewSize.Width;
            scrim.Height = args.NewSize.Height;
        }
        scrim.Width = layer.Bounds.Width;
        scrim.Height = layer.Bounds.Height;
        layer.Children.Add(scrim);
        IDisposable background = scrim.Bind(Border.BackgroundProperty, content.GetResourceObservable("Workspace.Scrim"));
        layer.SizeChanged += Fit;
        dialog.Closed += (_, _) =>
        {
            layer.SizeChanged -= Fit;
            layer.Children.Remove(scrim);
            background.Dispose();
        };
    }

    /// <summary>Puts <paramref name="content"/> below the app caption of the right variant and makes it the window's content.</summary>
    internal static WindowChromeBar Frame(Window window, Control content, bool modal, string? captionName = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        Grid root = WindowChrome.Frame(window, content, KindFor(modal), captionName);
        window.Content = root;
        return (WindowChromeBar)root.Children[0];
    }

    /// <summary>
    /// The XAML twin of <see cref="Frame"/>: a window whose content is declared in XAML (and which keeps its own named frame
    /// parts) gets the app caption of the right variant around the loaded content. Call after the XAML is loaded.
    /// </summary>
    internal static WindowChromeBar Wrap(Window window, bool modal, string? captionName = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        return WindowChrome.WrapContent(window, KindFor(modal), captionName);
    }
}

/// <summary>Apply a compact size once per content transition, preserving the previous list size across reloads.</summary>
internal sealed class DialogContentSize
{
    private Size? _listSize;
    private Size _compactSize;
    private double _listMinimum;

    internal void Update(Window window, bool compact, Size target)
    {
        if (window.WindowState != WindowState.Normal || (!compact && !_listSize.HasValue)) return;
        Size current = window.ClientSize;
        if (current.Width <= 0 || current.Height <= 0) return;
        bool resized = _listSize.HasValue && current != _compactSize;
        if (compact)
        {
            if (resized) return;
            if (!_listSize.HasValue)
            {
                _listSize = current;
                _listMinimum = window.MinHeight;
                window.MinHeight = Math.Min(window.MinHeight, WorkspaceMetrics.DialogMinimumSize(DialogSize.M).Height);
            }
            Size limit = _listSize.Value;
            target = new Size(Math.Min(target.Width, limit.Width), Math.Min(target.Height, limit.Height));
            _compactSize = target;
            if (target == current) return;
        }
        else
        {
            target = resized ? current : _listSize!.Value;
            _listSize = null;
            window.MinHeight = _listMinimum;
        }
        DialogFit.Apply(window, target);
    }

    internal void Empty(Window window, bool empty) => Update(window, empty,
        new Size(WorkspaceMetrics.DialogPreferredSize(DialogSize.M).Width, WorkspaceMetrics.DialogMinimumSize(DialogSize.L).Height));
}
