using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
        Func<MediaMenuFacts, MediaMenuFacts>? configure = null, Func<MediaMenuAction, bool>? exclude = null,
        ContextMenu? existingMenu = null, IReadOnlyList<Control>? leadingItems = null, MediaMenuVariant variant = MediaMenuVariant.Standard, bool showLocalRows = false)
        => Build(surface, target, current, handlers, out _, present, hasPost, extraItems, hasProviderPost, configure, exclude, existingMenu, leadingItems, variant, showLocalRows);

    internal static ContextMenu Build(MediaMenuSurface surface, MediaMenuTarget? target, Func<bool> current,
        IReadOnlyDictionary<MediaMenuAction, Func<Task>> handlers, out MediaMenuSession session, bool present = true,
        bool hasPost = false, IReadOnlyList<Control>? extraItems = null, bool hasProviderPost = false,
        Func<MediaMenuFacts, MediaMenuFacts>? configure = null, Func<MediaMenuAction, bool>? exclude = null,
        ContextMenu? existingMenu = null, IReadOnlyList<Control>? leadingItems = null, MediaMenuVariant variant = MediaMenuVariant.Standard, bool showLocalRows = false)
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
        facts = configure?.Invoke(facts) ?? facts;
        MediaMenuModel model = MediaMenuComposition.Compose(facts);
        if (showLocalRows && !present)
            model = model with { Items = model.Items.Select(item => item.Group < 3 && item.Action != MediaMenuAction.Open
                && !(surface == MediaMenuSurface.Tagging && item.Action == MediaMenuAction.Queue) ? item with { Omitted = false } : item).ToArray() };
        if (exclude != null) model = model with { Items = model.Items.Where(item => !exclude(item.Action)).ToArray() };
        session = new(surface, model.Target, current);
        Func<Func<Task>, Task> run = action => OpenActions.RunAsync(action, "media.context-action");
        return MediaMenuBuilder.Build(session, model, handlers, run, extraItems, leadingItems: leadingItems, existingMenu: existingMenu, variant: variant);
    }

    /// <summary>Completes the frozen target in the same popup. Closing or recycling the origin retires the lookup.</summary>
    internal static void ResolveWhenOpened(ContextMenu menu, Func<bool> current,
        Func<CancellationToken, Task<GalleryEntry?>> resolve, Action<GalleryEntry?> refresh) =>
        RunWhileOpen(menu, async token =>
        {
            if (!current()) return;
            GalleryEntry? entry = await resolve(token);
            if (!token.IsCancellationRequested && menu.IsOpen && current()) refresh(entry);
        }, "media.context-target");

    internal static void RunWhileOpen(ContextMenu menu, Func<CancellationToken, Task> work, string operation)
    {
        void Opened(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            menu.Opened -= Opened;
            OpenActions.Start(async () =>
            {
                using CancellationTokenSource lifetime = new();
                void Closed(object? _, Avalonia.Interactivity.RoutedEventArgs __) => lifetime.Cancel();
                menu.Closed += Closed;
                try { await work(lifetime.Token); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                finally { menu.Closed -= Closed; }
            }, operation);
        }
        menu.Opened += Opened;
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
