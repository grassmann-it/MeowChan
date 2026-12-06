using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Skia;
using Avalonia.Styling;
using MeowChan;
using MeowChan.Desktop;
using SkiaSharp;

namespace MeowChan.DesktopTests;

// TS-30: the own mascot package, its manifest, the normalization and the limits. Shares the "Theme logo" collection so the
// mascot store's process-wide state never runs beside the tests that read the logo through ThemeLogo.
[Collection("Theme logo")]
public sealed class MascotStoreTests : IDisposable
{
    public void Dispose() => MascotStore.Unbind();

    [Theory]
    [InlineData(1024, 768, 256, 256, 192)]
    [InlineData(64, 48, 256, 64, 48)]
    [InlineData(1024, 1024, 64, 64, 64)]
    public void NormalizeScalesTheLongestSideDownToTheRuntimeEdgeAndNeverUp(int width, int height, int edge, int expectedWidth, int expectedHeight)
    {
        byte[] normalized = Normalize(Png(width, height, new SKColor(10, 200, 30, 255)), edge);
        Assert.Equal(expectedWidth, PngWidth(normalized));
        Assert.Equal(expectedHeight, PngHeight(normalized));
    }

    [Fact]
    public void NormalizeKeepsAlphaAndWritesNoMetadataOfTheSource()
    {
        byte[] source = WithTextChunk(Png(300, 300, new SKColor(200, 40, 40, 128)), "Comment", "meowchan-mascot-test");
        Assert.Contains("tEXt", ChunkTypes(source));
        byte[] normalized = Normalize(source, MascotStore.WindowEdgePx);
        string[] chunks = ChunkTypes(normalized);
        Assert.DoesNotContain("tEXt", chunks);
        Assert.DoesNotContain("zTXt", chunks);
        Assert.DoesNotContain("iTXt", chunks);
        Assert.DoesNotContain("eXIf", chunks);
        Assert.DoesNotContain("iCCP", chunks);
        Assert.Equal(MascotStore.WindowEdgePx, PngWidth(normalized));
        using SKBitmap decoded = SKBitmap.Decode(normalized);
        Assert.Equal(128, decoded.GetPixel(4, 4).Alpha);
    }

    [Fact]
    public void AFileAboveTheSizeCeilingIsRefused()
    {
        byte[] source = Png(64, 64, SKColors.Red);
        MascotException error = Assert.Throws<MascotException>(() => MascotStore.Normalize(
            new MemoryStream(source), source.Length, fileCeilingBytes: source.Length - 1, sourceEdgePx: 1024,
            edge: MascotStore.WindowEdgePx, token: CancellationToken.None));
        Assert.Equal(MascotError.TooLarge, error.Reason);
    }

    [Fact]
    public void APictureAboveTheEdgeCeilingIsRefused()
    {
        byte[] source = Png(300, 200, SKColors.Red);
        MascotException error = Assert.Throws<MascotException>(() => MascotStore.Normalize(
            new MemoryStream(source), source.Length, fileCeilingBytes: 1024 * 1024, sourceEdgePx: 256,
            edge: MascotStore.WindowEdgePx, token: CancellationToken.None));
        Assert.Equal(MascotError.TooManyPixels, error.Reason);
    }

    [Fact]
    public void AnAnimatedPictureIsRefused()
    {
        // An APNG carries an acTL chunk with more than one frame; the still picture behind it stays a valid PNG.
        byte[] frames = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(frames, 2);
        byte[] source = WithChunk(Png(32, 32, SKColors.Red), "acTL", frames);
        MascotException error = Assert.Throws<MascotException>(() => MascotStore.Normalize(
            new MemoryStream(source), source.Length, fileCeilingBytes: 1024 * 1024, sourceEdgePx: 1024,
            edge: MascotStore.WindowEdgePx, token: CancellationToken.None));
        Assert.Equal(MascotError.Animated, error.Reason);
    }

    [Fact]
    public void AnUnreadableFileIsRefused()
    {
        byte[] source = Encoding.ASCII.GetBytes("this is not a picture at all");
        MascotException error = Assert.Throws<MascotException>(() => MascotStore.Normalize(
            new MemoryStream(source), source.Length, fileCeilingBytes: 1024 * 1024, sourceEdgePx: 1024,
            edge: MascotStore.WindowEdgePx, token: CancellationToken.None));
        Assert.Equal(MascotError.Unreadable, error.Reason);
    }

