using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Desktop;

internal enum DownloadLinkOrigin { Editor, Clipboard, Drop }
internal enum DownloadLinkState { Ready, Invalid, Unsupported, Duplicate, SourceDisabled, AlreadyWatching, ArchiveOncePending }

internal sealed record DownloadLinkTarget(string Canonical, string Source, string? Board = null, string? Title = null);
internal sealed record DownloadLinkResolution(DownloadLinkState State, DownloadLinkTarget? Target = null);

internal sealed record DownloadLinkReviewRow(int Number, int Line, string Entry, DownloadLinkOrigin Origin,
    DownloadLinkState State, DownloadLinkTarget? Target, int? FirstOccurrence = null)
{
    internal bool Selected { get; set; } = State == DownloadLinkState.Ready;
}

internal sealed class DownloadLinkCollection
{
    private readonly List<DownloadLinkReviewRow> _rows = new();
    private readonly Dictionary<string, int> _firstByTarget = new(StringComparer.Ordinal);

    internal IReadOnlyList<DownloadLinkReviewRow> Rows => _rows;

    internal async Task CollectAsync(string text, DownloadLinkOrigin origin,
        Func<IReadOnlyList<string>, CancellationToken, Task<DownloadLinkResolution?[]>> classify, CancellationToken token)
    {
        List<(string Entry, int Line, Uri? WebAddress)> entries = new();
        using StringReader reader = new(text);
        int lineNumber = 0;
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] parts = AddInput.Split(line).ToArray();
            if (parts.Length == 0) entries.Add((line.Trim(), lineNumber, null));
            foreach (string entry in parts) entries.Add((entry, lineNumber, WebAddress(entry)));
        }
        string[] possible = entries.Where(entry => entry.WebAddress != null).Select(entry => entry.Entry).ToArray();
        if (entries.Count == 0) return;
        DownloadLinkResolution?[] resolutions = possible.Length == 0 ? [] : await classify(possible, token);
        token.ThrowIfCancellationRequested();

        int targetIndex = 0;
        foreach ((string entry, int line, Uri? address) in entries)
        {
            int number = _rows.Count + 1;
            DownloadLinkResolution? resolution = address == null ? null : resolutions[targetIndex++];
            DownloadLinkTarget? target = resolution?.Target;
            DownloadLinkState state = resolution?.State ?? (address?.IsWellFormedOriginalString() == true
                ? DownloadLinkState.Unsupported : DownloadLinkState.Invalid);
            int? firstOccurrence = null;
            if (target != null && !_firstByTarget.TryAdd(target.Canonical, number))
            {
                state = DownloadLinkState.Duplicate;
                firstOccurrence = _firstByTarget[target.Canonical];
            }
            _rows.Add(new(number, line, entry, origin, state, target, firstOccurrence));
        }
    }

    private static Uri? WebAddress(string entry) =>
        Uri.TryCreate(entry, UriKind.Absolute, out Uri? address) && address.Scheme is "http" or "https"
            && address.UserInfo.Length == 0 && address.Host.Length != 0 && !entry.Any(char.IsControl) ? address : null;

    internal string[] SelectedEntries() => _rows.Where(row => row.Selected && row.State == DownloadLinkState.Ready)
        .Select(row => row.Entry).ToArray();
}
