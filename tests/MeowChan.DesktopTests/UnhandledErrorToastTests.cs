using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

// r15-f-g7: the unexpected-error toast shows the localized cause only, never the exception's own (English, path-bearing) message.
[Collection("Localization")]
public sealed class UnhandledErrorToastTests : IDisposable
{
    private readonly string _language = Texts.Language;
    public UnhandledErrorToastTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage(_language); }

    public static TheoryData<string> Languages => new() { "en", "de", "es", "fr", "ru", "zh-Hans", "ja", "ko", "pt-BR", "cs", "it", "pl" };

    [Theory]
    [MemberData(nameof(Languages))]
    public void TheToastCarriesTheLocalizedCauseAndNeverTheRawMessage(string language)
    {
        Texts.SetLanguage(language);
        (Exception Error, string Key, string Secret)[] cases =
        {
            (new InvalidOperationException("raw secret /home/tom/private.db"), "error.cause.other", "/home/tom/private.db"),
            (new IOException("C:\\secret\\file.bin"), "error.cause.io", "C:\\secret\\file.bin"),
            (new UnauthorizedAccessException("/etc/shadow"), "error.cause.access", "/etc/shadow")
        };
        foreach (var (error, key, secret) in cases)
        {
            string text = MainWindow.FormatUnexpectedErrorMessage(error);
            Assert.Equal(Texts.T("error.unexpected.summary", UserFacingError.Describe(error)), text);
            Assert.Contains(Texts.T(key), text);
            Assert.DoesNotContain(secret, text);
            Assert.DoesNotContain("raw secret", text);
            Assert.DoesNotContain(error.Message, text);
            // The cause is included exactly once: no repeated sentence.
            Assert.Equal(text.IndexOf(Texts.T(key), StringComparison.Ordinal), text.LastIndexOf(Texts.T(key), StringComparison.Ordinal));
        }
        if (language != "en") Assert.NotEqual(BuiltInCatalog.English["error.unexpected.summary"], Texts.T("error.unexpected.summary", "{0}"));
    }

    [Fact]
    public void TheSourceNeverReadsTheExceptionMessageAndDoesNotLogTwice()
    {
        string directory = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(directory, "MeowChan.csproj"))) directory = Path.GetDirectoryName(directory)!;
        string source = File.ReadAllText(Path.Combine(directory, "Desktop", "Shell", "MainWindow.UnhandledErrors.cs"));
        Assert.DoesNotContain("error.Message", source);
        Assert.Contains("UserFacingError.Describe(", source);
        Assert.DoesNotContain("UserFacingError.Report(", source);
    }
}
