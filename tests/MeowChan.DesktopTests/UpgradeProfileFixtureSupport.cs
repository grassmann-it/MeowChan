using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Updates;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginSdk;
using MeowChan.Storage;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;

namespace MeowChan.DesktopTests;

/// <summary>
/// Materializes realistic v1.1.3 and early-1.2.0 profile shapes from embedded test data
/// so startup tests can play through each upgrade path offline.
/// </summary>
internal static class UpgradeProfileFixtureSupport
{
    private const string ResourcePrefix = "MeowChan.DesktopTests.Fixtures.UpgradeProfiles.";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    internal const string ThreadUrl = "https://boards.4chan.org/g/thread/123";
    internal static readonly ResourceId ThreadId = new("4chan", "g", "123");
    internal const string ThreadMediaFileName = "1700000000001.png";
    internal const string ThreadMediaIdentifier = "1700000000001";
    internal const string ThreadMediaUrl = "https://i.4cdn.org/g/1700000000001.png";
    internal const string ThreadAssetId = "b807d0a94134a709ac23131d668b69bced42802e42f1dd75984e539ef329ba09";
    internal const string ThreadMediaSha256 = "e603f4f29d057df7239304de774b42f333b66a466649f9d2e6c4f64f9a39c9fa";
    internal const string ThreadMediaMd5 = "qe7rAdb0hMIzNSgiNyPR1Q==";
    internal const string ThreadMediaSha1 = "VS16Sj7fWfymPULW3fLmXSuY0IY=";
    internal const string BooruAssetId = "3c584dcd8e22d522ca33202bb6547a59fde709291d6845953aa5d67f1b9306c1";
    internal const string BooruMediaFileName = "danbooru-42.png";
    internal static readonly Guid RelocationStageId = new("4e77e66b-3b31-4287-9cb6-62fd1f8bc901");

