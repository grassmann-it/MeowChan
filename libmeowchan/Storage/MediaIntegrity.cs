using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;

namespace MeowChan.Storage;

public sealed record MediaProviderMetadata(string MediaId, string Variant, string Url, string? OriginalFileName,
    long? ExpectedSize, string? ExpectedMd5, string? ExpectedSha256)
{
    public string? ExpectedSha1 { get; init; }
    public MediaProviderSizeHint? ProviderSizeHint { get; init; }
}
public enum MediaSizePrecision { Unspecified = 0, Rounded = 1, Truncated = 2 }
/// <summary>Provider annotation only. Local byte limits and exact ExpectedSize never use this hint.</summary>
public sealed record MediaProviderSizeHint(string RawValue, string UnitLabel,
    MediaSizePrecision Precision = MediaSizePrecision.Unspecified);
public sealed record MediaActualIntegrity(long Length, string Md5, string Sha256)
{
    /// <summary>Optional for historical evidence; required when the provider supplied SHA-1.</summary>
    public string? Sha1 { get; init; }
}
public sealed record ProviderIntegrityAssessment(bool SizeMismatch, bool Md5Mismatch, bool Sha256Mismatch)
{
    public bool Sha1Mismatch { get; init; }
    public bool IsStrictMatch => !SizeMismatch && !Md5Mismatch && !Sha256Mismatch && !Sha1Mismatch;
    public static ProviderIntegrityAssessment Assess(MediaProviderMetadata provider, MediaActualIntegrity actual)
    {
        MediaIntegrityValidation.ValidateProvider(provider);
        MediaIntegrityValidation.ValidateActual(actual);
        return new(provider.ExpectedSize is long size && size != actual.Length,
            provider.ExpectedMd5 != null && !CryptographicOperations.FixedTimeEquals(
                Convert.FromBase64String(provider.ExpectedMd5), Convert.FromBase64String(actual.Md5)),
            provider.ExpectedSha256 != null && !string.Equals(provider.ExpectedSha256, actual.Sha256, StringComparison.OrdinalIgnoreCase))
        { Sha1Mismatch = provider.ExpectedSha1 != null && (actual.Sha1 == null || !SameSha1(provider.ExpectedSha1, actual.Sha1)) };
    }
    private static bool SameSha1(string first, string second) => CryptographicOperations.FixedTimeEquals(
        Convert.FromBase64String(first), Convert.FromBase64String(second));
}
public sealed record AttachmentRevisionReference(ResourceId Resource, string PostId, int Position, string RevisionKey);
public sealed record SourceMediaIntegrityPolicySnapshot(string ProfileId, string PluginOwnerId, string SourceId,
    bool AllowProviderSizeMd5Mismatch, long Revision);
public interface ISourceMediaIntegrityPolicy
{
    SourceMediaIntegrityPolicySnapshot GetSnapshot();
    ValueTask<MediaAcceptanceLease> AcquireAcceptanceLeaseAsync(long expectedRevision, CancellationToken cancellationToken);
}
public interface ISourceMediaIntegrityPolicyProvider
{
    ISourceMediaIntegrityPolicy? MediaIntegrityPolicy { get; }
}
public abstract class MediaAcceptanceLease : IAsyncDisposable
{
    protected MediaAcceptanceLease(SourceMediaIntegrityPolicySnapshot snapshot) => Snapshot = snapshot;
    public SourceMediaIntegrityPolicySnapshot Snapshot { get; }
    public abstract ValueTask DisposeAsync();
}
public enum MediaAcceptanceKind { Strict, ExplicitProviderMismatch, PassiveImport }
/// <summary>Untrusted historical observation from a package, never a local source permission.</summary>
public sealed record MediaImportedHistory(MediaAcceptanceKind Kind, DateTimeOffset AcceptedAtUtc,
    bool SizeMismatch, bool Md5Mismatch);
/// <summary>Local passive admission provenance. A null incoming key means a locally derived legacy key.
/// Neither this data nor an optional remote history authorizes a download or a new active binding.</summary>
public sealed record MediaPassiveImportRecord(string OperationId, string PackageFingerprint,
    DateTimeOffset ImportedAtUtc, string? IncomingRevisionKey, MediaImportedHistory? History);
public sealed record MediaAcceptanceRecord(MediaAcceptanceKind Kind, bool SizeMismatch, bool Md5Mismatch,
    DateTimeOffset AcceptedAtUtc, string? ProfileId = null, string? PluginOwnerId = null, string? SourceId = null,
    long? PolicyRevision = null);
