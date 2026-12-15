using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class MediaInventorySweepGapTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Period = TimeSpan.FromHours(72);

    [Fact]
    public async Task MinimumSampleIntervalSkipsChangedFileWithinSixHoursAndDetectsAtSixHours()
    {
        using TempDirectory temp = new();
        CancellationToken ct = CancellationToken.None;
        MediaInventorySweep.Original item = await SeedAsync(temp.Path, ct);
        List<string> warnings = new();
        MediaInventorySweep sweep = new(temp.Path, (_, reason) => warnings.Add(reason));

        // Initial baseline at Now.
        Assert.False(await sweep.ObserveAsync(item, () => true, () => false, true, Period, Now, ct));
        Assert.Empty(warnings);

        // Corrupt the file on disk (different size and content), then observe before the 6-hour interval expires.
        await File.WriteAllBytesAsync(item.Path!, [9, 8, 7, 6, 5], ct);
        File.SetLastWriteTimeUtc(item.Path!, (Now + TimeSpan.FromHours(1)).UtcDateTime);
        Assert.False(await sweep.ObserveAsync(item, () => true, () => false, true, Period,
            Now + TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1), ct));
        Assert.Empty(warnings);
        Assert.Equal(0, sweep.ManifestReads);

        // At the 6-hour boundary the sweep re-samples, detects the change and runs byte verification.
        Assert.True(await sweep.ObserveAsync(item, () => true, () => false, true, Period,
            Now + TimeSpan.FromHours(6), ct));
        Assert.Contains("checksum", Assert.Single(warnings), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, sweep.ManifestReads);
    }

    [Fact]
    public async Task RepeatedIdenticalFailureSuppressesDuplicateWarningUntilFileStateChanges()
    {
        using TempDirectory temp = new();
        CancellationToken ct = CancellationToken.None;
        MediaInventorySweep.Original item = await SeedAsync(temp.Path, ct);
        List<string> warnings = new();
        MediaInventorySweep sweep = new(temp.Path, (_, reason) => warnings.Add(reason));

        Assert.False(await sweep.ObserveAsync(item, () => true, () => true, true, Period, Now, ct));
        Assert.Empty(warnings);

        // Deleting the file triggers a missing-file warning on the next eligible sample.
        File.Delete(item.Path!);
        DateTimeOffset firstMissingAt = Now + TimeSpan.FromHours(6);
        Assert.True(await sweep.ObserveAsync(item, () => true, () => true, true, Period, firstMissingAt, ct));
        Assert.Equal("recorded original missing", Assert.Single(warnings));

        // After the full period, the file is still missing with the exact same failure -> no duplicate warning.
        DateTimeOffset periodicRecheckAt = firstMissingAt + Period;
        Assert.True(await sweep.ObserveAsync(item, () => true, () => true, true, Period, periodicRecheckAt, ct));
        Assert.Single(warnings);

        // Recreating the file with wrong length/bytes changes the observed state and emits the new failure.
        await File.WriteAllBytesAsync(item.Path!, [4, 4, 4, 4, 4], ct);
        Assert.True(await sweep.ObserveAsync(item, () => true, () => true, true, Period,
            periodicRecheckAt + TimeSpan.FromHours(6), ct));
        Assert.Equal(2, warnings.Count);
        Assert.Contains("checksum", warnings[1], StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<MediaInventorySweep.Original> SeedAsync(string directory, CancellationToken ct)
    {
        byte[] bytes = [1, 2, 3, 4];
        const string name = "original.png";
        string path = Path.Combine(directory, name);
        await File.WriteAllBytesAsync(path, bytes, ct);
        await File.WriteAllTextAsync(Path.Combine(directory, MediaStore.ManifestFileName), JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object>
            {
                [name] = new
                {
                    MediaIdentifier = "123",
                    Variant = "original",
                    SourceUrl = "https://cdn.example.test/original.png",
                    FileName = name,
                    Length = bytes.Length,
                    Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                    Md5 = Convert.ToBase64String(MD5.HashData(bytes))
                }
            }
        }), ct);
        string asset = Assert.Single((await MediaAssetReader.OpenAsync(directory, ct)).GetPage()).AssetId;
        return new(directory, name, asset, path, "123", "original");
    }
}
