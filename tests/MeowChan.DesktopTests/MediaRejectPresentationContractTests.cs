using System.Text.Json;
using Avalonia.Input;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaRejectPresentationContractTests
{
    [Fact]
    public void EveryLanguageProvidesTheMarkActionFilterAndBadgeTexts()
    {
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            foreach (var (key, en, de) in GalleryDeleteMarkCatalog.Entries)
            {
                Texts.SetLanguage("en");
                Assert.Equal(en, Texts.T(key));
                Texts.SetLanguage("de");
                Assert.Equal(de, Texts.T(key));
            }

            IReadOnlyList<string> codes = Texts.BundledPackCodes();
            Assert.Equal(10, codes.Count);
            foreach (string code in codes)
            {
                using Stream pack = Texts.OpenBundledPack(code);
                using JsonDocument json = JsonDocument.Parse(pack);
                JsonElement strings = json.RootElement.GetProperty("strings");
                Texts.SetLanguage(code);
                foreach (var (key, _, _) in GalleryDeleteMarkCatalog.Entries)
                {
                    Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code}: {key}");
                    Assert.False(string.IsNullOrWhiteSpace(value.GetString()), $"{code}: {key}");
                    Assert.Equal(value.GetString(), Texts.T(key));
                }
            }
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Theory]
    [InlineData(ShortcutPlatform.MacOS)]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    public void StoreDoesNotRegisterAGalleryShortcutOrStealExistingKeys(ShortcutPlatform platform)
    {
        Assert.DoesNotContain(CommandCatalog.All, command => command.Id.StartsWith("gallery.delete-mark.", StringComparison.Ordinal));
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: platform);
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Delete }, "tagging.remove"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.X }, "video.speed-down"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Back }, "tags.queue.back"));
        if (platform == ShortcutPlatform.MacOS)
        {
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Back, KeyModifiers = KeyModifiers.Meta }, "tagging.remove"));
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Back, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift },
                "archive.delete-permanently"));
            Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.Back }, "tagging.remove"));
        }
    }
}
