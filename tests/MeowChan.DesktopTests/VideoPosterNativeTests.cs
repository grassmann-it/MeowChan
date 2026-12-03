using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Diagnostics;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

public sealed class NativeVideoPosterFactAttribute : FactAttribute
{
    public NativeVideoPosterFactAttribute(bool requiredOnMacOS = false)
    {
        if (!(requiredOnMacOS && OperatingSystem.IsMacOS()) && Environment.GetEnvironmentVariable("MEOWCHAN_VIDEO_POSTER_NATIVE") != "1")
            Skip = "Native poster proof is opt-in; shipped apphost acceptance also exercises the production poster path.";
    }
}

public sealed class VideoPosterNativeTests
{
    [NativeVideoPosterFact]
    public Task ShippedVp8AndVp9FixturesProduceRealFramesAndPersistentOfflinePostersWithoutAnyDisplay() =>
        WithNativePhasesAsync("vp8-vp9-control", VerifyVp8AndVp9Async);

    [NativeVideoPosterFact(requiredOnMacOS: true)]
    public Task ReaderPortraitMp4ProducesARealFirstFrameWithoutAnyDisplay() =>
        WithNativePhasesAsync("reader-mp4", VerifyReaderPortraitAsync);

    private static async Task VerifyVp8AndVp9Async()
    {
        // Poster and gallery construction can race. Resolver installation must be
        // process-wide and idempotent before either starts its first native call.
        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(NativeVideoRuntime.EnsureInitialized)));
        foreach (string codec in new[] { "vp8", "vp9" })
            await VerifyNativePosterAsync("gallery-playback-" + codec + ".webm", decoded =>
            {
                Assert.Equal((160, 90), (decoded.Width, decoded.Height));
                Assert.True(decoded.Pixels.Select(pixel => (uint)pixel).Distinct().Take(65).Count() > 64,
                    "The decoded poster must contain the fixture's real colored pattern, not a blank placeholder.");
            });
    }

    private static Task VerifyReaderPortraitAsync()
    {
        // The macOS DesktopTests output carries the pinned runtime. A missing library must fail this test.
        if (OperatingSystem.IsMacOS()) Assert.NotEqual(IntPtr.Zero, NativeVideoRuntime.GetCallbackLibraryHandle());
        return VerifyNativePosterAsync("reader-portrait-poster.mp4", decoded =>
        {
            Assert.Equal((288, 512), (decoded.Width, decoded.Height));
            using SKBitmap? reference = SKBitmap.Decode(FindFixture("reader-portrait-poster.png"));
            Assert.NotNull(reference);
            SKColor expected = reference.GetPixel(reference.Width / 2, reference.Height / 2);
            SKColor actual = decoded.GetPixel(decoded.Width / 2, decoded.Height / 2);
            // RGB conversion can round differently. The solid portrait still has the fixture's blue color.
            Assert.InRange(Math.Abs(actual.Red - expected.Red), 0, 16);
            Assert.InRange(Math.Abs(actual.Green - expected.Green), 0, 16);
            Assert.InRange(Math.Abs(actual.Blue - expected.Blue), 0, 16);
        });
    }

    private static Task WithNativePhasesAsync(string fixture, Func<Task> test)
    {
        string? path = Environment.GetEnvironmentVariable("MEOWCHAN_VIDEO_POSTER_PHASES");
        return string.IsNullOrEmpty(path) ? test() : CaptureAsync(path, fixture, test);

        static async Task CaptureAsync(string path, string fixture, Func<Task> test)
        {
            using var trace = PerformanceDiagnostics.BeginRun(fixture,
                Environment.GetEnvironmentVariable("GITHUB_SHA") ?? "", fixtureHash: "");
            try { await test(); }
            finally
            {
                try
                {
                    File.WriteAllText(path, JsonSerializer.Serialize(new
                    {
                        processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                        usesFileInput = VideoNativeInput.UsesFileInput,
                        phases = trace.Snapshot(),
                    }));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Report evidence loss without replacing the original test exception.
                    Console.Error.WriteLine(error);
                }
            }
        }
    }

    private static async Task VerifyNativePosterAsync(string fixtureName, Action<SKBitmap> verifyFrame)
    {
        using TempDirectory temp = new();
        byte[] video = await File.ReadAllBytesAsync(FindFixture(fixtureName));
        string fileName = "clip" + Path.GetExtension(fixtureName);
        string path = Path.Combine(temp.Path, fileName);
        await File.WriteAllBytesAsync(path, video);
        await File.WriteAllTextAsync(Path.Combine(temp.Path, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 1, Entries = new Dictionary<string, object> { [fileName] = new {
                MediaIdentifier = "video", SourceUrl = "https://offline.invalid/" + fileName, FileName = fileName,
                Length = video.Length, Sha256 = Convert.ToHexString(SHA256.HashData(video)), Md5 = Convert.ToBase64String(MD5.HashData(video)) } }
        }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(temp.Path);
        MediaAssetReference asset = manifest.GetPage().Single();
        string cache = Path.Combine(temp.Path, "posters");
        VideoPosterAttemptDiagnostics diagnostics = new();
        Stopwatch elapsed = Stopwatch.StartNew();
        Task<byte[]?> generating = VideoPosterCache.GetPngAsync(manifest, asset, cache, CancellationToken.None,
            testSeam: new VideoPosterCacheTestSeam { Diagnostics = diagnostics });
        for (int cycle = 0; cycle < 5 && !generating.IsCompleted; cycle++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); await Task.Delay(35);
        }
        byte[]? png = await generating;
        Assert.True(png != null, png == null
            ? $"No native poster for {fixtureName} after {elapsed.Elapsed.TotalSeconds:0.00} seconds. {diagnostics}."
            : null);
        Assert.True(VideoPosterCache.Valid(png!));
        using SKBitmap? decoded = SKBitmap.Decode(png!);
        Assert.NotNull(decoded);
        verifyFrame(decoded);
        string cached = Assert.Single(Directory.GetFiles(cache, "*.png"));
        DateTime modified = File.GetLastWriteTimeUtc(cached);
        MediaAssetSnapshot restarted = await MediaAssetReader.OpenAsync(temp.Path);
        Assert.Equal(png, await VideoPosterCache.GetPngAsync(restarted, restarted.GetPage().Single(), cache, CancellationToken.None));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(cached));
        File.Move(path, path + ".renamed"); // Native stream/player were released; no outstanding file handle.
        File.Move(path + ".renamed", path);
    }

    private static string FindFixture(string name)
    {
        for (DirectoryInfo? parent = new(AppContext.BaseDirectory); parent != null; parent = parent.Parent)
        {
            string candidate = Path.Combine(parent.FullName, "tests", "Fixtures", name);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("The native poster fixture is missing.", name);
    }
}
