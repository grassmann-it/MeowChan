using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>The direct stamp's frozen target, result and single undo step.</summary>
internal sealed class MediaStampRun : IDisposable
{
    private readonly QuickTagSession _session;
    private readonly Func<string> _scope;
    private readonly string _names;

    internal MediaStampRun(QuickTagPopoverOptions options, IQuickTagTarget target, Func<string> scope)
    {
        _scope = scope;
        _names = options.Stamp is { } stamp
            ? string.Join(", ", stamp.Resolve(target.Snapshot).Select(tag => tag.Name.Display))
            : string.Empty;
        _session = options.NewSession(target);
        if (options.Recent is { } recent) _session.Applied += change => recent.Touch(change.Tag);
    }

    internal bool HasUndo => _session.UndoSteps.Count > 0;
    internal bool CanUndo => _session.CanUndo;
    private Result CurrentResult => new(_session.Status, HasUndo, _names, _scope);
    internal string? StatusText => CurrentResult.Text(dock: false);

    internal Func<string?> CaptureDockStatus()
    {
        Result result = CurrentResult;
        return () => result.Text(dock: true);
    }

    private readonly struct Result(QuickTagStatus status, bool hasUndo, string names, Func<string> scope)
    {
        private readonly string _names = names;
        private bool HasUndo => hasUndo;

        internal string? Text(bool dock)
        {
            if (dock && status.Kind == QuickTagStatusKind.StampApplied)
                return Texts.T("tags.quick.dock.stampResult", scope());
            return status.Kind switch
            {
                QuickTagStatusKind.None => null,
                QuickTagStatusKind.StampApplied => Summary(_names),
                QuickTagStatusKind.StampComplete => Summary(_names) + " · " + status.Text,
                QuickTagStatusKind.Error when HasUndo && status.Name.Length > 0 => Summary(status.Name) + " · " + status.Text,
                _ => status.Text
            };
        }

        private string Summary(string tags) => Texts.T("tags.quick.archive.stampResult", tags, scope());
    }

    internal static string ScopeLabel(int files, int total) => files < total
        ? Texts.T("tags.quick.scope.filesOfTotal", Group(files), Group(total))
        : Texts.Count("tags.quick.files", files, Group(files));

    private static string Group(int value) => value.ToString("N0", Texts.Culture);

    internal Task ApplyAsync(CancellationToken token) => _session.ApplyStampJoinedAsync(token);

    internal void RetainUndoSubjects(IReadOnlySet<MediaTagSubject> subjects) =>
        _session.RetainUndoSubjects(subject => subjects.Contains(MediaTagSubjects.WithoutRegistration(subject)));

    internal Task UndoAsync(CancellationToken token)
    {
        _session.Target.Reload();
        return _session.UndoAsync(token);
    }

    public void Dispose() => _session.Dispose();
}
