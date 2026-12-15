using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    /// <summary>
    /// Presentation-only provenance for the two retained export outcome controls. It keeps
    /// host wording as catalog keys and preserves paths, identities, warnings and exception
    /// details as raw text; it never carries export work, history or cancellation state.
    /// </summary>
    internal sealed class ArchiveExportStatusText
    {
        internal static readonly ArchiveExportStatusText Empty = new();
        private readonly Line[] _lines;

        private ArchiveExportStatusText(params Line[] lines) => _lines = lines;

        internal static ArchiveExportStatusText Raw(string? text)
        {
            string value = text ?? string.Empty;
            return value.Length == 0 ? Empty : new(Line.Raw(value));
        }

        internal static ArchiveExportStatusText Failed(string detail) =>
            new(Line.Localized("export.failed"), detail switch
            {
                ArchiveExportMetadataFile.MarkerSizeError => Line.Localized("export.markerTooLarge"),
                ArchiveExportMetadataFile.InventoryPathError => Line.Localized("export.unsupportedPath"),
                _ => Line.Raw(detail)
            });

        internal static ArchiveExportStatusText Localized(string key, params object?[] arguments) =>
            new(Line.Localized(key, arguments ?? Array.Empty<object?>()));

        /// <summary>A localized status whose text depends on <paramref name="count"/> (plural forms); {0} is the count unless arguments are given.</summary>
        internal static ArchiveExportStatusText Counted(string key, long count, params object?[] arguments) =>
            new(Line.Counted(key, count, arguments ?? Array.Empty<object?>()));

        internal static ArchiveExportStatusText SingleResult(ArchiveHtmlExportResult result)
        {
            List<Line> lines = new()
            {
                Line.Localized("archive.exportDone", result.PostCount, result.FileCount,
                    result.Omissions.Count, result.Warnings.Count),
                Line.Raw(result.Directory)
            };
            if (result.BackupDirectory != null)
                lines.Add(Line.Localized("export.backup", result.BackupDirectory));
            return new(lines.ToArray());
        }

        internal static ArchiveExportStatusText CollectionResult(ArchiveCollectionHtmlExportResult result)
        {
            List<Line> lines = new()
            {
                Line.Localized("export.collectionDone", result.ThreadCount, result.PostCount, result.FileCount,
                    result.Omissions.Count, result.Warnings.Count),
                Line.Raw(result.Directory)
            };
            // One linear pass over the omissions; per-member counts and (thread, reason) groups
            // (in first-occurrence order, like GroupBy) come from these maps instead of rescanning.
            Dictionary<ResourceId, int>? omissionsByThread = null;
            List<(ResourceId Thread, ArchiveExportOmissionReason Reason)>? omissionOrder = null;
            Dictionary<(ResourceId Thread, ArchiveExportOmissionReason Reason), int>? omissionGroupCounts = null;
            if (result.Omissions.Count > 0)
            {
                omissionsByThread = new Dictionary<ResourceId, int>();
                omissionOrder = new List<(ResourceId Thread, ArchiveExportOmissionReason Reason)>();
                omissionGroupCounts = new Dictionary<(ResourceId Thread, ArchiveExportOmissionReason Reason), int>();
                foreach (ArchiveCollectionExportOmission item in result.Omissions)
                {
                    omissionsByThread[item.Thread] = omissionsByThread.GetValueOrDefault(item.Thread) + 1;
                    var key = (item.Thread, item.Reason);
                    if (omissionGroupCounts.TryGetValue(key, out int count))
                        omissionGroupCounts[key] = count + 1;
                    else
                    {
                        omissionGroupCounts[key] = 1;
                        omissionOrder.Add(key);
                    }
                }
            }
            if (result.Metadata != null)
                foreach (ArchiveCollectionMember member in result.Metadata.Members)
                    lines.Add(Line.Localized("export.collectionMemberDone", ExportMemberLabel(member.Thread), member.PostCount,
                        omissionsByThread != null ? omissionsByThread.GetValueOrDefault(member.Thread) : 0));
            if (omissionOrder != null && omissionGroupCounts != null)
                foreach (var key in omissionOrder)
                    lines.Add(new Line(new[]
                    {
                        Segment.Raw(ExportMemberLabel(key.Thread) + ": "),
                        Segment.Localized("export.omission." + key.Reason, Array.Empty<object?>()),
                        Segment.Raw(" × " + omissionGroupCounts[key])
                    }));
            foreach (string warning in result.Warnings)
                lines.Add(Line.Raw(warning));
            if (result.BackupDirectory != null)
                lines.Add(Line.Localized("export.backup", result.BackupDirectory));
            return new(lines.ToArray());
        }

        internal string Render() => _lines.Length == 0 ? string.Empty : string.Join("\n", _lines.Select(line => line.Render()));

        // A provenance object may itself be an argument to another catalog format.
        // Render on demand so string.Format cannot freeze its text in the creating language.
        public override string ToString() => Render();

        private sealed record Line(IReadOnlyList<Segment> Segments)
        {
            internal static Line Raw(string text) => new(new[] { Segment.Raw(text) });
            internal static Line Localized(string key, params object?[] arguments) =>
                new(new[] { Segment.Localized(key, arguments) });
            internal static Line Counted(string key, long count, object?[] arguments) =>
                new(new[] { Segment.Counted(key, count, arguments) });
            internal string Render() => string.Concat(Segments.Select(segment => segment.Render()));
        }

        private sealed record Segment(string? RawText, string? Key, object?[] Arguments, long? Count = null)
        {
            internal static Segment Raw(string text) => new(text, null, Array.Empty<object?>());
            internal static Segment Localized(string key, object?[]? arguments)
            {
                object?[] copied = (object?[])(arguments ?? Array.Empty<object?>()).Clone();
                return new(null, key, copied);
            }
            internal static Segment Counted(string key, long count, object?[]? arguments)
            {
                object?[] copied = (object?[])(arguments ?? Array.Empty<object?>()).Clone();
                return new(null, key, copied, count);
            }
            internal string Render() => RawText ?? (Count is { } count ? Texts.Count(Key!, count, Arguments) : Texts.T(Key!, Arguments));
        }
    }

    private ArchiveExportStatusText _exportStatusText = ArchiveExportStatusText.Empty;
    private ArchiveExportStatusText _exportErrorText = ArchiveExportStatusText.Empty;

    private void ExportStatus(string? message) => ExportStatus(ArchiveExportStatusText.Raw(message));
    private void ExportStatus(ArchiveExportStatusText message)
    {
        _exportStatusText = message;
        RenderExportStatusText();
    }

    private void ExportError(string? message)
    {
        if (_ended) return;
        ExportError(ArchiveExportStatusText.Raw(message));
    }

    private void ExportError(ArchiveExportStatusText message)
    {
        if (_ended) return;
        _exportErrorText = message;
        RenderExportErrorText();
    }

    private void RenderExportStatusText()
    {
        if (_exportCard == null) return;
        string rendered = _exportStatusText.Render();
        Control<ScrollViewer>("ArchiveExportFooterStatus").IsVisible = !string.IsNullOrEmpty(rendered)
            || Control<Ursa.Controls.LoadingIcon>("ArchiveExportLoading").IsVisible;
        Control<TextBlock>("ArchiveExportStatus").Text = rendered;
    }

    private void RenderExportErrorText()
    {
        if (_exportCard == null) return;
        string rendered = _exportErrorText.Render();
        Control<TextBlock>("ArchiveExportError").Text = rendered;
        Control<MeowChan.Desktop.Controls.WorkspaceBanner>("ArchiveExportErrorBanner").IsVisible = !string.IsNullOrEmpty(rendered);
    }
}
