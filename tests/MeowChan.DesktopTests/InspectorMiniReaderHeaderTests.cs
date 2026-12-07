using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Rules;
using MeowChan.Storage;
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
        Assert.False(fixture.Find<TextBlock>("InspectorInfoBoard").IsEffectivelyVisible);
        Assert.Equal("101", fixture.Find<TextBlock>("InspectorInfoMedia").Text);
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

    [Theory]
    [InlineData(MediaManifestStatus.Available, 0, "0 KiB")]
    [InlineData(MediaManifestStatus.Missing, 1, null)]
    [InlineData(MediaManifestStatus.Corrupt, 0, null)]
    public void InfoDistinguishesZeroStorageFromAnUnavailableManifest(MediaManifestStatus status, int saved, string? expected) =>
        RunWithGrid(async fixture =>
        {
            string root = Path.Combine(fixture.Window.SessionHost.ProfileDirectory, "fixture-media");
            string directory = Path.Combine(root, "1");
            using IDisposable manifest = VirtualMediaManifests.Register(root, (path, _, _) =>
                Task.FromResult(new MediaAssetSnapshot(path, status, null, null, [])));
            DesktopThreadEntry entry = Thread(1, directory: directory);
            fixture.ShowThreads([entry with { Snapshot = entry.Snapshot with { CompletedMedia = saved } }]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            TextBlock posts = fixture.Find<TextBlock>("InspectorInfoPosts");
            await BooruTestSupport.WaitAsync(() =>
            {
                fixture.Layout();
                return posts.Text == "0";
            }, "the archive facts and manifest result");
            Assert.Equal("0", fixture.Find<TextBlock>("InspectorInfoReplies").Text);
            Assert.Equal("0", fixture.Find<TextBlock>("InspectorInfoMedia").Text);
            TextBlock storage = fixture.Find<TextBlock>("InspectorInfoStorage");
            Assert.Equal(expected, storage.Text);
            Assert.Equal(expected != null, storage.IsEffectivelyVisible);
            Assert.Equal(expected != null, fixture.Find<TextBlock>("InspectorInfoStorageLabel").IsEffectivelyVisible);
            Assert.False(fixture.Find<Border>("InspectorInfoSourceCard").IsEffectivelyVisible);
        });

    [Fact]
    public void InfoClearsOldValuesWhileAnotherThreadIsStillLoading() => RunWithGrid(async fixture =>
    {
        string media = Path.Combine(fixture.Window.SessionHost.ProfileDirectory, "fixture-media");
        string old = Path.Combine(media, "1");
        string current = Path.Combine(media, "2");
        TaskCompletionSource<CancellationToken> oldRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource currentRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseOld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseCurrent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable manifest = VirtualMediaManifests.Register(media, async (path, _, token) =>
        {
            if (path == old)
            {
                oldRead.TrySetResult(token);
                await releaseOld.Task;
            }
            else
            {
                currentRead.TrySetResult();
                await releaseCurrent.Task;
            }
            return new MediaAssetSnapshot(path, MediaManifestStatus.Available, 1, null, []);
        });

        DesktopThreadEntry first = Thread(1, directory: old);
        DesktopThreadEntry second = Thread(2, directory: current);
        fixture.ShowThreads([first with { Snapshot = first.Snapshot with
        {
            LastCheckAtUtc = DateTimeOffset.UtcNow, KnownMedia = 35
        } }, second]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        try
        {
            CancellationToken oldToken = await oldRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(fixture.Find<TextBlock>("InspectorInfoLastCheck").IsEffectivelyVisible);
            Assert.Equal("35", fixture.Find<TextBlock>("InspectorInfoMedia").Text);
            fixture.Select(2);
            await currentRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(oldToken.IsCancellationRequested);
            Assert.False(fixture.Find<TextBlock>("InspectorInfoLastCheckLabel").IsEffectivelyVisible);
            Assert.False(fixture.Find<TextBlock>("InspectorInfoStorageLabel").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);
            Assert.Equal("0", fixture.Find<TextBlock>("InspectorInfoMedia").Text);
            releaseOld.SetResult();
            releaseCurrent.SetResult();
            await BooruTestSupport.WaitAsync(() => fixture.Find<TextBlock>("InspectorInfoStorage").Text == "0 KiB",
                "the selected thread's manifest result");
            Assert.False(fixture.Find<TextBlock>("InspectorInfoLastCheck").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);
        }
        finally
        {
            releaseOld.TrySetResult();
            releaseCurrent.TrySetResult();
        }
    });

    [Fact]
    public void InfoWatchActionsOpenTheThreadRuleAndRecheckSettingFromTheKeyboard() => RunWithGrid(fixture =>
    {
        ResourceId thread = new("4chan", "a", "1");
        DesktopThreadEntry entry = Thread(1, "https://boards.4chan.org/a/thread/1");
        fixture.ShowThreads([entry with { Snapshot = entry.Snapshot with
        {
            Id = thread, Content = new ThreadContentStatus(true, null, null, null, 0)
        } }]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Window.SessionHost.Config.AdaptiveRecheckEnabled = true;
        fixture.Window.SessionHost.Config.AdaptiveRecheckMinimumSeconds = 10;
        fixture.Window.SessionHost.Config.AdaptiveRecheckMaximumSeconds = 900;
        fixture.CallWindow("RefreshWorkspaceInspector");
        Texts.SetLanguage("de");
        fixture.Layout();
        Assert.Equal("Watch-Regeln", fixture.Find<TextBlock>("InspectorInfoWatchHeading").Text);
        Assert.Equal("Adaptiv · 10–900\u00A0s", fixture.Find<TextBlock>("InspectorInfoInterval").Text);
        Texts.SetLanguage("en");
        fixture.Layout();

        MainWindow window = fixture.Window;
        Assert.True(fixture.Find<Button>("InspectorInfoRules").Focus());
        Press(window, Key.Space, PhysicalKey.Space);
        fixture.Layout();
        ContentControl rules = fixture.Find<ContentControl>("RulesPageHost");
        Assert.True(rules.IsEffectivelyVisible);
        Assert.Equal(MediaRuleScope.ForThread("4chan", "a", "1"), Assert.IsType<RulesPage>(rules.Content).ActiveScope);

        fixture.Find<Button>("DownloadsNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        Assert.True(fixture.Find<Button>("InspectorInfoWatchSettings").Focus());
        Press(window, Key.Space, PhysicalKey.Space);
        fixture.Layout();
        Assert.True(fixture.Find<ContentControl>("SettingsPageHost").IsEffectivelyVisible);
        Assert.True(window.SettingsEditor.FindControl<Control>("RecheckTimerInput")!.IsEffectivelyVisible);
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
            Assert.Equal("2", fixture.Find<TextBlock>("InspectorInfoPosts").Text);
            Assert.Equal("1", fixture.Find<TextBlock>("InspectorInfoMedia").Text);
            Assert.Equal("1", fixture.Find<TextBlock>("InspectorInfoReplies").Text);
            Assert.Equal(4, fixture.Find<Grid>("InspectorThreadInfo").Children.Count(tile => tile.IsEffectivelyVisible));
            AssertMissing("InspectorInfoLastCheck");
            AssertMissing("InspectorInfoNextCheck");
            Assert.Equal("Opening post …", fixture.Find<SelectableTextBlock>("InspectorInfoExcerpt").Text);
            Assert.True(fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);
            fixture.Window.PlatformImpl!.Resize(new Size(800, 600), WindowResizeReason.User);
            fixture.Layout();
            fixture.Layout();
            Border watchCard = fixture.Find<Border>("InspectorInfoWatchCard");
            Border sourceCard = fixture.Find<Border>("InspectorInfoSourceCard");
            Assert.True(watchCard.IsEffectivelyVisible && sourceCard.IsEffectivelyVisible);
            Assert.Equal(Grid.GetRow(watchCard), Grid.GetRow(sourceCard));
            Assert.Equal(Grid.GetColumn(watchCard) + 1, Grid.GetColumn(sourceCard));

            Assert.False(fixture.Find<Control>("InspectorPostBody").IsEffectivelyVisible);
            Assert.False(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);
            await AssertOpeningPostLink(fixture, thread);

            DateTimeOffset check = DateTimeOffset.UtcNow;
            var bothChecks = healthy with { Snapshot = healthy.Snapshot with
            {
                LastCheckAtUtc = check, NextCheckAtUtc = check.AddMinutes(2)
            } };
            fixture.ShowThreads([bothChecks, failed]);
            Assert.Equal(TimestampText.Detail(check), fixture.Find<TextBlock>("InspectorInfoLastCheck").Text);
            Assert.Equal(TimestampText.Detail(check.AddMinutes(2)), fixture.Find<TextBlock>("InspectorInfoNextCheck").Text);
            AssertInfoWidths(fixture);

            var lastCheckOnly = bothChecks with { Snapshot = bothChecks.Snapshot with { NextCheckAtUtc = null } };
            fixture.ShowThreads([lastCheckOnly, failed]);
            Assert.True(fixture.Find<TextBlock>("InspectorInfoLastCheck").IsEffectivelyVisible);
            AssertMissing("InspectorInfoNextCheck");

            var nextCheckOnly = bothChecks with { Snapshot = bothChecks.Snapshot with { LastCheckAtUtc = null } };
            fixture.ShowThreads([nextCheckOnly, failed]);
            AssertMissing("InspectorInfoLastCheck");
            Assert.True(fixture.Find<TextBlock>("InspectorInfoNextCheck").IsEffectivelyVisible);

            PostFilterRule rule = new(Guid.NewGuid(), true, PostFilterField.Text, PostFilterMatch.Contains,
                "Opening", PostFilterAction.Stub, false, null, null);
            fixture.Window.ArchivePage.PostFilter.Update(new(1, HiddenPostsAction.Stub, [rule], [], PostFilterStoreState.Ready));
            fixture.Layout();
            AssertMissing("InspectorInfoPosts");
            AssertMissing("InspectorInfoReplies");
            Assert.False(fixture.Find<Button>("InspectorInfoOpenPost").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);

            fixture.Select(2);
            Assert.True(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);
            Assert.True(fixture.Find<Control>("InspectorInfoBody").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorProblemsBody").IsEffectivelyVisible);
            AssertMissing("InspectorInfoCreated");
            AssertMissing("InspectorInfoLastCheck");
            AssertMissing("InspectorInfoNextCheck");
            Assert.NotEqual("2 MiB", size.Text);
            Assert.False(fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);
            Assert.False(fixture.Find<Border>("InspectorInfoSourceCard").IsEffectivelyVisible);
            Assert.Equal(fixture.Find<Grid>("InspectorInfoSections").Bounds.Width,
                fixture.Find<Border>("InspectorInfoWatchCard").Bounds.Width, 0);
            AssertWrappingTabs(fixture);
            fixture.Select(1, 2);
            Assert.False(fixture.Find<Control>("InspectorThreadInfo").IsEffectivelyVisible);
            Assert.False(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);

            void AssertMissing(string name)
            {
                Assert.Null(fixture.Find<TextBlock>(name).Text);
                Assert.False(fixture.Find<TextBlock>(name).IsEffectivelyVisible);
                Assert.False(fixture.Find<TextBlock>(name + "Label").IsEffectivelyVisible);
            }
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

    private static async Task AssertOpeningPostLink(DownloadWindowFixture fixture, ResourceId thread)
    {
        MainWindow window = fixture.Window;
        ArchivePage page = window.ArchivePage;
        ArchivedThreadView view;
        await using (ArchiveReader reader = await window.SessionHost.OpenArchiveReaderAsync())
            view = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(thread));
        typeof(ArchivePage).GetMethod("ShowCapturedView", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, [view, "2"]);
        await page.WaitForReaderViewAsync();
        Assert.Equal("2", page.CurrentReaderPostId);

        SelectableTextBlock excerpt = fixture.Find<SelectableTextBlock>("InspectorInfoExcerpt");
        Assert.Equal(4, excerpt.MaxLines);
        excerpt.SelectionStart = 0;
        excerpt.SelectionEnd = "Opening".Length;
        Assert.Equal("Opening", excerpt.SelectedText);
        Assert.False(page.IsLargeReader);

        Button link = fixture.Find<Button>("InspectorInfoOpenPost");
        Assert.Equal(Texts.T("detail.openRecentPost"), AutomationProperties.GetName(link));
        Assert.True(link.Focus());
        Press(window, Key.Enter, PhysicalKey.Enter);
        await BooruTestSupport.WaitAsync(() =>
        {
            fixture.Layout();
            return page.IsLargeReader && page.CurrentReaderPostId == "1";
        }, "the OP in the large Reader");
        Assert.Equal(thread, page.CurrentThread?.Summary.Id);
        fixture.CallWindow("RefreshWorkspaceInspector");
        page.CloseReaderRequested!.Invoke();
        fixture.Layout();
        Assert.False(page.IsLargeReader);
        Assert.True(link.IsFocused);
    }

    private static void AssertInfoWidths(DownloadWindowFixture fixture)
    {
        MainWindow window = fixture.Window;
        window.PlatformImpl!.Resize(new Size(1820, 980), WindowResizeReason.User);
        Config config = fixture.WindowField<Config>("_config");
        Border inspector = fixture.Find<Border>("WorkspaceInspector");
        Grid layout = fixture.Find<Grid>("InspectorLayout");
        Grid rightHost = fixture.Find<Grid>("WorkspaceContentGrid");
        Grid bottomHost = fixture.Find<Grid>("WorkspaceBody");
        Grid metrics = fixture.Find<Grid>("InspectorThreadInfo");
        Border watch = fixture.Find<Border>("InspectorInfoWatchCard");
        Border source = fixture.Find<Border>("InspectorInfoSourceCard");
        Border quote = fixture.Find<Border>("InspectorInfoExcerptSection");
        Control tabs = fixture.Find<Control>("InspectorPreviewHeader");
        Control settings = fixture.Find<Control>("InspectorMediaSettings");
        TabItem infoTab = fixture.Find<TabItem>("InspectorInfoTab");
        TabItem postsTab = fixture.Find<TabItem>("InspectorPostTab");
        TabItem mediaTab = fixture.Find<TabItem>("InspectorMediaTab");
        Point At(Control control) => control.TranslatePoint(default, layout)!.Value;

        foreach (bool bottom in new[] { false, true })
        {
            config.ThreadPreviewPlacement = bottom ? ThreadPreviewPlacement.Bottom : ThreadPreviewPlacement.Right;
            fixture.CallWindow("UpdateWorkspaceLayout");
            fixture.Layout();
            Assert.Same(bottom ? bottomHost : rightHost, inspector.Parent);
            double chrome = inspector.Bounds.Width - layout.Bounds.Width;
            foreach (int width in new[] { 320, 560, 880 })
            {
                if (bottom) inspector.Width = width + chrome;
                else rightHost.ColumnDefinitions[2].Width = new GridLength(width + chrome);
                fixture.Layout();
                Assert.Equal(width, layout.Bounds.Width, 0);

                Assert.Equal(At(tabs).X, At(metrics).X, 0);
                Assert.Equal(At(tabs).X, At(infoTab).X, 0);
                Assert.Equal(At(tabs).X, At(quote).X, 0);
                Assert.Equal(metrics.Bounds.Width, quote.Bounds.Width, 0);
                Assert.Equal(At(infoTab).X + infoTab.Bounds.Width, At(postsTab).X, 0);
                Assert.True(At(mediaTab).X + mediaTab.Bounds.Width <= At(settings).X);
                if (width < 880)
                {
                    Assert.Equal(At(watch).X, At(source).X, 0);
                    Assert.Equal(At(watch).Y + watch.Bounds.Height + 12, At(source).Y, 0);
                }
                else
                {
                    Assert.Equal(At(watch).X + watch.Bounds.Width + 12, At(source).X, 0);
                    Assert.Equal(At(watch).Y, At(source).Y, 0);
                }

                Control[] tiles = metrics.Children.Where(tile => tile.IsEffectivelyVisible).ToArray();
                Assert.Equal(6, tiles.Length);
                Assert.Equal(width switch { 320 => 3, 560 => 2, _ => 1 }, tiles.Select(tile => At(tile).Y).Distinct().Count());
                if (width >= 560) Assert.True(tiles[^1].Bounds.Width > tiles[0].Bounds.Width);
                TextBlock label = fixture.Find<TextBlock>("InspectorInfoIntervalLabel");
                TextBlock value = fixture.Find<TextBlock>("InspectorInfoInterval");
                Assert.Equal(width == 320 ? 88 : 120, label.Bounds.Width, 0);
                Assert.Equal(width == 320 ? 8 : 12, At(value).X - At(label).X - label.Bounds.Width, 0);
                Assert.Same(label, AutomationProperties.GetLabeledBy(value));
                Button settingsAction = fixture.Find<Button>("InspectorInfoWatchSettings");
                Assert.True(At(settingsAction).Y < At(value).Y);
                if (width == 560)
                {
                    TextBlock heading = fixture.Find<TextBlock>("InspectorInfoWatchHeading");
                    Assert.InRange(At(heading).Y + heading.Bounds.Height / 2 - At(settingsAction).Y - settingsAction.Bounds.Height / 2, -1, 1);
                }
            }
        }
    }

    private static void AssertWrappingTabs(DownloadWindowFixture fixture)
    {
        MainWindow window = fixture.Window;
        Border inspector = fixture.Find<Border>("WorkspaceInspector");
        Grid layout = fixture.Find<Grid>("InspectorLayout");
        TabItem infoTab = fixture.Find<TabItem>("InspectorInfoTab");
        TabItem problems = fixture.Find<TabItem>("InspectorProblemsTab");
        Control settings = fixture.Find<Control>("InspectorMediaSettings");
        Point At(Control control) => control.TranslatePoint(default, layout)!.Value;
        inspector.Width = 320 + inspector.Bounds.Width - layout.Bounds.Width;
        TextBlock infoLabel = fixture.Find<TextBlock>("InspectorInfoTabLabel");
        infoLabel.Text = "Información detallada sobre este hilo";
        fixture.Find<TextBlock>("InspectorProblemsTabLabel").Text = "Problemas de descarga";
        fixture.Layout();
        Assert.True(At(problems).Y > At(infoTab).Y);
        Assert.Equal(At(infoTab).X, At(problems).X, 0);
        Assert.True(At(problems).X + problems.Bounds.Width <= At(settings).X);
        Assert.True(infoTab.Focus());
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        fixture.Layout();
        Assert.Same(problems, fixture.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
        Assert.True(problems.IsFocused);
        fixture.SelectInspectorTab("InspectorInfoTab");
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
