using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Booru;

internal readonly record struct BooruSearchMemoryScope(string Source, string Instance)
{
    internal bool IsValid => BooruPostKey.IsValidScope(Source, Instance);
}

internal sealed record BooruSearchMemoryLimits(int History, int Pins, int Scopes)
{
    internal const int DefaultHistory = 20;
    internal const int DefaultPins = 12;
    internal const int DefaultScopes = 32;
    internal static readonly BooruSearchMemoryLimits Default = new(DefaultHistory, DefaultPins, DefaultScopes);
}

/// <summary>Local query history and user-picked tags. Each file contains only validated search strings and their scopes.</summary>
internal sealed class BooruSearchMemoryStore(ProfileLease lease, Func<BooruSearchMemoryLimits>? getLimits = null)
{
    internal const string HistoryFileName = "booru-search-history.json";
    internal const string PinsFileName = "booru-pinned-search-tags.json";
    private const int MaximumFileBytes = 4 * 1024 * 1024;
    private const int Version = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly object _pendingGate = new();
    private Task _pending = Task.CompletedTask;

    private sealed record Section(string Source, string Instance, string[] Entries)
    {
        internal BooruSearchMemoryScope Scope => new(Source, Instance);
    }

    private sealed record Document(int Version, Section[] Sections);

    internal Task<string[]> ReadAsync(BooruSearchMemoryScope scope, bool pins) => Enqueue(() => lease.RunExclusive(() =>
        ReadFile(File(pins), pins, Limits()).Sections.FirstOrDefault(section => section.Scope == scope)?.Entries ?? []));

    internal Task<string[]> RememberAsync(BooruSearchMemoryScope scope, string query) =>
        !IsHistoryQuery(scope.Source, query) ? Task.FromResult(Array.Empty<string>())
            : ChangeAsync(scope, pins: false, (entries, limits) => [query, .. entries.Where(entry => entry != query).Take(limits.History - 1)]);

    internal Task<string[]> RemoveAsync(BooruSearchMemoryScope scope, bool pins, string entry) =>
        ChangeAsync(scope, pins, (entries, _) => entries.Where(existing => existing != entry).ToArray());

    internal Task<string[]> ClearHistoryAsync(BooruSearchMemoryScope scope) => ChangeAsync(scope, pins: false, (_, _) => []);

    internal Task<string[]> PinAsync(BooruSearchMemoryScope scope, string tag)
    {
        if (!IsPin(scope.Source, tag)) throw new ArgumentException("Invalid provider tag.", nameof(tag));
        return ChangeAsync(scope, pins: true, (entries, limits) =>
        {
            if (entries.Contains(tag, StringComparer.OrdinalIgnoreCase)) return entries;
            if (entries.Length >= limits.Pins) throw new BooruPinnedTagLimitException(limits.Pins);
            return [.. entries, tag];
        });
    }

    internal static bool IsHistoryQuery(string source, string query) =>
        !query.Split(' ').Any(term => term.StartsWith("md5:", StringComparison.OrdinalIgnoreCase))
        && BooruProfileQuery.TryNormalizeStored(source, query, out string canonical) && canonical == query;

    private static bool IsPin(string source, string tag) => tag is { Length: > 0 } && tag[0] != '-'
        && !tag.Contains(':') && !tag.Contains(' ') && IsHistoryQuery(source, tag);

    private string File(bool pins) => Path.Combine(lease.ProfileDirectory, pins ? PinsFileName : HistoryFileName);

    private BooruSearchMemoryLimits Limits() => getLimits?.Invoke() ?? BooruSearchMemoryLimits.Default;

