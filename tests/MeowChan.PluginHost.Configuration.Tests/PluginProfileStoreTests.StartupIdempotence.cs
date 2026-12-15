using System.Text.Json;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Contracts;

namespace MeowChan.PluginHost.Configuration.Tests;

public sealed partial class PluginProfileStoreTests
{
    private static readonly string[] Restricted = ["restricted.source"];

    [Fact]
    public async Task RepeatedBundleMovesRetireUnreferencedPathsAndKeepRollbackAndOwnership()
    {
        var store = Store();
        var first = await Delivered("install-0", "0");
        var state = await store.ApplyBundledStartupAsync([first.Candidate], [first.Proof], [], 0);
        var previous = first;
        for (int i = 1; i <= 10; i++)
        {
            byte[] before = File.ReadAllBytes(store.StorePath);
            var current = await Delivered($"install-{i}", $"build-{i}");
            state = await store.ApplyBundledStartupAsync([current.Candidate], [current.Proof], [], state.Revision);
            var plugin = Assert.Single(state.Plugins);
            Assert.Equal(current.Candidate.CandidateId, plugin.Active!.CandidateId);
            Assert.Equal(previous.Candidate.CandidateId, plugin.LastGood!.CandidateId);
            Assert.Equal(2, plugin.Candidates.Count);
            Assert.False(Assert.Single(plugin.Candidates, c => c.CandidateId == previous.Candidate.CandidateId).IsPresent);
            if (i >= 2)
            {
                string backup = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(store.StorePath)!, "state.pre-inventory-*.json"));
                if (i == 2) Assert.Equal(before, File.ReadAllBytes(backup));
            }
            previous = current;
        }
        var again = await Store().ApplyBundledStartupAsync([previous.Candidate], [previous.Proof], [], state.Revision);
        Assert.Equal(state.Revision, again.Revision);

        var foreign = first.Candidate with { PluginId = "other.plugin", Description = first.Candidate.Description! with { PluginId = "other.plugin" } };
        await Assert.ThrowsAsync<ArgumentException>(() => store.ObserveCandidateAsync(foreign, state.Revision));
        var pinned = await store.SelectRollbackAsync(first.Candidate.PluginId, state.Revision);
        var restarted = await store.ApplyStartupAsync([foreign], pinned.Revision);
        var retained = Assert.Single(restarted.Plugins);
        Assert.Equal(pinned.Plugins[0].Pinned!.ExecutionRevision, retained.Active!.ExecutionRevision);
        Assert.Contains("identity changed", Assert.Single(retained.Candidates, c => c.CandidateId == foreign.CandidateId).Problem);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InventoryCleanupRetriesOnlyWithTheExactBackup(bool intact)
    {
        var store = Store();
        var original = await Delivered("install-0", "0");
        var moved = await Delivered("install-1", "1");
        var latest = await Delivered("install-2", "2");
        var state = await store.ApplyBundledStartupAsync([original.Candidate], [original.Proof], [], 0);
        state = await store.ApplyBundledStartupAsync([moved.Candidate], [moved.Proof], [], state.Revision);
        byte[] before = File.ReadAllBytes(store.StorePath);
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(before));
        string backup = Path.Combine(Path.GetDirectoryName(store.StorePath)!, $"state.pre-inventory-{hash}.json");
        byte[] saved = intact ? before : [0];
        File.WriteAllBytes(backup, saved);
        if (intact)
        {
            var next = await Store().ApplyBundledStartupAsync([latest.Candidate], [latest.Proof], [], state.Revision);
            Assert.Equal(2, Assert.Single(next.Plugins).Candidates.Count);
            var again = await Store().ApplyBundledStartupAsync([latest.Candidate], [latest.Proof], [], next.Revision);
            Assert.Equal(next.Revision, again.Revision);
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(() => Store().ApplyBundledStartupAsync([latest.Candidate], [latest.Proof], [], state.Revision));
            Assert.Equal(before, File.ReadAllBytes(store.StorePath));
        }
        Assert.Equal(saved, File.ReadAllBytes(backup));
    }

    [Fact]
    public async Task RepeatedInPlaceBuildsKeepTheCurrentAndRollbackProofsWithinBoundedHistory()
    {
        var store = Store();
        var state = await store.ReadAsync();
        for (int i = 0; i < 12; i++)
        {
            var build = await Delivered("same-install", $"build-{i}");
            state = await store.ApplyBundledStartupAsync([build.Candidate], [build.Proof], [], state.Revision);
            Assert.Equal(build.Proof.ExecutionRevision, Assert.Single(state.Plugins).Active!.ExecutionRevision);
        }
        using var envelope = JsonDocument.Parse(File.ReadAllBytes(store.StorePath));
        using var payload = JsonDocument.Parse(envelope.RootElement.GetProperty("payload").GetBytesFromBase64());
        var proofs = payload.RootElement.GetProperty("provenance").EnumerateArray()
            .Select(proof => proof.GetProperty("executionRevision").GetString()).ToArray();
        Assert.Contains(state.Plugins[0].Active!.ExecutionRevision, proofs);
        Assert.Contains(state.Plugins[0].LastGood!.ExecutionRevision, proofs);
        Assert.InRange(proofs.Length, 2, 4);
    }

    [Fact]
    public async Task CleanStartupsOnUnchangedProfileKeepRevisionAndFileBytes()
    {
        PluginProfileStore store = Store();
        PluginCandidateObservation candidate = Candidate("a");
        PluginProfileSnapshot state = await store.ApplyBundledStartupAsync([candidate], [], Restricted, 0);
        // The first starts establish the build and settle LastGood. From there on nothing changes.
        state = await store.ApplyBundledStartupAsync([candidate], [], Restricted, state.Revision);
        long revision = state.Revision;
        long lifecycle = Assert.Single(state.Plugins).LifecycleRevision;
        byte[] bytes = File.ReadAllBytes(store.StorePath);
        DateTime written = File.GetLastWriteTimeUtc(store.StorePath);
        Assert.Equal(2, Version(store.StorePath));

        for (int start = 0; start < 7; start++)
        {
            state = await Store().ApplyBundledStartupAsync([candidate], [], Restricted, state.Revision);
            Assert.Equal(revision, state.Revision);
            Assert.Equal(lifecycle, Assert.Single(state.Plugins).LifecycleRevision);
            Assert.Equal("a", Active(state).ExecutionRevision);
            Assert.Equal(bytes, File.ReadAllBytes(store.StorePath));
        }
        Assert.Equal(written, File.GetLastWriteTimeUtc(store.StorePath));
        Assert.Equal(revision, (await Store().ReadAsync()).Revision);
    }

    [Fact]
    public async Task V1ProfileIsStillWrittenAndMigratedByStartup()
    {
        PluginProfileStore store = Store();
        PluginCandidateObservation candidate = Candidate("a");
        PluginProfileSnapshot state = await store.ApplyStartupAsync([candidate], 0); // v1 envelope
        state = await store.ApplyStartupAsync([candidate], state.Revision);
        Assert.Equal(1, Version(store.StorePath));
        byte[] v1 = File.ReadAllBytes(store.StorePath);
        long revision = state.Revision;

        // Even a startup that changes no plugin entry still goes through the writer for v1 ...
        state = await store.ApplyStartupAsync([candidate], state.Revision);
        Assert.Equal(revision + 1, state.Revision);
        Assert.Equal(1, Version(store.StorePath));
        // ... and the bundled startup migrates it to the delivered format with the backup kept.
        state = await store.ApplyBundledStartupAsync([candidate], [], Restricted, state.Revision);
        Assert.Equal(2, Version(store.StorePath));
        Assert.True(File.Exists(store.PreV2BackupPath));
        Assert.NotEqual(v1, File.ReadAllBytes(store.StorePath));
    }

    private static int Version(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("version").GetInt32();
    }

    [Fact]
    public async Task StaleActiveIsStillClearedAndRecordedWhenTheBuildDisappears()
    {
        PluginProfileStore store = Store();
        PluginCandidateObservation candidate = Candidate("a");
        PluginProfileSnapshot state = await store.ApplyBundledStartupAsync([candidate], [], Restricted, 0);
        state = await store.ApplyBundledStartupAsync([candidate], [], Restricted, state.Revision);
        long revision = state.Revision;
        long lifecycle = state.Plugins[0].LifecycleRevision;
        Assert.NotNull(state.Plugins[0].Active);
        byte[] before = File.ReadAllBytes(store.StorePath);

        // The recorded Active build is no longer present at startup: it must not stay active.
        state = await store.ApplyBundledStartupAsync([], [], Restricted, state.Revision);
        Assert.Equal(revision + 1, state.Revision);
        Assert.Null(state.Plugins[0].Active);
        Assert.NotNull(state.Plugins[0].Problem);
        Assert.Equal("a", state.Plugins[0].LastGood!.ExecutionRevision);
        Assert.Equal(lifecycle + 1, state.Plugins[0].LifecycleRevision);
        Assert.NotEqual(before, File.ReadAllBytes(store.StorePath));
        Assert.Null((await Store().ReadAsync()).Plugins[0].Active);

        // Recovery is a real change as well, and afterwards the profile is quiet again.
        state = await store.ApplyBundledStartupAsync([candidate], [], Restricted, state.Revision);
        Assert.Equal("a", Active(state).ExecutionRevision);
        long settled = state.Revision;
        state = await store.ApplyBundledStartupAsync([candidate], [], Restricted, state.Revision);
        Assert.Equal(settled, state.Revision);
    }
}
