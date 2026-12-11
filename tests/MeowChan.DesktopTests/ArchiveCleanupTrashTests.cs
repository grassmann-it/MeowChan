using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ArchiveCleanupTrashTests
{
    [Fact]
    public void ProtectedFilesRequireOptInAndOriginalsCanBeRestored() => BooruComponentDispatcher.Run(async () =>
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return;
        using var temp = new TempDirectory();
        var (profile, paths) = await SeedAsync(temp.Path);
        await using var host = new DesktopSessionHost(profile, []) { ReadKnownTrashProfiles = null };
        await host.StartAsync();

        var inventory = await host.PrepareArchiveCleanupTrashAsync([], default);
        Assert.True(inventory.Preview.Complete, string.Join("\n", inventory.Preview.Errors));
        Assert.False(inventory.Preview.IsStale);
        var candidates = inventory.Files.Values.SelectMany(files => files).ToDictionary(file => file.Path);
        Assert.Equal(paths.Length, candidates.Count);
        var protectedFile = candidates[paths[0]];
        Assert.Equal(new[]
        {
            ArchiveCleanupReason.PrivateTag, ArchiveCleanupReason.MediaFavorite, ArchiveCleanupReason.MediaRating,
            ArchiveCleanupReason.MediaLabel, ArchiveCleanupReason.MediaAlbum
        }, protectedFile.Protections);
        Assert.All(paths.Skip(1), path => Assert.Empty(candidates[path].Protections));

        var refused = await host.MoveArchiveCleanupToTrashAsync(inventory, [protectedFile], [], [], false, null, default);
        Assert.Empty(refused.Moved);
        Assert.NotEmpty(refused.Errors);
        Assert.All(paths, path => Assert.True(File.Exists(path)));

        // The last file is an unassigned but manifest-owned original.
        var moved = await host.MoveArchiveCleanupToTrashAsync(inventory, [protectedFile, candidates[paths[^1]]],
            [], [], true, null, default);
        Assert.Empty(moved.Errors);
        Assert.Equal(2, moved.Moved.Count);
        foreach (var entry in moved.Moved)
        {
            Assert.Equal(LegacyTrashPhase.Parked, entry.Phase);
            Assert.False(File.Exists(entry.OriginalPath));
            Assert.True(File.Exists(Path.Combine(entry.Payload.AbsoluteDirectory, entry.Payload.Name)));
            await host.RestoreLegacyTrashAsync(entry);
            Assert.Equal(Convert.FromHexString(entry.Snapshot.Evidence.Sha256),
                SHA256.HashData(File.ReadAllBytes(entry.OriginalPath)));
        }
        Assert.Empty(await host.ReadLegacyTrashAsync());
        await using var reader = await host.OpenArchiveReaderAsync();
        foreach (var file in candidates.Values)
            Assert.NotNull(await reader.ReadThreadAsync(file.Occurrence.Thread));
    });

    [Fact]
    public void SharedProfileNeedsAcknowledgementAndCancellationKeepsRemainingOriginals() => BooruComponentDispatcher.Run(async () =>
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return;
        using var temp = new TempDirectory();
        var (profile, paths) = await SeedAsync(temp.Path);
        var registry = new ProfileRegistry(Path.Combine(temp.Path, "profiles.json"));
        RegisterSharedProfile(temp.Path, registry);
        await using var host = new DesktopSessionHost(profile, []) { ReadKnownTrashProfiles = registry.Read };
        await host.StartAsync();

        var inventory = await host.PrepareArchiveCleanupTrashAsync([], default);
        var candidates = inventory.Files.Values.SelectMany(files => files).Where(file => file.Protections.Count == 0).ToArray();
        Assert.Equal(3, candidates.Length);
        var warnings = await host.ReadArchiveCleanupTrashWarningsAsync(candidates, default);
        Assert.Equal(new TrashProfileWarning("Shared test profile", Possible: false), Assert.Single(warnings));
        var refused = await host.MoveArchiveCleanupToTrashAsync(inventory, candidates, [], [], false, null, default);
        Assert.Empty(refused.Moved);
        Assert.IsType<LegacyTrashRefusal>(Assert.Single(refused.Errors));
        Assert.All(paths, path => Assert.True(File.Exists(path)));

        using var cancellation = new CancellationTokenSource();
        var result = await host.MoveArchiveCleanupToTrashAsync(inventory, candidates, [], warnings, false,
            new InlineProgress(index => { if (index == 1) cancellation.Cancel(); }), cancellation.Token);
        Assert.True(result.Canceled);
        Assert.False(File.Exists(Assert.Single(result.Moved).OriginalPath));
        Assert.Empty(result.Errors);
        Assert.All(candidates.Skip(1), candidate => Assert.True(File.Exists(candidate.Path)));
        Assert.True(File.Exists(paths[0]));
    });

    private sealed class InlineProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static async Task<(string Profile, string[] Paths)> SeedAsync(string root, string language = "en")
    {
        root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(root).Path;
        string profile = Path.Combine(root, "profile"), downloads = Path.Combine(root, "downloads");
        new Config
        {
            DownloadPath = downloads, DownloadsPaused = true, FirstRunSetupVersion = 1, Language = language,
            SaveUrlsOnExit = false, WorkspaceMode = "Advanced", AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string[] names = ["protected.bmp", "restore-one.bmp", "conflict.bmp", "loose-original.bmp"];
        List<string> paths = new();
        using var lease = ProfileLease.Acquire(profile);
        await using var catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        for (int i = 0; i < names.Length; i++)
        {
            var id = ArchiveCleanupFixtures.Id((100 + i).ToString());
            string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, id);
            string name = names[i], path = Path.Combine(directory, name);
            byte[] bmp = Convert.FromHexString("424D3A00000000000000360000002800000001000000010000000100180000000000040000000000000000000000000000000000000000000000");
            Array.Resize(ref bmp, 1024 * (i + 1));
            bmp[54] = (byte)(100 + i);
            await ArchiveCleanupFixtures.AssetsAsync(directory, new ArchiveCleanupFixtures.Asset("17", "original", name, name, bmp));
            CapturedPost post = new(id.Thread!, 1, PostFieldPresence.Attachments, Attachments: i == names.Length - 1
                ? [] : [new(0, "17", Url: "https://offline.invalid/" + name, OriginalFileName: name, PlannedPath: path, ExpectedSize: bmp.Length)]);
            await catalog.CapturePreservingRevisionsAsync(new(id, "https://offline.invalid/" + id.Thread, name,
                ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory, [post]));
            paths.Add(path);
            if (i != 0) continue;
            var key = new FavoriteAssetKey(id, "17", "original", Hash(bmp));
            new FavoriteStore(profile, lease).SetFavorite(new(key, bmp.Length, name), true);
            var ratings = new MediaRatingStore(profile, lease);
            ratings.Set(key, 4);
            ratings.SetLabel(key, MediaLabelColors.Red);
            var tags = new PrivateTagStore(profile, lease);
            tags.SetThread(tags.Define("Keep").Tag, id, true);
            var albums = new MediaAlbumStore(lease);
            await albums.CreateAsync(await albums.ReadAsync(), "Keep", [MediaAlbumMemberKey.BytesOf(Hash(bmp), bmp.Length)!.Value]);
        }
        return (profile, paths.ToArray());
    }

    internal static void RegisterSharedProfile(string root, ProfileRegistry registry)
    {
        string foreign = Path.Combine(root, "shared-profile");
        new Config { DownloadPath = Path.Combine(root, "downloads") }.SaveConfig(foreign);
        registry.Register(foreign, "Shared test profile", null, null, ProfileRegistry.DefaultLimit);
    }
}
