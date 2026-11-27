using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>The direct stamp's frozen target, result and single undo step.</summary>
internal sealed class MediaStampRun : IDisposable
{
    private readonly QuickTagSession _session;
    private readonly Func<string> _scope;
    private readonly string _names;

    internal MediaStampRun(QuickTagPopoverOptions options, IQuickTagTarget target, Func<string> scope)
    {
        _session = options.NewSession(target);
        _scope = scope;
        _names = string.Join(", ", _session.Stamp.Resolve(_session.Snapshot).Select(tag => tag.Name.Display));
        if (options.Recent is { } recent) _session.Applied += change => recent.Touch(change.Tag);
    }

    internal bool HasUndo => _session.UndoSteps.Count > 0;
    internal bool CanUndo => _session.CanUndo;
    internal string? StatusText
    {
        get
        {
            QuickTagStatus status = _session.Status;
            return status.Kind switch
            {
                QuickTagStatusKind.None => null,
                QuickTagStatusKind.StampApplied => Summary(_names),
                QuickTagStatusKind.StampComplete => Summary(_names) + " · " + status.Text,
                QuickTagStatusKind.Error when HasUndo => Summary(status.Name) + " · " + status.Text,
                _ => status.Text
            };
        }
    }

    private string Summary(string names) => Texts.T("tags.quick.archive.stampResult", names, _scope());

    internal static string ScopeLabel(int files, int total) => files < total
        ? Texts.T("tags.quick.archive.filesOfTotal", files, total)
        : Texts.Count("tags.quick.files", files);

    internal Task ApplyAsync(CancellationToken token) => _session.ApplyStampJoinedAsync(token);

    internal Task UndoAsync(CancellationToken token)
    {
        _session.Target.Reload();
        return _session.UndoAsync(token);
    }

    public void Dispose() => _session.Dispose();
}
