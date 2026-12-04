using System.Text.Json;
using MeowChan.Gallery;

namespace MeowChan.Tests;

/// <summary>
/// P53-PERF-V6: library index, folder deltas and search. Each section covers one catalog point; the sections only share helpers.
/// </summary>
public sealed partial class LibraryIndexDeltaAndQueryPlanTests
{
    // ---- P-060 · audio scan: shared map, streamed cache --------------------------------------------------------------------

    private static string AudioKey(int i, long length = 1000) => MediaAudioMap.KeyOf(i.ToString("x64"), length + i);

    private static MediaAudioMap AudioMap(int count) => MediaAudioMap.Empty.With(Enumerable.Range(0, count)
        .Select(i => new KeyValuePair<string, MediaAudio>(AudioKey(i), (i % 3) switch { 0 => MediaAudio.HasSound, 1 => MediaAudio.Silent, _ => MediaAudio.Unknown })));

    [Fact]
    public void AnAudioDeltaSharesTheMapAndLeavesThePublishedStateUnchanged()
    {
        MediaAudioMap published = AudioMap(10_000);

        MediaAudioMap next = published.With([new(AudioKey(20_000), MediaAudio.Silent), new(AudioKey(1), MediaAudio.HasSound)]);

        // The earlier state is still what the UI was given: no entry of it changed underneath.
        Assert.Equal(10_000, published.Count);
        Assert.False(published.WasProbed(AudioKey(20_000)));
        Assert.Equal(MediaAudio.Silent, published.Get(AudioKey(1)));
        Assert.Equal(10_001, next.Count);
        Assert.Equal(MediaAudio.HasSound, next.Get(AudioKey(1)));
        Assert.Equal(MediaAudio.Silent, next.Get(AudioKey(20_000)));
        // No delta, nothing new to publish.
        Assert.Same(published, published.With([]));
        // Retaining everything keeps the instance; dropping one entry makes a new map without touching the old one.
        HashSet<string> all = published.Entries.Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        Assert.Same(published, published.Retain(all));
        all.Remove(AudioKey(5));
        MediaAudioMap retained = published.Retain(all);
        Assert.Equal(9_999, retained.Count);
        Assert.False(retained.WasProbed(AudioKey(5)));
        Assert.True(published.WasProbed(AudioKey(5)));
    }

    [Fact]
    public void TheStreamedAudioCacheIsByteForByteTheFormerDocument()
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, MediaAudioCache.FileName);
        MediaAudioMap map = AudioMap(257);

        Assert.True(MediaAudioCache.Save(path, map));

        // What the former writer produced: the whole document serialized at once, entries in ordinal key order.
        var expected = new
        {
            Version = 1,
            Entries = map.Entries.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new
            {
                Sha = pair.Key[..64],
                Len = long.Parse(pair.Key[65..]),
                P = MediaAudioProbe.Version,
                R = pair.Value switch { MediaAudio.HasSound => "sound", MediaAudio.Silent => "silent", _ => "unknown" }
            }).ToArray()
        };
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(expected), File.ReadAllBytes(path));
        // An old file reads back to the same answers (no format change, so no upgrade step).
        MediaAudioMap loaded = MediaAudioCache.Load(path)!;
        Assert.Equal(257, loaded.Count);
        foreach (KeyValuePair<string, MediaAudio> pair in map.Entries) Assert.Equal(pair.Value, loaded.Get(pair.Key));
    }

    [Fact]
    public void TheStreamedAudioCacheKeepsTheLongestPrefixThatFitsTheByteLimit()
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, MediaAudioCache.FileName);
        MediaAudioMap map = AudioMap(1_000);
        Assert.True(MediaAudioCache.Save(path, map));
        long full = new FileInfo(path).Length;
        Assert.Equal(MediaAudioCache.EnvelopeBytes + map.Entries.Sum(pair => MediaAudioCache.EntryBytes(pair.Key, pair.Value)) + 999, full);

        foreach (long limit in new[] { full - 1, full / 3, MediaAudioCache.EnvelopeBytes + 200, MediaAudioCache.EnvelopeBytes })
        {
            Assert.True(MediaAudioCache.Save(path, map, new(limit, MediaAudioCache.EntryCeiling)));
            long size = new FileInfo(path).Length;
            int kept = MediaAudioCache.Load(path)!.Count;
            Assert.True(size <= limit, size + " > " + limit);
            // One more entry would not have fit: nothing is given away to an estimate.
            Assert.True(MediaAudioCache.Save(path, map, new(MediaAudioCache.MaximumBytes, kept + 1)));
            Assert.True(new FileInfo(path).Length > limit);
        }
        Assert.False(MediaAudioCache.Save(path, map, new(MediaAudioCache.EnvelopeBytes - 1, MediaAudioCache.EntryCeiling)));
        Assert.Equal(new[] { path }, Directory.GetFiles(temp.Path));
    }

    [Fact]
    public void AScanWithOneNewVideoPublishesTheKnownMapWithoutRebuildingIt()
    {
        MediaAudioMap known = AudioMap(10_000);
        // Every known entry is still in the (incomplete) index: nothing is dropped, so the same instance comes back.
        MediaAudioMap scanned = MediaLibraryAudioScanner.Scan(
            new MediaLibrarySnapshot(Array.Empty<MediaLibraryEntry>(), Array.Empty<MediaLibraryThreadState>(), Array.Empty<string>(), false),
            known, _ => null);
        Assert.Same(known, scanned);
    }
}
