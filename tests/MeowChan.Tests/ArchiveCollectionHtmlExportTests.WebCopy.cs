using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using MeowChan.Archive;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed partial class ArchiveCollectionHtmlExportTests
{
    [Fact]
    public async Task SingleAndCollectionWebCopiesResolveOnlyStaticAssetsBeforeAndAfterRelocation()
    {
        const string privateQuery = "fixture-private-query";
        const string samePost = "#p-313234";
        using TempDirectory dir = new();
        using ProfileLease lease = ProfileLease.Acquire(dir.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(dir.Path, lease);
        string media = await SaveAsync(dir.Path);
        CapturedThreadSnapshot first = Snapshot(First, media,
            "<a href='#p124'>&gt;&gt;124</a> <a href='/a/thread/400#p400'>&gt;&gt;400</a>");
        await catalog.CaptureAsync(first with
        {
            Url = first.Url + "?token=" + privateQuery,
            Posts = [first.Posts[0], new CapturedPost("124", 1, PostFieldPresence.All, Html: "Reply",
                Attachments: [new CapturedAttachment(0, "missing", OriginalFileName: "absent.jpg",
                    Url: "https://stub.test/absent.jpg?token=" + privateQuery)])]
        });
        await catalog.CaptureAsync(Snapshot(Second, media));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(dir.Path);
        ArchiveHtmlExportResult single = await ArchiveHtmlExporter.ExportAsync(reader, First, Path.Combine(dir.Path, "local-single"));
        ArchiveCollectionHtmlExportResult collection = await ArchiveCollectionHtmlExporter.ExportAsync(reader,
            [First, Second], Path.Combine(dir.Path, "local-collection"));
        ArchiveHtmlExportResult text = await ArchiveHtmlExporter.ExportAsync(reader, First,
            Path.Combine(dir.Path, "local-text"), new(false));
        string threadPage = collection.Metadata!.Members[0].PagePath;
        string otherPage = collection.Metadata.Members[1].PagePath;
        string root = Path.Combine(dir.Path, "web");
        string relative = "first/exports";
        string current = Path.Combine(root, relative);
        CopyStaticFiles(single.Directory, Path.Combine(current, "single"));
        CopyStaticFiles(collection.Directory, Path.Combine(current, "collection"));
        CopyStaticFiles(text.Directory, Path.Combine(current, "text"));

        using HttpListener server = StartStaticListener(out string address);
        using CancellationTokenSource shutdown = new();
        Task serve = ServeStaticFilesAsync(server, root, shutdown.Token);
        using HttpClientHandler handler = new() { UseProxy = false };
        using HttpClient http = new(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            for (int visit = 0; visit < 2; visit++)
            {
                var location = new Uri(address + relative + "/");
                Dictionary<Uri, string> one = await WalkStaticCopyAsync(http, new Uri(location, "single/"), privateQuery, expectMedia: true);
                Dictionary<Uri, string> many = await WalkStaticCopyAsync(http, new Uri(location, "collection/"), privateQuery, expectMedia: true);
                Dictionary<Uri, string> noMedia = await WalkStaticCopyAsync(http, new Uri(location, "text/"), privateQuery, expectMedia: false);
                string singlePage = Assert.Single(one).Value;
                string textPage = Assert.Single(noMedia).Value;
                string index = many[new Uri(location, "collection/index.html")];
                string renderedThread = many[new Uri(location, "collection/" + threadPage)];
                Assert.Contains("class=\"quote\" href=\"" + samePost + "\"", singlePage);
                Assert.Contains("<summary>Attachment omissions</summary>", singlePage);
                Assert.Contains("Saved media unavailable (1)", singlePage);
                Assert.Contains("href=\"" + samePost + "\">No. 124</a>", singlePage);
                Assert.Contains("Media omitted by export choice (2)", textPage);
                Assert.Contains("href=\"" + threadPage + samePost + "\">4chan /g/ 123", index);
                Assert.Contains("class=\"quote\" href=\"" + Path.GetFileName(otherPage) + "#p-343030\"", renderedThread);
                if (visit == 0)
                {
                    relative = "another/deep/renamed web";
                    string relocated = Path.Combine(root, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(relocated)!);
                    Directory.Move(current, relocated);
                }
            }
        }
        finally
        {
            shutdown.Cancel();
            await serve;
            server.Stop();
        }
        var singleLocal = await ArchiveHtmlExporter.InspectAsync(single.Directory, First);
        var collectionLocal = await ArchiveCollectionHtmlExporter.InspectAsync(collection.Directory);
        Assert.Contains(privateQuery, singleLocal.Metadata.SourceUrl);
        Assert.Contains(privateQuery, collectionLocal.Metadata.Members[0].SourceUrl);
        Assert.False(singleLocal.RequiresBackup);
        Assert.False(collectionLocal.RequiresBackup);
    }

    [Fact]
    public async Task MediaOnlyThreadCannotPublishAnotherThreadsOriginalFromSharedRoot()
    {
        using TempDirectory dir = new();
        using ProfileLease lease = ProfileLease.Acquire(dir.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(dir.Path, lease);
        string media = await SaveAsync(dir.Path, Second);
        await catalog.RegisterThreadAsync(new(First, "https://boards.4chan.org/g/thread/123", "Media only", media, false));
        await catalog.CaptureAsync(Snapshot(Second, media));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(dir.Path);
        ArchiveHtmlExportResult export = await ArchiveHtmlExporter.ExportAsync(reader, First, Path.Combine(dir.Path, "single"));
        Assert.Equal(0, export.FileCount);
        Assert.DoesNotContain("href=\"media/", await File.ReadAllTextAsync(export.IndexPath));
        Assert.Contains("Media with no verifiable link to this thread were left out.", Assert.Single(export.Warnings));
    }

    private static void CopyStaticFiles(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in new[] { "index.html", "style.css", "meowchan-cats.png" })
            File.Copy(Path.Combine(source, file), Path.Combine(destination, file));
        foreach ((string folder, string pattern) in new[] { ("threads", "*.html"), ("media", "*") })
        {
            string directory = Path.Combine(source, folder);
            if (!Directory.Exists(directory)) continue;
            foreach (string file in Directory.EnumerateFiles(directory, pattern))
            {
                Directory.CreateDirectory(Path.Combine(destination, folder));
                File.Copy(file, Path.Combine(destination, folder, Path.GetFileName(file)));
            }
        }
    }

    private static async Task<Dictionary<Uri, string>> WalkStaticCopyAsync(HttpClient client, Uri root, string privateQuery, bool expectMedia)
    {
        var pages = new Dictionary<Uri, string>();
        var assets = new HashSet<Uri>();
        Queue<Uri> next = new();
        next.Enqueue(new Uri(root, "index.html"));
        while (next.TryDequeue(out Uri? page))
        {
            if (pages.ContainsKey(page)) continue;
            string html = await client.GetStringAsync(page);
            pages.Add(page, html);
            Assert.DoesNotContain(privateQuery, html);
            foreach (Match attribute in Regex.Matches(html, "\\b(?:href|src)=\"([^\"]+)\""))
            {
                string link = WebUtility.HtmlDecode(attribute.Groups[1].Value);
                if (link == HtmlExportChrome.CreditUrl) continue;
                Assert.False(Uri.TryCreate(link, UriKind.Absolute, out _));
                Uri target = new(page, link);
                Assert.True(root.IsBaseOf(target), link);
                Assert.Empty(target.Query);
                Uri file = new UriBuilder(target) { Fragment = "" }.Uri;
                if (file.AbsolutePath.EndsWith(".html", StringComparison.Ordinal))
                {
                    if (target.Fragment.Length > 0)
                        Assert.Contains("id=\"" + target.Fragment[1..] + "\"", file == page ? html : await client.GetStringAsync(file));
                    next.Enqueue(file);
                }
                else if (assets.Add(file))
                {
                    byte[] content = await client.GetByteArrayAsync(file);
                    if (file.AbsolutePath.Contains("/media/", StringComparison.Ordinal)) Assert.Equal(Bytes, content);
                    else Assert.NotEmpty(content);
                }
            }
        }
        Assert.Contains(new Uri(root, "style.css"), assets);
        Assert.Contains(new Uri(root, "meowchan-cats.png"), assets);
        Assert.Equal(expectMedia, assets.Any(asset => asset.AbsolutePath.Contains("/media/", StringComparison.Ordinal)));
        foreach (string receipt in new[] { ArchiveExportMetadataFile.Name, ArchiveCollectionExportMetadataFile.Name })
        {
            using HttpResponseMessage response = await client.GetAsync(new Uri(root, receipt), HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.True(response.Headers.ConnectionClose is true);
            Assert.Equal(0L, response.Content.Headers.ContentLength);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        }
        return pages;
    }

    private static HttpListener StartStaticListener(out string address)
    {
        for (int attempt = 0; ; attempt++)
        {
            using TcpListener port = new(IPAddress.Loopback, 0);
            port.Start();
            address = $"http://127.0.0.1:{((IPEndPoint)port.LocalEndpoint).Port}/";
            port.Stop();
            HttpListener server = new();
            server.Prefixes.Add(address);
            try { server.Start(); return server; }
            catch (HttpListenerException)
            {
                server.Close();
                if (attempt >= 9) throw;
            }
        }
    }

    private static async Task ServeStaticFilesAsync(HttpListener server, string root, CancellationToken shutdown)
    {
        while (!shutdown.IsCancellationRequested)
        {
            HttpListenerContext request;
            try
            {
                // Stop can cancel a pending accept, but must not interrupt an accepted response.
                using CancellationTokenRegistration stopOnShutdown = shutdown.Register(server.Stop);
                request = await server.GetContextAsync();
            }
            catch (HttpListenerException) when (shutdown.IsCancellationRequested) { return; }
            catch (InvalidOperationException) when (shutdown.IsCancellationRequested) { return; }
            HttpListenerResponse response = request.Response;
            try
            {
                // One request per connection. Advertise the close before the client can reuse it.
                response.KeepAlive = false;
                string relative = Uri.UnescapeDataString(request.Request.Url!.AbsolutePath).TrimStart('/');
                string path = Path.GetFullPath(Path.Combine(root, relative));
                if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path))
                {
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                    response.ContentLength64 = 0;
                }
                else
                {
                    byte[] content = await File.ReadAllBytesAsync(path, CancellationToken.None);
                    response.ContentType = Path.GetExtension(path) switch
                    {
                        ".html" => "text/html; charset=utf-8",
                        ".css" => "text/css",
                        ".png" => "image/png",
                        _ => "application/octet-stream"
                    };
                    response.ContentLength64 = content.Length;
                    await response.OutputStream.WriteAsync(content, CancellationToken.None);
                }
                response.Close();
            }
            finally
            {
                // Abort is a no-op after Close, unlike IDisposable.Dispose on Unix.
                response.Abort();
            }
        }
    }
}
