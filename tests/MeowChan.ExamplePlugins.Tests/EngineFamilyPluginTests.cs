using System.Buffers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using MeowChan.PluginSdk;
using MeowChan.Plugins.Examples.JschanFamily;
using MeowChan.Plugins.Examples.Kohlchan;
using MeowChan.Plugins.Examples.VichanFamily;

namespace MeowChan.ExamplePlugins.Tests;

/// <summary>
/// One engine-family plugin serves several sites. Source IDs are persistent identities (watches, archives,
/// rules and per-source permissions use them), so the former single-site plugins keep their exact declarations.
/// </summary>
public sealed class EngineFamilyPluginTests
{
    public static TheoryData<string> LegacyVichanSites => new() { "lainchan", "leftypol", "sushichan", "uboachan", "wizchan" };
    public static TheoryData<string> FormerSingleSiteSources => new() { "lainchan", "leftypol", "sushichan", "uboachan", "wizchan", "zzzchan" };
    public static TheoryData<string> AllSites => new() { "lainchan", "leftypol", "sushichan", "uboachan", "wizchan", "zzzchan", "dobrochan" };

    [Fact]
    public void FamiliesDeclareExactlyTheRegisteredSiteIdentities()
    {
        PluginDescription vichan = new VichanFamilyPlugin().Describe();
        PluginDescription jschan = new JschanFamilyPlugin().Describe();
        Assert.Equal("meowchan.source.vichan", vichan.PluginId);
        Assert.Equal("meowchan.source.jschan", jschan.PluginId);
        Assert.Equal(new[] { "lainchan", "leftypol", "sushichan", "uboachan", "wizchan", "dobrochan" }, vichan.Sources.Select(source => source.SourceId));
        Assert.Equal(new[] { "zzzchan" }, jschan.Sources.Select(source => source.SourceId));
        Assert.Equal(new[] { "Lainchan", "Leftypol", "SushiChan", "Uboachan", "Wizchan", "Dobrochan Refuge" }, vichan.Sources.Select(source => source.Name));
        Assert.Equal("ZZZchan", Assert.Single(jschan.Sources).Name);
        // Both families together with an unrelated single-site plugin are free of identity and route conflicts.
        Assert.Empty(SdkValidation.ValidateDescriptions([vichan, jschan, new KohlchanPlugin().Describe()]));
        foreach (PluginDescription description in new[] { vichan, jschan })
        {
            Assert.Empty(description.Settings.Fields);
            Assert.All(description.Sources, source =>
            {
                // Each site keeps its own host: no family-wide or cross-site transport grant.
                HttpHostDeclaration host = Assert.Single(source.HttpHosts);
                Assert.Equal(source.BaseUri.Host, host.Host);
                Assert.All(source.Routes, route => Assert.Equal(host.Host, route.Host));
                InformationEntry site = Assert.Single(description.Information, entry => entry.SourceId == source.SourceId);
                Assert.Equal(source.Name, site.Label);
                Assert.Contains(host.Host, site.Value);
            });
        }
        Assert.Equal(1, typeof(VichanFamilyPlugin).Assembly.GetExportedTypes().Length);
        Assert.Equal(1, typeof(JschanFamilyPlugin).Assembly.GetExportedTypes().Length);
    }

