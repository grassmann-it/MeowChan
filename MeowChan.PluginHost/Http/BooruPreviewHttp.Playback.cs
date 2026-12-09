using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MeowChan.Http;

namespace MeowChan.PluginHost.Http;

internal enum BooruPlaybackStatus { Unavailable, Ready, OverLimit, Failed }

internal readonly record struct BooruPlaybackDownload(BooruPlaybackStatus Status, BooruPlaybackFile? File = null,
    long? Length = null, CancellationToken Access = default);

internal sealed class BooruPlaybackFile(string path, long length, string sha256) : IDisposable
{
    private IDisposable? _authorization;
    private int _disposed;
    internal string Path { get; } = path;
    internal long Length { get; } = length;
    internal string Sha256 { get; } = sha256;

    internal void OwnAuthorization(IDisposable authorization) => _authorization = authorization;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { Interlocked.Exchange(ref _authorization, null)?.Dispose(); }
        finally { CleanDirectory(System.IO.Path.GetDirectoryName(Path)!); }
    }

    internal static void CleanDirectory(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Booru playback temporary directory cleanup failed ({0}).", error.GetType().Name);
        }
    }
}

public sealed partial class BooruPreviewHttp
{
    // An override authorizes one transfer. Unknown lengths still have the reader's 4096 MiB inline ceiling.
    private const long ManualPlaybackMaximum = 4096L * 1024 * 1024;
    private CancellationTokenSource? _playbackAccess;

    internal async Task<BooruPlaybackDownload> LoadPlaybackAsync(Uri url, string extension, long? expectedLength,
        string? expectedMd5, long autoplayBytes, bool manual, HttpClient? originalClient, Action authorize,
        CancellationToken cancellationToken)
    {
        if (extension is not (".webm" or ".mp4" or ".gif") || autoplayBytes <= 0 || expectedLength <= 0
            || HasForbiddenTransportDefaults() || (originalClient is null && !IsAllowed(url))) return default;

        CancellationToken access;
        lock (_cacheSync)
        {
            if (_disposed) return default;
            access = (_playbackAccess ??= new()).Token;
        }
        using CancellationTokenSource deadline = new(SampleResponseTimeout, _clock);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, access, deadline.Token);
        CancellationToken token = linked.Token;
        try
        {
            authorize();
            token.ThrowIfCancellationRequested();
            long limit = manual ? Math.Min(ManualPlaybackMaximum, expectedLength ?? ManualPlaybackMaximum) : autoplayBytes;
            if (expectedLength > limit)
                return new(manual ? BooruPlaybackStatus.Failed : BooruPlaybackStatus.OverLimit, Length: expectedLength, Access: access);

            if (!await _gate.WaitAsync(highPriority: true, token).ConfigureAwait(false)) return default;
            try
            {
                authorize();
                using HttpRequestMessage request = new(HttpMethod.Get, url);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(extension switch
                {
                    ".webm" => "video/webm",
                    ".mp4" => "video/mp4",
                    _ => "image/gif"
                }));
                request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
                request.Options.Set(MeteringHandler.SourceKey, _source.SourceId);
                if (originalClient is null) request.Headers.UserAgent.ParseAdd(_userAgent);
                else request.Options.Set(MeowChan.Booru.BooruOriginalRequestGuard.Authorization, authorize);

                using HttpResponseMessage response = await (originalClient is not null
                    ? originalClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                    : _provider is null ? SendPreview()
                    : _provider.SendMediaAsync(_source, url, SendPreview, waitForCooldown: false, token)).ConfigureAwait(false);
                authorize();
                if (response.StatusCode == HttpStatusCode.TooManyRequests) return default;
                if (response.StatusCode != HttpStatusCode.OK || BrowserChallengeException.IsChallenge(response)
                    || (originalClient is null && (response.RequestMessage?.RequestUri ?? url) != url)
                    || !PooledMetadataBuffer.HasIdentityEncoding(response.Content.Headers.ContentEncoding)
                    || response.Content.Headers.ContentType?.MediaType is "text/html" or "application/json")
                    return new(BooruPlaybackStatus.Failed);

                long? length = response.Content.Headers.ContentLength;
                if (length <= 0 || (length.HasValue && expectedLength.HasValue && length != expectedLength))
                    return new(BooruPlaybackStatus.Failed);
                if (length > limit)
                    return new(manual ? BooruPlaybackStatus.Failed : BooruPlaybackStatus.OverLimit, Length: length, Access: access);

                // A manual retry with known headers is bounded to that response's declared size.
                return await WritePlaybackAsync(response.Content, extension, length ?? expectedLength,
                    expectedMd5, limit, manual, access, authorize, token).ConfigureAwait(false);

                Task<HttpResponseMessage> SendPreview()
                {
                    authorize();
                    return _transport.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                }
            }
            finally { _gate.Release(); }
        }
        catch (RequestPolicyDeferredException) { return default; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return deadline.IsCancellationRequested ? new(BooruPlaybackStatus.Failed) : default; }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException
            or TimeoutException or UnauthorizedAccessException or FormatException)
        { return new(BooruPlaybackStatus.Failed); }
    }

    private static async Task<BooruPlaybackDownload> WritePlaybackAsync(HttpContent content, string extension,
        long? expectedLength, string? expectedMd5, long maximum, bool manual, CancellationToken access, Action authorize,
        CancellationToken token)
    {
        await using Stream input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        string directory = Directory.CreateTempSubdirectory("meowchan-booru-").FullName;
        string path = Path.Combine(directory, "media" + extension);
        bool delivered = false;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            if (new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace < (expectedLength ?? Math.Min(maximum, buffer.Length)))
                return new(BooruPlaybackStatus.Failed);
            using IncrementalHash sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using IncrementalHash? md5 = expectedMd5 is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            await using FileStream output = new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, useAsync: true);
            long count = 0;
            long limit = Math.Min(maximum, expectedLength ?? maximum);
            while (true)
            {
                int read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, limit - count + 1)), token)
                    .ConfigureAwait(false);
                if (read == 0) break;
                count += read;
                if (count > limit)
                    return new(manual || expectedLength.HasValue ? BooruPlaybackStatus.Failed : BooruPlaybackStatus.OverLimit, Access: access);
                sha256.AppendData(buffer, 0, read);
                md5?.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }
            if ((expectedLength is { } length && length != count)
                || (md5 is not null && Convert.ToBase64String(md5.GetHashAndReset()) != expectedMd5)
                || !await HasPlaybackContainerAsync(output, buffer, extension, token).ConfigureAwait(false))
                return new(BooruPlaybackStatus.Failed);
            await output.DisposeAsync().ConfigureAwait(false);
            authorize();
            token.ThrowIfCancellationRequested();
