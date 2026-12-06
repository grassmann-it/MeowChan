using System.Globalization;
using System.Text;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DroppedLinkFilesTests
{
    private const string ThreadUrl = "https://boards.4chan.org/g/thread/1234";
    private const string SecondThreadUrl = "https://8kun.top/tech/res/5678.html";

    [Fact]
    public async Task UrlShortcutFileExtractsUrlAndAdmitsIdenticallyToTypedText()
    {
        using TempDirectory folder = new();
        string file = Path.Combine(folder.Path, "thread.url");
        File.WriteAllText(file, "[InternetShortcut]\r\nURL=" + ThreadUrl + "\r\n", Encoding.UTF8);

        Assert.True(DroppedLinkFiles.AreAllLinkFileCandidates([file]));
        DroppedLinkFileResult result = DroppedLinkFiles.ReadAll([file], Config.DroppedLinkFileMaxKiBDefault * 1024L);

        Assert.Equal(DroppedLinkFileStatus.Links, result.Status);
        Assert.Equal(ThreadUrl, result.Text);

        var fromFile = new List<string>();
        var fromPaste = new List<string>();
        await AddInput.SubmitAsync(result.Text, () => throw new InvalidOperationException("clipboard read"),
            entry => { fromFile.Add(entry); return Task.CompletedTask; });
        await AddInput.SubmitAsync(ThreadUrl, () => throw new InvalidOperationException("clipboard read"),
            entry => { fromPaste.Add(entry); return Task.CompletedTask; });

        Assert.Equal(fromPaste, fromFile);
        Assert.Equal(new[] { ThreadUrl }, fromFile);
    }

    [Fact]
    public void XmlWeblocExtractsUrlAndRejectsDoctypeForXxeProtection()
    {
        using TempDirectory folder = new();
        string validFile = Path.Combine(folder.Path, "valid.webloc");
        File.WriteAllText(validFile, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0">
            <dict>
                <key>URL</key>
                <string>{ThreadUrl}</string>
            </dict>
            </plist>
            """, Encoding.UTF8);

        DroppedLinkFileResult valid = DroppedLinkFiles.ReadAll([validFile], Config.DroppedLinkFileMaxKiBDefault * 1024L);
        Assert.Equal(DroppedLinkFileStatus.Links, valid.Status);
        Assert.Equal(ThreadUrl, valid.Text);

        string macFile = Path.Combine(folder.Path, "mac.webloc");
        File.WriteAllText(macFile, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>URL</key>
                <string>{ThreadUrl}</string>
            </dict>
            </plist>
            """, Encoding.UTF8);

        DroppedLinkFileResult mac = DroppedLinkFiles.ReadAll([macFile], Config.DroppedLinkFileMaxKiBDefault * 1024L);
        Assert.Equal(DroppedLinkFileStatus.Links, mac.Status);
        Assert.Equal(ThreadUrl, mac.Text);

        string xxeFile = Path.Combine(folder.Path, "xxe.webloc");
        string probeTarget = Path.Combine(folder.Path, "secret.txt");
        File.WriteAllText(probeTarget, "secret");
        string probeUri = new Uri(probeTarget).AbsoluteUri;
        File.WriteAllText(xxeFile, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist [
                <!ENTITY xxe SYSTEM "{probeUri}">
            ]>
            <plist version="1.0">
            <dict>
                <key>URL</key>
                <string>&xxe;</string>
            </dict>
            </plist>
            """, Encoding.UTF8);

        DroppedLinkFileResult xxe = DroppedLinkFiles.ReadAll([xxeFile], Config.DroppedLinkFileMaxKiBDefault * 1024L);
        Assert.Equal(DroppedLinkFileStatus.Empty, xxe.Status);
        Assert.Null(xxe.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BinaryPlistWeblocExtractsAsciiAndUtf16UrlSafely(bool utf16Value)
    {
        using TempDirectory folder = new();
        string file = Path.Combine(folder.Path, "binary.webloc");
        byte[] payload = BuildBinaryPlistWebloc("URL", ThreadUrl, utf16Value);
        File.WriteAllBytes(file, payload);

        DroppedLinkFileResult result = DroppedLinkFiles.ReadAll([file], Config.DroppedLinkFileMaxKiBDefault * 1024L);
        Assert.Equal(DroppedLinkFileStatus.Links, result.Status);
        Assert.Equal(ThreadUrl, result.Text);
    }

    [Fact]
    public void CorruptBinaryPlistReturnsEmptyWithoutThrowing()
    {
        using TempDirectory folder = new();
        string file = Path.Combine(folder.Path, "corrupt.webloc");
        byte[] bad = [.. "bplist00"u8, 0xDF, 0x10, 0xFF, .. new byte[32]];
        File.WriteAllBytes(file, bad);

        DroppedLinkFileResult result = DroppedLinkFiles.ReadAll([file], Config.DroppedLinkFileMaxKiBDefault * 1024L);
        Assert.Equal(DroppedLinkFileStatus.Empty, result.Status);
        Assert.Null(result.Text);
    }

    [Fact]
    public void DesktopEntryExtractsLinkAndIgnoresApplicationWithoutUrl()
    {
        using TempDirectory folder = new();
        string linkFile = Path.Combine(folder.Path, "thread.desktop");
        File.WriteAllText(linkFile, $"[Desktop Entry]\nType=Link\nName=Thread\nURL={ThreadUrl}\n", Encoding.UTF8);

        DroppedLinkFileResult link = DroppedLinkFiles.ReadAll([linkFile], Config.DroppedLinkFileMaxKiBDefault * 1024L);
        Assert.Equal(DroppedLinkFileStatus.Links, link.Status);
        Assert.Equal(ThreadUrl, link.Text);

        string appFile = Path.Combine(folder.Path, "app.desktop");
        File.WriteAllText(appFile, "[Desktop Entry]\nType=Application\nName=App\nExec=/usr/bin/true\n", Encoding.UTF8);

        DroppedLinkFileResult app = DroppedLinkFiles.ReadAll([appFile], Config.DroppedLinkFileMaxKiBDefault * 1024L);
        Assert.Equal(DroppedLinkFileStatus.Empty, app.Status);
        Assert.Null(app.Text);
    }

    [Fact]
    public async Task TextFileSkipsCommentsAndBlankLinesAndAdmitsAllUrls()
    {
        using TempDirectory folder = new();
        string txtFile = Path.Combine(folder.Path, "links.txt");
        File.WriteAllText(txtFile, $"# Saved threads\n\n  {ThreadUrl}  \r\n  # second\n{SecondThreadUrl}\n\n", Encoding.UTF8);

        DroppedLinkFileResult result = DroppedLinkFiles.ReadAll([txtFile], Config.DroppedLinkFileMaxKiBDefault * 1024L);
        Assert.Equal(DroppedLinkFileStatus.Links, result.Status);

        var admitted = new List<string>();
        await AddInput.SubmitAsync(result.Text, () => throw new InvalidOperationException("clipboard read"),
            entry => { admitted.Add(entry); return Task.CompletedTask; });
        Assert.Equal(new[] { ThreadUrl, SecondThreadUrl }, admitted);
    }

    [Fact]
    public void MixedDropsAndDirectoriesStayWithMediaImport()
    {
        Assert.False(DroppedLinkFiles.AreAllLinkFileCandidates([]));
        Assert.False(DroppedLinkFiles.AreAllLinkFileCandidates(["/tmp/a.url", "/tmp/photo.png"]));
        Assert.False(DroppedLinkFiles.AreAllLinkFileCandidates(["/tmp/links.txt/"]));
        Assert.True(DroppedLinkFiles.AreAllLinkFileCandidates(["/definitely/missing/a.URL", "/definitely/missing/b.Webloc"]));

        using TempDirectory folder = new();
        string dirNamedTxt = Path.Combine(folder.Path, "links.txt");
        Directory.CreateDirectory(dirNamedTxt);

        DroppedLinkFileResult dirResult = DroppedLinkFiles.ReadAll([dirNamedTxt], Config.DroppedLinkFileMaxKiBDefault * 1024L);
        Assert.Equal(DroppedLinkFileStatus.FallbackToImport, dirResult.Status);
    }

    [Fact]
    public void OversizedFileIsRejectedAtLimitAndMissingFileIsUnreadable()
    {
        using TempDirectory folder = new();
        const long maxBytes = 64;
        string bigFile = Path.Combine(folder.Path, "big.txt");
        File.WriteAllBytes(bigFile, new byte[maxBytes + 1]);

        DroppedLinkFileResult tooLarge = DroppedLinkFiles.ReadAll([bigFile], maxBytes);
        Assert.Equal(DroppedLinkFileStatus.TooLarge, tooLarge.Status);

        string missingFile = Path.Combine(folder.Path, "missing.url");
        DroppedLinkFileResult missing = DroppedLinkFiles.ReadAll([missingFile], maxBytes);
        Assert.Equal(DroppedLinkFileStatus.Unreadable, missing.Status);
    }

    [Fact]
    public void ConfigLimitHasExpectedBoundsValidationClampingCloningAndExport()
    {
        Assert.Equal((256, 4, 4096), (Config.DroppedLinkFileMaxKiBDefault, Config.DroppedLinkFileMaxKiBMinimum, Config.DroppedLinkFileMaxKiBMaximum));

        Config source = new() { DownloadPath = Path.GetTempPath(), DroppedLinkFileMaxKiB = 512 };
        Assert.Equal(512 * 1024L, source.DroppedLinkFileMaxBytes);
        source.Validate();

        Config clone = source.Clone();
        Config copy = new();
        copy.CopyFrom(source);
        Config settingsCopy = new();
        settingsCopy.CopySettingsFieldsFrom(source);
        Config exported = JsonSerializer.Deserialize(SettingsTransfer.Export(source).ToJsonString(), ConfigJsonContext.Default.Config)!;
        foreach (Config candidate in new[] { clone, copy, settingsCopy, exported })
            Assert.Equal(512, candidate.DroppedLinkFileMaxKiB);

        source.DroppedLinkFileMaxKiB = 3;
        Assert.Equal(nameof(Config.DroppedLinkFileMaxKiB), Assert.Throws<ArgumentOutOfRangeException>(source.Validate).ParamName);
        source.DroppedLinkFileMaxKiB = 4097;
        Assert.Equal(nameof(Config.DroppedLinkFileMaxKiB), Assert.Throws<ArgumentOutOfRangeException>(source.Validate).ParamName);

        Config low = JsonSerializer.Deserialize("""{"DroppedLinkFileMaxKiB":1}""", ConfigJsonContext.Default.Config)!;
        Config high = JsonSerializer.Deserialize("""{"DroppedLinkFileMaxKiB":99999}""", ConfigJsonContext.Default.Config)!;
        Assert.Equal(4, low.DroppedLinkFileMaxKiB);
        Assert.Equal(4096, high.DroppedLinkFileMaxKiB);

        IReadOnlyList<string> aliases = SettingsSearchAliases.For(nameof(Config.DroppedLinkFileMaxKiB), "settings.worker-budgets");
        Assert.Contains(aliases, text => text.Contains("webloc", StringComparison.Ordinal) && text.Contains("linkdatei", StringComparison.Ordinal));
    }

    [Fact]
    public void LocalizationKeysExistInBuiltInCatalogsAndAllTenLanguagePacks()
    {
        Texts.Initialize();
        Assert.Empty(Texts.ValidateBuiltInCatalogs());

        string[] keys =
        [
            "budgets.droppedLinkFileMaxKiB",
            "budgets.droppedLinkFileMaxKiBHint",
            "drop.linkFile.title",
            "drop.linkFile.tooLarge",
            "drop.linkFile.empty",
            "drop.linkFile.unreadable"
        ];

        foreach (string key in keys)
        {
            string en = BuiltInCatalog.English[key];
            string de = BuiltInCatalog.German[key];
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.False(string.IsNullOrWhiteSpace(de), key);
            Assert.NotEqual(en, de);
        }

        string[] packs = Texts.BundledPackCodes().ToArray();
        Assert.Equal(10, packs.Length);
        foreach (string code in packs)
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement strings = document.RootElement.GetProperty("strings");
            foreach (string key in keys)
            {
                string value = strings.GetProperty(key).GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(value), code + "/" + key);
                Assert.NotEqual(BuiltInCatalog.English[key], value);
            }

            string hint = string.Format(CultureInfo.InvariantCulture,
                strings.GetProperty("budgets.droppedLinkFileMaxKiBHint").GetString()!, 256, 4, 4096);
            Assert.Contains("256", hint);
            Assert.Contains("4", hint);
            Assert.Contains("4096", hint);

            string tooLarge = string.Format(CultureInfo.InvariantCulture,
                strings.GetProperty("drop.linkFile.tooLarge").GetString()!, "256 KiB", strings.GetProperty("budgets.droppedLinkFileMaxKiB").GetString()!);
            Assert.Contains("256 KiB", tooLarge);
        }
    }

    private static byte[] BuildBinaryPlistWebloc(string key, string value, bool utf16Value)
    {
        byte[] keyObj = EncodeBinaryPlistAscii(key);
        byte[] valObj = utf16Value ? EncodeBinaryPlistUtf16Be(value) : EncodeBinaryPlistAscii(value);
        byte[] dictObj = [0xD1, 0x01, 0x02];

        const int headerSize = 8;
        int offset0 = headerSize;
        int offset1 = offset0 + dictObj.Length;
        int offset2 = offset1 + keyObj.Length;
        int offsetTableOffset = offset2 + valObj.Length;

        var ms = new MemoryStream();
        ms.Write("bplist00"u8);
        ms.Write(dictObj);
        ms.Write(keyObj);
        ms.Write(valObj);
        ms.Write(new byte[] { (byte)offset0, (byte)offset1, (byte)offset2 });

        byte[] trailer = new byte[32];
        trailer[6] = 1; // offsetIntSize
        trailer[7] = 1; // objectRefSize
        WriteBigEndianUInt64(trailer.AsSpan(8, 8), 3); // numObjects
        WriteBigEndianUInt64(trailer.AsSpan(16, 8), 0); // topObject
        WriteBigEndianUInt64(trailer.AsSpan(24, 8), (ulong)offsetTableOffset);
        ms.Write(trailer);
        return ms.ToArray();
    }

    private static byte[] EncodeBinaryPlistAscii(string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        return EncodeBinaryPlistObject(0x50, bytes.Length, bytes);
    }

    private static byte[] EncodeBinaryPlistUtf16Be(string text)
    {
        byte[] bytes = Encoding.BigEndianUnicode.GetBytes(text);
        return EncodeBinaryPlistObject(0x60, text.Length, bytes);
    }

    private static byte[] EncodeBinaryPlistObject(byte typeNibble, int count, byte[] payload)
    {
        if (count < 15)
            return [(byte)(typeNibble | count), .. payload];
        if (count <= byte.MaxValue)
            return [(byte)(typeNibble | 0x0F), 0x10, (byte)count, .. payload];
        return [(byte)(typeNibble | 0x0F), 0x11, (byte)(count >> 8), (byte)count, .. payload];
    }

    private static void WriteBigEndianUInt64(Span<byte> destination, ulong value)
    {
        for (int i = 7; i >= 0; i--)
        {
            destination[i] = (byte)(value & 0xFF);
            value >>= 8;
        }
    }
}
