using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SourcesTests
{
    [Fact]
    public void FailureAndCooldownBelongToTheWatchWithoutInventingProviderOnlineStatus()
    {
        Texts.Initialize(); Texts.SetLanguage("en");
        DesktopThreadEntry thread = new DesktopThreadEntry(42, new ThreadSnapshot(new ResourceId("4chan", "g", "123"),
            "https://boards.4chan.org/g/thread/123", "Thread", "/media/123", ThreadActivity.Error, ThreadSourceState.NotFound,
            new RequestPolicyProgress(RequestPolicyPhase.Cooldown, TimeSpan.FromSeconds(25), 2), 3, 0,
            new Dictionary<string, FailureInfo> { ["image"] = new FailureInfo(FailureKind.Storage, "Disk full") },
            new FailureInfo(FailureKind.Http, "Thread missing", HttpStatusCode.NotFound), new DownloadCounts(2, 1)), "4chan", "g");
        DesktopSessionView view = new DesktopSessionView([thread], [], [], DesktopSessionState.Ready, null);
        IReadOnlyList<SourceRow> rows = SourcesSnapshot.From([Provider("4chan"), Provider("8kun")], view);
        Assert.Contains("Threads: 1", rows[0].Summary);
        Assert.Contains("Queued: 2", rows[0].Summary);
        SourceWatchRow watch = Assert.Single(rows[0].Watches);
        Assert.Equal(new DiagnosticTarget(DiagnosticTargetKind.Thread, 42), watch.Target);
        Assert.Equal("Thread", watch.Resource);
        Assert.Equal(thread.Snapshot.Url, watch.Address);
        var untitled = thread with { Snapshot = thread.Snapshot with { Title = thread.Snapshot.Url } };
        var fallback = Assert.Single(SourcesSnapshot.From([Provider("4chan")], view with { Threads = [untitled] }));
        Assert.Equal("/g/ · #123", Assert.Single(fallback.Watches).Resource);
        Assert.Contains("25", watch.Observation);
        Assert.Contains("Thread missing", watch.Observation);
        Assert.Contains("Disk full", watch.Observation);
        Assert.Equal("No active observation", rows[1].Summary);
        Assert.Empty(rows[1].Watches);
        Assert.DoesNotContain("offline", rows[0].Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("online", rows[1].Summary, StringComparison.OrdinalIgnoreCase);
        Assert.False(DiagnosticsSnapshot.ContainsTarget(view with { Threads = [] }, watch.Target));
    }

    [Fact]
    public void OverviewUsesTheLatestObservedFailureForEachSource()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(1);
        DesktopThreadEntry older = FailedThread(1, "4chan", "Older failure", now.AddMinutes(-5));
        DesktopThreadEntry newer = FailedThread(2, "4chan", "Newer failure", now);
        DesktopThreadEntry undated = FailedThread(3, "4chan", "Undated failure", null);
        DesktopThreadEntry other = FailedThread(4, "8kun", "Another source", now.AddMinutes(1));
        DesktopSessionView view = new([newer, older, undated, other], [], [], DesktopSessionState.Ready, null);

        SourceRow row = Assert.Single(SourcesSnapshot.From([Provider("4chan")], view));
        SourceFailure last = Assert.IsType<SourceFailure>(row.LastError);
        Assert.Equal("Newer failure", last.Failure.Message);
        Assert.Equal(now, last.ObservedAt);
        Assert.Equal(DiagnosticOperation.Thread, last.Operation);
    }

    [Fact]
    public void UnselectedOverviewFillsItsWidthAndShowsMascotWhenTheLastSourceIsDisabled() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Application.Current!.Styles.Insert(1, new Semi.Avalonia.DataGrid.DataGridSemiTheme());
            Texts.Initialize(); Texts.SetLanguage("en");
            string mascotMode = MascotStore.Mode;
            MascotStore.SetMode(Config.MascotModeBuiltin);
            SourcesPage page = new();
            Window window = new() { Content = page, Width = 1414, Height = 821 };
            window.Show();
            try
            {
                ProviderDescriptor active = Provider("4chan");
                ProviderDescriptor inactive = Provider("8kun");
                var watch = FailedThread(42, active.SourceId, "Latest failure", DateTimeOffset.UnixEpoch);
                DesktopSessionView session = new([watch], [], [], DesktopSessionState.Ready, null);
                page.GetSourceMediaIntegrityPolicies = () => [Inactive(inactive)];
                page.Refresh([active, inactive], session with { State = DesktopSessionState.Starting, Threads = [] }, false);
                DataGrid table = page.FindControl<DataGrid>("SourceOverviewTable")!;
                Assert.Equal("—", Assert.Single(table.ItemsSource!.OfType<SourceOverviewRow>()).Threads);
                Assert.Equal(Texts.T("reader.sidebar.loading"), page.FindControl<TextBlock>("SourceOverviewSummary")!.Text);
                page.Refresh([active, inactive], session, true);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.True(table.IsEffectivelyVisible);
                var attention = page.FindControl<TextBlock>("SourceOverviewAttention")!;
                var summary = page.FindControl<TextBlock>("SourceOverviewSummary")!;
                var disclosure = page.FindControl<ToggleButton>("SourceOverviewDisclosure")!;
                const string expectedFailure = "Active sources: 1 of 2 · 1 with a failed last fetch";
                Assert.Equal(expectedFailure, attention.Text);
                Assert.Equal(expectedFailure, summary.Text);
                Assert.Equal(expectedFailure, Avalonia.Automation.AutomationProperties.GetName(disclosure));
                Assert.Equal(new[] { "Name", "Status", "Threads", Texts.T("sources.stat.boards"), Texts.T("booru.tabs.watchers"), "Last error" },
                    table.Columns.Select(column => column.Header as string));
                Assert.Equal(new[] { "Name", "Status", "Threads", "Last error" },
                    table.Columns.Where(column => column.IsVisible).Select(column => column.Header as string));
                Assert.Equal(DataGridLengthUnitType.Auto, table.Columns[1].Width.UnitType);
                SourceOverviewRow row = Assert.Single(table.ItemsSource!.OfType<SourceOverviewRow>());
                Assert.Equal(active.DisplayName, row.Name);
                Assert.Equal(Texts.T("sources.badge.status.active"), row.Status);
                Assert.Equal("1", row.Threads);
                Assert.Contains("Latest failure", row.LastError);
                Assert.InRange(table.Columns.Where(column => column.IsVisible).Sum(column => column.ActualWidth), table.Bounds.Width - 2, table.Bounds.Width + 2);

                page.Refresh([active, inactive], session with { Threads = [] }, true);
                Assert.Equal(Texts.T("sources.overview.allGood", 1, 2), attention.Text);
                var idle = page.FindControl<ToggleButton>("SourceOverviewIdle")!;
                Assert.True(idle.IsEffectivelyVisible);
                Assert.False(table.IsVisible);
                Assert.False(page.FindControl<Grid>("SourceOverviewEmpty")!.IsVisible);
                idle.IsChecked = true;
                Assert.True(table.IsVisible);
                Assert.Equal(active.DisplayName, Assert.Single(table.ItemsSource!.OfType<SourceOverviewRow>()).Name);
                idle.IsChecked = false;
                Assert.False(table.IsVisible);

                page.GetSourceMediaIntegrityPolicies = () => [Inactive(active), Inactive(inactive)];
                page.Refresh([active, inactive], session, true);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Grid empty = page.FindControl<Grid>("SourceOverviewEmpty")!;
                WorkspaceEmptyState state = Assert.Single(empty.Children.OfType<WorkspaceEmptyState>());
                Button add = page.FindControl<Button>("SourceOverviewAdd")!;
                Assert.False(table.IsEffectivelyVisible);
                Assert.Equal(Texts.T("sources.overview.allGood", 0, 2), page.FindControl<TextBlock>("SourceOverviewAttention")!.Text);
                Assert.True(state.Mascot.IsEffectivelyVisible);
                Assert.Equal(Texts.T("sources.overview.noActive"), state.Sentence!.Text);
                Assert.Equal(Texts.T("plugins.add"), Avalonia.Automation.AutomationProperties.GetName(add));
                Assert.Equal(state.Bounds.Width, add.Bounds.Width, precision: 0);
                Assert.Equal(empty.Bounds.Height / 2, state.Bounds.Center.Y, precision: 0);

                BooruReviewTestPlatform.Resize(window, 800);
                Assert.True(disclosure.IsEffectivelyVisible);
                Assert.False(empty.IsEffectivelyVisible);
                disclosure.IsChecked = true;
                Assert.True(empty.IsEffectivelyVisible);
                disclosure.IsChecked = false;
                Assert.False(empty.IsEffectivelyVisible);
            }
            finally
            {
                window.Close();
                page.EndLifetime();
                MascotStore.SetMode(mascotMode);
            }

            static SourceMediaIntegrityPolicyView Inactive(ProviderDescriptor provider) =>
                new(new("profile", "owner", provider.SourceId, false, 1), false, false, SourceMaturity.Unspecified);
        });

    private static DesktopThreadEntry FailedThread(long id, string source, string reason, DateTimeOffset? checkedAt) =>
        new(id, new ThreadSnapshot(new ResourceId(source, "g", id.ToString()), $"https://example.test/g/thread/{id}",
            "Thread", "/media", ThreadActivity.Error, ThreadSourceState.Active, null, 0, 0,
            new Dictionary<string, FailureInfo>(), new FailureInfo(FailureKind.Http, reason), new DownloadCounts(0, 0))
            { LastCheckAtUtc = checkedAt }, source, "g");

    [Fact]
    public void EmptyAndStoppedViewsStayHonestAndTranslationsKeepWatchTargetsStable()
    {
        Texts.Initialize(); Texts.SetLanguage("de");
        DesktopSessionView empty = new DesktopSessionView([], [], [], DesktopSessionState.Ready, null);
        Assert.Empty(SourcesSnapshot.From([], empty));
        Assert.Equal("Keine aktive Beobachtung", Assert.Single(SourcesSnapshot.From([Provider("4chan")], empty)).Summary);
        Assert.Equal("Sitzung gestoppt oder wird beendet", Assert.Single(SourcesSnapshot.From([Provider("4chan")],
            empty with { State = DesktopSessionState.Stopped })).Summary);
        Texts.SetLanguage("en");
    }

    [Fact]
    public void SourcePolicyProjectionSelectsActualOwnerAndFailsClosedForAmbiguity()
    {
        SourceMediaIntegrityPolicyView old = new(new("profile", "old-owner", "source", false, 4), true, false, SourceMaturity.Experimental);
        SourceMediaIntegrityPolicyView current = new(new("profile", "new-owner", "source", false, 1), false, true, SourceMaturity.Unspecified);
        Assert.Same(current, SourcesSnapshot.FindPolicy("source", [old, current]));
        Assert.Null(SourcesSnapshot.FindPolicy("other-source", [current]));
        Assert.Null(SourcesSnapshot.FindPolicy("source", [old, current with { IsActive = false }]));
        Assert.Null(SourcesSnapshot.FindPolicy("source", [old with { IsActive = true }, current]));
        Assert.Same(old, SourcesSnapshot.FindPolicy("source", [old]));
    }

    [Fact]
    public void SourcesAreSortedByMaturityThenAlphabeticallyAndEveryRowCarriesItsBadges()
    {
        Texts.Initialize(); Texts.SetLanguage("en");
        DesktopSessionView empty = new DesktopSessionView([], [], [], DesktopSessionState.Ready, null);
        SourceMediaIntegrityPolicyView Policy(string id, SourceWordingMaintenance maintenance, SourceWordingMaturity maturity, bool active = true) =>
            new(new("profile", "owner." + id, id, false, 1), false, active, SourceMaturity.Unspecified,
                new SourceWordingClassification(id, id, maintenance, maturity));
        ProviderDescriptor[] providers = [Provider("zeta"), Provider("Beta"), Provider("alpha"), Provider("omega"), Provider("gamma")];
        IReadOnlyList<SourceRow> rows = SourcesSnapshot.From(providers, empty,
        [
            Policy("zeta", SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Stable),
            Policy("Beta", SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental),
            Policy("alpha", SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental),
            Policy("omega", SourceWordingMaintenance.Unknown, SourceWordingMaturity.Unclassified, active: false)
            // "gamma" has no policy at all: unclassified, built in.
        ]);
        // Stable, then unclassified (alphabetical), then experimental (alphabetical); case never splits a group.
        Assert.Equal(["zeta", "gamma", "omega", "alpha", "Beta"], rows.Select(row => row.Id));
        Assert.Equal(["Plugin", "MeowChan", "Stable", "Active"], rows[0].Badges.Select(badge => badge.Value));
        Assert.Empty(rows[0].Badges.Where(badge => badge.Deviates));
        Assert.Equal("Built-in", rows[1].Badges[0].Value);
        Assert.Equal(["Maintenance unverified", "Not activated"], rows[2].Badges.Where(badge => badge.Deviates).Select(badge => badge.ChipText));
        Assert.False(rows[3].Badges.Single(badge => badge.Kind == SourceBadgeKind.Maturity).Warning);
    }

    private static ProviderDescriptor Provider(string id) => new ProviderDescriptor(id, id,
        new Uri("https://" + (id == "4chan" ? "boards.4chan.org" : "8kun.top")),
        ProviderCapabilities.ThreadWatch | ProviderCapabilities.BoardCatalog, Array.Empty<string>(), null, false);
}
