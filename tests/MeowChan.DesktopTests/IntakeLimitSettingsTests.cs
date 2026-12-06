using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class IntakeLimitSettingsTests
{
    private static readonly string[] Keys =
    [
        "budgets.clipboardPollIntervalSeconds", "budgets.admissionDuplicateLinkLimit", "budgets.admissionRevealMilliseconds",
    ];

    [Fact]
    public void DefaultsKeepTheFormerHardCodedValues()
    {
        Config config = new();
        Assert.Equal(2, config.ClipboardPollIntervalSeconds);
        Assert.Equal(5, config.AdmissionDuplicateLinkLimit);
        Assert.Equal(8000, config.AdmissionRevealMilliseconds);
        config.Validate();
    }

    [Theory]
    [InlineData(0, 0, 0, 1, 1, 1000)]
    [InlineData(999, 999, 999999, 60, 50, 60000)]
    public void DeserializationClampsOutOfRangeValues(int poll, int links, int reveal, int expectedPoll, int expectedLinks, int expectedReveal)
    {
        Config config = new() { ClipboardPollIntervalSeconds = poll, AdmissionDuplicateLinkLimit = links, AdmissionRevealMilliseconds = reveal };
        ((IJsonOnDeserialized)config).OnDeserialized();
        Assert.Equal(expectedPoll, config.ClipboardPollIntervalSeconds);
        Assert.Equal(expectedLinks, config.AdmissionDuplicateLinkLimit);
        Assert.Equal(expectedReveal, config.AdmissionRevealMilliseconds);
    }

    [Theory]
    [InlineData(0, 5, 8000)]
    [InlineData(61, 5, 8000)]
    [InlineData(2, 0, 8000)]
    [InlineData(2, 51, 8000)]
    [InlineData(2, 5, 999)]
    [InlineData(2, 5, 60001)]
    public void ValidateRejectsOutOfRangeValues(int poll, int links, int reveal)
    {
        Config config = new() { ClipboardPollIntervalSeconds = poll, AdmissionDuplicateLinkLimit = links, AdmissionRevealMilliseconds = reveal };
        Assert.Throws<ArgumentOutOfRangeException>(config.Validate);
    }

    [Fact]
    public void CloneCopyAndTransferKeepChangedValues()
    {
        Config source = new() { ClipboardPollIntervalSeconds = 7, AdmissionDuplicateLinkLimit = 9, AdmissionRevealMilliseconds = 2500 };
        Assert.Equal(source.GetIntakeLimitOptions(), source.Clone().GetIntakeLimitOptions());
        Config copy = new();
        copy.CopyFrom(source);
        Assert.Equal(source.GetIntakeLimitOptions(), copy.GetIntakeLimitOptions());
        Config fields = new();
        fields.CopySettingsFieldsFrom(source);
        Assert.Equal(source.GetIntakeLimitOptions(), fields.GetIntakeLimitOptions());
        Assert.Equal(source.GetIntakeLimitOptions(), SettingsTransfer.CreatePortableSnapshot(source).GetIntakeLimitOptions());
    }

    [Fact]
    public void AdmissionRevealExpiresAfterTheConfiguredWindow()
    {
        AdmissionReveal reveal = new();
        reveal.Request(42, 10_000, 2000);
        Assert.Equal(AdmissionRevealStep.Wait, reveal.Next(12_000, true, true, false, false, true));
        Assert.Equal(AdmissionRevealStep.Drop, reveal.Next(12_001, true, true, false, false, true));
    }

    [Fact]
    public void ControllersReadTheConfiguredOptionsInsteadOfLiterals()
    {
        string clipboard = File.ReadAllText(SourcePath("Desktop/Shell/MainWindow.ClipboardMonitor.cs"));
        Assert.Contains("Clamped().ClipboardPollIntervalSeconds", clipboard);
        Assert.DoesNotContain("FromSeconds(2)", clipboard);
        string followUp = File.ReadAllText(SourcePath("Desktop/Shell/MainWindow.AdmissionFollowUp.cs"));
        Assert.Contains("Clamped().AdmissionDuplicateLinkLimit", followUp);
        Assert.Contains("Clamped().AdmissionRevealMilliseconds", followUp);
        Assert.DoesNotContain("RevealWindowMilliseconds", followUp);
        Assert.DoesNotContain("MaxDuplicateLinks", followUp);
        string limits = File.ReadAllText(SourcePath("Desktop/Views/Settings/SettingsEditor.Limits.cs"));
        foreach (string name in new[] { nameof(Config.ClipboardPollIntervalSeconds), nameof(Config.AdmissionDuplicateLinkLimit), nameof(Config.AdmissionRevealMilliseconds) })
            Assert.Contains("AddCatalogLimitRow(nameof(Config." + name + ")", limits);
    }

    [Fact]
    public void HintsFormatDefaultMinimumAndMaximumInEveryLanguage()
    {
        foreach (string key in Keys)
        {
            foreach (var catalog in new[] { BuiltInCatalog.English, BuiltInCatalog.German })
            {
                Assert.True(catalog.ContainsKey(key));
                string hint = string.Format(catalog[key + "Hint"], 1, 2, 3);
                Assert.Contains("1", hint);
                Assert.Contains("2", hint);
                Assert.Contains("3", hint);
            }
        }
        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream? stream = Texts.OpenBundledPack(code);
            Assert.NotNull(stream);
            using JsonDocument pack = JsonDocument.Parse(stream);
            JsonElement strings = pack.RootElement.GetProperty("strings");
            foreach (string key in Keys)
            {
                Assert.False(string.IsNullOrWhiteSpace(strings.GetProperty(key).GetString()), code + " " + key);
                string hint = strings.GetProperty(key + "Hint").GetString()!;
                foreach (string token in new[] { "{0}", "{1}", "{2}" }) Assert.Contains(token, hint);
                string formatted = string.Format(hint, 1, 2, 3);
                Assert.DoesNotContain("{", formatted);
            }
        }
    }

    private static string SourcePath(string relativePath, [CallerFilePath] string testPath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testPath)!, "../..", relativePath));
}
