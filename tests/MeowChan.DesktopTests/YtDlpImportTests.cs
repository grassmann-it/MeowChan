using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Updates;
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
        Assert.True(start.RedirectStandardOutput && start.RedirectStandardError && start.RedirectStandardInput);
        Assert.Empty(start.Arguments);
        Assert.Equal("work folder", start.WorkingDirectory);
        Assert.Equal(new[] { "--", SourceUrl }, start.ArgumentList.TakeLast(2));
        foreach (string flag in new[]
        {
            "--ignore-config", "--no-cookies", "--no-cookies-from-browser", "--no-netrc",
            "--no-playlist", "--no-plugin-dirs", "--no-remote-components", "--no-exec", "--abort-on-unavailable-fragments"
        }) Assert.Contains(flag, start.ArgumentList);
        Assert.Contains("1:0", start.ArgumentList);
        Assert.Contains("123456", start.ArgumentList);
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
        ManualImportBatch batch = await host.ImportVideoLinkAsync(SharedUrl, destination, progress, lifetime.Token).WaitAsync(Deadline, lifetime.Token);
        ManualImportBatch repeat = await host.ImportVideoLinkAsync(SourceUrl, destination, null, lifetime.Token).WaitAsync(Deadline, lifetime.Token);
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
            () => host.ImportVideoLinkAsync(SourceUrl, destination, null, lifetime.Token).WaitAsync(Deadline, lifetime.Token));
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
        var refused = await Assert.ThrowsAsync<YtDlpImportException>(
            () => host.ImportVideoLinkAsync(SourceUrl, Path.Combine(folder.Path, "other"), null, lifetime.Token));
        Assert.Equal(YtDlpImportError.DestinationChanged, refused.Error);
        var missing = await Assert.ThrowsAsync<YtDlpImportException>(
            () => host.ImportVideoLinkAsync(SourceUrl, destination, null, lifetime.Token));
        Assert.Equal(YtDlpImportError.MissingTool, missing.Error);
        Assert.Empty(host.ReadManualImportCatalog()!.Batches);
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
            () => host.ImportVideoLinkAsync(SourceUrl, destination, null, lifetime.Token).WaitAsync(Deadline, lifetime.Token));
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
        Task<ManualImportBatch> running = host.ImportVideoLinkAsync(SourceUrl, destination, progress, cancellation.Token);
        await progress.Downloading.Task.WaitAsync(Deadline, cancellation.Token);
        string stage = Assert.Single(Workspaces(stub));
        Assert.True(File.Exists(Path.Combine(stage, "video.mp4.part")));
        int child = int.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(stub)!, "child")), CultureInfo.InvariantCulture);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Deadline));
        Assert.False(Directory.Exists(stage));
        Assert.Empty(host.ReadManualImportCatalog()!.Batches);
        await AssertChildStoppedAsync(child);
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

    private static DesktopSessionHost OpenHost(string profile, string destination, string executable)
    {
        new Config { DownloadPath = destination, DownloadsPaused = true, MinimumFreeSpaceGiB = 0 }.SaveConfig(profile);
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

    private static async Task AssertChildStoppedAsync(int child)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(3));
        while (!timeout.IsCancellationRequested)
        {
            try
            {
                using Process process = Process.GetProcessById(child);
                if (process.HasExited) return;
                if (OperatingSystem.IsLinux())
                {
                    string status = await File.ReadAllTextAsync($"/proc/{child}/stat", timeout.Token);
                    if (status.AsSpan(status.LastIndexOf(')') + 1).StartsWith(" Z ")) return;
                }
            }
            catch (Exception error) when (error is ArgumentException or FileNotFoundException or DirectoryNotFoundException) { return; }
            await Task.Delay(20, CancellationToken.None);
        }
        Assert.Fail("The fixture child process was still running after cancellation.");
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
}
