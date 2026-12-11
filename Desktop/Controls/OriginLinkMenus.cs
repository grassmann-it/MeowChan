using System;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal static class OriginLinkMenus
{
    internal static InlineLinkTarget Board(ResourceId thread, Func<bool> current, Action show,
        Func<Control, Func<bool>, ContextMenuBuilder?>? menu)
    {
        string text = "/" + thread.Board + "/";
        return new(text, Texts.T("media.link.board", text), thread,
            (_, _) => { if (current()) show(); }, origin => current() ? menu?.Invoke(origin, current) : null);
    }

    internal static InlineLinkTarget PostNumber(string post, object identity, string hint, Func<bool> current,
        Action<Control> read, Func<string?>? address = null)
    {
        string number = PostMenuText.Number(post);
        return new("#" + post, hint, identity, (origin, alternate) => { if (!alternate && current()) read(origin); },
            origin =>
            {
                if (!current()) return null;
                string? url = WebAddress(address?.Invoke());
                return Post(Guard(current, () => Copy(origin, number)),
                    url == null ? null : Guard(current, () => Copy(origin, url)), url == null ? null : Guard(current, Open(url)));
            });
    }

    internal static ContextMenuBuilder BoardMenu(Action show, Action? browse, Action? source) =>
        Add(Add(new ContextMenuBuilder().Command("board.show-in-media", show), "board.browse-archive", browse),
            "location.open-source", source);

    internal static ContextMenuBuilder Thread(Action read, Action filter, Action? source, Action? copy) =>
        Add(Add(new ContextMenuBuilder().Command("gallery.show-in-thread", read).Command("thread.show-in-media", filter),
            "location.open-source", source), "post.copy-link", copy);

    internal static ContextMenuBuilder Post(Action copyNumber, Action? copyLink = null, Action? open = null)
    {
        var menu = new ContextMenuBuilder().Command("post.copy-number", copyNumber);
        Add(menu, "post.copy-link", copyLink);
        return Add(menu, "post.open-source", open);
    }

    internal static Action Guard(Func<bool> current, Action action) => () => { if (current()) action(); };

    internal static void Copy(Control origin, string text) =>
        OpenActions.Start(() => MenuClipboard.CopyAsync(origin, text), "media.link.copy");

    internal static string? WebAddress(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? url) && url.Scheme is "http" or "https" ? url.AbsoluteUri : null;

    internal static Action Open(string url) => () => OpenActions.Start(() => ExternalLauncher.OpenAsync(url), "media.link.open");

    private static ContextMenuBuilder Add(ContextMenuBuilder menu, string id, Action? command) =>
        command == null ? menu : menu.Command(id, command);
}
