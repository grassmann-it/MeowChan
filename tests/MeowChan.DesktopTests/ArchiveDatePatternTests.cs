using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

// The date field shows its pattern in the user's language; the accepted input stays ISO yyyy-MM-dd.
[Collection("Localization")]
public sealed class ArchiveDatePatternTests
{
    [Theory]
    [InlineData("en", "YYYY-MM-DD")]
    [InlineData("de", "JJJJ-MM-TT")]
    [InlineData("es", "AAAA-MM-DD")]
    [InlineData("fr", "AAAA-MM-JJ")]
    [InlineData("ru", "ГГГГ-ММ-ДД")]
    public void PatternAndTheTextsThatNameItFollowTheLanguage(string language, string pattern) => BooruComponentDispatcher.Run(() =>
    {
        string before = Texts.Language;
        try
        {
            Texts.Initialize(); // the bundled packs; without it the result depends on which test ran first
            Texts.SetLanguage(language);
            Assert.Equal(pattern, Texts.T("archive.datePattern"));
            ArchiveDateEditor editor = new();
            const string label = "Date";
            editor.SetLabel(label);
            Grid panel = Assert.IsType<Grid>(editor.Content);
            TextBox input = Assert.Single(panel.Children.OfType<TextBox>());
            Assert.Equal(pattern, input.PlaceholderText);
            Assert.Equal($"{label} ({pattern})", AutomationProperties.GetName(input));
            Assert.Equal($"{label} · {pattern}", ToolTip.GetTip(input));

            editor.RawText = "2026-12-08";
            Assert.Equal<DateOnly?>(new DateOnly(2026, 12, 8), editor.ParseRaw());
            editor.RawText = "x";
            string error = Assert.Throws<FormatException>(() => editor.ParseRaw()).Message;
            Assert.Equal(Texts.T("archive.invalidDate", "x"), error);
            Assert.Contains(pattern, error);
            if (language != "en") Assert.DoesNotContain("YYYY-MM-DD", error);
        }
        finally { Texts.SetLanguage(before); }
    });
}
