using System;
using System.Collections.Generic;
using System.Linq;

namespace MeowChan;

public sealed partial class Registry
{
    /// <summary>
    /// Spreads the first automatic checks of restored thread watches over this window instead of starting them all in
    /// the same second. Zero (the library default) starts them at once; the desktop host uses its setting, by default
    /// <see cref="DefaultRestoreStartWindow"/>. New watches and explicit check requests always start at once.
    /// </summary>
    internal TimeSpan RestoreStartWindow { get; set; }

    // A setting of the desktop host. The ramp spaces watches half a second apart and never wider than the window:
    // 20 seconds squeezed the first checks of a few hundred watches (each a full read and compare of its thread)
    // into one burst; two minutes keep the half second for up to 241 watches.
    internal const int RestoreStartWindowSecondsDefault = 120;
    internal const int RestoreStartWindowSecondsMinimum = 0;
    internal const int RestoreStartWindowSecondsMaximum = 900;
    internal static readonly TimeSpan DefaultRestoreStartWindow = TimeSpan.FromSeconds(RestoreStartWindowSecondsDefault);

    // Written under _gate by restore, read under _gate when producers start.
    private RestoreStartRamp<ResourceKey>? _restoreRamp;
}

/// <summary>
/// Deterministic first-check offsets for the watches of one restore: about half a second apart, never wider than the
/// window, in restore order. Each watch takes its offset once, at its first producer start; the first starts at once.
/// </summary>
internal sealed class RestoreStartRamp<TKey> where TKey : notnull
{
    internal static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(500);
    private readonly Dictionary<TKey, TimeSpan> _delays;

    private RestoreStartRamp(Dictionary<TKey, TimeSpan> delays) => _delays = delays;

    internal static RestoreStartRamp<TKey>? Create(TimeSpan window, IEnumerable<TKey> watches)
    {
        TKey[] keys = watches.ToArray();
        if (window <= TimeSpan.Zero || keys.Length < 2) return null;
        TimeSpan span = TimeSpan.FromTicks(Math.Min(window.Ticks, Spacing.Ticks * (keys.Length - 1)));
        Dictionary<TKey, TimeSpan> delays = new();
        for (int index = 0; index < keys.Length; index++)
            delays[keys[index]] = TimeSpan.FromTicks(span.Ticks * index / (keys.Length - 1));
        return new RestoreStartRamp<TKey>(delays);
    }

    internal TimeSpan? Take(TKey key) => _delays.Remove(key, out TimeSpan delay) ? delay : null;
}
