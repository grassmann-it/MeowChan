using System;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Plugins;

/// <summary>A metadata-only operation with no registry, capture, archive or original-media dependencies.</summary>
internal static class PluginProbe
{
    internal static (string SourceId, SourceResourceKind Kind, string Board, string? Thread)? Resolve(
        PluginDescription description, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("https" or "http")) return null;
        (string, SourceResourceKind, string, string?)? match = null;
        foreach (SourceDescription source in description.Sources)
        {
            PluginSourceRouter router = new(source);
            if (!router.TryResolve(uri, out var kind, out var board, out var thread, out _)) continue;
            if (match != null) return null; // Ambiguous between sources.
            match = (source.SourceId, kind, board, thread);
        }
        return match;
    }

    internal static async Task<object> ReadAsync(PluginDescription description, string url, IPluginWorkerClient worker,
        PluginOperationContext operation, CancellationToken cancellationToken)
    {
        var (sourceId, kind, board, thread) = Resolve(description, url)
            ?? throw new ArgumentException(Localization.Texts.T("plugins.invalidUrl"));
        return kind == SourceResourceKind.Thread
            ? await worker.ReadThreadAsync(new(new(sourceId, board, thread!)), operation, cancellationToken)
            : await worker.ReadCatalogAsync(new(new(sourceId, board)) { IsArchive = kind == SourceResourceKind.BoardArchive },
                operation, cancellationToken);
    }
}
