using System.Reflection;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

public sealed class BooruTabCatalogWorkTests
{
    [Fact]
    public async Task ReopeningTabsUsesTheWarmSessionCatalog()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string media = Path.Combine(temp.Path, "media");
        new Config { DownloadPath = media, AutomaticUpdateChecks = false }.SaveConfig(profile);
        Directory.CreateDirectory(media);
        File.WriteAllText(Path.Combine(profile, BooruContentProfileStore.FileName),
            """{"schemaVersion":1,"revision":1,"settings":{"maximumRating":"general","globalBlacklist":"","sourceBlacklists":[]}}""");
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            lease.Admission.CompleteStartup();
            BooruCatalogStore catalog = new(profile, lease);
            catalog.UpsertPost(new("danbooru", "42", BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
                Rating: BooruPostClaimRating.General, RawRating: "g", Tags: []), DateTimeOffset.UnixEpoch);
            new BooruSearchTabStore(lease).Write(new(0,
                [new("danbooru", "default", null, "cat", Rows: [new(BooruUiFixtures.Post("42").Post, null)])]));
            ProfileUpgrade.Complete(lease, []);
        }

        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
        BooruCatalogStore sessionCatalog = Assert.IsType<BooruCatalogStore>(host.ReadBooruCatalog()?.SourceStore);
        BooruSearchTabStore tabs = host.CreateBooruSearchTabStore();
        BooruCatalogStore tabCatalog = Assert.IsType<BooruCatalogStore>(typeof(BooruSearchTabStore)
            .GetField("_catalog", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(tabs));
        long fullReads = tabCatalog.Counters.FullReads;
        long hits = sessionCatalog.Counters.CachedReads;

        var restored = Assert.Single(Assert.IsType<BooruSearchTabState>(tabs.Read()).Tabs);
        Assert.False(Assert.Single(restored!.Rows!).IsKeyOnly);
        Assert.Equal(0, tabCatalog.Counters.FullReads - fullReads);
        Assert.Equal(1, sessionCatalog.Counters.CachedReads - hits);
    }
}
