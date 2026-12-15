using System.Security.Cryptography;
using MeowChan.Archive;

namespace MeowChan.Tests.Booru;

public sealed class BooruCatalogOutputTests
{
    [Fact]
    public void ExactLimitHashesPublishedBytesAndExcessCountsWithoutGrowingTheStage()
    {
        using MemoryStream stage = new();
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using BooruCatalogOutput output = new(stage, 5, hash, CancellationToken.None);
        output.Write("ab"u8);
        output.Write("xcdey"u8.ToArray(), 1, 3);
        Assert.Equal(5L, output.Length);
        Assert.Equal(SHA256.HashData("abcde"u8), hash.GetCurrentHash());
        output.Write("fgh"u8);
        output.Write("ij"u8);
        Assert.Equal(10L, output.Length);
        Assert.Equal("abcde"u8.ToArray(), stage.ToArray());
        Assert.Equal(SHA256.HashData("abcde"u8), hash.GetCurrentHash());
    }
}
