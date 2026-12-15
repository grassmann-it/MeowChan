using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class StartupLazyMediaAndReconcileTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    [Fact]
    public void StartupDefersMediaPageUntilNavigationAndKeepsHostAutomationIds() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        string downloads = Path.Combine(root, "downloads");
        Config config = new()
        {
            DownloadPath = downloads,
            DownloadsPaused = true,
            FirstRunSetupVersion = 1,
            Language = "en",
            SaveUrlsOnExit = false,
            WorkspaceMode = "Advanced",
            AutomaticUpdateChecks = false
        };
        config.SaveConfig(profile);

        await using DesktopSessionHost host = new(profile, [],
            updateSessionFactory: (path, settings) => new UpdateSession(path, settings, disableEnvironment: () => "1"));
        await using MainWindow main = new(host)
        {
            Width = 1440,
            Height = 900,
            Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(root, "profiles.json")
        };

        main.Show();
        main.PlatformImpl!.Activated?.Invoke();
        await main.StartupTimingRestoreTask.WaitAsync(Deadline);
        await host.MediaTagReconcileForTests.WaitAsync(Deadline);

        // MediaPage is not constructed eagerly during MainWindow startup; host automation IDs remain present.
        Assert.False(main.HasMediaPageForTests);
        Button mediaButton = Assert.IsType<MeowChan.Desktop.Controls.WorkspaceNavigationTab>(main.FindControl<Button>("MediaNavigationButton"));
        ContentControl galleryHost = Assert.IsType<ContentControl>(main.FindControl<Control>("GalleryHost"));
        ContentControl mediaHost = Assert.IsType<ContentControl>(main.FindControl<Control>("MediaPageHost"));
        Assert.Equal("MediaNavigationButton", AutomationProperties.GetAutomationId(mediaButton));
        Assert.Equal("GalleryHost", AutomationProperties.GetAutomationId(galleryHost));
        Assert.False(galleryHost.IsEffectivelyVisible);
        Assert.False(mediaHost.IsEffectivelyVisible);
        Assert.Null(mediaHost.Content);

        // First navigation to Media constructs and mounts the page lazily with current shell preferences.
        mediaButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(main.HasMediaPageForTests);
        MediaPage page = Assert.IsType<MediaPage>(main.MediaPageForTests);
        Assert.True(mediaHost.IsEffectivelyVisible);
        Assert.Same(page, mediaHost.Content);
        Assert.Equal(host.Config.ArchiveTagFilterTagsPerList, page.ArchiveTagFilterTagsPerListPreference);
    });

    [Fact]
    public async Task StartupMediaTagReconcileReusesPublishedPassiveMetadataSnapshots()
    {
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        string downloads = Path.Combine(root, "downloads");
        Config config = new()
        {
            DownloadPath = downloads,
            DownloadsPaused = true,
            FirstRunSetupVersion = 1,
            Language = "en",
            SaveUrlsOnExit = false,
            AutomaticUpdateChecks = false
        };
        config.SaveConfig(profile);

        await using DesktopSessionHost host = new(profile, [],
            updateSessionFactory: (path, settings) => new UpdateSession(path, settings, disableEnvironment: () => "1"));
        await host.StartAsync().WaitAsync(Deadline);
        await host.MediaTagReconcileForTests.WaitAsync(Deadline);

        // Startup InitializePassiveMetadata reads each store once; StartMediaTagReconcile reuses those published snapshots.
        Assert.Equal(1, host.PrivateTagDiskReadsForTests);
        Assert.Equal(1, host.MediaPersonDiskReadsForTests);

        // Explicit ReconcileMediaTagKeysAsync still revalidates from disk.
        await host.ReconcileMediaTagKeysAsync(CancellationToken.None).WaitAsync(Deadline);
        Assert.Equal(2, host.PrivateTagDiskReadsForTests);
        Assert.Equal(2, host.MediaPersonDiskReadsForTests);
    }
}
