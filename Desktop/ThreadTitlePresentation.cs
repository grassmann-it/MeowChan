using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using Microsoft.Data.Sqlite;

namespace MeowChan.Desktop;

internal static class ThreadTitlePresentation
{
    internal static string Display(ResourceId thread, string? title, string? openingText = null) =>
        ThreadTitleText.Display(thread, title, openingText, Number);

    private static string Number(string id) => Texts.T("reader.postNumber", id);

    internal static string WithBoard(ResourceId thread, string title) => "/" + thread.Board + "/ · " + title;

    internal static string ForEntry(MediaLibraryEntry entry, string? loadedTitle = null) =>
        Display(entry.Thread, entry.ThreadTitle, entry.SourceKind == MediaSourceKind.Imageboard ? loadedTitle : null);

    internal static string MediaHeader(MediaLibraryEntry entry, string? loadedTitle = null) =>
        entry.SourceKind == MediaSourceKind.Imageboard ? WithBoard(entry.Thread, ForEntry(entry, loadedTitle)) : ForEntry(entry);

    internal static string ForDownload(ThreadSnapshot snapshot, MediaPostReadingOptions? options, string? loadedTitle = null)
    {
        if (snapshot.DisplayTitleSource is not { } source) return Display(snapshot.Id, snapshot.Title);
        string? text = options != null && !options.Filters.AppliesTo(snapshot.Id)
            ? options.Spoilers == ReaderSpoilerMode.Always ? source.OpeningTextWithSpoilers : source.OpeningText
            : loadedTitle;
        return Display(snapshot.Id, source.Subject, text);
    }

    internal static string OpeningText(ArchivedThreadView thread, MediaPostReadingOptions? options, CancellationToken token)
    {
        if (options == null || !string.IsNullOrWhiteSpace(thread.Summary.Title)) return string.Empty;
        var verdicts = InspectorPostProjection.Classify(thread, options.Filters, token);
        return OpeningText(thread, verdicts, options.Spoilers);
    }

    internal static string OpeningText(ArchivedThreadView thread, ReaderPostVerdict[]? verdicts, ReaderSpoilerMode spoilers)
    {
        if (ArchivePostOrder.OpeningPostId(thread) is not { } id) return string.Empty;
        int index = thread.FindPostIndex(id);
        return InspectorPostProjection.IsShown(verdicts, index)
            && (id == thread.Summary.Id.Thread || thread.Posts[index].Ordinal == 0)
            && thread.Posts[index].Fields.HasFlag(PostFieldPresence.Html)
            ? ThreadTitleText.FromHtml(thread.Posts[index].Html, spoilers == ReaderSpoilerMode.Always) : string.Empty;
    }
}

/// <summary>Small, display-only cache shared by the mounted tiles and the selected stage.</summary>
[SuppressMessage("Design", "CA1001", Justification = "The gate uses only asynchronous waits and never creates a native wait handle.")]
internal sealed class ThreadTitleLookup(Func<CancellationToken, Task<ArchiveReader>> openReader)
{
    private const int CacheCapacity = 256;
    private readonly record struct Key(ResourceId Thread, long Revision, CompiledPostFilters Filters, ReaderSpoilerMode Spoilers);
    private readonly SemaphoreSlim _readGate = new(1, 1);
    private readonly Dictionary<Key, string?> _cache = new();
    private readonly Queue<Key> _age = new();

    // Called by the views on the dispatcher. Reader opening, SQLite and text processing happen on workers.
    internal Task<string?> ReadAsync(MediaLibraryEntry entry, MediaPostReadingOptions? options, CancellationToken token) =>
        entry.SourceKind == MediaSourceKind.Imageboard && string.IsNullOrWhiteSpace(entry.ThreadTitle)
            ? ReadAsync(entry.Thread, entry.ThreadRevision > 0 ? entry.ThreadRevision : null, options, token)
            : Task.FromResult<string?>(null);

    internal async Task<string?> ReadAsync(ResourceId thread, long? revision, MediaPostReadingOptions? options, CancellationToken token)
    {
        if (thread.Thread == null || options == null) return null;
        Key key = new(thread, revision.GetValueOrDefault(), options.Filters, options.Spoilers);
        if (revision.HasValue && _cache.TryGetValue(key, out string? title)) return title;
        await _readGate.WaitAsync(token);
        try
        {
            if (revision.HasValue && _cache.TryGetValue(key, out title)) return title;
            title = await Task.Run(async () =>
            {
                await using ArchiveReader reader = await openReader(token).ConfigureAwait(false);
                if (!options.Filters.AppliesTo(thread))
                {
                    var read = await reader.ReadThreadTitleAsync(thread, options.Spoilers == ReaderSpoilerMode.Always, token).ConfigureAwait(false);
                    return read is { } result && (revision == null || result.Revision == revision)
                        ? ThreadTitleText.KnownTitle(result.Title, result.OpeningText) : null;
                }
                ArchivedThreadView? view = options.Filters.SpreadsToReplies || !ArchivePostOrder.ThreadNumberIdentifiesOpeningPost(thread.Source)
                    ? await reader.ReadThreadAsync(thread, token).ConfigureAwait(false)
                    : (await reader.ReadThreadExcerptAsync(thread, recent: 0, token).ConfigureAwait(false))?.ToView();
                return view != null && (revision == null || view.Summary.Revision == revision)
                    ? ThreadTitleText.KnownTitle(view.Summary.Title, ThreadTitlePresentation.OpeningText(view, options, token)) : null;
            }, token);
            token.ThrowIfCancellationRequested();
            if (revision.HasValue)
            {
                if (_cache.Count == CacheCapacity) _cache.Remove(_age.Dequeue());
                _cache.Add(key, title);
                _age.Enqueue(key);
            }
            return title;
        }
        catch (SqliteException error)
        {
            token.ThrowIfCancellationRequested();
            Serilog.Log.Debug(error, "Could not read the archive thread title.");
            return null;
        }
        finally { _readGate.Release(); }
    }
}