/// <summary>Declared by a promote root: its binding for <paramref name="RevisionKey"/> replaces the older
/// binding whose bytes have <paramref name="SupersededSha256"/>. Older roots are never rewritten.</summary>
internal sealed record MediaSupersession(string RevisionKey, string SupersededSha256);
public sealed record MediaAttachmentBinding(AttachmentRevisionReference Reference, string AcquisitionRevisionKey,
    string AssetId, MediaProviderMetadata Provider, MediaActualIntegrity Actual, MediaAcceptanceRecord Acceptance)
{
    /// <summary>Required only for PassiveImport. Acceptance then records local import time, not source permission.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MediaPassiveImportRecord? PassiveImport { get; init; }
}

/// <summary>V1 implies unknown provider metadata semantics. Null differs from empty; every UTF-8 component
/// has a signed big-endian Int32 byte length (-1 for null). Numeric fields use invariant decimal text.</summary>
public static class MediaRevisionKeys
{
    private static readonly Encoding KeyEncoding = new UTF8Encoding(false, true);
    public static string CreateAcquisitionKey(ResourceId resource, MediaProviderMetadata provider)
        => Hash(Extended(provider) ? "acq-v2:" : "acq-v1:", resource, provider, null, null);
    public static string CreateAttachmentKey(ResourceId resource, string postId, int position, MediaProviderMetadata provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(postId);
        if (position < 0) throw new ArgumentOutOfRangeException(nameof(position));
        return Hash(Extended(provider) ? "att-v2:" : "att-v1:", resource, provider, postId, position);
    }
    private static bool Extended(MediaProviderMetadata provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider.ExpectedSha1 != null || provider.ProviderSizeHint != null;
    }
    // P-030: one canonical, length-prefixed byte stream in a pooled buffer and a single
    // one-shot SHA-256. Bytes are identical to the former per-field IncrementalHash form.
    private static string Hash(string prefix, ResourceId resource, MediaProviderMetadata provider, string? post, int? position)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(provider);
        bool extended = Extended(provider);
        string? size = provider.ExpectedSize?.ToString(CultureInfo.InvariantCulture);
        MediaProviderSizeHint? hint = provider.ProviderSizeHint;
        string? precision = hint == null ? null : ((int)hint.Precision).ToString(CultureInfo.InvariantCulture);
        string? positionText = position?.ToString(CultureInfo.InvariantCulture);
        int length = Measure(prefix) + Measure(resource.Source) + Measure(resource.Board) + Measure(resource.Thread)
            + Measure(provider.MediaId) + Measure(provider.Variant) + Measure(provider.Url) + Measure(provider.OriginalFileName)
            + Measure(size) + Measure(provider.ExpectedMd5) + Measure(provider.ExpectedSha256);
        if (extended) length += Measure(provider.ExpectedSha1) + Measure(hint?.RawValue) + Measure(hint?.UnitLabel) + Measure(precision);
        if (position.HasValue) length += Measure(post) + Measure(positionText);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            int offset = 0;
            Write(buffer, ref offset, prefix); Write(buffer, ref offset, resource.Source); Write(buffer, ref offset, resource.Board);
            Write(buffer, ref offset, resource.Thread); Write(buffer, ref offset, provider.MediaId); Write(buffer, ref offset, provider.Variant);
            Write(buffer, ref offset, provider.Url); Write(buffer, ref offset, provider.OriginalFileName); Write(buffer, ref offset, size);
            Write(buffer, ref offset, provider.ExpectedMd5); Write(buffer, ref offset, provider.ExpectedSha256);
            if (extended)
            {
                Write(buffer, ref offset, provider.ExpectedSha1); Write(buffer, ref offset, hint?.RawValue);
                Write(buffer, ref offset, hint?.UnitLabel); Write(buffer, ref offset, precision);
            }
            if (position.HasValue) { Write(buffer, ref offset, post); Write(buffer, ref offset, positionText); }
            if (offset != length) throw new InvalidOperationException("Revision key stream length changed while hashing.");
            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(buffer.AsSpan(0, length), digest);
            // Former form: prefix + ToHexString(...).ToLowerInvariant(); identical ASCII output.
            return string.Concat(prefix, Convert.ToHexStringLower(digest));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    // Strict UTF-8 (throwOnInvalidBytes) keeps lone surrogates rejected exactly as before.
    private static int Measure(string? value) => 4 + (value == null ? 0 : KeyEncoding.GetByteCount(value));

