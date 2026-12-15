using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

public sealed class ThemeFontValidatorTests
{
    internal const string Regular = "fonts/NotoSans-Regular.ttf";
    internal const string Bold = "fonts/NotoSans-Bold.ttf";
    internal const string Document = """
        {"format":"meowchan-theme","version":2,"tokens":1,
         "meta":{"id":"example.paper","name":"Paper","version":"2.0.0","license":"CC0-1.0"},
         "base":"Dark",
         "type":{"ui":{"source":"bundled","family":"Noto Sans","asset":"pack:fonts/NotoSans-Regular.ttf","license":"OFL-1.1",
                       "faces":[{"asset":"pack:fonts/NotoSans-Bold.ttf","license":"fonts/OFL.txt"}]},
                 "reading":{"source":"bundled","family":"Noto Sans","asset":"pack:fonts/NotoSans-Regular.ttf","license":"OFL-1.1"},
                 "mono":{"source":"bundled","family":"Noto Sans","asset":"pack:fonts/NotoSans-Regular.ttf","license":"OFL-1.1"}}}
        """;

    [Fact]
    public async Task PackRoundTripKeepsEveryFontAndItsLicense()
    {
        ThemePack original = await ReadPack(Zip());
        ThemeTokenDocument document = original.Theme.Document!;
        Assert.True(original.HasReferencedAssets);
        ThemeFontReference ui = document.Variants[ThemeTokenTheme.Dark].Typography!.Ui!;
        Assert.Equal("OFL-1.1", ui.License);
        Assert.Equal(new ThemeFontFace("pack:" + Bold, "fonts/OFL.txt"), Assert.Single(ui.Faces!));
        byte[] exported = ThemePackArchive.Serialize(document, original.Files, ThemePackageLimits.Default, CancellationToken.None);
        ThemePack reopened = await ReadPack(exported);
        foreach (string name in new[] { Regular, Bold, "fonts/OFL.txt" })
            Assert.Equal(original.Files[name], reopened.Files[name]);
        Assert.Equal(ThemeTokenDocumentFile.SerializeV2(document), ThemeTokenDocumentFile.SerializeV2(reopened.Theme.Document!));
    }

    [Fact]
    public async Task InvalidDeclarationsAndUnlicensedFilesAreRejectedBeforeNativeLoading()
    {
        string missingLicense = Document.Replace("\"license\":\"OFL-1.1\",", "", StringComparison.Ordinal);
        await Reject(Zip(missingLicense), ThemeTokenDiagnosticCode.FontLicense);
        await Reject(Zip(Document.Replace("OFL-1.1", "Invented-License-9.9", StringComparison.Ordinal)), ThemeTokenDiagnosticCode.FontLicense);
        await Reject(Zip(Document.Replace("fonts/OFL.txt", "fonts/Missing.txt", StringComparison.Ordinal)), ThemeTokenDiagnosticCode.FontLicense);
        await Reject(Zip(Document.Replace("Noto Sans", "Segoe UI Variable Text", StringComparison.Ordinal)), ThemeTokenDiagnosticCode.FontFamily);
        await Reject(Zip(Document.Replace("Noto Sans", "Another Sans", StringComparison.Ordinal)), ThemeTokenDiagnosticCode.FontFamily);
        await Reject(Zip(Document.Replace("pack:fonts/NotoSans-Regular.ttf", "pack:other/NotoSans-Regular.ttf",
            StringComparison.Ordinal)), ThemeTokenDiagnosticCode.FontFormat);
        await Reject(Zip(extra: zip => Add(zip, "fonts/Undeclared.ttf", Font(Regular))), ThemeTokenDiagnosticCode.FontLicense);
    }

