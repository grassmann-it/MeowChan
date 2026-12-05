using System.Buffers;
using System.Security.Cryptography;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class MediaStoreHashBufferTests
{
    private const int ChunkSize = 64 * 1024;

    [Fact]
    public async Task ManifestGenerationHashesEveryChunkEvenIfPoolReturnsALargerArray()
    {
        byte[] bytes = new byte[3 * ChunkSize + 17];
        new Random(42).NextBytes(bytes);
        using var source = new ObservedStream(bytes);
        var pool = new ObservedPool();

        var actual = await MediaStore.HashManifestAsync(source, default, pool);

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), actual);
        Assert.Equal(new[] { ChunkSize, ChunkSize, ChunkSize, 17 }, source.Reads);
        Assert.Equal(ChunkSize, pool.Requested);
        Assert.Equal(1, pool.Returns);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManifestGenerationReturnsItsBufferAfterCancellationOrReadFailure(bool cancel)
    {
        using CancellationTokenSource cancellation = new();
        using var source = new ObservedStream(new byte[ChunkSize + 1]);
        var pool = new ObservedPool();
        source.AfterRead = () =>
        {
            if (!cancel) throw new IOException("Synthetic read failure.");
            cancellation.Cancel();
        };

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaStore.HashManifestAsync(source, cancellation.Token, pool));
        else
            await Assert.ThrowsAsync<IOException>(() => MediaStore.HashManifestAsync(source, cancellation.Token, pool));

        Assert.Equal(1, pool.Returns);
    }

    private sealed class ObservedStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal List<int> Reads { get; } = new();
        internal Action? AfterRead { get; set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads.Add(buffer.Length);
            var read = base.ReadAsync(buffer, cancellationToken);
            AfterRead?.Invoke();
            return read;
        }
    }

    private sealed class ObservedPool : ArrayPool<byte>
    {
        private readonly byte[] _buffer = new byte[2 * ChunkSize]; // intentional oversize rental
        internal int Requested { get; private set; }
        internal int Returns { get; private set; }

        public override byte[] Rent(int minimumLength)
        {
            Assert.Equal(0, Requested);
            Requested = minimumLength;
            return _buffer;
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            Assert.Same(_buffer, array);
            Assert.True(clearArray);
            Returns++;
        }
    }
}