    internal static string ReadText(string name)
    {
        using Stream stream = typeof(UpgradeProfileFixtureSupport).Assembly.GetManifestResourceStream(ResourcePrefix + name)
            ?? throw new InvalidOperationException("Missing embedded upgrade fixture: " + name);
        using StreamReader reader = new(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    internal static byte[] ReadBytes(string name)
    {
        using Stream stream = typeof(UpgradeProfileFixtureSupport).Assembly.GetManifestResourceStream(ResourcePrefix + name)
            ?? throw new InvalidOperationException("Missing embedded upgrade fixture: " + name);
        using MemoryStream buffer = new();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    internal static string WriteV113Settings(string profile, string downloadPath, Action<JsonObject>? customize = null) =>
        WriteSettingsTemplate(profile, "v113-settings.json", downloadPath, customize);

    internal static string WriteEarly12Settings(string profile, string downloadPath, Action<JsonObject>? customize = null) =>
        WriteSettingsTemplate(profile, "early12-settings.json", downloadPath, customize);

    private static string WriteSettingsTemplate(string profile, string templateName, string downloadPath,
        Action<JsonObject>? customize)
    {
        Directory.CreateDirectory(profile);
        string json = ReadText(templateName)
            .Replace("\"__DOWNLOAD_PATH__\"", JsonSerializer.Serialize(Path.GetFullPath(downloadPath)), StringComparison.Ordinal);
        if (customize is not null)
        {
            JsonObject root = JsonNode.Parse(json)!.AsObject();
            customize(root);
            json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        string path = Path.Combine(profile, "settings.json");
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    internal static string WriteV113SavedUrls(string profile, string downloadRoot)
    {
        Directory.CreateDirectory(profile);
        string json = ReadText("v113-saved-urls.json")
            .Replace("\"__DOWNLOAD_PATH__\"", JsonSerializer.Serialize(Path.GetFullPath(downloadRoot)), StringComparison.Ordinal);
        string path = Path.Combine(profile, "saved_urls.json");
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    internal static (string ThreadDirectory, string MediaFilePath, string ManifestPath, byte[] ManifestBytes)
        WriteIndentedV4MediaDirectory(string downloadRoot, string manifestFileName = MediaStore.ManifestFileName)
    {
        string threadDirectory = StorageLayout.GetThreadDirectory(Path.GetFullPath(downloadRoot), "4chan", "g", "123");
        Directory.CreateDirectory(threadDirectory);
        string mediaPath = Path.Combine(threadDirectory, ThreadMediaFileName);
        File.WriteAllBytes(mediaPath, ReadBytes("v113-sample-original.png"));
        byte[] manifestBytes = ReadBytes("v113-media-manifest-v4.json");
        string manifestPath = Path.Combine(threadDirectory, manifestFileName);
        File.WriteAllBytes(manifestPath, manifestBytes);
        return (threadDirectory, mediaPath, manifestPath, manifestBytes);
    }

    internal static string WriteV113WorkState(string profile, string downloadRoot, string mediaFilePath,
        bool includeEarlyReceipt = false, string? receiptVolume = null, bool leaveWal = false)
    {
        Directory.CreateDirectory(profile);
        string destination = Path.Combine(profile, "work-state.sqlite");
        using TempDirectory staging = new();
        string working = leaveWal ? Path.Combine(staging.Path, "work-state.sqlite") : destination;
        using (SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = working, Pooling = false }.ToString()))
        {
            db.Open();
            using (SqliteCommand seed = db.CreateCommand())
            {
                seed.CommandText = ReadText("v113-work-state-schema1.sql");
                seed.Parameters.AddWithValue("$url", ThreadUrl);
                seed.Parameters.AddWithValue("$root", Path.GetFullPath(downloadRoot));
                seed.Parameters.AddWithValue("$target", Path.GetFullPath(mediaFilePath));
                seed.ExecuteNonQuery();
            }
            if (includeEarlyReceipt)
            {
                string manifestPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(mediaFilePath))!, MediaStore.ManifestFileName);
                RegularProfileFileIdentity file = Assert.IsType<RegularProfileFileIdentity>(RegularProfileFile.TryGetIdentity(mediaFilePath));
                RegularProfileFileIdentity manifest = Assert.IsType<RegularProfileFileIdentity>(RegularProfileFile.TryGetIdentity(manifestPath));
                // fb654829d persisted stamps before AssetId existed on the stamp record.
                string volume = receiptVolume ?? Assert.IsType<string>(DownloadVolumeIdentity.Read(downloadRoot, requireExistingDirectory: true));
                string receiptJson = JsonSerializer.Serialize(new
                {
                    stamp = new { originalPath = Path.GetFullPath(mediaFilePath), file = StampIdentity(file), manifest = StampIdentity(manifest) },
                    volume,
                    verifiedAt = "2026-01-02T03:04:05Z"
                }, WebJson);
                using SqliteCommand update = db.CreateCommand();
                update.CommandText = "UPDATE work_media SET payload = json_set(payload, '$.targetVolume', $volume, '$.verificationReceipt', json($receipt)) WHERE resource_url = $url;";
                update.Parameters.AddWithValue("$volume", volume);
                update.Parameters.AddWithValue("$receipt", receiptJson);
                update.Parameters.AddWithValue("$url", ThreadUrl);
                update.ExecuteNonQuery();
            }
            if (leaveWal)
            {
                using SqliteCommand wal = db.CreateCommand();
                wal.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; "
                    + "UPDATE work_media SET payload = json_set(payload, '$.attempts', 4) WHERE resource_url = $url;";
                wal.Parameters.AddWithValue("$url", ThreadUrl);
                wal.ExecuteNonQuery();
                File.Copy(working, destination, overwrite: true);
                File.Copy(working + "-wal", destination + "-wal", overwrite: true);
            }
        }
        return destination;

        static object StampIdentity(RegularProfileFileIdentity id) => new
        {
            id.Device, id.Inode, id.Size, id.ModifiedSeconds, id.ModifiedNanoseconds,
            id.ChangedSeconds, id.ChangedNanoseconds, id.InodeHigh
        };
    }

    internal static async Task<string> WriteV113ArchiveAsync(string profile, string threadDirectory,
        string title = "Released 1.1.3 thread", string? walUpdatedTitle = null)
    {
        Directory.CreateDirectory(profile);
        string destination = Path.Combine(profile, "archive.db");
        using TempDirectory staging = new();
        using (ProfileLease lease = ProfileLease.Acquire(staging.Path))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(staging.Path, lease);
            await catalog.RegisterThreadAsync(new ArchiveThreadRegistration(
                ThreadId, ThreadUrl, title, Path.GetFullPath(threadDirectory), CaptureEnabled: true, ThreadSourceState.Active));
            CapturedAttachment attachment = new(
                Position: 0, MediaId: ThreadMediaIdentifier, Variant: "original", Url: ThreadMediaUrl,
                OriginalFileName: "upgrade-fixture.png", PlannedPath: Path.Combine(Path.GetFullPath(threadDirectory), ThreadMediaFileName),
                ExpectedSize: 112, ExpectedMd5: ThreadMediaMd5)
            { Width = 4, Height = 4 };
            CapturedPost post = new(
                PostId: "123", Ordinal: 0,
                Fields: PostFieldPresence.PostedAt | PostFieldPresence.Subject | PostFieldPresence.Html | PostFieldPresence.Attachments,
                PostedAt: new DateTimeOffset(2026, 1, 10, 8, 0, 0, TimeSpan.Zero),
                Subject: title,
                Html: "<p>v1.1.3 archived post</p>",
                Attachments: [attachment]);
            await catalog.CaptureAsync(new CapturedThreadSnapshot(
                ThreadId, ThreadUrl, title, ThreadSourceState.Active,
                new DateTimeOffset(2026, 1, 10, 8, 5, 0, TimeSpan.Zero),
                Path.GetFullPath(threadDirectory), [post]));
        }

        string stagedDb = Path.Combine(staging.Path, "archive.db");
        if (walUpdatedTitle is not null)
        {
            using SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = stagedDb, Pooling = false }.ToString());
            db.Open();
            using SqliteCommand wal = db.CreateCommand();
            wal.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; "
                + "UPDATE archive_threads SET title = $title WHERE source='4chan' AND board='g' AND thread='123';";
            wal.Parameters.AddWithValue("$title", walUpdatedTitle);
            wal.ExecuteNonQuery();
            File.Copy(stagedDb, destination, overwrite: true);
            File.Copy(stagedDb + "-wal", destination + "-wal", overwrite: true);
        }
        else
        {
            File.Copy(stagedDb, destination, overwrite: true);
        }
        return destination;
    }

    internal static (string CatalogPath, string LocalOriginalPath) WriteV113BooruCatalog(string profile, string downloadRoot)
    {
        Directory.CreateDirectory(profile);
        string booruDirectory = Path.Combine(Path.GetFullPath(downloadRoot), "danbooru", "42");
        Directory.CreateDirectory(booruDirectory);
        string originalPath = Path.Combine(booruDirectory, BooruMediaFileName);
        File.WriteAllBytes(originalPath, ReadBytes("v113-booru-original.png"));
        string json = ReadText("v113-booru-catalog-schema1.json")
            .Replace("\"__BOORU_LOCAL_PATH__\"", JsonSerializer.Serialize(originalPath), StringComparison.Ordinal);
        string catalogPath = Path.Combine(profile, BooruCatalogStore.FileName);
        File.WriteAllText(catalogPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return (catalogPath, originalPath);
    }

    internal static string WriteBooru112Tabs(string profile)
    {
        Directory.CreateDirectory(profile);
        string path = Path.Combine(profile, BooruTabDocument.FileName);
        using Stream stream = typeof(UpgradeProfileFixtureSupport).Assembly
            .GetManifestResourceStream("MeowChan.DesktopTests.Fixtures.Booru112.full.json")
            ?? throw new InvalidOperationException("Missing Booru112 full tab fixture.");
        using FileStream output = File.Create(path);
        stream.CopyTo(output);
        return path;
    }

    internal static string WriteEarly12BooruContentV1(string profile)
    {
        Directory.CreateDirectory(profile);
        string path = Path.Combine(profile, BooruContentProfileStore.FileName);
        File.WriteAllText(path, ReadText("early12-booru-content-v1.json"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    internal static string WriteEarly12BooruPendingBit29(string profile)
    {
        Directory.CreateDirectory(profile);
        string path = Path.Combine(profile, BooruPendingContentStore.FileName);
        File.WriteAllText(path, ReadText("early12-booru-content-pending.json"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    internal static string WriteV113PrivateTags(string profile)
    {
        Directory.CreateDirectory(profile);
        string path = Path.Combine(profile, PrivateTagStore.FileName);
        File.WriteAllText(path, ReadText("v113-private-tags-v1.json"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    internal static string ExtractV113RussianLanguagePack(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ru.json");
        using Stream resource = typeof(UpgradeProfileFixtureSupport).Assembly.GetManifestResourceStream("ru-v113.json.gz")
            ?? throw new InvalidOperationException("Missing embedded ru-v113.json.gz fixture.");
        using GZipStream gzip = new(resource, CompressionMode.Decompress);
        using FileStream file = File.Create(path);
        gzip.CopyTo(file);
        return path;
    }

    internal static string WriteEarly12PausedRelocationJournalWithoutVolumes(
        string profile, string targetRoot, bool atCurrentName, bool wrongTargetDevice)
    {
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(targetRoot);
        string canonicalTarget = StorageRelocationPaths.Normalize(targetRoot);
        string profileIdentity = ProfileDirectoryIdentity.Capture(profile).RelocationToken;
        string targetIdentity = ProfileDirectoryIdentity.Capture(canonicalTarget).RelocationToken;
        if (wrongTargetDevice)
            targetIdentity = (targetIdentity[0] == '0' ? "1" : "0") + targetIdentity[1..];
        string json = ReadText("early12-relocation-paused-no-volume.json")
            .Replace("\"__TARGET_ROOT__\"", JsonSerializer.Serialize(canonicalTarget), StringComparison.Ordinal)
            .Replace("__PROFILE_IDENTITY__", profileIdentity, StringComparison.Ordinal)
            .Replace("__TARGET_IDENTITY__", targetIdentity, StringComparison.Ordinal);
        string path = Path.Combine(profile, atCurrentName ? StorageRelocationJournal.FileName : StorageRelocationJournal.LegacyFileName);
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    internal static (string JournalPath, string PartDirectory) WriteEarly12CopyingStageRelocationJournalWithoutVolumes(
        string profile, string previousRoot, string sourceDirectory, string targetRoot,
        byte[] manifestBytes, bool atCurrentName, bool wrongStageDevice = false)
    {
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(targetRoot);
        string canonicalTarget = StorageRelocationPaths.Normalize(targetRoot);
        string canonicalPrevious = StorageRelocationPaths.Normalize(previousRoot);
        string canonicalSource = StorageRelocationPaths.Normalize(sourceDirectory);
        string partDirectory = Path.Combine(canonicalTarget, ".meowchan-relocation-part-" + RelocationStageId.ToString("N"));
        Directory.CreateDirectory(partDirectory);
        File.WriteAllBytes(Path.Combine(partDirectory, ThreadMediaFileName), ReadBytes("v113-sample-original.png"));
        File.WriteAllBytes(Path.Combine(partDirectory, MediaStore.ManifestFileName), manifestBytes);

        string profileIdentity = ProfileDirectoryIdentity.Capture(profile).RelocationToken;
        string targetIdentity = ProfileDirectoryIdentity.Capture(canonicalTarget).RelocationToken;
        string sourceIdentity = StorageRelocationPaths.DirectoryIdentity(canonicalSource).RelocationToken;
        string stageTargetIdentity = StorageRelocationPaths.DirectoryIdentity(partDirectory).RelocationToken;
        if (wrongStageDevice)
            stageTargetIdentity = (stageTargetIdentity[0] == '0' ? "1" : "0") + stageTargetIdentity[1..];

        string json = ReadText("early12-relocation-copying-stage-no-volume.json")
            .Replace("\"__TARGET_ROOT__\"", JsonSerializer.Serialize(canonicalTarget), StringComparison.Ordinal)
            .Replace("\"__PREVIOUS_ROOT__\"", JsonSerializer.Serialize(canonicalPrevious), StringComparison.Ordinal)
            .Replace("\"__SOURCE_DIR__\"", JsonSerializer.Serialize(canonicalSource), StringComparison.Ordinal)
            .Replace("__PROFILE_IDENTITY__", profileIdentity, StringComparison.Ordinal)
            .Replace("__TARGET_IDENTITY__", targetIdentity, StringComparison.Ordinal)
            .Replace("__SOURCE_IDENTITY__", sourceIdentity, StringComparison.Ordinal)
            .Replace("__STAGE_TARGET_IDENTITY__", stageTargetIdentity, StringComparison.Ordinal)
            .Replace("__MANIFEST_LENGTH__", manifestBytes.Length.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__MANIFEST_SHA256__", Convert.ToHexString(SHA256.HashData(manifestBytes)), StringComparison.Ordinal);

        string path = Path.Combine(profile, atCurrentName ? StorageRelocationJournal.FileName : StorageRelocationJournal.LegacyFileName);
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return (path, partDirectory);
    }

    internal static void MarkEarly12ReadyProfile(string profile, params string[] externalMediaRoots)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        ProfileUpgrade.Complete(lease, externalMediaRoots.Select(Path.GetFullPath).ToArray());
    }

    internal static DesktopSessionHost CreateOfflineHost(string profile, DesktopPluginFixtures offline,
        IEnumerable<IImageBoard>? providers = null, bool admitProfileUpgrade = true, bool acceptBundledPlugins = false) =>
        new(profile, providers: providers,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"),
            pluginTransportFactory: offline.Client,
            admitProfileUpgrade: admitProfileUpgrade,
            acceptBundledPlugins: acceptBundledPlugins);

    internal static async Task<(PluginCandidateObservation Candidate, DeliveredCandidateProvenance Proof)> StageDeliveredBundleAsync(
        PluginSession referencePlugins, string destinationFolder, string shippedManifestPath,
        PluginDescription description, params byte[] extraAssemblyBytes)
    {
        CopyBundle(shippedManifestPath, destinationFolder, extraAssemblyBytes);
        string expectedPath = Path.Combine(destinationFolder, Path.GetFileName(shippedManifestPath));
        PluginInstallationCandidate candidate = Assert.Single(
            (await referencePlugins.Inventory.ScanAsync(destinationFolder)).Candidates,
            item => item.Kind == PluginCandidateKind.PrebuiltManifest && item.Path == expectedPath);
        var imported = await ((IPluginBundleInstaller)referencePlugins.CompilationService).ImportBundleAsync(candidate.Path);
        PluginArtifact artifact = Assert.IsType<PluginArtifact>(imported.Artifact);
        PluginCandidateObservation observation = new(candidate.CandidateId, description.PluginId, artifact, description,
            CandidatePath: candidate.Path);
        DeliveredCandidateProvenance proof = await PluginInstallationInventory.RecordDeliveredAsync(
            destinationFolder, candidate, artifact, description);
        return (observation, proof);
    }

    internal static void CopyBundle(string sourceManifestPath, string destinationFolder, params byte[] extraAssemblyBytes)
    {
        string sourceDirectory = Path.GetDirectoryName(sourceManifestPath)!;
        string manifestText = File.ReadAllText(sourceManifestPath);
        PluginBundleManifest manifest = JsonSerializer.Deserialize<PluginBundleManifest>(manifestText)!;
        string assembly = Path.Combine(destinationFolder, manifest.AssemblyRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(assembly)!);
        byte[] bytes = File.ReadAllBytes(Path.Combine(sourceDirectory, manifest.AssemblyRelativePath));
        if (extraAssemblyBytes.Length > 0)
        {
            bytes = [.. bytes, .. extraAssemblyBytes];
            JsonObject document = JsonNode.Parse(manifestText)!.AsObject();
            string hashKey = document.Single(pair =>
                string.Equals(pair.Key, nameof(manifest.AssemblySha256), StringComparison.OrdinalIgnoreCase)).Key;
            document[hashKey] = Convert.ToHexStringLower(SHA256.HashData(bytes));
            manifestText = document.ToJsonString();
        }
        File.WriteAllBytes(assembly, bytes);
        foreach (var resource in manifest.Resources)
        {
            string target = Path.Combine(destinationFolder, resource.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(sourceDirectory, resource.RelativePath), target, overwrite: true);
        }
        File.WriteAllText(Path.Combine(destinationFolder, Path.GetFileName(sourceManifestPath)), manifestText);
    }

    internal static PluginActivationSnapshot Plugin(PluginProfileSnapshot state, string pluginId) =>
        Assert.Single(state.Plugins, plugin => plugin.PluginId == pluginId);

    internal static string FileSha256(string path)
    {
        using FileStream file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }
}
