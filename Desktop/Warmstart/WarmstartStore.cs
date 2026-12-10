using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Desktop.Warmstart;

/// <summary>Lease-scoped, disposable display data. A miss always leaves live restoration in charge.</summary>
internal sealed class WarmstartStore : IWarmstartReader
{
    private static readonly ConditionalWeakTable<ProfileLease, WarmstartStore> Owners = new();
    private readonly ProfileLease _lease;
    private readonly Guid _profileId;
    private readonly Guid _profileGeneration;
    private readonly string _parent;
    private readonly string _root;
    private readonly object _state = new();
    private readonly object _revocations = new();
    private readonly HashSet<string> _revoked = new(StringComparer.Ordinal);
    private readonly WarmstartMemoryBudget _memory = new();
    private WarmstartBudget _budget;
    private readonly Dictionary<string, long> _sectionGenerations = new(StringComparer.Ordinal);
    private long _generation;
    private long _allGenerations;
    private bool _invalidatingAll;
    private bool _updatingPolicy;

    internal WarmstartStore(ProfileLease lease, Guid profileId, Guid profileGeneration, Config config,
        TimeProvider? clock = null)
    {
        _lease = lease;
        _profileId = profileId;
        _profileGeneration = profileGeneration;
        _budget = WarmstartBudget.FromConfig(config);
        _parent = Path.Combine(lease.ProfileDirectory, "cache");
        _root = Path.Combine(_parent, "warmstart-v1");
        Writer = new(this, clock ?? TimeProvider.System);
        Owners.Add(lease, this);
    }

    internal WarmstartWriter Writer { get; }

    internal event Action<string, ProfileAdmissionToken>? CheckpointPersisted;
    internal Action? BeforeTempFlushForTests { get; set; }
    internal Action? BeforeReplaceForTests { get; set; }
    internal Action? AfterReplaceForTests { get; set; }
    internal Action? BeforePayloadAllocationForTests { get; set; }

    internal bool IsReady => _lease.Admission.Phase == ProfileAdmissionPhase.Ready;

    internal ProfileAdmissionToken EnterOrdinaryWriter(CancellationToken token) => _lease.Admission.EnterOrdinaryWriter(token);

    internal bool TryGetPublication(string section, out long generation)
    {
        lock (_state)
        {
            generation = CurrentGeneration(section);
            return IsReady && Allows(section);
        }
    }

    private bool Allows(string section) => !_updatingPolicy && !_invalidatingAll && !_revoked.Contains(section) && _budget.Allows(section);

    private long CurrentGeneration(string section) => Math.Max(_allGenerations, _sectionGenerations.GetValueOrDefault(section));

    internal bool IsPublicationCurrent(string section, long generation)
    {
        lock (_state)
            return generation == CurrentGeneration(section) && Allows(section);
    }

    internal IDisposable? TryReserveModelBytes(int bytes)
    {
        lock (_state)
            return _updatingPolicy || _invalidatingAll || _budget.CacheBytes == 0 ? null : _memory.TryReserve(bytes, _budget.MemoryBytes);
    }

    public WarmstartRead TryRead(string section, int schema, CancellationToken token) =>
        TryRead(section, schema, token, accept: null);

    /// <summary>
    /// Reads the current generation and, when it misses or its payload is rejected by
    /// <paramref name="accept"/>, the retained previous generation. A busy profile monitor is
    /// reported as <see cref="WarmstartMissReason.LeaseBusy"/> so the startup reader can retry.
    /// </summary>
    internal WarmstartRead TryRead(string section, int schema, CancellationToken token,
        Func<ReadOnlyMemory<byte>, bool>? accept, bool displayOnly = false)
    {
        if (!ValidSection(section) || schema < 1) return Miss(WarmstartMissReason.Schema);
        if (token.IsCancellationRequested) return Miss(WarmstartMissReason.Io);
        try
        {
            return _lease.TryRunExclusive(() => ReadWithPrevious(section, schema, token, accept, displayOnly), out WarmstartRead result)
                ? result : Miss(WarmstartMissReason.LeaseBusy);
        }
        catch (FileNotFoundException) { return Miss(WarmstartMissReason.Missing); }
        catch (DirectoryNotFoundException) { return Miss(WarmstartMissReason.Missing); }
        catch (JsonException) { return Miss(WarmstartMissReason.Parse); }
        catch (Exception error) when (IsCacheError(error)) { return Miss(WarmstartMissReason.Io); }
    }

