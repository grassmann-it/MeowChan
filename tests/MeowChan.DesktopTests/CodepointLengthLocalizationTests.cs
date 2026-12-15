using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

/// <summary>
/// A bookmark note (8000) and an own tag name (128) are bounded in Unicode scalar values by the stores,
/// while the UI explains those limits in plain language without Unicode-codepoint or control-character jargon.
/// </summary>
[Collection("Localization")]
public sealed class CodepointLengthLocalizationTests : IDisposable
{
    // Load the bundled packs too: an earlier test of the collection may have left only the built-in languages.
    public CodepointLengthLocalizationTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    private static readonly string[] ForbiddenJargon =
    {
        "code points", "codepoints", "codepoint", "code point", "Unicode", "control characters", "Steuerzeichen",
        "kódových bod", "řídicích znak", "puntos de código", "caracteres de control", "carácter de control",
        "points de code", "caractères de contrôle", "caractère de contrôle", "punti di codice", "caratteri di controllo",
        "carattere di controllo", "コードポイント", "制御文字", "코드 포인트", "제어 문자", "punktów kodowych",
        "znaków sterujących", "pontos de código", "caracteres de controle", "caractere de controle",
        "кодовых точек", "кодовые точки", "управляющих символов", "码位", "控制字符"
    };

    private static readonly string[] CheckedKeys =
    {
        "bookmarks.note", "bookmarks.invalidNote", "tags.error.invalidName", "budgets.postBookmarksHint",
        "postFilter.invalidPattern", "readerGroups.nameInvalid", "ytdlp.settings.path.invalid"
    };

    [Fact]
    public void TheNoteAndTagNameLimitsKeepTheirEnforcedNumbersWithoutTechnicalJargonInEveryLanguage()
    {
        Assert.Equal(8000, PostBookmarkStore.MaximumNoteCodepoints);
        Assert.Equal(128, PrivateTagName.MaximumScalars);
        // 128 scalars of at most 4 UTF-8 bytes fit the byte bound, so the scalar count is the only one a user meets.
        Assert.True(PrivateTagName.MaximumScalars * 4 <= PrivateTagName.MaximumUtf8Bytes);
        string previous = Texts.Language;
        try
        {
            Assert.Equal(12, Texts.Languages.Count);
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                string budgetHint = Texts.T("budgets.postBookmarksHint");
                string tagError = Texts.T("tags.error.invalidName");
                string bookmarkLabel = Texts.T("bookmarks.note");
                string bookmarkError = Texts.T("bookmarks.invalidNote");

                Assert.Contains("8000", budgetHint, StringComparison.Ordinal);
                Assert.Contains("128", tagError, StringComparison.Ordinal);
                Assert.Contains("8000", NormalizeDigits(bookmarkLabel), StringComparison.Ordinal);
                Assert.Contains("8000", NormalizeDigits(bookmarkError), StringComparison.Ordinal);

                foreach (string key in CheckedKeys)
                {
                    string text = Texts.T(key);
                    Assert.All(ForbiddenJargon, jargon =>
                        Assert.DoesNotContain(jargon, text, StringComparison.OrdinalIgnoreCase));
                }
            }
        }
        finally { Texts.SetLanguage(previous); }
    }

    private static string NormalizeDigits(string text) =>
        text.Replace(",", string.Empty, StringComparison.Ordinal)
            .Replace(".", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("\u202f", string.Empty, StringComparison.Ordinal);

    [Fact]
    public void ANameOf128EmojiIsAcceptedAndOneMoreCodePointIsRefused()
    {
        string emoji = char.ConvertFromUtf32(0x1F431);
        Assert.True(PrivateTagName.TryCreate(string.Concat(Enumerable.Repeat(emoji, 128)), out _, out _));
        Assert.False(PrivateTagName.TryCreate(string.Concat(Enumerable.Repeat(emoji, 128)) + "a", out _, out _));
    }
}
