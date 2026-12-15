using System;

namespace MeowChan.Desktop.Theming;

/// <summary>What kind of change a studio control makes; it decides how long the live window waits before it follows.</summary>
internal enum ThemeChangeKind
{
    /// <summary>A colour: coalesced to one apply per 120 ms (<see cref="ThemeTrialSession.CoalesceMilliseconds"/>).</summary>
    Color,
    /// <summary>A structural token (shape, text size, depth, motion, reader): coalesced to one apply per 250 ms.</summary>
    Structural,
    /// <summary>Density: relayouts the whole window, so a drag is not shown at all; the window follows when the control is released.</summary>
    Density
}

/// <summary>
/// TS-40: "Try in window" for everything except colours (those stay in <see cref="ThemeTrialSession"/>). While it is on, the dimensions of the
/// draft are put on the live window through <c>apply</c>; switching it off and <see cref="Close"/> (Cancel, Escape, ×, the owner closing)
/// put the saved dimensions back, which is the one rollback path. The cadence is the contract: structural changes collapse to at most one apply
/// per <see cref="StructuralMilliseconds"/> (the first applies at once, the newest always arrives), density waits for <see cref="EndDrag"/>.
/// <c>canShow</c> is the colour gate: while it refuses the draft the window keeps what it shows, no dimension is applied either.
/// </summary>
internal sealed class ThemeStudioTrial
{
    internal const int StructuralMilliseconds = 250;

    private readonly Func<ThemeStudioDimensions> _draft;
    private readonly Func<ThemeStudioDimensions> _saved;
    private readonly Action<ThemeStudioDimensions> _apply;
    private readonly Func<bool> _canShow;
    private readonly Func<int, Action, Action>? _schedule;
    private Action? _cancelTimer;
    private bool _on, _shown, _pending, _dragging, _densityWaiting, _deferred;

    /// <param name="schedule">Runs the callback once after the given milliseconds on the UI thread and returns what cancels it; null: every change applies at once.</param>
    internal ThemeStudioTrial(Func<ThemeStudioDimensions> draft, Func<ThemeStudioDimensions> saved, Action<ThemeStudioDimensions> apply,
        Func<bool>? canShow = null, Func<int, Action, Action>? schedule = null)
    {
        _draft = draft ?? throw new ArgumentNullException(nameof(draft));
        _saved = saved ?? throw new ArgumentNullException(nameof(saved));
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _canShow = canShow ?? (static () => true);
        _schedule = schedule;
    }

    internal bool IsOn => _on;
    internal bool IsShowing => _shown;
    internal bool HasPending => _pending || _densityWaiting;
    internal bool IsDragging => _dragging;

    internal void SetOn(bool on)
    {
        if (_on == on) return;
        _on = on;
        if (on) Show(startingTrial: true); else Restore();
    }

    /// <summary>A dimension of the draft changed.</summary>
    internal void DraftChanged(ThemeChangeKind kind)
    {
        if (!_on) return;
        if (kind == ThemeChangeKind.Density && _dragging) { _densityWaiting = true; return; }
        if (_cancelTimer != null) _pending = true; // inside the interval of the last apply: the newest draft is applied when it ends
        else Show();
    }

    /// <summary>A density control was pressed (a slider thumb): nothing is applied until <see cref="EndDrag"/>.</summary>
    internal void BeginDrag() => _dragging = true;

    /// <summary>The density control was released: the window follows the newest draft at once.</summary>
    internal void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        if (!_densityWaiting) return;
        _densityWaiting = false;
        if (_on) { CancelTimer(); Show(); }
    }

    /// <summary>The studio is closing (however): the saved dimensions go back on the window if a draft was shown.</summary>
    internal void Close()
    {
        _on = false;
        _dragging = false;
        _densityWaiting = false;
        Restore();
    }

    /// <summary>The colour gate may accept the draft now: a dimension that was held back while it refused is shown (nothing else is applied).</summary>
    internal void Resume()
    {
        if (_on && _deferred && !_dragging) Show();
    }

    private void Show(bool startingTrial = false)
    {
        if (!_canShow()) { _deferred = true; return; }
        _deferred = false;
        ThemeStudioDimensions draft = _draft();
        _apply(draft);
        _shown = !draft.Equals(_saved());
        // Showing the unchanged baseline when first enabled leaves the first edit free to apply immediately.
        if (_schedule != null && (!startingTrial || _shown)) _cancelTimer = _schedule(StructuralMilliseconds, OnIntervalEnd);
    }

    private void OnIntervalEnd()
    {
        _cancelTimer = null;
        if (!_on || !_pending) { _pending = false; return; }
        _pending = false;
        Show();
    }

    private void CancelTimer()
    {
        _cancelTimer?.Invoke();
        _cancelTimer = null;
        _pending = false;
    }

    private void Restore()
    {
        // Switching off and closing never wait for an interval: what waits is dropped, the saved dimensions go back at once.
        CancelTimer();
        if (!_shown) return;
        _shown = false;
        _apply(_saved());
    }
}
