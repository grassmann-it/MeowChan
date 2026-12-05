namespace MeowChan.Downloader;

using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Storage;
using MeowChan.Persistence;
using MeowChan.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Interfaces;

internal sealed class DownloadAdmissionTargetChangedException : Exception { }

public class DownloadItem
{
    // Runtime identity only. A descriptor never owns an admission; only a private
    // execution clone borrows its caller's counted token for that execution.
    private ProfileLease? _contentProfileLease;
    internal ProfileLease? ContentProfileLease { get => _contentProfileLease; init => _contentProfileLease = value; }
    private ProfileAdmissionToken? _profileWriteAdmission;

    // A private queue descriptor for deferred failure only. A later producer
    // epoch must not turn it into executable work that skipped admission I/O.
    internal string? QueueProfileFailure { get; private set; }
    internal DownloadItem WithQueueProfileFailure(string failure)
    {
        DownloadItem copy = (DownloadItem)MemberwiseClone();
        copy.QueueProfileFailure = failure;
        copy.Filter = null;
        return copy;
    }

    internal DownloadItem WithProfileWriteAdmission(ProfileAdmissionToken admission, ProfileLease? expected = null)
    {
        ArgumentNullException.ThrowIfNull(admission);
        if (expected != null && ContentProfileLease != null && !ReferenceEquals(ContentProfileLease, expected))
            throw new InvalidOperationException("The media execution belongs to a different profile lease.");
        DownloadItem copy = (DownloadItem)MemberwiseClone();
        // Keep the actual consumer identity on an execution exposed to filters,
        // even when its original standalone descriptor had no content binding.
        copy._contentProfileLease = expected ?? ContentProfileLease;
        copy._profileWriteAdmission = admission;
        return copy;
    }

    internal ProfileAdmissionToken RequireProfileWriteAdmission(ProfileLease expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (ContentProfileLease != null && !ReferenceEquals(ContentProfileLease, expected))
            throw new InvalidOperationException("The media execution belongs to a different profile lease.");
        ProfileAdmissionToken admission = _profileWriteAdmission
            ?? throw new InvalidOperationException("The media execution has no job-owned profile admission.");
        // Validate exact membership and active Ordinary role against the consumer's
        // actual lease. Neither a path nor the token's own owner is authority here.
        return expected.Admission.RunWithToken(admission,
            () => expected.RunExclusive(() => admission), ProfileAdmissionKind.Ordinary);
    }

    public Uri DownloadUri { get; }
    public string DestinationPath { get; private set; }
    public IImageBoard ImageBoard { get; }
    public IThread Thread { get; }
    public string MediaIdentifier { get; }
    public string Variant { get; }
    public long? ExpectedSize { get; }
    public string? ExpectedMd5 { get; }
    // Runtime-only transport claim. It is intentionally not part of the persisted media identity;
    // Booru originals derive it from the provider extension and validate it before publication.
    internal string? ExpectedMimeType { get; init; }
    internal string? ExpectedTargetVolume { get; private set; }
    internal DownloadRootBinding? ConfirmedChanRoot { get; private set; }
    internal DownloadItem WithConfirmedChanRoot(DownloadRootBinding? root)
    {
        if (ConfirmedChanRoot == root) return this;
        DownloadItem copy = (DownloadItem)MemberwiseClone();
        copy.ConfirmedChanRoot = root;
        return copy;
    }
    // Unbound work supplies this and requires an initial volume probe. Execution never reroutes an accepted descriptor.
    internal Func<bool>? IsAdmissionTargetCurrent { get; init; }
    internal DownloadItem WithTargetVolume(string? volume)
    {
        if (volume == ExpectedTargetVolume) return this;
        DownloadItem copy = (DownloadItem)MemberwiseClone();
        copy.ExpectedTargetVolume = volume;
        return copy;
    }

