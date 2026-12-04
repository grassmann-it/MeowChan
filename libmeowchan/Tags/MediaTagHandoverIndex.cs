using System;
using System.Collections.Generic;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tags;

/// <summary>
/// P53-PERF-V8 / P-044: commit-time hand-over lookup. Before, every newly bound key scanned all bindings of the
/// manifest (quadratic over a thread's life). This index maps the hand-over key (<see cref="MediaTagKeyCarryOver.ChainKey"/>)
/// to the revision keys bound under it, so a commit costs one lookup per new key plus its real candidates. Every
/// candidate is re-verified against the current bindings with <see cref="MediaTagKeyCarryOver.SameAttachmentAndBytes"/>.
/// The index belongs to exactly one parsed manifest object and is valid only for the manifest file identity it was
/// last synchronized with (<see cref="Identity"/>); the owner uses it only under the directory lock.
/// </summary>
internal sealed class MediaTagHandoverIndex
{
    private readonly Dictionary<MediaTagKeyCarryOver.ChainKey, List<string>> _keys = new();

    private MediaTagHandoverIndex() { }

    /// <summary>Manifest file identity the indexed bindings match; null while a save is pending or failed.</summary>
    internal RegularProfileFileIdentity? Identity { get; set; }

    /// <summary>Test seam: index lookups and full builds on the current thread.</summary>
    [ThreadStatic] internal static int LookupsOnThread;
    [ThreadStatic] internal static int BuildsOnThread;

    internal static MediaTagHandoverIndex Build(IReadOnlyDictionary<string, MediaAttachmentBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        BuildsOnThread++;
        MediaTagHandoverIndex index = new();
        foreach (MediaAttachmentBinding binding in bindings.Values) index.Add(binding);
        return index;
    }

    /// <summary>Records a binding; adding the same revision key again changes nothing.</summary>
    internal void Add(MediaAttachmentBinding binding)
    {
        var key = MediaTagKeyCarryOver.ChainKey.Of(binding);
        if (!_keys.TryGetValue(key, out var list)) _keys.Add(key, list = new(1));
        if (!list.Contains(binding.Reference.RevisionKey)) list.Add(binding.Reference.RevisionKey);
    }

    /// <summary>Same result as <see cref="MediaTagKeyCarryOver.Handovers(IReadOnlyDictionary{string, MediaAttachmentBinding}, IEnumerable{AttachmentRevisionReference})"/>.</summary>
    internal IReadOnlyList<MediaTagKeyHandover> Handovers(IReadOnlyDictionary<string, MediaAttachmentBinding> bindings,
        IEnumerable<AttachmentRevisionReference> committed)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        ArgumentNullException.ThrowIfNull(committed);
        List<MediaTagKeyHandover> result = new();
        foreach (AttachmentRevisionReference reference in committed)
        {
            if (!bindings.TryGetValue(reference.RevisionKey, out MediaAttachmentBinding? current) || current.Reference != reference) continue;
            Add(current);
            LookupsOnThread++;
            if (!_keys.TryGetValue(MediaTagKeyCarryOver.ChainKey.Of(current), out var candidates)) continue;
            foreach (string key in candidates)
            {
                if (key == reference.RevisionKey || !bindings.TryGetValue(key, out MediaAttachmentBinding? earlier)
                    || earlier.Reference.RevisionKey != key || !MediaTagKeyCarryOver.SameAttachmentAndBytes(earlier, current))
                    continue;
                result.Add(new MediaTagKeyHandover(key, reference, current.Actual.Sha256.ToLowerInvariant())
                { MediaId = current.Provider.MediaId, Variant = current.Provider.Variant });
            }
        }
        return Array.AsReadOnly(result.ToArray());
    }
}