#pragma warning disable CA2000 // The returned result transfers ownership of the verified file to its caller.
            BooruPlaybackFile file = new(path, count, Convert.ToHexString(sha256.GetHashAndReset()));
#pragma warning restore CA2000
            delivered = true;
            return new(BooruPlaybackStatus.Ready, file, count, access);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            if (!delivered) BooruPlaybackFile.CleanDirectory(directory);
        }
    }

    private static async Task<bool> HasPlaybackContainerAsync(FileStream file, byte[] buffer, string extension, CancellationToken token)
    {
        if (file.Length < 14) return false;
        file.Position = 0;
        int count = (int)Math.Min(file.Length, 256);
        await file.ReadExactlyAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        if (extension == ".gif")
        {
            if (!buffer.AsSpan(0, 6).SequenceEqual("GIF87a"u8) && !buffer.AsSpan(0, 6).SequenceEqual("GIF89a"u8)) return false;
            file.Position = file.Length - 1;
            return await file.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false) == 1 && buffer[0] == 0x3B;
        }
        if (extension == ".webm") return IsWebmHeader(buffer.AsSpan(0, count), file.Length);
        if (!buffer.AsSpan(4, 4).SequenceEqual("ftyp"u8)) return false;

        bool movie = false, media = false;
        file.Position = 0;
        for (int box = 0; file.Position < file.Length && box < 4096; box++)
        {
            long start = file.Position;
            if (file.Length - start < 8) return false;
            await file.ReadExactlyAsync(buffer.AsMemory(0, 8), token).ConfigureAwait(false);
            long size = BinaryPrimitives.ReadUInt32BigEndian(buffer);
            movie |= buffer.AsSpan(4, 4).SequenceEqual("moov"u8);
            media |= buffer.AsSpan(4, 4).SequenceEqual("mdat"u8);
            if (size == 1)
            {
                if (file.Length - start < 16) return false;
                await file.ReadExactlyAsync(buffer.AsMemory(0, 8), token).ConfigureAwait(false);
                size = BinaryPrimitives.ReadInt64BigEndian(buffer);
            }
            else if (size == 0) size = file.Length - start;
            if (size < file.Position - start || size > file.Length - start) return false;
            file.Position = start + size;
        }
        return file.Position == file.Length && movie && media;
    }

    private static bool IsWebmHeader(ReadOnlySpan<byte> header, long length)
    {
        if (!header.StartsWith(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 })
            || !ReadEbmlSize(header[4..], out int headerWidth, out long headerSize, out bool unknownHeader)
            || unknownHeader || headerSize > header.Length - 4 - headerWidth) return false;
        int segment = 4 + headerWidth + (int)headerSize;
        if (header.Slice(4 + headerWidth, (int)headerSize).IndexOf(new byte[] { 0x42, 0x82, 0x84, 0x77, 0x65, 0x62, 0x6D }) < 0
            || !header[segment..].StartsWith(new byte[] { 0x18, 0x53, 0x80, 0x67 })
            || !ReadEbmlSize(header[(segment + 4)..], out int segmentWidth, out long segmentSize, out bool unknownSegment))
            return false;
        long bodyLength = length - segment - 4 - segmentWidth;
        return bodyLength > 0 && (unknownSegment || segmentSize == bodyLength);
    }

    private static bool ReadEbmlSize(ReadOnlySpan<byte> bytes, out int width, out long value, out bool unknown)
    {
        width = 0;
        value = 0;
        unknown = false;
        if (bytes.IsEmpty || bytes[0] == 0) return false;
        int marker = 0x80;
        width = 1;
        while ((bytes[0] & marker) == 0) { marker >>= 1; width++; }
        if (bytes.Length < width) return false;
        value = bytes[0] & (marker - 1);
        for (int index = 1; index < width; index++) value = (value << 8) | bytes[index];
        unknown = value == (1L << (width * 7)) - 1;
        return true;
    }
}
