using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MascotLimitUnitTests
{
    [Fact]
    public void SourceEdgeUsesImagePixelsInEveryLanguage() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string original = Texts.Language;
        Texts.Initialize();
        try
        {
            using SettingsEditor editor = new(new Config()) { IsAvailable = true };
            Assert.True(editor.RevealSetting(nameof(Config.MascotSourceEdgePx)));
            NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                control => AutomationProperties.GetAutomationId(control) == "MascotSourceEdgePxInput");
            Assert.Equal((128m, 4096m, (decimal?)1024m), (input.Minimum, input.Maximum, input.Value));
            foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
            {
                Texts.SetLanguage(language);
                Assert.Equal(language, Texts.Language);
                string title = Assert.IsType<string>(Texts.Own("budgets.mascotSourceEdgePx"));
                string hint = Assert.IsType<string>(Texts.Own("budgets.mascotSourceEdgePxHint"));
                Assert.DoesNotContain("DIP", title + hint);
                Assert.Equal(title, AutomationProperties.GetName(input));
                string pixels = language is "ja" or "ko" or "zh-Hans" ? Texts.T("settings.unitPixels") : "px";
                Assert.Contains(pixels, hint);
                foreach (string placeholder in new[] { "{0}", "{1}", "{2}" }) Assert.Contains(placeholder, hint);
                string range = Texts.T("settings.booruList.default", Texts.Number(1024) + " px") + " · "
                    + Texts.T("settings.reader.range", "128 px", Texts.Number(4096) + " px");
                Assert.Equal(Texts.T("settings.unitPixels") + ". " + Texts.T("budgets.mascotSourceEdgePxHint", 1024, 128, 4096)
                    + Environment.NewLine + range,
                    AutomationProperties.GetHelpText(input));
            }
        }
        finally { Texts.SetLanguage(original); }
    });
}
