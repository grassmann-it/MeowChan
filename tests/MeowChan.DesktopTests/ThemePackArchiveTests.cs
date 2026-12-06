using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

public sealed class ThemePackArchiveTests
{
    private static readonly ThemePackageLimits Default = ThemePackageLimits.Default;
    private static readonly byte[] Manifest = """{"format":"meowchan-theme-pack","version":1}"""u8.ToArray();
    private const string Document = """
        {"format":"meowchan-theme","version":2,"tokens":1,
         "meta":{"id":"example.paper","name":"Paper","version":"2.0.0","author":"Example","license":"CC0-1.0"},
         "variants":{"Dark":{"shape":{"scale":0}},"Light":{"density":{"preset":"compact"}}},
         "assets":{"icons":"builtin:feather","mascot":"builtin:mila"}}
        """;

    [Theory]
    [InlineData("../out.png")]
    [InlineData("icons/../../out.png")]
    [InlineData("/absolute.png")]
    [InlineData("C:/absolute.png")]
    [InlineData("icons\\out.png")]
    [InlineData("icons/out.png:other")]
    [InlineData("icons/NUL.png")]
    [InlineData("icons./out.png")]
    [InlineData("icons/out.png.")]
    [InlineData("icon.svg")]
    [InlineData("script.cs")]
    [InlineData("inner.meowpack")]
    public async Task UnsafeNamesAndFileTypesAreRejected(string name) =>
        await Reject(Zip(Document, entry => Add(entry, name, [1])));

    [Fact]
    public async Task LinksAndNonregularEntriesAreRejected()
    {
        foreach (int attributes in new[] { unchecked((int)0xa1ff0000), 0x400, 0x10000000 })
            await Reject(Zip(Document, zip => Add(zip, "mascots/link.png", "theme.json"u8.ToArray()).ExternalAttributes = attributes));
    }

    [Fact]
    public async Task DuplicateAndAmbiguousPathsAreRejected()
    {
        foreach ((string one, string two) in new[]
        {
            ("icons/one.png", "icons/one.png"), ("icons/one.png", "icons/One.png"),
            ("Icons/one.png", "icons/two.png"), ("data.json", "data.json/entry.txt")
        })
            await Reject(Zip(Document, zip => { Add(zip, one, [1]); Add(zip, two, [2]); }));
    }

    [Fact]
    public async Task UnsupportedExtensionInvalidMetadataAndMissingReferencesAreRejected()
    {
        await Reject(Zip(Document), path: "theme.json");
        await Reject(Zip(Document.Replace("\"license\":\"CC0-1.0\"", "\"license\":\" \"", StringComparison.Ordinal)));
        await Reject(Zip(Document.Replace("builtin:mila", "pack:mascots/missing", StringComparison.Ordinal)));
        await Reject(Zip(Document, manifest: """{"format":"meowchan-theme-pack","version":1,"version":1}"""u8.ToArray()));
        await Reject(Zip(Document, manifest: """{"format":"meowchan-theme-pack","version":2}"""u8.ToArray()),
            ThemeFileError.UnsupportedVersion);
        await Reject(Zip(Document.Replace("\"version\":2", "\"version\":3", StringComparison.Ordinal)), ThemeFileError.UnsupportedVersion);
    }

    [Fact]
    public async Task ExcessiveRatioAndTruncatedOrCorruptPayloadsAreRejected()
    {
        byte[] repetitive = new byte[128 * 1024];
        byte[] compressed = Zip(Document, zip => Add(zip, "notes.txt", repetitive, CompressionLevel.Optimal));
        using (var source = new MemoryStream(compressed))
        using (var reader = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true))
        {
            ZipArchiveEntry entry = reader.GetEntry("notes.txt")!;
            Assert.True(entry.Length > 20 * entry.CompressedLength);
        }
        await Reject(compressed);