    [Theory]
    [MemberData(nameof(FormerSingleSiteSources))]
    public void EverySiteKeepsItsFormerSingleSiteDeclarationByteForByte(string sourceId)
    {
        // The literal declarations of the former single-site plugins (1.0.2/1.0.3), kept here as the
        // stable-identity contract: ID, name, origin, capabilities, routes, hosts, order and maturity.
        SourceCapabilities capabilities = SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia;
        SettingsSchema empty = new SettingsSchema("1", Array.Empty<SettingDefinition>());
        SourceDescription Legacy(string id, string name, string host, UrlRoute[] routes, SourceMaturity maturity) =>
            new SourceDescription(id, name, new Uri("https://" + host + "/"), capabilities, routes,
                [new HttpHostDeclaration(host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)], empty, PostOrderKind.DecimalPostId) { Maturity = maturity };
        UrlRoute Board(string host) => new UrlRoute(SourceResourceKind.Board, host, "/{board}/", IsCanonical: true);
        UrlRoute Index(string host) => new UrlRoute(SourceResourceKind.Board, host, "/{board}/index.html", AllowTrailingSlash: false);
        UrlRoute Thread(string host, string path = "/{board}/res/{thread}.html") =>
            new UrlRoute(SourceResourceKind.Thread, host, path, IsCanonical: true, AllowTrailingSlash: false) { ThreadIdentifierKind = RouteIdentifierKind.Decimal };
        SourceDescription expected = sourceId switch
        {
            "lainchan" => Legacy("lainchan", "Lainchan", "lainchan.org", [Board("lainchan.org"),
                new UrlRoute(SourceResourceKind.Thread, "lainchan.org", "/{board}/res/{thread}.html", IsCanonical: true, AllowTrailingSlash: false)], SourceMaturity.Unspecified),
            "leftypol" => Legacy("leftypol", "Leftypol", "leftypol.org", [Board("leftypol.org"), Thread("leftypol.org")], SourceMaturity.Experimental),
            "sushichan" => Legacy("sushichan", "SushiChan", "sushigirl.cafe", [Board("sushigirl.cafe"), Thread("sushigirl.cafe")], SourceMaturity.Experimental),
            "uboachan" => Legacy("uboachan", "Uboachan", "uboachan.net", [Board("uboachan.net"), Thread("uboachan.net")], SourceMaturity.Experimental),
            "wizchan" => Legacy("wizchan", "Wizchan", "wizchan.org", [Board("wizchan.org"), Index("wizchan.org"), Thread("wizchan.org"),
                new UrlRoute(SourceResourceKind.Thread, "wizchan.org", "/{board}/archive/res/{thread}.html", AllowTrailingSlash: false)
                    { ThreadIdentifierKind = RouteIdentifierKind.Decimal }], SourceMaturity.Experimental),
            "zzzchan" => Legacy("zzzchan", "ZZZchan", "zzzchan.xyz", [Board("zzzchan.xyz"), Index("zzzchan.xyz"), Thread("zzzchan.xyz", "/{board}/thread/{thread}.html")], SourceMaturity.Experimental),
            _ => throw new ArgumentOutOfRangeException(nameof(sourceId))
        };
        Assert.Equal(Encoding.UTF8.GetString(SdkJson.Serialize(expected)), Encoding.UTF8.GetString(SdkJson.Serialize(Site(sourceId).Source)));
    }

    [Theory]
    [MemberData(nameof(AllSites))]
    public async Task EachSiteReadsItsThreadFixtureThroughTheFamilyOnItsOwnHost(string sourceId)
    {
        (ISourcePlugin plugin, SourceDescription source) = Site(sourceId);
        Http http = new(File.ReadAllBytes(Fixture(sourceId, "thread")));
        ThreadReadRequest request = new(new SourceThreadId(sourceId, "demo", "123"));
        ThreadSnapshot result = Assert.IsType<ThreadSnapshot>(await plugin.ReadThreadAsync(request, Context(sourceId, http)));
        Assert.Empty(SdkValidation.ValidateThreadResult(request, result, source));
        Assert.Equal(sourceId, result.Snapshot.Thread.SourceId);
        Assert.Equal("123", result.Snapshot.Posts[0].PostId);
        Assert.StartsWith(source.BaseUri.AbsoluteUri + "demo/", result.Snapshot.Url.AbsoluteUri);
        Assert.All(result.Snapshot.Posts.SelectMany(post => post.Attachments ?? []).Where(file => file.Url is not null),
            file => Assert.Equal(source.BaseUri.Host, file.Url!.Host));
        HostHttpRequest sent = Assert.Single(http.Requests);
        Assert.Equal(sourceId, sent.SourceId);
        Assert.Equal(source.BaseUri.Host, sent.Url.Host);
    }

    [Theory]
    [MemberData(nameof(AllSites))]
    public async Task EachSiteReadsItsCatalogFixtureThroughTheFamily(string sourceId)
    {
        (ISourcePlugin plugin, SourceDescription source) = Site(sourceId);
        Http http = new(File.ReadAllBytes(Fixture(sourceId, "catalog")));
        CatalogReadRequest request = new(new SourceBoardId(sourceId, "demo"));
        CatalogSnapshot result = Assert.IsType<CatalogSnapshot>(await plugin.ReadCatalogAsync(request, Context(sourceId, http)));
        Assert.Empty(SdkValidation.ValidateCatalogResult(request, result, source));
        Assert.NotEmpty(result.Snapshot.Threads);
        Assert.All(result.Snapshot.Threads, thread => Assert.Equal(sourceId, thread.Id.SourceId));
        Assert.Equal(source.BaseUri.AbsoluteUri + "demo/catalog.json", Assert.Single(http.Requests).Url.AbsoluteUri);
    }

