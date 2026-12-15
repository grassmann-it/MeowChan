using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Transfer;
using Xunit.Abstractions;

namespace MeowChan.Tests.Transfer;

// Real process death (SIGKILL of the whole test-host tree) at each import checkpoint, not a
// thrown exception. Opt-in with MEOWCHAN_CRASH_RUN=1; the child half runs only when spawned.
public sealed class NativeV2ImportCrashTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(120);

    [CrashRunTheory]
    [InlineData(nameof(NativeMediaImportPhase.PreparingSaved))]
    [InlineData(nameof(NativeMediaImportPhase.OperationsParentCreated))]
    [InlineData(nameof(NativeMediaImportPhase.CandidateDirectoryCreated))]
    [InlineData(nameof(NativeMediaImportPhase.CandidateReady))]
    [InlineData(nameof(NativeMediaImportPhase.PreparedSaved))]
    [InlineData(nameof(NativeMediaImportPhase.CandidateVerified))]
    [InlineData(nameof(NativeMediaImportPhase.BeforeSqlCommit))]
    [InlineData(nameof(NativeMediaImportPhase.SqlCommitted))]
    public async Task KillingTheProcessAtAnImportCheckpointLeavesAnOpenableCatalogAndAnHonestGuard(string phase)
    {
        string root = await KillAtCheckpointAsync(nameof(NativeV2ImportCrashTests) + "." + nameof(ChildCommitsUntilTheCheckpointAndWaits), phase, output);
        try
        {
            string profile = Path.Combine(root, "profile");
            bool published = NativeV2ImportFixture.PayloadFiles(profile).ContainsValue(NativeV2ImportFixture.Hash(NativeV2ImportFixture.Original));
            string guard;
            using (ProfileLease lease = ProfileLease.Acquire(profile))
            await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
            {
                try { await catalog.EnsureNativeMediaRecoveryClearAsync(); guard = "clear"; }
                catch (InvalidDataException error) { guard = "blocked: " + error.Message; }
            }
            output.WriteLine($"phase={phase} guard={guard} payloadOnDisk={published}");
            // A committed SQL transaction survives the kill and lets startup continue.
            if (phase == nameof(NativeMediaImportPhase.SqlCommitted)) { Assert.Equal("clear", guard); Assert.True(published); return; }
            // Any earlier kill leaves a durable Preparing/Prepared row that blocks startup until discarded.
            Assert.StartsWith("blocked", guard);
            await NativeV2ImportFixture.AssertDiscardClearsStartupAndReimportCommitsAsync(profile, Path.Combine(root, "stage"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Starts the named child test, SIGKILLs its test host at the checkpoint and returns the workspace root.</summary>
    internal static async Task<string> KillAtCheckpointAsync(string childTest, string phase, ITestOutputHelper? output = null)
    {
        using TempDirectory invocation = new();
        string marker = Path.Combine(invocation.Path, "checkpoint");
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = invocation.Path,
            ArgumentList =
            {
                "vstest", typeof(NativeV2ImportCrashTests).Assembly.Location,
                "--TestCaseFilter:FullyQualifiedName~" + childTest,
                "--ResultsDirectory:" + invocation.Path, "--Logger:console;verbosity=normal"
            },
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        start.Environment["MEOWCHAN_CRASH_CHILD"] = phase;
        start.Environment["MEOWCHAN_CRASH_MARKER"] = marker;
        start.Environment.Remove("MEOWCHAN_CRASH_RUN");
        string context = $"child={childTest} phase={phase} platform={RuntimeInformation.RuntimeIdentifier}";
        output?.WriteLine($"Starting {context}");
        using Process child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {context}.");
        Task<string> stdout = child.StandardOutput.ReadToEndAsync();
        Task<string> stderr = child.StandardError.ReadToEndAsync();
        string markerState = "waiting";
        string? root = null;
        Exception? failure = null;
        try
        {
            using CancellationTokenSource timeout = new(Deadline);
            while (!File.Exists(marker))
            {
                if (child.HasExited) throw new InvalidOperationException("The child ended before publishing its checkpoint.");
                await Task.Delay(50, timeout.Token);
            }
            string[] parts = File.ReadAllLines(marker);
            markerState = "published";
            if (parts.Length != 3 || !int.TryParse(parts[0], out int pid) || pid <= 0 || pid == child.Id
                || parts[1] != phase || !Path.IsPathFullyQualified(parts[2]) || !Directory.Exists(parts[2]))
                throw new InvalidDataException("Invalid checkpoint marker: " + string.Join(" | ", parts));
            markerState = $"published, host PID {pid}";
            // SIGKILL exactly the test host that holds the checkpoint, then the launcher tree.
            using Process host = Process.GetProcessById(pid);
            host.Kill();
            await host.WaitForExitAsync().WaitAsync(Deadline);
            markerState += ", host terminated";
            root = parts[2];
        }
        catch (Exception error)
        {
            failure = error;
        }

        try
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync().WaitAsync(Deadline);
        }
        catch (Exception error)
        {
            failure = failure == null ? error : new AggregateException(failure, error);
        }

        string progressPath = marker + ".progress";
        string progress = File.Exists(progressPath) ? File.ReadAllText(progressPath) : "(none)";
        string diagnostics = $"{context} marker={markerState} launcher PID={child.Id} "
            + $"exit={(child.HasExited ? child.ExitCode.ToString() : "still running")}\nprogress:\n{progress}";
        try
        {
            string[] streams = await Task.WhenAll(stdout, stderr).WaitAsync(Deadline);
            diagnostics += $"\nstdout:\n{streams[0]}\nstderr:\n{streams[1]}";
        }
        catch (Exception error)
        {
            failure = failure == null ? error : new AggregateException(failure, error);
        }
        if (failure != null) throw new InvalidOperationException(diagnostics, failure);
        output?.WriteLine(diagnostics);
        return root!;
    }

    internal static void RecordCheckpointProgress(string detail)
    {
        string marker = Environment.GetEnvironmentVariable("MEOWCHAN_CRASH_MARKER")!;
        File.AppendAllText(marker + ".progress", detail + Environment.NewLine);
    }

    /// <summary>Child side: publishes the PID, phase and workspace root at the checkpoint, then holds forever.</summary>
    internal static void HoldAtCheckpoint(string root)
    {
        string marker = Environment.GetEnvironmentVariable("MEOWCHAN_CRASH_MARKER")!;
        string phase = Environment.GetEnvironmentVariable("MEOWCHAN_CRASH_CHILD")!;
        File.WriteAllText(marker + ".tmp", $"{Environment.ProcessId}\n{phase}\n{root}");
        File.Move(marker + ".tmp", marker);
        Thread.Sleep(Timeout.Infinite);
    }

    [CrashChildFact]
    public async Task ChildCommitsUntilTheCheckpointAndWaits()
    {
        string target = Environment.GetEnvironmentVariable("MEOWCHAN_CRASH_CHILD")!;
        // Never disposed: the parent kills this process while the checkpoint holds.
        NativeV2ImportFixture f = await NativeV2ImportFixture.CreateAsync();
        ProfileAdmissionToken admission = await f.ExclusiveAsync();
        await f.CommitAsync(admission, checkpoint: phase =>
        {
            if (phase.ToString() == target) HoldAtCheckpoint(f.Files.Root);
        });
        throw new InvalidOperationException("The checkpoint " + target + " was not reached.");
    }
}

public sealed class CrashRunTheoryAttribute : TheoryAttribute
{
    public CrashRunTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("MEOWCHAN_CRASH_RUN") != "1")
            Skip = "Real SIGKILL runs spawn test hosts; opt in with MEOWCHAN_CRASH_RUN=1.";
    }
}

public sealed class CrashChildFactAttribute : FactAttribute
{
    public CrashChildFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MEOWCHAN_CRASH_CHILD")))
            Skip = "Child half of the SIGKILL runs; started only by the parent test.";
    }
}
