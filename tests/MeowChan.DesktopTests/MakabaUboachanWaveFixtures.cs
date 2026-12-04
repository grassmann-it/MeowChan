using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MeowChan.DesktopTests;

// Terminal transport: no fallback handler or socket is reachable. Originals are
// generated PNGs; source-shaped metadata is synthetic, never copied post text.
internal sealed class MakabaUboachanWaveFixtures : HttpMessageHandler
{
    internal static readonly string[] Sources = ["2ch", "uboachan"];
    internal static string ThreadUrl(string source) => BoardUrl(source) + "res/123.html";
    internal static string BoardUrl(string source) => source == "2ch" ? "https://2ch.su/demo/" : "https://uboachan.net/demo/";
    internal ConcurrentQueue<string> Requests { get; } = new();
    internal bool RejectAll { get; init; }
    internal bool CorruptExpectedHash { get; init; }
    internal bool RedirectMetadataToOriginalOnlyHost { get; init; }
    internal bool InterruptMakabaOriginal { get; init; }
    internal bool IgnoreMakabaRange { get; init; }
    internal string OriginalRedirectHost { get; init; } = "2ch.su";
    private int _unexpected;
    private int _makabaTransfers;
    internal int Unexpected => Volatile.Read(ref _unexpected);
    internal byte[][] Originals { get; }
    internal ConcurrentQueue<(string? Range, string? IfRange)> MakabaOriginalHeaders { get; } = new();

    internal MakabaUboachanWaveFixtures()
    {
        using DesktopPluginFixtures generated = new();
        Originals = [generated.Landscape, generated.Portrait];
    }

    internal HttpClient Client() => new(this, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string uri = request.RequestUri?.AbsoluteUri ?? "missing";
        Requests.Enqueue(uri);
        if (!RejectAll && request.Method == HttpMethod.Get)
        {
            if (uri == "https://2ch.hk/demo/catalog.json")
                return Task.FromResult(RedirectMetadataToOriginalOnlyHost
                    ? Redirect(request, "https://2ch.su/demo/catalog.json")
                    : Json(request, """{"threads":[{"num":123,"subject":"Synthetic Makaba","comment":"<p>Catalog</p>","files_count":2}]}"""));
            if (uri == "https://uboachan.net/demo/catalog.json")
                return Task.FromResult(Json(request, """[{"page":1,"threads":[{"no":123,"sub":"Synthetic Uboachan","com":"<p>Catalog</p>","images":2}]}]"""));
            if (uri == "https://2ch.hk/demo/res/123.json") return Task.FromResult(Json(request, Makaba()));
            if (uri == "https://uboachan.net/demo/res/123.json") return Task.FromResult(Json(request, Uboachan()));
            for (int slot = 0; slot < Originals.Length; slot++)
            {
                string path = "/demo/src/123/file-" + slot + ".png";
                if (uri == "https://2ch.hk" + path)
                    return Task.FromResult(Redirect(request, "https://" + OriginalRedirectHost + path));
                if (InterruptMakabaOriginal && slot == 1 && uri == "https://2ch.su" + path)
                    return Task.FromResult(InterruptedMakabaResponse(request, Originals[slot]));
                if (uri == "https://2ch.su" + path || uri == "https://uboachan.net/demo/src/file-" + slot + ".png")
                    return Task.FromResult(Response(request, Originals[slot], "image/png"));
            }
        }
        Interlocked.Increment(ref _unexpected);
        throw new InvalidOperationException("Network blocked outside Makaba/Uboachan fixture: " + uri);
    }

