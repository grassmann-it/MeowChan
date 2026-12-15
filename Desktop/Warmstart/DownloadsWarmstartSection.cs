using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using MeowChan.Http;
using MeowChan.Interfaces;

namespace MeowChan.Desktop;

internal sealed record DownloadsWarmstartKey(ResourceId Id, string Url)
{
    internal bool IsBoard => Id.Thread == null;

    internal bool IsValid => Id != null && !string.IsNullOrWhiteSpace(Id.Source) && !string.IsNullOrWhiteSpace(Id.Board)
        && (Id.Thread == null || !string.IsNullOrWhiteSpace(Id.Thread))
        && Uri.TryCreate(Url, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https"
        && uri.UserInfo.Length == 0;
}

internal sealed record DownloadsWarmstartRow(DownloadsWarmstartKey Key, long WorkGeneration, string Title,
    string SourceName, string BoardName, DownloadStatusFilter? Status, DateTimeOffset ConfirmedAtUtc,
    int KnownMedia, int CompletedMedia, bool HighPriority);

internal sealed record DownloadsWarmstartSelection(DownloadsWarmstartKey Key, long WorkGeneration);

internal sealed record DownloadsWarmstartView(int Segment, string Filter, DownloadStatusFilter Status,
    string? SortMember, bool Descending, ImmutableArray<DownloadsWarmstartSelection> Selected, DownloadsWarmstartSelection? Anchor)
{
    internal static readonly DownloadsWarmstartView Default = new(0, "", DownloadStatusFilter.All, null, false, [], null);
}

internal sealed record DownloadsWarmstartSnapshot(DownloadsWarmstartView View,
    ImmutableArray<DownloadsWarmstartRow> Threads, ImmutableArray<DownloadsWarmstartRow> Boards);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, MaxDepth = 12,
    AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(DownloadsWarmstartSnapshot))]
[JsonSerializable(typeof(DownloadsWarmstartRow))]
internal sealed partial class DownloadsWarmstartJson : JsonSerializerContext { }

/// <summary>Versioned, display-only payload within the profile-scoped warmstart envelope.</summary>
internal static class DownloadsWarmstartSection
{
    internal const string Name = "downloads";
    internal const int Schema = 1;

    internal static DownloadsWarmstartSnapshot? Decode(ReadOnlyMemory<byte> payload, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DownloadsWarmstartSnapshot? snapshot;
        try { snapshot = JsonSerializer.Deserialize(payload.Span, DownloadsWarmstartJson.Default.DownloadsWarmstartSnapshot); }
        catch (JsonException) { return null; }
        if (snapshot?.View is not { Filter: not null } view || view.Selected.IsDefault
            || snapshot.Threads.IsDefault || snapshot.Boards.IsDefault
            || view.Segment is < 0 or > 1 || !Enum.IsDefined(view.Status))
            return null;

        Dictionary<DownloadsWarmstartKey, long> included = new();
        if (!ValidRows(snapshot.Threads, false) || !ValidRows(snapshot.Boards, true)
            || view.Selected.Any(selection => !ValidSelection(selection))
            || view.Anchor != null && !ValidSelection(view.Anchor))
            return null;
        return snapshot;

        bool ValidRows(ImmutableArray<DownloadsWarmstartRow> rows, bool boards)
        {
            foreach (DownloadsWarmstartRow row in rows)
            {
                token.ThrowIfCancellationRequested();
                if (row?.Key is not { IsValid: true } key || key.IsBoard != boards
                    || row.WorkGeneration < 0 || !included.TryAdd(key, row.WorkGeneration)
                    || row.Title == null || row.SourceName == null || row.BoardName == null
                    || row.KnownMedia < 0 || row.CompletedMedia < 0 || row.CompletedMedia > row.KnownMedia
                    || row.ConfirmedAtUtc == default
                    || row.Status is { } status && (status == DownloadStatusFilter.All || !Enum.IsDefined(status)))
                    return false;
            }
            return true;
        }

        bool ValidSelection(DownloadsWarmstartSelection selection) => selection?.Key is { IsValid: true } key
            && selection.WorkGeneration > 0 && included.TryGetValue(key, out long generation)
            && generation == selection.WorkGeneration;
    }

