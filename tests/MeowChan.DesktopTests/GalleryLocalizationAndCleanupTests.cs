using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

// F6 (dock-concept-fable-2026-12-06):
// - Localized compositions for SHA-256 label, location, post association, and quality line across EN, DE, and all 10 packs.
// - Single-site tagging strip geometry, accurate Shift+P / Primary+Shift+T comments, and 340-dip window minimum in MediaToolbarLayout.
[Collection("Localization")]
public sealed class GalleryLocalizationAndCleanupTests : IDisposable
{
    private static readonly string[] NewKeys =
    [
        "media.fact.sha256",
        "media.fact.locationValue",
        "media.fact.locationPostValue",
        "gallery.post.association",
        "gallery.post.associationPost",
        "gallery.quality.zoomPercent",
        "gallery.quality.dimensions",
        "gallery.quality.segment"
    ];

    private static readonly string[] SpacePercentPacks = ["cs", "es", "fr", "ru"];
    private static readonly string[] BundledCodes = ["cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans"];

    public GalleryLocalizationAndCleanupTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void AllNewGalleryCompositionKeysExistAcrossBuiltInAndAllTenBundledPacks()
    {
        foreach (string key in NewKeys)
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? en) && !string.IsNullOrWhiteSpace(en), $"EN missing {key}");
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? de) && !string.IsNullOrWhiteSpace(de), $"DE missing {key}");
        }
        Assert.Equal("{0}%", BuiltInCatalog.English["gallery.quality.zoomPercent"]);
        Assert.Equal("{0} %", BuiltInCatalog.German["gallery.quality.zoomPercent"]);

        foreach (string code in BundledCodes)
        {
            using Stream? stream = Texts.OpenBundledPack(code);
            Assert.NotNull(stream);
            using JsonDocument doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement strings = doc.RootElement.GetProperty("strings");
            Dictionary<string, string> allowlist = IdenticalLocalizationStringsAuditTests.ReadExactEnglishAllowlist(code);

            foreach (string key in NewKeys)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code} missing {key}");
                string text = value.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(text), $"{code}/{key} is empty");
                if (string.Equals(text, BuiltInCatalog.English[key], StringComparison.Ordinal))
                    Assert.Equal(text, allowlist[key]);
                else
                    Assert.False(allowlist.ContainsKey(key), $"{code}/{key} is translated and must not be allowlisted");
            }

            string expectedZoom = SpacePercentPacks.Contains(code, StringComparer.Ordinal) ? "{0} %" : "{0}%";
            Assert.Equal(expectedZoom, strings.GetProperty("gallery.quality.zoomPercent").GetString());

            string[] allowedFacts = IdenticalLocalizationStringsAuditTests.AllowedMediaFacts(code);
            Assert.Contains("media.fact.sha256", allowedFacts);
            Assert.Contains("media.fact.locationValue", allowedFacts);
            Assert.Contains("media.fact.locationPostValue", allowedFacts);
        }
    }

    [Fact]
    public void PostAssociationLocationAndSha256UseLocalizedCatalogKeys() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        GalleryEntry withAttachment = CreateEntry(
            new CapturedPost("9876", 1, PostFieldPresence.None),
            new CapturedAttachment(2, "m1"));
        GalleryEntry withoutAttachment = CreateEntry(
            new CapturedPost("9876", 1, PostFieldPresence.None),
            attachment: null);
        GalleryEntry withoutPost = CreateEntry(post: null, attachment: null);

        Assert.Equal("#9876 · 3", GalleryViewer.FormatPostAssociation(withAttachment));
        Assert.Equal("#9876", GalleryViewer.FormatPostAssociation(withoutAttachment));
        Assert.StartsWith("#", GalleryViewer.FormatPostAssociation(withAttachment));
        Assert.Equal("4chan /g/ · 12345 · #9876", GalleryViewer.FormatLocation(withAttachment));
        Assert.Equal("4chan /g/ · 12345", GalleryViewer.FormatLocation(withoutPost));

        StackPanel host = new();
        GalleryViewer.AddFileFacts(host, withAttachment);
        MediaFactGrid facts = Assert.IsType<MediaFactGrid>(Assert.Single(host.Children));
        string[] texts = facts.Children.OfType<TextBlock>()
            .Select(tb => tb.Text ?? string.Empty).ToArray();
        Assert.Contains(Texts.T("media.fact.sha256"), texts);
        Assert.Contains("4chan /g/ · 12345 · #9876", texts);

        string viewer = ReadSource("Desktop/GalleryViewer.cs");
        Assert.Contains("Texts.T(\"media.fact.sha256\")", viewer);
        Assert.DoesNotContain("facts.Add(\"SHA-256\"", viewer);
    });

    [Fact]
    public void QualityLineUsesLocalizedZoomPercentDimensionsAndSegments()
    {
        Texts.SetLanguage("en");
        Assert.Equal("1920 × 1080 · PNG · 150%",
            GalleryViewer.FormatQuality(1920, 1080, "PNG", manualZoom: true, zoom: 1.5, GalleryFitMode.Fit,
                fitScrollPosition: null, rotation: 0, previewPending: false, stillFrame: false));
        Assert.Equal("1280 × 720 · 100%",
            GalleryViewer.FormatQuality(1280, 720, format: null, manualZoom: true, zoom: 1.0, GalleryFitMode.Fit,
                fitScrollPosition: null, rotation: 0, previewPending: false, stillFrame: false));

        Texts.SetLanguage("de");
        string deQuality = GalleryViewer.FormatQuality(1920, 1080, "PNG", manualZoom: true, zoom: 1.5, GalleryFitMode.Fit,
            fitScrollPosition: null, rotation: 90, previewPending: false, stillFrame: true);
        Assert.Contains("1920 × 1080 · PNG · 150 %", deQuality);
        Assert.Contains(Texts.T("viewer.view.rotationState", "90"), deQuality);
        Assert.EndsWith(Texts.T("gallery.viewer12"), deQuality);

        Texts.SetLanguage("fr");
        Assert.Equal("1920 × 1080 · PNG · 150 %",
            GalleryViewer.FormatQuality(1920, 1080, "PNG", manualZoom: true, zoom: 1.5, GalleryFitMode.Fit,
                fitScrollPosition: null, rotation: 0, previewPending: false, stillFrame: false));

        Texts.SetLanguage("ja");
        Assert.Equal("1920 × 1080 · PNG · 150%",
            GalleryViewer.FormatQuality(1920, 1080, "PNG", manualZoom: true, zoom: 1.5, GalleryFitMode.Fit,
                fitScrollPosition: null, rotation: 0, previewPending: false, stillFrame: false));
    }

    [Fact]
    public void TaggingStripPropertiesAreNotDoubleSetAndCommentsMatchShiftPAndMacShortcuts()
    {
        string chrome = ReadSource("Desktop/GalleryViewer.Chrome.cs");
        string tagging = ReadSource("Desktop/GalleryViewer.TaggingMode.cs");
        string sidePanel = ReadSource("Desktop/GalleryViewer.SidePanel.cs");

        Assert.DoesNotContain("_taggingStrip.BorderThickness =", chrome);
        Assert.DoesNotContain("_taggingStrip.Padding =", chrome);
        Assert.DoesNotContain("_taggingStrip.Margin =", chrome);
        Assert.Contains("WorkspaceMetrics.Space8", tagging);

        Assert.DoesNotMatch(@"(?<!Shift\+)\bP shows the post", sidePanel);
        Assert.DoesNotContain(": P, the Post segment", sidePanel);
        Assert.Contains("Shift+P shows the post", sidePanel);
        Assert.Contains("Primary+Shift+T", sidePanel);
        Assert.Contains("Shift+P, the Post segment", sidePanel);
    }

    [Fact]
    public void MediaToolbarLayoutReflectsThe340DipWindowMinimumAlongsideTheCompactRowFloor()
    {
        string mainWindowAxaml = ReadSource("Desktop/Shell/MainWindow.axaml");
        string toolbarLayout = ReadSource("Desktop/Views/Media/MediaToolbarLayout.cs");

        Match minWidthMatch = Regex.Match(mainWindowAxaml, @"MinWidth=""(\d+)""");
        Assert.True(minWidthMatch.Success);
        Assert.Equal(double.Parse(minWidthMatch.Groups[1].Value), MediaToolbarLayout.WindowMinimumWidth);

        Assert.Equal(340d, MediaToolbarLayout.WindowMinimumWidth);
        Assert.Equal(316d, MediaToolbarLayout.NarrowestWindowRowWidth);
        Assert.Equal(616d, MediaToolbarLayout.NarrowestRowWidth);
        Assert.True(MediaToolbarLayout.NarrowestWindowRowWidth < MediaToolbarLayout.NarrowestRowWidth);
        Assert.Equal(MediaToolbarLayout.Level.Compact, MediaToolbarLayout.For(MediaToolbarLayout.NarrowestWindowRowWidth));
        Assert.False(MediaPanelColumns.Of(MediaPageLayout.Standard, MediaToolbarLayout.WindowMinimumWidth, 600).PanelShown);
        Assert.DoesNotContain("640 dip window minimum", toolbarLayout);
    }

    private static GalleryEntry CreateEntry(CapturedPost? post, CapturedAttachment? attachment)
    {
        MediaAssetReference asset = new("a1", "a1", "original", "sample.png", "/tmp/sample.png", 1024,
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "", "sample.png", true);
        MediaAssetSnapshot manifest = new("/tmp", MediaManifestStatus.Available, 1, "4chan", [asset]);
        return new(new(new("4chan", "g", "12345"), "/tmp", asset.AssetId), manifest, asset, post, attachment, false, false);
    }

    private static string ReadSource(string relative, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", relative)));
}