    [Theory]
    [InlineData("Microsoft JhengHei")]
    [InlineData("Apple SD Gothic Neo")]
    public async Task OSFallbackFamiliesCannotBeBundledUnderAValidLicense(string family)
    {
        string manifest = Document.Replace("Noto Sans", family, StringComparison.Ordinal);
        // The layout must resolve every reference. Invalid font bytes make the order of the checks observable.
        ThemeFileException error = await Assert.ThrowsAsync<ThemeFileException>(() => ReadPack(Zip(manifest, regular: [0])));
        Assert.Equal(ThemeFileError.Invalid, error.Reason);
        ThemeTokenDiagnostic diagnostic = Assert.IsType<ThemeTokenDiagnostic>(error.Diagnostic);
        Assert.Equal(ThemeTokenDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("type.ui", diagnostic.TokenPath);
        Assert.Equal(ThemeTokenDiagnosticCode.FontFamily, diagnostic.Code);
    }

    [Fact]
    public async Task OnlyTheMatchingSfntEnvelopeReachesThePlatform()
    {
        byte[] regular = Font(Regular);
        ThemeFontValidator.ValidateSfnt(regular, Regular, "Noto Sans", "type.ui");
        Assert.Equal(ThemeTokenDiagnosticCode.FontFormat, Assert.Throws<ThemeFileException>(() =>
            ThemeFontValidator.ValidateSfnt(regular, "fonts/renamed.otf", "Noto Sans", "type.ui")).Diagnostic!.Code);

        byte[] truncated = regular[..32];
        byte[] invalidDirectory = (byte[])regular.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(invalidDirectory.AsSpan(20), uint.MaxValue);
        byte[] overlap = (byte[])regular.Clone();
        overlap.AsSpan(20, 4).CopyTo(overlap.AsSpan(36, 4));
        byte[] noNameTable = (byte[])regular.Clone();
        int count = BinaryPrimitives.ReadUInt16BigEndian(noNameTable.AsSpan(4));
        for (int i = 12; i < 12 + count * 16; i += 16)
            if (noNameTable.AsSpan(i, 4).SequenceEqual("name"u8)) "zzzz"u8.CopyTo(noNameTable.AsSpan(i, 4));
        foreach (byte[] bytes in new[] { truncated, invalidDirectory, overlap, noNameTable })
            await Reject(Zip(regular: bytes), ThemeTokenDiagnosticCode.FontFormat);
    }

    [Fact]
    public async Task StoredProfileFontsCanFallBackAndArchiveStillEnforcesItsExistingLimits()
    {
        // Keep a historic single font declaration without an individual license in a saved profile.
        const string historic = """
            {"format":"meowchan-theme","version":2,"tokens":1,
             "meta":{"id":"example.paper","name":"Paper","version":"2.0.0","license":"CC0-1.0"},
             "base":"Dark",
             "type":{"ui":{"source":"bundled","family":"Noto Sans","asset":"pack:typography/NotoSans-Regular.ttf"}}}
            """;
        Assert.True(ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(historic), savedTheme: true).Success);
        Assert.False(ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(historic)).Success);
        Assert.Null(ThemeTokenResolver.Resolve(ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(historic), savedTheme: true).Document,
            ThemeTokenTheme.Dark).Tokens!.Typography.UiFamilyHead);

        using var source = new MemoryStream(Zip());
        ThemeFileException rejected = await Assert.ThrowsAsync<ThemeFileException>(() =>
            ThemePackArchive.ReadAsync(source, "paper.meowpack", ThemePackageLimits.Default with { FontFileKiB = 128 }));
        Assert.Equal(ThemeFileError.TooLarge, rejected.Reason);
    }

    internal static async Task<ThemePack> ReadPack(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        return await ThemePackArchive.ReadAsync(input, "paper.meowpack", ThemePackageLimits.Default);
    }

    internal static byte[] Zip(string document = Document, byte[]? regular = null, bool includeRegular = true, Action<ZipArchive>? extra = null) =>
        ThemePackArchiveTests.Zip(document, zip =>
        {
            if (includeRegular) Add(zip, Regular, regular ?? Font(Regular));
            Add(zip, Bold, Font(Bold));
            Add(zip, "fonts/OFL.txt", "SIL Open Font License 1.1"u8.ToArray());
            extra?.Invoke(zip);
        });

    private static void Add(ZipArchive zip, string name, byte[] bytes)
    {
        using Stream output = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
        output.Write(bytes);
    }

    private static async Task Reject(byte[] bytes, ThemeTokenDiagnosticCode code)
    {
        ThemeFileException error = await Assert.ThrowsAsync<ThemeFileException>(() => ReadPack(bytes));
        Assert.Equal(code, error.Diagnostic?.Code);
    }

    private static byte[] Font(string relative, [CallerFilePath] string source = "") =>
        File.ReadAllBytes(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../Assets/Fonts", Path.GetFileName(relative))));
}
