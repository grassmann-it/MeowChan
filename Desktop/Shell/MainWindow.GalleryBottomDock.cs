using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

public partial class MainWindow
{
    private BottomDockViewState? _pendingGalleryBottomDock;
    private BottomDockViewState? _desiredGalleryBottomDock;

    private void ConfigureGalleryBottomDock(GalleryViewer viewer)
    {
        viewer.LoadBottomDockPostsAsync = LoadGalleryBottomDockPostsAsync;
        viewer.ConfigureBottomDock(_config.GetBottomDockLimits(), _config.GalleryMinPictureHeight,
            _desiredGalleryBottomDock ?? _config.GetBottomDockState(BottomDockViewKind.Gallery));
        if (viewer.BottomDock is { } dock)
        {
            dock.StateChanged += state =>
            {
                if (_isClosing || !ReferenceEquals(_gallery, viewer)) return;
                _pendingGalleryBottomDock = _desiredGalleryBottomDock = state;
                QueueGalleryPreference(null, null);
            };
        }
        viewer.ReadBottomDockPostRequested += post =>
            OpenActions.Start(() => ReadGalleryPostAsync(post), "gallery.readPost");
    }

    private async Task<IReadOnlyList<CapturedPost>> LoadGalleryBottomDockPostsAsync(ResourceId thread, CancellationToken token)
    {
        if (!GalleryBottomDockPosts.CanReadThread(thread)) return Array.Empty<CapturedPost>();
        await using ArchiveReader reader = await _session.OpenArchiveReaderAsync(token).ConfigureAwait(false);
        ArchivedThreadView? view = await reader.ReadThreadAsync(thread, token).ConfigureAwait(false);
        return view?.Posts ?? Array.Empty<CapturedPost>();
    }
}
