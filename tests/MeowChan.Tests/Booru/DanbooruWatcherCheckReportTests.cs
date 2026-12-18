using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Persistence;
using TempDirectory = MeowChan.Tests.TempDirectory;

namespace MeowChan.Tests.Booru;

public sealed class DanbooruWatcherCheckReportTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    [Fact]
    public async Task MixedAdmissionsSurviveRestartAndNextCheckReplacesTheReport()
    {
        using TempDirectory directory = new();
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        Admission admission = new(postId => postId switch
        {
            "101" => DanbooruWatcherAdmissionResult.Queued,
            "102" => DanbooruWatcherAdmissionResult.AlreadyQueued,
            "103" => DanbooruWatcherAdmissionResult.AlreadyLinked,
            "104" => DanbooruWatcherAdmissionResult.Unavailable,
            "105" => DanbooruWatcherAdmissionResult.NotAdmitted,
            "106" => DanbooruWatcherAdmissionResult.KeptCancelled,
            "107" => DanbooruWatcherAdmissionResult.ContentBlocked,
            _ => throw new InvalidOperationException($"Unexpected admission for {postId}")
        });
        search.Publish("cat", 100);

        await using (SchedulerProfile profile = new(directory.Path))
        {
            await using DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, admission, clock);
            scheduler.AddWatcher("cat");
            Assert.Null(ReadWatcher(profile.Catalog).LastCheckReport);

            Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);
            BooruWatcherCheckReport baseline = ReadReport(profile);
            Assert.Equal(Start, baseline.FinishedAtUtc);
            Assert.Empty(baseline.Posts);

            search.Publish("cat", 107, 106, 105, 104, 103, 102, 101);
            clock.Advance(Interval);
            Assert.Equal(DanbooruWatcherCheckKind.Completed, (await scheduler.RunNextAsync())!.Kind);
        }

        await using (SchedulerProfile profile = new(directory.Path))
        {
            BooruWatcherCheckReport reloaded = ReadReport(profile);
            Assert.Equal(Start + Interval, reloaded.FinishedAtUtc);
            Assert.Equal(DanbooruWatcherCheckKind.Completed, reloaded.Kind);
            Assert.Equal(new BooruWatcherCheckPost[]
            {
                new("106", DanbooruWatcherAdmissionResult.KeptCancelled),
                new("105", DanbooruWatcherAdmissionResult.NotAdmitted),
                new("104", DanbooruWatcherAdmissionResult.Unavailable),
                new("103", DanbooruWatcherAdmissionResult.AlreadyLinked),
                new("102", DanbooruWatcherAdmissionResult.AlreadyQueued),
                new("101", DanbooruWatcherAdmissionResult.Queued)
            }, reloaded.Posts);

            await using DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, admission, clock);
            clock.Advance(Interval - TimeSpan.FromSeconds(1));
            Assert.Null(await scheduler.RunNextAsync());
            Assert.Equal(reloaded.FinishedAtUtc, ReadReport(profile).FinishedAtUtc);

            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(DanbooruWatcherCheckKind.Completed, (await scheduler.RunNextAsync())!.Kind);
            BooruWatcherCheckReport latest = ReadReport(profile);
            Assert.Equal(Start + Interval + Interval, latest.FinishedAtUtc);
            Assert.Empty(latest.Posts);
        }
    }

    [Fact]
    public async Task FailedAdmissionReportsOnlyThePostWithAnObservedOutcome()
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        search.Publish("cat", 100);
        Admission admission = new(postId => postId == "101"
            ? DanbooruWatcherAdmissionResult.Queued
            : throw new InvalidOperationException($"Admission failed for {postId}"));

        await using DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, admission, clock);
        scheduler.AddWatcher("cat");
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        search.Publish("cat", 103, 102, 101);
        clock.Advance(Interval);
        DanbooruWatcherCheckSummary failed = (await scheduler.RunNextAsync())!;
        Assert.Equal(DanbooruWatcherCheckKind.Failed, failed.Kind);
        Assert.Equal("admission_failed", failed.Code);

        BooruWatcherCheckReport report = ReadReport(profile);
        Assert.Equal(failed.Kind, report.Kind);
        Assert.Equal(Start + Interval, report.FinishedAtUtc);
        Assert.Equal(new BooruWatcherCheckPost("101", DanbooruWatcherAdmissionResult.Queued), Assert.Single(report.Posts));
    }

    [Fact]
    public async Task PageBudgetBoundsTheReportAndContinuationRecordsOnlyItsOwnFindings()
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        search.Publish("cat", 100);
        Admission admission = new(_ => DanbooruWatcherAdmissionResult.NotAdmitted);

        await using DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search, admission, clock);
        string watcherId = scheduler.AddWatcher("cat").Watcher!.WatcherId;
        await scheduler.RunNextAsync();

        search.Publish("cat", Enumerable.Range(101, 105).Select(post => (long)post).ToArray());
        clock.Advance(Interval);
        Assert.Equal(DanbooruWatcherCheckKind.PartialBudgetLimited, (await scheduler.RunNextAsync())!.Kind);
        BooruWatcherCheckReport first = ReadReport(profile);
        Assert.Equal(BooruWatcherCheckReport.MaximumPosts, first.Posts.Count);
        Assert.Equal("205", first.Posts[0].PostId);
        Assert.Equal("106", first.Posts[^1].PostId);

        Assert.True(scheduler.Pause(watcherId).Accepted);
        Assert.Equal(first.FinishedAtUtc, ReadReport(profile).FinishedAtUtc);
        Assert.True(scheduler.Resume(watcherId).Accepted);
        clock.Advance(Interval);
        Assert.Equal(DanbooruWatcherCheckKind.Completed, (await scheduler.RunNextAsync())!.Kind);
        Assert.Equal(new[] { "105", "104", "103", "102", "101" },
            ReadReport(profile).Posts.Select(post => post.PostId).ToArray());
    }

    [Fact]
    public void LegacyCatalogWithoutReportRestoresWatcherWithNoReport()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        File.WriteAllText(Path.Combine(directory.Path, BooruCatalogStore.FileName), """
            {"schemaVersion":1,"posts":[],"watchers":[
              {"watcherId":"legacy","sourceId":"danbooru","query":"cat","state":"Active",
               "createdAtUtc":"2026-11-12T12:00:00+00:00","lastCheckedAtUtc":"2026-11-12T12:30:00+00:00",
               "highWaterMark":"100","nextPage":0,"baselineEstablished":true,"knownPostIds":["100"]}]}
            """);

        BooruWatcherRecord watcher = ReadWatcher(new BooruCatalogStore(directory.Path, lease));
        Assert.Equal("legacy", watcher.WatcherId);
        Assert.Equal(Start + Interval, watcher.LastCheckedAtUtc);
        Assert.Null(watcher.LastCheckReport);
    }

    [Fact]
    public async Task StrictLegacyReaderCanReadMainCatalogAfterReportIsWritten()
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        await RunCheckWithFindingAsync(profile);
        Assert.Equal("101", Assert.Single(ReadReport(profile).Posts).PostId);
        Assert.Null(Assert.Single(profile.Catalog.Read().Watchers).LastCheckReport);

        using FileStream stream = File.OpenRead(Path.Combine(profile.ProfileDirectory, BooruCatalogStore.FileName));
        LegacyCatalog snapshot = Assert.IsType<LegacyCatalog>(JsonSerializer.Deserialize<LegacyCatalog>(stream, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            AllowDuplicateProperties = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters = true
        }));

        Assert.Equal(1, snapshot.SchemaVersion);
        LegacyWatcher watcher = Assert.Single(snapshot.Watchers);
        Assert.Equal(nameof(DanbooruWatcherState.Active), watcher.State);
        Assert.Equal("101", watcher.HighWaterMark);
        Assert.Equal(Start + Interval, watcher.LastCheckedAtUtc);
    }

    [Fact]
    public async Task DamagedReportLeavesCatalogAndSchedulerReadableAfterRestart()
    {
        using TempDirectory directory = new();
        await using (SchedulerProfile profile = new(directory.Path))
        {
            await RunCheckWithFindingAsync(profile);
            Assert.Equal("101", Assert.Single(ReadReport(profile).Posts).PostId);
            File.WriteAllText(Path.Combine(profile.ProfileDirectory, BooruWatcherCheckReportStore.TemporaryFileName), "{");
            Assert.Equal("101", Assert.Single(ReadReport(profile).Posts).PostId);
            File.WriteAllText(ReportPath(profile), "{");
        }

        await using SchedulerProfile restarted = new(directory.Path);
        Assert.Null(ReadWatcher(restarted.Catalog).LastCheckReport);

        SchedulerClock clock = new(Start + Interval);
        await using DanbooruWatcherScheduler scheduler = CreateScheduler(restarted, new FakeDanbooruSearch(clock),
            new Admission(_ => DanbooruWatcherAdmissionResult.Queued), clock);
        DanbooruWatcherSchedulerSnapshot snapshot = scheduler.GetSnapshot();
        Assert.Null(snapshot.FaultCode);
        DanbooruWatcherStatus watcher = Assert.Single(snapshot.Watchers);
        Assert.Equal(DanbooruWatcherState.Active, watcher.State);
        Assert.Equal(DanbooruWatcherActivity.Scheduled, watcher.Activity);
    }

    [Fact]
    public async Task ReportFromOldCheckpointIsIgnoredAfterCatalogChanges()
    {
        using TempDirectory directory = new();
        DateTimeOffset laterCheck = Start + Interval + Interval;
        await using (SchedulerProfile profile = new(directory.Path))
        {
            await RunCheckWithFindingAsync(profile);
            BooruWatcherRecord checkpoint = Assert.Single(profile.Catalog.Read().Watchers);
            Assert.NotNull(ReadWatcher(profile.Catalog).LastCheckReport);
            byte[] previousReport = File.ReadAllBytes(ReportPath(profile));

            profile.Catalog.UpsertWatcher(checkpoint with { LastCheckedAtUtc = laterCheck });
            File.WriteAllBytes(ReportPath(profile), previousReport);
        }

        await using SchedulerProfile restarted = new(directory.Path);
        BooruWatcherRecord watcher = ReadWatcher(restarted.Catalog);
        Assert.Equal(laterCheck, watcher.LastCheckedAtUtc);
        Assert.Null(watcher.LastCheckReport);
    }

    [Fact]
    public async Task ReportFromAnotherProfileIsIgnoredEvenWithIdenticalWatcherCheckpoint()
    {
        using TempDirectory donorDirectory = new();
        using TempDirectory recipientDirectory = new();
        await using SchedulerProfile donor = new(donorDirectory.Path);
        await RunCheckWithFindingAsync(donor);
        Assert.NotNull(ReadWatcher(donor.Catalog).LastCheckReport);

        await using SchedulerProfile recipient = new(recipientDirectory.Path);
        BooruWatcherRecord checkpoint = Assert.Single(donor.Catalog.Read().Watchers);
        recipient.Catalog.UpsertWatcher(checkpoint);
        ProfileInstanceIdentity.ReadOrCreate(recipient.Catalog.ProfileLease);
        File.Copy(ReportPath(donor), ReportPath(recipient), overwrite: true);

        BooruWatcherRecord watcher = ReadWatcher(recipient.Catalog);
        Assert.Equal(checkpoint.WatcherId, watcher.WatcherId);
        Assert.Equal(checkpoint.LastCheckedAtUtc, watcher.LastCheckedAtUtc);
        Assert.Null(watcher.LastCheckReport);
    }

    [Fact]
    public async Task ReportIdentityCannotMoveToAnotherWatcherWithTheSameTraversal()
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        await RunCheckWithFindingAsync(profile);
        BooruWatcherRecord original = Assert.Single(profile.Catalog.Read().Watchers);
        Assert.NotNull(ReadWatcher(profile.Catalog).LastCheckReport);

        const string second = "another-watcher";
        profile.Catalog.UpsertWatcher(original with { WatcherId = second });
        JsonObject document = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(ReportPath(profile))));
        JsonArray entries = Assert.IsType<JsonArray>(document["entries"]);
        JsonObject entry = Assert.IsType<JsonObject>(Assert.Single(entries));
        entry["watcherId"] = second;
        File.WriteAllText(ReportPath(profile), document.ToJsonString());

        BooruWatcherRecord assigned = Assert.Single(BooruWatcherCheckReportStore.ReadCatalog(profile.Catalog).Watchers,
            watcher => watcher.WatcherId == second);
        Assert.Null(assigned.LastCheckReport);
        BooruWatcherCheckReport originalReport = new(Start, DanbooruWatcherCheckKind.Completed, []);
        BooruWatcherCheckReportStore.Record(profile.Catalog, original.SourceId, original.WatcherId, originalReport, null);
        var watchers = BooruWatcherCheckReportStore.ReadCatalog(profile.Catalog).Watchers;
        Assert.NotNull(Assert.Single(watchers, watcher => watcher.WatcherId == original.WatcherId).LastCheckReport);
        Assert.Null(Assert.Single(watchers, watcher => watcher.WatcherId == second).LastCheckReport);
    }

    [Fact]
    public async Task WriterReusesOnlyTheTargetCheckpointAndPreservesEmptyReportsAndEntryOrder()
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        BooruCatalogStore catalog = profile.Catalog;
        var watchers = Enumerable.Range(0, 10)
            .Select(i => catalog.UpsertWatcher(new($"watcher-{i}", "danbooru", "cat", "Active", Start)))
            .ToArray();
        var report = new BooruWatcherCheckReport(Start, DanbooruWatcherCheckKind.Completed,
            [new("123", DanbooruWatcherAdmissionResult.Queued)]);
        void Write(BooruWatcherRecord watcher, BooruWatcherCheckReport value) =>
            BooruWatcherCheckReportStore.Record(catalog, watcher.SourceId, watcher.WatcherId, value, null);
        long Hashes() => BooruWatcherCheckReportStore.ReadCountersForTests(catalog.ProfileLease).WriterCheckpointHashes;

        Write(watchers[0], report);
        Assert.Equal(1, Hashes());
        foreach (var watcher in watchers.Skip(1)) Write(watcher, report);
        long before = Hashes();
        Write(watchers[0], report with { Posts = [] });
        Assert.Equal(10, Hashes() - before);
        var entries = JsonNode.Parse(File.ReadAllText(ReportPath(profile)))!["entries"]!.AsArray();
        Assert.Equal(watchers.Select(w => w.WatcherId), entries.Select(entry => entry!["watcherId"]!.GetValue<string>()));
        var saved = BooruWatcherCheckReportStore.ReadCatalog(catalog).Watchers.ToDictionary(watcher => watcher.WatcherId);
        Assert.Empty(saved[watchers[0].WatcherId].LastCheckReport!.Posts);
        Assert.All(watchers.Skip(1), watcher => Assert.Single(saved[watcher.WatcherId].LastCheckReport!.Posts));

        var emptyDocument = JsonNode.Parse(File.ReadAllText(ReportPath(profile)))!.AsObject();
        emptyDocument["entries"] = new JsonArray();
        File.WriteAllText(ReportPath(profile), emptyDocument.ToJsonString());
        before = Hashes();
        Write(watchers[1], report);
        Assert.Equal(1, Hashes() - before);
        var restored = Assert.Single(BooruWatcherCheckReportStore.ReadCatalog(catalog).Watchers,
            watcher => watcher.LastCheckReport is not null);
        Assert.Equal(watchers[1].WatcherId, restored.WatcherId);
    }

    [Fact]
    public async Task WriterChecksTheExistingVersionBeforeReplacingTheReport()
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        await RunCheckWithFindingAsync(profile);
        var watcher = ReadWatcher(profile.Catalog);
        var document = JsonNode.Parse(File.ReadAllText(ReportPath(profile)))!.AsObject();
        document["version"] = 2;
        string future = document.ToJsonString();
        File.WriteAllText(ReportPath(profile), future);

        Assert.Throws<InvalidDataException>(() => BooruWatcherCheckReportStore.Record(profile.Catalog, watcher.SourceId,
            watcher.WatcherId, watcher.LastCheckReport!, null));
        Assert.Equal(future, File.ReadAllText(ReportPath(profile)));
    }

    [Fact]
    public async Task RepeatedReadsWithCheckReportsShareTheWatcherFindingCounts()
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        await RunCheckWithFindingAsync(profile);

        BooruCatalogSnapshot first = BooruWatcherCheckReportStore.ReadCatalog(profile.Catalog);
        BooruCatalogSnapshot second = BooruWatcherCheckReportStore.ReadCatalog(profile.Catalog);
        Assert.NotNull(Assert.Single(first.Watchers).LastCheckReport);
        Assert.NotSame(first, second);
        BooruContentFilter filter = new(1, new(BooruPostClaimRating.General, "", []));
        Assert.Same(BooruCatalogStore.WatcherFindings(first, filter), BooruCatalogStore.WatcherFindings(second, filter));
    }

    private static async Task RunCheckWithFindingAsync(SchedulerProfile profile)
    {
        SchedulerClock clock = new(Start);
        FakeDanbooruSearch search = new(clock);
        search.Publish("cat", 100);

        await using DanbooruWatcherScheduler scheduler = CreateScheduler(profile, search,
            new Admission(_ => DanbooruWatcherAdmissionResult.Queued), clock);
        Assert.True(scheduler.AddWatcher("cat").Accepted);
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        search.Publish("cat", 101);
        clock.Advance(Interval);
        Assert.Equal(DanbooruWatcherCheckKind.Completed, (await scheduler.RunNextAsync())!.Kind);
    }

    private static BooruWatcherRecord ReadWatcher(BooruCatalogStore catalog) =>
        Assert.Single(BooruWatcherCheckReportStore.ReadCatalog(catalog).Watchers);

    private static string ReportPath(SchedulerProfile profile) =>
        Path.Combine(profile.ProfileDirectory, BooruWatcherCheckReportStore.FileName);

    private sealed record LegacyCatalog(int SchemaVersion, IReadOnlyList<JsonElement> Posts, IReadOnlyList<LegacyWatcher> Watchers);

    // Keep this DTO at the watcher wire format before check reports were introduced.
    private sealed record LegacyWatcher(
        string WatcherId,
        string SourceId,
        string Query,
        string State,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset? LastCheckedAtUtc = null,
        DateTimeOffset? CooldownUntilUtc = null,
        string? ErrorCode = null,
        [property: JsonRequired] string? HighWaterMark = null,
        [property: JsonRequired] int NextPage = 0,
        [property: JsonRequired] bool BaselineEstablished = false,
        [property: JsonRequired] IReadOnlyList<string>? KnownPostIds = null,
        string? CursorBeforePostId = null,
        string? CheckStartHighWaterMark = null,
        bool CheckStartHighWaterMarkCaptured = false,
        string? ResumeState = null,
        int? PageSize = null,
        int? PageBudget = null,
        int PagesCheckedInRun = 0,
        bool BudgetLimited = false);

    private static DanbooruWatcherScheduler CreateScheduler(SchedulerProfile profile, FakeDanbooruSearch search,
        Admission admission, SchedulerClock clock)
    {
        DanbooruWatcherScheduler scheduler = new(profile.Catalog, search, admission, clock,
            new DanbooruWatcherSchedulerOptions { Interval = Interval, CheckStartSpacing = TimeSpan.Zero });
        scheduler.Load();
        return scheduler;
    }

    private static BooruWatcherCheckReport ReadReport(SchedulerProfile profile) =>
        Assert.IsType<BooruWatcherCheckReport>(ReadWatcher(profile.Catalog).LastCheckReport);

    private sealed class Admission(Func<string, DanbooruWatcherAdmissionResult> result) : IDanbooruWatcherAdmissionPort
    {
        public Task<DanbooruWatcherAdmissionResult> AdmitAsync(BooruPostClaim post, string watcherId, string query,
            CancellationToken cancellationToken) => Task.FromResult(result(post.PostId));
    }
}
