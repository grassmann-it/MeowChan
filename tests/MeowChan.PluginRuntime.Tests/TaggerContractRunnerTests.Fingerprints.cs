using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using MeowChan.PluginHost.Taggers;
using MeowChan.PluginSdk;
using MeowChan.Tags;
using Xunit.Abstractions;

namespace MeowChan.PluginRuntime.Tests;

public sealed partial class TaggerContractRunnerTests
{
    private const TaggerHashFields BothHashes = TaggerHashFields.Md5 | TaggerHashFields.OsHash;

    private TaggerRegistration RegisterHashes(TaggerHashFields fields, TaggerInvoker invoke,
        IHostHttp? http = null, string? revision = "verified-build-1", NullLog? log = null)
    {
        PluginDescription plugin = new ReferenceTagger().Describe();
        TaggerDescription tagger = Assert.Single(plugin.TaggersOrEmpty()) with
        {
            ContractVersion = TaggerContract.Version,
            RequestedHashes = fields,
            SupportedMedia = TaggerMediaKind.Image | TaggerMediaKind.Video,
            SupportedMimeTypes = ["image/png", "video/mp4"],
            NetworkHosts = http is null ? [] : [new("lookup.example", HttpHostPurpose.Metadata)]
        };
        TaggerHostBinding binding = new(new PluginConfiguration("configuration-1", new SettingsSnapshot("1", []),
            new Dictionary<string, SettingsSnapshot>()), new NoResources(), log ?? new NullLog(), http, revision);
        return Assert.Single(_registry.Register(plugin with { Taggers = [tagger] }, binding, invoke));
    }

    private static TaggerBatchResult Tagged(TaggerBatchRequest batch) => new(batch.TaggerKey, batch.BatchId,
        new(ReferenceTagger.ModelId, ReferenceTagger.ModelRevision),
        batch.Items.Select(item => new TaggerItemResult(item.ItemId, TaggerItemOutcome.Tagged, [])).ToArray());

    [Fact]
    public async Task NoManifestOptInMeansNoFingerprintReadsOrFieldsEvenIfConsentIsAttempted()
    {
        TaggerJobItem item = Item("hello world"u8.ToArray(), "video/mp4", TaggerMediaKind.Video) with
        {
            Read = (_, _, _) => throw new InvalidOperationException("No host read is expected.")
        };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.None, (batch, _, _, _) =>
        {
            TaggerMediaInput input = Assert.Single(batch.Items);
            Assert.Null(input.ContentMd5);
            Assert.Null(input.OsHash);
            return Task.FromResult(Tagged(batch));
        });
        _registry.GrantHashConsent(registration, BothHashes);