    private HttpResponseMessage InterruptedMakabaResponse(HttpRequestMessage request, byte[] bytes)
    {
        const string tag = "\"makaba-original\"";
        int offset = bytes.Length / 2;
        MakabaOriginalHeaders.Enqueue((request.Headers.Range?.ToString(), request.Headers.IfRange?.ToString()));
        if (Interlocked.Increment(ref _makabaTransfers) == 1)
        {
            var interrupted = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
            try
            {
                interrupted.Headers.ETag = new(tag);
                interrupted.Content = CreateInterruptedContent(bytes, offset);
                return interrupted;
            }
            catch
            {
                interrupted.Dispose();
                throw;
            }
        }
        bool partial = !IgnoreMakabaRange && request.Headers.Range?.Ranges.Single().From == offset
            && request.Headers.IfRange?.EntityTag?.Tag == tag;
        HttpResponseMessage response = Response(request, partial ? bytes[offset..] : bytes, "image/png");
        response.Headers.ETag = new(tag);
        if (partial)
        {
            response.StatusCode = HttpStatusCode.PartialContent;
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, bytes.Length - 1, bytes.Length);
        }
        return response;
    }

    private static StreamContent CreateInterruptedContent(byte[] bytes, int offset)
    {
        // Set up headers before handing the content (and its stream) to the response.
        var body = new InterruptedBody(bytes[..offset]);
        StreamContent content;
        try { content = new StreamContent(body); }
        catch { body.Dispose(); throw; }
        try
        {
            content.Headers.ContentLength = bytes.Length;
            content.Headers.ContentType = new("image/png");
            return content;
        }
        catch { content.Dispose(); throw; }
    }

    private sealed class InterruptedBody(byte[] prefix) : MemoryStream(prefix)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = await base.ReadAsync(buffer, cancellationToken);
            if (count > 0) return count;
            await Task.Yield();
            throw new HttpIOException(HttpRequestError.ResponseEnded, "Synthetic Makaba body ended early.");
        }
    }

    private string Makaba() => JsonSerializer.Serialize(new { current_thread = 123, threads = new[] { new { posts = new object[]
    {
        new { num = 123, parent = 0, board = "demo", subject = "Synthetic Makaba", comment = "<p>Opening</p>",
            files = Enumerable.Range(0, 2).Select(slot => new
            {
                path = "/demo/src/123/file-" + slot + ".png", name = "file-" + slot + ".png", fullname = "original-" + slot + ".png",
                md5 = CorruptExpectedHash && slot == 1 ? new string('0', 32) : Convert.ToHexString(MD5.HashData(Originals[slot])).ToLowerInvariant(),
                size = slot == 0 ? 24.50m : 0m
            }).ToArray() },
        new { num = 124, parent = 123, comment = "<p>Reply</p>", files = Array.Empty<object>() }
    } } } });

    private string Uboachan() => JsonSerializer.Serialize(new { posts = new object[]
    {
        new { no = 123, resto = 0, sub = "Synthetic Uboachan", com = "<p>Opening</p>",
            tim = "file-0", ext = ".png", filename = "", fsize = Originals[0].Length,
            md5 = Convert.ToBase64String(MD5.HashData(Originals[0])), extra_files = new[]
            {
                new { tim = "file-1", ext = ".png", filename = "original-1", fsize = Originals[1].Length,
                    md5 = CorruptExpectedHash ? Convert.ToBase64String(new byte[20]) : Convert.ToBase64String(SHA1.HashData(Originals[1])) }
            } },
        new { no = 124, resto = 123, com = "<p>Reply</p>" }
    } });

    private static HttpResponseMessage Json(HttpRequestMessage request, string text) => Response(request, Encoding.UTF8.GetBytes(text), "application/json");
    private static HttpResponseMessage Response(HttpRequestMessage request, byte[] bytes, string contentType)
    {
        HttpResponseMessage response = new(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(bytes) };
        response.Content.Headers.ContentType = new(contentType);
        return response;
    }
    private static HttpResponseMessage Redirect(HttpRequestMessage request, string target)
    {
        HttpResponseMessage response = new(HttpStatusCode.MovedPermanently) { RequestMessage = request, Content = new ByteArrayContent([]) };
        response.Headers.Location = new Uri(target);
        return response;
    }
}
