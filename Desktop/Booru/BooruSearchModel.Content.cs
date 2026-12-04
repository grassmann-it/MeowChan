using System;
using System.Collections.Immutable;
using MeowChan.Booru;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruSearchModel
{
    private readonly BooruWorkspaceContent? _content;
    internal event Action<BooruContentFilter>? ContentChanged;

    internal bool IsAIBooruGeneralOnly(BooruSearchView view) =>
        view.ProviderId == AIBooruSource.Id && _content?.HasGeneralOnlyCeiling == true;

    internal bool IsMediaAllowed(BooruPostView post) =>
        BooruWorkspaceContent.Allows(_content?.Snapshot.Filter, post)
        && (BindingFor(post.SourceId, post.Identity.InstanceId)?.Queue.AllowsObservedContent(post) ?? true);

    private BooruSearchView FilterView(BooruSearchView view)
    {
        if (!view.AIBooruGeneralOnly && view.ExecutedQuery is not null && IsAIBooruGeneralOnly(view))
            view = view with { AIBooruGeneralOnly = true };
        return RedactObservedRows(view);
    }

    internal BooruSearchView RedactObservedRows(BooruSearchView view) => RedactRows(view, IsMediaAllowed);

    internal static BooruSearchView RedactRows(BooruSearchView view, BooruContentFilter filter) =>
        RedactRows(view, post => BooruWorkspaceContent.Allows(filter, post));

    private static BooruSearchView RedactRows(BooruSearchView view, Func<BooruPostView, bool> allows)
    {
        if (view.Rows.IsEmpty) return view;
        var rows = ImmutableArray.CreateBuilder<BooruResultRowView>(view.Rows.Length);
        var hidden = view.HiddenPosts.ToBuilder();
        foreach (BooruResultRowView row in view.Rows)
        {
            if (allows(row.Post)) rows.Add(row);
            else hidden.Add(row.Post.Post.Id);
        }
        if (rows.Count == view.Rows.Length) return view;
        return view with
        {
            Rows = rows.ToImmutable(),
            HiddenPosts = hidden.ToImmutable()
        };
    }

    internal BooruSearchTabState RedactCachedRows(BooruSearchTabState state) =>
        _content is null ? state : state.RedactCachedRows(_content.Snapshot.Filter);

    private void OnContentChanged()
    {
        BooruContentFilter filter;
        lock (_gate)
        {
            if (_disposed) return;
            _view = FilterView(_view);
            filter = _content!.Snapshot.Filter;
        }
        RaiseChanged();
        ContentChanged?.Invoke(filter);
    }
}
