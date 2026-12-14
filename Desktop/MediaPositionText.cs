using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal static class MediaPositionText
{
    internal static string? Bare(GalleryTagPanelPosition? position) =>
        position is { } value ? Texts.Number(value.Number) + " / " + Texts.Number(value.Count) + (value.More ? "+" : "") : null;

    internal static string? Short(GalleryTagPanelPosition? position)
    {
        if (position is not { Number: > 0 } value) return null;
        return Texts.T(value.More ? "tags.quick.gallery.positionMoreShort" : "tags.quick.gallery.positionShort",
            Texts.Number(value.Number), Texts.Number(value.Count));
    }

    internal static string? Long(GalleryTagPanelPosition? position, bool marked = false)
    {
        if (position is not { } value) return null;
        string text = value.Number <= 0 ? Texts.T("thread.media.total", Texts.Number(value.Count))
            : Texts.T(value.Queue ? "tagging.position" : value.More ? "tags.quick.gallery.positionMore" : "tags.quick.gallery.position",
                Texts.Number(value.Number), Texts.Number(value.Count));
        return marked ? Texts.T("tags.quick.marked.counter", text) : text;
    }
}
