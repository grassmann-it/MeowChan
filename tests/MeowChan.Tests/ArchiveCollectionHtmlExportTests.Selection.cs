using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Rules;
using MeowChan.Storage;
using MeowChan.Tests.Tags;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed partial class ArchiveCollectionHtmlExportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TextExportWithEqualPostCountKeepsBackupWhenRestoredProfileLacksPost101(bool collection)
    {
        using TempDirectory dir = new();
        ResourceId thread = new("4chan", "g", "100");
        ResourceId[] members = [thread];
        string destination = Path.Combine(dir.Path, "export");
        string media = Path.Combine(dir.Path, "originals");
        string originalProfile = Path.Combine(dir.Path, "original-profile");
        string restoredProfile = Path.Combine(dir.Path, "restored-profile");
        string relativePage = collection ? ArchiveCollectionHtmlExporter.PagePath(thread) : "index.html";
        string page = Path.Combine(destination, relativePage);
        await CaptureAsync(originalProfile, "101");
        Guid exportId;
        await using (ArchiveReader original = await ArchiveReader.OpenAsync(originalProfile))
        {
            if (collection)
            {
                var result = await ArchiveCollectionHtmlExporter.ExportAsync(original, members, destination);
                Assert.Equal(0, result.FileCount);
                Assert.Equal(2, result.PostCount);
                exportId = result.Metadata!.ExportId;
            }
            else
            {
                var result = await ArchiveHtmlExporter.ExportAsync(original, thread, destination);
                Assert.Equal(0, result.FileCount);
                Assert.Equal(2, result.PostCount);
                exportId = result.Metadata!.ExportId;
            }
        }
        byte[] oldPage = await File.ReadAllBytesAsync(page);
        Assert.Contains("Text of post 100", Encoding.UTF8.GetString(oldPage));
        Assert.Contains("Text of post 101", Encoding.UTF8.GetString(oldPage));
        await CaptureAsync(restoredProfile, "102");
        await using ArchiveReader restored = await ArchiveReader.OpenAsync(restoredProfile);

        IOException confirmation = await Assert.ThrowsAsync<IOException>(() => UpdateAsync(false));
        Assert.Contains("Confirm keeping its backup", confirmation.Message);
        Assert.Equal(oldPage, await File.ReadAllBytesAsync(page));

        string backup = Assert.IsType<string>(await UpdateAsync(true));
        Assert.Equal(oldPage, await File.ReadAllBytesAsync(Path.Combine(backup, relativePage)));
        string updated = await File.ReadAllTextAsync(page);
        Assert.Contains("Text of post 100", updated);
        Assert.Contains("Text of post 102", updated);
        Assert.DoesNotContain("Text of post 101", updated);

        async Task<string?> UpdateAsync(bool confirm)
        {
            if (collection)
            {
                var before = await ArchiveCollectionHtmlExporter.InspectAsync(destination, members);
                return (await ArchiveCollectionHtmlExporter.UpdateAsync(restored, members, destination, exportId, 1,
                    before.ObservedFingerprint, confirmPreserveBackup: confirm)).BackupDirectory;
            }
            return (await ArchiveHtmlExporter.UpdateAsync(restored, thread, destination, exportId, 1,
                confirmPreserveBackup: confirm)).BackupDirectory;
        }

        async Task CaptureAsync(string profile, string reply)
        {
            using ProfileLease lease = ProfileLease.Acquire(profile);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
            await catalog.CaptureAsync(Snapshot(thread, media) with
            {
                Posts =
                [
                    new("100", 0, PostFieldPresence.Html, Html: "Text of post 100"),
                    new(reply, 1, PostFieldPresence.Html, Html: "Text of post " + reply)
                ]
            });
        }
    }

    [Theory]
    [InlineData(false, "unchanged")]
    [InlineData(false, "directory")]
    [InlineData(false, "same-key")]
    [InlineData(false, "missing-manifest")]
    [InlineData(true, "unchanged")]
    [InlineData(true, "directory")]
    [InlineData(true, "same-key")]
    [InlineData(true, "missing-manifest")]
    public async Task ExclusiveGalleryOnlyPublishesUnboundOriginalsProvenAtSnapshot(bool collection, string change)
    {
        using TempDirectory dir = new();
        string profile = Path.Combine(dir.Path, "profile");
        string media = Path.Combine(dir.Path, "selected");
        string other = Path.Combine(dir.Path, "other");
        const string selectedName = "authorized-original.png", otherName = "other-threads-original.png",
            boundName = "explicitly-bound.png";
        byte[] otherBytes = [9, 7, 5, 3], boundBytes = [1, 3, 5, 7];
        Directory.CreateDirectory(media);
        if (change != "missing-manifest")
            await LocalMediaTagResolverTests.WriteLegacyManifestAsync(media, (selectedName, "selected", Bytes));
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(other, (otherName, "other", otherBytes),
            (boundName, "bound", boundBytes));
        await CommittedMediaTestFixture.BindAsync(other, First,
            [new(First.Thread!, 0, PostFieldPresence.All,
                Attachments: [new(0, "bound", Url: "https://offline.invalid/" + boundName, OriginalFileName: boundName)])]);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.RegisterThreadAsync(new(First, Snapshot(First, media).Url, "First", media, false));
        await catalog.RegisterThreadAsync(new(Second, Snapshot(Second, other).Url, "Second", other, false));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);

        ProfileDirectoryIdentity? before = ProfileDirectoryIdentity.TryCapture(media);
        bool reachedRender = false;
        void AtRender()
        {
            if (reachedRender) return;
            reachedRender = true;
            if (change == "unchanged") return;
            if (change == "directory")
            {
                Directory.Move(media, Path.Combine(dir.Path, "previous"));
                Directory.Move(other, media);
                return;
            }
            // Replace the inventory in place: the new inventory has the exact same directory key
            // (even the same birth time), without depending on an inode allocator or a product hook.
            foreach (string file in Directory.GetFiles(other))
                File.Copy(file, Path.Combine(media, Path.GetFileName(file)), overwrite: true);
            if (change == "same-key")
                Assert.True(Assert.IsType<ProfileDirectoryIdentity>(before).Matches(media));
        }

        string destination = Path.Combine(dir.Path, "export");
        string page;
        if (collection)
        {
            var result = await ArchiveCollectionHtmlExporter.ExportAsync(reader, [First], destination,
                progress: new InlineProgress(_ => AtRender()));
            page = Path.Combine(destination, Assert.Single(result.Metadata!.Members).PagePath);
        }
        else
        {
            var result = await ArchiveHtmlExporter.ExportAsync(reader, First, destination,
                progress: new SingleExportProgress(value =>
                {
                    if (value.Phase == ArchiveHtmlExportPhase.ReadingMedia) AtRender();
                }));
            page = result.IndexPath;
        }
        Assert.True(reachedRender);
        string html = await File.ReadAllTextAsync(page);
        Assert.DoesNotContain(otherName, html);
        Assert.DoesNotContain(Digest(otherBytes), html);
        string mediaPrefix = collection ? "../media/" : "media/";
        if (change == "unchanged")
        {
            Assert.Contains(selectedName, html);
            Assert.Contains("href=\"" + mediaPrefix + Digest(Bytes) + ".png\"", html);
            AssertExportedBytes(destination, Bytes);
        }
        else
        {
            Assert.DoesNotContain(selectedName, html);
            Assert.DoesNotContain(Digest(Bytes), html);
            Assert.Contains(boundName, html);
            Assert.Contains("href=\"" + mediaPrefix + Digest(boundBytes) + ".png\"", html);
            AssertExportedBytes(destination, boundBytes);
        }
    }

    [Theory]
    [InlineData(false, "directory")]
    [InlineData(true, "directory")]
    [InlineData(false, "manifest")]
    [InlineData(true, "manifest")]
    [InlineData(false, "old-catalog")]
    [InlineData(true, "old-catalog")]
    public async Task GalleryOmitsUnboundOriginalsReplacedBeforeSnapshot(bool collection, string change)
    {
        using TempDirectory dir = new();
        string profile = Path.Combine(dir.Path, "profile");
        string media = Path.Combine(dir.Path, "selected");
        string foreign = Path.Combine(dir.Path, "unregistered");
        const string foreignName = "unrelated-original.png";
        byte[] foreignBytes = [9, 7, 5, 3];
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(media, ("selected.png", "selected", Bytes));
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(foreign, (foreignName, "foreign", foreignBytes));
        ArchiveThreadRegistration registration = new(First, Snapshot(First, media).Url, "First", media, false);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
            await catalog.RegisterThreadAsync(registration);

        if (change == "old-catalog")
        {
            // Simulate a path-only registration written by the previous catalog version.
            using SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(profile, "archive.db"), SqliteOpenMode.ReadWrite);
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE archive_export_media_registrations";
            command.ExecuteNonQuery();
        }
        if (change == "manifest")
        {
            foreach (string file in Directory.GetFiles(foreign))
                File.Copy(file, Path.Combine(media, Path.GetFileName(file)), overwrite: true);
        }
        else
        {
            Directory.Move(media, Path.Combine(dir.Path, "previous"));
            Directory.Move(foreign, media);
        }

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        Assert.Equal(new[] { media }, await reader.GetMediaDirectoriesAsync(First));
        MediaAssetReference foreignAsset = Assert.Single((await MediaAssetReader.OpenAsync(media)).GetPage(0, 10));
        Assert.Equal(foreignName, foreignAsset.OriginalFileName);
        Assert.Equal(Digest(foreignBytes), foreignAsset.Sha256);
        await AssertNoForeignMediaAsync("first-export");

        // Opening the writer and re-registering the same path must not bless the replacement.
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
            await catalog.RegisterThreadAsync(registration);
        await AssertNoForeignMediaAsync("after-reregistration");

        async Task AssertNoForeignMediaAsync(string name)
        {
            string destination = Path.Combine(dir.Path, name);
            string page;
            if (collection)
            {
                var result = await ArchiveCollectionHtmlExporter.ExportAsync(reader, [First], destination);
                Assert.Equal(0, result.FileCount);
                page = Path.Combine(destination, Assert.Single(result.Metadata!.Members).PagePath);
            }
            else
            {
                var result = await ArchiveHtmlExporter.ExportAsync(reader, First, destination);
                Assert.Equal(0, result.FileCount);
                page = result.IndexPath;
            }
            string html = await File.ReadAllTextAsync(page);
            Assert.DoesNotContain(foreignName, html);
            Assert.DoesNotContain(Digest(foreignBytes), html);
            AssertExportedBytes(destination);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CollectionKeepsReducedThreadPageEvenWhenSharedMediaInventoryIsUnchanged(bool withPosts)
    {
        using TempDirectory dir = new();
        string profile = Path.Combine(dir.Path, "profile");
        string firstMedia = Path.Combine(dir.Path, "first");
        string secondMedia = Path.Combine(dir.Path, "second");
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(firstMedia, ("first.png", "first", Bytes));
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(secondMedia, ("second.png", "second", Bytes));
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        CapturedThreadSnapshot firstThread = Snapshot(First, firstMedia);
        if (withPosts)
            await catalog.CapturePreservingRevisionsAsync(firstThread with
            {
                Posts = [firstThread.Posts[0] with { Attachments = [new(0, "first", ExpectedSize: Bytes.Length)] }]
            });
        else
            await catalog.RegisterThreadAsync(new(First, firstThread.Url, "First", firstMedia, false));
        await catalog.RegisterThreadAsync(new(Second, Snapshot(Second, secondMedia).Url, "Second", secondMedia, false));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        ResourceId[] members = [First, Second];
        string destination = Path.Combine(dir.Path, "collection");
        await ArchiveCollectionHtmlExporter.ExportAsync(reader, members, destination);
        var first = await ArchiveCollectionHtmlExporter.InspectAsync(destination, members);
        var unchanged = await ArchiveCollectionHtmlExporter.UpdateAsync(reader, members, destination,
            first.Metadata.ExportId, 1, first.ObservedFingerprint);
        Assert.Null(unchanged.BackupDirectory);
        var before = await ArchiveCollectionHtmlExporter.InspectAsync(destination, members);
        string page = before.Metadata.Members[0].PagePath;
        byte[] oldPage = await File.ReadAllBytesAsync(Path.Combine(destination, page));
        string link = "../media/" + Digest(Bytes) + ".png";
        Assert.Contains(link, System.Text.Encoding.UTF8.GetString(oldPage));

        ResourceId other = First with { Thread = "999" };
        await catalog.RegisterThreadAsync(new(other, Snapshot(other, firstMedia).Url, "Other", firstMedia, false));
        IOException confirmation = await Assert.ThrowsAsync<IOException>(() => ArchiveCollectionHtmlExporter.UpdateAsync(reader, members, destination,
            before.Metadata.ExportId, 2, before.ObservedFingerprint));
        Assert.Contains("Confirm keeping its backup", confirmation.Message);
        Assert.Equal(oldPage, await File.ReadAllBytesAsync(Path.Combine(destination, page)));

        var reduced = await ArchiveCollectionHtmlExporter.UpdateAsync(reader, members, destination,
            before.Metadata.ExportId, 2, before.ObservedFingerprint, confirmPreserveBackup: true);
        string backup = Assert.IsType<string>(reduced.BackupDirectory);
        Assert.Equal(oldPage, await File.ReadAllBytesAsync(Path.Combine(backup, page)));
        Assert.DoesNotContain(link, await File.ReadAllTextAsync(Path.Combine(destination, page)));
        Assert.Contains(link, await File.ReadAllTextAsync(Path.Combine(destination, reduced.Metadata!.Members[1].PagePath)));
        Assert.Equal(before.Metadata.Members.Select(member => member.PostCount), reduced.Metadata.Members.Select(member => member.PostCount));
        Assert.Equal(before.Metadata.Files.Where(file => file.Path.StartsWith("media/", StringComparison.Ordinal)),
            reduced.Metadata.Files.Where(file => file.Path.StartsWith("media/", StringComparison.Ordinal)));
        AssertExportedBytes(destination, Bytes);
        AssertExportedBytes(backup, Bytes);
    }

    [Fact]
    public async Task CollectionKeepsVersion113GalleryWhenAnotherThreadStillLinksToTheSameImage()
    {
        using TempDirectory dir = new();
        string profile = Path.Combine(dir.Path, "profile");
        string galleryMedia = Path.Combine(dir.Path, "gallery");
        string postMedia = Path.Combine(dir.Path, "post");
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(galleryMedia, ("historical-name.png", "loose", Bytes));
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(postMedia, ("bound.png", "bound", Bytes));
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.RegisterThreadAsync(new(First, Snapshot(First, galleryMedia).Url, "Gallery", galleryMedia, false));
        CapturedThreadSnapshot post = Snapshot(Second, postMedia) with
        {
            Posts = [new(Second.Thread!, 0, PostFieldPresence.Attachments,
                Attachments: [new(0, "bound", Url: "https://offline.invalid/bound.png", ExpectedSize: Bytes.Length)])]
        };
        await CommittedMediaTestFixture.BindAsync(postMedia, Second, post.Posts);
        await catalog.CapturePreservingRevisionsAsync(post);
        string destination = Path.Combine(dir.Path, "collection");
        ResourceId[] members = [First, Second];
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        ArchiveCollectionHtmlExportResult initial = await ArchiveCollectionHtmlExporter.ExportAsync(reader, members, destination);
        ArchiveCollectionExportMetadata metadata = initial.Metadata!;
        string galleryPage = metadata.Members[0].PagePath;
        string galleryPath = Path.Combine(destination, galleryPage);
        string galleryHtml = await File.ReadAllTextAsync(galleryPath);
        Assert.Contains("<article id=\"saved-media\"><h2>", galleryHtml);
        // The 1.1.3 renderer used an unanchored gallery. Receipt the historical page bytes.
        string historicalMarkup = galleryHtml.Replace("<article id=\"saved-media\"><h2>", "<article><h2>", StringComparison.Ordinal);
        byte[] historicalHtml = Encoding.UTF8.GetBytes(historicalMarkup);
        await File.WriteAllBytesAsync(galleryPath, historicalHtml);
        await File.WriteAllTextAsync(Path.Combine(destination, ArchiveCollectionExportMetadataFile.Name),
            JsonSerializer.Serialize(metadata with { Files = metadata.Files.Select(file => file.Path == galleryPage
                ? new ArchiveExportFile(galleryPage, historicalHtml.Length, Digest(historicalHtml)) : file).ToArray() }));
        // A 1.1.3 registration recorded the source path without a gallery proof.
        using (SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(profile, "archive.db"), SqliteOpenMode.ReadWrite))
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE archive_export_media_registrations";
            command.ExecuteNonQuery();
        }

        var before = await ArchiveCollectionHtmlExporter.InspectAsync(destination, members);
        Assert.False(before.RequiresBackup);
        string link = "href=\"../media/" + Digest(Bytes) + ".png\"";
        Assert.Contains(link, historicalMarkup);
        Assert.Contains("historical-name.png", historicalMarkup);
        IOException confirmation = await Assert.ThrowsAsync<IOException>(() => ArchiveCollectionHtmlExporter.UpdateAsync(reader, members,
            destination, before.Metadata.ExportId, before.Metadata.Generation, before.ObservedFingerprint));
        Assert.Contains("Confirm keeping its backup", confirmation.Message);
        Assert.Equal(historicalHtml, await File.ReadAllBytesAsync(galleryPath));

        var updated = await ArchiveCollectionHtmlExporter.UpdateAsync(reader, members, destination,
            before.Metadata.ExportId, before.Metadata.Generation, before.ObservedFingerprint, confirmPreserveBackup: true);
        string backup = Assert.IsType<string>(updated.BackupDirectory);
        Assert.Equal(historicalHtml, await File.ReadAllBytesAsync(Path.Combine(backup, galleryPage)));
        Assert.DoesNotContain(link, await File.ReadAllTextAsync(galleryPath));
        Assert.Contains(link, await File.ReadAllTextAsync(Path.Combine(destination, metadata.Members[1].PagePath)));
        Assert.Equal(initial.PostCount, updated.PostCount);
        Assert.Equal(initial.FileCount, updated.FileCount);
        AssertExportedBytes(destination, Bytes);
        AssertExportedBytes(backup, Bytes);
    }

    [Fact]
    public async Task CollectionKeepsBackupWhenOnePostLosesItsLinkToTheSameImage()
    {
        using TempDirectory dir = new();
        string profile = Path.Combine(dir.Path, "profile");
        string media = Path.Combine(dir.Path, "originals");
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(media, ("first.png", "one", png), ("second.png", "two", png));
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        string firstPost = First.Thread!, secondPost = "124";
        await catalog.CapturePreservingRevisionsAsync(Snapshot(First, media) with
        {
            Posts =
            [
                new(firstPost, 0, PostFieldPresence.Attachments, Attachments: [new(0, "one", ExpectedSize: png.Length)]),
                new(secondPost, 1, PostFieldPresence.Attachments, Attachments: [new(0, "two", ExpectedSize: png.Length)])
            ]
        });
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        ResourceId[] members = [First];
        string destination = Path.Combine(dir.Path, "collection");
        var initial = await ArchiveCollectionHtmlExporter.ExportAsync(reader, members, destination);
        Assert.Equal(2, initial.PostCount);
        Assert.Equal(1, initial.FileCount);
        var before = await ArchiveCollectionHtmlExporter.InspectAsync(destination, members);
        string page = Assert.Single(before.Metadata.Members).PagePath;
        string pagePath = Path.Combine(destination, page);
        byte[] oldPage = await File.ReadAllBytesAsync(pagePath);
        string oldHtml = await File.ReadAllTextAsync(pagePath);
        string link = "<a class=\"thumb\" href=\"../media/" + Digest(png) + ".png\"";
        Assert.Contains(link, Article(oldHtml, firstPost));
        Assert.Contains(link, Article(oldHtml, secondPost));

        MediaRuleStore rules = new(profile, lease);
        await rules.LoadAsync();
        await rules.SaveAsync([new MediaRule(MediaRuleScope.Global, types: new MediaTypeSelection(MediaTypeSelectionMode.Selected))]);
        await catalog.GetOrCreateDecisionAsync(new CandidateMetadata(new CandidateKey(First, "one"),
            new Uri("https://offline.invalid/first.png"), Path.Combine(media, "first.png"), png.Length, extension: ".png"), rules);
        IOException confirmation = await Assert.ThrowsAsync<IOException>(() => ArchiveCollectionHtmlExporter.UpdateAsync(
            reader, members, destination, before.Metadata.ExportId, before.Metadata.Generation, before.ObservedFingerprint));
        Assert.Contains("Confirm keeping its backup", confirmation.Message);
        Assert.Equal(oldPage, await File.ReadAllBytesAsync(pagePath));

        var updated = await ArchiveCollectionHtmlExporter.UpdateAsync(reader, members, destination,
            before.Metadata.ExportId, before.Metadata.Generation, before.ObservedFingerprint, confirmPreserveBackup: true);
        string backup = Assert.IsType<string>(updated.BackupDirectory);
        Assert.Equal(oldPage, await File.ReadAllBytesAsync(Path.Combine(backup, page)));
        Assert.Equal(initial.PostCount, updated.PostCount);
        Assert.Equal(initial.FileCount, updated.FileCount);
        Assert.Equal(new ArchiveCollectionExportOmission(First, firstPost, "one", ArchiveExportOmissionReason.ExcludedByRule),
            Assert.Single(updated.Omissions));
        string newHtml = await File.ReadAllTextAsync(pagePath);
        Assert.DoesNotContain(link, Article(newHtml, firstPost));
        Assert.Contains(link, Article(newHtml, secondPost));
        AssertExportedBytes(destination, png);
        AssertExportedBytes(backup, png);

        static string Article(string html, string postId) =>
            html.Split("<article id=\"" + ArchiveHtmlExporter.PostAnchor(postId) + "\"")[1].Split("</article>")[0];
    }

    private sealed class SingleExportProgress(Action<ArchiveHtmlExportProgress> report) : IProgress<ArchiveHtmlExportProgress>
    {
        public void Report(ArchiveHtmlExportProgress value) => report(value);
    }

    [Fact]
    public async Task ExportReadsProveExclusiveManifestsAfterTheCatalogReadAndReleaseTheirDirectories()
    {
        using TempDirectory dir = new();
        string profile = Path.Combine(dir.Path, "profile");
        string media = Path.Combine(dir.Path, "selected");
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(media, ("authorized-original.png", "selected", Bytes));
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.RegisterThreadAsync(new(First, Snapshot(First, media).Url, "First", media, false));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);

        ArchiveExportSnapshot single = Assert.IsType<ArchiveExportSnapshot>(await reader.ReadExportAsync(First, default));
        ArchiveExportSnapshot member = Assert.Single(await reader.ReadCollectionExportAsync([First], includeMedia: true, default));
        foreach (ArchiveExportSnapshot snapshot in new[] { single, member })
        {
            var proof = Assert.Single(snapshot.ExclusiveManifests);
            Assert.True(proof.Value.Directory.Matches(proof.Key));
        }
        Assert.Empty((await reader.ReadExportAsync(First, default, includeMedia: false))!.ExclusiveManifests);
        Assert.Null(await reader.ReadExportAsync(new ResourceId("4chan", "g", "404"), default));

        // The pinned directory handles are closed once the proofs are done: the folder can be moved right away.
        Directory.Move(media, Path.Combine(dir.Path, "moved"));
        Assert.Empty((await reader.ReadExportAsync(First, default))!.ExclusiveManifests);
    }

    [Theory]
    [InlineData("same")]
    [InlineData("leaf")]
    [InlineData("ancestor")]
    [InlineData("case")]
    public async Task SharedFolderPublishesOnlySelectedLegacyOriginalsAndRechecksOnUpdate(string aliasKind)
    {
        using TempDirectory dir = new();
        string profile = Path.Combine(dir.Path, "profile");
        string shared = Path.Combine(dir.Path, "physical", "shared");
        string exclusive = Path.Combine(dir.Path, "exclusive");
        byte[] foreign = [2, 4, 6, 8], weakOnly = [6, 7, 8], urlMatch = [3, 5, 7, 9], digestMatch = [4, 6, 8, 10];
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(shared,
            ("foreign.png", "reused-id", foreign), ("weak.png", "weak", weakOnly),
            ("url.png", "reused-id", urlMatch), ("digest.png", "digest", digestMatch));
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(exclusive, ("exclusive.png", "exclusive", Bytes));

        string selectedRoot = shared;
        if (aliasKind == "case")
        {
            selectedRoot = Path.Combine(Path.GetDirectoryName(shared)!, "SHARED");
            if (!Directory.Exists(selectedRoot)) return; // A case-sensitive volume has no such alias.
        }
        else if (aliasKind != "same")
        {
            string alias = Path.Combine(dir.Path, "existing-alias");
            try { Directory.CreateSymbolicLink(alias, aliasKind == "leaf" ? shared : Path.GetDirectoryName(shared)!); }
            catch (Exception error) when (OperatingSystem.IsWindows()
                && error is UnauthorizedAccessException or PlatformNotSupportedException or IOException)
            { return; }
            selectedRoot = aliasKind == "leaf" ? alias : Path.Combine(alias, "shared");
            Assert.NotEqual(shared, selectedRoot);
        }

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.RegisterThreadAsync(new(First, Snapshot(First, exclusive).Url, "Media only", exclusive, false));
        await catalog.RegisterThreadAsync(new(First, Snapshot(First, selectedRoot).Url, "Media only", selectedRoot, false));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);

        // While both roots belong to First, its media-only gallery can read every manifest original.
        string singlePath = Path.Combine(dir.Path, "single");
        string collectionPath = Path.Combine(dir.Path, "collection");
        var single = await ArchiveHtmlExporter.ExportAsync(reader, First, singlePath);
        var collection = await ArchiveCollectionHtmlExporter.ExportAsync(reader, [First], collectionPath);
        AssertExportedBytes(singlePath, Bytes, foreign, weakOnly, urlMatch, digestMatch);
        AssertExportedBytes(collectionPath, Bytes, foreign, weakOnly, urlMatch, digestMatch);

        CapturedThreadSnapshot captured = Snapshot(Second, shared);
        await catalog.CapturePreservingRevisionsAsync(captured with
        {
            Posts = [captured.Posts[0] with { Attachments = [
                new(0, "weak", Url: "https://different.invalid/weak.png", ExpectedSize: weakOnly.Length),
                new(1, "reused-id", Url: "https://offline.invalid/url.png", ExpectedSize: urlMatch.Length),
                new(2, "digest", Url: "https://different.invalid/digest.png") { ExpectedSha256 = Digest(digestMatch) },
                new(3, "reused-id", Url: "https://offline.invalid/foreign.png") { ExpectedSha256 = Digest(Bytes) },
            ] }],
        });
        var singleBefore = await ArchiveHtmlExporter.InspectAsync(singlePath, First);
        var collectionBefore = await ArchiveCollectionHtmlExporter.InspectAsync(collectionPath, [First]);
        // Narrowing the gallery removes four published media files and requires confirmation.
        await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.UpdateAsync(reader, First, singlePath,
            singleBefore.Metadata.ExportId, 1, expectedObservedFingerprint: singleBefore.ObservedFingerprint));
        await Assert.ThrowsAsync<IOException>(() => ArchiveCollectionHtmlExporter.UpdateAsync(reader, [First], collectionPath,
            collectionBefore.Metadata.ExportId, 1, collectionBefore.ObservedFingerprint));
        AssertExportedBytes(singlePath, Bytes, foreign, weakOnly, urlMatch, digestMatch);
        AssertExportedBytes(collectionPath, Bytes, foreign, weakOnly, urlMatch, digestMatch);

        var singleUpdate = await ArchiveHtmlExporter.UpdateAsync(reader, First, singlePath, singleBefore.Metadata.ExportId, 1,
            confirmPreserveBackup: true, expectedObservedFingerprint: singleBefore.ObservedFingerprint);
        var collectionUpdate = await ArchiveCollectionHtmlExporter.UpdateAsync(reader, [First], collectionPath,
            collectionBefore.Metadata.ExportId, 1, collectionBefore.ObservedFingerprint, confirmPreserveBackup: true);
        AssertExportedBytes(Assert.IsType<string>(singleUpdate.BackupDirectory), Bytes, foreign, weakOnly, urlMatch, digestMatch);
        AssertExportedBytes(Assert.IsType<string>(collectionUpdate.BackupDirectory), Bytes, foreign, weakOnly, urlMatch, digestMatch);
        Assert.Equal(2, singleUpdate.Metadata!.Generation);
        Assert.Equal(2, collectionUpdate.Metadata!.Generation);
        Assert.Equal(single.Metadata!.ExportId, singleUpdate.Metadata.ExportId);
        Assert.Equal(collection.Metadata!.ExportId, collectionUpdate.Metadata.ExportId);
        AssertExportedBytes(singleUpdate.Directory, Bytes);
        AssertExportedBytes(collectionUpdate.Directory, Bytes);

        var mediaOnly = await ArchiveHtmlExporter.ExportAsync(reader, First, Path.Combine(dir.Path, "fresh-gallery"));
        AssertExportedBytes(mediaOnly.Directory, Bytes);
        Assert.DoesNotContain(Digest(foreign), await File.ReadAllTextAsync(mediaOnly.IndexPath));
        var legacyPosts = await ArchiveHtmlExporter.ExportAsync(reader, Second, Path.Combine(dir.Path, "fresh-posts"));
        AssertExportedBytes(legacyPosts.Directory, urlMatch, digestMatch);
        Assert.Equal(2, legacyPosts.Omissions.Count);
        Assert.All(legacyPosts.Omissions, omission => Assert.Equal(ArchiveExportOmissionReason.DifferentVersion, omission.Reason));

        var mixed = await ArchiveCollectionHtmlExporter.ExportAsync(reader, [First, Second], Path.Combine(dir.Path, "fresh-mixed"));
        AssertExportedBytes(mixed.Directory, Bytes, urlMatch, digestMatch);
        string gallery = await File.ReadAllTextAsync(Path.Combine(mixed.Directory, mixed.Metadata!.Members[0].PagePath));
        string posts = await File.ReadAllTextAsync(Path.Combine(mixed.Directory, mixed.Metadata.Members[1].PagePath));
        Assert.Contains("../media/" + Digest(Bytes) + ".png", gallery);
        Assert.DoesNotContain(Digest(urlMatch), gallery);
        Assert.DoesNotContain(Digest(digestMatch), gallery);
        Assert.Contains("../media/" + Digest(urlMatch) + ".png", posts);
        Assert.Contains("../media/" + Digest(digestMatch) + ".png", posts);
        Assert.DoesNotContain(Digest(foreign), posts);
        Assert.Equal(2, mixed.Omissions.Count);
        Assert.All(mixed.Omissions, omission => Assert.Equal(Second, omission.Thread));
    }

    [Fact]
    public async Task LegacyPostExportsSharedBytesWithMatchingSha256AndOnlyAnotherThreadsBinding()
    {
        using TempDirectory dir = new();
        string profile = Path.Combine(dir.Path, "profile");
        string media = Path.Combine(dir.Path, "media");
        string digest = Digest(Bytes);
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(media, ("shared.png", "shared", Bytes));

        CapturedAttachment attachment = new(0, "shared", Url: "https://offline.invalid/shared.png") { ExpectedSha256 = digest };
        CapturedThreadSnapshot first = Snapshot(First, media);
        CapturedThreadSnapshot second = Snapshot(Second, media);
        CapturedPost legacyPost = first.Posts[0] with { Attachments = [attachment] };
        CapturedPost urlOnlyPost = new("124", 1, PostFieldPresence.All,
            Attachments: [attachment with { ExpectedSha256 = null }]);
        CapturedPost wrongDigestPost = new("125", 2, PostFieldPresence.All,
            Attachments: [attachment with { ExpectedSha256 = Digest([0, 0, 0, 0]) }]);
        second = second with { Posts = [second.Posts[0] with { Attachments = [attachment] }] };
        var manifest = await CommittedMediaTestFixture.BindAsync(media, Second, second.Posts);
        Assert.Equal(Second, Assert.Single(manifest.AttachmentBindings.Values).Reference.Resource);

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CapturePreservingRevisionsAsync(first with { Posts = [legacyPost, urlOnlyPost, wrongDigestPost] });
        await catalog.CaptureAsync(second);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);

        string singlePath = Path.Combine(dir.Path, "single");
        var single = await ArchiveHtmlExporter.ExportAsync(reader, First, singlePath);
        await AssertSingleExportAsync(single);
        var singleBefore = await ArchiveHtmlExporter.InspectAsync(singlePath, First);
        var singleUpdate = await ArchiveHtmlExporter.UpdateAsync(reader, First, singlePath, single.Metadata!.ExportId, 1,
            expectedObservedFingerprint: singleBefore.ObservedFingerprint);
        Assert.Equal(single.Metadata.ExportId, singleUpdate.Metadata!.ExportId);
        Assert.Equal(2, singleUpdate.Metadata.Generation);
        await AssertSingleExportAsync(singleUpdate);

        string collectionPath = Path.Combine(dir.Path, "collection");
        var collection = await ArchiveCollectionHtmlExporter.ExportAsync(reader, [First, Second], collectionPath);
        await AssertCollectionExportAsync(collection);
        var collectionBefore = await ArchiveCollectionHtmlExporter.InspectAsync(collectionPath, [First, Second]);
        var collectionUpdate = await ArchiveCollectionHtmlExporter.UpdateAsync(reader, [First, Second], collectionPath,
            collection.Metadata!.ExportId, 1, collectionBefore.ObservedFingerprint);
        Assert.Equal(collection.Metadata.ExportId, collectionUpdate.Metadata!.ExportId);
        Assert.Equal(2, collectionUpdate.Metadata.Generation);
        await AssertCollectionExportAsync(collectionUpdate);

        async Task AssertSingleExportAsync(ArchiveHtmlExportResult result)
        {
            AssertExportedBytes(result.Directory, Bytes);
            Assert.Equal(1, result.FileCount);
            Assert.Equal(new[] { urlOnlyPost.PostId, wrongDigestPost.PostId }, result.Omissions.Select(item => item.PostId));
            Assert.All(result.Omissions, item => Assert.Equal(ArchiveExportOmissionReason.DifferentVersion, item.Reason));
            Assert.Contains("href=\"media/" + digest + ".png\"", await File.ReadAllTextAsync(result.IndexPath));
        }

        async Task AssertCollectionExportAsync(ArchiveCollectionHtmlExportResult result)
        {
            AssertExportedBytes(result.Directory, Bytes);
            Assert.Equal(1, result.FileCount);
            Assert.Equal(new[] { urlOnlyPost.PostId, wrongDigestPost.PostId }, result.Omissions.Select(item => item.PostId));
            Assert.All(result.Omissions, item =>
            {
                Assert.Equal(First, item.Thread);
                Assert.Equal(ArchiveExportOmissionReason.DifferentVersion, item.Reason);
            });
            foreach (var member in result.Metadata!.Members)
                Assert.Contains("href=\"../media/" + digest + ".png\"",
                    await File.ReadAllTextAsync(Path.Combine(result.Directory, member.PagePath)));
        }
    }

    [Fact]
    public async Task SharedMediaOnlyGalleryKeepsOriginalBoundToItsThreadWithoutCapturedPosts()
    {
        using TempDirectory dir = new();
        string media = Path.Combine(dir.Path, "media");
        byte[] foreign = [7, 6, 5, 4], unbound = [9, 8, 7, 6];
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(media,
            ("first.png", "first", Bytes), ("second.png", "second", foreign), ("unbound.png", "unbound", unbound));
        foreach (var (thread, name) in new[] { (First, "first"), (Second, "second") })
            await CommittedMediaTestFixture.BindAsync(media, thread,
                [new(thread.Thread!, 0, PostFieldPresence.All,
                    Attachments: [new(0, name, Url: "https://offline.invalid/" + name + ".png")])]);
        using ProfileLease lease = ProfileLease.Acquire(dir.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(dir.Path, lease);
        await catalog.RegisterThreadAsync(new(First, Snapshot(First, media).Url, "First", media, false));
        await catalog.RegisterThreadAsync(new(Second, Snapshot(Second, media).Url, "Second", media, false));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(dir.Path);

        var single = await ArchiveHtmlExporter.ExportAsync(reader, First, Path.Combine(dir.Path, "single"));
        var collection = await ArchiveCollectionHtmlExporter.ExportAsync(reader, [First], Path.Combine(dir.Path, "collection"));
        Assert.Equal(0, single.PostCount);
        Assert.Equal(0, collection.PostCount);
        AssertExportedBytes(single.Directory, Bytes);
        AssertExportedBytes(collection.Directory, Bytes);
    }

    [Fact]
    public async Task MediaOnlyWebExportUsesSelectedBindingNamesOnCreateAndUpdate()
    {
        const string foreignName = "foreign-display-only-c1e238d.png";
        const string ownedName = "selected-original.png";
        const string omittedName = "selected-unreadable.png";
        const string ownershipWarning = "Media with no verifiable link to this thread were left out.";
        const string savedMediaAnchor = "#saved-media";
        const string postAnchor = "#p-343030";
        using TempDirectory dir = new();
        using StubImageBoard board = new();
        string media = Path.Combine(dir.Path, "media");
        string profile = Path.Combine(dir.Path, "profile");
        ResourceId gallery = First with { Source = board.Name };
        ResourceId foreign = gallery with { Thread = "999" };
        ResourceId[] members = [gallery, Second];
        MediaStore store = new();
        byte[] unreadableBytes = [2, 4, 6, 8];
        MediaCommitResult owned = await CommitAsync(gallery, "shared", ownedName, Bytes);
        MediaCommitResult omitted = await CommitAsync(gallery, "unreadable", omittedName, unreadableBytes);
        Assert.Equal(owned.AssetId, (await CommitAsync(foreign, "shared", foreignName, Bytes)).AssetId);
        Assert.Equal(omitted.AssetId, (await CommitAsync(foreign, "unreadable", foreignName, unreadableBytes)).AssetId);
        await CommitAsync(foreign, "foreign-only", "foreign-only.png", [7, 6, 5, 4]);

        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(media);
        Assert.Equal(foreignName, manifest.FindById(owned.AssetId!)!.OriginalFileName);
        Assert.Equal(foreignName, manifest.FindById(omitted.AssetId!)!.OriginalFileName);
        Assert.Equal(ownedName, Assert.Single(manifest.AttachmentBindings.Values, binding =>
            binding.AssetId == owned.AssetId && binding.Reference.Resource == gallery).Provider.OriginalFileName);
        await File.WriteAllBytesAsync(omitted.Path, [0]);

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.RegisterThreadAsync(new(gallery, ThreadUrl(gallery).AbsoluteUri, "Gallery", media, false));
        await catalog.RegisterThreadAsync(new(foreign, ThreadUrl(foreign).AbsoluteUri, "Other thread", media, false));
        CapturedThreadSnapshot post = Snapshot(Second, media);
        await catalog.CaptureAsync(post with { Posts = [post.Posts[0] with { Attachments = [] }] });
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);

        string singlePath = Path.Combine(dir.Path, "single");
        var single = await ArchiveHtmlExporter.ExportAsync(reader, gallery, singlePath);
        AssertSingleExport(single);
        var singleBefore = await ArchiveHtmlExporter.InspectAsync(singlePath, gallery);
        var singleUpdate = await ArchiveHtmlExporter.UpdateAsync(reader, gallery, singlePath, singleBefore.Metadata.ExportId, 1,
            expectedObservedFingerprint: singleBefore.ObservedFingerprint);
        Assert.Equal(singleBefore.Metadata.ExportId, singleUpdate.Metadata!.ExportId);
        Assert.Equal(2, singleUpdate.Metadata.Generation);
        AssertSingleExport(singleUpdate);

        string collectionPath = Path.Combine(dir.Path, "collection");
        var collection = await ArchiveCollectionHtmlExporter.ExportAsync(reader, members, collectionPath);
        AssertCollectionExport(collection);
        var collectionBefore = await ArchiveCollectionHtmlExporter.InspectAsync(collectionPath, members);
        var collectionUpdate = await ArchiveCollectionHtmlExporter.UpdateAsync(reader, members, collectionPath,
            collectionBefore.Metadata.ExportId, 1, collectionBefore.ObservedFingerprint);
        Assert.Equal(collectionBefore.Metadata.ExportId, collectionUpdate.Metadata!.ExportId);
        Assert.Equal(2, collectionUpdate.Metadata.Generation);
        Assert.Equal(collectionBefore.Metadata.Members.Select(member => member.PagePath),
            collectionUpdate.Metadata.Members.Select(member => member.PagePath));
        AssertCollectionExport(collectionUpdate);

        Uri ThreadUrl(ResourceId thread) => new(board.BaseUri, $"/{thread.Board}/thread/{thread.Thread}");

        async Task<MediaCommitResult> CommitAsync(ResourceId thread, string slot, string displayName, byte[] bytes)
        {
            Uri url = new(board.BaseUri, slot + ".png");
            MediaProviderMetadata provider = new(slot, "original", url.AbsoluteUri, displayName, bytes.Length, null, null);
            string key = MediaRevisionKeys.CreateAttachmentKey(thread, thread.Thread!, 0, provider);
            DownloadItem item = new(url, Path.Combine(media, slot + ".png"), board, board.GetThread(ThreadUrl(thread)),
                slot, bytes.Length, originalFileName: displayName)
            { AttachmentReferences = [new(thread, thread.Thread!, 0, key)] };
            using MemoryStream input = new(bytes, writable: false);
            return await store.CommitAsync(item, input, CancellationToken.None);
        }

        void AssertSingleExport(ArchiveHtmlExportResult result)
        {
            Assert.Equal(0, result.PostCount);
            Assert.Equal(1, result.FileCount);
            Assert.Equal(new ArchiveExportOmission(null, "unreadable", ArchiveExportOmissionReason.VerificationFailed),
                Assert.Single(result.Omissions));
            var pages = ReadPublishedPages(result.Directory, ArchiveExportMetadataFile.Name, result.Metadata!.Files, "index.html");
            AssertGallery(pages["index.html"], "media/");
            Assert.Contains("href=\"" + savedMediaAnchor + "\">Saved media</a>", pages["index.html"]);
        }

        void AssertCollectionExport(ArchiveCollectionHtmlExportResult result)
        {
            Assert.Equal(1, result.PostCount);
            Assert.Equal(1, result.FileCount);
            Assert.Equal(new ArchiveCollectionExportOmission(gallery, null, "unreadable", ArchiveExportOmissionReason.VerificationFailed),
                Assert.Single(result.Omissions));
            ArchiveCollectionExportMetadata metadata = result.Metadata!;
            Assert.Equal(members, metadata.Members.Select(member => member.Thread));
            string galleryPage = metadata.Members[0].PagePath;
            string postPage = metadata.Members[1].PagePath;
            var pages = ReadPublishedPages(result.Directory, ArchiveCollectionExportMetadataFile.Name, metadata.Files,
                "index.html", galleryPage, postPage);
            AssertGallery(pages[galleryPage], "../media/");
            Assert.Contains("href=\"" + galleryPage + savedMediaAnchor + "\"", pages["index.html"]);
            Assert.Contains("href=\"" + savedMediaAnchor + "\">Saved media</a>", pages[galleryPage]);
            Assert.Contains("href=\"" + postPage + postAnchor + "\"", pages["index.html"]);
            Assert.Contains("id=\"" + postAnchor[1..] + "\"", pages[postPage]);
            Assert.Contains("href=\"../index.html\"", pages[galleryPage]);
        }

        static void AssertGallery(string html, string mediaPrefix)
        {
            string link = mediaPrefix + Digest(Bytes) + ".png";
            Assert.Contains("id=\"saved-media\"", html);
            Assert.Contains("<span class=\"name\">" + ownedName + "</span>", html);
            Assert.Contains("href=\"" + link + "\"", html);
            Assert.Contains("src=\"" + link + "\" alt=\"" + ownedName + "\"", html);
            Assert.Contains("<p class=\"omission\">" + omittedName + " — Saved media failed verification or could not be read</p>", html);
            Assert.Contains("<p class=\"omission\">" + ownershipWarning + "</p>", html);
        }

        static Dictionary<string, string> ReadPublishedPages(string directory, string receipt, IReadOnlyList<ArchiveExportFile> inventory,
            params string[] htmlPaths)
        {
            string[] publicPaths = htmlPaths.Concat(["style.css", "meowchan-cats.png", "media/" + Digest(Bytes) + ".png"])
                .Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(publicPaths, inventory.Select(file => file.Path));
            Assert.Equal(publicPaths.Append(receipt).Order(StringComparer.Ordinal), Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/')).Order(StringComparer.Ordinal));
            AssertExportedBytes(directory, Bytes);
            var pages = htmlPaths.ToDictionary(path => path, path => File.ReadAllText(Path.Combine(directory, path)), StringComparer.Ordinal);
            Assert.All(pages.Values, html =>
            {
                Assert.DoesNotContain(foreignName, html);
                Assert.DoesNotContain("foreign-only", html);
            });
            return pages;
        }
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void AssertExportedBytes(string directory, params byte[][] expected)
    {
        string[] actual = Directory.GetFiles(Path.Combine(directory, "media"));
        Assert.Equal(expected.Select(bytes => Digest(bytes) + ".png").Order(StringComparer.Ordinal),
            actual.Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal));
        foreach (byte[] bytes in expected)
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(directory, "media", Digest(bytes) + ".png")));
    }
}
