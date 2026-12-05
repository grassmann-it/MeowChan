using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using MeowChan.Rules;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Archive;

public sealed partial class ArchiveCatalog
{
    /// <summary>
    /// Atomically retains first intent, before queue admission. Polls, retries, capture mode, and
    /// changed rules do not reconsider existing decisions. Only acquisition metadata is refreshed.
    /// previouslySaved is caller-supplied proof of a previous successful media commit, such as a
    /// manifest entry. It preserves prior intent; it never declares the current file verified or complete.
    /// </summary>
    public Task<CandidateDecision> GetOrCreateDecisionAsync(CandidateMetadata candidate, MediaRuleStore rules,
        bool previouslySaved = false, CancellationToken cancellationToken = default)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteOwnedWriteAsync(admission,
            () => GetOrCreateDecisionAdmittedAsync(admission, candidate, rules, previouslySaved, cancellationToken));
    }

    internal Task<CandidateDecision> GetOrCreateDecisionAdmittedAsync(ProfileAdmissionToken admission,
        CandidateMetadata candidate, MediaRuleStore rules, bool previouslySaved = false,
        CancellationToken cancellationToken = default, bool registerMediaDirectory = false)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(rules);
        candidate = CopyCandidateIntegrity(candidate);
        return WriteAdmittedAsync(admission, (SqliteConnection connection, SqliteTransaction transaction) =>
        {
            using DecisionCommands commands = new DecisionCommands(connection, transaction);
            return GetOrCreateDecision(commands, candidate, rules, previouslySaved, registerMediaDirectory);
        }, cancellationToken);
    }

    /// <summary>
    /// P-019: one transaction for a bounded group of first-intent decisions. Prepared statements are reused for
    /// every candidate. Each row is re-read inside the transaction, so a group retried after cancellation or a
    /// partial failure is idempotent: existing decisions are returned unchanged, only acquisition metadata refreshes.
    /// </summary>
    internal Task<IReadOnlyList<CandidateDecision>> GetOrCreateDecisionsAdmittedAsync(ProfileAdmissionToken admission,
        IReadOnlyList<CandidateDecisionRequest> requests, MediaRuleStore rules, CancellationToken cancellationToken = default,
        bool registerMediaDirectory = false)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(rules);
        CandidateDecisionRequest[] copied = requests.Select(request => request with
            { Candidate = CopyCandidateIntegrity(request.Candidate ?? throw new ArgumentNullException(nameof(requests))) }).ToArray();
        if (copied.Length == 0) return Task.FromResult<IReadOnlyList<CandidateDecision>>(Array.Empty<CandidateDecision>());
        return WriteAdmittedAsync(admission, (SqliteConnection connection, SqliteTransaction transaction) =>
        {
            using DecisionCommands commands = new DecisionCommands(connection, transaction);
            CandidateDecision[] decisions = new CandidateDecision[copied.Length];
            for (int index = 0; index < copied.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                decisions[index] = GetOrCreateDecision(commands, copied[index].Candidate, rules, copied[index].PreviouslySaved,
                    registerMediaDirectory);
            }
            return (IReadOnlyList<CandidateDecision>)Array.AsReadOnly(decisions);
        }, cancellationToken);
    }

    private static CandidateDecision GetOrCreateDecision(DecisionCommands commands, CandidateMetadata candidate,
        MediaRuleStore rules, bool previouslySaved, bool registerMediaDirectory)
    {
        SqliteConnection connection = commands.Connection;
        SqliteTransaction transaction = commands.Transaction;
        CandidateDecision? existing = commands.Find(candidate.Key);
        if (existing != null)
        {
            if (registerMediaDirectory) RecordSelectedMediaDirectory(connection, transaction, existing);
            CandidateMetadata updated = new CandidateMetadata(candidate.Key, candidate.DownloadUri,
                existing.Metadata.DestinationPath, candidate.ExpectedSize, candidate.ExpectedMd5,
                candidate.OriginalFileName, existing.Metadata.LegacyPath, candidate.Extension)
                { ExpectedSha256 = candidate.ExpectedSha256, ExpectedSha1 = candidate.ExpectedSha1, ProviderSizeHint = candidate.ProviderSizeHint, AcquisitionRevisionKey = candidate.AcquisitionRevisionKey,
                    AttachmentReferences = candidate.AttachmentReferences };
            if ((updated with { AttachmentReferences = existing.Metadata.AttachmentReferences }) == existing.Metadata
                && updated.AttachmentReferences.SequenceEqual(existing.Metadata.AttachmentReferences)) return existing;
            SqliteCommand update = commands.Update();
            AddCandidateKey(update, candidate.Key);
            AddObservedMetadata(update, updated);
            update.ExecuteNonQuery();
            return existing with { Metadata = updated };
        }

        MediaSelectionResult selection = previouslySaved
            ? new MediaSelectionResult(MediaSelectionOutcome.Selected, MediaSelectionReason.PreviouslySaved,
                rules.Resolve(candidate.Key.Resource), candidate.Extension, candidate.ExpectedSize)
            : rules.Evaluate(candidate.Key.Resource, candidate.Extension, candidate.ExpectedSize);
        CandidateDecision created = new CandidateDecision(candidate, selection, DateTimeOffset.UtcNow);
        SqliteCommand insert = commands.Insert();
        AddCandidateKey(insert, candidate.Key);
        AddObservedMetadata(insert, candidate);
        insert.Parameters.AddWithValue("$destination", candidate.DestinationPath);
        insert.Parameters.AddWithValue("$legacy", (object?)candidate.LegacyPath ?? DBNull.Value);
        insert.Parameters.AddWithValue("$selection", SerializeSelection(selection));
        insert.Parameters.AddWithValue("$decided", created.DecidedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        insert.ExecuteNonQuery();
        if (registerMediaDirectory) RecordSelectedMediaDirectory(connection, transaction, created);
        return created;
    }

    /// <summary>
    /// P-019: per-transaction prepared decision statements. Microsoft.Data.Sqlite keeps a command's compiled
    /// statement while its text is unchanged, so only parameters are rebound for each candidate.
    /// </summary>
    private sealed class DecisionCommands(SqliteConnection connection, SqliteTransaction transaction) : IDisposable
    {
        private SqliteCommand? _find, _insert, _update;
        internal SqliteConnection Connection => connection;
        internal SqliteTransaction Transaction => transaction;

        internal CandidateDecision? Find(CandidateKey key)
        {
            _find ??= ArchiveSql.Command(connection, transaction, FindDecisionSql(connection, transaction));
            _find.Parameters.Clear();
            AddCandidateKey(_find, key);
            using SqliteDataReader reader = _find.ExecuteReader();
            return reader.Read() ? ReadDecision(reader, key.Resource) : null;
        }

        internal SqliteCommand Insert()
        {
            _insert ??= ArchiveSql.Command(connection, transaction, """
                INSERT INTO media_decisions (source_id, board_id, thread_id, media_id, variant,
                    download_uri, destination_path, expected_size, expected_md5, original_filename,
                    legacy_path, extension, selection_json, decided_at_utc,expected_sha256,acquisition_revision_key,attachment_references_json,expected_sha1,provider_size_hint_json)
                VALUES ($source,$board,$thread,$media,$variant,$uri,$destination,$size,$md5,$name,
                    $legacy,$extension,$selection,$decided,$sha,$acquisition,$references,$sha1,$sizeHint);
                """);
            _insert.Parameters.Clear();
            return _insert;
        }

        internal SqliteCommand Update()
        {
            _update ??= ArchiveSql.Command(connection, transaction, """
                UPDATE media_decisions SET download_uri=$uri, expected_size=$size, expected_md5=$md5,
                    original_filename=$name, extension=$extension, expected_sha256=$sha, expected_sha1=$sha1, provider_size_hint_json=$sizeHint,
                    acquisition_revision_key=$acquisition, attachment_references_json=$references
                WHERE source_id=$source AND board_id=$board AND thread_id=$thread AND media_id=$media AND variant=$variant;
                """);
            _update.Parameters.Clear();
            return _update;
        }

        public void Dispose()
        {
            _find?.Dispose();
            _insert?.Dispose();
            _update?.Dispose();
        }
    }

    private static void RecordSelectedMediaDirectory(SqliteConnection connection, SqliteTransaction transaction, CandidateDecision decision)
    {
        ResourceId id = decision.Metadata.Key.Resource;
        if (decision.Selection.Outcome != MediaSelectionOutcome.Selected
            || !InsertMediaDirectory(connection, transaction, id, Path.GetDirectoryName(decision.Metadata.DestinationPath)!)) return;
        using SqliteCommand update = ArchiveSql.Command(connection, transaction, """
            UPDATE archive_threads SET revision=revision+1 WHERE source=$source AND board=$board AND thread=$thread
            """);
        ArchiveSql.AddId(update, id);
        update.ExecuteNonQuery();
    }

    /// <summary>Reads durable acquisition intent for one thread, including after its source disappears.</summary>
    public Task<IReadOnlyList<CandidateDecision>> GetDecisionsAsync(ResourceId resource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);
        _ = MediaRuleScope.ForThread(resource.Source, resource.Board, resource.Thread!);
        return ReadAsync(connection => ReadDecisions(connection, null, resource), cancellationToken);
    }


    // Binding belongs to the active catalog. Reuse its validated reader instead of opening a passive
    // reader per thread. The opening post, attachments and decisions still share one SQLite snapshot.
    internal Task<ArchiveWatchBinding?> ReadWatchBindingAsync(ResourceId resource, CancellationToken cancellationToken)
    {
        ArchiveValidation.ValidateId(resource);
        return ReadAsync(connection =>
        {
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
            ArchiveWatchBinding? result;
            try { result = ArchiveSql.ReadWatchBinding(connection, transaction, resource, cancellationToken); }
            catch (Exception) when (cancellationToken.IsCancellationRequested) { throw new OperationCanceledException(cancellationToken); }
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            return result;
        }, cancellationToken);
    }

    internal Task<CandidateDecision?> RecordFilterOmissionAsync(CandidateDecision expected, bool? noMatch,
        string reason, CancellationToken cancellationToken)
    {
        ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(cancellationToken);
        return CompleteOwnedWriteAsync(admission,
            () => RecordFilterOmissionAdmittedAsync(admission, expected, noMatch, reason, cancellationToken));
    }

    internal Task<CandidateDecision?> RecordFilterOmissionAdmittedAsync(ProfileAdmissionToken admission,
        CandidateDecision expected, bool? noMatch, string reason, CancellationToken cancellationToken)
        => WriteAdmittedAsync(admission, (SqliteConnection connection, SqliteTransaction transaction) =>
        {
            CandidateDecision? current = FindDecision(connection, transaction, expected.Metadata.Key);
            if (current == null || current.Metadata != expected.Metadata) return null;
            MediaSelectionResult selection = expected.Selection with {
                Outcome = noMatch == true ? MediaSelectionOutcome.Excluded : noMatch == false ? MediaSelectionOutcome.TechnicalOmission : MediaSelectionOutcome.Selected,
                Reason = noMatch == true ? MediaSelectionReason.FilterNoMatch : noMatch == false ? MediaSelectionReason.FilterUnavailable : expected.Metadata.ExpectedSize.HasValue ? MediaSelectionReason.Allowed : MediaSelectionReason.AllowedUnknownSize, FilterReason = reason };
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE media_decisions SET selection_json=$selection WHERE source_id=$source AND board_id=$board AND thread_id=$thread AND media_id=$media AND variant=$variant";
            AddCandidateKey(command, expected.Metadata.Key);
            command.Parameters.AddWithValue("$selection", SerializeSelection(selection));
            command.ExecuteNonQuery();
            return current with { Selection = selection };
        }, cancellationToken);

    internal static IReadOnlyList<CandidateDecision> ReadDecisions(SqliteConnection connection,
        SqliteTransaction? transaction, ResourceId resource)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT media_id,variant,download_uri,destination_path,expected_size,expected_md5,
                original_filename,legacy_path,extension,selection_json,decided_at_utc
            """ + ArchiveSql.CandidateIntegrityColumns(connection, transaction) + "\n" + """
            FROM media_decisions WHERE source_id=$source AND board_id=$board AND thread_id=$thread
            ORDER BY media_id,variant;
            """;
        command.Parameters.AddWithValue("$source", resource.Source);
        command.Parameters.AddWithValue("$board", resource.Board);
        command.Parameters.AddWithValue("$thread", resource.Thread!);
        List<CandidateDecision> decisions = new List<CandidateDecision>();
        using SqliteDataReader reader = command.ExecuteReader();
        EffectiveMediaRule? previous = null;
        while (reader.Read())
        {
            CandidateDecision decision = ReadDecision(reader, resource, previous);
            decisions.Add(decision);
            previous = decision.Selection.EffectiveRule;
        }
        return new ReadOnlyCollection<CandidateDecision>(decisions);
    }

    internal static void CreateDecisionSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE media_decisions (
                source_id TEXT NOT NULL, board_id TEXT NOT NULL, thread_id TEXT NOT NULL,
                media_id TEXT NOT NULL, variant TEXT NOT NULL, download_uri TEXT NOT NULL,
                destination_path TEXT NOT NULL, expected_size INTEGER CHECK(expected_size IS NULL OR expected_size >= 0),
                expected_md5 TEXT, original_filename TEXT, legacy_path TEXT, extension TEXT,
                selection_json TEXT NOT NULL, decided_at_utc TEXT NOT NULL,
                PRIMARY KEY(source_id,board_id,thread_id,media_id,variant)
            );
            """;
        command.ExecuteNonQuery();
    }

    private static CandidateDecision? FindDecision(SqliteConnection connection, SqliteTransaction transaction, CandidateKey key)
    {
        using SqliteCommand command = ArchiveSql.Command(connection, transaction, FindDecisionSql(connection, transaction));
        AddCandidateKey(command, key);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadDecision(reader, key.Resource) : null;
    }

    private static string FindDecisionSql(SqliteConnection connection, SqliteTransaction transaction) => """
        SELECT media_id,variant,download_uri,destination_path,expected_size,expected_md5,
            original_filename,legacy_path,extension,selection_json,decided_at_utc
        """ + ArchiveSql.CandidateIntegrityColumns(connection, transaction) + "\n" + """
        FROM media_decisions WHERE source_id=$source AND board_id=$board AND thread_id=$thread
            AND media_id=$media AND variant=$variant;
        """;

    private static CandidateDecision ReadDecision(SqliteDataReader reader, ResourceId resource, EffectiveMediaRule? previous = null)
    {
        try
        {
            CandidateMetadata metadata = new CandidateMetadata(
                new CandidateKey(resource, reader.GetString(0), reader.GetString(1)), new Uri(reader.GetString(2)),
                reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetInt64(4), CandidateOptionalString(reader, 5),
                CandidateOptionalString(reader, 6), CandidateOptionalString(reader, 7), CandidateOptionalString(reader, 8))
                { ExpectedSha256 = CandidateOptionalString(reader, 11), AcquisitionRevisionKey = CandidateOptionalString(reader, 12),
                    AttachmentReferences = ReadAttachmentReferences(CandidateOptionalString(reader, 13)),
                    ExpectedSha1 = CandidateOptionalString(reader, 14), ProviderSizeHint = ArchiveSql.ReadSizeHint(CandidateOptionalString(reader, 15)) };
            metadata = CopyCandidateIntegrity(metadata);
            MediaSelectionResult selection = DeserializeSelection(reader.GetString(9), previous);
            DateTimeOffset decidedAt = DateTimeOffset.ParseExact(reader.GetString(10), "O", CultureInfo.InvariantCulture);
            return new CandidateDecision(metadata, selection, decidedAt);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException or InvalidCastException)
        {
            throw new InvalidDataException("A saved candidate decision contains invalid metadata. Its first decision was preserved.", exception);
        }
    }

    private static string? CandidateOptionalString(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static void AddCandidateKey(SqliteCommand command, CandidateKey key)
    {
        command.Parameters.AddWithValue("$source", key.Resource.Source);
        command.Parameters.AddWithValue("$board", key.Resource.Board);
        command.Parameters.AddWithValue("$thread", key.Resource.Thread!);
        command.Parameters.AddWithValue("$media", key.MediaId);
        command.Parameters.AddWithValue("$variant", key.Variant);
    }

    private static void AddObservedMetadata(SqliteCommand command, CandidateMetadata candidate)
    {
        command.Parameters.AddWithValue("$uri", candidate.DownloadUri.AbsoluteUri);
        command.Parameters.AddWithValue("$size", (object?)candidate.ExpectedSize ?? DBNull.Value);
        command.Parameters.AddWithValue("$md5", (object?)candidate.ExpectedMd5 ?? DBNull.Value);
        command.Parameters.AddWithValue("$sha1", (object?)candidate.ExpectedSha1 ?? DBNull.Value);
        command.Parameters.AddWithValue("$sizeHint", (object?)ArchiveSql.WriteSizeHint(candidate.ProviderSizeHint) ?? DBNull.Value);
        command.Parameters.AddWithValue("$sha", (object?)candidate.ExpectedSha256 ?? DBNull.Value);
        command.Parameters.AddWithValue("$acquisition", (object?)candidate.AcquisitionRevisionKey ?? DBNull.Value);
        command.Parameters.AddWithValue("$references", candidate.AttachmentReferences.Count == 0 ? (object)DBNull.Value
            : JsonSerializer.Serialize(candidate.AttachmentReferences));
        command.Parameters.AddWithValue("$name", (object?)candidate.OriginalFileName ?? DBNull.Value);
        command.Parameters.AddWithValue("$extension", (object?)candidate.Extension ?? DBNull.Value);
    }

    private static string SerializeSelection(MediaSelectionResult selection)
    {
        EffectiveMediaRule effective = selection.EffectiveRule;
        CandidateSelectionDocument document = new CandidateSelectionDocument
        {
            Version = 1, Outcome = selection.Outcome, Reason = selection.Reason, Revision = effective.Revision,
            TypesMode = effective.Types.Mode, Extensions = new List<string>(effective.Types.Extensions).ToArray(),
            SizeMode = effective.SizeLimit.Mode, MaximumBytes = effective.SizeLimit.Bytes,
            TypesOrigin = ToOriginDocument(effective.TypesOrigin), SizeOrigin = ToOriginDocument(effective.SizeLimitOrigin),
            ObservedExtension = selection.Extension, ObservedSize = selection.SizeBytes,
            ImageFilter = effective.ImageFilter, ImageFilterOrigin = effective.ImageFilterOrigin == null ? null : ToOriginDocument(effective.ImageFilterOrigin), FilterReason = selection.FilterReason
        };
        return JsonSerializer.Serialize(document, CandidateSelectionJsonContext.Default.CandidateSelectionDocument);
    }

    private static MediaSelectionResult DeserializeSelection(string json, EffectiveMediaRule? previous)
    {
        try
        {
            CandidateSelectionDocument document = JsonSerializer.Deserialize(json,
                CandidateSelectionJsonContext.Default.CandidateSelectionDocument)
                ?? throw new InvalidDataException("The saved candidate selection contains null.");
            if (document.Version != 1) throw new InvalidDataException("Unsupported saved candidate selection version.");
            if (!Enum.IsDefined(document.Outcome) || !Enum.IsDefined(document.Reason) || string.IsNullOrWhiteSpace(document.Revision) ||
                document.Extensions == null || document.TypesMode == MediaTypeSelectionMode.Inherit ||
                document.SizeMode == MediaSizeLimitMode.Inherit || document.ObservedSize < 0)
                throw new InvalidDataException("The saved candidate selection contains invalid values.");
            bool excluded = document.Reason is MediaSelectionReason.TypeExcluded or MediaSelectionReason.SizeExceeded or MediaSelectionReason.FilterNoMatch;
            if (excluded != (document.Outcome == MediaSelectionOutcome.Excluded))
                throw new InvalidDataException("The saved candidate selection outcome and reason conflict.");
            EffectiveMediaRule effective = RestoreEffectiveRule(document, previous);
            string? extension = document.ObservedExtension == null ? null : MediaTypeSelection.NormalizeExtension(document.ObservedExtension);
            if (effective.TypesOrigin.Revision != effective.Revision || effective.SizeLimitOrigin.Revision != effective.Revision)
                throw new InvalidDataException("The saved rule origin revisions conflict.");
            MediaSelectionReason expectedReason = effective.Types.Mode == MediaTypeSelectionMode.Selected &&
                (extension == null || !Array.Exists(document.Extensions, value =>
                    string.Equals(MediaTypeSelection.NormalizeExtension(value), extension, StringComparison.Ordinal)))
                ? MediaSelectionReason.TypeExcluded
                : effective.SizeLimit.Mode == MediaSizeLimitMode.Limited && document.ObservedSize > effective.SizeLimit.Bytes
                    ? MediaSelectionReason.SizeExceeded
                    : document.ObservedSize.HasValue ? MediaSelectionReason.Allowed : MediaSelectionReason.AllowedUnknownSize;
            if (document.Reason is not (MediaSelectionReason.PreviouslySaved or MediaSelectionReason.FilterNoMatch or MediaSelectionReason.FilterUnavailable) && document.Reason != expectedReason)
                throw new InvalidDataException("The saved candidate reason conflicts with its original effective values.");
            return new MediaSelectionResult(document.Outcome, document.Reason, effective, extension, document.ObservedSize) { FilterReason = document.FilterReason };
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            throw new InvalidDataException("A saved candidate selection is damaged; it was not reevaluated.", exception);
        }
    }

    // A watch commonly restores hundreds of decisions from one rule revision. The revision alone
    // is insufficient: imported or historical rows can have different effective values and origins.
    private static EffectiveMediaRule RestoreEffectiveRule(CandidateSelectionDocument row, EffectiveMediaRule? previous)
    {
        MediaImageFilterRule filter = row.ImageFilter ?? MediaImageFilterRule.Disabled;
        if (previous != null && previous.Revision == row.Revision
            && previous.SizeLimit.Mode == row.SizeMode && previous.SizeLimit.Bytes == row.MaximumBytes
            && previous.Types.Mode == row.TypesMode && row.Extensions.SequenceEqual(previous.Types.Extensions, StringComparer.Ordinal)
            && SameOrigin(row.TypesOrigin, previous.TypesOrigin) && SameOrigin(row.SizeOrigin, previous.SizeLimitOrigin)
            && SameOrigin(row.ImageFilterOrigin, previous.ImageFilterOrigin) && SameFilter(filter, previous.ImageFilter))
            return previous;

        return new EffectiveMediaRule(row.Revision, new MediaTypeSelection(row.TypesMode, row.Extensions),
            new MediaSizeLimit(row.SizeMode, row.MaximumBytes), FromOriginDocument(row.TypesOrigin), FromOriginDocument(row.SizeOrigin))
        {
            ImageFilter = filter,
            ImageFilterOrigin = row.ImageFilterOrigin == null ? null : FromOriginDocument(row.ImageFilterOrigin)
        };
    }

    private static bool SameOrigin(CandidateRuleOriginDocument? row, MediaRuleOrigin? origin) =>
        row == null || origin == null ? row == null && origin == null
        : row.Revision == origin.Revision && row.Kind == origin.Scope?.Kind && row.Source == origin.Scope?.Source
            && row.Board == origin.Scope?.Board && row.Thread == origin.Scope?.Thread;

    private static bool SameFilter(MediaImageFilterRule first, MediaImageFilterRule second) =>
        ReferenceEquals(first, second) || first.Mode == second.Mode && first.PluginId == second.PluginId
        && first.FilterKey == second.FilterKey && first.SchemaVersion == second.SchemaVersion
        && first.Parameters.Count == second.Parameters.Count
        && first.Parameters.All(pair => second.Parameters.TryGetValue(pair.Key, out string? value) && value == pair.Value);

    private static CandidateRuleOriginDocument ToOriginDocument(MediaRuleOrigin origin)
        => new CandidateRuleOriginDocument
        {
            Revision = origin.Revision, Kind = origin.Scope?.Kind, Source = origin.Scope?.Source,
            Board = origin.Scope?.Board, Thread = origin.Scope?.Thread
        };

    private static MediaRuleOrigin FromOriginDocument(CandidateRuleOriginDocument document)
    {
        if (document == null || string.IsNullOrWhiteSpace(document.Revision))
            throw new InvalidDataException("The saved rule origin is missing.");
        if (document.Kind == null && (document.Source != null || document.Board != null || document.Thread != null))
            throw new InvalidDataException("A built-in rule origin cannot have scope identities.");
        return new MediaRuleOrigin(document.Kind == null ? null :
            new MediaRuleScope(document.Kind.Value, document.Source, document.Board, document.Thread), document.Revision);
    }
}