    [Fact]
    public async Task DobrochanKeepsThePrefixAndTheDeletedSlotAcrossThreadAndCatalog()
    {
        const string prefix = "https://rf.dobrochan.net/vichan/demo/";
        SourceThreadId id = new("dobrochan", "demo", "123");
        (ISourcePlugin plugin, SourceDescription source) = Site(id.SourceId);
        Assert.Equal(SourceMaturity.Experimental, source.Maturity);
        Assert.Equal("https://rf.dobrochan.net/vichan/", source.BaseUri.AbsoluteUri);
        Assert.Equal(new HttpHostDeclaration("rf.dobrochan.net", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia),
            Assert.Single(source.HttpHosts));

        Http threadHttp = new(File.ReadAllBytes(Fixture(id.SourceId, "thread")));
        ThreadSnapshot thread = Assert.IsType<ThreadSnapshot>(await plugin.ReadThreadAsync(new(id), Context(id.SourceId, threadHttp)));
        Assert.Equal(prefix + "res/123.json", Assert.Single(threadHttp.Requests).Url.AbsoluteUri);
        Assert.Equal(prefix + "res/123.html", thread.Snapshot.Url.AbsoluteUri);
        Assert.Equal(new[] { "123", "124" }, thread.Snapshot.Posts.Select(post => post.PostId));
        Assert.Null(thread.Snapshot.Posts[1].Attachments);
        Assert.Collection(thread.Snapshot.Posts[0].Attachments!,
            first => Assert.Equal((0, "123-0", prefix + "src/1700000000000-0.png", 125L, "AAAAAAAAAAAAAAAAAAAAAA=="),
                (first.Position, first.MediaId, first.Url?.AbsoluteUri, first.ExpectedSize.GetValueOrDefault(), first.ExpectedMd5)),
            deleted => Assert.Equal(new SourceAttachment(1, null, IsDeleted: true), deleted),
            last => Assert.Equal((2, "123-2", prefix + "src/1700000000000-2.png"),
                (last.Position, last.MediaId, last.Url?.AbsoluteUri)));

        Http catalogHttp = new(File.ReadAllBytes(Fixture(id.SourceId, "catalog")));
        CatalogSnapshot catalog = Assert.IsType<CatalogSnapshot>(
            await plugin.ReadCatalogAsync(new(new SourceBoardId(id.SourceId, id.BoardId)), Context(id.SourceId, catalogHttp)));
        Assert.Equal(prefix + "catalog.json", Assert.Single(catalogHttp.Requests).Url.AbsoluteUri);
        Assert.Equal(new[] { prefix + "res/123.html", prefix + "res/120.html" }, catalog.Snapshot.Threads.Select(row => row.Url.AbsoluteUri));
        Assert.False(catalog.Snapshot.IsComplete);
    }

    [Fact]
    public async Task DobrochanAdapterRequiresCanonicalRequestAndPayloadIdentities()
    {
        const string sourceId = "dobrochan";
        (ISourcePlugin plugin, _) = Site(sourceId);
        Http unused = new([]);
        ThreadFailure invalidRequest = Assert.IsType<ThreadFailure>(await plugin.ReadThreadAsync(
            new(new SourceThreadId(sourceId, "demo", "000123")), Context(sourceId, unused)));
        Assert.Equal("invalid_resource", invalidRequest.Failure.Code);
        Assert.Empty(unused.Requests);

        Http paddedPayload = new("""{"posts":[{"no":"000123","resto":0}]}"""u8.ToArray());
        ThreadFailure invalidPayload = Assert.IsType<ThreadFailure>(await plugin.ReadThreadAsync(
            new(new SourceThreadId(sourceId, "demo", "123")), Context(sourceId, paddedPayload)));
        Assert.Equal("invalid_payload", invalidPayload.Failure.Code);
        Assert.Equal("https://rf.dobrochan.net/vichan/demo/res/123.json", Assert.Single(paddedPayload.Requests).Url.AbsoluteUri);
    }

