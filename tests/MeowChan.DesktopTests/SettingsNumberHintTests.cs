using System.IO.Compression;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsNumberHintTests(ITestOutputHelper output)
{
    [Fact]
    public void OlderPackKeepsTranslationsAndFallsBackForFormerlyFixedLimits()
    {
        using TempDirectory directory = new();
        using (var stream = typeof(SettingsNumberHintTests).Assembly.GetManifestResourceStream("ru-v113.json.gz")!)
        using (GZipStream gzip = new(stream, CompressionMode.Decompress))
        using (FileStream file = File.Create(Path.Combine(directory.Path, "ru.json"))) gzip.CopyTo(file);

        string previous = Texts.Language;
        try
        {
            Texts.Initialize(directory.Path);
            Texts.SetLanguage("ru");
            Assert.Empty(Texts.Warnings);
            Assert.Equal("Настройки", Texts.Own("settings.title"));
            Assert.Null(Texts.Own("budgets.reserveHint"));
            Assert.Contains("Default: 7 GiB. Allowed: 2 to 99 GiB.", Texts.T("budgets.reserveHint", 7, 2, 99));
        }
        finally { Texts.Initialize(); Texts.SetLanguage(previous); }
    }

    [Fact]
    public void EveryNumberShowsItsResetValueAndBothBoundsInTheLabelCell() =>
        ReaderSettingsEditorTests.RunWithSettingsResources(() =>
        {
            Texts.Initialize();
            string previous = Texts.Language;
            try
            {
                Texts.SetLanguage("en");
                using IDisposable features = DesktopFeatureFlags.OverrideForTests(marketplace: false, localTagger: true);
                using SettingsEditor editor = new(new Config());
                var inputs = editor.SettingsFormControls().OfType<NumericUpDown>().ToArray();
                Assert.True(inputs.Length > 210, $"Expected fixed and generated fields, found {inputs.Length}.");
                output.WriteLine($"Checking {inputs.Length} numeric inputs across {Texts.Languages.Count} languages.");
                Assert.Empty(Texts.ValidateBuiltInCatalogs());
                var defaults = inputs.ToDictionary(input => input.Name!, input => input.Value!.Value);
                Assert.Equal(200m, defaults["MediaTagListHeightInput"]);
                editor.BooruTabMinWidth = 147;
                Assert.Contains(Texts.T("settings.reader.range", 147, Config.BooruTabWidthMaximum), editor.BooruTabMaxWidthHint);
                // The hint must still show the default when the current draft differs.
                editor.RecheckTimer = defaults["RecheckTimerInput"] + 1;
                editor.MinimumFreeSpaceGiB = defaults["ReserveInput"] + 1;
                List<string> failures = [];
                foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
                {
                    Texts.SetLanguage(language);
                    Assert.Equal(language, Texts.Language);
                    foreach (NumericUpDown input in inputs)
                    {
                        Border row = input.GetLogicalAncestors().OfType<Border>().First(b => b.Classes.Contains(SettingsRowFactory.DividerClass));
                        StackPanel cell = row.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains(SettingsRowFactory.LabelClass));
                        string hint = string.Join(" ", cell.Children.OfType<TextBlock>()
                            .Where(t => t.IsVisible && t.Classes.Contains("workspace-help")).Select(t => t.Text));
                        if (input.Name == "RecheckTimerInput")
                        {
                            Assert.Contains(Texts.T("settings.booruList.default", defaults[input.Name]), hint);
                            Assert.Contains(Texts.T("settings.reader.range", Texts.Number(input.Minimum), Texts.Number(input.Maximum)), hint);
                        }
                        // Preview width follows the two configured Booru widths, inside the control's hard bounds.
                        bool preview = input.Name == "BooruListPreviewWidthInput";
                        decimal[] expected = [defaults[input.Name!],
                            input.Name == "BooruTabMaxWidthInput" ? 147m :
                            preview ? defaults["BooruListMinimumWidthInput"] : input.Minimum,
                            preview ? defaults["BooruListMaximumWidthInput"] : input.Maximum];
                        // Group separators are locale-specific, including narrow non-breaking spaces.
                        string separator = Regex.Escape(Texts.Culture.NumberFormat.NumberGroupSeparator);
                        var numbers = Regex.Matches(hint, $@"-?[0-9]+(?:{separator}[0-9]{{3}})*").Select(m => m.Value).ToList();
                        if (hint.Contains('{') || expected.Any(value => !numbers.Remove(Texts.Number(value)) && !numbers.Remove(value.ToString("G29", Texts.Culture)))
                            || language == "en" && !hint.Contains("default", StringComparison.OrdinalIgnoreCase))
                            failures.Add($"{language} {input.Name} [{string.Join(", ", expected)}] {hint}");
                    }
                }
                Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
            }
            finally { Texts.SetLanguage(previous); }
        });
}
