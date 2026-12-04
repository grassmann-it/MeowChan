using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeowChan.PluginSdk;

namespace MeowChan.PluginSdk.Tests;

/// <summary>
/// The SDK's JSON projection and result validation keep their exact contract while doing less work per call:
/// one shared option set, field paths only for reported issues, and If-None-Match lists read in place.
/// </summary>
public sealed class SdkProjectionContractTests
{
    private static readonly string Md5 = Convert.ToBase64String(new byte[16]);

    // ---- SDK JSON --------------------------------------------------------------------------------------------

    [Fact]
    public void GoldenJsonKeepsItsExactBytes()
    {
        Assert.Equal("""{"kind":"notFound","thread":{"sourceId":"synthetic","boardId":"b","threadId":"123"},"httpStatusCode":404}""",
            Encoding.UTF8.GetString(SdkJson.Serialize<ThreadReadResult>(new ThreadNotFound(TestContracts.Thread, 404))));
        Assert.Equal("""{"outcome":"NoMatch","reasonCode":"too_small","message":null}""",
            Encoding.UTF8.GetString(SdkJson.Serialize(new ImageFilterResult(ImageFilterOutcome.NoMatch, "too_small"))));
    }

    [Fact]
    public void TenThousandPairsShareOneInternalOptionSetAndMatchTheReferenceBytes()
    {
        ThreadReadResult thread = new ThreadSnapshot(TestContracts.Snapshot(ValidPost(0), ValidPost(1)));
        BooruSearchResult page = new BooruSearchSnapshot(new("booru", "q", 1, [BooruPostOf("7")], true));
        ImageFilterResult filter = new(ImageFilterOutcome.Match, "ok", "Matched.");
        JsonSerializerOptions reference = SdkJson.CreateOptions();
        byte[] threadBytes = JsonSerializer.SerializeToUtf8Bytes(thread, reference);
        byte[] pageBytes = JsonSerializer.SerializeToUtf8Bytes(page, reference);
        byte[] filterBytes = JsonSerializer.SerializeToUtf8Bytes(filter, reference);

        FieldInfo field = Assert.Single(typeof(SdkJson).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public),
            candidate => candidate.FieldType == typeof(JsonSerializerOptions));
        Assert.True(field.IsInitOnly);
        JsonSerializerOptions shared = Assert.IsType<JsonSerializerOptions>(field.GetValue(null));

        for (int pair = 0; pair < 10_000; pair++)
        {
            switch (pair % 3)
            {
                case 0:
                    Assert.True(threadBytes.AsSpan().SequenceEqual(SdkJson.Serialize(SdkJson.Deserialize<ThreadReadResult>(threadBytes))));
                    break;
                case 1:
                    Assert.True(pageBytes.AsSpan().SequenceEqual(SdkJson.Serialize(SdkJson.Deserialize<BooruSearchResult>(pageBytes))));
                    break;
                default:
                    Assert.True(filterBytes.AsSpan().SequenceEqual(SdkJson.Serialize(SdkJson.Deserialize<ImageFilterResult>(filterBytes))));
                    break;
            }
        }

