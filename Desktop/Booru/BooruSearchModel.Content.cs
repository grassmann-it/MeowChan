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

    private BooruPostView? AllowedPost(BooruPostView post)
    {
        BooruPostView? current = BindingFor(post.SourceId, post.Identity.InstanceId) is { } binding
            ? binding.Queue.ResolveContent(post) : null;
        return current is not null && BooruWorkspaceContent.Allows(_content?.Snapshot.Filter, current) ? current : null;
    }

    internal bool IsMediaAllowed(BooruPostView post) => AllowedPost(post) is not null;

    internal BooruPreviewTreatment PreviewTreatment(BooruPostView post) => AllowedPost(post) is { } current
        ? _content?.PreviewTreatmentForAllowed(current.Rating != MeowChan.PluginSdk.BooruRating.General) ?? BooruPreviewTreatment.Show
        : BooruPreviewTreatment.Hide;

    internal BooruPreviewReason PreviewReason(BooruPostView post) => AllowedPost(post) is { } current
        ? _content?.PreviewReasonForAllowed(current.Rating != MeowChan.PluginSdk.BooruRating.General) ?? BooruPreviewReason.None
        : BooruPreviewReason.None;

    private BooruSearchView FilterView(BooruSearchView view)
    {
        if (!view.AIBooruGeneralOnly && view.ExecutedQuery is not null && IsAIBooruGeneralOnly(view))
            view = view with { AIBooruGeneralOnly = true };
        return RedactObservedRows(view);
    }

    internal BooruSearchView RedactObservedRows(BooruSearchView view)
    {
        if (view.Rows.IsEmpty) return view;
        var resolve = BindingFor(view)?.Queue.ResolveSavedContent();
        var filter = _content?.Snapshot.Filter;
        return RedactRows(view, post => resolve?.Invoke(post) is { } current
            && BooruWorkspaceContent.Allows(filter, current) ? current : null);
    }

    internal static BooruSearchView RedactRows(BooruSearchView view, BooruContentFilter filter) =>
        RedactRows(view, post => BooruWorkspaceContent.Allows(filter, post) ? post : null);

    private static BooruSearchView RedactRows(BooruSearchView view, Func<BooruPostView, BooruPostView?> resolve)
    {
        if (view.Rows.IsEmpty) return view;
        var rows = ImmutableArray.CreateBuilder<BooruResultRowView>(view.Rows.Length);
        var hidden = view.HiddenPosts.ToBuilder();
        bool changed = false;
        foreach (BooruResultRowView row in view.Rows)
        {
            BooruPostView? current = resolve(row.Post);
            changed |= !ReferenceEquals(current, row.Post);
            if (current is not null) rows.Add(ReferenceEquals(current, row.Post) ? row : row with { Post = current });
            else hidden.Add(row.Post.Post.Id);
        }
        if (!changed) return view;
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
