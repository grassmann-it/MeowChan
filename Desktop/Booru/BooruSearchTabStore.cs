using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Diagnostics;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using Serilog;

namespace MeowChan.Desktop.Booru;

internal sealed record BooruSearchTabRow(BooruPost Post, byte[]? Preview)
{
    [JsonIgnore]
    internal BooruPreviewBodies.Handle StoredPreview { get; init; }

    // The target supplies the instance. Use the existing row shape with no provider claims.
    private static BooruPost KeyOnlyPost(BooruPostId id) => new(id, BooruFieldPresence.None);

    [JsonIgnore]
    internal bool IsKeyOnly => Preview is null && Post.Fields == BooruFieldPresence.None && Post == KeyOnlyPost(Post.Id);

    internal static BooruSearchTabRow ForKey(BooruPostId id) => new(KeyOnlyPost(id), null);
}

internal sealed record BooruSearchTabTarget(string? SourceId, string? InstanceId, string? PostId, string? Query,
    int Page = 1, BooruInputMode? Mode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BooruTabDraft? Draft = null,
    bool IsEnd = true, bool Empty = false,
    BooruSearchTabRow[]? Rows = null, int MaximumPage = Config.BooruSearchPagesDefault, int PostsPerPage = Config.BooruSearchPostsPerPageDefault,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? LastResultPage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CustomTitle = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsSafebooru = false,
    [property: JsonPropertyName(BooruTabDocument.AIBooruGeneralOnlyMember), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool AIBooruGeneralOnly = false,
    [property: JsonPropertyName(BooruTabDocument.AccountIndependentMember), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool AccountIndependent = false)
{
    internal string Source => SourceId ?? DanbooruPostReference.ProviderId;
    internal string Instance => InstanceId ?? BooruPostKey.DefaultInstance;
    internal BooruInputMode DefaultMode => PostId is null ? BooruInputMode.Tags : BooruInputMode.Post;
    internal BooruPostKey? PostIdentity => PostId is null ? null : new(Source, Instance, PostId);

    internal bool IsValid => BooruPostKey.IsValidScope(Source, Instance)
        && MaximumPage is >= Config.BooruSearchPagesMinimum and <= Config.BooruSearchPagesMaximum
        && PostsPerPage is >= Config.BooruSearchPostsPerPageMinimum and <= Config.BooruSearchPostsPerPageMaximum
        && Page >= 1 && Page <= MaximumPage
        && (Mode is null || Enum.IsDefined(Mode.Value))
        && (Draft is null || Draft.IsValidFor(Source, Instance, (Mode ?? DefaultMode) == BooruInputMode.Post))
        && (CustomTitle is null || BooruTabTitles.IsSingleLine(CustomTitle, Config.BooruTabNameMaximum)
            && !string.IsNullOrWhiteSpace(CustomTitle))
        && (!IsSafebooru || Source == DanbooruPostReference.ProviderId)
        && (!AIBooruGeneralOnly || Source == AIBooruSource.Id && Query is not null)
        && (PostIdentity is null || PostIdentity is { IsValid: true } && Query is null && Page == 1 && Rows is not { Length: > 1 })
        && (Query is not null || PostId is not null || Page == 1 && Rows is not { Length: > 0 })
        && (!Empty || Query is not null && IsEnd && Rows is not { Length: > 0 })
        && (Query is null || BooruProfileQuery.TryNormalizeStored(Source, Query, out string canonical)
            && canonical == Query)
        && RowsAreValid();

    internal int? KnownLastResultPage(int maximumPage) =>
        Query is not null && !Empty && LastResultPage is int last
            && last >= Page && last <= maximumPage && (!IsEnd || last == Page) ? last : null;

    internal BooruSearchTabTarget RedactCachedRows(BooruContentFilter filter) =>
        RedactCachedRows((post, instance) => BooruWorkspaceContent.Allows(filter, post, instance));

    internal BooruSearchTabTarget RedactCachedRows(Func<BooruPost, string, bool> allows)
    {
        if (Rows is not { Length: > 0 } rows) return this;
        BooruSearchTabRow[]? redacted = null;
        for (int index = 0; index < rows.Length; index++)
        {
            BooruSearchTabRow row = rows[index];
            if (row.IsKeyOnly || allows(row.Post, Instance)) continue;
            redacted ??= (BooruSearchTabRow[])rows.Clone();
            redacted[index] = BooruSearchTabRow.ForKey(row.Post.Id);
        }
        return redacted is null ? this : this with { Rows = redacted };
    }

    private bool RowsAreValid()
    {
        if (Rows is null) return true;
        if (Rows.Length > PostsPerPage) return false;
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (BooruSearchTabRow? row in Rows)
        {
            if (row?.Post?.Id is not { } id || id.SourceId != Source || !new BooruPostKey(Source, Instance, id.PostId).IsValid
                || !ids.Add(id.PostId) || PostId is not null && id.PostId != PostId
                || row.Preview is { Length: 0 or > BooruPreviewHttp.MaximumPreviewBytes })
                return false;
        }
        return true;
    }
}

// A startDraft keeps the empty strip and its source/mode distinct from a regular search tab.
internal sealed record BooruSearchTabState(int ActiveIndex, BooruSearchTabTarget?[] Tabs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BooruSearchTabTarget? StartDraft = null)
{
    internal bool HasSameContent(BooruSearchTabState other, bool ignoreHiddenRowOrder = false) =>
        ActiveIndex == other.ActiveIndex && HasSameTabs(other, ignoreHiddenRowOrder);

    internal bool HasSameTabs(BooruSearchTabState other, bool ignoreHiddenRowOrder = false) =>
        SameTarget(StartDraft, other.StartDraft, ignoreHiddenRowOrder) && Tabs.Length == other.Tabs.Length
        && Tabs.Zip(other.Tabs).All(pair => SameTarget(pair.First, pair.Second, ignoreHiddenRowOrder));

    internal BooruSearchTabState RedactCachedRows(BooruContentFilter filter) =>
        RedactCachedRows((post, instance) => BooruWorkspaceContent.Allows(filter, post, instance));

    internal BooruSearchTabState RedactCachedRows(Func<BooruPost, string, bool> allows)
    {
        BooruSearchTabTarget?[] tabs = Array.ConvertAll(Tabs, tab => tab?.RedactCachedRows(allows));
        return Tabs.SequenceEqual(tabs) ? this : this with { Tabs = tabs };
    }

    private static bool SameTarget(BooruSearchTabTarget? left, BooruSearchTabTarget? right, bool ignoreHiddenRowOrder) =>
        left is null || right is null ? left == right
        : (left with { Rows = null }) == (right with { Rows = null })
            && SameRows(left.Rows ?? [], right.Rows ?? [], ignoreHiddenRowOrder);

    private static bool SameRows(BooruSearchTabRow[] left, BooruSearchTabRow[] right, bool ignoreHiddenRowOrder) =>
        ignoreHiddenRowOrder
            ? left.Where(row => !row.IsKeyOnly).SequenceEqual(right.Where(row => !row.IsKeyOnly))
                && left.Where(row => row.IsKeyOnly).ToHashSet().SetEquals(right.Where(row => row.IsKeyOnly))
            : left.SequenceEqual(right);
}

/// <summary>Stores profile-local tab snapshots, without transfer state or exception data.</summary>
internal sealed class BooruSearchTabStore(ProfileLease lease, ILogger? logger = null,
    Func<BooruSearchTabTarget, bool>? requiresAnonymousEvidence = null, BooruCatalogStore? sessionCatalog = null)
{
    internal const string FileName = BooruTabDocument.FileName;
    internal const string TitlesFileName = BooruTabDocument.TitlesFileName;
    private const int Version = BooruTabDocument.Version;
    private const int LegacyTitlesVersion = 1;
    private const int TitlesVersion = 2;
    private const int MaximumTitlesBytes = BooruTabDocument.MaximumTitlesBytes;
    private const int MaximumFileBytes = BooruTabDocument.MaximumFileBytes;
    internal const int MaximumSavedBytes = 12 * 1024 * 1024;

    internal readonly record struct PreviewBudget(int ActiveKiB, int OtherKiB)
    {
        internal static PreviewBudget Default => new(Config.BooruActiveTabPreviewKiBDefault, Config.BooruOtherTabPreviewKiBDefault);

        internal static PreviewBudget From(Config config) => new(config.BooruActiveTabPreviewKiB, config.BooruOtherTabPreviewKiB);

        internal int Bytes(bool active) => 1024 * (active
            ? Math.Clamp(ActiveKiB, Config.BooruActiveTabPreviewKiBMinimum, Config.BooruActiveTabPreviewKiBMaximum)
            : Math.Clamp(OtherKiB, Config.BooruOtherTabPreviewKiBMinimum, Config.BooruOtherTabPreviewKiBMaximum));
    }

    private static readonly JsonSerializerOptions Json = new(BooruTabDocument.Json)
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Document(int Version, BooruSearchTabState State);
    private sealed record TitlesDocument(int Version, string StateSha256, TabTitle?[] Tabs,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TitleSet? Previous = null)
    {
        internal TitleSet? ForState(string digest) => StateSha256 == digest && Tabs is not null ? new(StateSha256, Tabs)
            : Version == TitlesVersion && Previous is { Tabs: not null } previous && previous.StateSha256 == digest ? previous : null;
    }
    private sealed record TitleSet(string StateSha256, TabTitle?[] Tabs);
    private sealed record TabTitle(string? CustomTitle, bool IsSafebooru);

    private readonly string _path = Path.Combine(lease.ProfileDirectory, FileName);
    private readonly string _titlesPath = Path.Combine(lease.ProfileDirectory, TitlesFileName);
    private readonly ILogger _logger = logger ?? Log.Logger;
    private readonly BooruContentProfileStore _contentStore = new(lease);
    // Change notices are shared by every catalog store of this lease.
    private readonly BooruCatalogStore _catalog = sessionCatalog ?? new(lease.ProfileDirectory, lease);

    /// <summary>Raised when stored Booru claims or their confirmation change (rating upgrades, pending fence).</summary>
    internal event Action? CatalogContentChanged
    {
        add => _catalog.LocalRatingChanged += value;
        remove => _catalog.LocalRatingChanged -= value;
    }
    private readonly object _saveGate = new();
    private QueuedSave? _queuedSave;
    private Task<bool> _pendingSave = Task.FromResult(true);
    // Both flags are read and updated under the profile lease.
    private bool _examinedExisting;
    private bool _preserveExisting;

    private sealed record QueuedSave(BooruSearchTabState State, ProfileAdmissionToken Admission, bool InspectExisting, PreviewBudget Budget);

    internal Task<bool> PendingSave
    {
        get { lock (_saveGate) return _pendingSave; }
    }

    internal BooruSearchTabState? Read(bool migrateLegacy = true)
    {
        // A replaced page may have queued its final snapshot before this page was created.
        PendingSave.GetAwaiter().GetResult();
        return ReadUnderLease(migrateLegacy);
    }

    internal async Task<BooruSearchTabState?> RestoreAsync(long trace = 0)
    {
        await PendingSave.ConfigureAwait(false);
        return await Task.Run(() => ReadUnderLease(migrateLegacy: true, trace)).ConfigureAwait(false);
    }

    private BooruSearchTabState? ReadUnderLease(bool migrateLegacy, long trace = 0)
    {
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        return lease.RunStoreWrite(admission, () => ReadExisting(migrateLegacy, trace));
    }

    internal void Write(BooruSearchTabState state, PreviewBudget? budget = null)
    {
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        WriteUnderAdmission(admission, state, budget ?? PreviewBudget.Default);
    }

    internal Task<bool> Save(BooruSearchTabState state, bool inspectExisting = false, PreviewBudget? budget = null)
    {
        ProfileAdmissionToken admission;
        try
        {
            // Reserve admission before returning to the dispatcher so the final save joins shutdown's drain.
            admission = lease.Admission.EnterStoreWriter();
        }
        catch (Exception error) when (IsStoreError(error))
        {
            _logger.Warning("Could not save local Booru search tabs");
            lock (_saveGate)
            {
                if (_pendingSave.IsCompleted) _pendingSave = Task.FromResult(false);
            }
            return Task.FromResult(false);
        }

        lock (_saveGate)
        {
            _queuedSave?.Admission.Dispose();
            _queuedSave = new QueuedSave(state, admission, inspectExisting, budget ?? PreviewBudget.Default);
            if (_pendingSave.IsCompleted)
            {
                TaskCompletionSource<bool> drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _pendingSave = drained.Task;
                _ = Task.Run(() => DrainSaves(drained));
            }
            return _pendingSave;
        }
    }

    private void DrainSaves(TaskCompletionSource<bool> drained)
    {
        bool saved = true;
        try
        {
            while (true)
            {
                QueuedSave request;
                lock (_saveGate)
                {
                    if (_queuedSave is not { } queued)
                    {
                        drained.SetResult(saved);
                        return;
                    }
                    request = queued;
                    _queuedSave = null;
                }

                using (request.Admission)
                {
                    try
                    {
                        saved = WriteUnderAdmission(request.Admission, request.State, request.Budget,
                            coalesce: true, inspectExisting: request.InspectExisting);
                    }
                    catch (Exception error) when (IsStoreError(error))
                    {
                        _logger.Warning("Could not save local Booru search tabs");
                        saved = false;
                    }
                }
            }
        }
        catch (Exception error)
        {
            lock (_saveGate)
            {
                _queuedSave?.Admission.Dispose();
                _queuedSave = null;
                drained.SetException(error);
            }
        }
    }

    private bool HasQueuedSave
    {
        get { lock (_saveGate) return _queuedSave is not null; }
    }

    private bool WriteUnderAdmission(ProfileAdmissionToken admission, BooruSearchTabState state, PreviewBudget budget,
        bool coalesce = false, bool inspectExisting = false)
    {
        if (coalesce && HasQueuedSave) return false;
        using var measurement = PerformanceDiagnostics.Measure("booru.tabs.write");
        Validate(state);
        return lease.RunStoreWrite(admission, () =>
        {
            _contentStore.CompletePendingTabRedaction();
            if (inspectExisting && !_examinedExisting) _ = ReadExisting(migrateLegacy: false);
            // A newer snapshot can arrive during preparation or while waiting for the profile.
            if (coalesce && (HasQueuedSave || _preserveExisting || (!_examinedExisting && HasExistingEntry()))) return false;
            // A queued page save may predate a committed change to the profile's content rules. Unreadable or newer
            // rules fail closed (their filter allows nothing); only a profile that never had a choice keeps its rows.
            BooruContentProfileSnapshot content = _contentStore.Load();
            BooruSearchTabState permitted = BooruTabDocument.RedactsCachedRows(content.State)
                ? state.RedactCachedRows(CachedRowsAllowed(content.Filter)) : state;
            Replace(RedactUnverifiedRows(permitted), budget);
            _examinedExisting = true;
            _preserveExisting = false;
            return true;
        });
    }

    // Every saved tab, also inactive, deferred or of a disabled source, is checked against the stored catalog claims and
    // the pending fence: a later rating upgrade or an unconfirmed observation must not stay on disk with the old claim.
    // An unreadable catalog fails closed. Caller holds the profile lease.
    private Func<BooruPost, string, bool> CachedRowsAllowed(BooruContentFilter filter, long trace = 0)
    {
        using var measurement = PerformanceDiagnostics.Measure("booru.tabs.catalog", trace);
        BooruCatalogSnapshot? catalog;
        try { catalog = _catalog.Read(sweepTemporaries: false); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _logger.Warning("Saved Booru tab rows are redacted while the local catalog is unreadable");
            catalog = null;
        }
        return (post, instance) => catalog is not null && BooruWorkspaceContent.Allows(filter, post, instance, catalog);
    }

    private bool HasExistingEntry()
    {
        lease.EnsureDirectoryIdentity();
        try { _ = File.GetAttributes(_path); return true; }
        catch (FileNotFoundException) { return false; }
    }

    private BooruSearchTabState? ReadExisting(bool migrateLegacy, long trace = 0)
    {
        _contentStore.CompletePendingTabRedaction();
        _examinedExisting = true;
        _preserveExisting = true;

        BooruSearchTabState state;
        bool rewrite;
        try
        {
            string? text;
            using (PerformanceDiagnostics.Measure("booru.tabs.read", trace))
            {
                lease.EnsureDirectoryIdentity();
                text = ReadMeteredText(_path, MaximumFileBytes);
            }
            if (text is null)
            {
                _preserveExisting = HasExistingEntry();
                return null;
            }
            using var measurement = PerformanceDiagnostics.Measure("booru.tabs.parse", trace);
            JsonObject root = BooruTabDocument.Parse(text);
            if (BooruTabDocument.IsUnsupported(root)) return null;
            bool current = root["version"]?.GetValue<int>() == Version;
            rewrite = BooruTabDocument.Normalize(root) && (current || migrateLegacy);
            state = root.Deserialize<Document>(Json)?.State
                ?? throw new InvalidDataException("The saved Booru tab targets are invalid.");
            Validate(state);
            state = ReadTitles(state, text);
        }
        catch (Exception error) when ((error is JsonException or InvalidDataException or EndOfStreamException
            or ProfileDocumentTooLargeException or FormatException) && RegularProfileFile.TryGetIdentity(_path) is not null)
        {
            lease.EnsureDirectoryIdentity();
            if (AtomicJsonFile.SetAsideDamagedBackup(_path) is not null)
            {
                _preserveExisting = false;
                _logger.Warning("Quarantined damaged or unsupported local Booru search tabs");
            }
            return null;
        }

        _preserveExisting = false;
        BooruContentProfileSnapshot content = _contentStore.Load();
        if (BooruTabDocument.RedactsCachedRows(content.State)
            && state.Tabs.Any(tab => tab?.Rows is { Length: > 0 } rows && rows.Any(row => !row.IsKeyOnly)))
        {
            var allows = CachedRowsAllowed(content.Filter, trace);
            using var measurement = PerformanceDiagnostics.Measure("booru.tabs.filter.store", trace);
            BooruSearchTabState redacted = state.RedactCachedRows(allows);
            if (!ReferenceEquals(redacted, state))
            {
                state = redacted;
                if (migrateLegacy && content.State == BooruContentProfileState.Ready) rewrite = true;
            }
        }
        BooruSearchTabState verified = RedactUnverifiedRows(state);
        rewrite |= !ReferenceEquals(verified, state);
        state = verified;
        if (rewrite)
        {
            // Convert the complete file before applying the current view limits. An untouched
            // workspace must keep any valid tabs and rows beyond those limits on disk.
            try { Replace(state); }
            catch (Exception error) when (IsStoreError(error))
            {
                _logger.Warning("Could not update local Booru search tabs on restore");
            }
        }
        return state;
    }

    private BooruSearchTabState RedactUnverifiedRows(BooruSearchTabState state)
    {
        if (requiresAnonymousEvidence is null) return state;
        BooruSearchTabTarget?[] tabs = Array.ConvertAll(state.Tabs, tab => tab is { AccountIndependent: false }
            && requiresAnonymousEvidence(tab) ? tab.RedactCachedRows((_, _) => false) : tab);
        return state.Tabs.SequenceEqual(tabs) ? state : state with { Tabs = tabs };
    }

    private BooruSearchTabState ReadTitles(BooruSearchTabState state, string stateText)
    {
        TitleSet? titles;
        try { titles = ReadTitlesDocument()?.ForState(StateDigest(Encoding.UTF8.GetBytes(stateText))); }
        catch (Exception error) when (IsStoreError(error) || error is FormatException)
        {
            _logger.Warning("Could not read local Booru tab titles");
            return state;
        }
        if (titles is null
            || titles.Tabs.Length != state.Tabs.Length)
            return state;

        BooruSearchTabTarget?[] tabs = (BooruSearchTabTarget?[])state.Tabs.Clone();
        for (int index = 0; index < tabs.Length; index++)
        {
            if (tabs[index] is not { } tab || titles.Tabs[index] is not { } title) continue;
            BooruSearchTabTarget updated = tab with { CustomTitle = title.CustomTitle, IsSafebooru = title.IsSafebooru };
            if (updated.IsValid) tabs[index] = updated;
        }
        return state with { Tabs = tabs };
    }

    private TitlesDocument? ReadTitlesDocument()
    {
        string? text = ReadMeteredText(_titlesPath, MaximumTitlesBytes);
        return text is not null && JsonSerializer.Deserialize<TitlesDocument>(text, Json) is
            { Version: LegacyTitlesVersion or TitlesVersion } titles ? titles : null;
    }

    private static string StateDigest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private void Replace(BooruSearchTabState state, PreviewBudget? budget = null)
    {
        BooruSearchTabState scoped = state with
        {
            Tabs = Array.ConvertAll(state.Tabs, ExplicitScope),
            StartDraft = ExplicitScope(state.StartDraft)
        };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(Version,
            budget is { } limits ? FitRows(scoped, limits) : scoped), Json);
        if (budget is null && bytes.Length > MaximumSavedBytes)
            bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(Version, FitRows(scoped, PreviewBudget.Default)), Json);
        if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("The Booru tab state exceeds its file bound.");
        PerformanceDiagnostics.Record("booru.tabs.write.bytes", value: bytes.Length);
        lease.EnsureDirectoryIdentity();
        TabTitle?[] titles = Array.ConvertAll(state.Tabs, tab => tab is { CustomTitle: not null } or { IsSafebooru: true }
            ? new TabTitle(tab.CustomTitle, tab.IsSafebooru) : null);
        if (titles.Any(title => title is not null) || File.Exists(_titlesPath))
        {
            string digest = StateDigest(bytes);
            string? publishedDigest = null;
            try
            {
                if (ReadMeteredText(_path, MaximumFileBytes) is { } published)
                    publishedDigest = StateDigest(Encoding.UTF8.GetBytes(published));
            }
            catch (ProfileDocumentTooLargeException) { } // The reader cannot restore an oversized state.
            // Keep the metadata for the state on disk, including after an earlier interrupted save.
            TitleSet? previous = null;
            if (publishedDigest is not null && publishedDigest != digest)
            {
                try { previous = ReadTitlesDocument()?.ForState(publishedDigest); }
                catch (Exception error) when (error is JsonException or FormatException or ProfileDocumentTooLargeException)
                {
                    _logger.Warning("Could not read local Booru tab titles");
                }
            }
            byte[] metadata = JsonSerializer.SerializeToUtf8Bytes(new TitlesDocument(TitlesVersion, digest, titles, previous), Json);
            if (metadata.Length > MaximumTitlesBytes) throw new InvalidDataException("The Booru tab titles exceed their file bound.");
            AtomicJsonFile.ReplaceUnderLease(_titlesPath, metadata, lease.EnsureDirectoryIdentity, CancellationToken.None);
            // For a title-only edit the side file is the entire commit.
            if (publishedDigest == digest) return;
        }
        AtomicJsonFile.ReplaceUnderLease(_path, bytes, lease.EnsureDirectoryIdentity, CancellationToken.None);
    }

    private static BooruSearchTabTarget? ExplicitScope(BooruSearchTabTarget? target) =>
        target is null ? null : target with { SourceId = target.Source, InstanceId = target.Instance, CustomTitle = null, IsSafebooru = false };

    private static BooruSearchTabState FitRows(BooruSearchTabState state, PreviewBudget budget)
    {
        // Reserve the entire document structure and every post key before allocating any result metadata.
        BooruSearchTabTarget?[] tabs = Array.ConvertAll(state.Tabs, tab => tab?.RedactCachedRows((_, _) => false));
        BooruSearchTabState fitted = state with { Tabs = tabs };
        int remaining = MaximumSavedBytes - JsonSerializer.SerializeToUtf8Bytes(new Document(Version, fitted), Json).Length;
        int[] metadataBytes = new int[tabs.Length];
        int[] byPriority = Enumerable.Range(0, tabs.Length).Where(index => index != state.ActiveIndex)
            .Prepend(state.ActiveIndex).ToArray();
        foreach (int index in byPriority)
        {
            if (tabs[index] is not { Rows: { Length: > 0 } keys } tab || state.Tabs[index]?.Rows is not { } rows) continue;
            BooruSearchTabRow[] retained = (BooruSearchTabRow[])keys.Clone();
            tabs[index] = tab with { Rows = retained };
            for (int row = 0; row < rows.Length; row++)
            {
                int keyBytes = JsonSerializer.SerializeToUtf8Bytes(keys[row], Json).Length;
                metadataBytes[index] += keyBytes + 1;
                if (rows[row].IsKeyOnly) continue;
                BooruSearchTabRow metadata = rows[row] with { Preview = null };
                int extra = JsonSerializer.SerializeToUtf8Bytes(metadata, Json).Length - keyBytes;
                if (extra > remaining) continue;
                retained[row] = metadata;
                remaining -= extra;
                metadataBytes[index] += extra;
            }
        }

        foreach (int index in byPriority)
        {
            if (tabs[index]?.Rows is not { Length: > 0 } retained || state.Tabs[index]?.Rows is not { } rows) continue;
            int tabRemaining = budget.Bytes(index == state.ActiveIndex) - metadataBytes[index];
            for (int row = 0; row < rows.Length; row++)
            {
                if (retained[row].IsKeyOnly || rows[row].Preview is not { } preview) continue;
                // JSON replaces null (4 bytes) with quoted Base64, which uses only JSON-safe ASCII.
                int extra = 4 * ((preview.Length + 2) / 3) + 2 - 4;
                if (extra > tabRemaining || extra > remaining) continue;
                retained[row] = rows[row];
                remaining -= extra;
                tabRemaining -= extra;
            }
        }
        return fitted;
    }

    private static void Validate(BooruSearchTabState state)
    {
        if (state.Tabs is not { Length: > 0 and <= Config.BooruSavedTabsMaximum }
            || state.ActiveIndex < 0 || state.ActiveIndex >= state.Tabs.Length
            || state.Tabs.Any(tab => tab is { IsValid: false })
            || state.StartDraft is { } draft && (state.Tabs is not [null] || !draft.IsValid
                || draft.Query is not null || draft.PostId is not null))
            throw new InvalidDataException("The saved Booru tab targets are invalid.");
    }

    internal static bool IsStoreError(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or InvalidOperationException or JsonException;

    private static string? ReadMeteredText(string path, int maximumBytes)
    {
        byte[]? bytes = RegularProfileFile.ReadBoundedBytes(path, maximumBytes);
        if (bytes is null) return null;
        using MemoryStream input = new(bytes, writable: false);
        using StreamReader reader = new(input, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
