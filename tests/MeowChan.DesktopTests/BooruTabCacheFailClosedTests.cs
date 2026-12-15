using System.Text.Json;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

// H9 (review R4 Neon): the tab store and the profile snapshot only redacted cached rows while booru-content.json was Ready.
// An unreadable or newer document must fail closed: no claim and no thumbnail of any cached row reaches the disk.
public sealed class BooruTabCacheFailClosedTests
{
    private const string Unreadable = "{";
    private const string Newer = """{"schemaVersion":99}""";

    [Theory]
    [InlineData(Unreadable)]
    [InlineData(Newer)]
    public async Task TabSavesAndProfileSnapshotsRedactEveryRowWhileTheRulesCannotBeRead(string rules)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.Admission.CompleteStartup();
        File.WriteAllText(Path.Combine(profile, BooruContentProfileStore.FileName), rules);
        Assert.NotEqual(BooruContentProfileState.Ready, new BooruContentProfileStore(lease).Load().State);

        BooruSearchTabStore store = new(lease);
        BooruSearchTabState state = State();
        store.Write(state);
        AssertOnlyKeys(Path.Combine(profile, BooruTabDocument.FileName));
        Assert.True(await store.Save(state));
        AssertOnlyKeys(Path.Combine(profile, BooruTabDocument.FileName));

        // A copy written by an older or external writer still passes through the snapshot redaction.
        WriteRaw(profile, state);
        foreach (bool upgrade in new[] { false, true })
        {
            string backup = Directory.CreateDirectory(Path.Combine(root.Path, "backups", upgrade ? "upgrade" : "manual")).FullName;
            ProfileSnapshot snapshot = BooruTestSupport.CaptureProfileBackup(lease, backup, root.Path, upgrade);
            string restored = Path.Combine(root.Path, upgrade ? "restored-upgrade" : "restored-manual");
            snapshot.Restore(backup, restored, default);
            AssertOnlyKeys(Path.Combine(restored, BooruTabDocument.FileName));
        }
    }

    [Fact]
    public void AProfileWithoutAChoiceKeepsItsCachedRowsForTheFirstConfirmation()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        Assert.Equal(BooruContentProfileState.Missing, new BooruContentProfileStore(lease).Load().State);
        new BooruSearchTabStore(lease).Write(State());
        BooruSearchTabTarget saved = Assert.Single(Assert.IsType<BooruSearchTabState>(new BooruSearchTabStore(lease).Read()).Tabs)!;
        Assert.All(saved.Rows!, row => Assert.False(row.IsKeyOnly));
    }

    private static BooruSearchTabState State() => new(0, [new("danbooru", BooruPostKey.DefaultInstance, null, "cat", Rows:
    [
        new(BooruUiFixtures.Post("41", rating: BooruRating.Explicit, rawRating: "e").Post, [11, 12, 13]),
        new(BooruUiFixtures.Post("42", rawRating: "g").Post, [21, 22, 23])
    ])]);

    private static void WriteRaw(string profile, BooruSearchTabState state) =>
        File.WriteAllBytes(Path.Combine(profile, BooruTabDocument.FileName),
            JsonSerializer.SerializeToUtf8Bytes(new { version = BooruTabDocument.Version, state }, BooruTabDocument.Json));

    private static void AssertOnlyKeys(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement rows = Assert.Single(document.RootElement.GetProperty("state").GetProperty("tabs").EnumerateArray()).GetProperty("rows");
        Assert.Equal(2, rows.GetArrayLength());
        foreach (JsonElement row in rows.EnumerateArray())
        {
            Assert.Equal(JsonValueKind.Null, row.GetProperty("preview").ValueKind);
            JsonElement post = row.GetProperty("post");
            Assert.Equal(0, post.GetProperty("fields").GetInt32());
            Assert.False(post.TryGetProperty("tags", out JsonElement tags) && tags.ValueKind == JsonValueKind.Array && tags.GetArrayLength() > 0);
            Assert.DoesNotContain("explicit", post.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
