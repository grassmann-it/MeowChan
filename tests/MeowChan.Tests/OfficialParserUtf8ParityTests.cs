using System.Text;
using System.Text.Json;
using MeowChan.Boards.Base;
using MeowChan.OfficialSources.EightKun;
using MeowChan.OfficialSources.FourChan;

namespace MeowChan.Tests;

// P-054: 4chan/8kun parse a valid UTF-8 body in place and share one catalog DOM. The previous adapter decoded the
// body with Encoding.UTF8.GetString first; every case here must give the same result or the same failure type.
public sealed class OfficialParserUtf8ParityTests
{
    public static TheoryData<string, byte[]> ThreadBodies()
    {
        TheoryData<string, byte[]> data = new();
        void Add(string name, string json) => data.Add(name, Encoding.UTF8.GetBytes(json));
        Add("plain", """{"posts":[{"no":1,"time":1700000000,"sub":"S &amp; T","name":"Anon","com":"x","tim":1700000000123,"ext":".png","filename":"a","fsize":10,"w":1,"h":2},{"no":2,"com":"r"}]}""");
        Add("unicode-and-escapes", """{"posts":[{"no":1,"sub":"Grüße 🐱","com":"🐱 <br> é"}]}""");
        Add("numbers-as-strings", """{"posts":[{"no":"1","time":"1700000000","deleted":"1"}]}""");
        Add("duplicate-id", """{"posts":[{"no":1},{"no":1}]}""");
        Add("number-overflow", """{"posts":[{"no":1,"time":99999999999999999999}]}""");
        Add("fraction", """{"posts":[{"no":1,"time":1.5}]}""");
        Add("broken", """{"posts":[{"no":1,""");
        Add("not-an-object", """[1,2]""");
        Add("duplicate-property", """{"posts":[{"no":1,"no":2}]}""");
        data.Add("bom", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""{"posts":[{"no":1,"com":"b"}]}""")]);
        data.Add("double-bom", [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""{"posts":[{"no":1}]}""")]);
        // Invalid UTF-8 inside a string: the old decode produced U+FFFD; the new path must do the same.
        data.Add("invalid-utf8-in-string",
            [.. Encoding.UTF8.GetBytes("""{"posts":[{"no":1,"com":"a"""), 0xFF, 0xC3, .. Encoding.UTF8.GetBytes("b\"}]}")]);
        data.Add("invalid-utf8-outside", [.. Encoding.UTF8.GetBytes("""{"posts":[{"no":1}]}"""), 0xFF]);
        return data;
    }

    [Theory]
    [MemberData(nameof(ThreadBodies))]
    public void FourChanThreadBytesMatchTheDecodedStringPath(string name, byte[] body)
    {
        Assert.NotNull(name);
        AssertSameOutcome(() => FourChanParser.ParseThread(Encoding.UTF8.GetString(body), "g", "1"),
            () => FourChanParser.ParseThread(body, "g", "1"));
    }

    [Theory]
    [MemberData(nameof(ThreadBodies))]
    public void EightKunThreadBytesMatchTheDecodedStringPath(string name, byte[] body)
    {
        Assert.NotNull(name);
        AssertSameOutcome(() => EightKunParser.ParseThread(Encoding.UTF8.GetString(body), "b", "1"),
            () => EightKunParser.ParseThread(body, "b", "1"));
    }

    [Theory]
    [InlineData("""[{"page":1,"threads":[{"no":10,"sub":"a &amp; b","com":"c"},{"no":"11"}]},{"page":2,"threads":[{"no":12,"sticky":1},{"no":13}]}]""")]
    [InlineData("""[{"page":1,"threads":[{"no":10},{"no":10}]}]""")]
    [InlineData("""[{"page":1,"threads":[{"no":0}]}]""")]
    [InlineData("""[{"page":1}]""")]
    [InlineData("""{"page":1}""")]
    [InlineData("""[{"page":1,"threads":[{"no":10,"sub":"ä 🐱"}]}]""")]
    public void CatalogBytesMatchTheDecodedStringPath(string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        AssertSameOutcome(() => FourChanParser.ParseCatalog(json), () => FourChanParser.ParseCatalog(body));
        AssertSameOutcome(() => EightKunParser.ParseCatalog(json), () => EightKunParser.ParseCatalog(body));
    }

    [Fact]
    public void OneCatalogDocumentYieldsTheSameEntriesAndPageEvidenceAsTwoParses()
    {
        string json = """[{"page":1,"threads":[{"no":10}]},{"page":2,"threads":[{"no":12,"sticky":1},{"no":13},{"no":14}]}]""";
        DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        using JsonDocument document = FourChanParser.Document(json);
        IReadOnlyList<FourChanParser.CatalogEntry> shared = FourChanParser.ParseCatalog(document.RootElement);
        ObservedCatalogPages? sharedPages = NumberedCatalogPages.Read(document.RootElement, now, default);
        ObservedCatalogPages? separatePages = NumberedCatalogPages.Read(json, now, default);
        Assert.Equal(Project(FourChanParser.ParseCatalog(json)), Project(shared));
        Assert.NotNull(sharedPages);
        Assert.Equal(separatePages!.LastPage, sharedPages.LastPage);
        Assert.Equal(separatePages.LastPageThreads.Order(), sharedPages.LastPageThreads.Order());
    }

    [Fact]
    public void ABomPrefixedCatalogIsReadFromBytes()
    {
        byte[] body = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""[{"page":1,"threads":[{"no":5}]}]""")];
        Assert.Equal("5", Assert.Single(EightKunParser.ParseCatalog(body)).Id);
    }

    private static void AssertSameOutcome<T>(Func<T> legacy, Func<T> current)
    {
        Exception? legacyError = null, currentError = null;
        T? legacyValue = default, currentValue = default;
        try { legacyValue = legacy(); } catch (Exception error) { legacyError = error; }
        try { currentValue = current(); } catch (Exception error) { currentError = error; }
        Assert.Equal(legacyError?.GetType(), currentError?.GetType());
        if (legacyError is null) Assert.Equal(Project(legacyValue), Project(currentValue));
    }

    private static string Project<T>(T value) => JsonSerializer.Serialize(value);
}
