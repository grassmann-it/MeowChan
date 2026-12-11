using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private Task _mediaInventoryTask = Task.CompletedTask;

    private bool CanRunMediaInventory() => State == DesktopSessionState.Ready
        && _downloadQueue.CanRunMediaInventory
        && _profileLease.Admission.Phase == ProfileAdmissionPhase.Ready;

    /// <summary>Shares the configured background verification read budget with background media scans.</summary>
    internal IntegrityReadMeter.Scope MeasureBackgroundMediaReads() => _downloadQueue.MeasureVerificationReads();

    private void StartMediaInventory() => _mediaInventoryTask = Task.Run(RunMediaInventoryAsync);

    private async Task RunMediaInventoryAsync()
    {
        CancellationToken token = _startupCancellation.Token;
        try
        {
            var sweep = new MediaInventorySweep(ProfileDirectory, (path, reason) =>
                _logger.Warning("Local media inventory: {Reason} at {Path}; no repair was attempted", reason, path));
            var cursor = new MediaInventoryCursor();
            await Task.Delay(TimeSpan.FromMinutes(5), token).ConfigureAwait(false);
            while (true)
            {
                if (CanRunMediaInventory())
                {
                    using var reads = _downloadQueue.MeasureVerificationReads();
                    int start = cursor.Lane++ % 3;
                    bool slot = true;
                    var work = GetThreadWorkSnapshots();
                    // Rotate first access to the single byte slot, so a permanently busy lane cannot starve another.
                    try
                    {
                        for (int i = 0; i < 3 && CanRunMediaInventory(); i++)
                        {
                            int lane = (i + start) % 3;
                            try
                            {
                                if (await RunMediaInventorySliceAsync(sweep, cursor, work, lane, slot, token).ConfigureAwait(false)) slot = false;
                            }
                            catch (Exception error) when (ArchiveLocalFileCheck.IsReadFailure(error))
                            {
                                PerformanceDiagnostics.Record("media.inventory", "inventory-unavailable", value: lane);
                            }
                        }
                    }
                    finally { sweep.ClearPassCache(); }
                }
                await Task.Delay(TimeSpan.FromMinutes(1), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { _logger.Warning(error, "Local media inventory stopped"); }
    }

    private sealed class MediaInventoryCursor
    {
        internal int Lane, Booru, WorkThread, WorkMedia, ArchiveThread, ArchiveDirectory, ArchiveAsset;
        internal ArchiveThreadCursor? After;
        internal MediaIndexPage? Page;
        internal readonly MediaInventorySweep.ArchiveDirectoryCursor ArchiveView = new();
        internal ThreadWorkSnapshot? WorkOwner;
        internal IReadOnlyList<MediaWork>? RetainedWork;
    }

    private async Task<bool> RunMediaInventorySliceAsync(MediaInventorySweep sweep, MediaInventoryCursor cursor,
        IReadOnlyList<ThreadWorkSnapshot> work, int lane, bool slot, CancellationToken token)
    {
        const int scanBudget = 16;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TimeSpan period = TimeSpan.FromHours(_downloadQueue.CompletedMediaVerificationHours);
        if (lane == 0)
        {
            for (int i = 0; i < scanBudget && CanRunMediaInventory(); i++)
            {
                token.ThrowIfCancellationRequested();
                if (cursor.WorkThread >= work.Count) { cursor.WorkThread = 0; ResetWork(); break; }
                var thread = work[cursor.WorkThread];
                bool Allowed() => CanRunMediaInventory() && _registry.IsChanInventoryInactive(thread.Url);
                if (!Allowed()) { cursor.WorkThread++; ResetWork(); continue; }
                if (!ReferenceEquals(cursor.WorkOwner, thread))
                {
                    try
                    {
                        cursor.RetainedWork = thread.Intent == WorkIntent.Suppressed && _registry.StorageRelocationWorkStore is { } journal
                            ? journal.ReadCompletedArchiveReceipts(thread.Url, token) : thread.Media;
                        cursor.WorkOwner = thread;
                    }
                    catch (Exception error) when (ArchiveLocalFileCheck.IsReadFailure(error))
                    { cursor.WorkThread++; ResetWork(); throw; }
                }
                var files = cursor.RetainedWork!;
                if (cursor.WorkMedia >= files.Count) { cursor.WorkThread++; ResetWork(); continue; }
                var media = files[cursor.WorkMedia++];
                if (await ObserveWorkOriginalAsync(sweep, media, Allowed, slot, period, now, token).ConfigureAwait(false)) return true;
            }
        }
        else if (lane == 1 && _registry.BooruCatalog is { } catalog && CanRunMediaInventory() && catalog.HasLinkedOriginals())
        {
            var posts = catalog.Read(sweepTemporaries: false).Posts;
            for (int i = 0; i < scanBudget && CanRunMediaInventory(); i++)
            {
                token.ThrowIfCancellationRequested();
                if (cursor.Booru >= posts.Count) { cursor.Booru = 0; break; }
                var post = posts[cursor.Booru++];
                if (await ObserveBooruInventoryOriginalAsync(sweep, _profileLease, catalog, post, CanRunMediaInventory,
                    () => CanPeriodicallyVerifyBooru(post), slot, period, now, token).ConfigureAwait(false)) return true;
            }
        }
        else if (lane == 2)
        {
            // Journal pruning retains only location receipts. Page the archived directories separately
            // so a thread remains visible to the inventory after its executable generation is gone.
            var archive = _content.Catalog;
            if (cursor.Page == null)
            {
                cursor.Page = await archive.ReadInventoryPageAsync(cursor.After, token).ConfigureAwait(false);
                cursor.ArchiveThread = cursor.ArchiveDirectory = cursor.ArchiveAsset = 0;
            }
            MediaIndexPage page = cursor.Page;
            if (cursor.ArchiveThread >= page.Items.Count)
            {
                cursor.After = page.Items.Count < ArchiveReader.MediaIndexPageSize ? null : page.Cursors[^1];
                cursor.Page = null;
                cursor.ArchiveView.Clear();
                return false;
            }
            var summary = page.Items[cursor.ArchiveThread];
            bool Allowed() => CanRunMediaInventory() && _registry.IsChanInventoryInactive(summary.Url);
            if (!Allowed()) { AdvanceThread(); return false; }
            var dirs = page.Directories?[cursor.ArchiveThread]
                ?? await archive.ReadInventoryDirectoriesAsync(summary.Id, token).ConfigureAwait(false);
            if (cursor.ArchiveDirectory >= dirs.Count) { AdvanceThread(); return false; }
            string directory = dirs[cursor.ArchiveDirectory];
            try
            {
                if (!CanReadInventoryDirectory(directory, null)) { AdvanceDirectory(); return false; }
                var journal = _registry.StorageRelocationWorkStore;
                var transfers = journal?.ReadCompletedArchiveReceipts(summary.Url, token) ?? [];
                var receipts = transfers.Where(media => ProfileSnapshot.PathComparer.Equals(Path.GetDirectoryName(media.DestinationPath), directory))
                    .ToLookup(media => media.CommittedAssetId, StringComparer.Ordinal);
                var knownVolumes = journal?.ReadArchivedMediaStorage(summary.Url, summary.Id, token)
                    .Where(item => ProfileSnapshot.PathComparer.Equals(item.Directory, directory) && item.Volume != null)
                    .Select(item => item.Volume).Distinct(StringComparer.Ordinal).ToArray() ?? [];
                if (knownVolumes.Length > 1 || knownVolumes.Length == 1 && !CanReadInventoryDirectory(directory, knownVolumes[0]))
                { AdvanceDirectory(); return false; }
                var identity = ProfileDirectoryIdentity.Capture(directory);
                var (view, changed) = await cursor.ArchiveView.ReadAsync(directory, identity,
                    Config.ArchiveInventoryCacheKiB, token).ConfigureAwait(false);
                if (changed) cursor.ArchiveAsset = 0;
                MediaAssetSnapshot manifest = view.Manifest;
                ArchiveLocalFileCheckThread? archived = null;
                bool readLegacyClaims = false;
                foreach (var asset in manifest.GetPage(cursor.ArchiveAsset, scanBudget))
                {
                    if (!Allowed()) return false;
                    cursor.ArchiveAsset++;
                    var receipt = receipts[asset.AssetId].LastOrDefault();
                    if (receipt != null)
                    {
                        if (await ObserveWorkOriginalAsync(sweep, receipt, Allowed, slot, period, now, token,
                            knownPath: TryMatchKnownManifestPath(receipt, asset), archiveView: view).ConfigureAwait(false)) return true;
                        continue;
                    }
                    // A directory alone can be shared. Require a thread binding or a legacy
                    // attachment claim backed by the registered, unchanged manifest generation.
                    var claims = view.Bindings[asset.AssetId];
                    if (!claims.Any(binding => binding.Reference.Resource == summary.Id))
                    {
                        if (claims.Any()) continue;
                        if (!readLegacyClaims)
                        {
                            archived = await archive.ReadInventoryClaimsAsync(summary.Id, token).ConfigureAwait(false);
                            readLegacyClaims = true;
                        }
                        if (archived == null || !archived.Registrations.TryGetValue(directory, out var registration)
                            || registration.DirectoryIdentity != identity.RelocationToken || registration.ManifestGeneration != manifest.Generation
                            || !archived.LegacyAttachments.Any(attachment => attachment.MediaId == asset.MediaIdentifier
                                && attachment.Variant == asset.Variant && attachment.Url == asset.SourceUrl
                                && MediaAttachmentResolver.LegacyMatches(attachment, asset))) continue;
                    }
                    var original = new MediaInventorySweep.Original(directory, asset.RequestedFileName, asset.AssetId,
                        asset.Path, asset.MediaIdentifier, asset.Variant);
                    if (await sweep.ObserveAsync(original, Allowed, () => !_downloadQueue.CheckInactiveMediaOnlyOnChange,
                        slot, period, now, token, archiveView: view).ConfigureAwait(false)) return true;
                }
                if (cursor.ArchiveAsset >= manifest.Count) AdvanceDirectory();
            }
            catch (Exception error) when (ArchiveLocalFileCheck.IsReadFailure(error))
            { AdvanceDirectory(); throw; }
        }
        return false;

        void ResetWork() { cursor.WorkOwner = null; cursor.RetainedWork = null; cursor.WorkMedia = 0; }
        void AdvanceThread()
        {
            cursor.ArchiveThread++;
            cursor.ArchiveDirectory = cursor.ArchiveAsset = 0;
            cursor.ArchiveView.Clear();
        }
        void AdvanceDirectory()
        {
            cursor.ArchiveDirectory++;
            cursor.ArchiveAsset = 0;
            cursor.ArchiveView.Clear();
        }
    }

    internal static string? TryMatchKnownManifestPath(MediaWork media, MediaAssetReference asset) =>
        media.CommittedAssetId == asset.AssetId && asset.Variant == media.Variant
        && asset.RequestedFileName == Path.GetFileName(media.DestinationPath)
        && (media.MediaIdentifier == null || asset.MediaIdentifier == media.MediaIdentifier)
            ? asset.Path : null;

    private Task<bool> ObserveWorkOriginalAsync(MediaInventorySweep sweep, MediaWork media, Func<bool> allowed,
        bool slot, TimeSpan period, DateTimeOffset now, CancellationToken token, string? knownPath = null,
        MediaInventorySweep.ArchiveDirectoryView? archiveView = null)
    {
        if (media is not { Status: MediaWorkStatus.Succeeded, CommittedAssetId: { } asset }
            || Path.GetDirectoryName(media.DestinationPath) is not { } directory
            || !CanReadInventoryDirectory(directory, media.TargetVolume)) return Task.FromResult(false);
        VerifiedOriginalStamp? verified = media.VerificationReceipt is { } receipt
            && receipt.Volume == media.TargetVolume && receipt.Stamp.AssetId == asset
            && Path.IsPathFullyQualified(receipt.Stamp.OriginalPath)
            && ProfileSnapshot.PathComparer.Equals(Path.GetDirectoryName(receipt.Stamp.OriginalPath), directory)
            ? receipt.Stamp : null;
        var original = new MediaInventorySweep.Original(directory, Path.GetFileName(media.DestinationPath),
            asset, knownPath, media.MediaIdentifier, media.Variant, verified, media.LocalOriginal);
        return sweep.ObserveAsync(original, allowed, () => !_downloadQueue.CheckInactiveMediaOnlyOnChange, slot, period, now, token, archiveView);
    }

    private static bool CanReadInventoryDirectory(string directory, string? volume) =>
        Path.IsPathFullyQualified(directory) && !VirtualMediaManifests.OwnsDirectory(directory) && Directory.Exists(directory)
        && !FolderSourceEntries.NeedsRecall(File.GetAttributes(directory))
        && (volume == null || DownloadVolumeIdentity.Read(directory, requireExistingDirectory: true) == volume);

    internal static Task<bool> ObserveBooruInventoryOriginalAsync(MediaInventorySweep sweep, ProfileLease lease,
        BooruCatalogStore catalog, BooruPostRecord post, Func<bool> canRun, Func<bool> periodicAllowed,
        bool slot, TimeSpan period, DateTimeOffset now, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (BooruMediaProjection.DirectoryOf(post) is not { } directory || !Allowed()
            || !CanReadInventoryDirectory(directory, post.OriginalOutputVolume)) return Task.FromResult(false);
        var original = new MediaInventorySweep.Original(directory, null, post.LocalAssetId!, post.LocalPath,
            post.OriginalIdentity.StorageId, BooruOriginalDownloadPlan.Variant);
        return sweep.ObserveAsync(original, Allowed, periodicAllowed, slot, period, now, token);

        bool Allowed()
        {
            if (!canRun()) return false;
            try
            {
                // The cursor supplies a candidate, not authority. Re-read rules, current link and
                // pending content evidence together, without holding the lease during media I/O.
                return lease.TryRunExclusive(() =>
                {
                    var current = catalog.Read(sweepTemporaries: false);
                    if (current.TryGetPost(post.Identity) is not { } linked || linked.LocalAssetId != post.LocalAssetId
                        || linked.LocalPath != post.LocalPath || linked.OriginalOutputVolume != post.OriginalOutputVolume) return false;
                    var boundary = new MediaContentBoundary(new BooruContentProfileStore(lease).Load().Filter, () => current);
                    return boundary.ReasonFor(post.Identity) == BooruContentReason.Allowed;
                }, out bool allowed) && allowed;
            }
            catch (Exception error) when (error is ObjectDisposedException || ArchiveLocalFileCheck.IsReadFailure(error))
            {
                return false;
            }
        }
    }

    private bool CanPeriodicallyVerifyBooru(BooruPostRecord post)
    {
        BooruSessionComposition? composition;
        lock (_booruSync) composition = _booruCompositions.GetValueOrDefault(post.SourceId);
        if (post.OriginalWasWithdrawn || post.Post.IsDeleted || post.Post.IsBanned
            || composition is not { IsAvailable: true } || composition.Services.WatchersWithheld) return false;
        return HasReachableOriginalWatcher(post, composition.WatcherHost.Scheduler.CanPeriodicallyVerifyOriginal);
    }

    internal static bool HasReachableOriginalWatcher(BooruPostRecord post, Func<string, bool> canVerifyWatcher) =>
        post.Identity.InstanceId == BooruPostKey.DefaultInstance
        && post.Findings.Any(finding => finding.Kind == BooruFindingKind.Watcher && finding.WatcherId is { } id
            && canVerifyWatcher(id));
}
