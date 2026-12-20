using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls.Docking;

/// <summary>
/// Shared helper wiring one <see cref="PanelResizeGrip"/> for both vertical side-column resizing
/// (delegating to <see cref="GridSplitter"/>) and horizontal bottom-dock resizing (drag, arrow keys,
/// Home/End/Enter, double-click reset and localized tooltips/automation labels).
/// </summary>
internal static class AdaptiveMediaDockGrip
{
    internal static void Configure(
        PanelResizeGrip grip,
        Func<AdaptiveMediaDockState> readState,
        bool atBottom,
        double sideWidth,
        Func<double> readAvailableHeight,
        Func<int> readSavedBottomHeight,
        Action onDragMoved,
        Action<int, bool> commitBottomHeight,
        Func<bool> canResizeByKey,
        string sideLabelKey,
        bool sideToolTip = true,
        double contentMinimumHeight = AdaptiveMediaDockRules.ContentMinimumHeight,
        Func<double>? readContentMinimumHeight = null,
        Func<bool>? canResize = null,
        Func<bool>? atTop = null,
        int defaultBottomHeight = AdaptiveMediaDockRules.BottomHeightDefault)
    {
        if (grip.AdaptiveDockBottomMode == atBottom && (!atBottom || grip.ResizeMoved != null))
            return;
        grip.AdaptiveDockBottomMode = atBottom;
        if (atBottom)
        {
            bool CanResize() => canResize?.Invoke() ?? true;
            double ContentMinimum() => readContentMinimumHeight?.Invoke() ?? contentMinimumHeight;
            grip.Orientation = Orientation.Horizontal;
            grip.ResizeDirection = GridResizeDirection.Rows;
            grip.Width = double.NaN;
            grip.Height = AdaptiveMediaDockRules.GripHeight;
            grip.HorizontalAlignment = HorizontalAlignment.Stretch;
            grip.VerticalAlignment = VerticalAlignment.Stretch;
            grip.ResizeStarted = () =>
            {
                if (!CanResize()) return;
                AdaptiveMediaDockState state = readState();
                state.DragOrigin = state.CurrentBottomHeight(readSavedBottomHeight());
            };
            grip.ResizeMoved = delta =>
            {
                AdaptiveMediaDockState state = readState();
                if (!CanResize()) { state.ClearDrag(); return; }
                state.DragBottomHeight = state.DragOrigin + (atTop?.Invoke() == true ? delta : -delta);
                onDragMoved();
            };
            grip.ResizeCompleted = () =>
            {
                AdaptiveMediaDockState state = readState();
                if (!CanResize()) { state.ClearDrag(); return; }
                if (state.DragBottomHeight is not { } raw) return;
                state.ClearDrag();
                double available = readAvailableHeight();
                int committed = AdaptiveMediaDockRules.ClampBottomHeight(
                    AdaptiveMediaDockRules.EffectiveBottomHeight(raw, available, ContentMinimum()));
                commitBottomHeight(committed, true);
            };
            grip.ResetRequested = () =>
            {
                if (!CanResize()) return;
                commitBottomHeight(defaultBottomHeight, false);
            };
            grip.ResizeKey = key =>
            {
                if (!CanResize() || !canResizeByKey()) return false;
                AdaptiveMediaDockKeyStep? step = key switch
                {
                    Key.Enter => AdaptiveMediaDockKeyStep.Default,
                    Key.Home => AdaptiveMediaDockKeyStep.Maximum,
                    Key.End => AdaptiveMediaDockKeyStep.Minimum,
                    Key.Up => atTop?.Invoke() == true ? AdaptiveMediaDockKeyStep.Shrink : AdaptiveMediaDockKeyStep.Grow,
                    Key.Down => atTop?.Invoke() == true ? AdaptiveMediaDockKeyStep.Grow : AdaptiveMediaDockKeyStep.Shrink,
                    _ => null
                };
                if (step is not { } action) return false;
                AdaptiveMediaDockState state = readState();
                double available = readAvailableHeight();
                double current = state.CurrentBottomHeight(readSavedBottomHeight());
                commitBottomHeight(action == AdaptiveMediaDockKeyStep.Default ? defaultBottomHeight
                    : AdaptiveMediaDockRules.StepBottomHeight(action, current, available, ContentMinimum()), action != AdaptiveMediaDockKeyStep.Default);
                return true;
            };
        }
        else
        {
            grip.ResizeStarted = null;
            grip.ResizeMoved = null;
            grip.ResizeCompleted = null;
            grip.ResetRequested = null;
            grip.ResizeKey = null;
            grip.Orientation = Orientation.Vertical;
            grip.ResizeDirection = GridResizeDirection.Columns;
            grip.Width = sideWidth;
            grip.Height = double.NaN;
            grip.HorizontalAlignment = HorizontalAlignment.Stretch;
            grip.VerticalAlignment = VerticalAlignment.Stretch;
        }
        Localize(grip, sideLabelKey, sideToolTip);
    }

    internal static void Localize(PanelResizeGrip grip, string sideLabelKey, bool sideToolTip = true)
    {
        if (grip.AdaptiveDockBottomMode == true)
        {
            grip.SetText(Texts.T("media.sidebar.dock.resize"), Texts.T("media.sidebar.dock.resizeHint"));
        }
        else
        {
            string label = Texts.T(sideLabelKey);
            AutomationProperties.SetName(grip, label);
            AutomationProperties.SetHelpText(grip, null);
            ToolTip.SetTip(grip, sideToolTip ? label : null);
        }
    }

    internal static string? CollapseHint(
        bool collapsedByWidth,
        bool collapsedByHeight,
        string widthKey,
        string heightKey,
        double widthThreshold,
        double contentMinimumHeight = AdaptiveMediaDockRules.ContentMinimumHeight) =>
        collapsedByHeight
            ? Texts.T(heightKey, Math.Ceiling(AdaptiveMediaDockRules.BottomHeightThreshold(contentMinimumHeight, currentlyAtBottom: false)))
            : collapsedByWidth
                ? Texts.T(widthKey, Math.Ceiling(widthThreshold))
                : null;
}