    internal void RequireTargetVolume()
    {
        if (ExpectedTargetVolume != null &&
            DownloadVolumeIdentity.Read(Path.GetDirectoryName(DestinationPath)!) != ExpectedTargetVolume)
            throw new DriveNotFoundException("The original download volume is unavailable.");
    }
    public string? ExpectedSha256 { get; init; }
    public string? ExpectedSha1 { get; init; }
    public MeowChan.Storage.MediaProviderSizeHint? ProviderSizeHint { get; init; }
    /// <summary>Optional thumbnail URL for clearly marked preview-only fallback when an archived original returns HTTP 404.</summary>
    internal Uri? ThumbnailUri { get; init; }
    /// <summary>True when this descriptor downloads a preview-only fallback thumbnail, never an original.</summary>
    internal bool PreviewOnly { get; init; }
    /// <summary>Original attachment revision keys (newline-delimited) this preview-only fallback stands in for when originals are missing.</summary>
    internal string? PreviewForRevisionKeys { get; init; }
    public string? AcquisitionRevisionKey { get; init; }
    private IReadOnlyList<AttachmentRevisionReference> _attachmentReferences = MediaAttachmentReferences.Empty;
    public IReadOnlyList<AttachmentRevisionReference> AttachmentReferences
    {
        get => _attachmentReferences;
        init => _attachmentReferences = MediaAttachmentReferences.CopyOf(value);
    }
    public ISourceMediaIntegrityPolicy? MediaIntegrityPolicy { get; init; }
    // Frozen on the queue's private copy, never read from a later rebind of the same thread.
    internal long WorkOperationId { get; private set; }
    internal string? WorkResourceUrl { get; private set; }
    internal long? WorkGeneration { get; private set; }
    internal DownloadItem WithWorkAuthority(string url, long generation)
    {
        DownloadItem copy = (DownloadItem)MemberwiseClone();
        copy.WorkOperationId = PerformanceDiagnostics.NextId();
        copy.WorkResourceUrl = url;
        copy.WorkGeneration = generation;
        return copy;
    }
    internal Func<CancellationToken, ValueTask<IDisposable>>? AcquirePublicationFence { get; private set; }
    internal DownloadItem WithPublicationFence(Func<CancellationToken, ValueTask<IDisposable>>? acquire)
    {
        DownloadItem copy = (DownloadItem)MemberwiseClone();
        copy.AcquirePublicationFence = acquire;
        return copy;
    }
    internal Action? AuthorizePublication { get; private set; }
    internal DownloadItem WithPublicationAuthorization(Action? authorize)
    {
        DownloadItem copy = (DownloadItem)MemberwiseClone();
        copy.AuthorizePublication = authorize;
        return copy;
    }
    internal long? TransportContentLength { get; private set; }
    internal SourceMediaIntegrityPolicySnapshot? TransferPolicySnapshot { get; private set; }
    internal long? MaximumActualBytes { get; set; }
    internal DownloadItem WithTransportLength(long? length)
    {
        DownloadItem copy = (DownloadItem)MemberwiseClone();
        copy.TransportContentLength = length;
        copy.TransferPolicySnapshot = MediaIntegrityPolicy?.GetSnapshot();
        return copy;
    }
    public string? OriginalFileName { get; }
    public string? LegacyPath { get; private set; }
    internal DownloadItem WithObservedPaths(string destination, string? legacy)
    {
        if (DestinationPath == destination && LegacyPath == legacy) return this;
        DownloadItem copy = (DownloadItem)MemberwiseClone();
        copy.DestinationPath = destination;
        copy.LegacyPath = legacy;
        return copy;
    }
    internal IOriginalMediaFilter? Filter { get; set; }
    internal string? FilterPostId { get; set; }
    internal int FilterPosition { get; set; }

#pragma warning disable RS0027 // Preserve the existing optional-argument API while adding a distinct explicit-variant overload.
    public DownloadItem(Uri downloadUri, string destinationPath, IImageBoard imageBoard, IThread thread, string mediaIdentifier,
        long? expectedSize = null, string? expectedMd5 = null, string? originalFileName = null, string? legacyPath = null)
        : this(downloadUri, destinationPath, imageBoard, thread, mediaIdentifier, expectedSize, expectedMd5, originalFileName, legacyPath, "original") { }

#pragma warning restore RS0027
    public DownloadItem(Uri downloadUri, string destinationPath, IImageBoard imageBoard, IThread thread, string mediaIdentifier,
        long? expectedSize, string? expectedMd5, string? originalFileName, string? legacyPath, string variant)
    {
        if (downloadUri == null)
        {
            throw new ArgumentNullException(nameof(downloadUri));
        }

        if (string.IsNullOrEmpty(destinationPath))
        {
            throw new ArgumentNullException(nameof(destinationPath));
        }

        if (imageBoard == null)
        {
            throw new ArgumentNullException(nameof(imageBoard));
        }

        if (thread == null)
        {
            throw new ArgumentNullException(nameof(thread));
        }

        if (string.IsNullOrEmpty(mediaIdentifier))
        {
            throw new ArgumentNullException(nameof(mediaIdentifier));
        }

        DestinationPath = Path.GetFullPath(destinationPath);

        DownloadUri = downloadUri;
        ImageBoard = imageBoard;
        MediaIntegrityPolicy = (imageBoard as ISourceMediaIntegrityPolicyProvider)?.MediaIntegrityPolicy;
        Thread = thread;
        MediaIdentifier = mediaIdentifier;
        MeowChan.Rules.MediaRuleScope.ValidateIdentity(variant, nameof(variant));
        Variant = variant;
        if (expectedSize < 0) throw new ArgumentOutOfRangeException(nameof(expectedSize));
        ExpectedSize = expectedSize;
        ExpectedMd5 = expectedMd5;
        OriginalFileName = originalFileName;
        LegacyPath = legacyPath;

    }
}
