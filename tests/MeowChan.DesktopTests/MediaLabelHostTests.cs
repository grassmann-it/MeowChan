using System.Text.Json.Nodes;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

public sealed class MediaLabelHostTests
{
    private static FavoriteAssetKey Key => new(new("fixture", "g", "42"), "777", "original", new string('a', 64));

    [Fact]
    public async Task StartupPublishesEmptyLabelsAndReloadsSavedLabelsBeforeTheFirstWrite()
    {
        using TempDirectory profile = new();
        new Config { DownloadsPaused = true }.SaveConfig(profile.Path);
        await using (DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>()))
        {
            await host.StartAsync();
            IReadOnlyList<MediaLabelEntry> labels = host.GetMediaLabels();
            Assert.Empty(labels);
            Assert.Same(labels, host.GetMediaLabels());
            Assert.Null(host.GetMediaLabel(Key));
            Assert.True((await host.SetMediaLabelAsync(Key, MediaLabelColors.Red)).Changed);
            Assert.True((await host.SetMediaRatingAsync(Key, 4)).Changed);
        }

        await using DesktopSessionHost reopened = new(profile.Path, Array.Empty<IImageBoard>());
        await reopened.StartAsync();
        Assert.Equal(4, reopened.GetMediaRating(Key));
        Assert.Equal(MediaLabelColors.Red, reopened.GetMediaLabel(Key));
        Assert.Equal(Key, Assert.Single(reopened.GetMediaLabels()).Key);
        Assert.True((await reopened.SetMediaLabelAsync(Key, MediaLabelColors.Blue)).Changed);
        Assert.Equal(MediaLabelColors.Blue, reopened.GetMediaLabel(Key));
        Assert.Equal(4, reopened.GetMediaRating(Key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACorruptSharedIndexRefusesWritesWithoutAffectingFavoritesOrTags(bool writeRating)
    {
        using TempDirectory profile = new();
        new Config { DownloadsPaused = true }.SaveConfig(profile.Path);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            MediaRatingStore ratings = new(profile.Path, lease);
            ratings.Set(Key, 3);
            ratings.SetLabel(Key, MediaLabelColors.Red);
            new FavoriteStore(profile.Path, lease).SetFavorite(new(Key, 42, "picture.png"), true);
            PrivateTagStore tags = new(profile.Path, lease);
            TagId tag = tags.Define("existing").Tag;
            tags.SetThread(tag, Key.Thread, true);
        }
        string path = Path.Combine(profile.Path, "media-ratings.json");
        JsonObject broken = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        broken["Labels"]![0]!["Color"] = "unrecognized";
        File.WriteAllText(path, broken.ToJsonString());
        byte[] before = File.ReadAllBytes(path);
        byte[] backup = File.ReadAllBytes(path + ".bak");

        await using DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        Assert.Throws<InvalidDataException>(() => host.GetMediaRating(Key));
        Assert.Equal(Key, Assert.Single(host.GetFavorites()).Key);
        Assert.Equal("existing", Assert.Single(host.GetPrivateTagSnapshot().Snapshot!.TagsOf(Key.Thread)).Name.Display);
        Assert.Throws<InvalidDataException>(() => host.GetMediaLabels());
        Assert.Throws<InvalidDataException>(() => host.GetMediaLabel(Key));

        if (writeRating)
            await Assert.ThrowsAsync<InvalidDataException>(() => host.SetMediaRatingAsync(Key, 5));
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => host.SetMediaLabelAsync(Key, MediaLabelColors.Yellow));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(backup, File.ReadAllBytes(path + ".bak"));
        Assert.Equal(Key, Assert.Single(host.GetFavorites()).Key);
        Assert.Equal("existing", Assert.Single(host.GetPrivateTagSnapshot().Snapshot!.TagsOf(Key.Thread)).Name.Display);
    }
}
