using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.Rules;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;
using Semi.Avalonia.DataGrid;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InspectorMiniReaderHeaderTests
{
    [Fact]
    public void InfoOpeningPostReusesProjectionAcrossDownloadsAndRefreshesAfterArchiveChanges()
    {
        ResourceId id = new("4chan", "a", "1");
        var entry = Thread(1, "https://boards.4chan.org/a/thread/1");
        entry = entry with { Snapshot = entry.Snapshot with
        {
            Id = id, Content = new ThreadContentStatus(true, DateTimeOffset.UtcNow, null, null, 0) { CaptureRevision = 1 }
        } };
        string directory = string.Empty;
        Run(async fixture =>
        {
            fixture.Window.PlatformImpl!.Resize(new Size(1600, 1000), WindowResizeReason.User);
            DesktopSessionHost host = fixture.Window.SessionHost;
            // Windows must fall back while another handle has the database open for writing.
            using SqliteConnection? writeHandle = OperatingSystem.IsWindows()
                ? ArchiveSql.OpenConnection(Path.Combine(host.ProfileDirectory, "archive.db"), SqliteOpenMode.ReadWrite) : null;
            await Task.Delay(100);
            fixture.ShowThreads([entry]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.SelectInspectorTab("InspectorInfoTab");
            fixture.Find<Expander>("InspectorInfoOpening").IsExpanded = true;
            TextBlock counts = fixture.Find<TextBlock>("InspectorInfoOpeningCounts");
            await WaitForReplies(0);
            Assert.Equal(1, fixture.Window.InspectorOpeningFullReads);

            PublishDownloadCount(1);
            await WaitForReplies(0);
            int afterWarmUpdate = writeHandle == null ? 1 : 2;
            Assert.Equal(afterWarmUpdate, fixture.Window.InspectorOpeningFullReads);

            // The fallback check is finished. Bootstrap needs to quiesce the current WAL before reopening the archive.
            writeHandle?.Close();
            var lease = (ProfileLease)typeof(DesktopSessionHost)
                .GetField("_profileLease", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
            await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(host.ProfileDirectory, lease))
                await Capture(catalog, new CapturedPost("2", 1, PostFieldPresence.Html, Html: "&gt;&gt;1 new reply"));
            // The archive writer can change the thread before the live watch publishes a new capture revision.
            PublishDownloadCount(2);
            await WaitForReplies(1);
            Assert.Equal(afterWarmUpdate + 1, fixture.Window.InspectorOpeningFullReads);

            await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
            ArchiveThreadSummary? summary = await reader.ReadThreadSummaryAsync(id);
            // Change the WAL without advancing the capture revision, as with a replacement archive
            // that has the same summary. Hold the writer so the edit cannot be hidden by a checkpoint.
            using (SqliteConnection writer = ArchiveSql.OpenConnection(reader.DatabasePath, SqliteOpenMode.ReadWrite))
            {
                using SqliteCommand edit = writer.CreateCommand();
                edit.CommandText = "PRAGMA journal_mode=WAL";
                Assert.Equal("wal", Assert.IsType<string>(edit.ExecuteScalar()));
                edit.CommandText = "UPDATE archive_posts SET html='&gt;&gt;1 first WAL reply' WHERE post='2'";
                Assert.Equal(1, edit.ExecuteNonQuery());
                await Task.Delay(100); // Let the new WAL identity settle before retaining the corresponding projection.
                PublishDownloadCount(3);
                await WaitForReply("first WAL reply");
                Assert.Equal(afterWarmUpdate + 2, fixture.Window.InspectorOpeningFullReads);

                var database = RegularProfileFile.TryGetIdentity(reader.DatabasePath);
                var wal = RegularProfileFile.TryGetIdentity(reader.DatabasePath + "-wal");
                edit.CommandText = "UPDATE archive_posts SET html='&gt;&gt;1 replacement reply' WHERE post='2'";
                Assert.Equal(1, edit.ExecuteNonQuery());
                Assert.Equal(database, RegularProfileFile.TryGetIdentity(reader.DatabasePath));
                Assert.NotEqual(wal, RegularProfileFile.TryGetIdentity(reader.DatabasePath + "-wal"));
                Assert.Equal(summary, await reader.ReadThreadSummaryAsync(id));
                PublishDownloadCount(4);
                await WaitForReply("replacement reply");
                Assert.Equal(afterWarmUpdate + 3, fixture.Window.InspectorOpeningFullReads);
            }

            Task WaitForReply(string text) => BooruTestSupport.WaitAsync(() =>
            {
                fixture.Layout();
                return fixture.Find<StackPanel>("InspectorInfoOpeningReplies").Children
                    .OfType<TextBlock>().Any(reply => reply.Text?.Contains(text, StringComparison.Ordinal) == true);
            }, "the current reply with the same archive summary");

            void PublishDownloadCount(int count) =>
                fixture.ShowThreads([entry with { Snapshot = entry.Snapshot with { CompletedMedia = count } }]);

            Task WaitForReplies(int count) => BooruTestSupport.WaitAsync(() =>
            {
                fixture.Layout();
                return counts.Text?.StartsWith(Texts.T("media.post.replyCount", count) + " · ", StringComparison.Ordinal) == true;
            }, $"the opening post with {count} replies");
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), seed: async profile =>
        {
            directory = Path.Combine(profile, "Downloads");
            using ProfileLease lease = ProfileLease.Acquire(profile);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
            await Capture(catalog, new CapturedPost("1", 0, PostFieldPresence.Html, Html: "Opening post"));
        });

        Task Capture(ArchiveCatalog catalog, CapturedPost post) => catalog.CaptureAsync(new(id, entry.Snapshot.Url,
            entry.Snapshot.Title, ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory, [post]));
    }

    [Theory]
    [InlineData(800, 600)]
    [InlineData(1000, 730)]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    public void TheTabsFollowTheHeaderAndEachBodyFillsTheAvailableHeight(int width, int height) => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
        DateTimeOffset check = new(2025, 6, 12, 14, 23, 37, TimeSpan.Zero);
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
        Assert.Same(fixture.Find<TabItem>("InspectorPostTab"), fixture.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
        fixture.SelectInspectorTab("InspectorInfoTab");
        Assert.True(fixture.Find<Control>("InspectorThreadInfo").IsEffectivelyVisible);
        Assert.Null(window.FindControl<Control>("InspectorPreviewGrip"));
        Assert.Null(window.FindControl<Control>("InspectorPreviewCollapse"));
        Assert.False(fixture.Find<TextBlock>("InspectorInfoBoard").IsEffectivelyVisible);
        Assert.Equal(Texts.Count("media.count.media", 101), MetricText(fixture.Find<TextBlock>("InspectorInfoMedia")));
        Assert.Equal(check.ToLocalTime().ToString("T", Texts.Culture), fixture.Find<TextBlock>("InspectorInfoLastCheck").Text);
        Assert.Equal(TimestampText.Detail(check.AddMinutes(2)), fixture.Find<TextBlock>("InspectorInfoNextCheck").Text);
        Assert.Equal(Texts.T("detail.infoSessionInterval", Texts.T("perf.duration.seconds", "60")), fixture.Find<TextBlock>("InspectorInfoInterval").Text);
        Assert.Contains("All types", fixture.Find<TextBlock>("InspectorInfoRulesSummary").Text);
        Assert.False(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);
        Assert.True(fixture.Find<StackPanel>("InspectorSourceDetails").IsEffectivelyVisible);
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
            Assert.Equal(Bottom(progress), Top(tabs), 0);
            Assert.InRange(Top(active) - Bottom(tabs), 0, 8);
            Assert.InRange(Bottom(surface) - Bottom(slot), 0, 1);
            Assert.InRange(Bottom(slot) - Bottom(active), 0, 8);
            Assert.True(active.Bounds.Height > 0);
        }
        return Task.CompletedTask;
    });

    private static InlineLinkText[] OriginLinks(InlineLinkRow source) =>
        source.Children.OfType<InlineLinkText>().Where(link => link.IsVisible).ToArray();

    private static string?[] OriginWords(InlineLinkRow source) => OriginLinks(source).Select(link => link.Text).ToArray();

    [Fact]
    public void CompactHeadKeepsTitleStatusProgressAndActionsAboveEqualTabs() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        window.PlatformImpl!.Resize(new Size(1280, 720), WindowResizeReason.User);
        DesktopThreadEntry thread = Thread(1);
        fixture.ShowThreads([thread with { Snapshot = thread.Snapshot with
        {
            KnownMedia = 96, CompletedMedia = 96, Title = string.Join(" ", Enumerable.Repeat("Long thread title", 12))
        } }]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Grid layout = fixture.Find<Grid>("InspectorLayout");
        Assert.True(layout.Bounds.Width < 640, layout.Bounds.ToString());
        Rect In(Control control) => new(control.TranslatePoint(default, layout)!.Value, control.Bounds.Size);

        // Line 1 keeps the title, thread reference, status and close button together.
        InlineLinkText title = fixture.Find<InlineLinkText>("InspectorThreadTitleLink");
        Button close = fixture.Find<Button>("InspectorCloseButton");
        Assert.False(fixture.Find<TextBlock>("InspectorHeading").IsHitTestVisible);
        Assert.Equal(1, title.MaxLines);
        Assert.Equal(Avalonia.Media.TextWrapping.NoWrap, title.TextWrapping);
        Assert.InRange(Math.Abs(In(title).Center.Y - In(close).Center.Y), 0, 8);
        Assert.True(In(title).Right <= In(close).Left, $"{In(title)} / {In(close)}");
        Assert.Contains("Long thread title", ToolTip.GetTip(title) as string);

        Control source = fixture.Find<InlineLinkRow>("InspectorOriginLinks");
        ThreadStatus statusControl = fixture.Find<ThreadStatus>("InspectorThreadStatus");
        Button statusButton = statusControl.MenuButton;
        TextBlock status = statusControl.LabelControl;
        Assert.InRange(Math.Abs(In(source).Center.Y - In(title).Center.Y), 0, 2);
        Assert.InRange(Math.Abs(In(source).Center.Y - In(statusButton).Center.Y), 0, 1);
        Assert.True(In(source).Right <= In(statusButton).Left && In(statusButton).Right <= In(close).Left);
        Assert.True(statusButton.Bounds.Height >= 28);
        if (status.IsEffectivelyVisible) Assert.False(Assert.Single(status.TextLayout.TextLines).HasCollapsed);
        else Assert.Contains(status.Text!, Assert.IsType<string>(ToolTip.GetTip(statusButton)));

        // Line 2 uses the whole width for the actions and progress.
        ActionLabelRow actions = fixture.Find<ActionLabelRow>("InspectorActionRow");
        TextBlock progress = fixture.Find<TextBlock>("InspectorCondensedStatistics");
        Assert.True(progress.IsEffectivelyVisible);
        Assert.False(fixture.Find<Control>("InspectorProgress").IsEffectivelyVisible);
        string statistics = fixture.Find<TextBlock>("InspectorProgress").Text!;
        Assert.StartsWith("96/", statistics);
        Assert.StartsWith("96/", progress.Text);
        Assert.Contains(statistics, ToolTip.GetTip(progress) as string);
        Assert.True(In(progress).Top >= In(statusButton).Bottom);
        Assert.InRange(Math.Abs(In(progress).Center.Y - In(actions).Center.Y), 0, 2);
        Assert.True(In(actions).Right <= In(progress).Left);
        Assert.True(In(progress).Right > In(close).Left);

        // The thin progress bar meets the line-tab band.
        Control bar = fixture.Find<Control>("InspectorProgressBar");
        Control tabsRow = fixture.Find<Control>("InspectorPreviewHeader");
        Assert.True(In(actions).Top >= In(statusButton).Bottom);
        Assert.Equal(In(fixture.Find<Button>("InspectorReadPosts")).Center.Y, In(fixture.Find<Button>("DownloadsDockLayoutButton")).Center.Y, 2);
        Assert.InRange(In(bar).Top - In(actions).Bottom, 0, 8);
        Assert.Equal(In(bar).Bottom, In(tabsRow).Top, 0);
        Assert.True(In(tabsRow).Top <= 94, In(tabsRow).ToString());

        // Equal segments fill the space before the tab row's actions, with or without the Problems tab.
        TabItem info = fixture.Find<TabItem>("InspectorInfoTab");
        TabItem posts = fixture.Find<TabItem>("InspectorPostTab");
        TabItem media = fixture.Find<TabItem>("InspectorMediaTab");
        TabItem problems = fixture.Find<TabItem>("InspectorProblemsTab");
        TextBlock problemLabel = fixture.Find<TextBlock>("InspectorProblemsTabLabel");
        TextBlock problemCount = fixture.Find<TextBlock>("InspectorProblemsTabCount");
        Control settings = fixture.Find<Control>("InspectorMediaSettings");
        void AssertSegments(TabItem selected, TabItem[] tabs)
        {
            fixture.Layout();
            Assert.Equal(In(tabsRow).Left, In(tabs[0]).Left, 1);
            for (int index = 1; index < tabs.Length; index++)
            {
                Assert.Equal(tabs[0].Bounds.Width, tabs[index].Bounds.Width, 1);
                Assert.Equal(In(tabs[index - 1]).Right, In(tabs[index]).Left, 1);
            }
            Assert.InRange(In(settings).Left - In(tabs[^1]).Right, 0, 4);
            foreach (TabItem tab in tabs)
            {
                Rect segment = In(tab);
                Control header = Assert.IsAssignableFrom<Control>(tab.Header);
                Rect content = In(header);
                double centerX = content.Center.X;
                if (header is TextBlock label)
                {
                    var line = Assert.Single(label.TextLayout.TextLines);
                    centerX = content.Left + line.Start + line.Width / 2;
                }
                Assert.InRange(Math.Abs(segment.Center.X - centerX), 0, 0.75);
                Assert.InRange(Math.Abs(segment.Center.Y - content.Center.Y), 0, 0.75);

                Border border = Assert.Single(tab.GetVisualDescendants().OfType<Border>(), part => part.Name == "PART_RootBorder");
                Assert.Equal(segment, In(border));
                Assert.Equal(new Thickness(0, 0, 0, 2), border.BorderThickness);
                Assert.Equal(tab == selected, tab.IsSelected);
                if (tab == selected)
                    Assert.Equal(window.FindResource(window.ActualThemeVariant, "Workspace.Accent"), border.BorderBrush);
            }
        }
        AssertSegments(posts, [info, posts, media]);
        problemLabel.Text = Texts.T("detail.infoProblems");
        problemCount.Text = "9";
        problems.IsVisible = true;
        AssertSegments(posts, [info, problems, posts, media]);
        Assert.InRange(Math.Abs(In(problemLabel).Center.Y - In(problemCount).Center.Y), 0, 1);
        Assert.True(In(problemLabel).Right < In(problemCount).Left);
        Assert.True(In(problemCount).Right < In(problems).Right);
        problems.IsVisible = false;
        AssertSegments(posts, [info, posts, media]);

        // Replies is gone; the Media count is a button that opens its tab, the plain tiles are not.
        fixture.SelectInspectorTab("InspectorInfoTab");
        Assert.Null(window.FindControl<Control>("InspectorInfoReplies"));
        Button mediaTile = fixture.Find<Button>("InspectorInfoMediaTile");
        Assert.Equal(Texts.Count("media.count.media", 96), MetricText(fixture.Find<TextBlock>("InspectorInfoMedia")));
        Assert.True(mediaTile.IsEffectivelyVisible);
        Assert.True(mediaTile.Focusable);
        Assert.Equal(Texts.T("detail.infoShowMedia"), ToolTip.GetTip(mediaTile));
        Assert.Equal(Texts.T("detail.infoShowMedia") + " · " + Texts.Count("media.count.media", 96),
            AutomationProperties.GetName(mediaTile));
        Assert.NotNull(mediaTile.Cursor);
        AssertInspectorJumpFocus(window, mediaTile);
        Press(window, Key.Enter, PhysicalKey.Enter);
        AssertSegments(media, [info, posts, media]);
        Assert.Same(media, fixture.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
        Assert.True(fixture.Find<Control>("InspectorMediaBody").IsEffectivelyVisible);
        Assert.False(fixture.Find<Control>("InspectorInfoBody").IsEffectivelyVisible);

        // The opening excerpt has its own action and accessible name.
        Button open = fixture.Find<Button>("InspectorInfoOpenPost");
        Assert.False(open.IsAttachedToVisualTree() && open.IsEffectivelyVisible);
        Assert.DoesNotContain("link", open.Classes);
        Assert.Contains("subtle", open.Classes);
        Assert.NotNull(open.ContentTemplate);
        Assert.Equal(MeowChan.Desktop.Commands.CommandCatalog.Get("thread.read").Icon, IconButtons.KeyOf(open));
        Assert.Equal(Texts.T("detail.infoReadOpeningPost"), open.Content);
        Assert.Equal(Texts.T("detail.infoReadOpeningPost"), AutomationProperties.GetName(open));
        Assert.Equal(Texts.T("detail.infoReadOpeningPost"), ToolTip.GetTip(open));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(320, ThreadPreviewPlacement.Right)]
    [InlineData(540, ThreadPreviewPlacement.Right)]
    [InlineData(1200, ThreadPreviewPlacement.Right)]
    [InlineData(320, ThreadPreviewPlacement.Bottom)]
    [InlineData(540, ThreadPreviewPlacement.Bottom)]
    [InlineData(1200, ThreadPreviewPlacement.Bottom)]
    public void DetailTabPositionsStayStableAcrossInfoPostsAndMedia(int width, ThreadPreviewPlacement placement) => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        await window.SessionHost.SaveViewPreferencesAsync(config =>
        {
            config.ThreadPreviewPlacement = placement;
            config.DownloadsDetailsDockSize = DetailsDockSize.Large;
        });
        window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
        DesktopThreadEntry failed = Thread(2);
        fixture.ShowThreads([Thread(1), failed with
        {
            Snapshot = failed.Snapshot with { LastCheckFailure = new(FailureKind.Network, "Fixture failure") }
        }]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Border dock = fixture.Find<Border>("WorkspaceInspector");
        Grid workspace = fixture.Find<Grid>("WorkspaceContentGrid");
        bool bottom = placement == ThreadPreviewPlacement.Bottom;
        Assert.Same(workspace, dock.GetVisualParent());
        Assert.Equal(bottom ? 2 : 0, Grid.GetRow(dock));
        if (bottom) dock.MaxWidth = width;
        else workspace.ColumnDefinitions[2].Width = new GridLength(width);
        fixture.Layout();
        Assert.InRange(dock.Bounds.Width, width - 1, width + 1);

        Grid row = fixture.Find<Grid>("InspectorTabsLayout");
        Assert.Equal(new[] { "InspectorPreviewTabs", "InspectorTabStatistics", "InspectorTabProblemActions", "InspectorMediaSettings" },
            row.Children.Select(child => child.Name));
        Assert.DoesNotContain(row.GetVisualDescendants().OfType<Control>(), child => child.Name == "InspectorMediaLayoutToggle");
        TabItem info = fixture.Find<TabItem>("InspectorInfoTab");
        TabItem posts = fixture.Find<TabItem>("InspectorPostTab");
        TabItem media = fixture.Find<TabItem>("InspectorMediaTab");
        TabItem problems = fixture.Find<TabItem>("InspectorProblemsTab");
        Control settings = fixture.Find<Control>("InspectorMediaSettings");
        Rect InDock(Control control) => new(control.TranslatePoint(default, dock)!.Value, control.Bounds.Size);

        foreach (bool withProblems in new[] { false, true })
        {
            fixture.Select(withProblems ? 2 : 1);
            fixture.SelectInspectorTab("InspectorInfoTab");
            ContextGestures.CommitRender(fixture.Window);
            Assert.Equal(withProblems, problems.IsEffectivelyVisible);
            Control[] controls = withProblems ? [info, problems, posts, media, settings] : [info, posts, media, settings];
            Rect[] initial = controls.Select(InDock).ToArray();
            foreach (string tab in new[] { "InspectorPostTab", "InspectorMediaTab", "InspectorInfoTab" })
            {
                fixture.SelectInspectorTab(tab);
                ContextGestures.CommitRender(fixture.Window);
                for (int index = 0; index < controls.Length; index++)
                {
                    Rect actual = InDock(controls[index]);
                    Assert.InRange(Math.Abs(actual.X - initial[index].X), 0, 1);
                    Assert.InRange(Math.Abs(actual.Y - initial[index].Y), 0, 1);
                    Assert.InRange(Math.Abs(actual.Width - initial[index].Width), 0, 1);
                }
            }
        }
    });

    [Theory]
    [InlineData(320, ThreadPreviewPlacement.Right)]
    [InlineData(540, ThreadPreviewPlacement.Right)]
    [InlineData(1200, ThreadPreviewPlacement.Right)]
    [InlineData(320, ThreadPreviewPlacement.Bottom)]
    [InlineData(540, ThreadPreviewPlacement.Bottom)]
    [InlineData(1200, ThreadPreviewPlacement.Bottom)]
    public void DetailsSourceAndStatusStayTogetherAsTheTitleTrims(int width, ThreadPreviewPlacement placement) => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        window.SessionHost.Config.ThreadPreviewPlacement = placement;
        window.PlatformImpl!.Resize(new Size(1920, 1080), WindowResizeReason.User);
        DesktopThreadEntry thread = Thread(2578256, "https://downloads.invalid/hc/thread/2578256");
        thread = thread with { Snapshot = thread.Snapshot with
        {
            Id = new("offline", "hc", "2578256"), Title = "A",
            Work = new ThreadWorkSnapshot(thread.Snapshot.Url, WorkIntent.Watching, ThreadSourceStateValue.Active, null, false, [])
        } };
        fixture.ShowThreads([thread]);
        fixture.Select(thread.WatchId);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Grid layout = fixture.Find<Grid>("InspectorLayout");
        Border dock = fixture.Find<Border>("WorkspaceInspector");
        double dockWidth = width + dock.Bounds.Width - layout.Bounds.Width;
        bool bottom = placement == ThreadPreviewPlacement.Bottom;
        if (bottom) dock.MaxWidth = dockWidth;
        else fixture.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2].Width = new GridLength(dockWidth);
        fixture.Layout();
        fixture.Layout();
        Assert.Equal(width, layout.Bounds.Width, 0);

        var title = fixture.Find<InlineLinkText>("InspectorThreadTitleLink");
        var source = fixture.Find<InlineLinkRow>("InspectorOriginLinks");
        var status = fixture.Find<ThreadStatus>("InspectorThreadStatus").LabelControl;
        Control favorite = fixture.Find<Control>("InspectorThreadFavorite");
        Button badge = fixture.Find<ThreadStatus>("InspectorThreadStatus").MenuButton;
        bool singleLine = bottom && width >= DetailsDockRules.SingleLineHeadWidth;
        Control anchor = fixture.Find<Control>(singleLine ? "InspectorActionRow" : "InspectorHeaderButtons");
        Rect In(Control control) => new(control.TranslatePoint(default, layout)!.Value, control.Bounds.Size);

        AssertHeader(trimmed: false);
        double shortStatusWidth = In(badge).Width;
        string longTitle = string.Join(" ", Enumerable.Repeat("Long thread title", 20));
        fixture.ShowThreads([thread with { Snapshot = thread.Snapshot with { Title = longTitle } }]);
        Assert.Equal(longTitle, title.Text);
        AssertHeader(trimmed: true);
        Assert.Equal(shortStatusWidth, In(badge).Width, 0);
        return Task.CompletedTask;

        void AssertHeader(bool trimmed)
        {
            Assert.All(new[] { favorite, title, source, badge, anchor }, control =>
            {
                Assert.True(control.IsEffectivelyVisible, control.Name);
                Assert.True(control.Bounds.Width > 0, control.Name);
            });
            if (singleLine)
            {
                Assert.Equal(DockStageMetrics.HeaderHeight, fixture.Find<Grid>("InspectorTitleRow").Bounds.Height);
                Assert.True(In(badge).Right <= In(anchor).Left);
            }
            else
            {
                Assert.True(In(favorite).Top >= 0);
                Assert.InRange(Math.Abs(In(badge).Center.Y - In(anchor).Center.Y), 0, 3);
                Assert.True(In(badge).Right <= In(fixture.Find<Button>("InspectorCloseButton")).Left);
            }
            Assert.True(In(favorite).Right <= In(title).Left);
            Assert.InRange(Math.Abs(In(favorite).Center.Y - In(title).Center.Y), 0, 2);
            Assert.InRange(Math.Abs(In(title).Center.Y - In(source).Center.Y), 0, 2);
            Assert.InRange(In(badge).Left - In(source).Right, 3, 10);
            Assert.True(badge.Bounds.Height >= 28);
            Assert.Equal(new[] { "/hc/", "#2578256" }, OriginWords(source));
            Assert.Equal(Texts.T("reader.status.watching"), status.Text);
            Assert.Equal(trimmed, Assert.Single(title.TextLayout.TextLines).HasCollapsed);
            Assert.Equal(width == 1200, status.IsEffectivelyVisible);
            if (!status.IsEffectivelyVisible)
                Assert.Contains(Texts.T("reader.status.watching"), Assert.IsType<string>(ToolTip.GetTip(badge)));
            else
                Assert.False(Assert.Single(status.TextLayout.TextLines).HasCollapsed);
        }
    });

    [Theory]
    [InlineData(320, "en")]
    [InlineData(560, "en")]
    [InlineData(880, "en")]
    [InlineData(320, "de")]
    [InlineData(560, "de")]
    [InlineData(880, "de")]
    public void DetailsTitleTrimsWithoutClippingTheSourceStatusOrCloseButton(int width, string language) => Run(fixture =>
    {
        MainWindow window = fixture.Window;
        window.PlatformImpl!.Resize(new Size(1820, 980), WindowResizeReason.User);
        window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        string directory = Path.Combine(window.SessionHost.ProfileDirectory, "fixture-media");
        DesktopThreadEntry thread = Thread(22487243, directory: directory);
        MediaWork[] saved = Enumerable.Range(1, 151).Select(index => new MediaWork
        {
            ResourceUrl = thread.Snapshot.Url, Generation = 1, MediaIdentifier = $"image-{index}",
            DestinationPath = Path.Combine(directory, $"image-{index}.png"),
            DownloadUrl = $"https://downloads.invalid/image-{index}.png", TargetVolume = "fixture:known", Status = MediaWorkStatus.Succeeded
        }).ToArray();
        string fullTitle = string.Join(" ", Enumerable.Repeat("Long thread title", 16));
        fixture.ShowThreads([thread with { Snapshot = thread.Snapshot with
        {
            Title = fullTitle, KnownMedia = saved.Length, CompletedMedia = saved.Length,
            Work = new ThreadWorkSnapshot(thread.Snapshot.Url, WorkIntent.Watching, ThreadSourceStateValue.Active, null, false, saved)
        } }]);
        fixture.Select(thread.WatchId);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Grid layout = fixture.Find<Grid>("InspectorLayout");
        Border inspector = fixture.Find<Border>("WorkspaceInspector");
        Grid host = fixture.Find<Grid>("WorkspaceContentGrid");
        host.ColumnDefinitions[2].Width = new GridLength(width + inspector.Bounds.Width - layout.Bounds.Width);
        ContextGestures.Settle(window);
        Assert.Equal(width, layout.Bounds.Width, 0);

        InlineLinkText title = fixture.Find<InlineLinkText>("InspectorThreadTitleLink");
        InlineLinkRow source = fixture.Find<InlineLinkRow>("InspectorOriginLinks");
        ThreadStatus statusControl = fixture.Find<ThreadStatus>("InspectorThreadStatus");
        Button statusButton = statusControl.MenuButton;
        TextBlock status = statusControl.LabelControl;
        Button close = fixture.Find<Button>("InspectorCloseButton");
        Control actions = fixture.Find<Control>("InspectorActionRow");
        TextBlock progress = fixture.Find<TextBlock>("InspectorCondensedStatistics");
        Rect In(Control control) => new(control.TranslatePoint(default, layout)!.Value, control.Bounds.Size);

        Assert.Equal(fullTitle, title.Text);
        Assert.StartsWith(fullTitle, Assert.IsType<string>(ToolTip.GetTip(title)));
        Assert.True(Assert.Single(title.TextLayout.TextLines).HasCollapsed);
        Assert.Equal(new[] { "/a/", "#22487243" }, OriginWords(source));
        Assert.Equal("Offline fixture · /a/ · #22487243", ToolTip.GetTip(source));
        Assert.Equal(Texts.T("reader.status.watching"), status.Text);
        bool showStatusLabel = width == 880;
        Assert.Equal(showStatusLabel, status.IsEffectivelyVisible);
        string savedCount = Texts.Number(saved.Length);
        string savedTip = Texts.Count("reader.status.saved", saved.Length, savedCount, savedCount);
        Assert.Equal(showStatusLabel ? savedTip : Texts.T("reader.status.watching") + " · " + savedTip,
            ToolTip.GetTip(statusButton));
        if (showStatusLabel) Assert.False(Assert.Single(status.TextLayout.TextLines).HasCollapsed);
        Assert.True(statusButton.Bounds.Height >= 28);
        Assert.True(statusButton.Bounds.Width > 0);
        Assert.All(new Control[] { title, statusButton, close }, control =>
        {
            Assert.True(control.IsEffectivelyVisible, control.Name);
            Assert.True(control.Bounds.Width > 0);
            Assert.True(new Rect(layout.Bounds.Size).Inflate(0.5).Contains(In(control)));
        });
        Assert.True(source.IsEffectivelyVisible);
        Assert.All(OriginLinks(source), link => Assert.False(link.IsTrimmed,
            $"Link {link.Text} in {link.Bounds}, origin {source.Bounds}, title {title.Bounds}, status {statusControl.Bounds}"));
        Assert.True(source.Bounds.Width > 0);
        Assert.InRange(Math.Abs(In(source).Center.Y - In(statusButton).Center.Y), 0, 2);
        Control favorite = fixture.Find<Control>("InspectorThreadFavorite");
        Assert.True(favorite.IsEffectivelyVisible);
        Assert.True(In(favorite).Right <= In(title).Left);
        Assert.True(In(favorite).Top >= 0);
        Assert.InRange(Math.Abs(In(favorite).Center.Y - In(title).Center.Y), 0, 2);
        Assert.InRange(Math.Abs(In(title).Center.Y - In(source).Center.Y), 0, 2);
        Assert.True(In(source).Right <= In(statusButton).Left);
        Assert.True(In(statusButton).Right <= In(close).Left);
        Assert.True(In(close).Right <= width);
        Assert.True(progress.IsEffectivelyVisible);
        Assert.StartsWith("151/151", progress.Text);
        Assert.True(In(actions).Top >= In(close).Bottom);
        Assert.InRange(Math.Abs(In(actions).Center.Y - In(progress).Center.Y), 0, 2);
        Assert.True(In(actions).Right <= In(progress).Left && In(progress).Right <= width);

        List<VisualClipGuard.Finding> findings = [];
        VisualClipGuard.Inspect(window, finding =>
        {
            if (finding.Path.Contains("/InspectorHeader/", StringComparison.Ordinal)) findings.Add(finding);
        });
        Assert.Empty(findings);
        return Task.CompletedTask;
    }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), language: language);

    [Theory]
    [InlineData(360, "en", 2487, 2518)]
    [InlineData(520, "en", 2487, 2518)]
    [InlineData(800, "en", 2487, 2518)]
    [InlineData(360, "de", 2487, 2518)]
    [InlineData(520, "de", 2487, 2518)]
    [InlineData(800, "de", 2487, 2518)]
    [InlineData(360, "ru", 2487, 2518)]
    [InlineData(520, "ru", 2487, 2518)]
    [InlineData(800, "ru", 2487, 2518)]
    [InlineData(360, "en", 123456, 130000)]
    [InlineData(360, "en", 1234567, 2000000)]
    [InlineData(360, "en", 12345678, 123456789)]
    public void DetailsProgressFitsBesideActionsWithoutAProblemsPill(int width, string language, int saved, int total) => Run(fixture =>
    {
        MainWindow window = fixture.Window;
        window.PlatformImpl!.Resize(new Size(1820, 980), WindowResizeReason.User);
        window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        string directory = Path.Combine(window.SessionHost.ProfileDirectory, "fixture-media");
        DesktopThreadEntry thread = Thread(22487243, directory: directory);
        ThreadSnapshot snapshot = thread.Snapshot with
        {
            Id = new("offline", string.Concat(Enumerable.Repeat("wide-board-label", 16)), "22487243"),
            Title = string.Join(" ", Enumerable.Repeat("Long thread title", 16))
        };
        ShowProgress(saved);
        fixture.Select(thread.WatchId);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Grid layout = fixture.Find<Grid>("InspectorLayout");
        Border inspector = fixture.Find<Border>("WorkspaceInspector");
        Grid host = fixture.Find<Grid>("WorkspaceContentGrid");
        host.ColumnDefinitions[2].Width = new GridLength(width + inspector.Bounds.Width - layout.Bounds.Width);
        fixture.Layout();
        Assert.Equal(width, layout.Bounds.Width, 0);

        Grid header = fixture.Find<Grid>("InspectorSelectionHeader");
        TextBlock progress = fixture.Find<TextBlock>("InspectorCondensedStatistics");
        ActionLabelRow actions = fixture.Find<ActionLabelRow>("InspectorActionRow");
        ThreadStatus statusControl = fixture.Find<ThreadStatus>("InspectorThreadStatus");
        Button statusButton = statusControl.MenuButton;
        TextBlock status = statusControl.LabelControl;
        TabItem problems = fixture.Find<TabItem>("InspectorProblemsTab");
        Rect In(Control control) => new(control.TranslatePoint(default, header)!.Value, control.Bounds.Size);

        Assert.Null(window.FindControl<Control>("InspectorProblemsChip"));
        Assert.True(problems.IsEffectivelyVisible);
        Assert.Equal("31", fixture.Find<TextBlock>("InspectorProblemsTabCount").Text);
        Assert.Equal(Texts.T("detail.problemsTab", 31), AutomationProperties.GetName(problems));
        TabItem mediaTab = fixture.Find<TabItem>("InspectorMediaTab");
        TextBlock mediaLabel = fixture.Find<TextBlock>("InspectorMediaTabLabel");
        string mediaCount = Texts.T("detail.mediaCount", saved.ToString("N0", Texts.Culture));
        double labelWidth = mediaTab.Bounds.Width - mediaTab.Padding.Left - mediaTab.Padding.Right;
        Assert.Equal(Math.Ceiling(NaturalWidth(mediaLabel, mediaCount)) <= labelWidth
            ? mediaCount : Texts.T("detail.mediaTab"), mediaLabel.Text);
        Assert.Equal(mediaCount, AutomationProperties.GetName(mediaTab));
        Assert.Equal(mediaCount, ToolTip.GetTip(mediaTab));
        foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            window.RequestedThemeVariant = variant;
            fixture.Layout();
            Assert.Equal(variant, window.ActualThemeVariant);
            Assert.Equal(window.FindResource(variant, "Workspace.Muted"), progress.Foreground);
            AssertProgress(saved);
            Assert.True(new Rect(header.Bounds.Size).Inflate(0.5).Contains(In(progress)), In(progress).ToString());
            Assert.InRange(header.Bounds.Width - In(progress).Right, 0, 1);
            Assert.True(fixture.Find<Button>("InspectorMoreActions").IsEffectivelyVisible);
            Assert.All(actions.Children.Where(action => action.IsEffectivelyVisible), action =>
            {
                Assert.True(action.Bounds.Width <= action.DesiredSize.Width + 0.5, action.Name);
                Assert.True(In(actions).Inflate(0.5).Contains(In(action)), action.Name);
                Assert.True(In(action).Right <= In(progress).Left, action.Name);
            });

            Assert.True(statusButton.IsEffectivelyVisible);
            if (total == 2518)
            {
                string fullLabel = Texts.Count("reader.status.failed", 31);
                Assert.Equal(width == 360 ? Texts.Number(31) : fullLabel, status.Text);
                Assert.Contains(fullLabel, AutomationProperties.GetName(statusButton));
            }
            Assert.False(Assert.Single(status.TextLayout.TextLines).HasCollapsed);
            Assert.True(statusButton.Bounds.Width > NaturalWidth(status));
            Assert.True(statusButton.Bounds.Height >= 28);
            Control favorite = fixture.Find<Control>("InspectorThreadFavorite");
            var title = fixture.Find<InlineLinkText>("InspectorThreadTitleLink");
            var source = fixture.Find<InlineLinkRow>("InspectorOriginLinks");
            Assert.True(favorite.IsEffectivelyVisible);
            Assert.True(source.IsEffectivelyVisible);
            Assert.True(Assert.Single(title.TextLayout.TextLines).HasCollapsed);
            Assert.NotEmpty(OriginLinks(source));
            Assert.All(OriginLinks(source), link => Assert.True(link.Bounds.Right <= source.Bounds.Width + 0.5));
            Assert.True(In(statusButton).Right <= In(fixture.Find<Control>("InspectorHeaderButtons")).Left + 1);
            Assert.True(In(source).Bottom <= In(actions).Top);
            Assert.True(In(favorite).Right <= In(title).Left && In(source).Right <= In(statusButton).Left);
            Assert.InRange(Math.Abs(In(favorite).Center.Y - In(title).Center.Y), 0, 2);
            Assert.InRange(Math.Abs(In(title).Center.Y - In(source).Center.Y), 0, 2);
        }

        if (total == 2518)
        {
            var before = actions.Children.Where(action => action.IsEffectivelyVisible).Select(action => (action.Name, In(action).X)).ToArray();
            ShowProgress(saved + 1);
            AssertProgress(saved + 1);
            Assert.Equal(before, actions.Children.Where(action => action.IsEffectivelyVisible).Select(action => (action.Name, In(action).X)));
        }
        return Task.CompletedTask;

        void ShowProgress(int savedMedia)
        {
            ThreadSnapshot current = snapshot with { KnownMedia = total, CompletedMedia = savedMedia };
            if (total == 2518)
            {
                MediaWork[] media = Enumerable.Range(0, total).Select(index => new MediaWork
                {
                    ResourceUrl = snapshot.Url, Generation = 1, MediaIdentifier = $"image-{index}",
                    DestinationPath = Path.Combine(directory, $"image-{index}.png"),
                    DownloadUrl = $"https://downloads.invalid/image-{index}.png", TargetVolume = "fixture:known",
                    Status = index < savedMedia ? MediaWorkStatus.Succeeded : MediaWorkStatus.NeedsIntervention,
                    FailureReason = index < savedMedia ? null : MediaWorkFailureReason.ResponseEnded
                }).ToArray();
                current = current with { Work = new(snapshot.Url, WorkIntent.Watching, ThreadSourceStateValue.Active, null, false, media) };
            }
            else
            {
                current = current with
                {
                    Activity = ThreadActivity.Error,
                    MediaFailures = Enumerable.Range(0, 31).ToDictionary(index => $"image-{index}",
                        _ => new FailureInfo(FailureKind.Network, "Fixture download failed"))
                };
            }
            fixture.ShowThreads([thread with { Snapshot = current }]);
        }

        void AssertProgress(int savedMedia)
        {
            string savedText = savedMedia.ToString("N0", Texts.Culture), totalText = total.ToString("N0", Texts.Culture);
            string ratio = savedText + "/" + totalText;
            string full = Texts.T("detail.statistics", savedText, totalText, (total - savedMedia).ToString("N0", Texts.Culture), "0", "0");
            string[] phrases = full.Split(" · ");
            Assert.True(progress.IsEffectivelyVisible);
            Assert.Equal(TextWrapping.NoWrap, progress.TextWrapping);
            Assert.Contains(progress.FontFeatures!, feature => feature.Tag == "tnum");
            Assert.Contains(ratio, Assert.IsType<string>(ToolTip.GetTip(progress)));
            Assert.False(Assert.Single(progress.TextLayout.TextLines).HasCollapsed);
            double lineHeight = Assert.IsType<double>(window.FindResource(window.ActualThemeVariant, "Workspace.LineHeight.Small"));
            Assert.InRange(progress.Bounds.Height, 1, lineHeight + 1);
            Assert.True(NaturalWidth(progress) <= progress.Bounds.Width + 0.5, progress.Bounds.ToString());
            if (width < 800) Assert.Equal(ratio, progress.Text);
            else if (language == "en") Assert.Equal(full, progress.Text);
            else Assert.Contains(progress.Text, new[] { string.Join(" · ", phrases.Take(2)), full });
        }

        static double NaturalWidth(TextBlock block, string? text = null) => new FormattedText(text ?? block.Text!, Texts.Culture, block.FlowDirection,
            new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch), block.FontSize, Brushes.Transparent).Width;
    }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), language: language);

    [Fact]
    public void LongInfoScrollsBelowTheTabs() => RunWithGrid(fixture =>
    {
        fixture.Window.PlatformImpl!.Resize(new Size(1240, 840), WindowResizeReason.User);
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorInfoTab");
        ScrollViewer info = fixture.Find<ScrollViewer>("InspectorInfoBody");
        Assert.Equal(ScrollBarVisibility.Auto, info.VerticalScrollBarVisibility);
        Assert.True(info.AllowAutoHide);
        double viewportWidth = info.Viewport.Width;
        fixture.Find<StackPanel>("InspectorInfoContent").MinHeight = 1200;
        fixture.Layout();

        Grid slot = fixture.Find<Grid>("InspectorPreviewSlot");
        Assert.True(info.Extent.Height > info.Viewport.Height);
        ScrollBar scrollbar = Assert.Single(info.GetVisualDescendants().OfType<ScrollBar>(),
            bar => bar.Orientation == Orientation.Vertical && bar.IsEffectivelyVisible);
        Assert.True(scrollbar.Bounds.Width > 0);
        Assert.InRange(viewportWidth - info.Viewport.Width, 0, scrollbar.Bounds.Width);
        Assert.Equal(slot.Bounds.Height, info.Bounds.Height, 1);
        info.Offset = new Vector(0, 100);
        Assert.Equal(100, info.Offset.Y);
        var title = fixture.Find<InlineLinkText>("InspectorThreadTitleLink");
        Assert.Equal(1, title.MaxLines);
        Assert.Equal(TextWrapping.NoWrap, title.TextWrapping);
        Assert.Equal(TextTrimming.CharacterEllipsis, title.TextTrimming);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(MediaManifestStatus.Available, 0, "0 KiB")]
    [InlineData(MediaManifestStatus.Missing, 0, null)]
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
            fixture.ShowThreads([entry with { Snapshot = entry.Snapshot with
            {
                CompletedMedia = saved, Activity = ThreadActivity.NoMedia, Content = new(true, DateTimeOffset.UtcNow, null, null, 0)
            } }]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.SelectInspectorTab("InspectorInfoTab");
            TextBlock posts = fixture.Find<TextBlock>("InspectorInfoPosts");
            await BooruTestSupport.WaitAsync(() =>
            {
                fixture.Layout();
                return MetricText(posts) == Texts.Count("archive.reader.header.posts", 0);
            }, "the archive facts and manifest result");
            Assert.Equal(Texts.Count("media.count.media", 0), MetricText(fixture.Find<TextBlock>("InspectorInfoMedia")));
            TextBlock storage = fixture.Find<TextBlock>("InspectorInfoStorage");
            Assert.Equal(expected, storage.Text);
            Assert.Equal(expected != null, storage.IsEffectivelyVisible);
            Assert.True(fixture.Find<Border>("InspectorInfoSourceCard").IsEffectivelyVisible);

            // The Posts count opens the mini reader from the keyboard.
            Button postsTile = fixture.Find<Button>("InspectorInfoPostsTile");
            Assert.True(postsTile.IsEffectivelyVisible);
            Assert.Equal(Texts.T("detail.infoShowPosts"), ToolTip.GetTip(postsTile));
            AssertInspectorJumpFocus(fixture.Window, postsTile);
            Press(fixture.Window, Key.Enter, PhysicalKey.Enter);
            fixture.Layout();
            TabItem postsTab = fixture.Find<TabItem>("InspectorPostTab");
            Assert.Same(postsTab, fixture.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
            Assert.True(postsTab.IsFocused);
            Assert.True(fixture.Find<Control>("InspectorPostBody").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorInfoBody").IsEffectivelyVisible);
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
        fixture.SelectInspectorTab("InspectorInfoTab");
        try
        {
            CancellationToken oldToken = await oldRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(fixture.Find<TextBlock>("InspectorInfoLastCheck").IsEffectivelyVisible);
            Assert.Equal(Texts.Count("media.count.media", 35), MetricText(fixture.Find<TextBlock>("InspectorInfoMedia")));
            fixture.Select(2);
            await currentRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(oldToken.IsCancellationRequested);
            Assert.False(fixture.Find<TextBlock>("InspectorInfoLastCheckLabel").IsEffectivelyVisible);
            Assert.False(fixture.Find<TextBlock>("InspectorInfoStorage").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);
            Assert.Null(MetricText(fixture.Find<TextBlock>("InspectorInfoMedia")));
            Assert.False(fixture.Find<Button>("InspectorInfoMediaTile").IsEffectivelyVisible);
            Assert.False(fixture.Find<Button>("InspectorInfoPostsTile").IsEffectivelyVisible);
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
        fixture.SelectInspectorTab("InspectorInfoTab");
        fixture.Window.SessionHost.Config.AdaptiveRecheckEnabled = true;
        fixture.Window.SessionHost.Config.AdaptiveRecheckMinimumSeconds = 10;
        fixture.Window.SessionHost.Config.AdaptiveRecheckMaximumSeconds = 900;
        fixture.CallWindow("RefreshWorkspaceInspector");
        Texts.SetLanguage("de");
        fixture.Layout();
        Assert.Equal("Beobachtung", fixture.Find<TextBlock>("InspectorInfoWatchHeading").Text);
        Assert.Equal("Adaptiv · 10–900\u00A0s (sitzungsweit)", fixture.Find<TextBlock>("InspectorInfoInterval").Text);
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
    public void StorageConfirmationTakesPriorityOverSessionPauseAndSourceEnd() => RunWithGrid(fixture =>
    {
        DesktopThreadEntry healthy = Thread(1);
        healthy = healthy with { Snapshot = healthy.Snapshot with { NextCheckAtUtc = DateTimeOffset.UtcNow.AddMinutes(2) } };
        DesktopThreadEntry blocked = Thread(2, status: MediaWorkStatus.NeedsIntervention);
        blocked = blocked with { Snapshot = blocked.Snapshot with
        {
            SourceState = ThreadSourceState.NotFound,
            Work = blocked.Snapshot.Work! with { Source = ThreadSourceStateValue.NotFound }
        } };
        fixture.ShowThreads([healthy, blocked]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorInfoTab");
        Assert.False(fixture.Find<Control>("InspectorInfoNotice").IsEffectivelyVisible);

        fixture.SetSessionPaused(true);
        var notice = fixture.Find<TextBlock>("InspectorInfoNoticeText");
        Assert.Equal(Texts.T("detail.infoSessionPaused"), notice.Text);
        Assert.False(fixture.Find<TextBlock>("InspectorInfoNextCheck").IsEffectivelyVisible);
        fixture.Select(2);
        Assert.Equal(Texts.T("work.confirmLocationSummary", 1), notice.Text);
        Button confirm = fixture.Find<Button>("InspectorInfoNoticeAction");
        Assert.True(confirm.IsEffectivelyVisible && confirm.IsEffectivelyEnabled);
        Assert.Equal(Texts.T("work.confirmLocation"), AutomationProperties.GetName(confirm));
        Assert.True(fixture.Find<Control>("InspectorInfoNoticeProblems").IsEffectivelyVisible);
        Assert.Equal(Texts.T("detail.infoPaused"), fixture.Find<TextBlock>("InspectorInfoNextCheck").Text);
        return Task.CompletedTask;
    });

    [Fact]
    public void BoardInfoUsesItsOwnStatusAndRulesAndClearsThreadActions() => Run(async fixture =>
    {
        ResourceId boardId = new("4chan", "g");
        MediaRuleScope boardScope = MediaRuleScope.ForBoard(boardId.Source, boardId.Board);
        DesktopThreadEntry thread = Thread(1);
        RequestPolicyProgress request = new(RequestPolicyPhase.Sending, null, 1);
        DesktopBoardEntry board = new(2, new(boardId, "https://boards.4chan.org/g/", "Technology",
            fixture.Window.SessionHost.Config.DownloadPath, request, null), "4chan", "/g/");
        fixture.ShowRows([thread], [board]);
        fixture.Select(thread.WatchId);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorInfoTab");
        Button gallery = fixture.Find<Button>("InspectorInfoGallery");
        Assert.True(gallery.Focus());
        TabControl downloads = fixture.Find<TabControl>("DownloadsTabs");
        downloads.SelectedItem = fixture.Find<TabItem>("BoardsTab");
        fixture.Find<DataGrid>("BoardsDataGrid").SelectedItem = Assert.Single(fixture.Window.BoardsList);
        await BooruTestSupport.WaitAsync(() =>
        {
            fixture.Layout();
            return fixture.Find<TextBlock>("InspectorInfoBoardStatus").IsEffectivelyVisible;
        }, "the selected board in Info");

        Assert.False(gallery.IsEffectivelyVisible);
        Assert.False(fixture.Find<TextBlock>("InspectorInfoLastCheckLabel").IsEffectivelyVisible);
        Assert.False(fixture.Find<TextBlock>("InspectorInfoNextCheckLabel").IsEffectivelyVisible);
        Assert.False(fixture.Find<TextBlock>("InspectorInfoIntervalLabel").IsEffectivelyVisible);
        Assert.Equal(Texts.T("request.checking"), fixture.Find<TextBlock>("InspectorInfoBoardStatus").Text);
        Assert.Equal(".png", fixture.Find<TextBlock>("InspectorInfoRulesSummary").Text.Split(" · ")[0]);
        Assert.Equal(board.Snapshot.Url, fixture.Find<SelectableTextBlock>("InspectorUrl").Text);
        Assert.False(gallery.IsFocused);

        Button rules = fixture.Find<Button>("InspectorInfoRules");
        Assert.True(rules.Focus());
        Press(fixture.Window, Key.Space, PhysicalKey.Space);
        fixture.Layout();
        Assert.Equal(boardScope, Assert.IsType<RulesPage>(fixture.Find<ContentControl>("RulesPageHost").Content).ActiveScope);

        fixture.Find<Button>("DownloadsNavigationButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        downloads.SelectedItem = fixture.Find<TabItem>("ThreadsTab");
        fixture.Select(thread.WatchId);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorInfoTab");
        Assert.True(gallery.IsEffectivelyVisible);
        Assert.False(fixture.Find<TextBlock>("InspectorInfoBoardStatus").IsEffectivelyVisible);
        Assert.DoesNotContain(".png", fixture.Find<TextBlock>("InspectorInfoRulesSummary").Text!);
    }, preparePlatform: () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), seed: async profile =>
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        MediaRuleStore store = new(profile, lease);
        await store.LoadAsync();
        await store.SaveAsync([new MediaRule(MediaRuleScope.ForBoard("4chan", "g"),
            types: new(MediaTypeSelectionMode.Selected, ["png"]))], store.Current.Revision);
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
            fixture.SelectInspectorTab("InspectorInfoTab");

            TextBlock size = fixture.Find<TextBlock>("InspectorInfoStorage");
            await BooruTestSupport.WaitAsync(() =>
            {
                fixture.Layout();
                return size.Text == "2 MiB";
            }, "the stored media size in the Info tab");
            Assert.Equal(TimestampText.Detail(opened), fixture.Find<TextBlock>("InspectorInfoCreated").Text);
            Assert.Equal(TimestampText.Detail(latest), fixture.Find<TextBlock>("InspectorInfoLastPost").Text);
            Assert.Equal(Texts.Count("archive.reader.header.posts", 2), MetricText(fixture.Find<TextBlock>("InspectorInfoPosts")));
            Assert.Equal(Texts.Count("media.count.media", 1), MetricText(fixture.Find<TextBlock>("InspectorInfoMedia")));
            Assert.Null(fixture.Window.FindControl<Control>("InspectorInfoReplies"));
            Assert.Equal(3, fixture.Find<Panel>("InspectorThreadInfo").Children.Count(tile => tile.IsEffectivelyVisible));
            AssertMissing("InspectorInfoLastCheck");
            AssertMissing("InspectorInfoNextCheck");
            Assert.Equal("Opening post …", fixture.Find<SelectableTextBlock>("InspectorInfoExcerpt").Text);
            Expander opening = fixture.Find<Expander>("InspectorInfoOpening");
            Assert.True(opening.IsEffectivelyVisible);
            Assert.Equal(fixture.Find<Control>("InspectorInfoPane").Bounds.Height >= 220, opening.IsExpanded);
            Assert.Equal(opening.IsExpanded, fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);
            Assert.Empty(fixture.Find<ScrollViewer>("InspectorInfoBody").GetLogicalDescendants().OfType<InspectorMediaGrid>());
            int narrow = fixture.Window.SessionHost.Config.DownloadsInfoLayout.TwoColumnsWidth - 32;
            fixture.Window.PlatformImpl!.Resize(new Size(narrow, 600), WindowResizeReason.User);
            fixture.Layout();
            fixture.Layout();
            Border watchCard = fixture.Find<Border>("InspectorInfoWatchCard");
            Border sourceCard = fixture.Find<Border>("InspectorInfoSourceCard");
            Assert.True(watchCard.IsEffectivelyVisible && sourceCard.IsEffectivelyVisible);
            Assert.Equal(watchCard.Bounds.Left, sourceCard.Bounds.Left);
            Assert.Equal(watchCard.Bounds.Bottom + 8, sourceCard.Bounds.Top, 0);

            Assert.False(fixture.Find<Control>("InspectorPostBody").IsEffectivelyVisible);
            Assert.False(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);
            await AssertOpeningPostLink(fixture, thread);
            await AssertInfoActionFocusReturnsAsync(fixture);

            DateTimeOffset check = new(2025, 6, 12, 14, 23, 37, TimeSpan.Zero);
            var bothChecks = healthy with { Snapshot = healthy.Snapshot with
            {
                LastCheckAtUtc = check, NextCheckAtUtc = check.AddMinutes(2)
            } };
            fixture.ShowThreads([bothChecks, failed]);
            Assert.Equal(check.ToLocalTime().ToString("T", Texts.Culture), fixture.Find<TextBlock>("InspectorInfoLastCheck").Text);
            Assert.Equal(TimestampText.Detail(check.AddMinutes(2)), fixture.Find<TextBlock>("InspectorInfoNextCheck").Text);
            await BooruTestSupport.WaitAsync(() =>
            {
                fixture.Layout();
                return fixture.Find<Border>("InspectorInfoExcerptSection").IsEffectivelyVisible;
            }, "the opening excerpt after refreshing the Downloads snapshot");
            await AssertInfoWidthsAsync(fixture);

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
            Assert.False(fixture.Find<Button>("InspectorInfoOpenPost").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);
            Assert.True(fixture.Find<TextBlock>("InspectorInfoFiltered").IsEffectivelyVisible);

            fixture.Select(2);
            Assert.True(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);
            Assert.True(fixture.Find<Control>("InspectorInfoBody").IsEffectivelyVisible);
            Assert.False(fixture.Find<Control>("InspectorProblemsBody").IsEffectivelyVisible);
            Assert.True(fixture.Find<Control>("InspectorInfoNotice").IsEffectivelyVisible);
            Button problems = fixture.Find<Button>("InspectorInfoNoticeProblems");
            Assert.Equal(Texts.T("detail.problemsTab", 1), AutomationProperties.GetName(problems));
            Assert.True(problems.Focus());
            Press(fixture.Window, Key.Enter, PhysicalKey.Enter);
            fixture.Layout();
            Assert.True(fixture.Find<TabItem>("InspectorProblemsTab").IsFocused);
            Assert.True(fixture.Find<Control>("InspectorProblemsBody").IsEffectivelyVisible);
            fixture.SelectInspectorTab("InspectorInfoTab");
            AssertMissing("InspectorInfoCreated");
            AssertMissing("InspectorInfoLastCheck");
            AssertMissing("InspectorInfoNextCheck");
            Assert.NotEqual("2 MiB", size.Text);
            Assert.False(fixture.Find<Control>("InspectorInfoExcerptSection").IsEffectivelyVisible);
            Assert.True(fixture.Find<Border>("InspectorInfoSourceCard").IsEffectivelyVisible);
            Grid cards = fixture.Find<Grid>("InspectorInfoSections");
            Assert.Same(cards, watchCard.Parent);
            Assert.InRange(watchCard.Bounds.Right, 0, cards.Bounds.Width + 1);
            AssertTrimmedTabs(fixture);
            fixture.Select(1, 2);
            Assert.False(fixture.Find<Control>("InspectorThreadInfo").IsEffectivelyVisible);
            Assert.False(fixture.Find<TabItem>("InspectorProblemsTab").IsEffectivelyVisible);

            void AssertMissing(string name)
            {
                Assert.Null(fixture.Find<TextBlock>(name).Text);
                Assert.False(fixture.Find<TextBlock>(name).IsEffectivelyVisible);
                Control? label = fixture.Window.FindControl<Control>(name + "Label");
                if (label != null) Assert.False(label.IsEffectivelyVisible);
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

        Expander opening = fixture.Find<Expander>("InspectorInfoOpening");
        opening.IsExpanded = false;
        opening.IsExpanded = true;
        fixture.Layout();
        Assert.True(fixture.WindowField<Config>("_config").DownloadsOpeningPostChoice);
        SelectableTextBlock excerpt = fixture.Find<SelectableTextBlock>("InspectorInfoExcerpt");
        Assert.Equal(0, excerpt.MaxLines);
        Assert.Equal(TextTrimming.None, excerpt.TextTrimming);
        excerpt.SelectionStart = 0;
        excerpt.SelectionEnd = "Opening".Length;
        Assert.Equal("Opening", excerpt.SelectedText);
        Assert.False(page.IsLargeReader);

        Button link = fixture.Find<Button>("InspectorInfoOpenPost");
        Assert.Equal(Texts.T("detail.infoReadOpeningPost"), AutomationProperties.GetName(link));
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

    private static async Task AssertInfoActionFocusReturnsAsync(DownloadWindowFixture fixture)
    {
        MainWindow window = fixture.Window;
        Button gallery = fixture.Find<Button>("InspectorInfoGallery");
        Assert.True(gallery.Focus());
        Press(window, Key.Enter, PhysicalKey.Enter);
        ContentControl host = fixture.Find<ContentControl>("GalleryHost");
        await BooruTestSupport.WaitAsync(() => host.IsEffectivelyVisible && host.IsKeyboardFocusWithin, "the gallery from Info");
        Button galleryClose = Assert.Single(Assert.IsType<GalleryViewer>(host.Content).GetGalleryVisualDescendants()
            .OfType<Button>(), button => button.Name == "GalleryClose");
        galleryClose.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !host.IsEffectivelyVisible && gallery.IsFocused, "focus to return to the Info gallery button");

        Button export = fixture.Find<Button>("InspectorInfoExport");
        Assert.True(export.Focus());
        Press(window, Key.Enter, PhysicalKey.Enter);
        Button exportClose = window.ArchivePage.FindControl<Button>("ArchiveExportClose")!;
        await BooruTestSupport.WaitAsync(() => exportClose.IsEffectivelyVisible && exportClose.IsEffectivelyEnabled,
            "the export dialog from Info");
        exportClose.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Downloads && export.IsFocused,
            "focus to return to the Info export button");
    }

    [Fact]
    public void InfoDirectActionsReplaceTheirOverflowEntriesOnlyWhileVisibleAndRejectAStaleMenu() => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        (string Direct, string Menu, string Key)[] actions =
        [
            ("InspectorInfoGallery", "InspectorGallery", "detail.infoOpenGallery"),
            ("InspectorInfoArchive", "InspectorArchiveMenu", "downloads.completed.showInArchive"),
            ("InspectorInfoExport", "InspectorHtmlExport", "detail.infoExportHtml")
        ];

        foreach (string tab in new[] { "InspectorInfoTab", "InspectorPostTab", "InspectorMediaTab" })
        {
            fixture.SelectInspectorTab(tab);
            bool direct = tab == "InspectorInfoTab";
            MenuFlyout menu = fixture.OpenInspectorMenu();
            foreach (var (directName, menuName, key) in actions)
            {
                Button button = fixture.Find<Button>(directName);
                MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), candidate => candidate.Name == menuName);
                Assert.Equal(direct, button.IsEffectivelyVisible);
                Assert.Equal(!direct, item.IsEffectivelyVisible);
                Assert.True(button.IsEffectivelyEnabled);
                Assert.Equal(Texts.T(key), AutomationProperties.GetName(button));
            }
            menu.Hide();
        }

        MenuFlyout open = fixture.OpenInspectorMenu();
        MenuItem export = Assert.Single(open.Items.OfType<MenuItem>(), item => item.Name == "InspectorHtmlExport");
        Assert.True(export.IsEffectivelyVisible && export.IsEnabled);
        fixture.Select(2);
        Assert.False(open.IsOpen);
        export.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(MainWindow.WorkspacePage.Downloads, fixture.Window.SelectedPage);
        fixture.Select(1, 2);
        fixture.SelectInspectorTab("InspectorInfoTab");
        Assert.All(actions, action => Assert.False(fixture.Find<Button>(action.Direct).IsEffectivelyVisible));
        return Task.CompletedTask;
    });

    private static string? MetricText(TextBlock metric) => metric.Inlines is { Count: > 0 } runs
        ? string.Concat(runs.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text))
        : metric.Text;

    private static async Task AssertInfoWidthsAsync(DownloadWindowFixture fixture)
    {
        MainWindow window = fixture.Window;
        window.PlatformImpl!.Resize(new Size(1820, 980), WindowResizeReason.Application);
        Config config = fixture.WindowField<Config>("_config");
        Border inspector = fixture.Find<Border>("WorkspaceInspector");
        Grid layout = fixture.Find<Grid>("InspectorLayout");
        Grid rightHost = fixture.Find<Grid>("WorkspaceContentGrid");
        StackPanel infoContent = fixture.Find<StackPanel>("InspectorInfoContent");
        Panel metrics = fixture.Find<Panel>("InspectorThreadInfo");
        StackPanel actions = fixture.Find<StackPanel>("InspectorInfoActions");
        Border watch = fixture.Find<Border>("InspectorInfoWatchCard");
        Border source = fixture.Find<Border>("InspectorInfoSourceCard");
        Grid grid = fixture.Find<Grid>("InspectorInfoSections");
        Border quote = fixture.Find<Border>("InspectorInfoExcerptSection");
        Border metricsCard = fixture.Find<Border>("InspectorInfoLead");
        Control tabs = fixture.Find<Control>("InspectorPreviewHeader");
        Control settings = fixture.Find<Control>("InspectorMediaSettings");
        TabItem infoTab = fixture.Find<TabItem>("InspectorInfoTab");
        TabItem postsTab = fixture.Find<TabItem>("InspectorPostTab");
        TabItem mediaTab = fixture.Find<TabItem>("InspectorMediaTab");
        Point At(Control control) => control.TranslatePoint(default, layout)!.Value;

        fixture.Find<Expander>("InspectorInfoWatchFold").IsExpanded = true;
        fixture.Find<Expander>("InspectorInfoSourceFold").IsExpanded = true;
        foreach (bool bottom in new[] { false, true })
        {
            config.ThreadPreviewPlacement = bottom ? ThreadPreviewPlacement.Bottom : ThreadPreviewPlacement.Right;
            fixture.CallWindow("UpdateWorkspaceLayout");
            fixture.Layout();
            Assert.Same(rightHost, inspector.Parent);
            Assert.Equal(bottom ? 2 : 0, Grid.GetRow(inspector));
            double chrome = inspector.Bounds.Width - layout.Bounds.Width;
            // Exercise the current breakpoints from below. Only the bottom dock can exceed 1200 DIP.
            int maximum = bottom ? 1740 : (int)(Config.DownloadsInspectorDockWidthMaximum - chrome);
            int two = DownloadsInfoLayoutSettings.TwoColumnsWidthDefault;
            int wide = DownloadsInfoLayoutSettings.ThreeColumnsWidthDefault;
            foreach (int width in new[] { 324, two - 1, two, wide - 1, wide, maximum })
            {
                if (bottom) inspector.Width = width + chrome;
                else rightHost.ColumnDefinitions[2].Width = new GridLength(width + chrome);
                int columns = width >= two ? 2 : 1;
                // SizeChanged queues the card layout at Background. Wait through that
                // pass even when the previous and current widths both use one column.
                window.UpdateLayout();
                await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
                await BooruTestSupport.WaitAsync(() =>
                {
                    ContextGestures.Settle(window);
                    return grid.IsArrangeValid && actions.IsArrangeValid && grid.ColumnDefinitions.Count == columns
                        && (Math.Abs(layout.Bounds.Width - width) < 0.5);
                }, $"the arranged Info content at {width} DIP ({(bottom ? "bottom" : "right")} dock)");
                Assert.Equal(width, layout.Bounds.Width, 0);

                Assert.Equal(tabs.Margin.Left, At(tabs).X, 0);
                Assert.Equal(infoContent.Margin.Left, At(metricsCard).X, 0);
                Assert.Equal(At(tabs).X, At(infoTab).X, 0);
                Control opening = fixture.Find<Control>("InspectorInfoOpening");
                Assert.True(At(opening).Y + opening.Bounds.Height <= At(metricsCard).Y);
                if (quote.IsEffectivelyVisible)
                {
                    Assert.Equal(At(metricsCard).X, At(quote).X, 0);
                    Assert.True(quote.Bounds.Width >= metricsCard.Bounds.Width);
                    Assert.True(At(quote).Y + quote.Bounds.Height <= At(metricsCard).Y);
                    Control read = fixture.Find<Control>("InspectorInfoOpenPost");
                    Control file = fixture.Find<Control>("InspectorInfoOpeningFile");
                    if (file.IsEffectivelyVisible)
                        Assert.False(new Rect(At(read), read.Bounds.Size).Intersects(new Rect(At(file), file.Bounds.Size)));
                }
                Assert.Equal(At(infoTab).X + infoTab.Bounds.Width, At(postsTab).X, 0);
                Assert.True(At(mediaTab).X + mediaTab.Bounds.Width <= At(settings).X);
                Assert.Equal(columns, Grid.GetColumnSpan(metricsCard));
                Assert.Equal(1, Grid.GetRow(watch));
                Assert.Equal(columns == 2 ? 1 : 2, Grid.GetRow(source));
                Assert.Equal(columns - 1, Grid.GetColumn(source));
                if (columns == 2)
                {
                    Assert.InRange(At(source).X - At(watch).X - watch.Bounds.Width, 7, 9);
                    Assert.InRange(Math.Abs(At(watch).Y - At(source).Y), 0, 1);
                    Assert.InRange(Math.Abs(watch.Bounds.Height - source.Bounds.Height), 0, 1);
                }

                if (width < DownloadsInfoLayoutSettings.ThreeColumnsWidthDefault)
                {
                    Assert.Equal(At(metrics).X, At(actions).X, 0);
                    Assert.True(At(metrics).Y + metrics.Bounds.Height <= At(actions).Y);
                }
                else Assert.True(At(metrics).X + metrics.Bounds.Width <= At(actions).X);
                Assert.True(At(actions).Y + actions.Bounds.Height <= At(metricsCard).Y + metricsCard.Bounds.Height);
                Assert.All(actions.Children, button =>
                {
                    Assert.True(button.IsEffectivelyVisible);
                    Assert.InRange(Math.Abs(At(button).Y - At(actions.Children[0]).Y), 0, 1);
                    Assert.Equal(28, button.Bounds.Height, 1);
                    IconLabel face = Assert.Single(button.GetVisualDescendants().OfType<IconLabel>());
                    Assert.True(face.IconSlot.IsEffectivelyVisible && face.IconSlot.Bounds.Width > 0);
                    if (metricsCard.Bounds.Width <= 324)
                    {
                        Assert.False(face.ShowLabel);
                        Assert.Equal(28, button.Bounds.Width, 1);
                    }
                    else Assert.True(face.ShowLabel);
                    Assert.True(At(button).X + button.Bounds.Width <= At(actions).X + actions.Bounds.Width + 1);
                });

                Control[] counts = metrics.Children.Where(item => item.IsEffectivelyVisible).ToArray();
                Assert.Equal(3, counts.Length);
                Assert.IsType<Button>(counts[0]);
                Assert.IsType<Button>(counts[1]);
                Assert.IsType<TextBlock>(counts[2]);
                Assert.All(counts, count => Assert.True(At(count).X + count.Bounds.Width <= At(metrics).X + metrics.Bounds.Width + 1));
                // Equal segments: under the stacked head the tabs fill the row up to the settings button.
                Assert.Equal(infoTab.Bounds.Width, postsTab.Bounds.Width, 1);
                Assert.Equal(postsTab.Bounds.Width, mediaTab.Bounds.Width, 1);
                if (!bottom || width < DownloadsInfoLayoutSettings.HeaderWidthDefault) Assert.InRange(At(settings).X - At(mediaTab).X - mediaTab.Bounds.Width, 0, 4);
                else Assert.Equal(112, infoTab.Bounds.Width, 1);
                TextBlock label = fixture.Find<TextBlock>("InspectorInfoIntervalLabel");
                TextBlock value = fixture.Find<TextBlock>("InspectorInfoInterval");
                Assert.Contains(label, watch.GetVisualDescendants());
                Assert.Contains(fixture.Find<Control>("InspectorInfoLastCheck"), watch.GetVisualDescendants());
                Assert.Contains(fixture.Find<Control>("InspectorInfoNextCheck"), watch.GetVisualDescendants());
                Assert.Same(label, AutomationProperties.GetLabeledBy(value));
                Button settingsAction = fixture.Find<Button>("InspectorInfoWatchSettings");
                Button rules = fixture.Find<Button>("InspectorInfoRules");
                Assert.InRange(Math.Abs(At(settingsAction).Y - At(rules).Y), 0, 1);
                Assert.True(At(settingsAction).Y >= At(value).Y + value.Bounds.Height);
                Assert.True(At(settingsAction).Y + settingsAction.Bounds.Height <= At(watch).Y + watch.Bounds.Height);
            }
        }
    }

    private static void AssertTrimmedTabs(DownloadWindowFixture fixture)
    {
        MainWindow window = fixture.Window;
        Border inspector = fixture.Find<Border>("WorkspaceInspector");
        Grid layout = fixture.Find<Grid>("InspectorLayout");
        TabItem infoTab = fixture.Find<TabItem>("InspectorInfoTab");
        TabItem problems = fixture.Find<TabItem>("InspectorProblemsTab");
        Control settings = fixture.Find<Control>("InspectorMediaSettings");
        Point At(Control control) => control.TranslatePoint(default, layout)!.Value;
        inspector.Width = 320 + inspector.Bounds.Width - layout.Bounds.Width;
        var infoLabel = fixture.Find<TrimTipTextBlock>("InspectorInfoTabLabel");
        var problemsLabel = fixture.Find<TrimTipTextBlock>("InspectorProblemsTabLabel");
        infoLabel.Text = "Información detallada sobre este hilo";
        problemsLabel.Text = "Problemas de descarga";
        fixture.Layout();
        Assert.Equal(At(infoTab).Y, At(problems).Y, 0);
        Assert.Equal(At(infoTab).X + infoTab.Bounds.Width, At(problems).X, 0);
        Assert.Equal(infoTab.Bounds.Width, problems.Bounds.Width, 0);
        Assert.True(At(problems).X + problems.Bounds.Width <= At(settings).X);
        Assert.True(infoLabel.IsTrimmed);
        Assert.True(problemsLabel.IsTrimmed);
        Assert.Equal(infoLabel.Text, ToolTip.GetTip(infoLabel));
        Assert.Equal(problemsLabel.Text, ToolTip.GetTip(problemsLabel));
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
