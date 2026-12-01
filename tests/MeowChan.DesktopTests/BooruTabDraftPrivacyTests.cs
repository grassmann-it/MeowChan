using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruTabDraftPrivacyTests
{
    private const string GelbooruKey = "SYNTHETIC_GELBOORU_DRAFT_MARKER";
    private const string GelbooruUser = "987654321012";
    private const string PhilomenaKey = "SYNTHETIC_PHILOMENA_DRAFT_MARKER";
    private const string DanbooruPost = "https://danbooru.donmai.us/posts/42";
    private const string GelbooruPost = "https://gelbooru.com/index.php?page=post&s=view&id=42";
    private const string Dapi = "https://gelbooru.com/index.php?page=dapi&s=post&q=index";
    private const string GelbooruPaste = Dapi + "&%61pi%5Fkey=" + GelbooruKey + "&USER%5FID=" + GelbooruUser;
    private const string PhilomenaPaste = "https://derpibooru.org/images/42?q=fixture's_tag&%6Bey=" + PhilomenaKey;
    private const string JoinedLinks = DanbooruPost + PhilomenaPaste;
    private const string AlternateInstance = "fixture-alternate";
    private const string RegularDraft = "  fixture.v2  -sky_blue\t-rating:g,q ";

    [Theory]
    [InlineData(false, false, PhilomenaPaste, true)]
    [InlineData(false, true, PhilomenaPaste, true)]
    [InlineData(true, false, PhilomenaPaste, true)]
    [InlineData(false, true, GelbooruPaste, false)]
    [InlineData(false, false, "fixture_tag" + PhilomenaPaste + " fixture_tail", false)]
    [InlineData(false, false, "fixture_tag https://", false)]
    [InlineData(false, false, "https://example.test/search?q=" + DanbooruPost, false)]
    public void NormalSearchBoxEditKeepsOnlyCanonicalDraftsOnRestart(bool start, bool postMode, string paste, bool append) =>
        BooruComponentDispatcher.Run(() =>
        {
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            lease.Admission.CompleteStartup();
            BooruSearchTabStore store = new(lease);
            BooruUiHarness harness = new();
            FakeBooruSearchPort gelbooru = new() { ProviderId = "gelbooru", ProviderName = "Gelbooru" };
            FakeBooruSearchPort alternate = new() { InstanceId = AlternateInstance };
            BooruWorkbenchServices gelbooruServices = new(gelbooru, harness.Queue, harness.Watchers, harness.Previews, harness.Clock);
            BooruWorkbenchServices alternateServices = new(alternate, harness.Queue, harness.Watchers, harness.Previews, harness.Clock);
            using (BooruPage page = Open(store))
            {
                BooruSearchTabs tabs = page.View.SearchTabs;
                BooruSearchModel search = page.Model.Search;
                if (!start)
                {
                    tabs.Add(copyCurrent: false);
                    tabs.SelectSource("danbooru", AlternateInstance);
                    SearchField(page).Text = RegularDraft;
                    tabs.Add(copyCurrent: false);
                    tabs.SelectSource("gelbooru", BooruPostKey.DefaultInstance);
                    SearchField(page).Text = GelbooruPost;
                    tabs.Add(copyCurrent: false);
                    tabs.SelectSource("danbooru", BooruPostKey.DefaultInstance);
                    SearchField(page).Text = "fixture_executed";
                    BooruComponentDispatcher.Wait(search.SubmitAsync());
                    Assert.True(tabs.Rename(tabs.ActiveId!.Value, "Fixture title"));
                    tabs.MarkActiveAsSafebooru();
                }
                search.SetMode(postMode ? BooruInputMode.Post : BooruInputMode.Tags);

                SearchBox field = SearchField(page);
                field.Text = DanbooruPost;
                page.FlushSearchTabs();
                Assert.True(BooruComponentDispatcher.Wait(store.PendingSave));
                Assert.Equal<BooruTabDraftKind?>(start ? BooruTabDraftKind.Post : null,
                    store.Read()!.StartDraft?.Draft?.Kind);

                field.Text = append ? field.Text + paste : paste;
                Assert.Equal(append ? JoinedLinks : paste, search.View.Input);
            }

            Assert.True(BooruComponentDispatcher.Wait(store.PendingSave));
            string payload = File.ReadAllText(Path.Combine(profile.Path, BooruSearchTabStore.FileName));
            AssertClean(payload);
            Assert.DoesNotContain(DanbooruPost, payload, StringComparison.Ordinal);
            Assert.DoesNotContain(GelbooruPost, payload, StringComparison.Ordinal);
            if (append && !start && !postMode)
            {
                using TempDirectory backups = new();
                foreach (bool upgrade in new[] { false, true })
                {
                    string backup = Directory.CreateDirectory(Path.Combine(backups.Path, upgrade ? "upgrade" : "manual")).FullName;
                    ProfileSnapshot snapshot = Capture(lease, backup, backups.Path, upgrade);
                    var entry = Assert.Single(snapshot.Files, file => file.Name == BooruSearchTabStore.FileName);
                    Assert.Null(entry.SourceLength);
                    AssertCurrentPayload(backup);
                    Assert.Equal(payload, File.ReadAllText(Path.Combine(backup, ProfileSnapshot.DataName, entry.Name)));
                }
            }

            using BooruPage reopened = Open(new BooruSearchTabStore(lease));
            BooruSearchTabs restored = reopened.View.SearchTabs;
            Assert.Equal(postMode ? BooruInputMode.Post : BooruInputMode.Tags, reopened.Model.Search.View.Mode);
            if (start)
            {
                Assert.Empty(restored.Ids);
                Assert.Null(restored.ActiveId);
                Assert.Empty(reopened.Model.Search.View.Input);
                Assert.Null(store.Read()!.StartDraft!.Draft);
            }
            else
            {
                Assert.Equal(3, restored.Ids.Count);
                Assert.Equal(restored.Ids[2], restored.ActiveId);
                Assert.Equal("Fixture title", restored.CustomTitleOf(restored.Ids[2]));
                Assert.True(restored.ActiveIsSafebooru);
                Assert.Equal("fixture_executed", reopened.Model.Search.View.ExecutedQuery);
                Assert.Equal("fixture_executed", reopened.Model.Search.View.Input);
                Assert.False(reopened.Model.Search.View.HasInputEdit);
                Assert.Null(store.Read()!.Tabs[2]!.Draft);
                Assert.True(restored.Select(restored.Ids[1]));
                Assert.Equal(BooruInputMode.Tags, reopened.Model.Search.View.Mode);
                Assert.Equal(GelbooruPost, reopened.Model.Search.View.Input);
                Assert.Equal("42", reopened.Model.Search.View.Parsed.PostId);
                Assert.True(restored.Select(restored.Ids[0]));
                Assert.Equal(AlternateInstance, reopened.Model.Search.View.InstanceId);
                Assert.Equal("fixture.v2 -sky_blue -rating:g,q", reopened.Model.Search.View.Input);
            }
            Assert.Equal(start ? 0 : 1, harness.ProviderRequests);
            Assert.Equal(0, gelbooru.Requests + alternate.Requests);

            BooruPage Open(BooruSearchTabStore tabs)
            {
                BooruPage page = new(harness.Services, [harness.Services, gelbooruServices, alternateServices]);
                BooruComponentDispatcher.Wait(page.RestoreSearchTabs(tabs, new Config()));
                return page;
            }
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task BothBackupsMigrateV2BeforeFirstOpenAndRebindPublishedTitles(bool upgrade, bool interruptedTitles)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        string backup = Directory.CreateDirectory(Path.Combine(root.Path, "backups", "captured")).FullName;
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.Admission.CompleteStartup();
        string path = Path.Combine(profile, BooruSearchTabStore.FileName);
        string side = Path.Combine(profile, BooruSearchTabStore.TitlesFileName);
        byte[] preview = [1, 2, 3];
        string row = JsonSerializer.Serialize(new { Post = BooruUiFixtures.Post("42").Post, Preview = preview }, JsonSerializerOptions.Web);
        string older = $$$$"""
            {"version":2,"state":{"activeIndex":1,"tabs":[
              {"sourceId":"danbooru","instanceId":"default","postId":null,"query":"fixture_executed","page":2,
                "mode":0,"input":"{{{{JoinedLinks}}}}","isEnd":false,"lastResultPage":3,"rows":[{{{{row}}}}]},
              {"sourceId":"gelbooru","instanceId":"default","postId":null,"query":null,"mode":1,"input":"{{{{GelbooruPaste}}}}"},
              {"sourceId":"danbooru","instanceId":"{{{{AlternateInstance}}}}","postId":null,"query":null,
                "mode":0,"input":{{{{JsonSerializer.Serialize(RegularDraft)}}}}},
              {"sourceId":"gelbooru","instanceId":"{{{{AlternateInstance}}}}","postId":null,"query":null,"mode":1,"input":"{{{{GelbooruPost}}}}"},
              {"sourceId":"danbooru","instanceId":"default","postId":null,"query":"fixture_cleared","mode":0,"input":""}
            ]}}
            """;
        File.WriteAllText(path, older);
        object?[] titles = [new { CustomTitle = "Saved fixture", IsSafebooru = true }, null, null, null, null];
        string digest = Digest(older);
        string metadata = JsonSerializer.Serialize(new
        {
            Version = 2,
            StateSha256 = interruptedTitles ? new string('A', 64) : digest,
            Tabs = interruptedTitles ? new object?[5] : titles,
            Previous = interruptedTitles ? new { StateSha256 = digest, Tabs = titles } : null
        }, JsonSerializerOptions.Web);
        File.WriteAllText(side, metadata);
        File.WriteAllText(path + ".bad", older);
        string stage = $".{BooruSearchTabStore.FileName}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(Path.Combine(profile, stage), older);

        ProfileSnapshot snapshot = Capture(lease, backup, root.Path, upgrade);
        Assert.True(snapshot.LegacyInventoryMatches(profile, default));
        Assert.Equal(older, File.ReadAllText(path));
        Assert.Equal(metadata, File.ReadAllText(side));
        AssertCurrentPayload(backup);
        Assert.DoesNotContain(snapshot.Files, file => file.Name == stage || file.Name.EndsWith(".bad", StringComparison.Ordinal));
        var entry = Assert.Single(snapshot.Files, file => file.Name == BooruSearchTabStore.FileName);
        Assert.Equal<long?>(Encoding.UTF8.GetByteCount(older), entry.SourceLength);

        string restoredProfile = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restoredProfile, default);
        using (ProfileLease restored = ProfileLease.Acquire(restoredProfile))
        {
            restored.Admission.CompleteStartup();
            CheckState(new BooruSearchTabStore(restored).Read());
        }

        CheckState(await new BooruSearchTabStore(lease).RestoreAsync());
        AssertClean(File.ReadAllText(path));

        void CheckState(BooruSearchTabState? state)
        {
            Assert.NotNull(state);
            Assert.Equal(1, state.ActiveIndex);
            Assert.Equal(5, state.Tabs.Length);
            BooruSearchTabTarget executed = Assert.IsType<BooruSearchTabTarget>(state.Tabs[0]);
            Assert.Equal("fixture_executed", executed.Query);
            Assert.Equal("Saved fixture", executed.CustomTitle);
            Assert.True(executed.IsSafebooru);
            Assert.Equal(2, executed.Page);
            Assert.Equal(3, executed.LastResultPage);
            Assert.Equal(preview, Assert.Single(executed.Rows!).Preview);
            Assert.Null(executed.Draft);
            Assert.Null(state.Tabs[1]!.Draft);
            Assert.Equal(AlternateInstance, state.Tabs[2]!.Instance);
            Assert.Equal(new BooruTabDraft(BooruTabDraftKind.Tags, "fixture.v2 -sky_blue -rating:g,q"), state.Tabs[2]!.Draft);
            Assert.Equal(AlternateInstance, state.Tabs[3]!.Instance);
            Assert.Equal(new BooruTabDraft(BooruTabDraftKind.Post, PostId: "42"), state.Tabs[3]!.Draft);
            Assert.Equal(BooruTabDraftKind.Empty, state.Tabs[4]!.Draft?.Kind);
        }
    }

    [Fact]
    public void CurrentSchemaWritesAndReadsOnlyValidatedDraftValues()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruSearchTabStore store = new(lease);
        BooruSearchTabTarget target = new("danbooru", "default", null, "fixture_executed",
            Draft: new(BooruTabDraftKind.Tags, JoinedLinks));
        Assert.Throws<InvalidDataException>(() => store.Write(new(0, [target])));
        string path = Path.Combine(profile.Path, BooruSearchTabStore.FileName);
        Assert.False(File.Exists(path));

        File.WriteAllText(path, $$$$"""
            {"version":3,"state":{"activeIndex":0,"tabs":[
              {"sourceId":"danbooru","instanceId":"default","postId":null,"query":"fixture_executed",
                "draft":{"kind":1,"query":"{{{{JoinedLinks}}}}"}},
              {"sourceId":"danbooru","instanceId":"default","postId":null,"query":null,
                "draft":{"kind":1,"query":"fixture_tag","input":"{{{{JoinedLinks}}}}"}}
            ]}}
            """);
        BooruSearchTabState state = Assert.IsType<BooruSearchTabState>(store.Read());
        Assert.Equal("fixture_executed", state.Tabs[0]!.Query);
        Assert.Null(state.Tabs[0]!.Draft);
        Assert.Equal(new BooruTabDraft(BooruTabDraftKind.Tags, "fixture_tag"), state.Tabs[1]!.Draft);
        AssertClean(File.ReadAllText(path));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BothBackupsMigrateBothV1FormatsBeforeFirstOpen(bool upgrade, bool scoped)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        string backup = Directory.CreateDirectory(Path.Combine(root.Path, "backups", "captured")).FullName;
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.Admission.CompleteStartup();
        string path = Path.Combine(profile, BooruSearchTabStore.FileName);
        string older = scoped ? """
            {"Version":1,"State":{"ActiveIndex":1,"Tabs":[{"PostId":"42"},
              {"SourceId":"gelbooru","InstanceId":"fixture-alternate","Query":"fixture_tag -fixture_other rating:g","Page":2}]}}
            """ : $$$$"""
            {"version":1,"providerId":"danbooru","activeIndex":0,"tabs":[null],"allTabsClosable":true,"draft":{
              "mode":1,"input":"{{{{JoinedLinks}}}}","query":null,"postId":null,"page":1,"isEnd":true,"empty":false,"rows":[]
            }}
            """;
        File.WriteAllText(path, older);

        ProfileSnapshot snapshot = Capture(lease, backup, root.Path, upgrade);
        Assert.True(snapshot.LegacyInventoryMatches(profile, default));
        Assert.Equal(older, File.ReadAllText(path));
        AssertCurrentPayload(backup);

        string restoredProfile = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restoredProfile);
        using (ProfileLease restored = ProfileLease.Acquire(restoredProfile))
        {
            restored.Admission.CompleteStartup();
            CheckState(new BooruSearchTabStore(restored).Read());
        }

        CheckState(new BooruSearchTabStore(lease).Read());

        void CheckState(BooruSearchTabState? state)
        {
            Assert.NotNull(state);
            if (scoped)
            {
                Assert.Equal(1, state.ActiveIndex);
                Assert.Equal(new BooruPostKey("danbooru", "default", "42"), state.Tabs[0]!.PostIdentity);
                Assert.Equal("gelbooru", state.Tabs[1]!.Source);
                Assert.Equal(AlternateInstance, state.Tabs[1]!.Instance);
                Assert.Equal("fixture_tag -fixture_other rating:g", state.Tabs[1]!.Query);
                Assert.Equal(2, state.Tabs[1]!.Page);
            }
            else
            {
                Assert.Equal(0, state.ActiveIndex);
                Assert.Null(Assert.Single(state.Tabs));
                Assert.Equal(BooruInputMode.Post, state.StartDraft!.Mode);
                Assert.Null(state.StartDraft.Draft);
            }
        }
    }

    [Theory]
    [InlineData(ProfileSnapshot.ManualVersion)]
    [InlineData(ProfileSnapshot.UpgradeVersion)]
    public void RestoringAnExistingSnapshotUsesTheSameBoundaryAndChecksTheOriginalBytes(int version)
    {
        using TempDirectory root = new();
        string old = Path.Combine(root.Path, "backups", "existing");
        string data = Directory.CreateDirectory(Path.Combine(old, ProfileSnapshot.DataName)).FullName;
        string primary = Path.Combine(data, BooruSearchTabStore.FileName);
        string residue = primary + ".bad";
        string raw = $$$$"""
            {"version":2,"state":{"activeIndex":0,"tabs":[null],"startDraft":{
              "sourceId":"danbooru","instanceId":"default","postId":null,"query":null,"input":"{{{{JoinedLinks}}}}"
            }}}
            """;
        File.WriteAllText(primary, raw);
        File.WriteAllText(residue, raw);
        ProfileSnapshot snapshot = new(version, Path.Combine(root.Path, "source"), DateTimeOffset.UtcNow,
            ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []), [],
            [new(BooruSearchTabStore.FileName, Encoding.UTF8.GetByteCount(raw), Digest(raw)),
             new(BooruSearchTabStore.FileName + ".bad", Encoding.UTF8.GetByteCount(raw), Digest(raw))]);
        snapshot.Write(old);
        ProfileSnapshot recorded = ProfileSnapshot.Read(old);
        recorded.VerifyData(old);
        string destination = Path.Combine(root.Path, "restored");
        recorded.Restore(old, destination);
        AssertClean(File.ReadAllText(Path.Combine(destination, BooruSearchTabStore.FileName)));
        Assert.False(File.Exists(Path.Combine(destination, Path.GetFileName(residue))));
        Assert.Equal(raw, File.ReadAllText(primary));

        File.WriteAllText(primary, raw.Replace(PhilomenaKey, new string('X', PhilomenaKey.Length), StringComparison.Ordinal));
        string rejected = Path.Combine(root.Path, "rejected");
        Assert.Throws<InvalidDataException>(() => recorded.Restore(old, rejected));
        Assert.False(Directory.Exists(rejected));
    }

    [Theory]
    [InlineData("danbooru", false, " MD5:0123456789ABCDEF0123456789ABCDEF ", null)]
    [InlineData("danbooru", false, " md5:0123456789ABCDEF0123456789ABCDEF -rating:e,q ",
        "md5:0123456789abcdef0123456789abcdef -rating:e,q")]
    [InlineData("gelbooru", false, "fixture_猫 -fixture.other rating:general", "fixture_猫 -fixture.other rating:general")]
    [InlineData("e926", false, "fixture_art -rating:safe", "fixture_art -rating:safe")]
    [InlineData("derpibooru", false, "  fixture_artist -fixture_tag -rating:semi_grimdark ",
        "fixture_artist -fixture_tag -rating:semi_grimdark")]
    [InlineData("derpibooru", false, "fixture_tag rating:" + PhilomenaKey, null)]
    [InlineData("gelbooru", false, "key=fixture_value sky_blue", null)]
    [InlineData("danbooru", false, " user_id api_key ", "user_id api_key")]
    [InlineData("danbooru", false, "derpibooru.org fixture_tag", null)]
    [InlineData("danbooru", false, "fixture_tag https:/", null)]
    [InlineData("fixture_source", false, "fixture_tag https%3a%2f%2fexample.test", null)]
    [InlineData("derpibooru", true, "https://derpibooru.org/images/42?q=fixture tag&key=" + PhilomenaKey, null)]
    [InlineData("derpibooru", true, PhilomenaPaste + DanbooruPost, null)]
    public void BoundaryAcceptsOnlyProviderQuerySyntaxAndUnmixedPostReferences(string source, bool postMode, string input, string? query)
    {
        BooruTabDraft? draft = BooruTabDraft.FromInput(source, BooruPostKey.DefaultInstance, postMode, input);
        Assert.Equal(query is null ? null : new BooruTabDraft(BooruTabDraftKind.Tags, query), draft);
    }

    [Theory]
    [InlineData("danbooru", false, " https://safebooru.donmai.us/posts/42.json/ ", DanbooruPost)]
    [InlineData("gelbooru", false, GelbooruPost, GelbooruPost)]
    [InlineData("e621", false, "https://e621.net/posts/42", "https://e621.net/posts/42")]
    [InlineData("konachan", false, "https://konachan.com/post/show/42/", "https://konachan.com/post/show/42")]
    [InlineData("derpibooru", true, PhilomenaPaste, "42")]
    [InlineData("derpibooru", false, PhilomenaPaste, "https://derpibooru.org/images/42")]
    public void CanonicalPostReferencesReopenWithTheSameSourceAndMode(string source, bool postMode, string input, string expected)
    {
        BooruInputMode mode = postMode ? BooruInputMode.Post : BooruInputMode.Tags;
        BooruTabDraft draft = Assert.IsType<BooruTabDraft>(BooruTabDraft.FromInput(source, AlternateInstance, postMode, input));
        Assert.Equal(new BooruTabDraft(BooruTabDraftKind.Post, PostId: "42"), draft);
        Assert.Equal(expected, draft.ToInput(source, postMode));
        Assert.Equal("42", BooruInput.Parse(mode, expected, source).PostId);
    }

    private static SearchBox SearchField(BooruPage page)
    {
        Dispatcher.UIThread.RunJobs();
        TabControl strip = Assert.IsType<TabControl>(page.View.Body);
        Control content = Assert.IsAssignableFrom<Control>(Assert.IsType<TabItem>(strip.SelectedItem).Content);
        return Assert.Single(content.GetLogicalDescendants().OfType<SearchBox>(),
            box => AutomationProperties.GetAutomationId(box) == BooruWorkbenchView.InputName);
    }

    private static ProfileSnapshot Capture(ProfileLease lease, string backup, string root, bool upgrade)
    {
        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
        string downloads = Path.Combine(root, "downloads");
        ProfileSnapshot snapshot = upgrade
            ? ProfileSnapshot.CaptureUpgrade(lease, backup, manifest, downloads, _ => long.MaxValue, default)
            : ProfileSnapshot.CaptureManual(lease, backup, manifest, downloads, _ => long.MaxValue, default);
        snapshot.Write(backup);
        snapshot.VerifyData(backup);
        return snapshot;
    }

    private static void AssertCurrentPayload(string backup)
    {
        string data = Path.Combine(backup, ProfileSnapshot.DataName);
        string payload = File.ReadAllText(Path.Combine(data, BooruSearchTabStore.FileName));
        AssertClean(payload);
        using JsonDocument document = JsonDocument.Parse(payload);
        Assert.Equal(BooruTabDocument.Version, document.RootElement.GetProperty("version").GetInt32());
    }

    private static void AssertClean(string text)
    {
        Assert.DoesNotContain("\"input\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain(GelbooruKey, text, StringComparison.Ordinal);
        Assert.DoesNotContain(GelbooruUser, text, StringComparison.Ordinal);
        Assert.DoesNotContain(PhilomenaKey, text, StringComparison.Ordinal);
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