    private static void Write(byte[] buffer, ref int offset, string? value)
    {
        if (value == null)
        {
            BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset, 4), -1);
            offset += 4;
            return;
        }
        int written = KeyEncoding.GetBytes(value, buffer.AsSpan(offset + 4));
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset, 4), written);
        offset += 4 + written;
    }
}

internal static class MediaIntegrityValidation
{
    internal static MediaProviderMetadata Provider(DownloadItem item) => new(item.MediaIdentifier, item.Variant,
        item.DownloadUri.AbsoluteUri, item.OriginalFileName, item.ExpectedSize, item.ExpectedMd5, item.ExpectedSha256)
        { ExpectedSha1 = item.ExpectedSha1, ProviderSizeHint = item.ProviderSizeHint };
    internal static ResourceId Resource(DownloadItem item) => new(item.ImageBoard.Name, item.Thread.Board.BoardCode, item.Thread.ThreadId);
    internal static string Acquisition(DownloadItem item) => MediaRevisionKeys.CreateAcquisitionKey(Resource(item), Provider(item));
    internal static void ValidateProvider(MediaProviderMetadata provider)
    {
        if (provider.ExpectedSize < 0 || string.IsNullOrWhiteSpace(provider.MediaId) || string.IsNullOrWhiteSpace(provider.Variant)
            || !Uri.TryCreate(provider.Url, UriKind.Absolute, out _)) throw new InvalidDataException("Invalid provider media metadata.");
        if (provider.ExpectedMd5 != null) ValidateMd5(provider.ExpectedMd5);
        ValidateSha1(provider.ExpectedSha1); ValidateSizeHint(provider.ProviderSizeHint);
        if (provider.ExpectedSha256 != null && !IsSha256(provider.ExpectedSha256)) throw new InvalidDataException("Invalid provider SHA256.");
    }
    internal static void ValidateActual(MediaActualIntegrity actual)
    {
        if (actual.Length < 0 || !IsSha256(actual.Sha256)) throw new InvalidDataException("Invalid measured media integrity.");
        ValidateMd5(actual.Md5); ValidateSha1(actual.Sha1);
    }
    // Historical evidence can omit SHA-1, but a recorded SHA-1 must agree with freshly measured bytes.
    internal static bool MatchesMeasured(MediaActualIntegrity recorded, MediaActualIntegrity measured)
        => recorded.Length == measured.Length && recorded.Md5 == measured.Md5
            && string.Equals(recorded.Sha256, measured.Sha256, StringComparison.OrdinalIgnoreCase)
            && (recorded.Sha1 == null || measured.Sha1 != null && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                Convert.FromBase64String(recorded.Sha1), Convert.FromBase64String(measured.Sha1)));
    internal static bool CompatibleEvidence(MediaActualIntegrity first, MediaActualIntegrity second)
        => first.Length == second.Length && first.Md5 == second.Md5
            && string.Equals(first.Sha256, second.Sha256, StringComparison.OrdinalIgnoreCase)
            && (first.Sha1 == null || second.Sha1 == null || System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                Convert.FromBase64String(first.Sha1), Convert.FromBase64String(second.Sha1)));
    internal static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    internal static void ValidateSha1(string? value)
    {
        if (value == null) return;
        Span<byte> bytes = stackalloc byte[20];
        if (!Convert.TryFromBase64String(value, bytes, out int length) || length != 20)
            throw new InvalidDataException("Invalid provider/actual SHA1.");
    }
    internal static void ValidateSizeHint(MediaProviderSizeHint? hint)
    {
        if (hint == null) return;
        if (hint.RawValue is not { Length: > 0 and <= 64 } || hint.UnitLabel is not { Length: > 0 and <= 32 }
            || !decimal.TryParse(hint.RawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal raw) || raw < 0
            || !Enum.IsDefined(hint.Precision)) throw new InvalidDataException("Invalid provider size hint.");
    }
    private static void ValidateMd5(string value)
    {
        try { if (Convert.FromBase64String(value).Length == 16) return; }
        catch (FormatException) { }
        throw new InvalidDataException("Invalid provider/actual MD5.");
    }
    internal static void ValidateItem(DownloadItem item)
    {
        MediaProviderMetadata provider = Provider(item);
        ValidateProvider(provider);
        string acquisition = Acquisition(item);
        if (item.AcquisitionRevisionKey != null && item.AcquisitionRevisionKey != acquisition)
            throw new InvalidDataException("The acquisition revision differs from its raw metadata.");
        foreach (AttachmentRevisionReference reference in item.AttachmentReferences)
            if (reference.Resource != Resource(item) || reference.RevisionKey != MediaRevisionKeys.CreateAttachmentKey(reference.Resource,
                reference.PostId, reference.Position, provider)) throw new InvalidDataException("Invalid frozen attachment revision.");
    }
    internal static SourceMediaIntegrityPolicySnapshot? AuthorizeAssessment(DownloadItem item, MediaActualIntegrity actual)
    {
        ValidateItem(item);
        if (item.TransportContentLength is long transport && transport != actual.Length
            || item.MaximumActualBytes is long maximum && actual.Length > maximum)
            throw new InvalidDataException("The media body violates its transport length or actual byte limit.");
        ProviderIntegrityAssessment assessment = ProviderIntegrityAssessment.Assess(Provider(item), actual);
        if (assessment.Sha1Mismatch) throw new InvalidDataException("Provider SHA1 does not match the downloaded bytes.");
        if (assessment.Sha256Mismatch) throw new InvalidDataException("Provider SHA256 does not match the downloaded bytes.");
        if (assessment.IsStrictMatch) return null;
        SourceMediaIntegrityPolicySnapshot? policy = item.MediaIntegrityPolicy?.GetSnapshot();
        if (policy == null || item.TransferPolicySnapshot != null && policy != item.TransferPolicySnapshot || !policy.AllowProviderSizeMd5Mismatch || policy.SourceId != Resource(item).Source
            || item.AttachmentReferences.Count == 0)
            throw new InvalidDataException("Provider size or MD5 differs without current source permission and exact references.");
        return policy;
    }
    internal static void ValidateBinding(string key, MediaAttachmentBinding binding)
    {
        if (binding == null || binding.Reference == null || binding.Provider == null || binding.Actual == null || binding.Acceptance == null)
            throw new InvalidDataException("Incomplete attachment binding.");
        ValidateProvider(binding.Provider); ValidateActual(binding.Actual);
        if (key != binding.Reference.RevisionKey || key != MediaRevisionKeys.CreateAttachmentKey(binding.Reference.Resource,
            binding.Reference.PostId, binding.Reference.Position, binding.Provider)
            || binding.AcquisitionRevisionKey != MediaRevisionKeys.CreateAcquisitionKey(binding.Reference.Resource, binding.Provider)
            || !IsSha256(binding.AssetId)) throw new InvalidDataException("Invalid attachment binding identity.");
        ProviderIntegrityAssessment assessment = ProviderIntegrityAssessment.Assess(binding.Provider, binding.Actual);
        MediaAcceptanceRecord acceptance = binding.Acceptance;
        if (acceptance.Kind == MediaAcceptanceKind.PassiveImport)
        {
            ValidatePassiveImport(binding, assessment);
            return;
        }
        if (binding.PassiveImport != null || assessment.Sha1Mismatch || assessment.Sha256Mismatch || assessment.SizeMismatch != acceptance.SizeMismatch || assessment.Md5Mismatch != acceptance.Md5Mismatch
            || !Enum.IsDefined(acceptance.Kind) || acceptance.AcceptedAtUtc == default
            || (assessment.IsStrictMatch ? acceptance.Kind != MediaAcceptanceKind.Strict : acceptance.Kind != MediaAcceptanceKind.ExplicitProviderMismatch)
            || acceptance.Kind == MediaAcceptanceKind.ExplicitProviderMismatch && (string.IsNullOrWhiteSpace(acceptance.ProfileId)
                || string.IsNullOrWhiteSpace(acceptance.PluginOwnerId) || acceptance.SourceId != binding.Reference.Resource.Source || acceptance.PolicyRevision is null or < 0))
            throw new InvalidDataException("Invalid attachment acceptance evidence.");
    }

    private static void ValidatePassiveImport(MediaAttachmentBinding binding, ProviderIntegrityAssessment assessment)
    {
        MediaAcceptanceRecord acceptance = binding.Acceptance;
        MediaPassiveImportRecord? import = binding.PassiveImport;
        if (binding.Provider.Variant != "original" || import == null || !Guid.TryParseExact(import.OperationId, "D", out Guid operation) || operation == Guid.Empty
            || operation.ToString("D") != import.OperationId || !IsSha256(import.PackageFingerprint)
            || import.PackageFingerprint != import.PackageFingerprint.ToLowerInvariant()
            || import.ImportedAtUtc.UtcDateTime == DateTime.MinValue || acceptance.AcceptedAtUtc != import.ImportedAtUtc
            || acceptance.ProfileId != null || acceptance.PluginOwnerId != null || acceptance.SourceId != null || acceptance.PolicyRevision != null
            || acceptance.SizeMismatch != assessment.SizeMismatch || acceptance.Md5Mismatch != assessment.Md5Mismatch
            || import.IncomingRevisionKey != null && import.IncomingRevisionKey != binding.Reference.RevisionKey
            || import.IncomingRevisionKey == null && import.History != null)
            throw new InvalidDataException("Invalid passive media provenance.");
        // Unattributed imported bytes need not agree with untrusted provider expectations.
        // A nonnull claim of historical active acceptance still has its original strict semantics.
        if (import.History is { } history && (history.Kind is not (MediaAcceptanceKind.Strict or MediaAcceptanceKind.ExplicitProviderMismatch)
            || history.AcceptedAtUtc.UtcDateTime == DateTime.MinValue || assessment.Sha1Mismatch || assessment.Sha256Mismatch
            || history.SizeMismatch != assessment.SizeMismatch || history.Md5Mismatch != assessment.Md5Mismatch
            || (history.Kind == MediaAcceptanceKind.Strict) != assessment.IsStrictMatch))
            throw new InvalidDataException("Invalid imported historical observation.");
    }
}

