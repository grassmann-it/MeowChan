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
    private const string DerpibooruMarker = "SYNTHETIC_DERPIBOORU_DRAFT_MARKER";
    private const string Dapi = "https://gelbooru.com/index.php?page=dapi&s=post&q=index";
    private const string SensitiveLink = Dapi + "&api_key=" + KeyMarker + "&user_id=" + UserMarker;
    private const string DerpibooruLink = "https://derpibooru.org/images/42?key=" + DerpibooruMarker;
    private const string DraftTag = "sky_blue";
    private const string DraftSuffix = " cat";
    private const string EmbeddedDerpibooruLink = DraftTag + DerpibooruLink + DraftSuffix;
    private const string DerpibooruLinkWithApostrophe = "https://derpibooru.org/images/42?q=artist:artist's_name&key=" + DerpibooruMarker;
    private const string EmbeddedDerpibooruLinkWithApostrophe = DraftTag + DerpibooruLinkWithApostrophe + DraftSuffix;
    private const string PublicPostLink = "https://gelbooru.com/index.php?page=post&s=view&id=42";
    private const string RegularDraft = "  user_id sky_blue  ";
    private const string AlternateInstance = "fixture-alternate";

    [Theory]
    [InlineData(false, SensitiveLink, false)]
    [InlineData(true, SensitiveLink, false)]
    [InlineData(false, null, false)]
    [InlineData(false, DerpibooruLink, false)]
    [InlineData(true, DerpibooruLink, false)]
    [InlineData(false, EmbeddedDerpibooruLink, false)]
    [InlineData(false, EmbeddedDerpibooruLink, true)]
    [InlineData(false, DerpibooruLinkWithApostrophe, false)]
    [InlineData(false, EmbeddedDerpibooruLinkWithApostrophe, false)]
    [InlineData(false, EmbeddedDerpibooruLinkWithApostrophe, true)]
    public void UnsentAccountPasteIsDiscardedByWorkbenchSave(bool postMode, string? paste, bool startDraft) => BooruComponentDispatcher.Run(() =>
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
        bool embedded = paste is EmbeddedDerpibooruLink or EmbeddedDerpibooruLinkWithApostrophe;
        bool foreignSource = embedded || paste is DerpibooruLink or DerpibooruLinkWithApostrophe;
        string expectedProvider = foreignSource ? "danbooru" : "gelbooru";
        using (BooruPage page = new(gelbooruServices, [gelbooruServices, alternateServices]))
        {
            BooruComponentDispatcher.Wait(page.RestoreSearchTabs(store, new Config()));
            BooruSearchTabs tabs = page.View.SearchTabs;
            BooruSearchModel search = page.Model.Search;
            if (!startDraft)
            {
                tabs.Add(copyCurrent: false);
                tabs.SelectSource("danbooru", AlternateInstance);
                search.SetInput(RegularDraft);
                tabs.Add(copyCurrent: false);
                tabs.SelectSource("gelbooru", BooruPostKey.DefaultInstance);
                search.SetMode(BooruInputMode.Post);
                search.SetInput(PublicPostLink);
                tabs.Add(copyCurrent: false);
            }
            if (foreignSource) tabs.SelectSource(expectedProvider, AlternateInstance);
            search.SetMode(postMode ? BooruInputMode.Post : BooruInputMode.Tags);
            if (embedded) search.SetInput(DraftTag + DraftSuffix);
            string input = paste ?? Dapi + "&tags=" + KeyMarker
                + new string('x', BooruSearchTabTarget.MaximumDraftLength) + "&api_key=" + KeyMarker;
            search.SetInput(input);
            Assert.Equal(input, search.View.Input);
            Assert.Equal(expectedProvider, search.View.ProviderId);
        }
        Assert.True(BooruComponentDispatcher.Wait(store.PendingSave));

        string payload = File.ReadAllText(Path.Combine(profile.Path, BooruSearchTabStore.FileName));
        AssertClean(payload);
        using BooruPage reopened = new(gelbooruServices, [gelbooruServices, alternateServices]);
        BooruComponentDispatcher.Wait(reopened.RestoreSearchTabs(new BooruSearchTabStore(lease), new Config()));
        BooruSearchTabs restored = reopened.View.SearchTabs;
        Assert.Equal(expectedProvider, reopened.Model.Search.View.ProviderId);
        if (foreignSource) Assert.Equal(AlternateInstance, reopened.Model.Search.View.InstanceId);
        Assert.Equal(postMode ? BooruInputMode.Post : BooruInputMode.Tags, reopened.Model.Search.View.Mode);
        Assert.Empty(reopened.Model.Search.View.Input);
        if (startDraft)
        {
            Assert.Empty(restored.Ids);
            Assert.Null(restored.ActiveId);
        }
        else
        {
            Assert.Contains(RegularDraft, payload, StringComparison.Ordinal);
            Assert.Contains(PublicPostLink, payload, StringComparison.Ordinal);
            Assert.Equal(3, restored.Ids.Count);
            Assert.Equal(restored.Ids[2], restored.ActiveId);
            Assert.True(restored.Select(restored.Ids[1]));
            Assert.Equal(PublicPostLink, reopened.Model.Search.View.Input);
            Assert.Equal("42", reopened.Model.Search.View.Parsed.PostId);
            Assert.True(restored.Select(restored.Ids[0]));
            Assert.Equal(AlternateInstance, reopened.Model.Search.View.InstanceId);
            Assert.Equal(RegularDraft, reopened.Model.Search.View.Input);
        }
        Assert.Equal(0, gelbooru.Requests + alternate.Requests + harness.ProviderRequests);
    });

    [Theory]
    [InlineData(false, EmbeddedDerpibooruLink)]
    [InlineData(true, EmbeddedDerpibooruLink)]
    [InlineData(false, EmbeddedDerpibooruLinkWithApostrophe)]
    [InlineData(true, EmbeddedDerpibooruLinkWithApostrophe)]
    public async Task ProfileBackupCleansOlderV2BeforeAnyWorkbenchRestore(bool upgrade, string foreignInput)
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
        BooruSearchTabTarget foreign = new("danbooru", BooruPostKey.DefaultInstance, null, null, Input: "OLD_FOREIGN_DRAFT");
        BooruSearchTabTarget other = new("danbooru", AlternateInstance, null, null, Input: RegularDraft);
        store.Write(new(0, [navigable, foreign, other]));

        string path = Path.Combine(profile, BooruSearchTabStore.FileName);
        string side = Path.Combine(profile, BooruSearchTabStore.TitlesFileName);
        string clean = File.ReadAllText(path);
        string older = clean.Replace("OLD_DRAFT", SensitiveLink, StringComparison.Ordinal)
            .Replace("OLD_FOREIGN_DRAFT", foreignInput, StringComparison.Ordinal);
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
                tab => Assert.Equal(foreign with { Input = null }, tab),
                tab => Assert.Equal(other, tab));
        }
    }

    [Theory]
    [InlineData(Dapi + "&%61pi%5Fkey=" + KeyMarker + "&USER%5FID=" + UserMarker)]
    [InlineData("https://derpibooru.org/api/v1/json/images/42?filter_id=1&%6Bey=" + DerpibooruMarker)]
    [InlineData(DraftTag + "https://derpibooru.org/api/v1/json/images/42?filter_id=1&%6Bey=" + DerpibooruMarker + DraftSuffix)]
    [InlineData(EmbeddedDerpibooruLinkWithApostrophe)]
    public async Task BackupAndRestoreRemoveAccountFieldsFromLegacyStartDraft(string input)
    {
        using TempDirectory profile = new();
        using TempDirectory backup = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        string path = Path.Combine(profile.Path, BooruSearchTabStore.FileName);
        string legacy = $$"""
            {"version":1,"providerId":"danbooru","activeIndex":0,"tabs":[null],"allTabsClosable":true,"draft":{
              "mode":1,"input":"{{input}}","query":null,"postId":null,"page":1,"isEnd":true,"empty":false,"rows":[]
              }
            }
            """;
        File.WriteAllText(path, legacy);

        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
        ProfileSnapshot snapshot = ProfileSnapshot.CaptureManual(lease, backup.Path, manifest,
            Path.Combine(backup.Path, "downloads"), _ => long.MaxValue, default);
        snapshot.VerifyData(backup.Path);
        Assert.Equal(legacy, File.ReadAllText(path));
        string copied = File.ReadAllText(Path.Combine(backup.Path, ProfileSnapshot.DataName, BooruSearchTabStore.FileName));
        AssertClean(copied);
        using JsonDocument legacyDocument = JsonDocument.Parse(copied);
        using JsonDocument expected = JsonDocument.Parse(
            legacy.Replace($"\"input\":\"{input}\"", "\"input\":null", StringComparison.Ordinal));
        Assert.True(JsonElement.DeepEquals(expected.RootElement, legacyDocument.RootElement));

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

    [Theory]
    [InlineData(DerpibooruLinkWithApostrophe)]
    [InlineData("https://derpibooru.org/images/42?q=artist's name&key=" + DerpibooruMarker)]
    public void AcceptedPostAddressWithAccountAssignmentIsSensitive(string link)
    {
        Assert.Equal("42", BooruInput.Parse(BooruInputMode.Post, link, DerpibooruRules.SourceId).PostId);
        Assert.True(BooruTabDraftPrivacy.HasAccountFields(link));
    }

    [Theory]
    [InlineData("https://DERPIBOORU.ORG:443/images/42?%6Bey=" + DerpibooruMarker)]
    [InlineData("look (//derpibooru.org/images/42?KEY=" + DerpibooruMarker + ")")]
    [InlineData("derpibooru.org./images/42?key=" + DerpibooruMarker)]
    [InlineData("http://derpibooru.org/images/42?key=" + DerpibooruMarker)]
    public void RecognizesSupportedAccountPasteForms(string input) => Assert.True(BooruTabDraftPrivacy.HasAccountFields(input));

    [Theory]
    [InlineData("key=literal sky_blue")]
    [InlineData("https://example.test/images/42?key=literal")]
    [InlineData("https://derpibooru.org.example.test/images/42?key=literal")]
    [InlineData("https://derpibooru.org@example.test/images/42?key=literal")]
    [InlineData("https://derpibooru.org/search?q=cat%26key%3Dliteral")]
    [InlineData("https://derpibooru.org/search?q=key=literal")]
    [InlineData("https://derpibooru.org/search?q=artist's_name%26key%3Dliteral")]
    [InlineData("https://derpibooru.org/search?q=https://derpibooru.org/images/42?key=literal")]
    [InlineData("https://example.test/search?q=https://derpibooru.org/images/42?key=literal")]
    [InlineData("https://derpibooru.org/images/42#?key=literal")]
    [InlineData(DraftTag + "derpibooru.org/images/42?key=literal" + DraftSuffix)]
    [InlineData(DraftTag + "https://derpibooru.org/images/42" + DraftSuffix)]
    [InlineData(DraftTag + "https://derpibooru.org.example.test/images/42?key=literal" + DraftSuffix)]
    [InlineData(DraftTag + "https://example.test/derpibooru.org/images/42?key=literal" + DraftSuffix)]
    [InlineData(DraftTag + "https://derpibooru.org/search?q=cat%26key%3Dliteral" + DraftSuffix)]
    public void KeepsHarmlessUsesOfKey(string input) => Assert.False(BooruTabDraftPrivacy.HasAccountFields(input));

    private static void AssertClean(string text)
    {
        Assert.DoesNotContain(KeyMarker, text, StringComparison.Ordinal);
        Assert.DoesNotContain(UserMarker, text, StringComparison.Ordinal);
        Assert.DoesNotContain(DerpibooruMarker, text, StringComparison.Ordinal);
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