internal sealed class CandidateSelectionDocument
{
    public MediaImageFilterRule? ImageFilter { get; set; }
    public CandidateRuleOriginDocument? ImageFilterOrigin { get; set; }
    public string? FilterReason { get; set; }
    [JsonRequired] public int Version { get; set; }
    [JsonRequired] public MediaSelectionOutcome Outcome { get; set; }
    [JsonRequired] public MediaSelectionReason Reason { get; set; }
    [JsonRequired] public string Revision { get; set; } = string.Empty;
    [JsonRequired] public MediaTypeSelectionMode TypesMode { get; set; }
    [JsonRequired] public string[] Extensions { get; set; } = Array.Empty<string>();
    [JsonRequired] public MediaSizeLimitMode SizeMode { get; set; }
    [JsonRequired] public long? MaximumBytes { get; set; }
    [JsonRequired] public CandidateRuleOriginDocument TypesOrigin { get; set; } = new CandidateRuleOriginDocument();
    [JsonRequired] public CandidateRuleOriginDocument SizeOrigin { get; set; } = new CandidateRuleOriginDocument();
    [JsonRequired] public string? ObservedExtension { get; set; }
    [JsonRequired] public long? ObservedSize { get; set; }
}

internal sealed class CandidateRuleOriginDocument
{
    [JsonRequired] public string Revision { get; set; } = string.Empty;
    [JsonRequired] public MediaRuleScopeKind? Kind { get; set; }
    public string? Source { get; set; }
    public string? Board { get; set; }
    public string? Thread { get; set; }
}

[JsonSerializable(typeof(CandidateSelectionDocument))]
internal partial class CandidateSelectionJsonContext : JsonSerializerContext
{
}

/// <summary>P-019: one candidate of a batched first-intent write. PreviouslySaved is the caller's per-candidate proof.</summary>
internal sealed record CandidateDecisionRequest(CandidateMetadata Candidate, bool PreviouslySaved);
