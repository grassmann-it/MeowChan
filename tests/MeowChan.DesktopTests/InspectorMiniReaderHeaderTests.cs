using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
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
    [InlineData(800, 600)]
    [InlineData(1000, 730)]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    public void TheTabsFollowTheHeaderAndEachBodyFillsTheAvailableHeight(int width, int height) => RunWithGrid(fixture =>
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
        Border tabs = fixture.Find<Border>("InspectorPreviewHeader");
        Grid slot = fixture.Find<Grid>("InspectorPreviewSlot");
        Control progress = fixture.Find<Control>("InspectorProgressBar");
        double Top(Control control) => control.TranslatePoint(default, panel)!.Value.Y;
        double Bottom(Control control) => Top(control) + control.Bounds.Height;

        Assert.True(panel.IsEffectivelyVisible);
        Assert.True(progress.IsEffectivelyVisible);
        Assert.True(fixture.Find<Control>("InspectorThreadInfo").IsEffectivelyVisible);
        Assert.Null(window.FindControl<Control>("InspectorPreviewGrip"));
        Assert.Null(window.FindControl<Control>("InspectorPreviewCollapse"));
        Assert.Equal("Offline fixture /a/", fixture.Find<TextBlock>("InspectorInfoBoard").Text);
        Assert.Contains(" / 101 / ", fixture.Find<TextBlock>("InspectorInfoCounts").Text);
        Assert.Equal(TimestampText.Detail(check), fixture.Find<TextBlock>("InspectorInfoLastCheck").Text);
        Assert.Equal(TimestampText.Detail(check.AddMinutes(2)), fixture.Find<TextBlock>("InspectorInfoNextCheck").Text);
        Assert.Equal(Texts.T("perf.duration.seconds", "60"), fixture.Find<TextBlock>("InspectorInfoInterval").Text);
        Assert.Contains("All types", fixture.Find<TextBlock>("InspectorInfoRulesSummary").Text);
        Assert.False(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);
        Assert.False(fixture.Find<StackPanel>("InspectorSourceDetails").IsEffectivelyVisible);
        Assert.True(fixture.Find<ActionLabelRow>("InspectorActionRow").IsEffectivelyVisible);

        var bodies = new[] { ("InspectorInfoTab", "InspectorInfoBody"), ("InspectorPostTab", "InspectorPostBody"),
            ("InspectorMediaTab", "InspectorMediaBody") };
        foreach ((string tab, string body) in bodies)
        {
            fixture.SelectInspectorTab(tab);
            Control active = fixture.Find<Control>(body);
            Assert.True(active.IsEffectivelyVisible);
            Assert.All(bodies.Where(item => item.Item2 != body), item =>
                Assert.False(fixture.Find<Control>(item.Item2).IsEffectivelyVisible));
            Assert.InRange(Top(tabs) - Bottom(progress), 0, 9);
            Assert.InRange(Top(active) - Bottom(tabs), 0, 8);
            Assert.InRange(Bottom(surface) - Bottom(slot), 0, 1);
            Assert.InRange(Bottom(slot) - Bottom(active), 0, 8);
            Assert.True(active.Bounds.Height > 0);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void LongInfoScrollsBelowTheTabs() => RunWithGrid(fixture =>
    {
        fixture.Window.PlatformImpl!.Resize(new Size(1240, 840), WindowResizeReason.User);
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Find<StackPanel>("InspectorInfoContent").MinHeight = 1200;
        fixture.Layout();

        ScrollViewer info = fixture.Find<ScrollViewer>("InspectorInfoBody");
        Grid slot = fixture.Find<Grid>("InspectorPreviewSlot");
        Assert.True(info.Extent.Height > info.Viewport.Height);
        Assert.Equal(slot.Bounds.Height, info.Bounds.Height, 1);
        info.Offset = new Vector(0, 100);
        Assert.Equal(100, info.Offset.Y);
        Assert.Equal(2, fixture.Find<SelectableTextBlock>("InspectorTitle").MaxLines);
        return Task.CompletedTask;
    });

    [Fact]
    public void InfoShowsArchivedFactsAndKeepsProblemsInTheirOwnTab()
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
            fixture.ShowThreads([healthy, failed]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");

            TextBlock size = fixture.Find<TextBlock>("InspectorInfoStorage");
            await BooruTestSupport.WaitAsync(() =>
            {
                fixture.Layout();
                return size.Text == "2 MiB";
            }, "the stored media size in the Info tab");
            Assert.Equal(TimestampText.Detail(opened), fixture.Find<TextBlock>("InspectorInfoCreated").Text);
            Assert.Equal(TimestampText.Detail(latest), fixture.Find<TextBlock>("InspectorInfoLastPost").Text);
            Assert.Equal("2 / 1 / 1", fixture.Find<TextBlock>("InspectorInfoCounts").Text);
            Assert.Equal("Opening post …", fixture.Find<SelectableTextBlock>("InspectorInfoExcerpt").Text);
            Assert.True(fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorPostBody").IsEffectivelyVisible);
            Assert.False(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);

            fixture.Select(2);
            Assert.True(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);
            Assert.True(fixture.Find<Control>("InspectorInfoBody").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorProblemsBody").IsEffectivelyVisible);
            Assert.Equal("—", fixture.Find<TextBlock>("InspectorInfoCreated").Text);
            Assert.NotEqual("2 MiB", size.Text);
            Assert.False(fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);
            fixture.Select(1, 2);
            Assert.False(fixture.Find<Control>("InspectorThreadInfo").IsEffectivelyVisible);
            Assert.False(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);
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
                [new CapturedPost("1", 0, PostFieldPresence.PostedAt | PostFieldPresence.Html, opened, Html: "<b>Opening</b> post <s>spoiler</s>"),
                 new CapturedPost("2", 1, PostFieldPresence.PostedAt, latest)]));
        });
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
