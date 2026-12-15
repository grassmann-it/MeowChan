using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// The one favourite mark of the app: an outline heart when not marked, a filled heart in the favourite colour (red, <see cref="Token"/>;
/// Tom, 26.11.2026: hearts red, rating stars gold) when marked (Tom, 25.11.2026:
/// the favourite is a heart everywhere, the star belongs to the rating, <see cref="RatingStar"/>). The type keeps its old name for its callers.
/// Reader card, thread list and header, gallery toolbar, Media tiles and Archive tiles all draw it from here (the same
/// "heart" / "heart-filled" icon pair of the command catalog); there is no tick or other variant. The mark never stands alone: every
/// control that shows it also names the state (tooltip, automation name) so colour is not the only carrier.
/// </summary>
internal static class FavoriteStar
{
    private const string MarkedTag = "favorite-star:marked", UnmarkedTag = "favorite-star:unmarked";
    /// <summary>The theme colour of a marked heart (red; Light and Dark carry their own tone).</summary>
    internal const string Token = "Workspace.Favorite";

    /// <summary>
    /// A heart icon of <paramref name="size"/> dip. Unmarked follows the foreground of the control that hosts it; a marked heart keeps the
    /// filled shape but follows the foreground too when <paramref name="tinted"/> is false (a failed write shows the error edge, not red).
    /// </summary>
    internal static Border Create(bool marked, int size = 16, bool tinted = true, bool mixed = false, string token = Token,
        bool starGlyph = false, Color? overlayColor = null) =>
        Draw(starGlyph ? (marked ? WorkspaceIcons.StarFilled : WorkspaceIcons.Star) : (marked ? WorkspaceIcons.HeartFilled : WorkspaceIcons.Heart),
            marked, size, tinted, mixed, MarkedTag, UnmarkedTag, token, overlayColor);

    /// <summary>Renders the shared heart or rating glyph in its full raster, with the current state tint.</summary>
    internal static Border Draw(string key, bool marked, int size, bool tinted, bool mixed, string markedTag, string unmarkedTag, string token,
        Color? overlayColor = null)
    {
        IconGlyph glyph = new() { Role = key, SlotSize = size };
        if (mixed || marked && tinted)
        {
            if (overlayColor is { } color) glyph.Foreground = new ImmutableSolidColorBrush(color);
            else glyph[!IconGlyph.ForegroundProperty] = new DynamicResourceExtension(token);
        }
        return new Border
        {
            Width = size, Height = size, Tag = marked ? markedTag : unmarkedTag, Child = glyph, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
    }

    internal sealed class MountedMark
    {
        private readonly Border _outline = Create(false);
        private readonly Border _filled = Create(true);

        internal MountedMark() => View = new Border
        {
            Width = 16, Height = 16, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Panel { Children = { _outline, _filled } }
        };

        internal Border View { get; }

        internal void Show(bool marked, bool loading)
        {
            _outline.Opacity = marked ? 0 : loading ? 0.5 : 1;
            _filled.Opacity = marked ? 1 : 0;
            View.Tag = marked ? MarkedTag : UnmarkedTag;
        }
    }

    /// <summary>True or false for the content a favourite control shows, null when the content is no favourite heart.</summary>
    internal static bool? MarkOf(object? content) => content is Border { Tag: string tag } && (tag == MarkedTag || tag == UnmarkedTag)
        ? tag == MarkedTag : null;
}
