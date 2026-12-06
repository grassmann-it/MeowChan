using System.Collections.Concurrent;
using System.Reflection;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

// Integrity reads of saved originals stream whole files once. On Linux the kernel is told afterwards that their clean
// cached pages may go, so background rechecks no longer push the archive, the journal and the binaries out of the cache.
public sealed class PageCacheAdviceTests
{
    private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;

    [Fact]
    public void TheAdviceDropsNothingButCacheAndLeavesContentAndIdentityAlone()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "original.bin");
        byte[] content = new byte[256 * 1024];
        new Random(7).NextBytes(content);
        File.WriteAllBytes(path, content);
        RegularProfileFileIdentity? before = RegularProfileFile.TryGetIdentity(path);

        using (FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
        {
            stream.ReadExactly(new byte[content.Length]);
            Assert.Equal(PageCacheAdvice.IsSupported, PageCacheAdvice.ReleaseRead(stream));
            // The stream stays usable.
            stream.Position = 0;
            Assert.Equal(content[0], (byte)stream.ReadByte());
        }

        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.Equal(before, RegularProfileFile.TryGetIdentity(path));
        FileStream closed = new(path, FileMode.Open, FileAccess.Read);
        closed.Dispose();
        Assert.False(PageCacheAdvice.ReleaseRead(closed));
    }

    [Fact]
    public void OnlyIntegrityReadsOfSavedOriginalsReleaseTheirPages()
    {
        using TempDirectory directory = new();
        string advised = Path.Combine(directory.Path, "advised.bin"), kept = Path.Combine(directory.Path, "kept.bin");
        File.WriteAllBytes(advised, new byte[70_000]);
        File.WriteAllBytes(kept, new byte[70_000]);
        ConcurrentBag<string> released = new();
        PageCacheAdvice.ReleaseObserver = released.Add;
        try
        {
            Assert.Equal(70_000L, Hash(advised, releaseCache: true));
            Assert.Equal(70_000L, Hash(kept, releaseCache: false));
        }
        finally { PageCacheAdvice.ReleaseObserver = null; }

        string[] mine = released.Where(path => path.StartsWith(directory.Path, StringComparison.Ordinal)).ToArray();
        if (PageCacheAdvice.IsSupported) Assert.Equal(new[] { advised }, mine);
        else Assert.Empty(mine);
    }

    private static long Hash(string path, bool releaseCache)
    {
        MethodInfo hash = typeof(MediaStore).GetMethod("HashFile", Hidden)!;
        Type digests = typeof(MediaStore).GetNestedType("AdditionalDigests", BindingFlags.NonPublic)!;
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        object digest = hash.Invoke(null, [stream, CancellationToken.None, null, Enum.ToObject(digests, 0), null, releaseCache, false])!;
        return (long)digest.GetType().GetProperty("Length")!.GetValue(digest)!;
    }
}
