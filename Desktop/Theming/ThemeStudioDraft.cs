using System;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// TS-40: the draft of the studio's non-colour values, the twin of <see cref="ThemeConfiguratorModel"/> for colours. Every edit is normalized
/// into the bounds, so a draft is always valid; <see cref="Changed"/> carries the kind of change so the live window can follow with the right cadence.
/// </summary>
internal sealed class ThemeStudioDraft
{
    private ThemeStudioDimensions _draft;

    internal ThemeStudioDraft(ThemeStudioDimensions saved)
    {
        Saved = (saved ?? throw new ArgumentNullException(nameof(saved))).Normalized();
        _draft = Saved;
    }

    internal event Action<ThemeChangeKind>? Changed;

    internal ThemeStudioDimensions Saved { get; private set; }
    internal ThemeStudioDimensions Draft => _draft;
    internal bool IsDirty => !_draft.Equals(Saved);

    /// <summary>Applies <paramref name="edit"/> to the draft; false (and no event) when nothing changed.</summary>
    internal bool Edit(Func<ThemeStudioDimensions, ThemeStudioDimensions> edit, ThemeChangeKind kind)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ThemeStudioDimensions next = edit(_draft).Normalized();
        if (next.Equals(_draft)) return false;
        _draft = next;
        Changed?.Invoke(kind);
        return true;
    }

    /// <summary>All dimensions back to the built-in defaults (the mascot and icon choice included).</summary>
    internal bool ResetAll() => Edit(_ => ThemeStudioDimensions.Default, ThemeChangeKind.Structural);

    /// <summary>The draft was saved: it is the baseline now.</summary>
    internal void MarkSaved(ThemeStudioDimensions saved)
    {
        Saved = (saved ?? throw new ArgumentNullException(nameof(saved))).Normalized();
        Changed?.Invoke(ThemeChangeKind.Structural);
    }
}