    private WarmstartRead ReadWithPrevious(string section, int schema, CancellationToken token,
        Func<ReadOnlyMemory<byte>, bool>? accept, bool displayOnly)
    {
        WarmstartRead primary = ReadFile(section, schema, token, SectionPath(section), accept, displayOnly: displayOnly);
        if (primary.IsHit) return primary;
        if (primary.Reason is WarmstartMissReason.Disabled or WarmstartMissReason.LeaseBusy) return primary;
        string previous = PreviousPath(section);
        if (RegularProfileFile.TryGetIdentity(previous) is null) return primary;
        WarmstartRead retained = ReadFile(section, schema, token, previous, accept, displayOnly: displayOnly);
        if (retained.IsHit) return retained;
        return primary.Reason == WarmstartMissReason.Missing ? retained : primary;
    }

    private WarmstartRead ReadFile(string section, int schema, CancellationToken token, string path,
        Func<ReadOnlyMemory<byte>, bool>? accept, bool countAgainstMemory = true, bool displayOnly = false)
    {
        try { return ReadCore(section, schema, token, path, accept, countAgainstMemory, displayOnly); }
        catch (FileNotFoundException) { return Miss(WarmstartMissReason.Missing); }
        catch (DirectoryNotFoundException) { return Miss(WarmstartMissReason.Missing); }
        catch (JsonException) { return Miss(WarmstartMissReason.Parse); }
        catch (Exception error) when (IsCacheError(error)) { return Miss(WarmstartMissReason.Io); }
    }

