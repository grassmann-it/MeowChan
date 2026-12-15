using System.Linq;
using MeowChan.Desktop;

namespace MeowChan;

public partial class MainWindow
{
    private ThreadFavoriteAction? _inspectorThreadFavorite;

    private void RefreshInspectorThreadFavorite(ResourceId? id)
    {
        if (_inspectorThreadFavorite?.Id != id)
        {
            _inspectorThreadFavorite = id == null ? null : new(id)
            {
                ToggleAsync = () => _isClosing ? System.Threading.Tasks.Task.CompletedTask : ArchivePage.ToggleThreadFavoriteAsync(id)
            };
            InspectorThreadFavorite.DataContext = _inspectorThreadFavorite;
            InspectorThreadFavorite.IsVisible = id != null;
        }

        if (_archivePage != null)
        {
            _archivePage.BindInspectorThreadFavorite(_inspectorThreadFavorite);
            return;
        }
        if (_inspectorThreadFavorite is not { } action) return;
        // The Downloads inspector can open before the Archive page is created.
        ThreadFavoriteLoadSnapshot loaded = _session.GetPublishedThreadFavoriteSnapshot();
        action.SetState(loaded.Snapshot?.Threads.Contains(action.Id),
            WorkspaceEditorsAvailable && loaded.State == ThreadFavoriteLoadState.Ready,
            loaded.State == ThreadFavoriteLoadState.Unavailable ? ThreadFavoriteText.LoadError(loaded.Error ?? string.Empty) : null);
    }
}