    [Fact]
    public void AManifestNeedsALicense()
    {
        MascotException error = Assert.Throws<MascotException>(() => ReadManifest(
            """{"format":"meowchan-mascot","version":1,"meta":{"id":"t","name":"T","license":""},"slots":{}}"""));
        Assert.Equal(MascotError.Unlicensed, error.Reason);
    }

    [Fact]
    public void AManifestOfANewerVersionIsRefused()
    {
        MascotException error = Assert.Throws<MascotException>(() => ReadManifest(
            """{"format":"meowchan-mascot","version":2,"meta":{"id":"t","name":"T","license":"CC0-1.0"},"slots":{}}"""));
        Assert.Equal(MascotError.UnsupportedVersion, error.Reason);
    }

    [Theory]
    [InlineData("../escape.png")]
    [InlineData("sub/light.png")]
    [InlineData("sub\\light.png")]
    [InlineData("/etc/passwd")]
    [InlineData("light.jpg")]
    [InlineData("light.txt")]
    [InlineData(".hidden.png")]
    public void ASlotReferenceCannotLeaveTheMascotFolder(string reference)
    {
        Assert.False(MascotStore.IsSafeReference(reference));
        MascotException error = Assert.Throws<MascotException>(() => ReadManifest(
            $$$"""{"format":"meowchan-mascot","version":1,"meta":{"id":"t","name":"T","license":"CC0-1.0"},"slots":{"light":{{{JsonSerializer.Serialize(reference)}}} }}"""));
        Assert.Equal(MascotError.Corrupt, error.Reason);
    }

    [Fact]
    public void AnUnknownSlotIsIgnoredAndTheKnownSlotsStayUsable()
    {
        MascotManifest manifest = ReadManifest(
            """{"format":"meowchan-mascot","version":1,"meta":{"id":"t","name":"T","license":"CC0-1.0"},"slots":{"light":"light.png","windowChrome":"x.png"}}""");
        Assert.Equal(new[] { "light.png" }, manifest.Slots.Values);
        Assert.Equal("CC0-1.0", manifest.License);
    }

    [Fact]
    public void AManifestRoundTripsThroughItsSerializedForm()
    {
        var manifest = new MascotManifest("tom.square", "Square", "1.2.0", "Tom", "CC0-1.0", "Photo: nobody",
            ImmutableDictionary<MascotSlot, string>.Empty
                .Add(MascotSlot.Light, "light.png")
                .Add(MascotSlot.TrayDark, "tray-dark.png")
                .Add(MascotSlot.Sepia, MascotStore.BuiltInLightReference));
        byte[] bytes = MascotStore.SerializeManifest(manifest);
        MascotManifest read = ReadManifest(Encoding.UTF8.GetString(bytes));
        Assert.Equal(manifest.Id, read.Id);
        Assert.Equal(manifest.Name, read.Name);
        Assert.Equal(manifest.PackageVersion, read.PackageVersion);
        Assert.Equal(manifest.Author, read.Author);
        Assert.Equal(manifest.License, read.License);
        Assert.Equal(manifest.Credit, read.Credit);
        Assert.Equal(manifest.Slots.Count, read.Slots.Count);
        foreach (MascotSlot slot in Enum.GetValues<MascotSlot>())
            Assert.Equal(manifest.Slots.GetValueOrDefault(slot), read.Slots.GetValueOrDefault(slot));
    }

