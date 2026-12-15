using System.Runtime.CompilerServices;
using MeowChan.Tags;

namespace MeowChan.Storage;

/// <summary>
/// P53-PERF-V8 / P-044: the commit-time hand-over index lives next to the parsed writer manifest it describes. A
/// different parsed manifest object (an atomic replacement read afresh, an eviction, a failed save that detached the
/// object) has no index and builds one; the same object is only reused when the index was synchronized with exactly
/// the identity the manifest was read under. Only called under the directory lock of the manifest's directory.
/// </summary>
public sealed partial class MediaStore
{
    private static readonly ConditionalWeakTable<MediaManifest, MediaTagHandoverIndex> HandoverIndexes = new();

    private static MediaTagHandoverIndex AcquireHandoverIndex(ManifestRead read)
    {
        MediaTagHandoverIndex index;
        if (read.Identity is { } identity && HandoverIndexes.TryGetValue(read.Manifest, out MediaTagHandoverIndex? cached)
            && cached.Identity == identity)
            index = cached;
        else
        {
            index = MediaTagHandoverIndex.Build(read.Manifest.AttachmentBindings);
            HandoverIndexes.AddOrUpdate(read.Manifest, index);
        }
        // Until the save below reports the new identity, the index matches no file state.
        index.Identity = null;
        return index;
    }
}
