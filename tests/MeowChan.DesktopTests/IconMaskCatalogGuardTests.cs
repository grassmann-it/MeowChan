using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia.Platform;
using MeowChan.Desktop.Commands;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class IconMaskCatalogGuardTests
{
    [Fact]
    public void CatalogAndStateIconsResolveToPackagedAlphaMasks() => BooruComponentDispatcher.Run(() =>
    {
        foreach (CommandDefinition command in CommandCatalog.All)
            Assert.False(string.IsNullOrWhiteSpace(command.Icon), command.Id + ": missing icon");
        var keys = CommandCatalog.All.Select(command => (Id: command.Id, Icon: command.Icon))
            .Concat(CommandCatalog.StateIcons.SelectMany(command => command.Value.Keys.Select(state =>
                (Id: command.Key + "/" + state, Icon: CommandCatalog.IconForState(command.Key, state)))))
            .ToLookup(entry => entry.Icon, entry => entry.Id);
        Assert.NotEmpty(keys);
        foreach (var uses in keys)
            AssertMask(uses.Key, string.Join(", ", uses));
    });

    [Fact]
    public void EveryMenuAndIconLiteralInProductSourcesResolvesToAPackagedAlphaMask() => BooruComponentDispatcher.Run(() =>
    {
        Regex literal = new(
            "(?:\\bicon\\s*:\\s*|\\biconKey\\s*:\\s*|NamedIcon\\(\\s*|IconFromKey\\(\\s*)\"([a-z0-9-]+)\"",
            RegexOptions.CultureInvariant);
        string desktopRoot = Root("Desktop");
        int seen = 0;
        foreach (string file in Directory.EnumerateFiles(desktopRoot, "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
        {
            foreach (Match match in literal.Matches(File.ReadAllText(file)))
            {
                seen++;
                AssertMask(match.Groups[1].Value, Path.GetRelativePath(desktopRoot, file));
            }
        }
        Assert.True(seen > 20, "The menu-icon scan found only " + seen + " icon literals.");
    });

    [Theory]
    [InlineData("chevron-down")]
    [InlineData("chevron-up")]
    [InlineData("chevron-left")]
    [InlineData("chevron-right")]
    [InlineData("shuffle")]
    [InlineData("trending-up")]
    [InlineData("trending-down")]
    [InlineData("maximize-2")]
    [InlineData("hard-drive")]
    [InlineData("star-half")]
    [InlineData("calendar")]
    [InlineData("droplet")]
    public void StandaloneMenuIconsResolveToPackagedAlphaMasks(string icon) =>
        BooruComponentDispatcher.Run(() => AssertMask(icon, "menu"));

    private static void AssertMask(string icon, string usedBy)
    {
        Uri uri = new(CommandBindings.IconUri(icon));
        Assert.True(AssetLoader.Exists(uri), usedBy + ": missing mask " + icon);
        using Stream stream = AssetLoader.Open(uri);
        using SKBitmap bitmap = SKBitmap.Decode(stream);
        Assert.Equal((48, 48), (bitmap.Width, bitmap.Height));
        SKColor[] pixels = bitmap.Pixels;
        Assert.Contains(pixels, pixel => pixel.Alpha == 0);
        Assert.Contains(pixels, pixel => pixel.Alpha > 0);
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
