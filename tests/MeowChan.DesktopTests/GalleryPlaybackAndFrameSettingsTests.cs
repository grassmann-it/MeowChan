using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

/// <summary>
/// Fable C3 + C6: the gallery can keep the chosen playback speed for the next video, and the folder of saved video
/// frames can be read, chosen and reset in the settings page. The native video player needs a LibVLC platform, so its
/// keep-speed contract is checked on the source; the portable-settings and localization contracts are exercised for real.
/// </summary>
[Collection("Localization")]
public sealed class GalleryPlaybackAndFrameSettingsTests : IDisposable
{
    public GalleryPlaybackAndFrameSettingsTests() => Reset();
    public void Dispose() => Reset();
    private static void Reset() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static string Source(string relative, [CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));

    private static readonly string[] NewKeys =
    [
        "viewer.playback.keepSpeed", "viewer.playback.keepSpeedHelp",
        "settings.galleryFrameDirectory", "settings.galleryFrameDirectoryHint",
        "settings.galleryFrameDirectoryReset", "settings.galleryFrameDirectoryExportConflict",
    ];

    // ---- C3: the player keeps the chosen rate only when the preference is on -------------------------------

    [Fact]
    public void GalleryVideoPlayerResetsRateUnlessKeepSpeedIsSet()
    {
        string player = Source("Desktop/GalleryVideoPlayer.cs");
        Assert.Contains("if (!_keepSpeed) _rate = VideoRates.Normal;", player);
        Assert.Contains("internal void SetKeepSpeed(bool keep) { _keepSpeed = keep; }", player);
        string viewer = Source("Desktop/GalleryViewer.Playback.cs");
        Assert.Contains("_video.SetKeepSpeed(_playbackPreferences.KeepVideoSpeed);", viewer);
    }

    // ---- C3 + C6: the values round-trip through Config, the playback draft and portable settings -------------

    [Fact]
    public void GalleryKeepVideoSpeedAndFrameDirectoryRoundTripThroughConfigCloneAndTransfer()
    {
        Config source = new() { GalleryKeepVideoSpeed = true, GalleryFrameDirectory = "/tmp/frames" };

        Config clone = source.Clone();
        Assert.True(clone.GalleryKeepVideoSpeed);
        Assert.Equal("/tmp/frames", clone.GalleryFrameDirectory);

        Config copy = new();
        copy.CopyFrom(source);
        Assert.True(copy.GalleryKeepVideoSpeed);
        Assert.Equal("/tmp/frames", copy.GalleryFrameDirectory);

        Config live = new();
        Config draft = live.Clone();
        draft.GalleryKeepVideoSpeed = true;
        draft.GalleryFrameDirectory = "/tmp/frames";
        live.CopySettingsFieldsFrom(draft);
        Assert.True(live.GalleryKeepVideoSpeed);
        Assert.Equal("/tmp/frames", live.GalleryFrameDirectory);

        Config live2 = new();
        Config unchangedDraft = live2.Clone();
        live2.GalleryKeepVideoSpeed = true;
        live2.CopySettingsFieldsFrom(unchangedDraft);
        Assert.True(live2.GalleryKeepVideoSpeed);

        Config applied = new();
        GalleryPlaybackPreferences.FromConfig(source).ApplyTo(applied);
        Assert.True(applied.GalleryKeepVideoSpeed);

        JsonObject export = SettingsTransfer.Export(source, "1.2.0");
        Assert.True(export.ContainsKey(nameof(Config.GalleryKeepVideoSpeed)));
        Assert.False(export.ContainsKey(nameof(Config.GalleryFrameDirectory)));
    }

    // ---- C3 + C6: every bundled pack translates all six new keys ---------------------------------------------

    public static TheoryData<string> PackCodes() => new()
    {
        "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans",
    };

    [Theory]
    [MemberData(nameof(PackCodes))]
    public void BundledPackTranslatesAllSixGalleryPlaybackAndFrameSettingsKeys(string code)
    {
        string json = Source(Path.Combine("Desktop", "Localization", "Packs", code + ".json"));
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement strings = document.RootElement.GetProperty("strings");
        Texts.SetLanguage(code);
        Assert.Equal(code, Texts.Language);
        foreach (string key in NewKeys)
        {
            Assert.True(strings.TryGetProperty(key, out JsonElement value), code + " is missing " + key);
            string? translated = value.GetString();
            Assert.False(string.IsNullOrWhiteSpace(translated), code + " has an empty " + key);
            Assert.NotEqual(BuiltInCatalog.English[key], translated);
            Assert.Equal(translated, Texts.T(key));
        }
    }

    [Theory]
    [InlineData("en", "viewer.playback.keepSpeed", "Keep playback speed for next video")]
    [InlineData("de", "viewer.playback.keepSpeed", "Geschwindigkeit fürs nächste Video behalten")]
    [InlineData("en", "settings.galleryFrameDirectory", "Saved video frames folder")]
    [InlineData("de", "settings.galleryFrameDirectory", "Ordner für gespeicherte Video-Einzelbilder")]
    [InlineData("en", "settings.galleryFrameDirectoryReset", "Reset")]
    [InlineData("de", "settings.galleryFrameDirectoryReset", "Zurücksetzen")]
    [InlineData("en", "settings.galleryFrameDirectoryExportConflict", "Choose a folder different from the archive export folder.")]
    [InlineData("de", "settings.galleryFrameDirectoryExportConflict", "Einen anderen Ordner als den Archiv-Exportordner wählen.")]
    public void BuiltInEnglishAndGermanTranslateTheNewKeys(string code, string key, string expected)
    {
        Texts.SetLanguage(code);
        Assert.Equal(expected, Texts.T(key));
    }
}