        byte[] normal = Zip(Document, zip => Add(zip, "image.png", [1, 2, 255, 17, 26]));
        await Reject(normal[..^1]);
        // Change stored data while leaving both headers intact.
        int contents = normal.AsSpan().IndexOf(new byte[] { 1, 2, 255, 17, 26 });
        Assert.True(contents >= 0);
        normal[contents] ^= 0x10;
        await Reject(normal);
    }

    [Fact]
    public async Task StoredAndCompressedLimitsAreAppliedBeforePayloadAllocation()
    {
        ThemePackageLimits limits = Default with { ManifestKiB = 16, PackMiB = 2, FontsMiB = 1, FontFileKiB = 512, FontFiles = 2 };
        Assert.NotNull(await Read(Zip(Document.PadRight(16 * 1024)), limits));
        await Reject(Zip(Document.PadRight(16 * 1024 + 1)), ThemeFileError.TooLarge, limits: limits);
        await Reject(Zip(Document, zip => Add(zip, "font.ttf", new byte[512 * 1024 + 1])), ThemeFileError.TooLarge, limits: limits);
        await Reject(Zip(Document, zip =>
        {
            Add(zip, "a.ttf", [1]);
            Add(zip, "b.otf", [1]);
            Add(zip, "c.TTF", [1]);
        }), ThemeFileError.TooLarge, limits: limits);
        await Reject(Zip(Document, zip =>
        {
            Add(zip, "a.ttf", new byte[512 * 1024]);
            Add(zip, "b.otf", new byte[512 * 1024]);
        }), ThemeFileError.TooLarge, limits: limits with { FontsMiB = 1, FontFileKiB = 600, FontFiles = 3, PackMiB = 1 });
        await Reject(Zip(Document, zip =>
        {
            Add(zip, "a.ttf", new byte[512 * 1024]);
            Add(zip, "b.otf", new byte[513 * 1024]);
        }), ThemeFileError.TooLarge, limits: limits with { FontFileKiB = 600 });
        await Reject(Zip(Document, zip => Add(zip, "image.png", new byte[2 * 1024 * 1024])), ThemeFileError.TooLarge, limits: limits);
        await Reject(new byte[3 * 1024 * 1024 + 1], ThemeFileError.TooLarge, limits: limits);
        await Reject(Zip(Document, zip => Add(zip, new string('a', 197) + ".png", [1])), limits: limits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArchiveRoundTripPreservesResolvedVariantsLicensesAndBytes(bool streamingZip)
    {
        byte[] asset = new byte[4096];
        new Random(33).NextBytes(asset);
        const string image = "mascots/paper/light.png";
        byte[] original = Zip(Document.Replace("builtin:mila", "pack:mascots/paper", StringComparison.Ordinal),
            zip =>
            {
                Add(zip, "mascots/", []);
                Add(zip, image, asset, CompressionLevel.Optimal);
                Add(zip, "LICENSE.txt", "Example license"u8.ToArray());
            }, streaming: streamingZip);
        ThemePack open = await Read(original);
        Assert.True(open.HasReferencedAssets);
        byte[] exported = ThemePackArchive.Serialize(open.Theme.Document!, open.Files, Default, CancellationToken.None);
        ThemePack reopened = await Read(exported);
        Assert.Equal("CC0-1.0", reopened.Theme.Document!.Meta.License);
        Assert.Equal("Example", reopened.Theme.Document.Meta.Author);
        Assert.Equal("pack:mascots/paper", reopened.Theme.Document.Assets!.Mascot);
        Assert.Equal(0d, reopened.Theme.Document.Variants[ThemeTokenTheme.Dark].Shape!.Scale);
        Assert.Equal(DensityPreset.Compact, reopened.Theme.Document.Variants[ThemeTokenTheme.Light].Density!.Preset);
        Assert.Equal(asset, reopened.Files[image]);
        Assert.Equal(open.Files["LICENSE.txt"], reopened.Files["LICENSE.txt"]);
        Assert.False(reopened.Files.ContainsKey("mascots/"));
    }

    [Fact]
    public async Task BuiltInAssetsRemainReferencesInStandalonePackExports()
    {
        ThemeFileData source = ThemeFile.Parse(Encoding.UTF8.GetBytes(Document));
        ThemePack exported = await Read(ThemePackArchive.Serialize(source.Document!, null, Default, CancellationToken.None));
        Assert.False(exported.HasReferencedAssets);
        Assert.Equal("builtin:mila", exported.Theme.Document!.Assets!.Mascot);
        Assert.Equal("builtin:feather", exported.Theme.Document.Assets.Icons);
        Assert.Equal(new[] { "manifest.json", "theme.json" }, exported.Files.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("docs/")]
    public async Task StoreReadsTheOpenedDirectoryAfterItIsRenamed(string renamedPrefix)
    {
        using TempDirectory profile = new();
        const string notes = "docs/notes.txt";
        byte[] installed = [8, 9];
        ThemePack pack = await Read(Zip(Document, zip => Add(zip, notes, installed)));
        Guid id = Guid.NewGuid();
        ThemeFileData source = pack.Theme;
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd(source.Name, source.BaseTheme, source.Overrides,
            out _, out UserTheme? theme, source.Document, id));
        ThemePackStore.Install(profile.Path, new PendingThemePack(id, pack), theme!, Default);
        string packageDirectory = Path.Combine(profile.Path, "distribution", "themes", id.ToString("N"));
        string original = Path.Combine(packageDirectory, renamedPrefix.TrimEnd('/'));
        byte[] replacement = [3, 5];
        bool renamed = false;

        IReadOnlyDictionary<string, byte[]> exported = ThemePackStore.Read(profile.Path, id, Default, CancellationToken.None, prefix =>
        {
            if (prefix != renamedPrefix) return;
            Directory.Move(original, Path.Combine(profile.Path, "renamed"));
            string newNotes = Path.Combine(packageDirectory, notes);
            Directory.CreateDirectory(Path.GetDirectoryName(newNotes)!);
            File.WriteAllBytes(newNotes, replacement);
            renamed = true;
        });

        Assert.True(renamed);
        Assert.Equal(installed, exported[notes]);
    }

    [Fact]
    public async Task SaveUsesTheArchiveLayoutAndKeepsAssetsUntilTheBackupNoLongerReferencesThem()
    {
        using TempDirectory profile = new();
        Config config = new() { DownloadPath = Path.Combine(profile.Path, "media"), ThemePackMiB = 2 };
        config.SaveConfig(profile.Path);
        ThemePack pack = await Read(Zip(Document, zip => Add(zip, "notes.txt", [8, 9])));
        Guid id = Guid.NewGuid();
        Assert.Equal(UserThemeError.None, config.UserThemes.TryAdd("Local paper", pack.Theme.BaseTheme, pack.Theme.Overrides,
            out UserThemeLibrary library, out UserTheme? theme, pack.Theme.Document, id));
        config.UserThemes = library;
        config.Theme = theme!.Preference;
        string folder = Path.Combine(profile.Path, "distribution", "themes", id.ToString("N"));
        Assert.False(Directory.Exists(folder));
        Assert.Empty(Config.LoadConfig(profile.Path).UserThemes.Themes);

        config.PendingThemePack = new PendingThemePack(id, pack);
        // A failed directory publication leaves the settings unchanged and its sibling stage is removed.
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "existing.txt"), "preserve");
        Assert.Throws<IOException>(() => config.SaveConfig(profile.Path));
        Assert.Empty(Config.LoadConfig(profile.Path).UserThemes.Themes);
        Assert.Equal(folder, Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(folder)!)));
        Assert.Equal("preserve", File.ReadAllText(Path.Combine(folder, "existing.txt")));
        Directory.Delete(folder, recursive: true);
        config.SaveConfig(profile.Path);

        Config restored = Config.LoadConfig(profile.Path);
        Assert.Equal(id, restored.ActiveUserTheme!.PackageId);
        Assert.Equal("Local paper", restored.ActiveUserTheme.Name);
        Assert.Null(config.PendingThemePack);
        foreach (var (name, bytes) in pack.Files)
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(folder, name)));
        Assert.Equal(2, ThemePackStore.Read(profile.Path, id, Default, CancellationToken.None)["notes.txt"].Length);
        Config portable = JsonSerializer.Deserialize(SettingsTransfer.Export(restored, "1.2.0").ToJsonString(), ConfigJsonContext.Default.Config)!;
        Assert.Equal("Local paper", portable.ActiveUserTheme!.Name);
        Assert.Null(portable.ActiveUserTheme.PackageId);
        Assert.Equal(config.ThemeLimits, portable.ThemeLimits);

        restored.UserThemes = restored.UserThemes.Remove(restored.ActiveUserTheme);
        restored.Theme = ThemePreference.Dark;
        restored.SaveConfig(profile.Path);
        Assert.Null(Config.LoadConfig(profile.Path).ActiveUserTheme);
        Assert.True(Directory.Exists(folder));
        restored.SaveConfig(profile.Path);
        Assert.False(Directory.Exists(folder));
    }

    private static async Task Reject(byte[] bytes, ThemeFileError error = ThemeFileError.Invalid,
        string path = "theme.meowpack", ThemePackageLimits? limits = null)
    {
        using var stream = new ReadOnlyInput(bytes);
        ThemeFileException rejected = await Assert.ThrowsAsync<ThemeFileException>(() =>
            ThemePackArchive.ReadAsync(stream, path, limits ?? Default));
        Assert.Equal(error, rejected.Reason);
    }

    private static async Task<ThemePack> Read(byte[] bytes, ThemePackageLimits? limits = null)
    {
        using var input = new ReadOnlyInput(bytes);
        return await ThemePackArchive.ReadAsync(input, "theme.meowpack", limits ?? Default);
    }

    internal static byte[] Zip(string document = Document, Action<ZipArchive>? extra = null, byte[]? manifest = null,
        bool streaming = false)
    {
        using var bytes = new MemoryStream();
        using Stream target = streaming ? new WriteOnlyOutput(bytes) : bytes;
        using (var zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "manifest.json", manifest ?? Manifest);
            Add(zip, "theme.json", Encoding.UTF8.GetBytes(document));
            extra?.Invoke(zip);
        }
        return bytes.ToArray();
    }

    private static ZipArchiveEntry Add(ZipArchive zip, string name, byte[] bytes, CompressionLevel level = CompressionLevel.NoCompression)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, level);
        using Stream output = entry.Open();
        output.Write(bytes);
        return entry;
    }

    private sealed class ReadOnlyInput(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }

    private sealed class WriteOnlyOutput(Stream target) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => target.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => target.Write(buffer, offset, count);
    }
}
