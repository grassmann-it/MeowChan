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

    internal bool IsMediaAllowed(BooruPostView post) => BooruWorkspaceContent.Allows(_content?.Snapshot.Filter, post);

    private BooruSearchView FilterView(BooruSearchView view)
    {
        if (view.ExecutedQuery is not null && IsAIBooruGeneralOnly(view))
            view = view with { AIBooruGeneralOnly = true };
        return _content is null ? view : RedactRows(view, _content.Snapshot.Filter);
    }

    internal static BooruSearchView RedactRows(BooruSearchView view, BooruContentFilter filter)
    {
        if (view.Rows.IsEmpty) return view;
        var rows = ImmutableArray.CreateBuilder<BooruResultRowView>(view.Rows.Length);
        var hidden = view.HiddenPosts.ToBuilder();
        foreach (BooruResultRowView row in view.Rows)
        {
            if (BooruWorkspaceContent.Allows(filter, row.Post)) rows.Add(row);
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
