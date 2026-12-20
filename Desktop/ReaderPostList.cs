using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

/// <summary>
/// The reader's post list. A mounted card keeps its measured text and media
/// geometry while it stays in the buffered viewport. The panel updates row
/// positions for text wrapping, media expansion and reply toggles.
/// </summary>
public sealed class ReaderPostList : MountedListBox
{
    // A local value: the list theme sets its own panel, which would win over a default.
    public ReaderPostList()
    {
        ItemsPanel = new FuncTemplate<Panel?>(() => new MountedStackPanel(120) { MaxWidth = _columnWidth });
        RecycledListContent.Install(this);
    }

    // Centre the whole column, keeping short replies aligned with the longer posts and the scrollbar at the edge.
    private double _columnWidth = double.PositiveInfinity;
    internal void FitReadingColumn(bool fit)
    {
        _columnWidth = fit ? ReaderNavigationLayout.CardMaxWidth : double.PositiveInfinity;
        if (ItemsPanelRoot is { } panel) panel.MaxWidth = _columnWidth;
    }

    // Semi's list template does not forward the attached property to the scroll parts.
    internal static void DisableFocusScrolling(ScrollViewer scroll)
    {
        scroll.BringIntoViewOnFocusChange = false;
        scroll.TemplateApplied -= OnScrollTemplateApplied;
        scroll.TemplateApplied += OnScrollTemplateApplied;
        DisablePresenterFocusScrolling(scroll);
    }

    private static void OnScrollTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        if (sender is ScrollViewer scroll) DisablePresenterFocusScrolling(scroll);
    }

    private static void DisablePresenterFocusScrolling(ScrollViewer scroll)
    {
        if (scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault() is { } presenter)
            ScrollViewer.SetBringIntoViewOnFocusChange(presenter, false);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new ReaderPostItem();
}

/// <summary>Scales the thread viewport's vertical wheel deltas on Linux.</summary>
public sealed class ReaderPostScrollContentPresenter : ScrollContentPresenter
{
    // X11 sends fractional touchpad deltas and mouse notches in the same units. Keep the gain linear
    // across them and leave native Windows and macOS scrolling at their platform speeds.
    private const double WheelMultiplier = 2.2;

    protected override Type StyleKeyOverride => typeof(ScrollContentPresenter);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        Vector delta = e.Delta;
        if (!OperatingSystem.IsLinux() || e.KeyModifiers != KeyModifiers.None
            || e.Pointer.Type != PointerType.Mouse || delta.Y == 0)
        {
            base.OnPointerWheelChanged(e);
            return;
        }

        // Pass a scaled delta to the stock handler without re-raising the event. The original delta
        // still reaches any enclosing scroll area when Avalonia allows chaining at the edge.
        PointerWheelEventArgs wheel = new(e.Source, e.Pointer, this, e.GetPosition(null), e.Timestamp,
            e.Properties, e.KeyModifiers, new Vector(delta.X, delta.Y * WheelMultiplier));
        base.OnPointerWheelChanged(wheel);
        e.Handled = wheel.Handled;
    }
}

/// <summary>A card of the <see cref="ReaderPostList"/>: a size change of its content is laid out by the panel (see there).</summary>
public sealed class ReaderPostItem : ListBoxItem
{
    protected override Type StyleKeyOverride => typeof(ListBoxItem);

    protected override void OnMeasureInvalidated()
    {
        base.OnMeasureInvalidated();
        if (this.GetVisualParent() is MountedStackPanel mounted) mounted.RowMeasureInvalidated();
        else (this.GetVisualParent() as ReaderPostsPanel)?.ItemMeasureInvalidated();
    }
}

/// <summary>The panel of the <see cref="ReaderPostList"/>: measured before a realized card that changes its size (see there).</summary>
public sealed class ReaderPostsPanel : VirtualizingStackPanel
{
    private bool _measuring;

    /// <summary>
    /// A realized card's measure was invalidated: outside the panel's own measure the panel is invalidated too, so the layout measures it
    /// before the card. A card the panel's measure itself invalidates (a recycled card taking its new post) is measured by that pass.
    /// </summary>
    internal void ItemMeasureInvalidated()
    {
        if (!_measuring) InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _measuring = true;
        try { return base.MeasureOverride(availableSize); }
        finally { _measuring = false; }
    }
}