    // The byte limit determines the number of rows. While both segments have more rows,
    // reserve a quarter of the available space for boards. Lend unused space to either segment.
    internal static ReadOnlyMemory<byte> Capture(DesktopSessionProjection projection, DownloadsWarmstartView view,
        int byteLimit, DateTimeOffset capturedAtUtc)
    {
        if (projection.View.State != DesktopSessionState.Ready || projection.IsStale || byteLimit <= 0)
            return ReadOnlyMemory<byte>.Empty;

        byte[] Encode(DownloadsWarmstartView state, ImmutableArray<DownloadsWarmstartRow> threads, ImmutableArray<DownloadsWarmstartRow> boards) =>
            JsonSerializer.SerializeToUtf8Bytes(new DownloadsWarmstartSnapshot(state, threads, boards),
                DownloadsWarmstartJson.Default.DownloadsWarmstartSnapshot);

        // A very large UI draft must never prevent the contents of both segments from being captured.
        if (view.Filter.Length > byteLimit / 8) view = view with { Filter = "" };
        var emptyView = view with { Selected = [], Anchor = null };
        var emptyLength = Encode(emptyView, [], []).Length;
        if (emptyLength > byteLimit / 2)
        {
            view = view with { Filter = "" };
            emptyView = view with { Selected = [], Anchor = null };
            emptyLength = Encode(emptyView, [], []).Length;
        }
        int selectionBudget = Math.Min(byteLimit / 4, Encode(view, [], []).Length - emptyLength);
        int remaining = byteLimit - emptyLength - selectionBudget;
        if (remaining <= 0) return ReadOnlyMemory<byte>.Empty;

        var preferred = view.Selected.Select(selection => selection.Key).ToHashSet();
        if (view.Anchor is { } anchor) preferred.Add(anchor.Key);
        HashSet<long> priority = projection.HighPriorityWatches.ToHashSet();
        IEnumerable<DownloadsWarmstartRow> threadRows = projection.View.Threads.Select(entry => From(entry, priority, capturedAtUtc));
        IEnumerable<DownloadsWarmstartRow> boardRows = projection.View.Boards.Select(entry => From(entry, capturedAtUtc));
        List<DownloadsWarmstartRow> threads = [], boards = [];
        HashSet<DownloadsWarmstartKey> written = [];

        var rowType = DownloadsWarmstartJson.Default.DownloadsWarmstartRow;
        JsonSerializerOptions options = rowType.Options;
        var rowBuffer = new ArrayBufferWriter<byte>(512);
        using var rowWriter = new Utf8JsonWriter(rowBuffer, new JsonWriterOptions
        {
            Encoder = options.Encoder,
            Indented = options.WriteIndented,
            IndentCharacter = options.IndentCharacter,
            IndentSize = options.IndentSize,
            MaxDepth = options.MaxDepth,
            NewLine = options.NewLine,
            SkipValidation = true
        });

        remaining -= Add(boardRows, boards, remaining / 4);
        remaining -= Add(threadRows, threads, remaining);
        Add(boardRows, boards, remaining);

        // Generation comes exclusively from the published capture. An unfamiliar generation never
        // inherits selection or scroll state, even when it uses the same canonical URL.
        Dictionary<DownloadsWarmstartKey, long> generations =
            threads.Concat(boards).ToDictionary(row => row.Key, row => row.WorkGeneration);
        bool Retained(DownloadsWarmstartSelection selection) =>
            selection.WorkGeneration > 0 && generations.GetValueOrDefault(selection.Key) == selection.WorkGeneration;
        var selected = view.Selected.Where(Retained).Distinct().ToImmutableArray();
        var restoredAnchor = view.Anchor is { } key && Retained(key) ? key : null;
        var threadPayload = threads.ToImmutableArray();
        var boardPayload = boards.ToImmutableArray();
        byte[] bytes = Encode(emptyView with { Selected = selected, Anchor = restoredAnchor }, threadPayload, boardPayload);
        if (bytes.Length > byteLimit)
            bytes = Encode(emptyView with { Anchor = restoredAnchor }, threadPayload, boardPayload);
        return bytes.Length <= byteLimit ? bytes : ReadOnlyMemory<byte>.Empty;

        int Add(IEnumerable<DownloadsWarmstartRow> candidates, List<DownloadsWarmstartRow> target, int allowance)
        {
            int spent = 0;
            foreach (DownloadsWarmstartRow row in candidates.OrderByDescending(row => preferred.Contains(row.Key)))
            {
                if (!row.Key.IsValid || written.Contains(row.Key)) continue;
                rowWriter.Reset();
                rowBuffer.ResetWrittenCount();
                // The typed serializer flushes the row before returning.
                JsonSerializer.Serialize(rowWriter, row, rowType);
                int cost = rowBuffer.WrittenCount + 1;
                if (cost > allowance - spent) continue;
                target.Add(row);
                written.Add(row.Key);
                spent += cost;
            }
            return spent;
        }
    }

