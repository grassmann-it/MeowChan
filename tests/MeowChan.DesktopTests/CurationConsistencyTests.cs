using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

/// <summary>One favourite mark everywhere and a dedicated management surface for stored ratings.</summary>
// Non-parallel: the star test binds Stroke/Fill to the inherited foreground, and Avalonia posts a bound value to Dispatcher.UIThread when
// another xunit worker owns that slot, so the test runs on an owned UI dispatcher (OwnedUiDispatcher, process-wide slot).
[Collection("Localization")]
public sealed class CurationConsistencyTests
{
    [Fact]
    public void TheFavouriteCommandHasExactlyAnOutlineHeartAndAFilledHeartAndNoTickVariant()
    {
        // Tom, 25.11.2026: the favourite is a heart everywhere; the star belongs to the rating.
        Assert.Equal("heart", CommandCatalog.IconForState("favorites.toggle", "unmarked"));
        Assert.Equal("heart-filled", CommandCatalog.IconForState("favorites.toggle", "marked"));
        Assert.Equal("heart", CommandCatalog.Get("favorites.toggle").Icon);
    }

    [Theory]
    [InlineData("Desktop/ArchiveFavoriteButton.cs")]
    [InlineData("Desktop/ArchiveThreadFavoriteButton.cs")]
    [InlineData("Desktop/Controls/WorkspaceChips.cs")]
    [InlineData("Desktop/GalleryViewer.cs")]
    public void EveryFavouriteControlDrawsTheSharedStarNotItsOwnGlyph(string path)
    {
        string source = File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "../..", path)));
        Assert.Contains("FavoriteStar.Create", source);
        Assert.DoesNotContain("✓", source, StringComparison.Ordinal);
        Assert.DoesNotContain("\"★\" : \"☆\"", source, StringComparison.Ordinal);
    }

    // Wave-3 smoke regression (video-contrast): the gold star on the gallery's checked favourite toggle measured 1.5:1 (Light) and
    // 1.7:1 (Dark). The toggle's checked fill carries the state, so its filled star follows the toggle's foreground like the label.
    [Fact]
    public void TheGalleryFavouriteToggleDrawsAnUntintedHeartThatFollowsItsForeground()
    {
        string source = File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "../..", "Desktop/GalleryViewer.cs")));
        Assert.Contains("content.Icon = FavoriteStar.Create(_favoriteSelected, tinted: false);", source);
        Assert.Contains("\"GalleryFavorite\" => FavoriteStar.Create(_favoriteSelected, tinted: false)", source);
        OwnedUiDispatcher.Run(() =>
        {
            Border marked = FavoriteStar.Create(true, 16, tinted: false);
            Assert.True(FavoriteStar.MarkOf(marked));
            var glyph = Assert.IsType<IconGlyph>(marked.Child);
            Assert.Equal(WorkspaceIcons.HeartFilled, glyph.Role);
            var heart = Assert.IsType<Avalonia.Controls.Shapes.Path>(glyph.Child);
            var foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.White);
            _ = new ContentControl { Foreground = foreground, Content = marked };
            Assert.Same(foreground, heart.Stroke);
            Assert.Same(foreground, heart.Fill);
        });
    }

    private static string SourcePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    [Fact]
    public void TheSharedStarKnowsItsState()
    {
        Assert.Null(FavoriteStar.MarkOf(null));
        Assert.Null(FavoriteStar.MarkOf(new Border()));
        Assert.Null(FavoriteStar.MarkOf(new Border { Tag = "other" }));
    }

    [Fact]
    public void TheRatingsManagerRunsOnlyInTheTagManager()
    {
        CommandDefinition manage = CommandCatalog.Get("media.rating.manage");
        Assert.Equal(CommandScope.Dialog, manage.Scope);
        Assert.Equal(new[] { "dialog:tag-manager" }, manage.ExecutionContexts);
        Assert.Null(manage.Shortcut);
        Assert.Equal(new[] { "tag-manager" }, manage.Contexts);
    }
}