/// <summary>A copied, canonical reference set with value equality across JSON/database roundtrips.</summary>
internal sealed class MediaAttachmentReferences : IReadOnlyList<AttachmentRevisionReference>, IEquatable<MediaAttachmentReferences>
{
    private readonly AttachmentRevisionReference[] _values;
    private MediaAttachmentReferences(AttachmentRevisionReference[] values) => _values = values;
    internal static MediaAttachmentReferences Empty { get; } = new(Array.Empty<AttachmentRevisionReference>());
    internal static MediaAttachmentReferences CopyOf(IEnumerable<AttachmentRevisionReference> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        // P-089: an existing set is immutable, sorted and validated; share it instead of copying.
        if (values is MediaAttachmentReferences existing) return existing;
        AttachmentRevisionReference[] copy = values.ToArray();
        if (copy.Length == 0) return Empty;
        if (copy.Any(reference => reference == null || string.IsNullOrWhiteSpace(reference.RevisionKey)))
            throw new InvalidDataException("Invalid attachment reference set.");
        Array.Sort(copy, (first, second) => StringComparer.Ordinal.Compare(first.RevisionKey, second.RevisionKey));
        for (int index = 1; index < copy.Length; index++)
            if (copy[index - 1].RevisionKey == copy[index].RevisionKey)
                throw new InvalidDataException("An attachment reference set contains duplicate revision keys.");
        return new(copy);
    }
    /// <summary>
    /// The same set with value-equal resource identities taken from <paramref name="share"/>; this set when nothing
    /// changes. Order, keys and equality are untouched: every reference of a thread can name one identity instance.
    /// </summary>
    internal MediaAttachmentReferences WithSharedResources(Func<ResourceId, ResourceId> share)
    {
        AttachmentRevisionReference[]? copy = null;
        for (int index = 0; index < _values.Length; index++)
        {
            AttachmentRevisionReference reference = _values[index];
            if (reference.Resource == null) continue;
            ResourceId shared = share(reference.Resource);
            if (ReferenceEquals(shared, reference.Resource)) continue;
            copy ??= (AttachmentRevisionReference[])_values.Clone();
            copy[index] = reference with { Resource = shared };
        }
        return copy == null ? this : new MediaAttachmentReferences(copy);
    }
    public int Count => _values.Length;
    public AttachmentRevisionReference this[int index] => _values[index];
    public IEnumerator<AttachmentRevisionReference> GetEnumerator() => ((IEnumerable<AttachmentRevisionReference>)_values).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    public bool Equals(MediaAttachmentReferences? other) => other != null && _values.SequenceEqual(other._values);
    public override bool Equals(object? other) => other is MediaAttachmentReferences references && Equals(references);
    public override int GetHashCode()
    {
        HashCode hash = new();
        foreach (AttachmentRevisionReference reference in _values) hash.Add(reference);
        return hash.ToHashCode();
    }
}
