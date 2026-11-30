using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruTabDraftPrivacyTests
{
    private const string KeyMarker = "SYNTHETIC_GELBOORU_DRAFT_MARKER";
    private const string UserMarker = "987654321012";
    private const string Dapi = "https://gelbooru.com/index.php?page=dapi&s=post&q=index";
    private const string SensitiveLink = Dapi + "&api_key=" + KeyMarker + "&user_id=" + UserMarker;
    private const string PublicPostLink = "https://gelbooru.com/index.php?page=post&s=view&id=42";
    private const string RegularDraft = "  user_id sky_blue  ";
    private const string AlternateInstance = "fixture-alternate";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void UnsentAccountPasteIsDiscardedByWorkbenchSave(bool postMode, bool exceedsDraftBound) => BooruComponentDispatcher.Run(() =>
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
        using (BooruPage page = new(gelbooruServices, [gelbooruServices, alternateServices]))
        {
            BooruComponentDispatcher.Wait(page.RestoreSearchTabs(store, new Config()));
            BooruSearchTabs tabs = page.View.SearchTabs;
            BooruSearchModel search = page.Model.Search;
            tabs.Add(copyCurrent: false);
            tabs.SelectSource("danbooru", AlternateInstance);
            search.SetInput(RegularDraft);
            tabs.Add(copyCurrent: false);
            tabs.SelectSource("gelbooru", BooruPostKey.DefaultInstance);
            search.SetMode(BooruInputMode.Post);
            search.SetInput(PublicPostLink);
            tabs.Add(copyCurrent: false);
            search.SetMode(postMode ? BooruInputMode.Post : BooruInputMode.Tags);
            string input = exceedsDraftBound
                ? Dapi + "&tags=" + KeyMarker + new string('x', BooruSearchTabTarget.MaximumDraftLength) + "&api_key=" + KeyMarker
                : SensitiveLink;
            search.SetInput(input);
            Assert.Equal(input, search.View.Input);
        }
        Assert.True(BooruComponentDispatcher.Wait(store.PendingSave));

        string payload = File.ReadAllText(Path.Combine(profile.Path, BooruSearchTabStore.FileName));
        AssertClean(payload);
        Assert.Contains(RegularDraft, payload, StringComparison.Ordinal);
        Assert.Contains(PublicPostLink, payload, StringComparison.Ordinal);
        using BooruPage reopened = new(gelbooruServices, [gelbooruServices, alternateServices]);
        BooruComponentDispatcher.Wait(reopened.RestoreSearchTabs(new BooruSearchTabStore(lease), new Config()));
        BooruSearchTabs restored = reopened.View.SearchTabs;
        Assert.Equal(3, restored.Ids.Count);
        Assert.Equal(restored.Ids[2], restored.ActiveId);
        Assert.Equal(postMode ? BooruInputMode.Post : BooruInputMode.Tags, reopened.Model.Search.View.Mode);
        Assert.Empty(reopened.Model.Search.View.Input);
        Assert.True(restored.Select(restored.Ids[1]));
        Assert.Equal(PublicPostLink, reopened.Model.Search.View.Input);
        Assert.Equal("42", reopened.Model.Search.View.Parsed.PostId);
        Assert.True(restored.Select(restored.Ids[0]));
        Assert.Equal(AlternateInstance, reopened.Model.Search.View.InstanceId);
        Assert.Equal(RegularDraft, reopened.Model.Search.View.Input);
        Assert.Equal(0, gelbooru.Requests + alternate.Requests + harness.ProviderRequests);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfileBackupCleansOlderV2BeforeAnyWorkbenchRestore(bool upgrade)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        string backup = Directory.CreateDirectory(Path.Combine(root.Path, "backups", upgrade ? "upgrade" : "manual")).FullName;
        string downloads = Path.Combine(root.Path, "downloads");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.Admission.CompleteStartup();
        BooruSearchTabStore store = new(lease);
        BooruSearchTabTarget navigable = new("gelbooru", BooruPostKey.DefaultInstance, null, "cat", Page: 2,
            Input: "OLD_DRAFT", IsEnd: false, LastResultPage: 3, CustomTitle: "Cats");
        BooruSearchTabTarget other = new("danbooru", AlternateInstance, null, null, Input: RegularDraft);
        store.Write(new(0, [navigable, other]));

        string path = Path.Combine(profile, BooruSearchTabStore.FileName);
        string side = Path.Combine(profile, BooruSearchTabStore.TitlesFileName);
        string clean = File.ReadAllText(path);
        string older = clean.Replace("OLD_DRAFT", SensitiveLink, StringComparison.Ordinal);
        File.WriteAllText(path, older);
        File.WriteAllText(side, File.ReadAllText(side).Replace(Digest(clean), Digest(older), StringComparison.Ordinal));
        File.WriteAllText(path + ".bad", older);
        string stagingFile = $".{BooruSearchTabStore.FileName}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(Path.Combine(profile, stagingFile), older);

        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
        ProfileSnapshot snapshot = upgrade
            ? ProfileSnapshot.CaptureUpgrade(lease, backup, manifest, downloads, _ => long.MaxValue, default)
            : ProfileSnapshot.CaptureManual(lease, backup, manifest, downloads, _ => long.MaxValue, default);
        Assert.True(snapshot.LegacyInventoryMatches(profile, default));
        snapshot.Write(backup);
        snapshot.VerifyData(backup);
        Assert.Equal(older, File.ReadAllText(path));
        foreach (string file in Directory.EnumerateFiles(Path.Combine(backup, ProfileSnapshot.DataName)))
            AssertClean(File.ReadAllText(file));
        Assert.DoesNotContain(snapshot.Files, file => file.Name == stagingFile || file.Name == BooruSearchTabStore.FileName + ".bad");

        string restoredProfile = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restoredProfile, default);
        using (ProfileLease restored = ProfileLease.Acquire(restoredProfile))
        {
            restored.Admission.CompleteStartup();
            CheckState(new BooruSearchTabStore(restored).Read());
        }

        CheckState(await store.RestoreAsync());
        AssertClean(File.ReadAllText(path));

        void CheckState(BooruSearchTabState? state)
        {
            Assert.NotNull(state);
            Assert.Equal(0, state.ActiveIndex);
            Assert.Collection(state.Tabs,
                tab => Assert.Equal(navigable with { Input = null }, tab),
                tab => Assert.Equal(other, tab));
        }
    }

    [Fact]
    public async Task RestoreRemovesEncodedAccountFieldsFromLegacyStartDraft()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        string path = Path.Combine(profile.Path, BooruSearchTabStore.FileName);
        string encoded = Dapi + "&%61pi%5Fkey=" + KeyMarker + "&USER%5FID=" + UserMarker;
        File.WriteAllText(path, $$"""
            {"version":1,"providerId":"danbooru","activeIndex":0,"tabs":[null],"allTabsClosable":true,"draft":{
              "mode":1,"input":"{{encoded}}","query":null,"postId":null,"page":1,"isEnd":true,"empty":false,"rows":[]
              }
            }
            """);

        BooruSearchTabState state = Assert.IsType<BooruSearchTabState>(await new BooruSearchTabStore(lease).RestoreAsync());
        Assert.Null(Assert.Single(state.Tabs));
        BooruSearchTabTarget draft = Assert.IsType<BooruSearchTabTarget>(state.StartDraft);
        Assert.Equal(BooruInputMode.Post, draft.Mode);
        Assert.Null(draft.Input);
        string saved = File.ReadAllText(path);
        AssertClean(saved);
        using JsonDocument document = JsonDocument.Parse(saved);
        Assert.Equal(2, document.RootElement.GetProperty("version").GetInt32());
    }

    private static void AssertClean(string text)
    {
        Assert.DoesNotContain(KeyMarker, text, StringComparison.Ordinal);
        Assert.DoesNotContain(UserMarker, text, StringComparison.Ordinal);
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