        // Still the one option set created with the type: used, therefore locked, and never handed out.
        Assert.Same(shared, field.GetValue(null));
        Assert.True(shared.IsReadOnly);
        Assert.NotSame(shared, SdkJson.CreateOptions());
    }

    [Fact]
    public void CreateOptionsReturnsIndependentInstancesThatDoNotChangeSdkBytes()
    {
        ImageFilterResult value = new(ImageFilterOutcome.Timeout, "slow");
        byte[] before = SdkJson.Serialize(value);

        JsonSerializerOptions first = SdkJson.CreateOptions();
        JsonSerializerOptions second = SdkJson.CreateOptions();
        Assert.NotSame(first, second);
        Assert.False(first.IsReadOnly);
        first.WriteIndented = true;
        first.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper;
        first.Converters.Clear();
        first.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;

        Assert.False(second.WriteIndented);
        Assert.Same(JsonNamingPolicy.CamelCase, second.PropertyNamingPolicy);
        Assert.IsType<JsonStringEnumConverter>(Assert.Single(second.Converters));
        Assert.NotEqual(before, JsonSerializer.SerializeToUtf8Bytes(value, first));
        Assert.Equal(before, JsonSerializer.SerializeToUtf8Bytes(value, second));
        Assert.Equal(before, SdkJson.Serialize(value));
        Assert.Equal(before, JsonSerializer.SerializeToUtf8Bytes(value, SdkJson.CreateOptions()));
    }

    [Theory]
    [InlineData("{\"outcome\":3,\"reasonCode\":\"x\"}")]
    [InlineData("{\"outcome\":\"Unknown\",\"reasonCode\":\"x\"}")]
    [InlineData("{\"outcome\":\"Match\"}")]
    [InlineData("{\"Outcome\":\"Match\",\"reasonCode\":\"x\"}")]
    [InlineData("{\"outcome\":\"Match\",\"reasonCode\":\"x\",\"message\":{\"nested\":1}}")]
    [InlineData("null")]
    [InlineData("{\"outcome\":\"Match\",\"reasonCode\":\"x\",")]
    public void RejectedDocumentsFailExactlyLikeTheReferenceOptions(string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        JsonException actual = Assert.Throws<JsonException>(() => SdkJson.Deserialize<ImageFilterResult>(bytes));
        JsonException? expected = null;
        try
        {
            if (JsonSerializer.Deserialize<ImageFilterResult>(bytes, SdkJson.CreateOptions()) is null)
                expected = new JsonException("An SDK document must not be null.");
        }
        catch (JsonException exception) { expected = exception; }

        Assert.NotNull(expected);
        Assert.Equal(expected.Message, actual.Message);
        Assert.Equal(expected.Path, actual.Path);
        Assert.Equal(expected.LineNumber, actual.LineNumber);
        Assert.Equal(expected.BytePositionInLine, actual.BytePositionInLine);
    }

    [Fact]
    public void NullMembersForeignFieldsAndTheByteLimitKeepTheirMeaning()
    {
        ImageFilterResult result = SdkJson.Deserialize<ImageFilterResult>(Encoding.UTF8.GetBytes(
            """{"future":[1,{"a":null}],"outcome":"Error","reasonCode":"x","message":null,"another":"y"}"""));
        Assert.Equal(new ImageFilterResult(ImageFilterOutcome.Error, "x"), result);

        byte[] oversized = new byte[SdkLimits.MaximumMetadataBytes * 2 + 1];
        JsonException limit = Assert.Throws<JsonException>(() => SdkJson.Deserialize<ImageFilterResult>(oversized));
        Assert.Equal("The SDK JSON document exceeded its byte limit.", limit.Message);
    }

    // ---- Validation: field paths -----------------------------------------------------------------------------

    [Fact]
    public void AThousandValidPostsFormNoFieldPaths()
    {
        SourcePost[] posts = Enumerable.Range(0, 1000).Select(ValidPost).ToArray();
        ThreadReadRequest request = new(TestContracts.Thread);
        ThreadReadResult result = new ThreadSnapshot(TestContracts.Snapshot(posts));
        SourceDescription source = TestContracts.Source();

        // The first run fills what the values cache themselves (parsed URL parts) and compiles the path.
        Assert.Empty(SdkValidation.ValidateThreadResult(request, result, source));
        Assert.Empty(SdkValidation.ValidateThreadResult(request, result, source));

        long before = GC.GetAllocatedBytesForCurrentThread();
        IReadOnlyList<ValidationIssue> issues = SdkValidation.ValidateThreadResult(request, result, source);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Empty(issues);
        // A post with one attachment has more than twenty checked fields, and even the shortest path of one
        // ("result.snapshot.posts[0].text") is a 74-byte string. Three such strings per post would already exceed
        // the limit; what remains is the set of seen post identities.
        Assert.True(allocated < 1000 * 3 * 74, $"Validating 1000 valid posts allocated {allocated} bytes.");
    }

    [Fact]
    public void InvalidNestedPostsReportTheirExactPathsInOrder()
    {
        SourceAttachment foreignHost = new(0, "m-1", Url: new Uri("https://elsewhere.test/1.png"))
        {
            ProviderSizeHint = new SourceSizeHint("abc", "")
        };
        SourceAttachment missingEverything = new(0, null);
        SourcePost[] posts =
        [
            ValidPost(0),
            null!,
            new SourcePost("", 1, SourceFieldPresence.None),
            new SourcePost("post-0", -1, SourceFieldPresence.Attachments, Attachments: [foreignHost, missingEverything, null!]),
            new SourcePost("post-4", 4, SourceFieldPresence.None, Subject: "undeclared")
        ];
        ThreadReadResult result = new ThreadSnapshot(TestContracts.Snapshot(posts) with { Validators = new SourceValidators("unquoted") });

        IReadOnlyList<ValidationIssue> issues = SdkValidation.ValidateThreadResult(new(TestContracts.Thread), result, TestContracts.Source());

        Assert.Equal(
        [
            ("result.snapshot.validators.entityTag", "invalid_header"),
            ("result.snapshot.posts[1]", "missing"),
            ("result.snapshot.posts[2].postId", "invalid_identity"),
            ("result.snapshot.posts[3].postId", "duplicate_post"),
            ("result.snapshot.posts[3].ordinal", "invalid_order"),
            ("result.snapshot.posts[3].attachments[0].url", "host_not_allowed"),
            ("result.snapshot.posts[3].attachments[0].providerSizeHint.rawValue", "invalid_size_hint"),
            ("result.snapshot.posts[3].attachments[0].providerSizeHint.unitLabel", "invalid_size_hint"),
            ("result.snapshot.posts[3].attachments[1].mediaId", "missing_media"),
            ("result.snapshot.posts[3].attachments[1].url", "missing_url"),
            ("result.snapshot.posts[3].attachments[1].position", "duplicate_position"),
            ("result.snapshot.posts[3].attachments[2]", "missing"),
            ("result.snapshot.posts[4].fields", "presence_mismatch")
        ], issues.Select(issue => (issue.Path, issue.Code)));
        Assert.Equal("Attachment position is duplicated within the post.", issues[10].Message);
    }

    [Fact]
    public void IssueLimitAndListIndexSurviveManyInvalidPosts()
    {
        SourcePost[] posts = Enumerable.Range(0, 200).Select(index => new SourcePost("post-" + index, -1, SourceFieldPresence.None)).ToArray();

        IReadOnlyList<ValidationIssue> issues = SdkValidation.ValidateThreadResult(new(TestContracts.Thread),
            new ThreadSnapshot(TestContracts.Snapshot(posts)), TestContracts.Source());

        Assert.Equal(128, issues.Count);
        Assert.All(issues, issue => Assert.Equal("invalid_order", issue.Code));
        Assert.Equal(Enumerable.Range(0, 128).Select(index => $"result.snapshot.posts[{index}].ordinal"), issues.Select(issue => issue.Path));
    }

    [Fact]
    public void CatalogIssuesKeepPathsAndTheCanonicalUrlCheckOfEveryThread()
    {
        SourceThreadReference Reference(string board, string thread, string url, int? replies = null)
            => new(new SourceThreadId("synthetic", board, thread), new Uri(url), ReplyCount: replies);
        SourceCatalogSnapshot snapshot = new(TestContracts.Board,
        [
            Reference("b", "1", "https://source.test/b/thread/1"),
            Reference("b", " 2", "https://source.test/b/thread/2"),
            Reference("other", "3", "https://source.test/other/thread/3", replies: -1),
            Reference("b", "1", "https://source.test/b/thread/1"),
            Reference("b", "5", "https://source.test/b/thread/6"),
            Reference("b", "7", "https://source.test/b/thread/7")
        ], IsComplete: false, NextCursor: "next", NextPage: 2, Validators: new SourceValidators(Revision: new string('r', 257)));

        IReadOnlyList<ValidationIssue> issues = SdkValidation.ValidateCatalogResult(new(TestContracts.Board),
            new CatalogSnapshot(snapshot), TestContracts.Source());

        Assert.Equal(
        [
            ("result.snapshot", "ambiguous_page"),
            ("result.snapshot.validators.revision", "too_large"),
            ("result.snapshot.threads[1].id.threadId", "invalid_identity"),
            ("result.snapshot.threads[1].url", "noncanonical_url"),
            ("result.snapshot.threads[2].id", "wrong_resource"),
            ("result.snapshot.threads[2]", "invalid_count"),
            ("result.snapshot.threads[3].id", "duplicate_thread"),
            ("result.snapshot.threads[4].url", "noncanonical_url")
        ], issues.Select(issue => (issue.Path, issue.Code)));
    }

    [Fact]
    public void BooruPageIssuesKeepPathsThroughTagsAndMedia()
    {
        SourceDescription source = BooruSource();
        BooruPost first = new(new("booru", "5"), BooruFieldPresence.Tags | BooruFieldPresence.Media,
            Tags: [new BooruTag("fine", BooruTagCategory.General), new BooruTag("two words", BooruTagCategory.General), null!],
            Media: [new BooruMediaVariant(BooruMediaRole.Original, new Uri("https://original.test/o.png"), ".png", 10, 1, 1, Md5),
                new BooruMediaVariant(BooruMediaRole.Original, new Uri("https://preview.test/o.png"))]);
        BooruSearchResult result = new BooruSearchSnapshot(new("booru", "q", 1,
            [first, new BooruPost(new("booru", "5"), BooruFieldPresence.None), null!, BooruPostOf("9")], true));

        IReadOnlyList<ValidationIssue> issues = SdkValidation.ValidateBooruSearchResult(new("booru", "q", 1, 20), result, source);

        Assert.Equal(
        [
            ("result.page.posts[0].tags[1].name", "invalid_tag"),
            ("result.page.posts[0].tags[2]", "missing"),
            ("result.page.posts[0].media[1].role", "duplicate_role"),
            ("result.page.posts[0].media[1].url", "host_not_allowed"),
            ("result.page.posts[1].id.postId", "duplicate_post"),
            ("result.page.posts[2]", "missing")
        ], issues.Select(issue => (issue.Path, issue.Code)));

        // The single-post result names the same fields from its own root.
        Assert.Equal([("result.post.tags[1].name", "invalid_tag"), ("result.post.tags[2]", "missing"),
                ("result.post.media[1].role", "duplicate_role"), ("result.post.media[1].url", "host_not_allowed")],
            SdkValidation.ValidateBooruPostResult(new(first.Id), new BooruPostSnapshot(first), source).Select(issue => (issue.Path, issue.Code)));
    }

    // ---- Validation: If-None-Match lists and redirect targets -------------------------------------------------

    [Theory]
    [InlineData("\"a\"", true)]
    [InlineData("\"a\", W/\"b\",w/\"c\"", true)]
    [InlineData("\"a\",, ,\"b\" ,", true)]
    [InlineData("\"with,comma\", \"q\\\"uoted\"", true)]
    [InlineData("*", true)]
    [InlineData(" * ", true)]
    [InlineData("", false)]
    [InlineData(" , ", false)]
    [InlineData("*, \"a\"", false)]
    [InlineData("\"a\", *", false)]
    [InlineData("\"a\" \"b\"", false)]
    [InlineData("\"a\", unquoted", false)]
    [InlineData("\"a\", \"open", false)]
    [InlineData("W/", false)]
    [InlineData("\"a\", W\"b\"", false)]
    public void EntityTagListsAreReadCompletely(string value, bool accepted)
    {
        Assert.Equal(accepted, ReferenceAccepts(value));
        Assert.Equal(accepted, SdkAccepts(value));
    }

    [Fact]
    public void EntityTagListsDecideExactlyLikeTheHttpHeaderParser()
    {
        char[] alphabet = ['"', '\\', ',', ' ', 'W', 'w', '/', '*', 'a', 'é'];
        List<string> different = [];
        void Compare(string value)
        {
            if (ReferenceAccepts(value) != SdkAccepts(value) && different.Count < 20) different.Add(value);
        }

        // Every value of up to five of the characters that carry meaning in the list grammar.
        char[] buffer = new char[5];
        void Enumerate(int length, int position)
        {
            if (position == length) { Compare(new string(buffer, 0, length)); return; }
            foreach (char character in alphabet)
            {
                buffer[position] = character;
                Enumerate(length, position + 1);
            }
        }
        for (int length = 0; length <= buffer.Length; length++) Enumerate(length, 0);

        // Longer lists: complete elements joined by separators, each damaged at one random place at most.
        string[] elements = ["\"a\"", "W/\"b\"", "w/ \"c\"", "*", "\"x,y\"", "\"q\\\"r\"", "\"é\"", "\"\\é\"", "\"\"", "", " "];
        Random random = new(53);
        for (int sample = 0; sample < 20_000; sample++)
        {
            StringBuilder builder = new();
            int count = random.Next(1, 5);
            for (int index = 0; index < count; index++)
                builder.Append(elements[random.Next(elements.Length)]).Append(random.Next(4) == 0 ? " " : random.Next(3) == 0 ? ", " : ",");
            if (random.Next(2) == 0) builder[random.Next(builder.Length)] = alphabet[random.Next(alphabet.Length)];
            if (random.Next(3) == 0) builder.Length -= 1;
            Compare(builder.ToString());
        }

        Assert.Empty(different);
    }

    [Fact]
    public void HeaderIssuesKeepCodePathAndListIndexFreeNames()
    {
        HostHttpRequest request = Request(new Dictionary<string, string>
        {
            ["If-None-Match"] = "\"a\", *",
            ["Accept"] = "application/json",
            ["Cookie"] = "a=b"
        }) with { Validators = new SourceValidators("\"a\"") };

        Assert.Equal(
        [
            ("request.headers.If-None-Match", "invalid_header"),
            ("request.headers.Cookie", "header_not_allowed"),
            ("request.headers", "duplicate_validator")
        ], SdkValidation.ValidateHttpRequest(request, TestContracts.Source()).Select(issue => (issue.Path, issue.Code)));
    }

    [Fact]
    public void RedirectTargetsAreStillCheckedAgainstTheDeclaredMetadataHosts()
    {
        HostHttpRequest request = Request(new Dictionary<string, string> { ["If-None-Match"] = "\"a\", W/\"b\"" });
        IReadOnlyDictionary<string, string> none = new Dictionary<string, string>();
        SourceDescription source = TestContracts.Source();

        Assert.Empty(SdkValidation.ValidateHttpResult(request,
            new HostHttpResponse(200, new Uri("https://source.test/moved.json"), none, [1]), source));
        Assert.Equal([("result.finalUri", "host_not_allowed")], SdkValidation.ValidateHttpResult(request,
            new HostHttpResponse(200, new Uri("https://elsewhere.test/moved.json"), none, [1]), source).Select(issue => (issue.Path, issue.Code)));
        Assert.Equal([("result.finalUri", "invalid_url"), ("result.validators.entityTag", "invalid_header")],
            SdkValidation.ValidateHttpResult(request, new HostHttpResponse(200, new Uri("https://source.test/moved.json#part"), none, [1],
                new SourceValidators("*")), source).Select(issue => (issue.Path, issue.Code)));
        Assert.Equal([("request.url", "host_not_allowed"), ("result.finalUri", "host_not_allowed")],
            SdkValidation.ValidateHttpResult(request with { Url = new Uri("https://elsewhere.test/a.json") },
                new HostHttpResponse(200, new Uri("https://elsewhere.test/a.json"), none, [1]), source).Select(issue => (issue.Path, issue.Code)));
    }

    private static HostHttpRequest Request(IReadOnlyDictionary<string, string> headers)
        => new("synthetic", HostHttpMethod.Get, new Uri("https://source.test/b/thread/123.json"), headers);

    private static bool SdkAccepts(string value)
        => !SdkValidation.ValidateHttpRequest(Request(new Dictionary<string, string> { ["If-None-Match"] = value }), TestContracts.Source())
            .Any(issue => issue is { Path: "request.headers.If-None-Match", Code: "invalid_header" });

    // The decision the SDK made with a temporary request message before it read the list itself.
    private static bool ReferenceAccepts(string value)
    {
        using HttpRequestMessage message = new();
        HttpHeaderValueCollection<EntityTagHeaderValue> tags = message.Headers.IfNoneMatch;
        return tags.TryParseAdd(value) && tags.Count != 0 && !(tags.Count > 1 && tags.Contains(EntityTagHeaderValue.Any));
    }

    private static SourcePost ValidPost(int index) => new("post-" + index, index,
        SourceFieldPresence.Subject | SourceFieldPresence.Author | SourceFieldPresence.Text | SourceFieldPresence.Attachments,
        Subject: "Subject", Author: "Author", Text: "<p>Text</p>",
        Attachments: [new SourceAttachment(0, "media-" + index, Url: new Uri("https://source.test/media/" + index + ".png"),
            OriginalFileName: "file.png", Extension: ".png", ExpectedSize: 10, ExpectedMd5: Md5, ExpectedSha256: new string('a', 64),
            MimeType: "image/png") { Width = 10, Height = 10, ProviderSizeHint = new SourceSizeHint("1.5", "MB") }]);

    private static SourceDescription BooruSource() => new("booru", "Synthetic booru", new Uri("https://booru.test/"),
        SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews, [],
        [new HttpHostDeclaration("booru.test", HttpHostPurpose.Metadata),
            new HttpHostDeclaration("original.test", HttpHostPurpose.OriginalMedia),
            new HttpHostDeclaration("preview.test", HttpHostPurpose.PreviewMedia)], TestContracts.EmptySchema);

    private static BooruPost BooruPostOf(string id) => new(new("booru", id), BooruFieldPresence.Tags | BooruFieldPresence.Media,
        new Uri("https://booru.test/posts/" + id), Tags: [new BooruTag("blue_sky", BooruTagCategory.General)],
        Media: [new BooruMediaVariant(BooruMediaRole.Original, new Uri("https://original.test/o.png"), ".png", 100, 640, 480, Md5)]);
}