    [Fact]
    public async Task DobrochanOnlyAcceptsNotFoundAndValidatorsFromThePrefixedEndpoint()
    {
        SourceThreadId id = new("dobrochan", "demo", "123");
        (ISourcePlugin plugin, _) = Site(id.SourceId);
        SourceValidators validators = new(EntityTag: "\"fixture\"");
        ThreadReadRequest accepted = new(id, validators, HasSnapshot: true);
        Http conditional = new([], statusCode: 304);
        Assert.Equal(validators, Assert.IsType<ThreadUnchanged>(
            await plugin.ReadThreadAsync(accepted, Context(id.SourceId, conditional))).Validators);
        Assert.Equal(validators, Assert.Single(conditional.Requests).Validators);

        ThreadReadRequest firstRead = new(id);
        Http missing = new([], statusCode: 404);
        Assert.IsType<ThreadNotFound>(await plugin.ReadThreadAsync(firstRead, Context(id.SourceId, missing)));
        Http wrongPath = new([], statusCode: 404, finalUri: new Uri("https://rf.dobrochan.net/demo/res/123.json"));
        Assert.Equal("unexpected_endpoint", Assert.IsType<ThreadFailure>(
            await plugin.ReadThreadAsync(firstRead, Context(id.SourceId, wrongPath))).Failure.Code);
    }

    [Theory]
    [MemberData(nameof(LegacyVichanSites))]
    public async Task FormerVichanSitesKeepTheirHandlingOfTheUboachanFixture(string sourceId)
    {
        // Of the original five sites, Uboachan interprets both the MD5-or-SHA-1 digest and the ext:"deleted" slot.
        (ISourcePlugin plugin, _) = Site(sourceId);
        ThreadReadRequest request = new(new SourceThreadId(sourceId, "demo", "123"));
        ThreadReadResult result = await plugin.ReadThreadAsync(request, Context(sourceId, new Http(File.ReadAllBytes(Fixture("uboachan", "thread")))));
        if (sourceId == "leftypol")
        {
            // Leftypol reads files[]; the classic tim/ext fields are not attachments there.
            Assert.Null(Assert.IsType<ThreadSnapshot>(result).Snapshot.Posts[0].Attachments);
            return;
        }
        if (sourceId != "uboachan")
        {
            // These sites require a valid provider token in the slot.
            Assert.Equal("invalid_payload", Assert.IsType<ThreadFailure>(result).Failure.Code);
            return;
        }
        SourceAttachment[] files = Assert.IsType<ThreadSnapshot>(result).Snapshot.Posts[0].Attachments!.ToArray();
        Assert.Null(files[0].OriginalFileName);
        Assert.Equal("AAAAAAAAAAAAAAAAAAAAAAAAAAA=", files[1].ExpectedSha1);
        Assert.Null(files[1].ExpectedMd5);
        Assert.True(files[2].IsDeleted);
    }

    [Fact]
    public void VichanStopsBetweenExtraFilesWhenCancelledDuringTheFirstFile()
    {
        SourceThreadId thread = new("uboachan", "demo", "123");
        AssertCancellationInsideParser(typeof(VichanFamilyPlugin), thread.SourceId, "ClassicAttachments",
            """{"extra_files":[{"tim":"../","ext":".png"},{"tim":"../","ext":".png"}]}"""u8,
            """{"extra_files":[{"tim":"123","ext":".png"},{"tim":"../","ext":".png"}]}"""u8,
            (root, token) => [thread, root, thread.ThreadId, token]);
    }

    [Theory]
    [InlineData("kohlchan")]
    [InlineData("4chan")]
    [InlineData("LAINCHAN")]
    [InlineData("")]
    public async Task AFamilyRejectsSourcesOutsideItsTableWithoutAnyRequest(string sourceId)
    {
        foreach (ISourcePlugin plugin in new ISourcePlugin[] { new VichanFamilyPlugin(), new JschanFamilyPlugin() })
        {
            Http http = new(Encoding.UTF8.GetBytes("{}"));
            Assert.Equal("invalid_resource", Assert.IsType<ThreadFailure>(await plugin.ReadThreadAsync(
                new ThreadReadRequest(new SourceThreadId(sourceId.Length == 0 ? "x" : sourceId, "demo", "123")), Context(sourceId, http))).Failure.Code);
            Assert.Equal("invalid_resource", Assert.IsType<CatalogFailure>(await plugin.ReadCatalogAsync(
                new CatalogReadRequest(new SourceBoardId(sourceId.Length == 0 ? "x" : sourceId, "demo")), Context(sourceId, http))).Failure.Code);
            Assert.Empty(http.Requests);
        }
        // A jschan site is not a vichan site and vice versa.
        Http other = new(Encoding.UTF8.GetBytes("{}"));
        Assert.IsType<ThreadFailure>(await new VichanFamilyPlugin().ReadThreadAsync(new ThreadReadRequest(new SourceThreadId("zzzchan", "demo", "123")), Context("zzzchan", other)));
        Assert.IsType<ThreadFailure>(await new JschanFamilyPlugin().ReadThreadAsync(new ThreadReadRequest(new SourceThreadId("lainchan", "demo", "123")), Context("lainchan", other)));
        Assert.Empty(other.Requests);
    }