    internal static DownloadsWarmstartKey Key(DesktopThreadEntry entry) => new(entry.Snapshot.Id, entry.Snapshot.Url);
    internal static DownloadsWarmstartKey Key(DesktopBoardEntry entry) => new(entry.Snapshot.Id, entry.Snapshot.Url);

    private static DownloadsWarmstartRow From(DesktopThreadEntry entry, HashSet<long> priority, DateTimeOffset capturedAtUtc)
    {
        ThreadSnapshot snapshot = entry.Snapshot;
        int completed = Math.Max(0, snapshot.Work?.SavedMedia ?? snapshot.CompletedMedia);
        int known = Math.Max(completed, snapshot.Work?.ActiveMediaCount ?? snapshot.SelectedMedia);
        var status = snapshot.LastCheckFailure != null || snapshot.Content?.CaptureFailure != null
            || snapshot.Content?.SelectionFailure != null || snapshot.MediaFailures.Count > 0
            || snapshot.Work?.ErrorMedia > 0 || snapshot.Work?.UnconfirmedTargets > 0
            || snapshot.Activity is ThreadActivity.Error or ThreadActivity.SourceUnavailable
                ? DownloadStatusFilter.Problems
            : snapshot.Downloads.Active > 0 || snapshot.Activity is ThreadActivity.Checking or ThreadActivity.Downloading
                ? DownloadStatusFilter.Active
            : snapshot.Downloads.Queued > 0 || snapshot.Activity == ThreadActivity.Pending
                || snapshot.RequestProgress?.Phase is RequestPolicyPhase.WaitingForAdmission or RequestPolicyPhase.Cooldown
                ? DownloadStatusFilter.Waiting : DownloadStatusFilter.Active;
        return new(Key(entry), entry.WorkGeneration, snapshot.Title, entry.HostName, entry.BoardName, status,
            capturedAtUtc, known, completed, priority.Contains(entry.WatchId));
    }

    private static DownloadsWarmstartRow From(DesktopBoardEntry entry, DateTimeOffset capturedAtUtc)
    {
        BoardSnapshot snapshot = entry.Snapshot;
        var status = snapshot.LastCheckFailure != null ? DownloadStatusFilter.Problems
            : snapshot.RequestProgress?.Phase is RequestPolicyPhase.WaitingForAdmission or RequestPolicyPhase.Cooldown
                ? DownloadStatusFilter.Waiting : DownloadStatusFilter.Active;
        return new(Key(entry), entry.WorkGeneration, snapshot.Name, entry.HostName, entry.BoardName, status,
            capturedAtUtc, 0, 0, false);
    }
}
