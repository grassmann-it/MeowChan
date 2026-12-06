using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Gallery;
using MeowChan.Interop.Sidecars;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed record MediaSidecarImport(IReadOnlyList<string> Tags, bool IsXmp,
    DigiKamXmpFieldState RatingState = DigiKamXmpFieldState.Missing, int? Rating = null,
    DigiKamXmpFieldState ColorState = DigiKamXmpFieldState.Missing, string? Color = null,
    bool UnsupportedMetadata = false, bool HasTags = true, bool PickRejected = false)
{
    internal static async Task<MediaSidecarImport> ReadAsync(string path, CancellationToken token)
    {
        bool xmp = Path.GetExtension(path).Equals(".xmp", StringComparison.OrdinalIgnoreCase);
        if (!xmp && !Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a JSON or XMP sidecar.");
        await using FileStream file = RegularProfileFile.OpenRead(path);
        long length = file.Length;
        if (length > (xmp ? DigiKamXmpCodec.MaxPayloadBytes : PassiveSidecarCodec.MaxPayloadBytes))
            throw new InvalidDataException("The selected sidecar exceeds its size limit.");
        byte[] content = new byte[(int)length];
        // The adapter is the sole accounting point, including partial reads and the EOF probe.
        using GalleryDiskReadStream input = new(file, leaveOpen: true);
        int read = await input.ReadAtLeastAsync(content, content.Length, throwOnEndOfStream: false, token).ConfigureAwait(false);
        if (read < content.Length) throw new EndOfStreamException();
        byte[] end = new byte[1];
        int extra = await input.ReadAsync(end, token).ConfigureAwait(false);
        if (extra != 0)
            throw new InvalidDataException("The selected sidecar changed while reading.");
        if (xmp)
        {
            DigiKamXmpParseResult result = DigiKamXmpCodec.Parse(content);
            if (!result.Success) throw new InvalidDataException("Unsupported or damaged digiKam XMP sidecar.");
            return new(result.Tags, true, result.RatingState, result.Rating, result.ColorState, result.Color,
                result.UnsupportedMetadata, result.HasTags, result.PickRejected);
        }
        SidecarParseResult json = PassiveSidecarCodec.Parse(content, SidecarProfile.HydrusJsonTagsV1, SidecarDirection.Import);
        if (!json.Success) throw new InvalidDataException("Unsupported or damaged Hydrus JSON sidecar.");
        return new(json.Tags, false);
    }

    internal string TagNoticeKey => !HasTags ? "media.sidecar.tagsMissing"
        : Tags.Count == 0 ? "media.sidecar.noTags" : "tags.unavailable";

    internal MediaSidecarTagChanges PlanTags(PrivateTagStoreSnapshot snapshot, MediaTagSubject.Bound target)
    {
        HashSet<TagId> assigned = snapshot.TagsOf(target.Target).Select(tag => tag.Id).ToHashSet();
        HashSet<string> planned = new(StringComparer.Ordinal);
        List<string> pending = new();
        int invalid = 0, repeated = 0, aliases = 0, alreadyAssigned = 0;
        foreach (string input in Tags)
        {
            if (!PrivateTagName.TryCreate(input, out PrivateTagName? name, out _) || name == null)
            {
                invalid++;
                continue;
            }
            PrivateTagDefinition? existing = snapshot.Resolve(name, out PrivateTagAlias? alias);
            if (alias != null) aliases++;
            PrivateTagName final = existing?.Name ?? name;
            if (existing != null && assigned.Contains(existing.Id)) alreadyAssigned++;
            else if (!planned.Add(final.Key)) repeated++;
            else pending.Add(final.Display);
        }
        return new(snapshot.Revision, pending.AsReadOnly(), invalid, repeated, aliases, alreadyAssigned);
    }

    internal static bool IsWritable(DigiKamXmpFieldState state) => state is DigiKamXmpFieldState.Clear or DigiKamXmpFieldState.Value;

    internal (int? Rating, string? Color) SelectChanges((int? Rating, string? Color) current, bool rating, bool color) =>
        (rating && IsWritable(RatingState) ? Rating : current.Rating, color && IsWritable(ColorState) ? Color : current.Color);
}

internal sealed record MediaSidecarTagChanges(long Revision, IReadOnlyList<string> Tags, int Invalid, int Repeated,
    int Aliases, int AlreadyAssigned);


// Confirmed writes belong to the selected pair and outlive its review, which may be
// invalidated by a conflict in the other store.
internal sealed class MediaSidecarCommitStatus
{
    private string? _path;

    internal string? TagsSaved { get; set; }
    internal string? RatingsSaved { get; set; }

    internal string? Summary => TagsSaved == null ? RatingsSaved
        : RatingsSaved == null ? TagsSaved : TagsSaved + Environment.NewLine + RatingsSaved;

    internal void SelectPair(string? path)
    {
        if (path != null && path == _path) return;
        _path = path;
        TagsSaved = RatingsSaved = null;
    }
}
