using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using MeowChan.Archive;

namespace MeowChan.Storage;

/// <summary>
/// Projects the passive inventory from its JSON elements while checking their exact shape.
/// All inventory semantics are validated by the caller.
/// </summary>
internal static class MediaRepresentationWire
{
    private const int MaximumRecords = 100000;
    private static readonly string[] EvidenceFields =
        ["Occurrence", "Metadata", "IncomingStatus", "OriginalByteVersion", "Origin"];
    private static readonly string[] DerivedFields =
        ["Parent", "SourceVersion", "Kind", "IncomingStatus", "Blob", "Origin"];
    private static readonly string[] OccurrenceFields =
        ["Resource", "PostId", "Position", "OriginalRevisionKey"];
    private static readonly string[] ResourceFields = ["Source", "Board", "Thread"];
    private static readonly string[] MetadataFields =
        ["Position", "MediaId", "Variant", "Url", "OriginalFileName", "PlannedPath",
         "ExpectedSize", "ExpectedMd5", "IsDeleted", "ExpectedSha256", "ExpectedSha1",
         "ProviderSizeHint", "AttachmentRevisionKey"];
    // These fields were added to CapturedAttachment after the v6 wire contract was
    // introduced.  Accepting them as optional keeps older v6 manifests readable while
    // allowing current manifests to retain captured image dimensions.
    private static readonly string[] MetadataOptionalFields = ["Width", "Height"];
    private static readonly string[] SizeHintFields = ["RawValue", "UnitLabel", "Precision"];
    private static readonly string[] IntegrityFields = ["Length", "Md5", "Sha256", "Sha1"];
    private static readonly string[] OriginFields = ["OperationId", "PackageFingerprint", "ImportedAtUtc"];
    private static readonly string[] BlobFields = ["RelativeFileName", "Actual"];
    private static readonly string[] SupersessionFields = ["RevisionKey", "SupersededSha256"];

    internal static void Read(JsonElement evidence, JsonElement derived, JsonElement supersedes,
        bool isRepresentation, CancellationToken ct, out MediaOriginalEvidence[]? originalRecords,
        out MediaDerivedRepresentation[]? derivedRecords, out MediaSupersession[]? supersessionRecords)
    {
        ct.ThrowIfCancellationRequested();
        originalRecords = null;
        derivedRecords = null;
        supersessionRecords = null;
        if (supersedes.ValueKind != JsonValueKind.Undefined)
        {
            if (!isRepresentation || supersedes.ValueKind != JsonValueKind.Array
                || supersedes.GetArrayLength() > MaximumRecords) throw Invalid();
            supersessionRecords = new MediaSupersession[supersedes.GetArrayLength()];
            int index = 0;
            foreach (JsonElement item in supersedes.EnumerateArray())
            {
                Fields(item, SupersessionFields, ct);
                supersessionRecords[index++] = new(Text(item.GetProperty("RevisionKey")), Text(item.GetProperty("SupersededSha256")));
            }
        }

        if (!isRepresentation)
        {
            // Do not let legacy projection silently erase even empty/null inventories.
            if (evidence.ValueKind != JsonValueKind.Undefined || derived.ValueKind != JsonValueKind.Undefined) throw Invalid();
            return;
        }

        if (evidence.ValueKind != JsonValueKind.Array || derived.ValueKind != JsonValueKind.Array
            || (long)evidence.GetArrayLength() + derived.GetArrayLength() > MaximumRecords) throw Invalid();
        originalRecords = new MediaOriginalEvidence[evidence.GetArrayLength()];
        int originalIndex = 0;
        foreach (JsonElement item in evidence.EnumerateArray())
        {
            Fields(item, EvidenceFields, ct);
            JsonElement original = item.GetProperty("OriginalByteVersion");
            originalRecords[originalIndex++] = new(Occurrence(item.GetProperty("Occurrence"), ct),
                Metadata(item.GetProperty("Metadata"), ct), (MediaObservedContentStatus)Int(item.GetProperty("IncomingStatus")),
                original.ValueKind == JsonValueKind.Null ? null : Integrity(original, ct),
                Origin(item.GetProperty("Origin"), ct));
        }

        derivedRecords = new MediaDerivedRepresentation[derived.GetArrayLength()];
        int derivedIndex = 0;
        foreach (JsonElement item in derived.EnumerateArray())
        {
            Fields(item, DerivedFields, ct);
            JsonElement blob = item.GetProperty("Blob");
            MediaDerivedBlob? content = null;
            if (blob.ValueKind != JsonValueKind.Null)
            {
                Fields(blob, BlobFields, ct);
                content = new(Text(blob.GetProperty("RelativeFileName")), Integrity(blob.GetProperty("Actual"), ct));
            }
            derivedRecords[derivedIndex++] = new(Occurrence(item.GetProperty("Parent"), ct), Integrity(item.GetProperty("SourceVersion"), ct),
                (MediaDerivedKind)Int(item.GetProperty("Kind")), (MediaDerivedStatus)Int(item.GetProperty("IncomingStatus")),
                content, Origin(item.GetProperty("Origin"), ct));
        }
    }

