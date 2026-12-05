using System.Threading;

namespace MeowChan.Desktop;

/// <summary>
/// The opt-in background profile (P-096): while the window is hidden in the tray, deferrable background work waits.
/// Today this is the folder-source background hashing pass; views and user actions are never deferred. Leaving the tray
/// releases the work once. Old profiles start with the profile off and keep the previous behavior.
/// </summary>
internal sealed class BackgroundWorkPolicy
{
    private readonly object _sync = new();
    private bool _enabled, _hidden;
    private long _deferrals, _releases;

    /// <summary>Whether deferrable background work waits right now.</summary>
    internal bool DeferBackgroundWork { get { lock (_sync) return _enabled && _hidden; } }

    /// <summary>The window is hidden independently of the opt-in; maintenance whose result only feeds the window can use it.</summary>
    internal bool WindowHidden { get { lock (_sync) return _hidden; } }

    /// <summary>Times the profile started deferring (tests, diagnostics).</summary>
    internal long Deferrals => Interlocked.Read(ref _deferrals);

    /// <summary>Times deferred work was released again, once per tray stay (tests, diagnostics).</summary>
    internal long Releases => Interlocked.Read(ref _releases);

    /// <summary>The saved setting. Returns whether <see cref="DeferBackgroundWork"/> changed.</summary>
    internal bool SetEnabled(bool enabled) => Change(enabled, hidden: null);

    /// <summary>The window went to the tray or came back. Returns whether <see cref="DeferBackgroundWork"/> changed.</summary>
    internal bool SetWindowHidden(bool hidden) => Change(enabled: null, hidden);

    private bool Change(bool? enabled, bool? hidden)
    {
        bool before, after;
        lock (_sync)
        {
            before = _enabled && _hidden;
            _enabled = enabled ?? _enabled;
            _hidden = hidden ?? _hidden;
            after = _enabled && _hidden;
        }
        if (before == after) return false;
        if (after) Interlocked.Increment(ref _deferrals);
        else Interlocked.Increment(ref _releases);
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("background.profile", after ? "defer" : "release", value: 1);
        return true;
    }
}