    [Fact]
    public async Task ImportStoresTheNormalizedPictureAndTheManifestAndResetRemovesBoth()
    {
        using TempDirectory directory = new();
        MascotStore.Bind(directory.Path, Config.MascotModeBuiltin);
        byte[] source = Png(600, 400, new SKColor(20, 120, 220, 255));
        MascotManifest manifest = await MascotStore.ImportAsync(MascotSlot.Light, _ => Task.FromResult<Stream>(new MemoryStream(source)),
            source.Length, Config.MascotFileLimitKiBDefault, Config.MascotSourceEdgePxDefault, "CC0-1.0", CancellationToken.None);

        string root = Path.Combine(directory.Path, MascotStore.DirectoryName);
        string reference = manifest.Slots[MascotSlot.Light];
        Assert.Matches(@"^light-[0-9a-f]{32}\.png$", reference);
        Assert.Equal("CC0-1.0", manifest.License);
        Assert.True(File.Exists(Path.Combine(root, reference)));
        Assert.True(File.Exists(Path.Combine(root, MascotStore.ManifestFileName)));
        byte[] stored = File.ReadAllBytes(Path.Combine(root, reference));
        Assert.Equal(MascotStore.WindowEdgePx, PngWidth(stored));
        Assert.Equal(171, PngHeight(stored));
        using IDisposable scope = AvaloniaLocator.EnterScope();
        SkiaPlatform.Initialize();
        Assert.NotNull(MascotStore.TryBitmap(MascotSlot.Light));
        Assert.Null(MascotStore.TryBitmap(MascotSlot.Dark));
        Assert.True(MascotStore.HasOwnMascot);
        Assert.Null(ThemeLogo.CustomFileFor(ThemeVariant.Light));
        MascotStore.SetMode(Config.MascotModeCustom);
        Assert.Equal(Path.Combine(root, reference), ThemeLogo.CustomFileFor(ThemeVariant.Light));
        Assert.Equal(Path.Combine(root, reference), ThemeLogo.CustomFileFor(ThemeVariant.Dark));

        string unrelatedImage = Path.Combine(root, "dark.png");
        string notes = Path.Combine(root, "notes.txt");
        File.WriteAllBytes(unrelatedImage, source);
        File.WriteAllText(notes, "Keep my notes");

        MascotStore.Reset();
        Assert.False(MascotStore.HasOwnMascot);
        Assert.Null(MascotStore.Active);
        Assert.Null(ThemeLogo.CustomFileFor(ThemeVariant.Light));
        Assert.False(File.Exists(Path.Combine(root, reference)));
        Assert.False(File.Exists(Path.Combine(root, MascotStore.ManifestFileName)));
        Assert.Equal(source, File.ReadAllBytes(unrelatedImage));
        Assert.Equal("Keep my notes", File.ReadAllText(notes));
        Assert.Equal(new[] { "dark.png", "notes.txt" }, Directory.GetFileSystemEntries(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ResetRestoresDeletedAssetsAndKeepsTheActivePackageWhenManifestDeletionFails()
    {
        using TempDirectory directory = new();
        MascotStore.Bind(directory.Path, Config.MascotModeCustom);
        byte[] source = Png(64, 64, SKColors.Red);
        MascotManifest manifest = await MascotStore.ImportAsync(MascotSlot.Light, _ => Task.FromResult<Stream>(new MemoryStream(source)),
            source.Length, Config.MascotFileLimitKiBDefault, Config.MascotSourceEdgePxDefault, "CC0-1.0", CancellationToken.None);
        string root = Path.Combine(directory.Path, MascotStore.DirectoryName);
        string picture = Path.Combine(root, manifest.Slots[MascotSlot.Light]);
        string manifestPath = Path.Combine(root, MascotStore.ManifestFileName);
        byte[] storedPicture = File.ReadAllBytes(picture);
        byte[] storedManifest = File.ReadAllBytes(manifestPath);
        using IDisposable scope = AvaloniaLocator.EnterScope();
        SkiaPlatform.Initialize();
        var bitmap = MascotStore.TryBitmap(MascotSlot.Light);
        Assert.NotNull(bitmap);

        Assert.Throws<IOException>(() => MascotStore.Reset(path =>
        {
            if (path == manifestPath)
            {
                Assert.False(File.Exists(picture));
                throw new IOException("Simulated manifest deletion failure.");
            }
            File.Delete(path);
        }));

        Assert.Same(manifest, MascotStore.Active);
        Assert.Same(bitmap, MascotStore.TryBitmap(MascotSlot.Light));
        Assert.Equal(Config.MascotModeCustom, MascotStore.Mode);
        Assert.Equal(storedPicture, File.ReadAllBytes(picture));
        Assert.Equal(storedManifest, File.ReadAllBytes(manifestPath));
        Assert.Empty(Directory.GetDirectories(root));
    }

    [Fact]
    public async Task SinglePicturePublishesBothVariantsFromOneStreamAndKeepsOtherSlots()
    {
        using TempDirectory directory = new();
        byte[] red = Png(64, 64, SKColors.Red);
        string root = WriteLegacyPackage(directory.Path, red);
        MascotStore.Bind(directory.Path, Config.MascotModeCustom);

        byte[] green = Png(64, 64, SKColors.Green);
        int opens = 0;
        MascotManifest manifest = await MascotStore.ImportForBothVariantsAsync(_ =>
        {
            opens++;
            return Task.FromResult<Stream>(new MemoryStream(green));
        }, green.Length, Config.MascotFileLimitKiBDefault, Config.MascotSourceEdgePxDefault, "CC0-1.0", CancellationToken.None);

        Assert.Equal(1, opens);
        Assert.Same(manifest, MascotStore.Active);
        string reference = manifest.Slots[MascotSlot.Light];
        Assert.Equal(reference, manifest.Slots[MascotSlot.Dark]);
        Assert.Equal("sepia.png", manifest.Slots[MascotSlot.Sepia]);
        Assert.False(File.Exists(Path.Combine(root, "light.png")));
        Assert.False(File.Exists(Path.Combine(root, "dark.png")));
        Assert.Equal(red, File.ReadAllBytes(Path.Combine(root, "sepia.png")));
        using SKBitmap stored = SKBitmap.Decode(File.ReadAllBytes(Path.Combine(root, reference)));
        Assert.Equal(SKColors.Green, stored.GetPixel(0, 0));

        MascotStore.Bind(directory.Path, Config.MascotModeCustom);
        Assert.Equal(reference, MascotStore.Active!.Slots[MascotSlot.Light]);
        Assert.Equal(reference, MascotStore.Active.Slots[MascotSlot.Dark]);
        MascotStore.Reset();
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedPicturePublicationLeavesBothPreviousPicturesIntact(bool bothVariants)
    {
        using TempDirectory directory = new();
        byte[] before = Png(64, 64, SKColors.Red);
        string root = WriteLegacyPackage(directory.Path, before);
        MascotStore.Bind(directory.Path, Config.MascotModeCustom);
        MascotManifest? previous = MascotStore.Active;
        Assert.NotNull(previous);
        string manifestPath = Path.Combine(root, MascotStore.ManifestFileName);
        byte[] previousManifest = File.ReadAllBytes(manifestPath);
        File.Delete(manifestPath);
        Directory.CreateDirectory(manifestPath); // Same-directory publication cannot replace a directory.

        byte[] replacement = Png(64, 64, SKColors.Green);
        Task<Stream> Open(CancellationToken _) => Task.FromResult<Stream>(new MemoryStream(replacement));
        Exception? error = await Record.ExceptionAsync(() => bothVariants
            ? MascotStore.ImportForBothVariantsAsync(Open, replacement.Length, Config.MascotFileLimitKiBDefault,
                Config.MascotSourceEdgePxDefault, "CC0-1.0", CancellationToken.None)
            : MascotStore.ImportAsync(MascotSlot.Light, Open, replacement.Length, Config.MascotFileLimitKiBDefault,
                Config.MascotSourceEdgePxDefault, "CC0-1.0", CancellationToken.None));

        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.Same(previous, MascotStore.Active);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(root, "light.png")));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(root, "dark.png")));
        Assert.Equal(new[] { "dark.png", "light.png", "sepia.png" }, Directory.GetFiles(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Directory.Delete(manifestPath);
        File.WriteAllBytes(manifestPath, previousManifest);
        MascotStore.Bind(directory.Path, Config.MascotModeCustom);
        Assert.Equal("light.png", MascotStore.Active!.Slots[MascotSlot.Light]);
        Assert.Equal("dark.png", MascotStore.Active.Slots[MascotSlot.Dark]);
    }

    private static string WriteLegacyPackage(string profile, byte[] png)
    {
        string root = Path.Combine(profile, MascotStore.DirectoryName);
        Directory.CreateDirectory(root);
        MascotManifest manifest = MascotManifest.Empty;
        foreach (MascotSlot slot in new[] { MascotSlot.Light, MascotSlot.Dark, MascotSlot.Sepia })
        {
            string reference = MascotStore.SlotFileName(slot);
            File.WriteAllBytes(Path.Combine(root, reference), png);
            manifest = manifest.With(slot, reference, "CC0-1.0");
        }
        File.WriteAllBytes(Path.Combine(root, MascotStore.ManifestFileName), MascotStore.SerializeManifest(manifest));
        return root;
    }

    [Fact]
    public async Task TheBuiltInCatsAreNeverCopiedIntoTheMascotFolder()
    {
        using TempDirectory directory = new();
        MascotStore.Bind(directory.Path, Config.MascotModeCustom);
        byte[] source = Png(120, 120, SKColors.Green);
        MascotManifest manifest = await MascotStore.ImportAsync(MascotSlot.Light, _ => Task.FromResult<Stream>(new MemoryStream(source)),
            source.Length, Config.MascotFileLimitKiBDefault, Config.MascotSourceEdgePxDefault, "CC0-1.0", CancellationToken.None);

        string root = Path.Combine(directory.Path, MascotStore.DirectoryName);
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<Avalonia.Platform.IAssetLoader>().ToConstant(new Avalonia.Platform.StandardAssetLoader());
        byte[] orange = Resource(ThemeLogo.LightAsset), grey = Resource(ThemeLogo.DarkAsset);
        foreach (string file in Directory.GetFiles(root))
        {
            byte[] bytes = File.ReadAllBytes(file);
            Assert.NotEqual(orange, bytes);
            Assert.NotEqual(grey, bytes);
        }
        // The two built-in cats stay references in the manifest and never become a stored file.
        Assert.True(MascotStore.IsSafeReference(MascotStore.BuiltInLightReference));
        Assert.True(MascotStore.IsSafeReference(MascotStore.BuiltInDarkReference));
        string[] stored = Directory.GetFiles(root).Select(file => Path.GetFileName(file) ?? string.Empty).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { manifest.Slots[MascotSlot.Light], MascotStore.ManifestFileName }, stored);
    }

    [Fact]
    public void TheRuntimeEdgesAreTheFixedTechnicalSizes()
    {
        Assert.Equal(256, MascotStore.WindowEdgePx);
        Assert.Equal(64, MascotStore.TrayEdgePx);
        Assert.Equal(256, MascotStore.EdgeFor(MascotSlot.Light));
        Assert.Equal(256, MascotStore.EdgeFor(MascotSlot.Sepia));
        Assert.Equal(64, MascotStore.EdgeFor(MascotSlot.TrayLight));
        Assert.Equal(64, MascotStore.EdgeFor(MascotSlot.TrayDark));
    }

    [Theory]
    [InlineData(1024, 1024, 256, 256, 256)]
    [InlineData(200, 100, 256, 200, 100)]
    [InlineData(100, 400, 64, 16, 64)]
    public void TargetForKeepsTheAspectAndNeverEnlarges(int width, int height, int edge, int expectedWidth, int expectedHeight)
    {
        PixelSize target = MascotStore.TargetFor(new PixelSize(width, height), edge);
        Assert.Equal(expectedWidth, target.Width);
        Assert.Equal(expectedHeight, target.Height);
    }

    private static byte[] Normalize(byte[] source, int edge) => MascotStore.Normalize(
        new MemoryStream(source), source.Length, fileCeilingBytes: 8 * 1024 * 1024, sourceEdgePx: 4096,
        edge: edge, token: CancellationToken.None);

    private static MascotManifest ReadManifest(string json) => MascotStore.ReadManifest(new MemoryStream(Encoding.UTF8.GetBytes(json)));

    private static byte[] Resource(string uri)
    {
        using Stream stream = Avalonia.Platform.AssetLoader.Open(new Uri(uri));
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    internal static byte[] Png(int width, int height, SKColor color)
    {
        using SKBitmap bitmap = new(width, height);
        using (SKCanvas canvas = new(bitmap)) canvas.Clear(color);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // A tEXt chunk right behind IHDR, so the source really carries metadata the normalized file must not keep.
    internal static byte[] WithTextChunk(byte[] png, string keyword, string text) =>
        WithChunk(png, "tEXt", Encoding.ASCII.GetBytes(keyword + "\0" + text));

    internal static byte[] WithChunk(byte[] png, string type, byte[] data)
    {
        byte[] chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
        data.CopyTo(chunk, 8);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Crc32(chunk.AsSpan(4, 4 + data.Length)));
        // Signature (8) + IHDR length (4) + type (4) + data (13) + crc (4).
        const int afterHeader = 33;
        byte[] result = new byte[png.Length + chunk.Length];
        png.AsSpan(0, afterHeader).CopyTo(result);
        chunk.CopyTo(result, afterHeader);
        png.AsSpan(afterHeader).CopyTo(result.AsSpan(afterHeader + chunk.Length));
        return result;
    }

    internal static string[] ChunkTypes(byte[] png)
    {
        List<string> types = [];
        int offset = 8;
        while (offset + 8 <= png.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset));
            types.Add(Encoding.ASCII.GetString(png, offset + 4, 4));
            offset += 12 + (int)length;
        }
        return types.ToArray();
    }

    internal static int PngWidth(byte[] png) => (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16));
    internal static int PngHeight(byte[] png) => (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20));

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc ^ 0xFFFFFFFF;
    }
}