    private WarmstartRead ReadCore(string section, int schema, CancellationToken token, string path,
        Func<ReadOnlyMemory<byte>, bool>? accept, bool countAgainstMemory, bool displayOnly)
    {
        WarmstartBudget budget;
        long generation;
        lock (_state)
        {
            if (!Allows(section)) return Miss(WarmstartMissReason.Disabled);
            budget = _budget;
            generation = CurrentGeneration(section);
        }
        if (_profileId == Guid.Empty || _profileGeneration == Guid.Empty)
            return Miss(WarmstartMissReason.Identity);
        // A boot-local device number or unavailable volume ID must not hide an otherwise valid display snapshot.
        // The live profile lease and cache directory handle still guard against path replacement.
        string? directoryIdentity = displayOnly ? null : ReadProfileDirectoryIdentity();
        if (displayOnly) EnsureLeasedProfileDirectory();
        if (!TreatAsDirectory(_root)) return Miss(WarmstartMissReason.Missing);
        RejectLink(path);
        var directory = ProfileDirectoryIdentity.Capture(_root);
        using var rootHandle = directory.OpenMatchingDirectory(_root);
        using FileStream file = RegularProfileFile.OpenReadRelative(rootHandle, Path.GetFileName(path), bufferSize: 1);
        long length = file.Length;
        if (length > budget.CacheBytes || length > budget.SectionBytes + WarmstartEnvelope.MaximumHeaderBytes + WarmstartEnvelope.Overhead)
            return Miss(WarmstartMissReason.TooLarge);

        // Validate the bounded header and stated/actual payload lengths before allocating a payload buffer.
        Span<byte> prefix = stackalloc byte[WarmstartEnvelope.MaximumHeaderBytes + 32];
        int prefixLength = file.ReadAtLeast(prefix, (int)Math.Min(length, prefix.Length), throwOnEndOfStream: false);
        RegularProfileFile.CountLocalDiskRead(prefixLength);
        if (prefixLength == 0) return Miss(WarmstartMissReason.Parse);

        WarmstartHeader header = WarmstartEnvelope.Decode(prefix[..prefixLength], out int offset);
        if (header.Format != WarmstartEnvelope.Format || header.Section != section || header.Schema != schema)
            return Miss(WarmstartMissReason.Schema);
        if (header.ProfileId != _profileId || header.ProfileGeneration != _profileGeneration
            || (directoryIdentity != null && header.ProfileDirIdentity != directoryIdentity))
            return Miss(WarmstartMissReason.Identity);
        if (header.PayloadLength > budget.SectionBytes) return Miss(WarmstartMissReason.TooLarge);
        if (header.PayloadLength <= 0 || offset + (long)header.PayloadLength + 1 != length)
            return Miss(WarmstartMissReason.Parse);

        if (countAgainstMemory) BeforePayloadAllocationForTests?.Invoke();
        byte[]? payload = countAgainstMemory
            ? _memory.TryAllocate(header.PayloadLength, budget.MemoryBytes) : new byte[header.PayloadLength];
        if (payload is null) return Miss(WarmstartMissReason.TooLarge);
        int buffered = Math.Min(prefixLength - offset, payload.Length);
        prefix.Slice(offset, buffered).CopyTo(payload);
        int consumed = buffered;
        try
        {
            while (consumed < payload.Length)
            {
                token.ThrowIfCancellationRequested();
                int read = file.Read(payload.AsSpan(consumed, Math.Min(64 * 1024, payload.Length - consumed)));
                if (read == 0) return Miss(WarmstartMissReason.Parse);
                consumed += read;
            }
        }
        finally { RegularProfileFile.CountLocalDiskRead(consumed - buffered); }

        int tail = prefixLength > offset + payload.Length ? prefix[offset + payload.Length] : file.ReadByte();
        if (tail != '}' || file.ReadByte() != -1 || file.Length != length)
            return Miss(WarmstartMissReason.Parse);
        if (!WarmstartEnvelope.MatchesHash(payload, header.PayloadSha256)) return Miss(WarmstartMissReason.Hash);
        WarmstartEnvelope.ValidatePayload(payload, token);
        directory.EnsureMatches(_root);
        if (displayOnly) EnsureLeasedProfileDirectory();
        else if (ReadProfileDirectoryIdentity() != directoryIdentity) return Miss(WarmstartMissReason.Identity);
        if (accept is not null && !accept(payload)) return Miss(WarmstartMissReason.Parse);

        lock (_state)
            return generation == CurrentGeneration(section) && Allows(section)
                ? WarmstartRead.Hit(header, payload) : Miss(WarmstartMissReason.Disabled);
    }

