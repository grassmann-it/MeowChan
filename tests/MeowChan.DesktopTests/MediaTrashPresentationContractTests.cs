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
                    if (key.EndsWith(".one", StringComparison.Ordinal) && code is "ja" or "ko" or "zh-Hans")
                    {
                        Assert.False(strings.TryGetProperty(key, out _));
                        continue;
                    }
                    Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code}: {key}");
                    Assert.False(string.IsNullOrWhiteSpace(value.GetString()), $"{code}: {key}");
                    string translated = value.GetString()!;
                    Assert.Equal(translated, Texts.T(key));
                    string english = MediaTrashCatalog.Entries.Single(entry => entry.Key == key).English;
                    Assert.Equal(Placeholders(english), Placeholders(translated));
                }
                foreach (int count in new[] { 1, 3, 5, 21 })
                {
                    string key = PluralRules.Variant("mediaTrash.purgeMany", PluralRules.Category(code, count));
                    if (key.EndsWith(".many", StringComparison.Ordinal)) key = "mediaTrash.purgeMany";
                    string translated = strings.GetProperty(key).GetString()!;
                    Assert.Equal(new[] { "{0}", "{1}" }, Placeholders(translated));
                    Assert.Contains(count.ToString(), Texts.Count("mediaTrash.purgeMany", count, count, "8 MiB"));
                    Assert.Contains("8 MiB", Texts.Count("mediaTrash.purgeMany", count, count, "8 MiB"));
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
        KeyGesture gesture = ShortcutGesture.Parse(platform == ShortcutPlatform.MacOS ? "Primary+Back" : "Delete").Resolve(platform);
        KeyEventArgs key = new() { Key = gesture.Key, KeyModifiers = gesture.KeyModifiers };
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: platform);
        Assert.True(bindings.Matches(key, CommandCatalog.MoveMediaToTrash, "media"));
        Assert.True(bindings.Matches(key, CommandCatalog.MoveMediaToTrash, "gallery"));
        Assert.False(bindings.Matches(key, CommandCatalog.MoveMediaToTrash, "archive"));
        Assert.True(bindings.Matches(key, "tagging.remove", "tagging"));
        Assert.False(bindings.Matches(key, "tagging.remove", "media"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.X }, "video.speed-down"));
        KeyEventArgs plainBack = new() { Key = Key.Back };
        Assert.True(bindings.Matches(plainBack, "tags.queue.back", "gallery-tagging"));
        Assert.False(bindings.Matches(plainBack, CommandCatalog.MoveMediaToTrash, "gallery-tagging"));
        Assert.False(bindings.Matches(plainBack, "tagging.remove", "tagging"));
        KeyEventArgs shifted = new() { Key = key.Key, KeyModifiers = key.KeyModifiers | KeyModifiers.Shift };
        Assert.False(bindings.Matches(shifted, CommandCatalog.MoveMediaToTrash, "gallery"));
        Assert.False(bindings.Matches(shifted, CommandCatalog.RetiredArchiveDelete, "archive"));

        ShortcutBindingsSection profile = new ShortcutBindingsSection()
            .Set("tagging.remove", [ShortcutGesture.Parse(platform == ShortcutPlatform.MacOS ? "Primary+Back" : "Delete")]);
        EffectiveShortcutBindings customized = EffectiveShortcutBindings.Build(profile, platform);
        Assert.True(customized.Matches(key, "tagging.remove", "media"));
        Assert.False(customized.Matches(key, CommandCatalog.MoveMediaToTrash, "media"));
        Assert.True(customized.Matches(key, CommandCatalog.MoveMediaToTrash, "gallery"));
    }
}
