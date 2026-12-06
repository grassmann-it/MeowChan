using System.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

public partial class MainWindow
{
    private DockReplyList? _inspectorRepliesTab;
    private (InspectorPostRead Result, string Post)? _inspectorRepliesBound;
    private string? _inspectorReplyAnchor;
    private bool InspectorRepliesVisible => _inspectorRepliesTab?.IsVisible == true;

    private DockReplyList BuildInspectorReplies() => _inspectorRepliesTab = new DockReplyList("InspectorRepliesList",
        (post, origin) => OpenActions.Start(() => OpenInspectorPostAsync(post, origin), "inspector.read-reply"))
        { IsVisible = false };

    private void SetInspectorRepliesVisible(bool visible)
    {
        if (_inspectorRepliesTab is not { } tab || tab.IsVisible == visible) return;
        tab.IsVisible = visible;
        if (!visible) ClearInspectorRepliesTab();
    }

    private void ClearInspectorRepliesTab()
    {
        _inspectorRepliesBound = null;
        _inspectorRepliesTab?.Show(null, null);
    }

    private void RefreshInspectorRepliesTab()
    {
        if (!InspectorRepliesVisible || _inspectorPostResult is not { } result) return;
        string? post = _inspectorReplyAnchor;
        if (post == null || result.Complete && !InspectorPostProjection.IsShown(result.Verdicts, result.Thread.FindPostIndex(post)))
            post = result.Projection.Opening?.Post.PostId;
        if (post == null) return;
        var binding = (result, post);
        if (_inspectorRepliesBound == binding) return;
        _inspectorRepliesBound = binding;
        _inspectorRepliesTab!.Show(post, null);
        CancellationToken token = InspectorPostVisitToken;
        OpenActions.Start(async () =>
        {
            InspectorReplyList? replies = await ReadInspectorRepliesAsync(result, post, int.MaxValue, token);
            if (InspectorRepliesVisible && _inspectorRepliesBound == binding && CurrentInspectorPost(result, token))
                _inspectorRepliesTab.Show(post, replies ?? InspectorReplyList.Empty);
        }, "inspector.replies-tab");
    }
}