    internal void Publish(string section, int schema, string revision, long generation, DateTimeOffset capturedAtUtc,
        ReadOnlyMemory<byte> payload, ProfileAdmissionToken admission, CancellationToken token)
    {
        WarmstartBudget budget;
        lock (_state)
        {
            if (generation != CurrentGeneration(section) || !Allows(section)) return;
            budget = _budget;
        }
        if (_profileId == Guid.Empty || _profileGeneration == Guid.Empty || payload.IsEmpty
            || payload.Length > budget.SectionBytes || payload.Length > budget.MemoryBytes)
            return;
        // The producer owns its capture. Freeze bytes before hashing, validating and writing them.
        using IDisposable? memory = _memory.TryReserve(payload.Length, budget.MemoryBytes);
        if (memory is null) return;
        byte[] frozen = payload.ToArray();
        WarmstartEnvelope.ValidatePayload(frozen, token);

        _lease.RunStoreWrite(admission, () =>
        {
            string identity = ReadProfileDirectoryIdentity();
            WarmstartHeader header = new(WarmstartEnvelope.Format, section, schema, Config.CurrentInstalledVersion(),
                _profileId, _profileGeneration, identity, revision, capturedAtUtc, frozen.Length, WarmstartEnvelope.Hash(frozen));
            byte[] metadata = WarmstartEnvelope.Encode(header);
            if (metadata.Length > WarmstartEnvelope.MaximumHeaderBytes) return false;

            EnsureCacheDirectory();
            var directory = ProfileDirectoryIdentity.Capture(_root);
            RemoveOrphanTemps(token);
            long required = metadata.Length + (long)frozen.Length + WarmstartEnvelope.Overhead;
            // The retained previous generation is replaced by the current primary, so only the
            // new primary consumes additional budget; its old copy is freed by the same rotation.
            string previous = PreviousPath(section);
            long replaceable = RegularProfileFile.TryGetIdentity(previous)?.Size ?? 0;
            long cacheSize = CacheSize(budget.CacheBytes, token);
            // CacheSize reports the limit plus one once the directory is already over budget;
            // do not let a large retained file mask that overflow.
            if (cacheSize > budget.CacheBytes || cacheSize - replaceable > budget.CacheBytes - required) return false;

            string path = SectionPath(section);
            RejectLinkedOrSpecialFile(path);
            RejectLinkedOrSpecialFile(previous);
            string temp = Path.Combine(_root, ".warmstart-" + Guid.NewGuid().ToString("N") + ".tmp");
            RegularProfileFileIdentity? temporaryIdentity = null;
            bool ownsTemp = false;
            try
            {
                using (var file = new FileStream(temp, WriteOptions()))
                {
                    ownsTemp = true;
                    temporaryIdentity = RegularProfileFile.TryGetIdentity(file);
                    if (temporaryIdentity is null) throw new IOException("Warmstart temporary file identity is unavailable.");
                    file.Write(WarmstartEnvelope.Start);
                    file.Write(metadata);
                    file.Write(WarmstartEnvelope.Separator);
                    file.Write(frozen);
                    file.Write(WarmstartEnvelope.End);
                    BeforeTempFlushForTests?.Invoke();
                    file.Flush(flushToDisk: true);
                    temporaryIdentity = RegularProfileFile.TryGetIdentity(file)
                        ?? throw new IOException("Warmstart temporary file identity is unavailable.");
                }
                if (RegularProfileFile.TryGetIdentity(temp) is not { } closed
                    || !SameFile(closed, temporaryIdentity!.Value) || closed.Size != required)
                    throw new IOException("Warmstart temporary file changed.");
                temporaryIdentity = closed;
                BeforeReplaceForTests?.Invoke();
                lock (_state)
                {
                    if (generation != CurrentGeneration(section) || !Allows(section)) return false;
                    token.ThrowIfCancellationRequested();
                    if (ReadProfileDirectoryIdentity() != identity) throw new IOException("Warmstart profile changed.");
                    EnsureCacheIdentity(directory);
                    RejectLinkedOrSpecialFile(path);
                    if (RegularProfileFile.TryGetIdentity(temp) != temporaryIdentity)
                        throw new IOException("Warmstart temporary file changed.");
                    // Demote only a fully verified primary generation. A corrupt current file is
                    // replaced without touching an already valid retained generation.
                    if (RegularProfileFile.TryGetIdentity(path) is not null
                        && ReadFile(section, schema, token, path, accept: null, countAgainstMemory: false).IsHit)
                    {
                        token.ThrowIfCancellationRequested();
                        File.Move(path, previous, overwrite: true);
                    }
                    File.Move(temp, path, overwrite: true);
                    ownsTemp = false;
                }
                AfterReplaceForTests?.Invoke();
                SyncDirectory(_root, directory);
                CheckpointPersisted?.Invoke(section, admission);
                return true;
            }
            finally
            {
                if (ownsTemp) DeleteOwnedTemp(temp, temporaryIdentity, directory);
            }
        });
    }

    /// <summary>Reconcile a configuration already read from disk, including initial opt-outs.</summary>
    internal void ApplySettings(Config config, ProfileAdmissionToken? admission = null) =>
        CommitSettings(config, static () => { }, admission);

