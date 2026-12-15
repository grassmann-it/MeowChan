using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using MeowChan.Import;
using MeowChan.Persistence;

namespace MeowChan.Storage;

internal sealed record RelocationPlan(string Directory, string Identity, ResourceId[] Threads, string[] WorkUrls,
    BooruPostKey[] Booru, Guid[] Imports, RelocationFile[] Files, string[] RequestedNames, bool Waiting, Guid? Ownership,
    bool Shared)
{
    internal long Bytes => Files.Sum(file => file.Length);
}

internal sealed record RelocationSelection(ResourceId[] Threads, string[] WorkUrls, BooruPostKey[] Booru, Guid[] Imports,
    string[]? Directories = null, BooruPostKey[]? PendingBooru = null);

internal sealed record RelocationInventory(RelocationPlan[] Plans, string[] Roots, Dictionary<string, string> Identities,
    StorageRelocationIssue[] Findings, RelocationSelection Selection, string? SourceFingerprint,
    IReadOnlyList<StorageRelocationBooruDirectory> BooruDirectories)
{
    internal bool Waiting => Plans.Any(plan => plan.Waiting)
        || Array.Exists(Findings, issue => issue.Code == StorageRelocationIssueCode.PendingTransfer);
}

internal sealed class StorageRelocationInventory(ProfileLease lease, DownloadQueue queue, StorageRelocationReferences references,
    StorageRelocationOwnership ownership)
{
    internal RelocationInventory Read(StorageRelocationRequest request, string? currentRoot,
        IReadOnlyDictionary<string, string>? expectedIdentities, CancellationToken token,
        RelocationSelection? confirmed = null, string? onlyDirectory = null, bool includeRootEntries = false,
        bool fingerprintSources = false)
    {
        RelocationReferences snapshot = references.Read(token);
        string destination = request.DestinationRoot;
        bool all = request.Scope == StorageRelocationScope.AllManaged;
        var selectedIds = (confirmed?.Threads ?? (all
            ? snapshot.Archives.Select(owner => owner.Id).Distinct().ToArray() : (request.Threads ?? []).ToArray())).ToHashSet();
        bool Selected(ResourceId id) => selectedIds.Contains(id);
        var selectedUrls = (confirmed?.WorkUrls ?? snapshot.Archives.Where(owner => Selected(owner.Id)).Select(owner => owner.Url)
            .Concat(snapshot.Work.Where(entry => all || entry.Media.Any(media =>
                media.AttachmentReferences.Any(reference => Selected(reference.Resource)))).Select(entry => entry.Resource.Url))
            .Distinct(StringComparer.Ordinal).ToArray()).ToHashSet(StringComparer.Ordinal);
        var selectedBooru = (confirmed?.Booru ?? (all && request.IncludeBooru
            ? snapshot.Booru.Where(post => post.LocalAssetId != null || post.HasPendingOriginal).Select(post => post.Identity).ToArray() : [])).ToHashSet();
        var selectedImports = (confirmed?.Imports ?? (all ? snapshot.Imports.Select(batch => batch.Id).ToArray() : [])).ToHashSet();
        HashSet<string> candidates = snapshot.Archives.Where(owner => Selected(owner.Id))
            .Select(owner => owner.Directory).ToHashSet(StorageRelocationPaths.Comparer);
        Dictionary<string, RelocationArchiveOwner[]> archiveByDir = snapshot.Archives.GroupBy(owner => owner.Directory,
            StorageRelocationPaths.Comparer).ToDictionary(group => group.Key, group => group.ToArray(), StorageRelocationPaths.Comparer);
        Dictionary<string, ManualImportBatch[]> importByDir = snapshot.Imports.GroupBy(batch => StorageRelocationPaths.Normalize(batch.Directory),
            StorageRelocationPaths.Comparer).ToDictionary(group => group.Key, group => group.ToArray(), StorageRelocationPaths.Comparer);
        var booruByDir = snapshot.Booru.Where(post => post.LocalPath != null)
            .GroupBy(post => MediaDirectory(post.LocalPath!), StorageRelocationPaths.Comparer)
            .ToDictionary(group => group.Key, group => group.ToArray(), StorageRelocationPaths.Comparer);
        var workByDir = snapshot.Work.SelectMany(entry => entry.Media.SelectMany(media =>
                WorkDirectories(media).Select(directory => (Directory: directory, Entry: entry, Media: media))))
            .ToLookup(item => item.Directory, StorageRelocationPaths.Comparer);
        var confirmedPendingBooru = confirmed?.PendingBooru?.ToHashSet();
        var pendingBooru = snapshot.Booru.Where(post => post.HasPendingOriginal && selectedBooru.Contains(post.Identity)
            && (confirmedPendingBooru == null || confirmedPendingBooru.Contains(post.Identity))).ToArray();
        var pendingBooruByDir = pendingBooru.Where(post => post.OriginalOutputRoot != null)
            .ToLookup(BoundBooruDirectory, StorageRelocationPaths.Comparer);

        candidates.UnionWith(importByDir.Where(pair => pair.Value.Any(batch => selectedImports.Contains(batch.Id))).Select(pair => pair.Key));
        candidates.UnionWith(booruByDir.Where(pair => pair.Value.Any(post => selectedBooru.Contains(post.Identity))).Select(pair => pair.Key));
        candidates.UnionWith(pendingBooruByDir.Select(group => group.Key));
        foreach (var group in workByDir)
            if (group.Any(item => selectedUrls.Contains(item.Entry.Resource.Url)))
                candidates.Add(group.Key);
        if (confirmed?.Directories is { } confirmedDirectories) candidates.IntersectWith(confirmedDirectories);
        if (onlyDirectory != null) candidates.IntersectWith([onlyDirectory]);

        LegacyTrashDirectoryReservations trashReservations = LegacyTrashStore.ReadDirectoryReservations(lease.ProfileDirectory);
        List<StorageRelocationIssue> findings = new();
        List<RelocationPlan> plans = new();
        HashSet<string> allowedDirectories = new(StorageRelocationPaths.Comparer);
        HashSet<BooruPostKey> allowedPendingBooru = new();
        HashSet<string> roots = new(StorageRelocationPaths.Comparer);
        Dictionary<string, string> identities = new(StorageRelocationPaths.Comparer);
        Dictionary<string, RegularProfileFileIdentity>? fileIdentities = fingerprintSources ? new(StorageRelocationPaths.Comparer) : null;
        HashSet<(ulong, ulong)> physicalCandidates = new();
        if (snapshot.ExternalRoots.Any(root => StorageRelocationReferences.Overlap(root, destination)))
            findings.Add(new(StorageRelocationIssueCode.ExternalFolder, destination, "The destination overlaps a read-only folder source.", true));
        if (currentRoot != null)
        {
            string normalizedCurrent = StorageRelocationPaths.Normalize(currentRoot);
            if (!StorageRelocationPaths.Equal(normalizedCurrent, destination))
                CheckRoot(normalizedCurrent, allowAbsent: true);
        }
        ResourceId[] priority = (request.Threads ?? []).ToArray();
        foreach (string directory in candidates.OrderBy(Priority).ThenBy(path => path, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            int firstFinding = findings.Count;
            InspectDirectory(directory);
            for (int i = firstFinding; i < findings.Count; i++)
                findings[i] = findings[i] with { SourceDirectory = directory };
        }

        void InspectDirectory(string directory)
        {
            if (trashReservations.Contains(directory))
            {
                findings.Add(StorageRelocationIssues.LegacyTrashReservation(directory));
                return;
            }
            RelocationArchiveOwner[] archiveOwners = archiveByDir.GetValueOrDefault(directory) ?? [];
            ManualImportBatch[] importOwners = importByDir.GetValueOrDefault(directory) ?? [];
            BooruPostRecord[] booruOwners = booruByDir.GetValueOrDefault(directory) ?? [];
            var workItems = workByDir[directory].ToArray();
            string[] declaredRoots = workItems.Select(item => StorageRelocationPaths.Normalize(item.Entry.Resource.OutputRoot))
                .Where(root => StorageRelocationPaths.Inside(root, directory)).Distinct(StorageRelocationPaths.Comparer).ToArray();
            declaredRoots = [..declaredRoots, ..archiveOwners.Select(owner => InferArchiveRoot(directory, owner.Id)).OfType<string>()];
            foreach (string root in declaredRoots.Where(root => !StorageRelocationPaths.Equal(root, destination))) CheckRoot(root);
            if (StorageRelocationPaths.Inside(destination, directory))
            {
                if (StorageRelocationPaths.Equal(destination, directory))
                    findings.Add(new(StorageRelocationIssueCode.UnsafePath, directory, "The destination is a managed media directory.", true));
                return;
            }

            if (StorageRelocationReferences.Overlap(lease.ProfileDirectory, directory)
                || snapshot.ProfileRoots.Any(root => StorageRelocationReferences.Overlap(root, directory)))
            {
                findings.Add(new(StorageRelocationIssueCode.ProfileOwned, directory, "Profile-owned archive payload remains with its profile."));
                return;
            }

            if (snapshot.ExternalRoots.Any(root => StorageRelocationReferences.Overlap(root, directory)))
            {
                findings.Add(new(StorageRelocationIssueCode.ExternalFolder, directory, "This directory overlaps a read-only folder source."));
                return;
            }

            bool pending = queue.HasStorageRelocationTransfer(directory)
                || workItems.Any(item => item.Media.Status is MediaWorkStatus.Ready or MediaWorkStatus.Waiting || item.Media.ManualAttempt)
                || snapshot.Work.Any(entry => entry.Resource.CapturePending
                    && archiveOwners.Any(owner => owner.Url == entry.Resource.Url))
                || importOwners.Any(batch => batch.State == ManualImportBatchState.Copying)
                || pendingBooruByDir.Contains(directory);
            bool SelectedArchive(RelocationArchiveOwner owner) => Selected(owner.Id);
            bool shared = archiveOwners.Any(owner => !SelectedArchive(owner))
                || importOwners.Any(batch => !selectedImports.Contains(batch.Id))
                || booruOwners.Any(post => !selectedBooru.Contains(post.Identity))
                || workItems.Any(item => !selectedUrls.Contains(item.Entry.Resource.Url));
            if (shared)
                findings.Add(new(StorageRelocationIssueCode.SharedDirectory, directory, "Another owner can retain references to this source."));
            try
            {
                ProfileSnapshot.CheckProfileEntry(directory);
                if (!StorageRelocationPaths.Exists(directory))
                {
                    if (expectedIdentities?.ContainsKey(directory) == true)
                        findings.Add(new(StorageRelocationIssueCode.DeviceChanged, directory, "The recorded source directory is absent.", true));
                    else if (pending && !StorageRelocationPaths.Inside(directory, destination)) AddPending(directory);
                    else if (!pending)
                        findings.Add(new(StorageRelocationIssueCode.MissingMedia, directory, "The referenced media directory is absent."));
                    return;
                }

                StorageRelocationPaths.VerifySeparate(directory, destination);
                ProfileDirectoryIdentity identity = StorageRelocationPaths.DirectoryIdentity(directory);
                CheckIdentity(directory, identity);
                if (!physicalCandidates.Add(identity.Key))
                {
                    findings.Add(new(StorageRelocationIssueCode.UnsafePath, directory, "Multiple paths resolve to this source directory.", true));
                    return;
                }
                if (pending) AddPending(directory);
                roots.Add(declaredRoots.FirstOrDefault() ?? directory);
                var (files, requested, manifest) = ReadManifest(directory, findings, fileIdentities, token);
                if (files.Length == 0) return;
                if (archiveOwners.All(owner => !SelectedArchive(owner))
                    && booruOwners.All(post => !selectedBooru.Contains(post.Identity))
                    && importOwners.All(batch => !selectedImports.Contains(batch.Id)))
                {
                    if (!pending) findings.Add(new(StorageRelocationIssueCode.UnresolvedReference, directory,
                        "There is work for these files, but no archive or catalog owner can be switched."));
                    return;
                }
                if (booruOwners.Where(post => selectedBooru.Contains(post.Identity)).Any(post => post.LocalAssetId is not { } id
                        || manifest?.FindById(id) is not { } asset || !StorageRelocationPaths.Equal(asset.Path, post.LocalPath))
                    || importOwners.Where(batch => selectedImports.Contains(batch.Id)).SelectMany(batch => batch.Items)
                        .Any(item => item.State == ManualImportItemState.Committed
                        && (item.AssetId is not { } id || manifest?.FindById(id) is not { } asset
                            || asset.RequestedFileName != item.RequestedFileName || asset.Length != item.Length
                            || !string.Equals(asset.Sha256, item.Sha256, StringComparison.OrdinalIgnoreCase))))
                {
                    findings.Add(new(StorageRelocationIssueCode.UnresolvedReference, directory, "A catalog link has no matching published asset in this manifest."));
                    return;
                }
                Guid? sourceOwnership = ownership.Find(directory, identity.RelocationToken, files);
                if (sourceOwnership is null)
                    findings.Add(new(StorageRelocationIssueCode.UnownedSource, directory, ""));
                else if (!shared && !OperatingSystem.IsWindows())
                    findings.Add(StorageRelocationIssues.SourceReleaseUnsupported(directory));
                plans.Add(new(directory, identity.RelocationToken,
                    archiveOwners.Where(SelectedArchive).Select(owner => owner.Id).Distinct().ToArray(),
                    archiveOwners.Where(SelectedArchive).Select(owner => owner.Url)
                        .Concat(workItems.Where(item => selectedUrls.Contains(item.Entry.Resource.Url))
                            .Select(item => item.Entry.Resource.Url)).Distinct(StringComparer.Ordinal).ToArray(),
                    booruOwners.Where(post => selectedBooru.Contains(post.Identity)).Select(post => post.Identity).ToArray(),
                    importOwners.Where(batch => selectedImports.Contains(batch.Id)).Select(batch => batch.Id).ToArray(),
                    files, requested, pending, sourceOwnership, shared));
                allowedDirectories.Add(directory);
            }
            catch (StorageRelocationFileException error) { findings.Add(error.Issue with { BlocksStart = true }); }
            catch (ProfileLinkedEntryException error)
            {
                findings.Add(new(StorageRelocationIssueCode.UnsafePath, error.Path, error.Message, true));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                findings.Add(new(StorageRelocationIssueCode.UnresolvedReference, directory, error.Message, true));
            }
        }

        if (includeRootEntries && !findings.Any(issue => issue.BlocksStart))
        {
            string[] managedDirectories = archiveByDir.Keys.Concat(importByDir.Keys).Concat(booruByDir.Keys)
                .Concat(workByDir.Select(group => group.Key)).Distinct(StorageRelocationPaths.Comparer).ToArray();
            foreach (string root in roots.Where(root => !managedDirectories.Contains(root, StorageRelocationPaths.Comparer)))
            {
                token.ThrowIfCancellationRequested();
                int unknown = Directory.EnumerateFileSystemEntries(root)
                    .Count(entry => !managedDirectories.Any(directory => StorageRelocationPaths.Inside(entry, directory)));
                if (unknown != 0)
                    findings.Add(new(StorageRelocationIssueCode.UnmanagedEntries, root,
                        FormattableString.Invariant($"{unknown} entries at the download root have no managed reference and will stay at the source.")));
            }
        }
        BooruPostKey[] unboundBooru = pendingBooru.Where(post => post.OriginalOutputRoot == null).Select(post => post.Identity).ToArray();
        if (onlyDirectory == null && unboundBooru.Length != 0)
        {
            allowedPendingBooru.UnionWith(unboundBooru);
            findings.Add(new(StorageRelocationIssueCode.PendingTransfer, destination, "A selected Booru original is still awaiting publication."));
        }
        if (snapshot.Booru.Any(post => selectedBooru.Contains(post.Identity) && post.LocalAssetId != null && post.LocalPath == null))
            findings.Add(new(StorageRelocationIssueCode.UnresolvedReference, destination, "A linked Booru original has no recorded file path."));
        RelocationSelection selection = new(selectedIds.ToArray(), selectedUrls.ToArray(), selectedBooru.ToArray(), selectedImports.ToArray(),
            allowedDirectories.ToArray(), allowedPendingBooru.ToArray());
        string? fingerprint = fileIdentities is null ? null : Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Selection = Canonical(selection),
            Sources = identities.Where(pair => candidates.Contains(pair.Key) || StorageRelocationPaths.Equal(pair.Key, request.PreviousRoot))
                .OrderBy(pair => pair.Key, StringComparer.Ordinal),
            Files = fileIdentities.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            Plans = plans.Select(plan => plan with
            {
                Threads = OrderThreads(plan.Threads), WorkUrls = plan.WorkUrls.Order(StringComparer.Ordinal).ToArray(),
                Booru = OrderBooru(plan.Booru), Imports = plan.Imports.Order().ToArray()
            })
        })));
        StorageRelocationBooruDirectory[] booruDirectories = includeRootEntries
            ? booruByDir.SelectMany(pair => pair.Value.Select(post => new StorageRelocationBooruDirectory(pair.Key, post.Identity)))
                .Concat(pendingBooruByDir.SelectMany(group => group.Select(post => new StorageRelocationBooruDirectory(group.Key, post.Identity))))
                .Distinct().ToArray()
            : [];
        return new(plans.ToArray(), roots.Order(StringComparer.Ordinal).ToArray(), identities, findings.Distinct().ToArray(), selection,
            fingerprint, booruDirectories);

        void AddPending(string directory)
        {
            findings.Add(new(StorageRelocationIssueCode.PendingTransfer, directory, "A transfer or capture is still pending at this directory."));
            allowedDirectories.Add(directory);
            allowedPendingBooru.UnionWith(pendingBooruByDir[directory].Select(post => post.Identity));
        }

        int Priority(string directory)
        {
            if (priority.Length == 0 || !archiveByDir.TryGetValue(directory, out RelocationArchiveOwner[]? owners)) return int.MaxValue;
            return owners.Select(owner => Array.IndexOf(priority, owner.Id)).Where(index => index >= 0)
                .DefaultIfEmpty(int.MaxValue).Min();
        }

        void CheckRoot(string root, bool allowAbsent = false)
        {
            if (identities.ContainsKey(root)) return;
            try
            {
                if (allowAbsent && !StorageRelocationPaths.Exists(root))
                {
                    if (StorageRelocationPaths.Inside(root, destination) || StorageRelocationPaths.Inside(destination, root))
                        throw new StorageRelocationFileException(StorageRelocationIssueCode.UnsafePath, root, "The source and destination overlap.");
                    ProfileSnapshot.CheckProfileEntry(root);
                    if (expectedIdentities?.ContainsKey(root) == true)
                        throw new StorageRelocationFileException(StorageRelocationIssueCode.DeviceChanged, root, "The recorded source directory is absent.");
                    return;
                }
                StorageRelocationPaths.VerifySeparate(root, destination);
                CheckIdentity(root, StorageRelocationPaths.DirectoryIdentity(root));
                roots.Add(root);
            }
            catch (StorageRelocationFileException error) { findings.Add(error.Issue with { BlocksStart = true }); }
            catch (ProfileLinkedEntryException error) { findings.Add(new(StorageRelocationIssueCode.UnsafePath, error.Path, error.Message, true)); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            { findings.Add(new(StorageRelocationIssueCode.DeviceChanged, root, error.Message, true)); }
        }

        void CheckIdentity(string path, ProfileDirectoryIdentity identity)
        {
            if (expectedIdentities?.TryGetValue(path, out string? expected) == true && expected != identity.RelocationToken)
                throw new StorageRelocationFileException(StorageRelocationIssueCode.DeviceChanged, path, "The recorded source identity changed.");
            identities[path] = identity.RelocationToken;
        }
    }

    private static RelocationSelection Canonical(RelocationSelection selection) => new(OrderThreads(selection.Threads),
        selection.WorkUrls.Order(StringComparer.Ordinal).ToArray(), OrderBooru(selection.Booru), selection.Imports.Order().ToArray(),
        selection.Directories?.Order(StringComparer.Ordinal).ToArray(), selection.PendingBooru is { } pending ? OrderBooru(pending) : null);

    internal static string BoundBooruDirectory(BooruPostRecord post)
    {
        BooruMediaKey original = post.OriginalIdentity;
        string directory = original.UsesLegacyLayout
            ? Path.Combine(post.OriginalOutputRoot!, BooruOriginalQueue.ProviderDirectoryName, post.PostId)
            : Path.Combine(post.OriginalOutputRoot!, "booru", original.StorageId);
        return StorageRelocationPaths.Normalize(directory);
    }

    private static ResourceId[] OrderThreads(ResourceId[] threads) => threads.OrderBy(id => id.Source, StringComparer.Ordinal)
        .ThenBy(id => id.Board, StringComparer.Ordinal).ThenBy(id => id.Thread, StringComparer.Ordinal).ToArray();

    private static BooruPostKey[] OrderBooru(BooruPostKey[] posts) => posts.OrderBy(post => post.SourceId, StringComparer.Ordinal)
        .ThenBy(post => post.InstanceId, StringComparer.Ordinal)
        .ThenBy(post => post.PostId, StringComparer.Ordinal).ToArray();

    private static (RelocationFile[] Files, string[] Requested, MediaAssetSnapshot? Manifest) ReadManifest(string directory,
        List<StorageRelocationIssue> findings, Dictionary<string, RegularProfileFileIdentity>? fileIdentities, CancellationToken token)
    {
        const string legacy = ".ochan-manifest.json";
        string current = Path.Combine(directory, MediaStore.ManifestFileName);
        string former = Path.Combine(directory, legacy);
        ProfileSnapshot.CheckProfileEntry(current);
        ProfileSnapshot.CheckProfileEntry(former);
        MediaAssetSnapshot manifest = MediaStore.ReadAssetSnapshotAsync(directory, token).GetAwaiter().GetResult();
        if (manifest.Status != MediaManifestStatus.Available || manifest.Generation is not { } generation)
        {
            if (manifest.Status == MediaManifestStatus.Corrupt || Directory.EnumerateFileSystemEntries(directory).Any())
                findings.Add(new(StorageRelocationIssueCode.UnresolvedReference, directory,
                    manifest.Warning ?? "There is no managed manifest. Loose files stay at the source."));
            return ([], [], null);
        }

        Dictionary<string, RelocationFile> files = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> requested = new(StorageRelocationPaths.Comparer);
        for (int offset = 0; offset < manifest.Count; offset += 500)
            foreach (MediaAssetReference asset in manifest.GetPage(offset, 500))
            {
                token.ThrowIfCancellationRequested();
                Add(Path.GetFileName(asset.Path), asset.Length, asset.Sha256);
                requested.Add(asset.RequestedFileName);
            }
        foreach (MediaDerivedRepresentation member in manifest.DerivedRepresentations)
            if (member.Blob is { } blob) Add(blob.RelativeFileName, blob.Actual.Length, blob.Actual.Sha256);
        if (files.Count == 0) return ([], [], null);
        string manifestPath = StorageRelocationPaths.Exists(current) ? current : former;
        using (FileStream stream = RegularProfileFile.OpenRead(manifestPath))
            Add(Path.GetFileName(manifestPath), stream.Length, generation);

        int unknown = Directory.EnumerateFileSystemEntries(directory)
            .Count(path => !files.ContainsKey(Path.GetFileName(path))
                && Path.GetFileName(path) is not (".meowchan-store.lock" or ".ochan-store.lock"
                    or StorageRelocationOwnership.ReceiptName));
        if (unknown != 0)
            findings.Add(new(StorageRelocationIssueCode.UnmanagedEntries, directory,
                FormattableString.Invariant($"{unknown} entries are outside the verified manifest and will stay at the source.")));
        return (files.Values.OrderBy(file => file.Name, StringComparer.Ordinal).ToArray(),
            requested.Order(StringComparer.Ordinal).ToArray(), manifest);

        void Add(string name, long length, string sha256)
        {
            if (!StorageRelocationJournal.SafeFileName(name))
                throw new InvalidDataException("A manifest file name is unsafe on the destination.");
            string path = Path.Combine(directory, name);
            ProfileSnapshot.CheckProfileEntry(path);
            if (!StorageRelocationPaths.Exists(path))
                throw new StorageRelocationFileException(StorageRelocationIssueCode.MissingMedia, path, "A manifest file is absent.");
            using FileStream stream = RegularProfileFile.OpenRead(path);
            if (stream.Length != length)
                throw new InvalidDataException("A manifest file differs in length from its published record.");
            if (fileIdentities != null)
            {
                RegularProfileFileIdentity identity = RegularProfileFile.TryGetIdentity(stream)
                    ?? throw new InvalidDataException("A managed file's identity could not be verified.");
                if (RegularProfileFile.TryGetIdentity(path) != identity
                    || fileIdentities.TryGetValue(path, out var previous) && previous != identity)
                    throw new InvalidDataException("A managed file changed while the source inventory was read.");
                fileIdentities[path] = identity;
            }
            RelocationFile file = new(name, length, sha256.ToUpperInvariant());
            if (!files.TryAdd(name, file) && files[name] != file)
                throw new InvalidDataException("Manifest members conflict at one destination name.");
        }
    }

    private static string? InferArchiveRoot(string directory, ResourceId id)
    {
        if (id.Thread == null) return null;
        string? board = Path.GetDirectoryName(directory);
        string? source = board == null ? null : Path.GetDirectoryName(board);
        string? root = source == null ? null : Path.GetDirectoryName(source);
        if (root == null) return null;
        try
        {
            return StorageRelocationPaths.Equal(directory, StorageLayout.GetThreadDirectory(root, id.Source, id.Board, id.Thread))
                ? root : null;
        }
        catch (ArgumentException) { return null; } // Opaque identifiers rely on the durable work root.
    }

    private static IEnumerable<string> WorkDirectories(MediaWork media)
    {
        yield return MediaDirectory(media.DestinationPath);
        if (media.LegacyPath is { } legacy) yield return MediaDirectory(legacy);
    }

    internal static string MediaDirectory(string path) => Path.GetDirectoryName(StorageRelocationPaths.Normalize(path))
        ?? throw new InvalidDataException("A work or catalog file path has no parent directory.");
}
