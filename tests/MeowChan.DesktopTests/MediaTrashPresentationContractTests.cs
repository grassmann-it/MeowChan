using System.Text.Json;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaTrashPresentationContractTests
{
    [Fact]
    public void EveryLanguageProvidesTheTrashTextsAndPreservesPlaceholders()
    {
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            foreach (var (key, en, de) in MediaTrashCatalog.Entries)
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
                foreach (var (key, _, _) in MediaTrashCatalog.Entries)
                {
                    Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code}: {key}");
                    Assert.False(string.IsNullOrWhiteSpace(value.GetString()), $"{code}: {key}");
                    string translated = value.GetString()!;
                    Assert.Equal(translated, Texts.T(key));
                    string english = MediaTrashCatalog.Entries.Single(entry => entry.Key == key).English;
                    Assert.Equal(Placeholders(english), Placeholders(translated));
                }
            }
        }
        finally { Texts.SetLanguage(previous); }
    }

    private static string[] Placeholders(string value) =>
        System.Text.RegularExpressions.Regex.Matches(value, @"\{[0-9]+\}")
            .Select(match => match.Value).Order().ToArray();

    [Theory]
    [InlineData(ShortcutPlatform.MacOS)]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    public void TrashKeysAreScopedAndExistingTaggingGesturesRemainAvailable(ShortcutPlatform platform)
    {
        bool mac = platform == ShortcutPlatform.MacOS;
        Assert.True(MediaTrashKeys.Matches(new KeyEventArgs { Key = Key.Delete }, mac));
        Assert.False(MediaTrashKeys.Matches(new KeyEventArgs { Key = Key.Back }, mac));
        Assert.Equal(mac, MediaTrashKeys.Matches(new KeyEventArgs { Key = Key.Back, KeyModifiers = KeyModifiers.Meta }, mac));
        Assert.False(MediaTrashKeys.Matches(new KeyEventArgs { Key = Key.Delete, KeyModifiers = KeyModifiers.Shift }, mac));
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
