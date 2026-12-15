using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Updates;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class YtDlpImportTests
{
    private const string SourceUrl = "https://www.youtube.com/watch?v=YE7VzlLtp-4";
    private const string SharedUrl = "https://youtu.be/YE7VzlLtp-4?si=discard-this";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(SharedUrl, SourceUrl)]
    [InlineData("  http://m.youtube.com/watch?v=YE7VzlLtp-4&t=20s  ", SourceUrl)]
    [InlineData("https://www.youtube.com/shorts/YE7VzlLtp-4?si=share", SourceUrl)]
    [InlineData("https://twitter.com/test_user/status/123456789?ref_src=share", "https://x.com/test_user/status/123456789")]
    [InlineData("https://x.com/i/web/status/123/video/2?s=19", "https://x.com/i/web/status/123/video/2")]
    [InlineData("https://www.youtube.com/watch?v=YE7VzlLtp-4&list=PLABC", null)]
    [InlineData("https://youtu.be/YE7VzlLtp-4?list=PLABC", null)]
    [InlineData("https://www.youtube.com/playlist?list=PLABC", null)]
    [InlineData("https://www.youtube.com/@owner/videos", null)]
    [InlineData("https://www.youtube.com/watch?v=YE7VzlLtp-4&v=AAAAAAAAAAA", null)]
    [InlineData("https://www.youtube.com/watch?v=YE7VzlLtp-4%0A--exec", null)]
    [InlineData("https://www.youtube.com/watch?v=YE7VzlLtp-4#fragment", null)]
    [InlineData("https://www.youtube.com/watch?v=YE7VzlLtp-4\nhttps://youtu.be/YE7VzlLtp-4", null)]
    [InlineData("https://x.com/test_user/status/456/photo/1", null)]
    [InlineData("https://www.youtube.com.evil.test/watch?v=YE7VzlLtp-4", null)]
    [InlineData("https://user@www.youtube.com/watch?v=YE7VzlLtp-4", null)]
    [InlineData("https://www.youtube.com:8443/watch?v=YE7VzlLtp-4", null)]
    [InlineData("https://127.0.0.1/video.mp4", null)]
    [InlineData("file:///fixtures/video.mp4", null)]
    [InlineData("--exec", null)]
    public void InputIsASingleCanonicalVideoAddress(string input, string? expected) =>
        Assert.Equal(expected, YtDlpVideoUrl.Parse(input)?.AbsoluteUri);

    [Fact]
    public void InvocationKeepsTheUrlInItsOwnArgumentAndExcludesUserOptions()
    {
        ProcessStartInfo start = YtDlpDownload.CreateStartInfo("yt-dlp", "work folder", new Uri(SourceUrl), 123456);
        Assert.False(start.UseShellExecute);
        if (OperatingSystem.IsWindows()) Assert.True(start.CreateNewProcessGroup);
        else
        {
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "MeowChan"), start.FileName);
            Assert.Equal(new[] { ProcessEntry.VideoToolSwitch, "yt-dlp" }, start.ArgumentList.Take(2));
        }
        Assert.True(start.RedirectStandardOutput && start.RedirectStandardError && start.RedirectStandardInput);
        Assert.Empty(start.Arguments);
        Assert.Equal("work folder", start.WorkingDirectory);
        Assert.Equal(new[] { "--", SourceUrl }, start.ArgumentList.TakeLast(2));
        foreach (string flag in new[]
        {
            "--ignore-config", "--no-config-locations", "--no-cookies", "--no-cookies-from-browser",
            "--no-playlist", "--no-plugin-dirs", "--no-remote-components", "--no-exec", "--abort-on-unavailable-fragments"
        }) Assert.Contains(flag, start.ArgumentList);
        Assert.Contains("1:0", start.ArgumentList);
        Assert.Contains("123456", start.ArgumentList);
        Assert.DoesNotContain("--no-netrc", start.ArgumentList);
        Assert.DoesNotContain("--netrc", start.ArgumentList);
        Assert.DoesNotContain("-n", start.ArgumentList);
        Assert.DoesNotContain("--exec", start.ArgumentList);
        Assert.DoesNotContain("--cookies", start.ArgumentList);
        Assert.DoesNotContain("--update", start.ArgumentList);
    }

    [Fact]
    public async Task ExternalSuccessPublishesTheVerifiedFileAndDurableReceipt()
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        string stub = InstallStub(folder.Path, "success");
        using CancellationTokenSource lifetime = new(Deadline);
        string profile = Path.Combine(folder.Path, "profile");
        string destination = Path.Combine(folder.Path, "downloads");
        await using DesktopSessionHost host = OpenHost(profile, destination, stub);
        await host.StartAsync().WaitAsync(Deadline, lifetime.Token);

        RecordingProgress progress = new();
        ManualImportBatch batch = await host.ImportVideoLinkAsync(SharedUrl, host.CaptureVideoImportTarget(), progress, lifetime.Token).WaitAsync(Deadline, lifetime.Token);
        ManualImportBatch repeat = await host.ImportVideoLinkAsync(SourceUrl, host.CaptureVideoImportTarget(), null, lifetime.Token).WaitAsync(Deadline, lifetime.Token);
        Assert.NotEqual(batch.Id, repeat.Id);
        Assert.Equal(ManualImportBatchState.Completed, batch.State);
        Assert.Equal("yt-dlp", batch.SourceLabel);
        Assert.Equal("Fixture video — Fixture uploader", batch.Name);
        ManualImportItem item = Assert.Single(batch.Items);
        Assert.Equal(ManualImportItemState.Committed, item.State);
        Assert.Equal("Fixture video.mp4", item.Name);
        string catalogFile = Path.Combine(profile, ManualImportCatalogStore.FileName);
        ManualImportBatch persisted = ManualImportCatalogStore.ReadFile(catalogFile, out bool newer)!.Find(batch.Id)!;
        Assert.False(newer);
        Assert.Equal(item, Assert.Single(persisted.Items));

        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(batch.Directory, lifetime.Token);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        Assert.True(asset.IsCurrent);
        Assert.Equal(item.AssetId, asset.AssetId);
        Assert.Equal(SourceUrl, asset.SourceUrl);
        await using Stream file = await manifest.OpenVerifiedReadAsync(asset.AssetId, lifetime.Token);
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(Path.GetDirectoryName(stub)!, "clip.mp4"), lifetime.Token);
        byte[] actual = new byte[expected.Length];
        await file.ReadExactlyAsync(actual, lifetime.Token);
        Assert.Equal(expected, actual);
        Assert.Equal(-1, file.ReadByte());
        Assert.Contains(new YtDlpImportProgress(YtDlpImportStage.Downloading, 34.5), progress.Values);
        Assert.Contains(new YtDlpImportProgress(YtDlpImportStage.PostProcessing), progress.Values);
        Assert.Contains(new YtDlpImportProgress(YtDlpImportStage.Checking), progress.Values);
        Assert.Contains(new YtDlpImportProgress(YtDlpImportStage.Importing), progress.Values);
        string[] workspaces = Workspaces(stub);
        Assert.Equal(2, workspaces.Distinct(StringComparer.Ordinal).Count());
        Assert.All(workspaces, path => Assert.False(Directory.Exists(path)));
        Assert.Equal(new[] { "--", SourceUrl }, File.ReadAllLines(Path.Combine(Path.GetDirectoryName(stub)!, "arguments")).TakeLast(2));
    }

    [Theory]
    [InlineData("missing-ffmpeg", "MissingFfmpeg")]
    [InlineData("old-tool", "ToolVersion")]
    [InlineData("no-marker", "NoFinishedVideo")]
    [InlineData("partial", "NoFinishedVideo")]
    [InlineData("two-markers", "NoFinishedVideo")]
    [InlineData("playlist", "NoFinishedVideo")]
    [InlineData("private", "NoFinishedVideo")]
    [InlineData("outside", "NoFinishedVideo")]
    [InlineData("symlink", "NoFinishedVideo")]
    [InlineData("leftover", "NoFinishedVideo")]
    [InlineData("bad-content", "NoFinishedVideo")]
    [InlineData("truncated-ftyp", "NoFinishedVideo")]
    [InlineData("truncated-mdat", "NoFinishedVideo")]
    [InlineData("failed-after-marker", "ToolFailed")]
    public async Task ExternalFailuresLeaveNeitherAReceiptNorAWorkingFolder(string mode, string expected)
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        string stub = InstallStub(folder.Path, mode);
        using CancellationTokenSource lifetime = new(Deadline);
        string destination = Path.Combine(folder.Path, "downloads");
        await using DesktopSessionHost host = OpenHost(Path.Combine(folder.Path, "profile"), destination, stub);
        await host.StartAsync().WaitAsync(Deadline, lifetime.Token);
        YtDlpImportException error = await Assert.ThrowsAsync<YtDlpImportException>(
            () => host.ImportVideoLinkAsync(SourceUrl, host.CaptureVideoImportTarget(), null, lifetime.Token).WaitAsync(Deadline, lifetime.Token));
        Assert.Equal(expected, error.Error.ToString());
        Assert.Empty(host.ReadManualImportCatalog()!.Batches);
        Assert.False(Directory.Exists(host.ManualImportFolder));
        Assert.False(Directory.Exists(Assert.Single(Workspaces(stub))));
    }

    [Fact]
    public async Task MissingExecutableAndUnconfirmedDestinationAreRefusals()
    {
        using TempDirectory folder = new();
        using CancellationTokenSource lifetime = new(Deadline);
        string destination = Path.Combine(folder.Path, "downloads");
        await using DesktopSessionHost host = OpenHost(Path.Combine(folder.Path, "profile"), destination,
            Path.Combine(folder.Path, "missing-yt-dlp.exe"));
        await host.StartAsync().WaitAsync(Deadline, lifetime.Token);
        YtDlpImportTarget target = host.CaptureVideoImportTarget();
        var refused = await Assert.ThrowsAsync<YtDlpImportException>(
            () => host.ImportVideoLinkAsync(SourceUrl, target with { DownloadRoot = Path.Combine(folder.Path, "other") }, null, lifetime.Token));
        Assert.Equal(YtDlpImportError.DestinationChanged, refused.Error);
        var missing = await Assert.ThrowsAsync<YtDlpImportException>(
            () => host.ImportVideoLinkAsync(SourceUrl, target, null, lifetime.Token));
        Assert.Equal(YtDlpImportError.MissingTool, missing.Error);
        Assert.Empty(host.ReadManualImportCatalog()!.Batches);
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("replaced")]
    [InlineData("legacy")]
    public async Task SavedRootMustBeConfirmedAndPresentBeforeOpeningVideoImport(string condition)
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        using CancellationTokenSource lifetime = new(Deadline);
        string stub = InstallStub(folder.Path, "success");
        string destination = Path.Combine(folder.Path, "downloads");
        await using DesktopSessionHost host = OpenHost(Path.Combine(folder.Path, "profile"), destination, stub,
            confirmDestination: condition != "legacy");
        await host.StartAsync().WaitAsync(Deadline, lifetime.Token);

        string? sentinel = null;
        if (condition == "removed")
            Directory.Delete(destination);
        else if (condition == "replaced")
        {
            DownloadRootBinding saved = Assert.IsType<DownloadRootBinding>(host.ConfirmedDownloadRoot);
            Directory.Move(destination, Path.Combine(folder.Path, "offline-volume"));
            Directory.CreateDirectory(destination);
            sentinel = Path.Combine(destination, "foreign.txt");
            File.WriteAllText(sentinel, "foreign");
            host.YtDlpReadVolumeForTests = path => path == saved.Path ? "replacement-volume" : saved.Volume;
        }

        YtDlpImportTarget target = host.CaptureVideoImportTarget();
        var refused = await Assert.ThrowsAsync<YtDlpImportException>(
            () => host.ImportVideoLinkAsync(SourceUrl, target, null, lifetime.Token).WaitAsync(Deadline, lifetime.Token));
        Assert.Equal(YtDlpImportError.DestinationUnconfirmed, refused.Error);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(stub)!, "workspaces")));
        Assert.Empty(host.ReadManualImportCatalog()!.Batches);
        if (condition == "removed") Assert.False(Directory.Exists(destination));
        else if (sentinel == null) Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        else
        {
            Assert.Equal(sentinel, Assert.Single(Directory.EnumerateFileSystemEntries(destination)));
            Assert.Equal("foreign", File.ReadAllText(sentinel));
        }
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("download")]
    [InlineData("media")]
    [InlineData("manifest")]
    [InlineData("manifest-root")]
    public async Task SamePathWithoutConfirmedVolumeDoesNotPublish(string phase)
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        using CancellationTokenSource lifetime = new(Deadline);
        string stub = InstallStub(folder.Path, "success");
        string destination = Directory.CreateDirectory(Path.Combine(folder.Path, "downloads")).FullName;
        string hidden = Path.Combine(folder.Path, "hidden-original-volume");
        string sentinel = Path.Combine(destination, "foreign.txt");
        await using DesktopSessionHost host = OpenHost(Path.Combine(folder.Path, "profile"), destination, stub);
        await host.StartAsync().WaitAsync(Deadline, lifetime.Token);
        DownloadRootBinding saved = Assert.IsType<DownloadRootBinding>(host.ConfirmedDownloadRoot);

        bool switched = false;
        void SwitchVolume()
        {
            if (switched) return;
            Directory.Move(destination, hidden);
            Directory.CreateDirectory(destination);
            File.WriteAllText(sentinel, "foreign");
            switched = true;
        }

        host.YtDlpReadVolumeForTests = path =>
        {
            if (path == saved.Path)
                return switched && phase == "manifest-root" ? "replacement-volume" : saved.Volume;
            // Replace the visible directory without touching any real mount. The late switches happen
            // with the media part copied under the directory lease, or with the manifest part staged.
            if (!switched && ((phase == "media" && File.Exists(Path.Combine(path, ".meowchan-store.lock")))
                || (phase is "manifest" or "manifest-root" && Directory.Exists(path) &&
                    Directory.EnumerateFiles(path, ".meowchan-manifest-*.part").Any())))
                SwitchVolume();
            if (phase == "unknown") return null;
            return switched && phase != "manifest-root" ? "volume-b" : "volume-a";
        };
        SynchronousProgress<YtDlpImportProgress> progress = new(value =>
        {
            if (phase == "download" && value.Stage == YtDlpImportStage.Downloading) SwitchVolume();
        });
        YtDlpImportTarget target = host.CaptureVideoImportTarget();
        var refused = await Assert.ThrowsAsync<YtDlpImportException>(
            () => host.ImportVideoLinkAsync(SourceUrl, target, progress, lifetime.Token).WaitAsync(Deadline, lifetime.Token));
        Assert.Equal(YtDlpImportError.DestinationChanged, refused.Error);
        Assert.Equal(destination, host.ManualImportDownloadRoot);
        var batches = host.ReadManualImportCatalog()!.Batches;
        if (phase is "media" or "manifest" or "manifest-root")
        {
            var failed = Assert.Single(batches);
            Assert.Equal(ManualImportBatchState.Completed, failed.State);
            var item = Assert.Single(failed.Items);
            Assert.Equal(ManualImportItemState.Failed, item.State);
            Assert.Null(item.AssetId);
        }
        else Assert.Empty(batches);

        if (phase == "unknown")
        {
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(stub)!, "workspaces")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
            return;
        }
        Assert.True(switched);
        Assert.False(Directory.Exists(Assert.Single(Workspaces(stub))));
        Assert.Equal(sentinel, Assert.Single(Directory.EnumerateFileSystemEntries(destination)));
        Assert.Equal("foreign", File.ReadAllText(sentinel));
        Assert.Empty(Directory.EnumerateFiles(hidden, MediaStore.ManifestFileName, SearchOption.AllDirectories));
        if (phase == "media") Assert.Empty(Directory.EnumerateFiles(hidden, "*.mp4", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task AFinishedDownloadStillRequiresASuccessfulManagedImport()
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        string stub = InstallStub(folder.Path, "success");
        using CancellationTokenSource lifetime = new(Deadline);
        string destination = Path.Combine(folder.Path, "downloads");
        await using DesktopSessionHost host = OpenHost(Path.Combine(folder.Path, "profile"), destination, stub);
        host.ManualImportFreeSpaceForTests = _ => 0;
        await host.StartAsync().WaitAsync(Deadline, lifetime.Token);

        ManualImportException failure = await Assert.ThrowsAsync<ManualImportException>(
            () => host.ImportVideoLinkAsync(SourceUrl, host.CaptureVideoImportTarget(), null, lifetime.Token).WaitAsync(Deadline, lifetime.Token));
        Assert.Equal(ManualImportError.NotEnoughSpace, failure.Error);
        Assert.Empty(host.ReadManualImportCatalog()!.Batches);
        Assert.False(Directory.Exists(Assert.Single(Workspaces(stub))));
    }

    [Fact]
    public async Task CancellationStopsTheProcessesAndDiscardsPartialFiles()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        using TempDirectory folder = new();
        string stub = InstallStub(folder.Path, "cancel");
        using CancellationTokenSource cancellation = new(Deadline);
        string destination = Path.Combine(folder.Path, "downloads");
        await using DesktopSessionHost host = OpenHost(Path.Combine(folder.Path, "profile"), destination, stub);
        await host.StartAsync().WaitAsync(Deadline, cancellation.Token);
        RecordingProgress progress = new();
        Task<ManualImportBatch> running = host.ImportVideoLinkAsync(SourceUrl, host.CaptureVideoImportTarget(), progress, cancellation.Token);
        await progress.Downloading.Task.WaitAsync(Deadline, cancellation.Token);
        string stage = Assert.Single(Workspaces(stub));
        Assert.True(File.Exists(Path.Combine(stage, "video.mp4.part")));
        int child = int.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(stub)!, "child")), CultureInfo.InvariantCulture);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Deadline));
        Assert.False(Directory.Exists(stage));
        Assert.Empty(host.ReadManualImportCatalog()!.Batches);
        await AssertProcessStoppedAsync(child);
    }

    [Fact]
    public async Task CancellationStopsOrphanedChildAfterParentExitsAndDiscardsWorkspace()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        using TempDirectory folder = new();
        string stub = InstallStub(folder.Path, "orphan-cancel");
        using CancellationTokenSource cancellation = new(Deadline);
        string destination = Path.Combine(folder.Path, "downloads");
        await using DesktopSessionHost host = OpenHost(Path.Combine(folder.Path, "profile"), destination, stub);
        await host.StartAsync().WaitAsync(Deadline, cancellation.Token);
        RecordingProgress progress = new();
        Task<ManualImportBatch> running = host.ImportVideoLinkAsync(SourceUrl, host.CaptureVideoImportTarget(), progress, cancellation.Token);
        await progress.Downloading.Task.WaitAsync(Deadline, cancellation.Token);
        string stage = Assert.Single(Workspaces(stub));
        int parent = int.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(stub)!, "parent")), CultureInfo.InvariantCulture);
        int child = int.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(stub)!, "child")), CultureInfo.InvariantCulture);
        await AssertProcessStoppedAsync(parent);
        using (Process orphan = Process.GetProcessById(child)) Assert.False(orphan.HasExited);
        if (OperatingSystem.IsLinux()) Assert.False(await IsLinuxZombieAsync(child, cancellation.Token));
        Assert.False(running.IsCompleted);
        Assert.True(File.Exists(Path.Combine(stage, "video.mp4.part")));

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Deadline));
        Assert.False(Directory.Exists(stage));
        Assert.Empty(host.ReadManualImportCatalog()!.Batches);
        await AssertProcessStoppedAsync(child);
    }

    [Fact]
    public async Task FileImportAndVideoImportShareAdmissionAndNeverInterruptEachOther()
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        string stub = InstallStub(folder.Path, "success");
        string source = Directory.CreateDirectory(Path.Combine(folder.Path, "source")).FullName;
        byte[] pngA = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };
        byte[] pngB = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 4, 5, 6 };
        File.WriteAllBytes(Path.Combine(source, "a.png"), pngA);
        File.WriteAllBytes(Path.Combine(source, "b.png"), pngB);
        using CancellationTokenSource lifetime = new(Deadline);
        string profile = Path.Combine(folder.Path, "profile");
        string destination = Path.Combine(folder.Path, "downloads");
        await using DesktopSessionHost host = OpenHost(profile, destination, stub);
        await host.StartAsync().WaitAsync(Deadline, lifetime.Token);

        ManualImportPlan plan = await host.PlanManualImportAsync(new ManualImportRequest([source]),
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, lifetime.Token).WaitAsync(Deadline, lifetime.Token);
        TaskCompletionSource enteredCopy = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseCopy = new(false);
        SynchronousProgress<ManualImportCopyProgress> gate = new(value =>
        {
            if (value.FilesDone == 0 && enteredCopy.TrySetResult()) releaseCopy.Wait(Deadline);
        });

        Task<ManualImportOutcome> fileImport = host.RunManualImportAsync(plan,
            new ManualImportOptions("Local batch", Array.Empty<string>()), gate, lifetime.Token);
        try
        {
            await enteredCopy.Task.WaitAsync(Deadline, lifetime.Token);
            await Assert.ThrowsAsync<DesktopSessionBusyException>(
                () => host.ImportVideoLinkAsync(SourceUrl, host.CaptureVideoImportTarget(), null, lifetime.Token).WaitAsync(Deadline, lifetime.Token));
        }
        finally
        {
            releaseCopy.Set();
        }

        ManualImportOutcome outcome = await fileImport.WaitAsync(Deadline, lifetime.Token);
        Assert.Equal(ManualImportBatchState.Completed, outcome.Batch.State);
        Assert.Equal(2, outcome.Batch.Items.Count);
        Assert.All(outcome.Batch.Items, item =>
        {
            Assert.Equal(ManualImportItemState.Committed, item.State);
            Assert.Null(item.Failure);
        });

        string catalogFile = Path.Combine(profile, ManualImportCatalogStore.FileName);
        ManualImportCatalogSnapshot reopened = ManualImportCatalogStore.ReadFile(catalogFile, out bool newer)!;
        Assert.False(newer);
        ManualImportBatch persisted = Assert.Single(reopened.Batches);
        Assert.Equal(ManualImportBatchState.Completed, persisted.State);
        Assert.All(persisted.Items, item => Assert.Equal(ManualImportItemState.Committed, item.State));

        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(persisted.Directory, lifetime.Token);
        Assert.Equal(MediaManifestStatus.Available, manifest.Status);
        foreach (ManualImportItem item in persisted.Items)
        {
            MediaAssetReference? asset = manifest.FindById(item.AssetId!);
            Assert.NotNull(asset);
            Assert.True(File.Exists(asset!.Path));
        }

        // Once the file import completes, the video import is admitted normally.
        ManualImportBatch video = await host.ImportVideoLinkAsync(SourceUrl, host.CaptureVideoImportTarget(), null, lifetime.Token)
            .WaitAsync(Deadline, lifetime.Token);
        Assert.Equal(ManualImportBatchState.Completed, video.State);
        Assert.Equal(ManualImportItemState.Committed, Assert.Single(video.Items).State);
    }

    [Fact]
    public async Task ManifestSaveFailureRollsBackPublishedVideoAndLeavesTargetFolderClean()
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory folder = new();
        string stub = InstallStub(folder.Path, "success");
        using CancellationTokenSource lifetime = new(Deadline);
        string profile = Path.Combine(folder.Path, "profile");
        string destination = Path.Combine(folder.Path, "downloads");
        await using (DesktopSessionHost host = OpenHost(profile, destination, stub))
        {
            host.ManualImportMediaForTests = new MediaStore((source, target, overwrite) =>
            {
                if (Path.GetFileName(target) == MediaStore.ManifestFileName)
                    throw new IOException("Synthetic manifest publication failure.");
                File.Move(source, target, overwrite);
            });
            await host.StartAsync().WaitAsync(Deadline, lifetime.Token);

            YtDlpImportException error = await Assert.ThrowsAsync<YtDlpImportException>(
                () => host.ImportVideoLinkAsync(SourceUrl, host.CaptureVideoImportTarget(), null, lifetime.Token).WaitAsync(Deadline, lifetime.Token));
            Assert.Equal(YtDlpImportError.ImportFailed, error.Error);
            Assert.False(Directory.Exists(Assert.Single(Workspaces(stub))));
            Assert.Empty(Directory.Exists(destination)
                ? Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories)
                : Array.Empty<string>());
            Assert.False(Directory.Exists(host.ManualImportFolder));
        }

        await using DesktopSessionHost reopened = OpenHost(profile, destination, stub);
        await reopened.StartAsync().WaitAsync(Deadline, lifetime.Token);
        MediaLibrarySnapshot index = await MediaLibraryIndexBuilder.BuildAsync(reopened.OpenArchiveReaderAsync,
            MediaAssetReader.OpenAsync, readBooruCatalog: reopened.ReadBooruCatalog,
            readImportCatalog: reopened.ReadManualImportCatalog);
        Assert.Empty(index.Entries);
        Assert.Empty(Directory.Exists(destination)
            ? Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories)
            : Array.Empty<string>());
    }

    [Fact]
    public void VideoContainerValidationRejectsTruncatedFilesAndAcceptsCompleteContainers()
    {
        byte[] clip = ReadEmbeddedFixture("clip.mp4");
        Assert.True(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(clip), ".mp4"));
        Assert.True(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(clip), ".mov"));
        Assert.False(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(clip[..12]), ".mp4"));
        Assert.False(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(clip[..32]), ".mp4"));
        Assert.False(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(clip[..848]), ".mp4"));
        Assert.False(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(clip[..1000]), ".mp4"));
        Assert.False(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream([.. clip, 1, 2, 3]), ".mp4"));

        byte[] webm = BuildMinimalWebm();
        Assert.True(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(webm), ".webm"));
        Assert.True(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(webm), ".mkv"));
        Assert.False(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(webm[..16]), ".webm"));
        Assert.False(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(webm[..^1]), ".webm"));

        byte[] avi = BuildMinimalAvi();
        Assert.True(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(avi), ".avi"));
        Assert.False(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(avi[..12]), ".avi"));
        Assert.False(YtDlpVideoValidation.IsCompleteVideo(new MemoryStream(avi[..^1]), ".avi"));
    }

    [Fact]
    public void DownloadsOffersAnExplicitImportDialogWithSeparateInput() => DownloadWindowFixture.Run(fixture =>
    {
        MainWindow window = fixture.Window;
        TextBox intake = fixture.Find<TextBox>("UrlInput");
        intake.Text = SourceUrl;
        Button menuButton = fixture.Find<Button>("DownloadsIntakeMenuButton");
        MenuFlyout flyout = Assert.IsType<MenuFlyout>(menuButton.Flyout);
        flyout.ShowAt(menuButton);
        MenuItem action = Assert.Single(flyout.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetAutomationId(item) == "DownloadsImportVideoLink");
        Assert.True(action.IsEnabled);
        flyout.Hide();
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        fixture.Layout();
        YtDlpImportDialog dialog = Assert.Single(window.OwnedWindows.OfType<YtDlpImportDialog>());
        TextBox separate = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>());
        Assert.True(string.IsNullOrEmpty(separate.Text));
        Assert.Equal(SourceUrl, intake.Text);
        Assert.False(Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "VideoImportConfirm").IsEnabled);
        dialog.Close();
        return Task.CompletedTask;
    });

    private static DesktopSessionHost OpenHost(string profile, string destination, string executable,
        bool confirmDestination = true)
    {
        Directory.CreateDirectory(destination);
        Config config = new() { DownloadPath = destination, DownloadsPaused = true, MinimumFreeSpaceGiB = 0 };
        if (confirmDestination)
            config.StoredDownloadRoot = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(destination));
        config.SaveConfig(profile);
        return new DesktopSessionHost(profile, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"))
        { YtDlpExecutableForTests = executable };
    }

    private static string[] Workspaces(string stub) =>
        File.ReadAllLines(Path.Combine(Path.GetDirectoryName(stub)!, "workspaces"));

    private static string InstallStub(string folder, string mode)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string fixture = Directory.CreateDirectory(Path.Combine(folder, "yt-dlp fixture")).FullName;
        foreach (string name in new[] { "yt-dlp-stub.sh", "clip.mp4" })
        {
            using Stream content = typeof(YtDlpImportTests).Assembly.GetManifestResourceStream("MeowChan.DesktopTests.Fixtures.YtDlp." + name)!;
            using FileStream file = File.Create(Path.Combine(fixture, name));
            content.CopyTo(file);
        }
        File.WriteAllText(Path.Combine(fixture, "mode"), mode);
        string executable = Path.Combine(fixture, "yt-dlp-stub.sh");
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return executable;
    }

    private static async Task AssertProcessStoppedAsync(int processId)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(3));
        try
        {
            while (true)
            {
                try
                {
                    using Process process = Process.GetProcessById(processId);
                    if (process.HasExited) return;
                }
                catch (ArgumentException) { return; }

                if (OperatingSystem.IsLinux())
                {
                    try { if (await IsLinuxZombieAsync(processId, timeout.Token)) return; }
                    catch (IOException)
                    {
                        // Reaping can race even with an open /proc stat. Recheck the process before declaring it stopped.
                    }
                }
                await Task.Delay(20, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        { Assert.Fail($"Fixture process {processId} did not exit."); }
    }

    private static async Task<bool> IsLinuxZombieAsync(int processId, CancellationToken token)
    {
        string status = await File.ReadAllTextAsync($"/proc/{processId}/stat", token);
        int commandEnd = status.LastIndexOf(')');
        return commandEnd >= 0 && status.AsSpan(commandEnd + 1).StartsWith(" Z ", StringComparison.Ordinal);
    }

    private sealed class RecordingProgress : IProgress<YtDlpImportProgress>
    {
        internal ConcurrentQueue<YtDlpImportProgress> Values { get; } = new();
        internal TaskCompletionSource Downloading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Report(YtDlpImportProgress value)
        {
            Values.Enqueue(value);
            if (value.Stage == YtDlpImportStage.Downloading) Downloading.TrySetResult();
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static byte[] ReadEmbeddedFixture(string name)
    {
        using Stream stream = typeof(YtDlpImportTests).Assembly
            .GetManifestResourceStream("MeowChan.DesktopTests.Fixtures.YtDlp." + name)!;
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static byte[] BuildMinimalWebm()
    {
        static byte[] Element(uint id, byte[] payload)
        {
            using MemoryStream ms = new();
            if (id <= 0xFF) ms.WriteByte((byte)id);
            else if (id <= 0xFFFF) { ms.WriteByte((byte)(id >> 8)); ms.WriteByte((byte)id); }
            else if (id <= 0xFFFFFF) { ms.WriteByte((byte)(id >> 16)); ms.WriteByte((byte)(id >> 8)); ms.WriteByte((byte)id); }
            else { ms.WriteByte((byte)(id >> 24)); ms.WriteByte((byte)(id >> 16)); ms.WriteByte((byte)(id >> 8)); ms.WriteByte((byte)id); }
            if (payload.Length >= 127) throw new InvalidOperationException("Synthetic test element too large.");
            ms.WriteByte((byte)(0x80 | payload.Length));
            ms.Write(payload);
            return ms.ToArray();
        }

        byte[] ebml = Element(0x1A45DFA3, Element(0x4282, Encoding.ASCII.GetBytes("webm")));
        byte[] trackEntry = Element(0xAE, [.. Element(0x83, [1]), .. Element(0x86, Encoding.ASCII.GetBytes("V_VP9"))]);
        byte[] tracks = Element(0x1654AE6B, trackEntry);
        byte[] cluster = Element(0x1F43B675, Element(0xA3, [0x81, 0x00, 0x00, 0x80, 0x01]));
        byte[] segment = Element(0x18538067, [.. tracks, .. cluster]);
        return [.. ebml, .. segment];
    }

    private static byte[] BuildMinimalAvi()
    {
        static byte[] Chunk(string fourCC, byte[] payload)
        {
            byte[] data = new byte[8 + payload.Length + (payload.Length & 1)];
            Encoding.ASCII.GetBytes(fourCC, data.AsSpan(0, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4, 4), (uint)payload.Length);
            payload.CopyTo(data.AsSpan(8));
            return data;
        }
        static byte[] List(string type, params byte[][] children)
        {
            using MemoryStream ms = new();
            ms.Write(Encoding.ASCII.GetBytes(type));
            foreach (byte[] child in children) ms.Write(child);
            return Chunk("LIST", ms.ToArray());
        }

        byte[] avih = Chunk("avih", new byte[56]);
        byte[] strhPayload = new byte[56];
        Encoding.ASCII.GetBytes("vids", strhPayload.AsSpan(0, 4));
        byte[] strl = List("strl", Chunk("strh", strhPayload));
        byte[] hdrl = List("hdrl", avih, strl);
        byte[] movi = List("movi", Chunk("00dc", [1, 2, 3, 4]));
        using MemoryStream body = new();
        body.Write(Encoding.ASCII.GetBytes("AVI "));
        body.Write(hdrl);
        body.Write(movi);
        return Chunk("RIFF", body.ToArray());
    }
}
