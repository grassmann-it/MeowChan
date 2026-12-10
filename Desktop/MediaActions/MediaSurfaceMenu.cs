using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;

namespace MeowChan.Desktop.MediaActions;

/// <summary>Adapts surfaces that only supply a subset of the shared media commands.</summary>
internal static class MediaSurfaceMenu
{
    internal static ContextMenu Build(MediaMenuSurface surface, MediaMenuTarget? target, Func<bool> current,
        IReadOnlyDictionary<MediaMenuAction, Func<Task>> handlers, bool present = true,
        bool hasPost = false, IReadOnlyList<Control>? extraItems = null, bool hasProviderPost = false,
        Func<MediaMenuFacts, MediaMenuFacts>? configure = null, Func<MediaMenuAction, bool>? exclude = null)
        => Build(surface, target, current, handlers, out _, present, hasPost, extraItems, hasProviderPost, configure, exclude);

    internal static ContextMenu Build(MediaMenuSurface surface, MediaMenuTarget? target, Func<bool> current,
        IReadOnlyDictionary<MediaMenuAction, Func<Task>> handlers, out MediaMenuSession session, bool present = true,
        bool hasPost = false, IReadOnlyList<Control>? extraItems = null, bool hasProviderPost = false,
        Func<MediaMenuFacts, MediaMenuFacts>? configure = null, Func<MediaMenuAction, bool>? exclude = null)
    {
        MediaMenuFacts facts = new(surface, target)
        {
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
        MediaMenuModel model = MediaMenuComposition.Compose(configure?.Invoke(facts) ?? facts);
        if (exclude != null) model = model with { Items = model.Items.Where(item => !exclude(item.Action)).ToArray() };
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
