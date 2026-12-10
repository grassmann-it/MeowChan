using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DialogErrorTextTests
{
    [Theory]
    [InlineData("disposed", "dialog.error.sessionEnding")]
    [InlineData("json", "dialog.error.invalidData")]
    [InlineData("data", "dialog.error.invalidData")]
    [InlineData("io", "dialog.error.fileAccess")]
    [InlineData("access", "dialog.error.fileAccess")]
    [InlineData("busy", "queue.error.busy")]
    [InlineData("unknown", "dialog.error.retry")]
    public void SummaryUsesLocalizedReasonAndKeepsDiagnosticVerbatim(string kind, string reasonKey)
    {
        const string raw = "ResolveReaderGroupMembersAsync {0}\r\n/fixture/файл.json";
        const string operation = "media.rating.error.load";
        Exception exception = kind switch
        {
            "disposed" => new ObjectDisposedException("DesktopSessionHost", raw),
            "json" => new JsonException(raw),
            "data" => new InvalidDataException(raw),
            "io" => new IOException(raw),
            "access" => new UnauthorizedAccessException(raw),
            "busy" => new DesktopSessionBusyException(raw),
            _ => new InvalidOperationException(raw)
        };
        DialogErrorText failure = DialogErrorText.FromException(operation, exception);
        Assert.Equal(reasonKey, failure.ReasonKey);
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            string[] languages = ["en", "de", .. Texts.BundledPackCodes()];
            foreach (string language in languages)
            {
                Texts.SetLanguage(language);
                Assert.Equal(language, Texts.Language);
                Assert.NotNull(Texts.Own(reasonKey));
                string summary = failure.Render();
                Assert.Equal(Texts.T(operation) + " " + Texts.T(reasonKey), summary);
                Assert.DoesNotContain(exception.GetType().Name, summary);
                Assert.DoesNotContain("DesktopSessionHost", summary);
                Assert.DoesNotContain("ResolveReaderGroupMembersAsync", summary);
                Assert.Equal(exception.GetType().Name + ": " + exception.Message, failure.Details);
                Assert.Contains(raw, failure.Details);
            }
        }
        finally { Texts.SetLanguage(previous); }
    }
}
