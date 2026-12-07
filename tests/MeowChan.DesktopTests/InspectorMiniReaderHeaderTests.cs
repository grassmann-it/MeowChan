using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InspectorMiniReaderHeaderTests
{
    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    public void ThePreviewStartsWithin24DipOfTheInfoAndFillsTheRestOfThePanel(int width, int height) => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
        DateTimeOffset check = DateTimeOffset.UtcNow;
        DesktopThreadEntry thread = Thread(1);
        fixture.ShowThreads([thread with { Snapshot = thread.Snapshot with
        {
            KnownMedia = 101, Activity = ThreadActivity.Finished, LastCheckAtUtc = check, NextCheckAtUtc = check.AddMinutes(2)
        } }]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Assert.Equal(width, window.Bounds.Width, 0);
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        Border surface = fixture.Find<Border>("DownloadsInspectorSurface");
        Grid info = fixture.Find<Grid>("InspectorThreadInfo");
        Border tabs = fixture.Find<Border>("InspectorPreviewHeader");
        Grid preview = fixture.Find<Grid>("InspectorPreviewSlot");
        Button chevron = fixture.Find<Button>("InspectorPreviewCollapse");
        double Top(Control control) => control.TranslatePoint(default, panel)!.Value.Y;
        double Bottom(Control control) => Top(control) + control.Bounds.Height;

        Assert.True(panel.IsEffectivelyVisible);
        Assert.True(info.IsEffectivelyVisible);
        Assert.True(preview.IsEffectivelyVisible);
        Assert.True(chevron.IsEffectivelyVisible);
        Assert.Null(window.FindControl<Control>("InspectorPreviewGrip"));
        Assert.Null(window.FindControl<Control>("InspectorPreviewToggle"));
        Assert.InRange(Top(tabs) - Bottom(info), 0, 24);
        Assert.InRange(Top(preview) - Bottom(tabs), 0, 8);
        Assert.InRange(Bottom(surface) - Bottom(preview), 0, 1);
        Assert.True(preview.Bounds.Height >= panel.Bounds.Height * .5);
        Assert.True(panel.IsVisualAncestorOf(fixture.Find<Control>("InspectorRecentList")));
        Assert.Equal("Offline fixture /a/", fixture.Find<TextBlock>("InspectorInfoBoard").Text);
        Assert.EndsWith(" / 101", fixture.Find<TextBlock>("InspectorInfoCounts").Text);
        Assert.Equal(TimestampText.Detail(check), fixture.Find<TextBlock>("InspectorInfoLastCheck").Text);
        Assert.Equal(TimestampText.Detail(check.AddMinutes(2)), fixture.Find<TextBlock>("InspectorInfoNextCheck").Text);
        Assert.False(fixture.Find<Control>("InspectorProblemsLabel").IsEffectivelyVisible);
        Assert.False(fixture.Find<StackPanel>("InspectorSourceDetails").IsEffectivelyVisible);
        Assert.True(fixture.Find<SelectableTextBlock>("InspectorProgress").IsEffectivelyVisible);
        Assert.True(fixture.Find<ActionLabelRow>("InspectorActionRow").IsEffectivelyVisible);

        TabControl switcher = fixture.Find<TabControl>("InspectorPreviewTabs");
        switcher.SelectedIndex = 1;
        fixture.Layout();
        Assert.True(fixture.Find<Grid>("InspectorMediaBody").IsEffectivelyVisible);
        Assert.InRange(Top(tabs) - Bottom(info), 0, 24);
        Assert.InRange(Bottom(surface) - Bottom(preview), 0, 1);

        double tabsTop = Top(tabs);
        chevron.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        fixture.Layout();
        Assert.False(preview.IsEffectivelyVisible);
        Assert.True(chevron.IsEffectivelyVisible);
        Assert.Equal(tabsTop, Top(tabs), 0);
        Assert.InRange(Bottom(surface) - Bottom(tabs), 0, 8);
        return Task.CompletedTask;
    });

    [Fact]
    public void ALongHeaderScrollsLocallyAndLeavesRoomForThePreview() => RunWithGrid(fixture =>
    {
        fixture.Window.PlatformImpl!.Resize(new Size(1240, 840), WindowResizeReason.User);
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Find<StackPanel>("InspectorSelection").MinHeight = 1200;
        fixture.Layout();

        ScrollViewer summary = fixture.Find<ScrollViewer>("InspectorSummaryScroll");
        Grid preview = fixture.Find<Grid>("InspectorPreviewSlot");
        Assert.True(summary.Extent.Height > summary.Viewport.Height);
        Assert.True(preview.Bounds.Height >= 96);
        summary.Offset = new Vector(0, 100);
        Assert.Equal(100, summary.Offset.Y);
        Assert.Equal(2, fixture.Find<TextBlock>("InspectorTitle").MaxLines);
        return Task.CompletedTask;
    });

    [Fact]
    public void TheSummaryShowsArchiveDatesAndSavedSizeWithThePreviewFolded()
    {
        DesktopThreadEntry healthy = Thread(1, "https://boards.4chan.org/a/thread/1");
        ResourceId thread = new("4chan", "a", "1");
        healthy = healthy with { Snapshot = healthy.Snapshot with { Id = thread, KnownMedia = 1, CompletedMedia = 1 } };
        DesktopThreadEntry failed = Thread(2);
        failed = failed with { Snapshot = failed.Snapshot with
        {
            Activity = ThreadActivity.Error, LastCheckFailure = new(FailureKind.Network, "Fixture failure")
        } };
        DateTimeOffset opened = DateTimeOffset.UnixEpoch.AddYears(50);
        DateTimeOffset latest = opened.AddHours(2);
        Run(async fixture =>
        {
            fixture.Window.SessionHost.Config.InspectorPreviewStartup = InspectorPreviewStartup.Collapsed;
            fixture.ShowThreads([healthy, failed]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");

            TextBlock size = fixture.Find<TextBlock>("InspectorInfoStorage");
            await BooruTestSupport.WaitAsync(() =>
            {
                fixture.Layout();
                return size.Text == "2 MiB";
            }, "the stored media size in the folded preview");
            Assert.Equal(TimestampText.Detail(opened), fixture.Find<TextBlock>("InspectorInfoCreated").Text);
            Assert.Equal(TimestampText.Detail(latest), fixture.Find<TextBlock>("InspectorInfoLastPost").Text);
            Assert.Equal("2 / 1", fixture.Find<TextBlock>("InspectorInfoCounts").Text);
            Assert.False(fixture.Find<Control>("InspectorPreviewSlot").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorProblemsLabel").IsEffectivelyVisible);

            fixture.Select(2);
            Assert.True(fixture.Find<Control>("InspectorProblemsLabel").IsEffectivelyVisible);
            Assert.Equal("—", fixture.Find<TextBlock>("InspectorInfoCreated").Text);
            Assert.NotEqual("2 MiB", size.Text);
            fixture.Select(1, 2);
            Assert.False(fixture.Find<Control>("InspectorThreadInfo").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorProblemsLabel").IsEffectivelyVisible);
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), seed: async profile =>
        {
            string media = Path.Combine(profile, "Downloads", "a", "1");
            Directory.CreateDirectory(media);
            byte[] data = new byte[2 * 1024 * 1024];
            await File.WriteAllBytesAsync(Path.Combine(media, "saved.png"), data);
            await File.WriteAllTextAsync(Path.Combine(media, ".meowchan-manifest.json"),
                JsonSerializer.Serialize(new
                {
                    Version = 1,
                    Entries = new Dictionary<string, object> { ["saved.png"] = new
                    {
                        MediaIdentifier = "saved", SourceUrl = "https://example.invalid/saved.png", FileName = "saved.png",
                        Length = data.Length, Sha256 = Convert.ToHexString(SHA256.HashData(data)),
                        Md5 = Convert.ToBase64String(MD5.HashData(data))
                    } }
                }));
            using ProfileLease lease = ProfileLease.Acquire(profile);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
            await catalog.CaptureAsync(new(thread, healthy.Snapshot.Url, healthy.Snapshot.Title, ThreadSourceState.Archived,
                latest, media,
                [new CapturedPost("1", 0, PostFieldPresence.PostedAt, opened),
                 new CapturedPost("2", 1, PostFieldPresence.PostedAt, latest)]));
        });
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