        Assert.Equal(1, (await Runner().RunAsync(Job(registration, [item]))).Tagged);
    }

    [Fact]
    public async Task OnlyTheExactActiveHashAndNetworkConsentsPermitHashReadsAndDisclosure()
    {
        RecordingHttp http = new();
        int reads = 0, calls = 0;
        TaggerJobItem item = Item("hello world"u8.ToArray(), "video/mp4", TaggerMediaKind.Video) with
        {
            Read = (offset, count, _) =>
            {
                reads++;
                return Task.FromResult("hello world"u8.Slice((int)offset, count).ToArray());
            }
        };
        async Task<TaggerBatchResult> Invoke(TaggerBatchRequest batch, PluginCallContext context,
            IProgress<TaggerBatchProgress>? progress, CancellationToken ct)
        {
            Assert.Equal("5eb63bbbe01eeed093cb22bb8f5acdc3", batch.Items[0].ContentMd5);
            Assert.Equal("d3e392dee38cd4df", batch.Items[0].OsHash);
            Assert.IsType<HostHttpResponse>(await context.Http.SendAsync(new(ReferenceTagger.PluginId, HostHttpMethod.Get,
                new Uri("https://lookup.example/posts?md5=" + batch.Items[0].ContentMd5)), ct));
            calls++;
            return Tagged(batch);
        }
        TaggerRegistration registration = RegisterHashes(BothHashes, Invoke, http);
        _registry.GrantNetworkConsent(registration);
        _registry.GrantHashConsent(registration, TaggerHashFields.Md5);
        Assert.Equal(TaggerJobStatus.ConsentRequired, (await Runner().RunAsync(Job(registration, [item]))).Status);
        Assert.Equal(0, reads);
        Assert.Equal(0, calls);
        Assert.Empty(http.Requests);

        _registry.RevokeNetworkConsent(registration);
        _registry.GrantHashConsent(registration, BothHashes);
        Assert.False(_registry.MayRun(registration));
        _registry.GrantNetworkConsent(registration);
        Assert.Equal(1, (await Runner().RunAsync(Job(registration, [item]))).Tagged);
        Assert.Equal(1, calls);
        Assert.Equal(3, reads);
        Assert.Single(http.Requests);

        _registry.Unregister(registration.PluginId);
        TaggerRegistration updated = RegisterHashes(BothHashes, Invoke, http);
        _registry.GrantNetworkConsent(updated);
        _registry.GrantHashConsent(registration, BothHashes);
        Assert.False(_registry.MayRun(updated));

        _registry.Unregister(updated.PluginId);
        TaggerRegistration unverified = RegisterHashes(BothHashes, Invoke, revision: null);
        _registry.GrantHashConsent(unverified, BothHashes);
        Assert.False(_registry.MayRun(unverified));
    }

    [Fact]
    public async Task OsHashMatchesStashAndOnlyReadsEligibleVideos()
    {
        // Published Stash oshash_test.go vectors, plus zero padding, overflow and the exact 8-byte cutoff.
        byte[] regular = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("this is a test", 1 << 15)));
        byte[] tail = new byte[128 * 1024];
        "this is dumb"u8.CopyTo(tail.AsSpan(tail.Length - 12));
        (byte[] Bytes, string? Hash, TaggerMediaKind Kind)[] vectors =
        [
            (regular, "6a0eba04654d0b9b", TaggerMediaKind.Video),
            (tail, "d5d6ddd820756920", TaggerMediaKind.Video),
            ("hello world"u8.ToArray(), "d3e392dee38cd4df", TaggerMediaKind.Video),
            (new byte[9], "0000000000000009", TaggerMediaKind.Video),
            (Enumerable.Repeat((byte)255, 65536).ToArray(), "000000000000c000", TaggerMediaKind.Video),
            (new byte[8], null, TaggerMediaKind.Video),
            ("hello"u8.ToArray(), null, TaggerMediaKind.Video),
            ("image bytes"u8.ToArray(), null, TaggerMediaKind.Image)
        ];
        List<(long Offset, int Count)> reads = [];
        TaggerJobItem[] items = vectors.Select(vector => Item(vector.Bytes,
            vector.Kind == TaggerMediaKind.Video ? "video/mp4" : "image/png", vector.Kind) with
        {
            Read = (offset, count, _) =>
            {
                reads.Add((offset, count));
                return Task.FromResult(vector.Bytes.AsSpan((int)offset, count).ToArray());
            }
        }).ToArray();
        _store.Settings = TagSuggestionSettings.Default with { BatchSize = vectors.Length };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.OsHash, (batch, _, _, _) =>
        {
            Assert.Equal(vectors.Select(vector => vector.Hash), batch.Items.Select(input => input.OsHash));
            Assert.All(batch.Items, input => Assert.Null(input.ContentMd5));
            return Task.FromResult(Tagged(batch));
        });
        _registry.GrantHashConsent(registration, TaggerHashFields.OsHash);

        TaggerJobItem empty = Item([], "video/mp4", TaggerMediaKind.Video);
        TaggerJobResult result = await Runner().RunAsync(Job(registration, items.Append(empty)));
        Assert.Equal((vectors.Length, 1), (result.Tagged, result.Excluded));
        Assert.Equal(new (long, int)[] { (0, 65536), (regular.Length - 65536, 65536), (0, 65536), (65536, 65536),
            (0, 8), (3, 8), (0, 8), (1, 8), (0, 65536), (0, 65536) }, reads);
    }

    [Fact]
    public async Task FileMd5SharesTheReadBudgetWithThePlugin()
    {
        int reads = 0;
        TaggerJobItem item = Item(new byte[65537]) with
        {
            Read = (_, count, _) => { reads++; return Task.FromResult(new byte[count]); }
        };
        _store.Settings = TagSuggestionSettings.Default with { BatchReadCount = 2 };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.Md5, async (batch, context, _, ct) =>
        {
            TaggerMediaInput input = Assert.Single(batch.Items);
            Assert.Equal("0b76eb861bbfc3afd2905c01d37b320c", input.ContentMd5);
            Assert.Null(input.OsHash);
            await Assert.ThrowsAsync<InvalidOperationException>(() => context.Images.ReadImageAsync(input.AssetToken, 0, 1, ct));
            return Tagged(batch);
        });
        _registry.GrantHashConsent(registration, TaggerHashFields.Md5);

        Assert.Equal(1, (await Runner().RunAsync(Job(registration, [item]))).Tagged);
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData(1, 65537, 1, false)] // read count
    [InlineData(17, 1024 * 1024 + 1, 16, false)] // cumulative bytes
    [InlineData(17, 65537, 1, true)] // short host read
    public async Task IncompleteHashPreparationNeverInvokesThePlugin(int budget, int length, int expectedReads, bool shortRead)
    {
        int reads = 0, calls = 0;
        NullLog log = new();
        _store.Settings = TagSuggestionSettings.Default with { BatchReadCount = budget, BatchReadMiB = 1 };
        TaggerJobItem item = Item(new byte[length]) with
        {
            Read = (_, count, _) => { reads++; return Task.FromResult(new byte[shortRead ? count - 1 : count]); }
        };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.Md5, (batch, _, _, _) =>
        {
            calls++;
            return Task.FromResult(Tagged(batch));
        }, log: log);
        _registry.GrantHashConsent(registration, TaggerHashFields.Md5);

        TaggerJobResult result = await Runner().RunAsync(Job(registration, [item]));
        Assert.Equal((TaggerJobStatus.Completed, 0, 1), (result.Status, result.Tagged, result.Failed));
        Assert.Equal(expectedReads, reads);
        Assert.Equal(0, calls);
        Assert.Empty(_store.Load().Runs);
        Assert.Equal(["A tagger batch could not prepare its fingerprints."], log.Messages);
    }

    [Fact]
    public async Task RevokingHashConsentStopsWaitingForAReadAndDiscardsItsLateBytes()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        TaggerJobItem item = Item([1]) with { Read = (_, _, _) => { started.SetResult(); return release.Task; } };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.Md5, (batch, _, _, _) =>
        {
            calls++;
            return Task.FromResult(Tagged(batch));
        });
        _registry.GrantHashConsent(registration, TaggerHashFields.Md5);
        Task<TaggerJobResult> running = Runner().RunAsync(Job(registration, [item]));
        try
        {
            await started.Task.WaitAsync(Bound);
            _registry.RevokeHashConsent(registration);
            _registry.GrantHashConsent(registration, TaggerHashFields.Md5);
            Assert.Equal(TaggerJobStatus.ConsentRequired, (await running.WaitAsync(Bound)).Status);
        }
        finally { release.TrySetResult([1]); }
        Assert.Equal(0, calls);
        Assert.Empty(_store.Load().Runs);
    }

    [Fact]
    public async Task ProductiveRevisionConsentAppliesToTheNextRegistrationOfThatRevisionOnly()
    {
        int reads = 0, calls = 0;
        TaggerJobItem item = Item([1]) with { Read = (_, _, _) => { reads++; return Task.FromResult(new byte[] { 1 }); } };
        TaggerInvoker invoke = (batch, _, _, _) => { calls++; return Task.FromResult(Tagged(batch)); };

        TaggerRegistration denied = RegisterHashes(TaggerHashFields.Md5, invoke);
        Assert.Equal(TaggerJobStatus.ConsentRequired, (await Runner().RunAsync(Job(denied, [item]))).Status);
        Assert.Equal((0, 0), (reads, calls));
        _registry.Unregister(denied.PluginId);

        Assert.True(_registry.GrantHashConsent(denied.PluginId, denied.Tagger.Key, "verified-build-1", TaggerHashFields.Md5));
        TaggerRegistration granted = RegisterHashes(TaggerHashFields.Md5, invoke);
        Assert.Equal(1, (await Runner().RunAsync(Job(granted, [item]))).Tagged);
        Assert.Equal((1, 1), (reads, calls));
        _registry.Unregister(granted.PluginId);

        TaggerRegistration otherRevision = RegisterHashes(TaggerHashFields.Md5, invoke, revision: "verified-build-2");
        Assert.False(_registry.MayRun(otherRevision));
        _registry.Unregister(otherRevision.PluginId);

        TaggerRegistration wrongFields = RegisterHashes(BothHashes, invoke);
        Assert.False(_registry.MayRun(wrongFields));
    }

    [Fact]
    public async Task RevokingRevisionConsentDuringPreparationStopsTheHandOver()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        TaggerJobItem item = Item([1]) with { Read = (_, _, _) => { started.TrySetResult(); return release.Task; } };
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.Md5, (batch, _, _, _) => { calls++; return Task.FromResult(Tagged(batch)); });
        _registry.GrantHashConsent(registration.PluginId, registration.Tagger.Key, "verified-build-1", TaggerHashFields.Md5);
        Task<TaggerJobResult> running = Runner().RunAsync(Job(registration, [item]));
        try
        {
            await started.Task.WaitAsync(Bound);
            _registry.RevokeHashConsent(registration.PluginId, registration.Tagger.Key, "verified-build-1");
            Assert.Equal(TaggerJobStatus.ConsentRequired, (await running.WaitAsync(Bound)).Status);
        }
        finally { release.TrySetResult([1]); }
        Assert.Equal(0, calls);
        Assert.Empty(_store.Load().Runs);
    }

    [Fact]
    public async Task RemoteMediaNeedsAPositiveReleaseAndARevocationStopsReadsAndHandOver()
    {
        int reads = 0, calls = 0;
        bool released = true;
        TaggerRegistration registration = RegisterHashes(TaggerHashFields.Md5, (batch, _, _, _) => { calls++; return Task.FromResult(Tagged(batch)); });
        _registry.GrantHashConsent(registration.PluginId, registration.Tagger.Key, "verified-build-1", TaggerHashFields.Md5);
        TaggerJobItem remote = Item([1]) with
        {
            Origin = TaggerMediaOrigin.Remote,
            Read = (_, _, _) => { reads++; released = false; return Task.FromResult(new byte[] { 1 }); }
        };

        TaggerJobResult unreleased = await Runner().RunAsync(Job(registration, [remote]));
        Assert.Equal((1, 0, 0, 0), (unreleased.Excluded, unreleased.Tagged, reads, calls));

        TaggerJobResult revoked = await Runner().RunAsync(Job(registration, [remote with { Release = () => released }]));
        Assert.Equal((0, 1, 0), (revoked.Tagged, reads, calls));
        Assert.Equal(1, revoked.Failed);
        Assert.Empty(_store.Load().Runs);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ResumePreservesProvenanceReleaseOrderProgressAndCancellation(bool hasModels, bool verified)
    {
        string modelHash = new('a', 64);
        string manifest = new('b', 64);
        ReferenceTagger tagger = new();
        TaggerDescription description = tagger.Tagger with
        {
            Models = hasModels
                ? [ReferenceTagger.Model with { Sha256 = modelHash.ToUpperInvariant() },
                    ReferenceTagger.Model with { Revision = "r2" },
                    ReferenceTagger.Model with { Revision = "r3", Sha256 = modelHash }]
                : []
        };
        TaggerHostBinding binding = new(new PluginConfiguration("configuration-1", new SettingsSnapshot("1", []),
            new Dictionary<string, SettingsSnapshot>()), new NoResources(), new NullLog(),
            RequireVerifiedModelHash: verified, ManifestSha256: manifest);
        TaggerRegistration registration = Assert.Single(_registry.Register(tagger.Describe() with { Taggers = [description] },
            binding, (batch, _, _, _) => Task.FromResult(Tagged(batch) with
            {
                Provenance = new(ReferenceTagger.ModelId, ReferenceTagger.ModelRevision, modelHash)
            })));

        TagSuggestionProvenance matching = new(registration.PluginId, description.Key, registration.PluginVersion,
            ReferenceTagger.ModelId, ReferenceTagger.ModelRevision, modelHash, manifest);
        (TagSuggestionProvenance Provenance, string Outcome, bool Skip)[] cases =
        [
            (matching, TagSuggestionStore.TaggedOutcome, true),
            (matching with { PluginVersion = "0.9.0" }, TagSuggestionStore.TaggedOutcome, hasModels),
            (matching with { ModelRevision = "r9" }, TagSuggestionStore.TaggedOutcome, !hasModels),
            (matching with { ModelId = "Reference-model" }, TagSuggestionStore.TaggedOutcome, !hasModels),
            (matching with { ModelSha256 = null }, TagSuggestionStore.TaggedOutcome, !hasModels || !verified),
            (matching with { ModelSha256 = new string('c', 64) }, TagSuggestionStore.TaggedOutcome, !hasModels || !verified),
            (matching with { ModelRevision = "r2" }, TagSuggestionStore.TaggedOutcome, !hasModels || !verified),
            (matching with { ModelRevision = "r2", ModelSha256 = null }, TagSuggestionStore.TaggedOutcome, !hasModels || !verified),
            (matching with { ModelRevision = "r3" }, TagSuggestionStore.TaggedOutcome, true),
            (matching with { ManifestSha256 = new string('d', 64) }, TagSuggestionStore.TaggedOutcome, false),
            (matching with { ManifestSha256 = null }, TagSuggestionStore.TaggedOutcome, false),
            (matching with { PluginId = "test.other-tagger" }, TagSuggestionStore.TaggedOutcome, false),
            (matching with { TaggerKey = "other" }, TagSuggestionStore.TaggedOutcome, false),
            (matching, "Error", false)
        ];
        List<int> releaseChecks = [];
        TaggerJobItem[] items = cases.Select((_, index) => Item([(byte)index]) with
        {
            Origin = TaggerMediaOrigin.Remote,
            Release = () =>
            {
                releaseChecks.Add(index);
                return false;
            }
        }).ToArray();
        _store.CommitRuns(cases.Select((entry, index) => new TagSuggestionRunInput(items[index].MediaSha256, items[index].Length,
            entry.Provenance, entry.Outcome, [])).ToArray());
        TagSuggestionSnapshot snapshot = _store.Load();
        Assert.Equal(cases.Select(entry => entry.Skip),
            items.Select(item => AlreadyTaggedReference(snapshot, registration, item.MediaSha256)));

        TaggerJobRunner runner = Runner();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        int skipped = cases.Count(entry => entry.Skip);
        int excluded = cases.Length - skipped;
        SyncProgress<TaggerJobProgress> progress = new();
        TaggerJobResult resume = await runner.RunAsync(Job(registration, items), progress, cancellation.Token);
        Assert.Equal(new TaggerJobResult(TaggerJobStatus.Completed, items.Length, 0, skipped, excluded, 0, 0, 0), resume);
        Assert.Equal(new TaggerJobProgress(items.Length, items.Length, 0, skipped), Assert.Single(progress.Values));
        Assert.Equal(Enumerable.Range(0, cases.Length).Where(index => !cases[index].Skip), releaseChecks);

        TaggerJobItem newItem = Item([255]);
        progress.Values.Clear();
        TaggerJobResult cancelled = await runner.RunAsync(Job(registration, items.Append(newItem)), progress, cancellation.Token);
        Assert.Equal(new TaggerJobResult(TaggerJobStatus.Cancelled, items.Length + 1, 0, skipped, excluded, 0, 0, 0), cancelled);
        Assert.Equal(new TaggerJobProgress(items.Length + 1, items.Length, 0, skipped), Assert.Single(progress.Values));

        TaggerJobItem first = items[0] with { Origin = TaggerMediaOrigin.Local };
        Assert.Equal((0, 1), ResumeCounts(await runner.RunAsync(Job(registration, [first], rerun: true))));
        Assert.Equal((1, 0), ResumeCounts(await runner.RunAsync(Job(registration, [first]))));

        static (int Skipped, int Tagged) ResumeCounts(TaggerJobResult result) => (result.Skipped, result.Tagged);
    }

    private static bool AlreadyTaggedReference(TagSuggestionSnapshot snapshot, TaggerRegistration registration, string mediaSha256)
    {
        TaggerDescription tagger = registration.Tagger;
        if (tagger.Models.Count == 0)
            return snapshot.Runs.Any(run => run.Outcome == TagSuggestionStore.TaggedOutcome
                && string.Equals(run.MediaSha256, mediaSha256, StringComparison.Ordinal) && run.Provenance.PluginId == registration.PluginId
                && run.Provenance.TaggerKey == tagger.Key && run.Provenance.PluginVersion == registration.PluginVersion
                && run.Provenance.ManifestSha256 == registration.Binding.ManifestSha256);
        if (registration.Binding.RequireVerifiedModelHash)
            return snapshot.Runs.Any(run => run.Outcome == TagSuggestionStore.TaggedOutcome && run.MediaSha256 == mediaSha256
                && run.Provenance.PluginId == registration.PluginId && run.Provenance.TaggerKey == tagger.Key
                && run.Provenance.ManifestSha256 == registration.Binding.ManifestSha256
                && tagger.Models.Any(model => model.ModelId == run.Provenance.ModelId && model.Revision == run.Provenance.ModelRevision
                    && model.Sha256 is not null && string.Equals(model.Sha256, run.Provenance.ModelSha256, StringComparison.OrdinalIgnoreCase)));
        return tagger.Models.Any(model => snapshot.HasCompletedRun(mediaSha256, new TagSuggestionProvenance(registration.PluginId,
            tagger.Key, registration.PluginVersion, model.ModelId, model.Revision, ManifestSha256: registration.Binding.ManifestSha256)));
    }

    public sealed class ResumePerformanceTests(ITestOutputHelper output)
    {
        [Theory]
        [InlineData(1_000, "tail")]
        [InlineData(1_000, "miss")]
        [InlineData(1_000, "mixed")]
        [InlineData(10_000, "tail")]
        [InlineData(10_000, "miss")]
        [InlineData(10_000, "mixed")]
        public async Task ResumeVisitsEachStoredRunAtMostOnce(int size, string history)
        {
            using TaggerContractRunnerTests fixture = new();
            TaggerRegistration registration = fixture.Register(new ReferenceTagger());
            TagSuggestionSettings settings = fixture._store.Settings;
            TagSuggestionProvenance provenance = new(registration.PluginId, registration.Tagger.Key, registration.PluginVersion,
                ReferenceTagger.ModelId, ReferenceTagger.ModelRevision);
            TagSuggestionSnapshot snapshot = fixture._store.CommitRuns(Enumerable.Range(0, size).Select(index =>
            {
                int variant = history == "mixed" ? index % 4 : 0;
                TagSuggestionProvenance source = variant switch
                {
                    1 => provenance with { ManifestSha256 = new string('b', 64) },
                    2 => provenance with { ModelRevision = "r2" },
                    _ => provenance
                };
                return new TagSuggestionRunInput(Hash(index), 1, source, variant == 3 ? "Error" : TagSuggestionStore.TaggedOutcome, []);
            }).ToArray());
            Assert.Equal(size, snapshot.Runs.Count);
            Assert.InRange(new FileInfo(fixture._store.FilePath).Length, 1L, settings.StoreLimitBytes);

            TaggerJobItem unreleased = Item([0]) with { Origin = TaggerMediaOrigin.Remote };
            TaggerJob job = Job(registration, Enumerable.Range(0, size).Select(index => unreleased with
            {
                MediaSha256 = Hash(history switch { "tail" => size - 1, "miss" => size + index, _ => index })
            }));
            int expectedSkipped = history switch { "tail" => size, "miss" => 0, _ => size / 4 };

            CountingRuns originalRuns = new(snapshot.Runs);
            Assert.Equal(expectedSkipped, CountReferenceSkips(snapshot with { Runs = originalRuns }, job));
            CountingRuns currentRuns = new(snapshot.Runs);
            var (work, skipped, excluded) = TaggerJobRunner.SelectWork(job, settings, currentRuns);
            Assert.Empty(work);
            Assert.Equal((expectedSkipped, size - expectedSkipped), (skipped, excluded));
            Assert.Equal(size, originalRuns.Enumerations);
            long originalVisits = history == "mixed"
                ? (long)(size - expectedSkipped) * size + (long)expectedSkipped * (2 * expectedSkipped - 1)
                : (long)size * size;
            Assert.Equal(originalVisits, originalRuns.Visits);
            Assert.Equal(1, currentRuns.Enumerations);
            Assert.Equal((long)size, currentRuns.Visits);
            Assert.True(originalRuns.Visits > currentRuns.Visits);

            CountingRuns rerunRuns = new(snapshot.Runs);
            var (rerunWork, rerunSkipped, rerunExcluded) = TaggerJobRunner.SelectWork(job with { Rerun = true }, settings, rerunRuns);
            Assert.Empty(rerunWork);
            Assert.Equal((0, size, 0, 0L), (rerunSkipped, rerunExcluded, rerunRuns.Enumerations, rerunRuns.Visits));

            // Measure with the normal snapshot representation so the counters do not affect timing or allocations.
            using Process process = Process.GetCurrentProcess();
            FirstResumeProgress original = new(process);
            TagSuggestionSnapshot loaded = fixture._store.Load();
            long start = GC.GetAllocatedBytesForCurrentThread();
            int originalSkipped = CountReferenceSkips(loaded, job);
            long originalSelectionBytes = GC.GetAllocatedBytesForCurrentThread() - start;
            original.Report(new TaggerJobProgress(size, size, 0, originalSkipped));

            start = GC.GetAllocatedBytesForCurrentThread();
            var (_, currentSkipped, currentExcluded) = TaggerJobRunner.SelectWork(job, settings, loaded.Runs);
            long currentSelectionBytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.Equal((expectedSkipped, size - expectedSkipped), (currentSkipped, currentExcluded));

            TaggerJobRunner runner = fixture.Runner();
            FirstResumeProgress current = new(process);
            TaggerJobResult result = await runner.RunAsync(job, current);
            Assert.Equal(new TaggerJobResult(TaggerJobStatus.Completed, size, 0, skipped, excluded, 0, 0, 0), result);
            TaggerJobProgress expectedProgress = new(size, size, 0, expectedSkipped);
            Assert.Equal(expectedProgress, original.Value);
            Assert.Equal(expectedProgress, current.Value);
            output.WriteLine($"{history}, {size:N0} items and runs. Run visits {originalRuns.Visits:N0} -> {currentRuns.Visits:N0}."
                + $" Selection allocations {originalSelectionBytes:N0} -> {currentSelectionBytes:N0} B."
                + $" Until first progress, allocated {original.Bytes:N0} -> {current.Bytes:N0} B,"
                + $" CPU {original.Cpu.TotalMilliseconds:F3} -> {current.Cpu.TotalMilliseconds:F3} ms,"
                + $" elapsed {original.Elapsed.TotalMilliseconds:F3} -> {current.Elapsed.TotalMilliseconds:F3} ms.");
        }

        [Fact]
        public void ResumeStopsAfterAllRequestedHashesMatchAndAnEmptyJobDoesNotEnumerate()
        {
            using TaggerContractRunnerTests fixture = new();
            TaggerRegistration registration = fixture.Register(new ReferenceTagger());
            TaggerJobItem first = Item([0]);
            TaggerJobItem second = Item([1]);
            TagSuggestionProvenance provenance = new(registration.PluginId, registration.Tagger.Key, registration.PluginVersion,
                ReferenceTagger.ModelId, ReferenceTagger.ModelRevision);
            CountingRuns runs = new([
                new(first.MediaSha256, provenance, "Error", 0, default),
                new(first.MediaSha256, provenance, TagSuggestionStore.TaggedOutcome, 0, default),
                new(second.MediaSha256, provenance, TagSuggestionStore.TaggedOutcome, 0, default),
                new(Item([2]).MediaSha256, provenance, TagSuggestionStore.TaggedOutcome, 0, default)
            ]);
            var (work, skipped, excluded) = TaggerJobRunner.SelectWork(Job(registration, [first]), fixture._store.Settings, runs);
            Assert.Empty(work);
            Assert.Equal((1, 0, 1, 2L), (skipped, excluded, runs.Enumerations, runs.Visits));

            (work, skipped, excluded) = TaggerJobRunner.SelectWork(Job(registration, [second, first, second]), fixture._store.Settings, runs);
            Assert.Empty(work);
            Assert.Equal((3, 0, 2, 5L), (skipped, excluded, runs.Enumerations, runs.Visits));

            TaggerJobRunner.SelectWork(Job(registration, []), fixture._store.Settings, runs);
            Assert.Equal((2, 5L), (runs.Enumerations, runs.Visits));
        }

        private static string Hash(int index) => index.ToString("x64", CultureInfo.InvariantCulture);

        // All misses fall through to exclusion because these fixtures use unreleased remote media.
        private static int CountReferenceSkips(TagSuggestionSnapshot snapshot, TaggerJob job)
        {
            int skipped = 0;
            foreach (TaggerJobItem item in job.Items)
                if (AlreadyTaggedReference(snapshot, job.Tagger, item.MediaSha256)) skipped++;
            return skipped;
        }

        private sealed class CountingRuns(IReadOnlyList<TagSuggestionRun> runs) : IReadOnlyList<TagSuggestionRun>
        {
            public int Count => runs.Count;
            public TagSuggestionRun this[int index]
            {
                get
                {
                    Visits++;
                    return runs[index];
                }
            }

            internal int Enumerations { get; private set; }
            internal long Visits { get; private set; }

            public IEnumerator<TagSuggestionRun> GetEnumerator()
            {
                Enumerations++;
                for (int index = 0; index < Count; index++) yield return this[index];
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private sealed class FirstResumeProgress(Process process) : IProgress<TaggerJobProgress>
        {
            private readonly TimeSpan _cpu = process.TotalProcessorTime;
            private readonly long _allocated = GC.GetAllocatedBytesForCurrentThread();
            private readonly long _started = Stopwatch.GetTimestamp();

            internal TaggerJobProgress? Value { get; private set; }
            internal long Bytes { get; private set; }
            internal TimeSpan Elapsed { get; private set; }
            internal TimeSpan Cpu { get; private set; }

            public void Report(TaggerJobProgress value)
            {
                if (Value is not null) return;
                Elapsed = Stopwatch.GetElapsedTime(_started);
                Bytes = GC.GetAllocatedBytesForCurrentThread() - _allocated;
                Cpu = process.TotalProcessorTime - _cpu;
                Value = value;
            }
        }
    }
}