    private Task<string[]> ChangeAsync(BooruSearchMemoryScope scope, bool pins, Func<string[], BooruSearchMemoryLimits, string[]> update)
    {
        if (!scope.IsValid) throw new ArgumentException("Invalid Booru source scope.", nameof(scope));
        // Reserve admission before leaving the caller so shutdown drains the pending write.
        ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        return Enqueue(() =>
        {
            using (admission)
            {
                return lease.RunStoreWrite(admission, () =>
                {
                    string path = File(pins);
                    BooruSearchMemoryLimits limits = Limits();
                    Document current = ReadFile(path, pins, limits);
                    string[] old = current.Sections.FirstOrDefault(section => section.Scope == scope)?.Entries ?? [];
                    string[] entries = update(old, limits);
                    if (entries.SequenceEqual(old)) return entries;
                    Section[] sections = current.Sections.Where(section => section.Scope != scope).ToArray();
                    if (entries.Length > 0)
                    {
                        if (pins && sections.Length >= limits.Scopes)
                            throw new BooruPinnedTagLimitException(limits.Scopes, scopes: true);
                        sections = [new(scope.Source, scope.Instance, entries), .. sections.Take(limits.Scopes - 1)];
                    }
                    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(Version, sections), Json);
                    if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("The Booru search memory is too large.");
                    AtomicJsonFile.ReplaceUnderLease(path, bytes, lease.EnsureDirectoryIdentity, CancellationToken.None);
                    return entries;
                });
            }
        });
    }

    private Task<T> Enqueue<T>(Func<T> operation)
    {
        lock (_pendingGate)
        {
            // Every mutation reads the latest committed file. One failed operation must not stop later reads or writes.
            Task<T> next = _pending.ContinueWith(_ => operation(), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            _pending = next;
            return next;
        }
    }

    private Document ReadFile(string path, bool pins, BooruSearchMemoryLimits limits)
    {
        lease.EnsureDirectoryIdentity();
        byte[]? bytes = RegularProfileFile.ReadBoundedBytes(path, MaximumFileBytes);
        if (bytes is null) return new(Version, []);
        if (bytes.Length > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes.Length);
        string text;
        using (MemoryStream input = new(bytes, writable: false))
        using (StreamReader reader = new(input, Encoding.UTF8))
            text = reader.ReadToEnd();
        Document? file = JsonSerializer.Deserialize<Document>(text, Json);
        if (file is not { Version: Version, Sections: not null } || file.Sections.Any(section =>
             section is null || !section.Scope.IsValid || section.Entries is null
            || section.Entries.Any(entry => entry is null || !(pins ? IsPin(section.Source, entry) : IsHistoryQuery(section.Source, entry)))
            || section.Entries.Distinct(pins ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count() != section.Entries.Length)
            || file.Sections.Select(section => section.Scope).Distinct().Count() != file.Sections.Length)
            throw new InvalidDataException("Unsupported Booru search memory.");
        int entryLimit = pins ? limits.Pins : limits.History;
        if (file.Sections.Length <= limits.Scopes && file.Sections.All(section => section.Entries.Length <= entryLimit))
            return file;

        // The file is valid regardless of the current preferences. Sections and history are newest first;
        // pins are appended, so keep the tail without changing their display order.
        // Reads don't rewrite the file; the next mutation commits the trimmed document.
        return file with
        {
            Sections = file.Sections.Take(limits.Scopes).Select(section => section.Entries.Length <= entryLimit ? section
                : section with { Entries = (pins ? section.Entries.TakeLast(entryLimit) : section.Entries.Take(entryLimit)).ToArray() })
                .ToArray()
        };
    }

    internal static bool IsStoreError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or JsonException or InvalidOperationException or OperationCanceledException;

    internal static bool IsLocalSnapshotResidue(string name) => Path.GetFileName(name).Length == name.Length
        && (name.Equals(HistoryFileName, StringComparison.OrdinalIgnoreCase)
            || name.Equals("." + HistoryFileName + ".tmp", StringComparison.OrdinalIgnoreCase)
            || name.Equals("." + PinsFileName + ".tmp", StringComparison.OrdinalIgnoreCase));
}

internal sealed class BooruPinnedTagLimitException(int limit, bool scopes = false) : InvalidOperationException
{
    internal int Limit { get; } = limit;
    internal bool Scopes { get; } = scopes;
}