    private static (ISourcePlugin Plugin, SourceDescription Source) Site(string sourceId)
    {
        ISourcePlugin plugin = sourceId == "zzzchan" ? new JschanFamilyPlugin() : new VichanFamilyPlugin();
        return (plugin, Assert.Single(plugin.Describe().Sources, source => source.SourceId == sourceId));
    }

    private static string Fixture(string sourceId, string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", sourceId + "-" + name + ".json");

    internal static void AssertCancellationInsideParser(Type pluginType, string sourceId, string methodName,
        ReadOnlySpan<byte> invalidFirstItem, ReadOnlySpan<byte> invalidSecondItem,
        Func<JsonElement, CancellationToken, object?[]> arguments)
    {
        const BindingFlags privateStatic = BindingFlags.NonPublic | BindingFlags.Static;
        Array sites = (Array)pluginType.GetField("Sites", privateStatic)!.GetValue(null)!;
        object site = sites.Cast<object>().Single(candidate =>
            (string)candidate.GetType().GetProperty("SourceId")!.GetValue(candidate)! == sourceId);
        MethodInfo method = pluginType.GetMethod(methodName, privateStatic)!;
        void Parse(JsonElement root, CancellationToken token) =>
            method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [site, .. arguments(root, token)], null);

        using ObservedJsonMemory control = new(invalidFirstItem.ToArray());
        using JsonDocument controlDocument = JsonDocument.Parse(control.Memory);
        int readsBeforeParsing = control.Reads;
        Assert.Throws<JsonException>(() => Parse(controlDocument.RootElement, CancellationToken.None));
        int readsUntilCancellation = control.Reads - readsBeforeParsing;
        Assert.True(readsUntilCancellation > 0);

        // The control fails while reading the first item. The second input repairs just that
        // value, so the same read cancels during the first item, before the invalid second item.
        using CancellationTokenSource cancellation = new();
        using ObservedJsonMemory observed = new(invalidSecondItem.ToArray());
        using JsonDocument document = JsonDocument.Parse(observed.Memory);
        observed.OnRead = () =>
        {
            if (--readsUntilCancellation == 0) cancellation.Cancel();
        };
        OperationCanceledException error = Assert.Throws<OperationCanceledException>(
            () => Parse(document.RootElement, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    private sealed class ObservedJsonMemory(byte[] bytes) : MemoryManager<byte>
    {
        internal int Reads { get; private set; }
        internal Action? OnRead { get; set; }

        public override Span<byte> GetSpan()
        {
            Reads++;
            OnRead?.Invoke();
            return bytes;
        }

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { }
    }

    private static PluginCallContext Context(string sourceId, IHostHttp http)
    {
        SettingsSnapshot empty = new("1", Array.Empty<SettingValue>());
        NoOtherServices none = new();
        return new(new PluginConfiguration("fixture", empty, new Dictionary<string, SettingsSnapshot> { [sourceId] = empty }), http, none, none, none);
    }

    private sealed class Http(byte[] body, int statusCode = 200, Uri? finalUri = null) : IHostHttp
    {
        internal List<HostHttpRequest> Requests { get; } = new();
        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult<HostHttpResult>(new HostHttpResponse(statusCode, finalUri ?? request.Url, new Dictionary<string, string>(), body,
                new SourceValidators(EntityTag: "\"fixture\"")));
        }
    }

    private sealed class NoOtherServices : IImageAssetReader, IPluginResources, IPluginLog
    {
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Source parsers never read original bytes.");
        public string? ResolvePath(string logicalName) => throw new InvalidOperationException("Single-file family plugins need no resources.");
        public void Write(PluginLogLevel level, string message) => throw new InvalidOperationException("Do not log source content.");
    }
}
