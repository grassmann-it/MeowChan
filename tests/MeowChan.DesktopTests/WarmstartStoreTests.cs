using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using MeowChan.Desktop.Warmstart;
using MeowChan.Persistence;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

public sealed class WarmstartStoreTests(ITestOutputHelper output)
{
    private const string Section = "downloads";
    private const int Schema = 7;

    [Fact]
    public async Task StartingCanReadButCannotCaptureAndPublishingUsesAWorker()
    {
        using var profile = new Workspace(ready: false);
        int captures = 0;
        profile.Store.Writer.Offer(Section, Schema, "starting", () =>
        {
            Interlocked.Increment(ref captures);
            return "[]"u8.ToArray();
        });
        await profile.Store.Writer.FlushAsync(CancellationToken.None);
        Assert.Equal(0, captures);
        Assert.False(File.Exists(profile.SectionPath));

        profile.Lease.Admission.CompleteStartup();
        int requestThread = 0;
        int captureThread = 0;
        int replaceThread = 0;
        bool durable = false;
        profile.Store.BeforeReplaceForTests = () => replaceThread = Environment.CurrentManagedThreadId;
        profile.Store.CheckpointPersisted += (_, _) => durable = true;
        await Task.Factory.StartNew(() =>
        {
            requestThread = Environment.CurrentManagedThreadId;
            profile.Store.Writer.Offer(Section, Schema, "ready", () =>
            {
                captureThread = Environment.CurrentManagedThreadId;
                return "\"ready\""u8.ToArray();
            });
            return profile.Store.Writer.FlushAsync(CancellationToken.None);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        Assert.True(durable);
        Assert.NotEqual(requestThread, captureThread);
        Assert.NotEqual(requestThread, replaceThread);
        AssertPayload(profile.Store, "\"ready\"");

        using var restarted = new Workspace(profile, ready: false);
        AssertPayload(restarted.Store, "\"ready\"");
    }

    [Theory]
    [InlineData(false, "\"old\"")]
    [InlineData(true, "\"new\"")]
    public async Task InterruptedReplaceKeepsCompleteReadableGenerations(bool afterReplace, string expected)
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "\"old\"");
        AssertPayload(profile.Store, "\"old\"");

        Action abort = () => throw new IOException("Injected interruption.");
        if (afterReplace) profile.Store.AfterReplaceForTests = abort;
        else profile.Store.BeforeReplaceForTests = abort;
        await PublishAsync(profile.Store, "\"new\"");

        AssertPayload(profile.Store, expected);
        Assert.True(File.Exists(profile.SectionPath));
        Assert.Equal(afterReplace, File.Exists(profile.PreviousPath));
        if (afterReplace)
        {
            // The completed replace demoted the previous complete generation; it still reads.
            File.Delete(profile.SectionPath);
            AssertPayload(profile.Store, "\"old\"");
        }
    }

