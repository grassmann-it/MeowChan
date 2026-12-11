using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop.Controls.Docking;

/// <summary>Preference key and bounds for one resizable split edge.</summary>
internal readonly record struct SplitSpec(
    string Key,
    double Default,
    double Minimum,
    double Maximum,
    double KeyStep = DetailsDockRules.KeyStep);

/// <summary>
/// Remembers one pane's split size (width or height) across restarts, clamping live display to available space
/// without overwriting the user's saved wish when the window narrows or collapses.
/// </summary>
internal sealed class SplitMemory
{
    private double _desired;
    private double? _dragStart;
    private double? _dragValue;
    private Func<string, double?>? _read;
    private Func<string, double?, Task>? _writeAsync;

    internal SplitMemory(SplitSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Key)) throw new ArgumentException("Split key is required.", nameof(spec));
        if (!double.IsFinite(spec.Minimum) || !double.IsFinite(spec.Maximum) || spec.Minimum > spec.Maximum)
            throw new ArgumentOutOfRangeException(nameof(spec), "Split minimum must not exceed maximum.");
        if (!double.IsFinite(spec.KeyStep) || spec.KeyStep <= 0)
            throw new ArgumentOutOfRangeException(nameof(spec), "Split key step must be positive.");
        double normalizedDefault = double.IsFinite(spec.Default)
            ? Math.Clamp(Math.Round(spec.Default), spec.Minimum, spec.Maximum)
            : spec.Minimum;
        Spec = spec with { Default = normalizedDefault };
        _desired = Spec.Default;
    }

    internal SplitSpec Spec { get; }
    internal double Desired => _desired;
    internal bool IsDragging => _dragValue.HasValue;

    /// <summary>Attaches the persistence store and reloads the remembered value.</summary>
    internal void Attach(Func<string, double?>? read, Func<string, double?, Task>? writeAsync)
    {
        _read = read;
        _writeAsync = writeAsync;
        Reload();
    }

    /// <summary>Re-reads the stored value (or default when absent), discarding any in-flight drag without writing.</summary>
    internal void Reload()
    {
        CancelDrag();
        _desired = _read?.Invoke(Spec.Key) is double stored ? Clamp(stored) : Spec.Default;
    }

    internal double Clamp(double value) =>
        double.IsFinite(value) ? Math.Clamp(Math.Round(value), Spec.Minimum, Spec.Maximum) : Spec.Default;

    internal double UpperBound(double? availableMaximum = null) =>
        availableMaximum is double limit && double.IsFinite(limit)
            ? Math.Clamp(Math.Floor(limit), Spec.Minimum, Spec.Maximum)
            : Spec.Maximum;

    /// <summary>
    /// Current rendered size: live drag value while dragging, otherwise the remembered wish,
    /// bounded to the space currently available without mutating <see cref="Desired"/>.
    /// </summary>
    internal double Effective(double? availableMaximum = null)
    {
        double active = _dragValue ?? _desired;
        return Math.Clamp(active, Spec.Minimum, UpperBound(availableMaximum));
    }

    internal void BeginDrag(double currentEffective)
    {
        double start = Clamp(currentEffective);
        _dragStart = start;
        _dragValue = start;
    }

    internal double UpdateDrag(double delta, bool invertDelta, double? availableMaximum = null)
    {
        if (_dragStart is not double start || !double.IsFinite(delta))
            return Effective(availableMaximum);
        double raw = start + (invertDelta ? -delta : delta);
        double clamped = Math.Clamp(Math.Round(raw), Spec.Minimum, UpperBound(availableMaximum));
        _dragValue = clamped;
        return clamped;
    }

    internal void CancelDrag()
    {
        _dragStart = null;
        _dragValue = null;
    }

    /// <summary>Commits an active drag on pointer release. Never persists when <paramref name="canPersist"/> is false.</summary>
    internal bool CommitDrag(bool canPersist, double? availableMaximum = null)
    {
        if (_dragValue is not double dragged)
        {
            CancelDrag();
            return false;
        }
        CancelDrag();
        if (!canPersist) return false;
        return Commit(dragged, canPersist: true, availableMaximum);
    }

    /// <summary>Resets to the default size and persists the reset when <paramref name="canPersist"/> is true.</summary>
    internal bool Reset(bool canPersist)
    {
        CancelDrag();
        if (!canPersist) return false;
        bool changed = Math.Abs(_desired - Spec.Default) >= 0.5 || _read?.Invoke(Spec.Key) is not null;
        _desired = Spec.Default;
        if (changed) Persist(null);
        return changed;
    }

    /// <summary>Handles keyboard resizing on a focused <see cref="PanelResizeGrip"/> (R8: arrows 16 DIP, Home=large, End=small, Enter=reset).</summary>
    internal bool TryHandleKey(Key key, Orientation orientation, bool invertDelta, bool canPersist, double? availableMaximum = null, double? displayedSize = null)
    {
        if (ShortcutService.IsCapturing) return false;
        if (key == Key.Enter)
        {
            if (!canPersist) return false;
            Reset(canPersist: true);
            return true;
        }
        double upper = UpperBound(availableMaximum);
        double current = displayedSize ?? Effective(availableMaximum);
        double target;
        switch (key)
        {
            case Key.Home:
                target = upper;
                break;
            case Key.End:
                target = Spec.Minimum;
                break;
            case Key.Left when orientation == Orientation.Vertical:
                target = current + (invertDelta ? Spec.KeyStep : -Spec.KeyStep);
                break;
            case Key.Right when orientation == Orientation.Vertical:
                target = current + (invertDelta ? -Spec.KeyStep : Spec.KeyStep);
                break;
            case Key.Up when orientation == Orientation.Horizontal:
                target = current + (invertDelta ? Spec.KeyStep : -Spec.KeyStep);
                break;
            case Key.Down when orientation == Orientation.Horizontal:
                target = current + (invertDelta ? -Spec.KeyStep : Spec.KeyStep);
                break;
            default:
                return false;
        }
        if (!canPersist) return false;
        Commit(target, canPersist: true, availableMaximum);
        return true;
    }

    private bool Commit(double value, bool canPersist, double? availableMaximum)
    {
        if (!canPersist) return false;
        double clamped = Math.Clamp(Math.Round(value), Spec.Minimum, UpperBound(availableMaximum));
        if (Math.Abs(clamped - _desired) < 0.5) return false;
        _desired = clamped;
        Persist(Math.Abs(clamped - Spec.Default) < 0.5 ? null : clamped);
        return true;
    }

    private void Persist(double? value)
    {
        if (_writeAsync is not { } write) return;
        OpenActions.Start(() => write(Spec.Key, value), "split.save");
    }

    /// <summary>Wires a <see cref="PanelResizeGrip"/> to one or more <see cref="SplitMemory"/> instances.</summary>
    internal static void Bind(
        PanelResizeGrip grip,
        Func<SplitMemory> active,
        Func<bool> canPersist,
        Func<double?> availableMaximum,
        Func<bool> invertDelta,
        Action apply,
        Func<double>? displayedSize = null)
    {
        SplitMemory? dragTarget = null;
        grip.ResizeStarted = () =>
        {
            if (!canPersist())
            {
                dragTarget = null;
                return;
            }
            SplitMemory target = active();
            dragTarget = target;
            target.BeginDrag(displayedSize?.Invoke() ?? target.Effective(availableMaximum()));
        };
        grip.ResizeMoved = delta =>
        {
            if (dragTarget is null || !ReferenceEquals(dragTarget, active()) || !canPersist())
            {
                dragTarget?.CancelDrag();
                dragTarget = null;
                return;
            }
            dragTarget.UpdateDrag(delta, invertDelta(), availableMaximum());
            apply();
        };
        grip.ResizeCompleted = () =>
        {
            SplitMemory? target = dragTarget;
            dragTarget = null;
            if (target is null) return;
            bool stillValid = ReferenceEquals(target, active()) && canPersist();
            target.CommitDrag(stillValid, availableMaximum());
            apply();
        };
        grip.ResetRequested = () =>
        {
            dragTarget?.CancelDrag();
            dragTarget = null;
            if (!canPersist()) return;
            active().Reset(canPersist: true);
            apply();
        };
        grip.ResizeKey = key =>
        {
            dragTarget?.CancelDrag();
            dragTarget = null;
            SplitMemory target = active();
            bool handled = target.TryHandleKey(key, grip.Orientation, invertDelta(), canPersist(), availableMaximum(), displayedSize?.Invoke());
            if (handled) apply();
            return handled;
        };
    }

    /// <summary>Positions a grip inside the grid's spacing gap without changing the column/row count.</summary>
    internal static void PlaceInGap(PanelResizeGrip grip, int column, int row, Orientation orientation, double gap, double thickness = DetailsDockRules.Grip)
    {
        Grid.SetColumn(grip, column);
        Grid.SetRow(grip, row);
        grip.Orientation = orientation;
        grip.ResizeDirection = orientation == Orientation.Vertical ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        double overhang = -(gap + thickness) / 2;
        if (orientation == Orientation.Vertical)
        {
            grip.Width = thickness;
            grip.Height = double.NaN;
            grip.VerticalAlignment = VerticalAlignment.Stretch;
            bool leftSide = column == 0;
            grip.HorizontalAlignment = leftSide ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            grip.Margin = leftSide ? new Thickness(0, 0, overhang, 0) : new Thickness(overhang, 0, 0, 0);
        }
        else
        {
            grip.Width = double.NaN;
            grip.Height = thickness;
            grip.HorizontalAlignment = HorizontalAlignment.Stretch;
            bool topSide = row == 0;
            grip.VerticalAlignment = topSide ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            grip.Margin = topSide ? new Thickness(0, 0, 0, overhang) : new Thickness(0, overhang, 0, 0);
        }
    }
}
