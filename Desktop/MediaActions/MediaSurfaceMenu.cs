using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;

namespace MeowChan.Desktop.MediaActions;

/// <summary>Adapts surfaces that only supply a subset of the shared media commands.</summary>
internal static class MediaSurfaceMenu
{
    internal static ContextMenu Build(MediaMenuSurface surface, MediaMenuTarget? target, Func<bool> current,
        bool blocked, IReadOnlyDictionary<MediaMenuAction, Func<Task>> handlers, bool present = true,
        bool hasPost = false, IReadOnlyList<Control>? extraItems = null, bool hasProviderPost = false)
        => Build(surface, target, current, blocked, handlers, out _, present, hasPost, extraItems, hasProviderPost);

    internal static ContextMenu Build(MediaMenuSurface surface, MediaMenuTarget? target, Func<bool> current,
        bool blocked, IReadOnlyDictionary<MediaMenuAction, Func<Task>> handlers, out MediaMenuSession session, bool present = true,
        bool hasPost = false, IReadOnlyList<Control>? extraItems = null, bool hasProviderPost = false)
    {
        MediaMenuFacts facts = new(surface, target)
        {
            ContentBlocked = blocked,
            Present = present,
            GalleryWired = handlers.ContainsKey(MediaMenuAction.Open),
            FavoriteWired = false,
            RatingWired = handlers.ContainsKey(MediaMenuAction.RateAndTag),
            TagsWired = false,
            QueueWired = handlers.ContainsKey(MediaMenuAction.Queue),
            QueueKeyReachesTarget = false,
            ExportWired = handlers.ContainsKey(MediaMenuAction.Export),
            FolderWired = handlers.ContainsKey(MediaMenuAction.ShowInFolder),
            CopyPathWired = handlers.ContainsKey(MediaMenuAction.CopyPath),
            CopyFileWired = handlers.ContainsKey(MediaMenuAction.CopyFile),
            HasFileNames = handlers.ContainsKey(MediaMenuAction.CopyFileName),
            OpenExternalWired = handlers.ContainsKey(MediaMenuAction.OpenExternal),
            DetailsWired = handlers.ContainsKey(MediaMenuAction.Details),
            Posts = hasPost ? MediaMenuPostScope.Single : MediaMenuPostScope.None,
            ShowInThreadWired = handlers.ContainsKey(MediaMenuAction.ShowInThread),
            ProviderMedia = hasProviderPost,
            ProviderPostKnown = hasProviderPost,
            ProviderWired = handlers.ContainsKey(MediaMenuAction.OpenProviderPost),
            ProviderCopyWired = handlers.ContainsKey(MediaMenuAction.CopyProviderPost)
        };
        MediaMenuModel model = MediaMenuComposition.Compose(facts);
        session = new(surface, model.Target, current);
        Func<Func<Task>, Task> run = action => OpenActions.RunAsync(action, "media.context-action");
        return MediaMenuBuilder.Build(session, model, handlers, run, extraItems);
    }

    internal static Func<Task> Action(Action action) => () =>
    {
        action();
        return Task.CompletedTask;
    };

    internal static void AddFileName(IDictionary<MediaMenuAction, Func<Task>> handlers, Control origin, GalleryEntry entry)
    {
        if (MediaFileActions.FileName(entry.Asset.OriginalFileName, entry.Asset.Path) is { Length: > 0 } name)
            handlers[MediaMenuAction.CopyFileName] = () => MenuClipboard.CopyAsync(origin, name);
    }
}