    internal static bool HasReadableProperty(ReadOnlySpan<byte> bytes, CancellationToken ct)
    {
        // Called only after a syntax failure. Any recoverable property is enough
        // to deny automatic repair, even if it precedes the schema/inventory keys.
        // Do not guess JSON identity with a text search or recover a partial DTO.
        // Unstructured legacy garbage retains its existing backup/rebuild path.
        Utf8JsonReader reader = new(bytes);
        try
        {
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (reader.TokenType == JsonTokenType.PropertyName) return true;
            }
        }
        catch (JsonException) { }
        ct.ThrowIfCancellationRequested();
        return false;
    }

    private static MediaOccurrence Occurrence(JsonElement value, CancellationToken ct)
    {
        Fields(value, OccurrenceFields, ct);
        JsonElement resource = value.GetProperty("Resource");
        Fields(resource, ResourceFields, ct);
        return new MediaOccurrence(new ResourceId(Text(resource.GetProperty("Source")), Text(resource.GetProperty("Board")),
            NullableText(resource.GetProperty("Thread"))), Text(value.GetProperty("PostId")), Int(value.GetProperty("Position")),
            NullableText(value.GetProperty("OriginalRevisionKey")));
    }

    private static CapturedAttachment Metadata(JsonElement value, CancellationToken ct)
    {
        Fields(value, MetadataFields, ct, MetadataOptionalFields);
        JsonElement size = value.GetProperty("ExpectedSize");
        JsonElement deleted = value.GetProperty("IsDeleted");
        if (deleted.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid();
        bool hasWidth = value.TryGetProperty("Width", out JsonElement width);
        bool hasHeight = value.TryGetProperty("Height", out JsonElement height);
        // Pre-dimensions manifests omit both fields. Later writers record the pair.
        if (hasWidth != hasHeight) throw Invalid();
        JsonElement sizeHint = value.GetProperty("ProviderSizeHint");
        MediaProviderSizeHint? hint = null;
        if (sizeHint.ValueKind != JsonValueKind.Null)
        {
            Fields(sizeHint, SizeHintFields, ct);
            hint = new(Text(sizeHint.GetProperty("RawValue")), Text(sizeHint.GetProperty("UnitLabel")),
                (MediaSizePrecision)Int(sizeHint.GetProperty("Precision")));
        }

        return new CapturedAttachment(Int(value.GetProperty("Position")), NullableText(value.GetProperty("MediaId")),
            Text(value.GetProperty("Variant")), NullableText(value.GetProperty("Url")), NullableText(value.GetProperty("OriginalFileName")),
            NullableText(value.GetProperty("PlannedPath")), size.ValueKind == JsonValueKind.Null ? null : Long(size),
            NullableText(value.GetProperty("ExpectedMd5")), deleted.GetBoolean())
        {
            Width = hasWidth ? PositiveNullableInt(width) : null,
            Height = hasHeight ? PositiveNullableInt(height) : null,
            ExpectedSha256 = NullableText(value.GetProperty("ExpectedSha256")),
            ExpectedSha1 = NullableText(value.GetProperty("ExpectedSha1")),
            AttachmentRevisionKey = NullableText(value.GetProperty("AttachmentRevisionKey")),
            ProviderSizeHint = hint
        };
    }

    private static MediaActualIntegrity Integrity(JsonElement value, CancellationToken ct)
    {
        Fields(value, IntegrityFields, ct);
        return new MediaActualIntegrity(Long(value.GetProperty("Length")), Text(value.GetProperty("Md5")), Text(value.GetProperty("Sha256")))
        {
            Sha1 = NullableText(value.GetProperty("Sha1"))
        };
    }

    private static MediaPassiveObservation Origin(JsonElement value, CancellationToken ct)
    {
        Fields(value, OriginFields, ct);
        JsonElement time = value.GetProperty("ImportedAtUtc");
        if (time.ValueKind != JsonValueKind.String || !time.TryGetDateTimeOffset(out DateTimeOffset importedAt)) throw Invalid();
        return new(Text(value.GetProperty("OperationId")), Text(value.GetProperty("PackageFingerprint")), importedAt);
    }

    private static void Fields(JsonElement value, string[] names, CancellationToken ct,
        params string[] optionalNames)
    {
        ct.ThrowIfCancellationRequested();
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        // Every field is required, including nullable fields. The bitset also fails
        // closed on duplicates if this helper is ever used without the outer walker.
        uint seen = 0, optionalSeen = 0;
        foreach (JsonProperty property in value.EnumerateObject())
        {
            ct.ThrowIfCancellationRequested();
            int index = Array.IndexOf(names, property.Name);
            if (index >= 0)
            {
                if ((seen & (1u << index)) != 0) throw Invalid();
                seen |= 1u << index;
                continue;
            }
            int optionalIndex = Array.IndexOf(optionalNames, property.Name);
            if (optionalIndex < 0 || (optionalSeen & (1u << optionalIndex)) != 0) throw Invalid();
            optionalSeen |= 1u << optionalIndex;
        }
        if (seen != (1u << names.Length) - 1) throw Invalid();
    }

    private static string Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : throw Invalid();

    private static string? NullableText(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : Text(value);

    private static int Int(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int result) ? result : throw Invalid();

    private static long Long(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long result) ? result : throw Invalid();

    private static int? PositiveNullableInt(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        int result = Int(value);
        return result > 0 ? result : throw Invalid();
    }

    private static InvalidDataException Invalid() => new("Invalid passive media inventory shape.");
}