    /// <summary>Revoke before saving and enable only after the authoritative save succeeds.</summary>
    internal void CommitSettings(Config config, Action persist, ProfileAdmissionToken? admission = null)
    {
        ArgumentNullException.ThrowIfNull(persist);
        WarmstartBudget next = WarmstartBudget.FromConfig(config);
        lock (_revocations)
        {
            lock (_state)
            {
                _allGenerations = ++_generation;
                _sectionGenerations.Clear();
                _updatingPolicy = true;
            }
            Writer.Discard(null);
            MutateCache(admission, () =>
            {
                RemoveOrphanTemps(CancellationToken.None);
                if (next.CacheBytes == 0)
                    DeleteSections(null);
                else
                {
                    if (!next.SaveUrlsOnExit) DeleteSections(WarmstartBudget.Downloads);
                    if (CacheSize(next.CacheBytes, CancellationToken.None) > next.CacheBytes) DeleteSections(null);
                }
            });
            // Keep the new policy blocked across the authoritative write. A failed save can be
            // retried and cannot accidentally enable publication under the uncommitted policy.
            persist();
            lock (_state)
            {
                _budget = next;
                _updatingPolicy = false;
            }
        }
    }

    internal void Invalidate(string? section, ProfileAdmissionToken? admission = null)
    {
        if (section != null && !ValidSection(section)) throw new ArgumentException("Invalid section.", nameof(section));
        lock (_revocations)
        {
            lock (_state)
            {
                if (section == null)
                {
                    _allGenerations = ++_generation;
                    _sectionGenerations.Clear();
                    _invalidatingAll = true;
                }
                else
                {
                    _sectionGenerations[section] = ++_generation;
                    _revoked.Add(section);
                }
            }
            Writer.Discard(section);
            MutateCache(admission, () =>
            {
                DeleteSections(section);
                RemoveOrphanTemps(CancellationToken.None);
            });
            lock (_state)
            {
                if (section == null)
                {
                    _revoked.Clear();
                    _invalidatingAll = false;
                }
                else _revoked.Remove(section);
            }
        }
    }

    private void MutateCache(ProfileAdmissionToken? admission, Action mutate)
    {
        using ProfileAdmissionToken? own = admission == null ? _lease.Admission.EnterStoreWriter() : null;
        _lease.RunStoreWrite(admission ?? own!, () =>
        {
            ReadProfileDirectoryIdentity();
            if (!TreatAsDirectory(_root)) return false;
            var directory = ProfileDirectoryIdentity.Capture(_root);
            mutate();
            SyncDirectory(_root, directory);
            return true;
        });
    }

    private void DeleteSections(string? section)
    {
        if (section != null)
        {
            DeleteRegularFile(SectionPath(section));
            DeleteRegularFile(PreviousPath(section));
            return;
        }
        foreach (string path in Directory.EnumerateFiles(_root))
        {
            string file = Path.GetFileName(path);
            string? name = file.EndsWith(".json.prev", StringComparison.Ordinal) ? file[..^10]
                : file.EndsWith(".json", StringComparison.Ordinal) ? file[..^5] : null;
            if (name != null && ValidSection(name)) DeleteRegularFile(path);
        }
    }

