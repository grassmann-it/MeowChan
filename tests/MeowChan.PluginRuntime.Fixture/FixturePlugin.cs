using System.Text.Json;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Fixture;

public sealed class FixturePlugin : ISourcePlugin, IBooruSourcePlugin, IImageFilterPlugin, IPluginSettingsValidator, ITaggerPlugin
{
    public const string EnvironmentProbeVariable = "MEOWCHAN_CREDENTIAL_WORKER_TEST_CANARY";

    private static string EnvironmentProbe => Environment.GetEnvironmentVariable(EnvironmentProbeVariable) ?? "Worker environment is clean";

    internal const string HangingTagger = "fixture-tagger-hang";
    public const string TaggerKey = "fixture-cpu";
    public const string ModelId = "fixture-model";
    public const string Revision = "fixture-1";
    public const string License = "CC0-1.0";
    public static readonly string ModelSha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData([204]));

    public Task<IReadOnlyList<FieldValidationError>> ValidateSettingsAsync(SettingsValidationRequest request, PluginCallContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FieldValidationError>>(request.SourceId == "malformed" ? [new(null!, "bad", "Bad result")] : []);
    public PluginDescription Describe() => new("fixture", "Fixture", "1.0.0", SdkContract.Version, EnvironmentProbe,
        [new("fixture", "Fixture", new("https://fixture.test/"), SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog,
            [new(SourceResourceKind.Thread, "fixture.test", "/{board}/thread/{thread}", IsCanonical: true), new(SourceResourceKind.Board, "fixture.test", "/{board}", IsCanonical: true)],
            [new("fixture.test", HttpHostPurpose.Metadata)], new("1", [])),
         // Id "danbooru": the booru host sends only for a source with a host-owned endpoint profile (41072779).
         new("danbooru", "Fixture booru", new("https://booru.fixture.test/"), SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews, [],
            [new("booru.fixture.test", HttpHostPurpose.Metadata), new("media.fixture.test", HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia)], new("1", []))],
        [new("bytes", "Bytes", "Reads actual staged bytes", FilterDataAccess.OriginalImage | FilterDataAccess.CandidateMetadata, new("1", []), ["image/png"])],
        new("1", []), [])
    {
        Taggers = [new(TaggerKey, "Fixture CPU", "Exercises the local model and image resources", TaggerContract.Version,
            TaggerMediaKind.Image, ["image/png"], [new(ModelId, Revision, License, 1, ModelSha256)], new("1", []))]
    };

    public async Task<TaggerBatchResult> TagAsync(TaggerBatchRequest request, PluginCallContext context,
        IProgress<TaggerBatchProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        string manifestPath = context.Resources.ResolvePath("model-manifest") ?? throw new InvalidDataException();
        using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath, cancellationToken));
        string tag = manifest.RootElement.GetProperty("tags")[0].GetProperty("name").GetString()!;
        string weightsPath = context.Resources.ResolvePath("model-weights") ?? throw new InvalidDataException();
        byte[] weights = await File.ReadAllBytesAsync(weightsPath, cancellationToken);

        List<TaggerItemResult> results = [];
        foreach (TaggerMediaInput item in request.Items)
        {
            if (item.PixelWidth == 2)
            {
                // Exercise the host's hard cancellation path with a worker that ignores the cancellation frame.
                string marker = Path.Combine(Environment.CurrentDirectory, HangingTagger);
                File.WriteAllText(marker + ".pending", Environment.ProcessId.ToString());
                File.Move(marker + ".pending", marker);
                await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);
            }
            ImageAssetChunk image = await context.Images.ReadImageAsync(item.AssetToken, 0, 1, cancellationToken);
            double score = weights.Single() * image.Bytes.Single() / (255d * 255d);
            results.Add(new(item.ItemId, TaggerItemOutcome.Tagged, [new(tag, TaggerTagCategory.General, score)]));
        }
        return new(request.TaggerKey, request.BatchId, new(ModelId, Revision, ModelSha256, "fixture-cpu"), results);
    }
    public Task<CatalogReadResult> ReadCatalogAsync(CatalogReadRequest request, PluginCallContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<CatalogReadResult>(new CatalogSnapshot(new(request.Board, [new(new("fixture", request.Board.BoardId, "1"), new("https://fixture.test/b/thread/1"))], true)));
    public async Task<ThreadReadResult> ReadThreadAsync(ThreadReadRequest request, PluginCallContext context, CancellationToken cancellationToken = default)
    {
        if (TryParseTemporaryDirective(request.Thread.ThreadId, "temp-short-", out int shortBytes, out _))
        {
            File.WriteAllBytes(Path.Combine(Environment.CurrentDirectory, "short-" + Guid.NewGuid().ToString("N") + ".bin"), new byte[shortBytes]);
            return Snapshot(request, shortBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (TryParseTemporaryDirective(request.Thread.ThreadId, "temp-idle-worker-", out int idleBytes, out string? idleGate) && idleGate != null)
        {
            StartIdleWorkerWrite(Environment.CurrentDirectory, idleGate, idleBytes);
            return Snapshot(request, "scheduled");
        }
        if (TryParseTemporaryDirective(request.Thread.ThreadId, "spawn-temp-", out int childBytes, out string? childGate) && childGate != null)
            return Snapshot(request, StartIdleChild(childBytes, childGate).ToString(System.Globalization.CultureInfo.InvariantCulture));
        switch (request.Thread.ThreadId)
        {
            case "spawn":
                System.Diagnostics.ProcessStartInfo child = new(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                child.ArgumentList.Add(typeof(FixturePlugin).Assembly.Location); child.ArgumentList.Add("child");
                return Snapshot(request, System.Diagnostics.Process.Start(child)!.Id.ToString());
            case "memory": GC.KeepAlive(new byte[1024 * 1024 * 1024]); break;
            case "crash": Environment.Exit(71); break;
            case "hang": await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None); break;
            case "cancel": await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); break;
            case "worker-environment":
                context.Log.Write(PluginLogLevel.Information, EnvironmentProbe);
                return Snapshot(request, EnvironmentProbe);
            case "stdout": Console.WriteLine("plugin wrote stdout"); break;
            case "logs": for (int i = 0; i < 2000; i++) context.Log.Write(PluginLogLevel.Information, new string('x', 2048)); break;
            case "wrong": return new ThreadNotFound(new("fixture", "b", "other"), 404);
            case "large": return Snapshot(request, new string('x', 17 * 1024 * 1024));
            case "background":
            case "background-crash":
                _ = context.Http.SendAsync(new("fixture", HostHttpMethod.Get, new("https://fixture.test/background")), cancellationToken);
                // Finish only after the host confirms that the background request is outstanding.
                await context.Http.SendAsync(new("fixture", HostHttpMethod.Get, new("https://fixture.test/background-started")), cancellationToken);
                if (request.Thread.ThreadId == "background-crash") Environment.Exit(71);
                return Snapshot(request, "finished");
            case "http":
                HostHttpResult result = await context.Http.SendAsync(new("fixture", HostHttpMethod.Get, new("https://fixture.test/api")), cancellationToken);
                return result switch
                {
                    HostHttpDeferred deferred => new ThreadDeferred(request.Thread, deferred.RetryAt, deferred.ReasonCode),
                    HostHttpResponse response => Snapshot(request, System.Text.Encoding.UTF8.GetString(response.Body)),
                    _ => new ThreadFailure(request.Thread, new("http", "Host HTTP failed."))
                };
            case "resource": return Snapshot(request, File.ReadAllText(context.Resources.ResolvePath("fixture-data")!));
            case "temp": File.WriteAllBytes(Path.Combine(Environment.CurrentDirectory, "overflow.bin"), new byte[2 * 1024 * 1024]); await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); break;
        }
        return Snapshot(request, "post bytes");
    }
    public Task<BooruSearchResult> SearchPostsAsync(BooruSearchRequest request, PluginCallContext context, CancellationToken cancellationToken = default)
    {
        const string burst = "http-burst-";
        if (request.Query.StartsWith(burst, StringComparison.Ordinal)
            && int.TryParse(request.Query[burst.Length..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int count))
            return HttpBurstAsync(request, count, context, cancellationToken);
        switch (request.Query)
        {
            case "binding-check": return CheckBooruHttpBindingAsync(request, context, cancellationToken);
            case "foreign": return Task.FromResult<BooruSearchResult>(new BooruSearchSnapshot(new(request.SourceId, request.Query, request.Page, [BooruPost(new("other", "1"))], true)));
            case "empty": return Task.FromResult<BooruSearchResult>(new BooruSearchSnapshot(new(request.SourceId, request.Query, request.Page, [], true)));
            case "deferred": return Task.FromResult<BooruSearchResult>(new BooruSearchDeferred(request.SourceId, DateTimeOffset.UtcNow.AddMinutes(1), "provider_cooldown", 429));
        }
        BooruPost[] posts = Enumerable.Range(1, 2).Select(index => BooruPost(new(request.SourceId, (request.Page * 100 + index).ToString()))).Take(request.Limit).ToArray();
        return Task.FromResult<BooruSearchResult>(new BooruSearchSnapshot(new(request.SourceId, request.Query, request.Page, posts, request.Page >= 2)));
    }
    private static async Task<BooruSearchResult> CheckBooruHttpBindingAsync(BooruSearchRequest request, PluginCallContext context,
        CancellationToken cancellationToken)
    {
        HostHttpRequest[] mismatched =
        [
            new("fixture", HostHttpMethod.Get, new("https://fixture.test/api")),
            new(request.SourceId, HostHttpMethod.Get, new("https://booru.fixture.test/posts/42.json")),
            new(request.SourceId, HostHttpMethod.Get, new("https://booru.fixture.test/posts.json?tags=other&page=1&limit=20")),
            new(request.SourceId, HostHttpMethod.Get, new("https://booru.fixture.test/posts.json?tags=binding-check&page=2&limit=20")),
            new(request.SourceId, HostHttpMethod.Get, new("https://booru.fixture.test/posts.json?tags=binding-check&page=1&limit=10")),
            new(request.SourceId, HostHttpMethod.Get, new("https://booru.fixture.test/posts.json?tags=binding-check&page=1"))
        ];
        foreach (HostHttpRequest candidate in mismatched)
            if (await context.Http.SendAsync(candidate, cancellationToken) is not HostHttpFailure { Failure.Code: "http-request" })
                return new BooruSearchFailure(request.SourceId, new("fixture", "An HTTP request escaped the operation binding."));

        HostHttpResult accepted = await context.Http.SendAsync(new(request.SourceId, HostHttpMethod.Get,
            new("https://booru.fixture.test/posts.json?limit=20&page=1&tags=binding-check")), cancellationToken);
        return accepted is HostHttpResponse { StatusCode: 200 }
            ? new BooruSearchSnapshot(new(request.SourceId, request.Query, request.Page, [], true))
            : new BooruSearchFailure(request.SourceId, new("fixture", "The authorized HTTP request was refused."));
    }

    // Sends `count` sequential host HTTP requests inside one typed booru operation. The
    // first non-200 result ends the burst and reports how many requests completed.
    private static async Task<BooruSearchResult> HttpBurstAsync(BooruSearchRequest request, int count, PluginCallContext context, CancellationToken cancellationToken)
    {
        for (int index = 0; index < count; index++)
        {
            HostHttpResult result = await context.Http.SendAsync(new(request.SourceId, HostHttpMethod.Get,
                new(FormattableString.Invariant($"https://booru.fixture.test/posts.json?tags={Uri.EscapeDataString(request.Query)}&page={request.Page}&limit={request.Limit}"))), cancellationToken);
            string? code = result switch
            {
                HostHttpResponse { StatusCode: 200 } => null,
                HostHttpFailure failure => failure.Failure.Code,
                HostHttpDeferred deferred => deferred.ReasonCode,
                _ => "http-status"
            };
            if (code != null) return new BooruSearchFailure(request.SourceId, new(code, "completed " + index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        BooruPost[] posts = Enumerable.Range(1, Math.Min(count, request.Limit)).Select(index => BooruPost(new(request.SourceId, index.ToString(System.Globalization.CultureInfo.InvariantCulture)))).ToArray();
        return new BooruSearchSnapshot(new(request.SourceId, request.Query, request.Page, posts, true));
    }
    public Task<BooruPostResult> ReadPostAsync(BooruPostRequest request, PluginCallContext context, CancellationToken cancellationToken = default) => Task.FromResult<BooruPostResult>(request.Post.PostId switch
    {
        "missing" => new BooruPostNotFound(request.Post, 404),
        "foreign" => new BooruPostSnapshot(BooruPost(new("other", request.Post.PostId))),
        _ => new BooruPostSnapshot(BooruPost(request.Post))
    });
    private static BooruPost BooruPost(BooruPostId id) => new(id, BooruFieldPresence.CreatedAt | BooruFieldPresence.Rating | BooruFieldPresence.Tags | BooruFieldPresence.Media,
        new("https://booru.fixture.test/posts/" + id.PostId), new DateTimeOffset(2026, 11, 11, 0, 0, 0, TimeSpan.Zero), BooruRating.General, "g",
        Tags: [new("fixture_tag", BooruTagCategory.General)],
        Media: [new(BooruMediaRole.Original, new("https://media.fixture.test/o/" + id.PostId + ".png"), ".png", 4, 2, 2), new(BooruMediaRole.Preview, new("https://media.fixture.test/p/" + id.PostId + ".jpg"))]);
    private static bool TryParseTemporaryDirective(string threadId, string prefix, out int bytes, out string? gate)
    {
        bytes = 0; gate = null;
        if (!threadId.StartsWith(prefix, StringComparison.Ordinal)) return false;
        string rest = threadId[prefix.Length..];
        int separator = rest.IndexOf('-');
        if (separator < 0)
            return int.TryParse(rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out bytes) && bytes > 0;
        gate = rest[(separator + 1)..];
        return gate.Length > 0 && int.TryParse(rest[..separator], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out bytes) && bytes > 0;
    }
    private static void StartIdleWorkerWrite(string workspace, string gateName, int bytes)
    {
        string gatePath = Path.Combine(Path.GetDirectoryName(workspace)!, gateName + ".go");
        _ = Task.Run(async () =>
        {
            while (!File.Exists(gatePath)) await Task.Delay(10).ConfigureAwait(false);
            string dir = Path.Combine(workspace, "idle-worker");
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, Guid.NewGuid().ToString("N") + ".bin"), new byte[bytes]).ConfigureAwait(false);
        });
    }
    private static int StartIdleChild(int bytes, string gateName)
    {
        System.Diagnostics.ProcessStartInfo child = new(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.CurrentDirectory
        };
        child.ArgumentList.Add(typeof(FixturePlugin).Assembly.Location);
        child.ArgumentList.Add("child-temp");
        child.ArgumentList.Add(bytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        child.ArgumentList.Add(gateName);
        using System.Diagnostics.Process process = System.Diagnostics.Process.Start(child)!;
        return process.Id;
    }
    private static ThreadSnapshot Snapshot(ThreadReadRequest request, string text) => new(new(request.Thread,
        new("https://fixture.test/b/thread/" + request.Thread.ThreadId), "Title", SourceThreadState.Active,
        [new("1", 0, SourceFieldPresence.Text, Text: text, TextFormat: SourceTextFormat.PlainText)]));
    public async Task<ImageFilterResult> EvaluateAsync(ImageFilterRequest request, PluginCallContext context, CancellationToken cancellationToken = default)
    {
        ImageAssetChunk chunk = await context.Images.ReadImageAsync(request.AssetToken, 0, (int)request.OriginalSize, cancellationToken);
        return new(chunk.Bytes.SequenceEqual(new byte[] { 1, 2, 3, 4 }) ? ImageFilterOutcome.Match : ImageFilterOutcome.NoMatch, "bytes");
    }
}
