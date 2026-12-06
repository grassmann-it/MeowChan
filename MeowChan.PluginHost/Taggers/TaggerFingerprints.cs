using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Taggers;

internal static class TaggerFingerprints
{
    internal static async Task<TaggerMediaInput> AddAsync(TaggerMediaInput input, TaggerHashFields fields,
        IImageAssetReader reader, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? md5 = fields.HasFlag(TaggerHashFields.Md5)
            ? await ComputeMd5Async(input, reader, token).ConfigureAwait(false) : null;
        string? osHash = fields.HasFlag(TaggerHashFields.OsHash) && input.Kind == TaggerMediaKind.Video && input.Length > 8
            ? await ComputeOsHashAsync(input, reader, token).ConfigureAwait(false) : null;
        return input with { ContentMd5 = md5, OsHash = osHash };
    }

    private static async Task<string> ComputeMd5Async(TaggerMediaInput input, IImageAssetReader reader, CancellationToken token)
    {
        using IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        for (long offset = 0; offset < input.Length;)
        {
            int count = (int)Math.Min(SdkLimits.MaximumImageChunkBytes, input.Length - offset);
            ImageAssetChunk chunk = await reader.ReadImageAsync(input.AssetToken, offset, count, token).ConfigureAwait(false);
            md5.AppendData(chunk.Bytes);
            offset += count;
        }
        return Convert.ToHexStringLower(md5.GetHashAndReset());
    }

    private static async Task<string> ComputeOsHashAsync(TaggerMediaInput input, IImageAssetReader reader, CancellationToken token)
    {
        // Stash hashes two complete-word windows, even if they overlap. The tail ends at actual EOF.
        const int windowBytes = 64 * 1024;
        int count = (int)(Math.Min(input.Length, windowBytes) / sizeof(ulong) * sizeof(ulong));
        ImageAssetChunk head = await reader.ReadImageAsync(input.AssetToken, 0, count, token).ConfigureAwait(false);
        ImageAssetChunk tail = await reader.ReadImageAsync(input.AssetToken, input.Length - count, count, token).ConfigureAwait(false);
        ulong hash = unchecked((ulong)input.Length + SumWords(head.Bytes) + SumWords(tail.Bytes));
        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    private static ulong SumWords(ReadOnlySpan<byte> bytes)
    {
        ulong sum = 0;
        for (int index = 0; index < bytes.Length; index += sizeof(ulong))
            sum = unchecked(sum + BinaryPrimitives.ReadUInt64LittleEndian(bytes[index..]));
        return sum;
    }
}
