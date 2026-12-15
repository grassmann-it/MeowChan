using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.MediaActions;

namespace MeowChan.Desktop.Distribution;

internal sealed class MarketplaceHttp(HttpClient client)
{
    internal static HttpClient CreateClient()
    {
        if (!DesktopFeatureFlags.MarketplaceEnabled)
            throw new InvalidOperationException("The marketplace is not available in this version.");
        SocketsHttpHandler? handler = new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            ConnectCallback = ConnectPublicAsync
        };
        try
        {
            HttpClient client = new(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            handler = null;
            return client;
        }
        finally { handler?.Dispose(); }
    }

    private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token).ConfigureAwait(false);
        foreach (IPAddress address in addresses.Where(MediaSourceMenu.IsPublicAddress))
        {
            Socket? socket = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token).ConfigureAwait(false);
                NetworkStream stream = new(socket, ownsSocket: true);
                socket = null;
                return stream;
            }
            catch (SocketException) { }
            finally { socket?.Dispose(); }
        }
        throw new HttpRequestException("Marketplace connection to a public endpoint failed.");
    }

    internal async Task<byte[]> IndexAsync(Uri url, int maxBytes, CancellationToken token)
    {
        using CancellationTokenSource budget = Budget(TimeSpan.FromSeconds(30), token);
        using HttpResponseMessage response = await RequestAsync(url, allowReleaseRedirect: false, budget.Token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > maxBytes)
            throw new InvalidDataException("Marketplace index exceeds the size limit.");
        using MemoryStream output = new();
        await CopyAsync(response, output, maxBytes, expected: null, budget.Token).ConfigureAwait(false);
        return output.ToArray();
    }

    internal async Task DownloadAsync(MarketplaceFile file, string path, CancellationToken token)
    {
        using CancellationTokenSource budget = Budget(TimeSpan.FromMinutes(15), token);
        using HttpResponseMessage response = await RequestAsync(file.Url, allowReleaseRedirect: true, budget.Token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != file.Bytes)
            throw new InvalidDataException("Marketplace download has an unexpected length.");
        using FileStream output = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await CopyAsync(response, output, file.Bytes, file, budget.Token).ConfigureAwait(false);
        await output.FlushAsync(budget.Token).ConfigureAwait(false);
    }

    private static async Task CopyAsync(HttpResponseMessage response, Stream output, long limit, MarketplaceFile? expected, CancellationToken token)
    {
        using Stream input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using IncrementalHash? hash = expected is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long received = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (read > limit - received) throw new InvalidDataException("Marketplace download exceeds the byte limit.");
            received += read;
            hash?.AppendData(buffer.AsSpan(0, read));
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
        }
        if (expected is not null && (received != expected.Bytes ||
            !CryptographicOperations.FixedTimeEquals(hash!.GetHashAndReset(), Convert.FromHexString(expected.Sha256))))
            throw new InvalidDataException("Marketplace download failed length or SHA-256 verification.");
    }

    private async Task<HttpResponseMessage> RequestAsync(Uri url, bool allowReleaseRedirect, CancellationToken token)
    {
        HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        try
        {
            if (allowReleaseRedirect && response.StatusCode is HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect &&
                url.IdnHost == "github.com" && url.AbsolutePath.Split('/') is ["", _, _, "releases", "download", _, _] &&
                response.Headers.Location is { IsAbsoluteUri: true } location &&
                location.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com")
            {
                response.Dispose();
                response = await client.GetAsync(MarketplaceIndex.PublicHttps(location.AbsoluteUri),
                    HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            }
            response.EnsureSuccessStatusCode();
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static CancellationTokenSource Budget(TimeSpan timeout, CancellationToken token)
    {
        CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(timeout);
        return budget;
    }
}