    private void RemoveOrphanTemps(CancellationToken token)
    {
        foreach (string path in Directory.EnumerateFiles(_root))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            if (name.Length == 47 && name.StartsWith(".warmstart-", StringComparison.Ordinal)
                && name.EndsWith(".tmp", StringComparison.Ordinal) && Guid.TryParseExact(name.AsSpan(11, 32), "N", out _))
                DeleteRegularFile(path);
        }
    }

    private long CacheSize(long limit, CancellationToken token)
    {
        long size = 0;
        foreach (string path in Directory.EnumerateFileSystemEntries(_root))
        {
            token.ThrowIfCancellationRequested();
            if (RegularProfileFile.TryGetIdentity(path) is not { } identity)
                throw new IOException("Unrecognized entry in the warmstart directory.");
            if (identity.Size > limit - size) return limit + 1;
            size += identity.Size;
        }
        return size;
    }

    private string ReadProfileDirectoryIdentity()
    {
        string profile = _lease.ProfileDirectory;
        EnsureLeasedProfileDirectory();
        string entry = ProfileDirectoryIdentity.Capture(profile).RelocationToken;
        // A durable filesystem identity lets the same POSIX directory survive a
        // change to its boot-local device number. Keep the full token otherwise.
        if (ProfileDirectoryIdentity.UsesBootLocalDeviceNumber
            && DownloadVolumeIdentity.Read(profile, requireExistingDirectory: true) is { } volume)
            return volume + "/" + entry[17..];
        return entry;
    }

    private void EnsureLeasedProfileDirectory()
    {
        RejectLink(_lease.ProfileDirectory);
        _lease.EnsureDirectoryIdentity();
    }

    private void EnsureCacheDirectory()
    {
        if (!TreatAsDirectory(_parent))
        {
            CreatePrivateDirectory(_parent);
            SyncDirectory(_lease.ProfileDirectory, ProfileDirectoryIdentity.Capture(_lease.ProfileDirectory));
        }
        if (!TreatAsDirectory(_root))
        {
            CreatePrivateDirectory(_root);
            SyncDirectory(_parent, ProfileDirectoryIdentity.Capture(_parent));
        }
    }

    private static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        RejectLink(path);
    }

    private static bool TreatAsDirectory(string path)
    {
        FileAttributes? attributes = RejectLink(path);
        if (attributes == null) return false;
        if ((attributes.Value & FileAttributes.Directory) == 0) throw new IOException("Invalid warmstart directory.");
        return true;
    }

    private void EnsureCacheIdentity(ProfileDirectoryIdentity directory)
    {
        RejectLink(_root);
        directory.EnsureMatches(_root);
    }

    private static void SyncDirectory(string path, ProfileDirectoryIdentity directory)
    {
        RejectLink(path);
        directory.EnsureMatches(path);
        if (OperatingSystem.IsWindows()) return;
        using var handle = directory.OpenMatchingDirectory(path);
        ProfileDirectoryIdentity.FlushPosixDirectory(handle);
    }

    private static void DeleteRegularFile(string path)
    {
        if (RejectLinkedOrSpecialFile(path)) File.Delete(path);
    }

    private static void DeleteOwnedTemp(string path, RegularProfileFileIdentity? identity, ProfileDirectoryIdentity directory)
    {
        try
        {
            RejectLink(path);
            directory.EnsureMatches(Path.GetDirectoryName(path)!);
            if (identity != null && RegularProfileFile.TryGetIdentity(path) is { } current
                && SameFile(current, identity.Value))
                File.Delete(path);
        }
        catch (Exception error) when (IsCacheError(error)) { }
    }

    private static bool SameFile(RegularProfileFileIdentity left, RegularProfileFileIdentity right) =>
        left.Device == right.Device && left.Inode == right.Inode && left.InodeHigh == right.InodeHigh;

    private static FileStreamOptions WriteOptions()
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return options;
    }

    private static bool RejectLinkedOrSpecialFile(string path)
    {
        if (RejectLink(path) is null) return false;
        if (RegularProfileFile.TryGetIdentity(path) is null) throw new IOException("Warmstart requires a regular file.");
        return true;
    }

    // Reject links in every component even when the final file does not exist.
    private static FileAttributes? RejectLink(string path)
    {
        FileAttributes? leaf = null;
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked warmstart path.");
                if (current == path) leaf = attributes;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return leaf;
    }

    private string SectionPath(string section) => Path.Combine(_root, section + ".json");
    private string PreviousPath(string section) => Path.Combine(_root, section + ".json.prev");

    internal static bool ValidSection(string? section) => section is { Length: > 0 and <= 48 }
        && section[0] is >= 'a' and <= 'z'
        && section.AsSpan().IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789-") == -1
        && section is not ("con" or "prn" or "aux" or "nul"
            or "com1" or "com2" or "com3" or "com4" or "com5" or "com6" or "com7" or "com8" or "com9"
            or "lpt1" or "lpt2" or "lpt3" or "lpt4" or "lpt5" or "lpt6" or "lpt7" or "lpt8" or "lpt9");

    private static bool IsCacheError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or InvalidOperationException or NotSupportedException or OperationCanceledException
        or DllNotFoundException or EntryPointNotFoundException;

    private static WarmstartRead Miss(WarmstartMissReason reason) => WarmstartRead.Miss(reason);
}
