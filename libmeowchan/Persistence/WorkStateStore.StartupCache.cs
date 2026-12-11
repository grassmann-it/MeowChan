namespace MeowChan.Persistence;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

public sealed partial class WorkStateStore
{
    internal const int JournalStartupCacheDefaultMiB = 32;
    internal const int JournalStartupCacheMinMiB = 1;
    internal const int JournalStartupCacheMaxMiB = 256;

    private const int SharedPayloadLimit = 65_536;
    // Keep large rows (notably final snapshots) out even if the startup budget still has room.
    private const int SharedPayloadTextLimit = 64 * 1024;
    private readonly object _sharedGate = new();
    private StartupPayloadCache? _startupPayloads;
    private long _payloadParses, _sharedPayloadHits;
    internal long PayloadParses => Interlocked.Read(ref _payloadParses);
    internal long SharedPayloadHits => Interlocked.Read(ref _sharedPayloadHits);
    internal long SharedPayloadBytes { get { lock (_sharedGate) return _startupPayloads?.Bytes ?? 0; } }

    private sealed class StartupPayloadCache(int limitMiB)
    {
        internal readonly long LimitBytes = limitMiB * 1024L * 1024;
        internal readonly object Identity = new();
        internal readonly Dictionary<(Type Type, string Payload), object> Rows = new();
        internal int Scopes;
        internal long Bytes;
    }

    internal IDisposable ShareValidatedPayloads(int limitMiB = JournalStartupCacheDefaultMiB)
    {
        if (limitMiB is < JournalStartupCacheMinMiB or > JournalStartupCacheMaxMiB)
            throw new ArgumentOutOfRangeException(nameof(limitMiB));
        lock (_sharedGate)
        {
            // Restore nests inside standalone startup. The first scope owns the one
            // budget; nesting never creates another cache or increases its limit.
            StartupPayloadCache cache = _startupPayloads ??= new StartupPayloadCache(limitMiB);
            SharingScope scope = new(this);
            cache.Scopes++;
            return scope;
        }
    }

    private void EndSharing()
    {
        lock (_sharedGate)
            if (_startupPayloads is { } cache && --cache.Scopes == 0) _startupPayloads = null;
    }

    private sealed class SharingScope(WorkStateStore owner) : IDisposable
    {
        private WorkStateStore? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.EndSharing();
    }

    // Charge both UTF-16 copies (serialized key and decoded model text), plus
    // conservative allowances for objects, string headers, alignment and dictionary
    // capacity. Only attachment references can repeat within the deserialized graph.
    // This estimates cache retention, not transient parser allocations or process RSS.
    private static long PayloadCharge(string payload, object value) =>
        1024L + 4L * payload.Length + (value is MediaWork media ? 256L * media.AttachmentReferences.Count : 0L);

    private T ReadShared<T>(string payload, string url, MediaWorkKey? mediaKey = null) where T : class
    {
        var key = (typeof(T), payload);
        object? identity;
        T? hit;
        lock (_sharedGate)
        {
            identity = _startupPayloads?.Identity;
            hit = (T?)_startupPayloads?.Rows.GetValueOrDefault(key);
        }
        if (hit != null)
        {
            ValidateKey(hit);
            Interlocked.Increment(ref _sharedPayloadHits);
            return hit;
        }

        T value = Read<T>(payload, _mediaDerivations);
        Interlocked.Increment(ref _payloadParses);
        ValidateKey(value);
        if (value is MediaWork media) value = (T)(object)JournalText.Share(media, url);
        else if (value is WorkResource resource)
        {
            string sharedUrl = JournalText.Pool(url);
            if (!ReferenceEquals(resource.Url, sharedUrl)) value = (T)(object)(resource with { Url = sharedUrl });
        }
        if (identity != null && payload.Length <= SharedPayloadTextLimit)
        {
            long bytes = PayloadCharge(payload, value);
            lock (_sharedGate)
            {
                // An in-flight parse holds only the identity, never the previous cache.
                if (_startupPayloads is { } cache && ReferenceEquals(cache.Identity, identity) && cache.Rows.Count < SharedPayloadLimit
                    && bytes <= cache.LimitBytes - cache.Bytes && cache.Rows.TryAdd(key, value))
                    cache.Bytes += bytes;
            }
        }
        return value;

        void ValidateKey(T row)
        {
            if (row is WorkResource resource && resource.Url != url)
                throw new InvalidDataException("Work resource key differs from its payload.");
            if (row is MediaWork media && MediaWorkKey.Of(media) != mediaKey)
                throw new InvalidDataException("Media work key differs from its payload.");
        }
    }
}
