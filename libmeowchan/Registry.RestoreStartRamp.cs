using System;
using System.Collections.Generic;
using System.Linq;

namespace MeowChan;

public sealed partial class Registry
{
    /// <summary>
    /// Spreads the first automatic checks of restored thread watches over this window instead of starting them all in
    /// the same second. Zero (the library default) starts them at once; the desktop host applies its setting, by default
    /// <see cref="DefaultRestoreStartWindow"/>. New watches and explicit check requests always start at once.
    /// </summary>
    internal TimeSpan RestoreStartWindow { get; set; }

    // A setting of the desktop host. With 288 restored watches the old fixed 20 s started about 14 first checks per
    // second (plugin parse, archive capture, manifest and media round each); a wider window lets the half-second spacing
    // apply. The spacing never widens: smaller profiles still finish their ramp after (watches - 1) / 2 seconds.
    internal const int RestoreStartWindowMinSeconds = 0;
    internal const int RestoreStartWindowDefaultSeconds = 120;
    internal const int RestoreStartWindowMaxSeconds = 900;

    internal static readonly TimeSpan DefaultRestoreStartWindow = TimeSpan.FromSeconds(RestoreStartWindowDefaultSeconds);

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