    [Fact]
    public async Task LeaseConflictIsTypedAndRetriedUntilTheProfileMonitorIsFree()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "\"cached\"");
        using ProfileAdmissionToken admission = profile.Lease.Admission.EnterOrdinaryWriter();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task holder = Task.Run(() => profile.Lease.RunStoreWrite(admission, () =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Lease holder was never released.");
            return true;
        }));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal(WarmstartMissReason.LeaseBusy, profile.Store.TryRead(Section, Schema, default).Reason);

            int attempts = 0;
            Task<WarmstartRead> retry = WarmstartReadRetry.ReadAsync(() =>
            {
                Interlocked.Increment(ref attempts);
                return profile.Store.TryRead(Section, Schema, default);
            }, () => false, CancellationToken.None, initialDelayMs: 2, maximumDelayMs: 10);
            await Task.Delay(TimeSpan.FromMilliseconds(25));
            release.Set();
            WarmstartRead result = await retry.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(result.IsHit);
            Assert.Equal("\"cached\"", Encoding.UTF8.GetString(result.Payload.Span));
            Assert.True(Volatile.Read(ref attempts) >= 2);
        }
        finally
        {
            release.Set();
            await holder.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task PreviousGenerationServesReadsWhenPrimaryIsCorruptOrMissing()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "\"old\"");
        await PublishAsync(profile.Store, "\"new\"");
        Assert.True(File.Exists(profile.PreviousPath));
        AssertPayload(profile.Store, "\"new\"");

        byte[] corrupt = File.ReadAllBytes(profile.SectionPath);
        corrupt[^3] = (byte)'x';
        File.WriteAllBytes(profile.SectionPath, corrupt);
        AssertPayload(profile.Store, "\"old\"");

        File.Delete(profile.SectionPath);
        AssertPayload(profile.Store, "\"old\"");
    }

    [Fact]
    public async Task TypedRejectionFallsBackToTheRetainedGeneration()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "\"old\"");
        await PublishAsync(profile.Store, "\"new\"");

        WarmstartRead result = profile.Store.TryRead(Section, Schema, default,
            payload => Encoding.UTF8.GetString(payload.Span) == "\"old\"");
        Assert.True(result.IsHit);
        Assert.Equal("\"old\"", Encoding.UTF8.GetString(result.Payload.Span));

        WarmstartRead none = profile.Store.TryRead(Section, Schema, default, _ => false);
        Assert.False(none.IsHit);
        Assert.Equal(WarmstartMissReason.Parse, none.Reason);
    }

    [Fact]
    public async Task InvalidPrimaryWithAValidRetainedGenerationKeepsTheRetainedCopy()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "\"first\"");
        await PublishAsync(profile.Store, "\"second\"");
        byte[] retainedBefore = File.ReadAllBytes(profile.PreviousPath);

        byte[] corrupt = File.ReadAllBytes(profile.SectionPath);
        corrupt[^3] = (byte)'x';
        File.WriteAllBytes(profile.SectionPath, corrupt);
        await PublishAsync(profile.Store, "\"third\"");

        AssertPayload(profile.Store, "\"third\"");
        Assert.Equal(retainedBefore, File.ReadAllBytes(profile.PreviousPath));
        File.Delete(profile.SectionPath);
        AssertPayload(profile.Store, "\"first\"");
    }

    [Fact]
    public async Task DisablingAndRevokingDeleteBothGenerations()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "[1]");
        await PublishAsync(profile.Store, "[2]");
        Assert.True(File.Exists(profile.PreviousPath));

        profile.Store.ApplySettings(new Config { WarmstartCacheLimitMiB = 0, SaveUrlsOnExit = true });
        Assert.Empty(Directory.GetFiles(profile.CacheDirectory));

        profile.Store.ApplySettings(new Config { WarmstartCacheLimitMiB = 16, SaveUrlsOnExit = true });
        await PublishAsync(profile.Store, "[3]");
        await PublishAsync(profile.Store, "[4]");
        Assert.True(File.Exists(profile.PreviousPath));
        profile.Store.Writer.Invalidate(Section);
        Assert.Empty(Directory.GetFiles(profile.CacheDirectory));
    }

    [Fact]
    public async Task OutOfSpaceAfterCreatingTemporaryFileLeavesOldBytes()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "[1]");
        byte[] before = File.ReadAllBytes(profile.SectionPath);
        profile.Store.BeforeTempFlushForTests = () => throw new IOException("Injected ENOSPC.");
        await PublishAsync(profile.Store, "[2]");
        Assert.Equal(before, File.ReadAllBytes(profile.SectionPath));
        AssertPayload(profile.Store, "[1]");
    }

    [Fact]
    public async Task RejectsWrongHashSchemaIdentityGenerationAndCopiedDirectory()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "\"good\"");
        Assert.Equal(WarmstartMissReason.Schema, profile.Store.TryRead(Section, Schema + 1, default).Reason);

        byte[] original = File.ReadAllBytes(profile.SectionPath);
        byte[] tampered = original.ToArray();
        tampered[^3] = (byte)'x';
        File.WriteAllBytes(profile.SectionPath, tampered);
        Assert.Equal(WarmstartMissReason.Hash, profile.Store.TryRead(Section, Schema, default).Reason);

        foreach (string field in new[] { "profileId", "profileGeneration" })
        {
            var document = JsonNode.Parse(original)!.AsObject();
            document["header"]![field] = Guid.NewGuid().ToString();
            File.WriteAllText(profile.SectionPath, document.ToJsonString());
            Assert.Equal(WarmstartMissReason.Identity, profile.Store.TryRead(Section, Schema, default).Reason);
            Assert.Equal(WarmstartMissReason.Identity,
                profile.Store.TryRead(Section, Schema, default, accept: null, displayOnly: true).Reason);
        }

        using var copy = new Workspace(profileId: profile.ProfileId, generation: profile.Generation);
        Directory.CreateDirectory(copy.CacheDirectory);
        File.WriteAllBytes(copy.SectionPath, original);
        Assert.Equal(WarmstartMissReason.Identity, copy.Store.TryRead(Section, Schema, default).Reason);
    }

    [Fact]
    public async Task RejectsOversizeBeforePayloadAllocationEvenAfterLoweringLimit()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "\"" + new string('x', 64 * 1024) + "\"");
        var reduced = new Config { WarmstartSectionLimitKiB = 32, SaveUrlsOnExit = true };
        profile.Store.ApplySettings(reduced);
        profile.Store.BeforePayloadAllocationForTests = () => throw new ApplicationException("Payload allocation reached.");
        Assert.Equal(WarmstartMissReason.TooLarge, profile.Store.TryRead(Section, Schema, default).Reason);

        using (var file = File.OpenWrite(profile.SectionPath)) file.SetLength(32 * 1024 + 128);
        Assert.Equal(WarmstartMissReason.TooLarge, profile.Store.TryRead(Section, Schema, default).Reason);
    }

    [Fact]
    public async Task ReadSkipsLinkedFilesAndLinkedAncestor()
    {
        if (OperatingSystem.IsWindows()) return; // Windows test workers may lack symbolic link privileges.
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "[]");
        string target = Path.Combine(profile.Path, "unrelated.json");
        File.Move(profile.SectionPath, target);
        File.CreateSymbolicLink(profile.SectionPath, target);
        Assert.Equal(WarmstartMissReason.Io, profile.Store.TryRead(Section, Schema, default).Reason);
        await PublishAsync(profile.Store, "[2]");
        Assert.True(new FileInfo(profile.SectionPath).LinkTarget != null);
        Assert.Contains("\"payload\":[]", File.ReadAllText(target), StringComparison.Ordinal);

        File.Delete(profile.SectionPath);
        string moved = Path.Combine(profile.Path, "other");
        Directory.Move(profile.CacheDirectory, moved);
        File.Move(target, Path.Combine(moved, Section + ".json"));
        Directory.CreateSymbolicLink(profile.CacheDirectory, moved);
        Assert.Equal(WarmstartMissReason.Io, profile.Store.TryRead(Section, Schema, default).Reason);
    }

    [Fact]
    public async Task DisableCleansEntriesAndCrashTempsWhileKeepingAuthoritativeFiles()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "[]");
        string authority = Path.Combine(profile.Path, "saved_urls.json");
        File.WriteAllText(authority, "[1]");
        string orphan = Path.Combine(profile.CacheDirectory, ".warmstart-" + Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllText(orphan, "partial");

        var disabled = new Config { WarmstartCacheLimitMiB = 0, SaveUrlsOnExit = true };
        profile.Store.ApplySettings(disabled);
        Assert.Empty(Directory.GetFiles(profile.CacheDirectory));
        Assert.Equal(WarmstartMissReason.Disabled, profile.Store.TryRead(Section, Schema, default).Reason);
        Assert.Equal("[1]", File.ReadAllText(authority));
        await PublishAsync(profile.Store, "[2]");
        Assert.False(File.Exists(profile.SectionPath));
    }

    [Fact]
    public async Task ProfileQuotaCountsCurrentFileAndItsReplacement()
    {
        using var profile = new Workspace(config: new Config
        {
            WarmstartCacheLimitMiB = 1, WarmstartSectionLimitKiB = 800, SaveUrlsOnExit = true,
        });
        string old = "\"" + new string('x', 540 * 1024) + "\"";
        await PublishAsync(profile.Store, old);
        AssertPayload(profile.Store, old);
        await PublishAsync(profile.Store, "\"" + new string('y', 540 * 1024) + "\"");
        AssertPayload(profile.Store, old);
        Assert.Single(Directory.GetFiles(profile.CacheDirectory));
    }

    [Fact]
    public async Task RevocationDiscardsCaptureAlreadyInFlight()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "[1]");
        int replacements = 0;
        profile.Store.AfterReplaceForTests = () => Interlocked.Increment(ref replacements);
        using var capturing = new ManualResetEventSlim();
        using var finishCapture = new ManualResetEventSlim();

        profile.Store.Writer.Offer(Section, Schema, "pending", () =>
        {
            capturing.Set();
            if (!finishCapture.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return "[2]"u8.ToArray();
        });
        Task flush = profile.Store.Writer.FlushAsync(CancellationToken.None);
        try
        {
            Assert.True(capturing.Wait(TimeSpan.FromSeconds(10)));
            profile.Store.Writer.Invalidate(Section);
            Assert.False(File.Exists(profile.SectionPath));
        }
        finally
        {
            finishCapture.Set();
            await flush.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Equal(0, replacements);
        Assert.Equal(WarmstartMissReason.Missing, profile.Store.TryRead(Section, Schema, default).Reason);
    }

    [Fact]
    public async Task RevocationAfterTempFlushPreventsReplace()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "[1]");
        using var staged = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int replacements = 0;
        profile.Store.AfterReplaceForTests = () => Interlocked.Increment(ref replacements);
        profile.Store.BeforeReplaceForTests = () =>
        {
            staged.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        };
        Task flush = PublishAsync(profile.Store, "[2]");
        Task revoke = Task.CompletedTask;
        try
        {
            Assert.True(staged.Wait(TimeSpan.FromSeconds(10)));
            revoke = Task.Run(() => profile.Store.Writer.Invalidate(Section));
            Assert.True(SpinWait.SpinUntil(() => !profile.Store.TryGetPublication(Section, out _),
                TimeSpan.FromSeconds(10)));
        }
        finally
        {
            release.Set();
            await Task.WhenAll(flush, revoke).WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Equal(0, replacements);
        Assert.Empty(Directory.GetFiles(profile.CacheDirectory));
    }

    [Fact]
    public async Task RevokingDownloadsLeavesOtherSectionsAndStopsReadsBeforeAllocation()
    {
        using var profile = new Workspace();
        await PublishAsync(profile.Store, "[1]");
        profile.Store.Writer.Offer("other", Schema, "ready", () => "[2]"u8.ToArray());
        await profile.Store.Writer.FlushAsync(CancellationToken.None);
        profile.Store.ApplySettings(new Config { SaveUrlsOnExit = false });
        Assert.False(File.Exists(profile.SectionPath));
        Assert.Equal(WarmstartMissReason.Disabled, profile.Store.TryRead(Section, Schema, default).Reason);
        Assert.Equal("[2]", Encoding.UTF8.GetString(profile.Store.TryRead("other", Schema, default).Payload.Span));
    }

    [Fact]
    public async Task FailedSettingsSaveDoesNotEnablePublication()
    {
        using var profile = new Workspace(config: new Config { SaveUrlsOnExit = false });
        var enabled = new Config { SaveUrlsOnExit = true };
        Assert.Throws<IOException>(() => profile.Store.CommitSettings(enabled, () => throw new IOException("Injected settings failure.")));
        await PublishAsync(profile.Store, "[]");
        Assert.Equal(WarmstartMissReason.Disabled, profile.Store.TryRead(Section, Schema, default).Reason);
        Assert.False(File.Exists(profile.SectionPath));

        profile.Store.ApplySettings(enabled);
        await PublishAsync(profile.Store, "[2]");
        AssertPayload(profile.Store, "[2]");
    }

    [Fact]
    public async Task TerminalFlushUsesTheReservedAdmissionAfterOrdinaryWritersAreSealed()
    {
        using var profile = new Workspace();
        using ProfileAdmissionToken terminal = profile.Lease.Admission.EnterOrdinaryWriter();
        profile.Store.Writer.Offer(Section, Schema, "final", () => "[1]"u8.ToArray());
        profile.Lease.Admission.BeginShutdown();
        await profile.Store.Writer.FlushTerminalAsync(terminal, CancellationToken.None);
        AssertPayload(profile.Store, "[1]");
    }

    [Fact]
    public void ConfigUsesTheSameBoundsAsTheStore()
    {
        var config = new Config();
        Assert.Equal(16L * 1024 * 1024, WarmstartBudget.FromConfig(config).CacheBytes);
        Assert.Equal(256 * 1024, WarmstartBudget.FromConfig(config).SectionBytes);
        Assert.Equal(8 * 1024 * 1024, WarmstartBudget.FromConfig(config).MemoryBytes);
        config.WarmstartCacheLimitMiB = -1;
        Assert.Equal(nameof(Config.WarmstartCacheLimitMiB), Assert.Throws<ArgumentOutOfRangeException>(config.Validate).ParamName);
        config.WarmstartCacheLimitMiB = 0;
        config.WarmstartSectionLimitKiB = 31;
        Assert.Equal(nameof(Config.WarmstartSectionLimitKiB), Assert.Throws<ArgumentOutOfRangeException>(config.Validate).ParamName);
        config.WarmstartSectionLimitKiB = 2048;
        config.WarmstartMemoryLimitMiB = 65;
        Assert.Equal(nameof(Config.WarmstartMemoryLimitMiB), Assert.Throws<ArgumentOutOfRangeException>(config.Validate).ParamName);
    }

    [Fact]
    public async Task ModelReservationsShareTheReadBudgetAndReleaseItOnDispose()
    {
        const int memoryBytes = 1024 * 1024;
        using var profile = new Workspace(config: new Config { WarmstartMemoryLimitMiB = 1, SaveUrlsOnExit = true });
        await PublishAsync(profile.Store, "[]");
        var modelReservation = profile.Store.TryReserveModelBytes(memoryBytes);
        Assert.NotNull(modelReservation);
        using (modelReservation)
            Assert.Equal(WarmstartMissReason.TooLarge, profile.Store.TryRead(Section, Schema, default).Reason);
        AssertPayload(profile.Store, "[]");
    }

    [Fact]
    public async Task WarmReadPerformance256KiB()
    {
        using var profile = new Workspace();
        const int bytes = 256 * 1024;
        // Exact size with many tokens, similar to records in a section.
        string payload = "[" + string.Join(',', Enumerable.Repeat("\"" + new string('x', 253) + "\"", 1023))
            + ",\"" + new string('y', 252) + "\"]";
        Assert.Equal(bytes, Encoding.UTF8.GetByteCount(payload));
        await PublishAsync(profile.Store, payload);
        for (int i = 0; i < 3; i++)
            Assert.Equal(bytes, profile.Store.TryRead(Section, Schema, default).Payload.Length);

        var samples = new (double Ms, long Allocated)[5];
        for (int i = 0; i < samples.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            var result = profile.Store.TryRead(Section, Schema, default);
            samples[i] = (Stopwatch.GetElapsedTime(start).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - allocated);
            Assert.Equal(bytes, result.Payload.Length);
        }
        output.WriteLine("run\tread_and_validate_ms\tallocated_bytes");
        for (int i = 0; i < samples.Length; i++)
            output.WriteLine(FormattableString.Invariant($"{i + 1}\t{samples[i].Ms:F4}\t{samples[i].Allocated}"));
        double median = samples.Select(sample => sample.Ms).Order().ElementAt(samples.Length / 2);
        output.WriteLine(FormattableString.Invariant($"median\t{median:F4}\t{samples.Select(s => s.Allocated).Order().ElementAt(samples.Length / 2)}"));
        output.WriteLine(FormattableString.Invariant($"max\t{samples.Max(s => s.Ms):F4}\t{samples.Max(s => s.Allocated)}"));
        Assert.All(samples, sample => Assert.InRange(sample.Allocated, bytes, 2L * bytes));
        // The native Mac runners measured comparable medians on both architectures.
        int budget = OperatingSystem.IsMacOS() ? 12 : 5;
        Assert.True(median <= budget, FormattableString.Invariant(
            $"Warm 256 KiB read and validation took {median:F4} ms (median of {samples.Length}, limit {budget} ms)."));
    }

    private static void AssertPayload(WarmstartStore store, string expected)
    {
        var read = store.TryRead(Section, Schema, default);
        Assert.NotNull(read.Header);
        Assert.Equal(expected, Encoding.UTF8.GetString(read.Payload.Span));
    }

    private static Task PublishAsync(WarmstartStore store, string json)
    {
        store.Writer.Offer(Section, Schema, "revision", () => Encoding.UTF8.GetBytes(json));
        return store.Writer.FlushAsync(CancellationToken.None);
    }

    private sealed class Workspace : IDisposable
    {
        private readonly bool _ownsDirectory;
        internal string Path { get; }
        internal string CacheDirectory => System.IO.Path.Combine(Path, "cache", "warmstart-v1");
        internal string SectionPath => System.IO.Path.Combine(CacheDirectory, Section + ".json");
        internal string PreviousPath => SectionPath + ".prev";
        internal Guid ProfileId { get; }
        internal Guid Generation { get; }
        internal ProfileLease Lease { get; }
        internal WarmstartStore Store { get; }

        internal Workspace(bool ready = true, Guid? profileId = null, Guid? generation = null, Config? config = null)
            : this(System.IO.Path.Combine(Physical(new DirectoryInfo(System.IO.Path.GetTempPath())), "warmstart-" + Guid.NewGuid().ToString("N")),
                ready, profileId ?? Guid.NewGuid(), generation ?? Guid.NewGuid(), config, ownsDirectory: true) { }

        internal Workspace(Workspace previous, bool ready)
            : this(Release(previous), ready, previous.ProfileId, previous.Generation, null, ownsDirectory: false) { }

        private Workspace(string path, bool ready, Guid profileId, Guid generation, Config? config, bool ownsDirectory)
        {
            Path = path;
            ProfileId = profileId;
            Generation = generation;
            _ownsDirectory = ownsDirectory;
            Lease = ProfileLease.Acquire(path);
            if (ready) Lease.Admission.CompleteStartup();
            Store = new(Lease, profileId, generation, config ?? new Config { SaveUrlsOnExit = true });
        }

        public void Dispose()
        {
            Lease.Dispose();
            if (_ownsDirectory) Directory.Delete(Path, recursive: true);
        }

        private static string Release(Workspace profile)
        {
            profile.Lease.Dispose();
            return profile.Path;
        }

        private static string Physical(DirectoryInfo directory)
        {
            if (directory.LinkTarget is not null)
                return Physical(new DirectoryInfo(directory.ResolveLinkTarget(returnFinalTarget: true)!.FullName));
            return directory.Parent is null ? directory.FullName : System.IO.Path.Combine(Physical(directory.Parent), directory.Name);
        }
    }
}
