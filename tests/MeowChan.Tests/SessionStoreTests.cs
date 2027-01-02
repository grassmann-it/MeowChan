using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class SessionStoreTests
{
    private const string ThreadUrl = "https://boards.4chan.org/g/thread/123";
    private const string BoardUrl = "https://boards.4chan.org/g/";
    private const string SuppressedUrl = "https://boards.4chan.org/g/thread/456";

    [Fact]
    public async Task MissingSessionLoadsEmptyWithoutCreatingSessionFiles()
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);

        SessionLoadResult result = await store.LoadAsync();

        Assert.False(result.Recovered);
        Assert.Null(result.Warning);
        Assert.Empty(result.Snapshot.ThreadUrls);
        Assert.Empty(result.Snapshot.BoardUrls);
        Assert.Empty(result.Snapshot.SuppressedThreadUrls);
        Assert.Empty(result.Snapshot.DownloadDirectories);
        Assert.False(File.Exists(SessionPath(directory)));
        Assert.False(File.Exists(SessionPath(directory) + ".bak"));
    }

    [Fact]
    public async Task SaveRoundTripsSuppressionAndAssignedRootsWithPreviousSnapshotBackup()
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        SessionSnapshot initial = FullSnapshot(directory.Path);
        await store.SaveAsync(initial);
        string original = File.ReadAllText(SessionPath(directory));

        SessionSnapshot changed = new SessionSnapshot
        {
            BoardUrls = new[] { BoardUrl },
            SuppressedThreadUrls = new[] { ThreadUrl, SuppressedUrl },
            DownloadDirectories = new Dictionary<string, string> { [BoardUrl] = directory.Path }
        };
        await store.SaveAsync(changed);
        SessionLoadResult loaded = await store.LoadAsync();

        Assert.False(loaded.Recovered);
        Assert.Null(loaded.Warning);
        Assert.Empty(loaded.Snapshot.ThreadUrls);
        Assert.Equal(changed.BoardUrls, loaded.Snapshot.BoardUrls);
        Assert.Equal(changed.SuppressedThreadUrls, loaded.Snapshot.SuppressedThreadUrls);
        Assert.Equal(directory.Path, loaded.Snapshot.DownloadDirectories[BoardUrl]);
        Assert.Equal(original, File.ReadAllText(SessionPath(directory) + ".bak"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public async Task SaveCapturesCollectionsBeforeReturningTheTask()
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        SessionSnapshot snapshot = FullSnapshot(directory.Path);

        Task save = store.SaveAsync(snapshot);
        snapshot.ThreadUrls[0] = SuppressedUrl;
        snapshot.DownloadDirectories.Clear();
        await save;

        SessionLoadResult loaded = await store.LoadAsync();
        Assert.Equal(new[] { ThreadUrl }, loaded.Snapshot.ThreadUrls);
        Assert.Equal(directory.Path, loaded.Snapshot.DownloadDirectories[ThreadUrl]);
    }

    [Fact]
    public async Task DiscoveryOriginRoundTripsAndMustReferToAnExistingWatch()
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        SessionSnapshot snapshot = FullSnapshot(directory.Path);
        snapshot.DiscoveredThreadUrls = [ThreadUrl];
        await store.SaveAsync(snapshot);
        Assert.Equal(new[] { ThreadUrl }, (await store.LoadAsync()).Snapshot.DiscoveredThreadUrls);
        snapshot.DiscoveredThreadUrls = [SuppressedUrl];
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(snapshot));
        Assert.Equal(new[] { ThreadUrl }, (await store.LoadAsync()).Snapshot.DiscoveredThreadUrls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyUrlListsLoadWithEmptyNewFields(bool hasSchemaVersion)
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        string schemaProperty = hasSchemaVersion ? "\"SchemaVersion\":1," : string.Empty;
        string original = $"{{{schemaProperty}\"ThreadUrls\":[\"{ThreadUrl}\"],\"BoardUrls\":[\"{BoardUrl}\"]}}";
        File.WriteAllText(SessionPath(directory), original);

        SessionLoadResult loaded = await store.LoadAsync();

        Assert.False(loaded.Recovered, loaded.Warning);
        Assert.Null(loaded.Warning);
        Assert.Equal(1, loaded.Snapshot.SchemaVersion);
        Assert.Equal(new[] { ThreadUrl }, loaded.Snapshot.ThreadUrls);
        Assert.Equal(new[] { BoardUrl }, loaded.Snapshot.BoardUrls);
        Assert.Empty(loaded.Snapshot.SuppressedThreadUrls);
        Assert.Empty(loaded.Snapshot.DownloadDirectories);
        Assert.Empty(loaded.Snapshot.DiscoveredThreadUrls);
        Assert.Equal(original, File.ReadAllText(SessionPath(directory)));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"SchemaVersion\":2}")]
    [InlineData("{\"ThreadUrls\":null}")]
    [InlineData("{\"BoardUrls\":null}")]
    [InlineData("{\"SuppressedThreadUrls\":null}")]
    [InlineData("{\"DownloadDirectories\":null}")]
    [InlineData("{\"ThreadUrls\":[null]}")]
    [InlineData("{\"ThreadUrls\":[\"relative/thread\"]}")]
    [InlineData("{\"BoardUrls\":[\"file:///tmp/local\"]}")]
    [InlineData("{\"DownloadDirectories\":{\"https://boards.4chan.org/g/\":\"relative\"}}")]
    public async Task InvalidSessionUsesEmptyRecoveryWithoutChangingOriginal(string invalidJson)
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        File.WriteAllText(SessionPath(directory), invalidJson);

        SessionLoadResult recovered = await store.LoadAsync();

        Assert.True(recovered.Recovered);
        Assert.NotNull(recovered.Warning);
        Assert.Empty(recovered.Snapshot.ThreadUrls);
        Assert.Empty(recovered.Snapshot.BoardUrls);
        Assert.Equal(invalidJson, File.ReadAllText(SessionPath(directory)));
        Assert.False(File.Exists(SessionPath(directory) + ".bak"));
    }

    [Fact]
    public async Task InvalidAbsoluteDownloadPathUsesRecoveryWithoutChangingOriginal()
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        SessionSnapshot invalid = new SessionSnapshot
        {
            DownloadDirectories = new Dictionary<string, string>
            {
                [ThreadUrl] = directory.Path + Path.DirectorySeparatorChar + "invalid\0path"
            }
        };
        string original = JsonSerializer.Serialize(invalid);
        File.WriteAllText(SessionPath(directory), original);

        SessionLoadResult recovered = await store.LoadAsync();

        Assert.True(recovered.Recovered);
        Assert.NotNull(recovered.Warning);
        Assert.Empty(recovered.Snapshot.DownloadDirectories);
        Assert.Equal(original, File.ReadAllText(SessionPath(directory)));
    }

    [Fact]
    public async Task LockedPrimaryFailsLoadingInsteadOfRecoveringAnOlderBackup()
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        await store.SaveAsync(FullSnapshot(directory.Path));
        await store.SaveAsync(new SessionSnapshot { ThreadUrls = new[] { SuppressedUrl } });
        string primary = File.ReadAllText(SessionPath(directory));
        string backup = File.ReadAllText(SessionPath(directory) + ".bak");

        using (FileStream locked = new FileStream(SessionPath(directory), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => store.LoadAsync());
        }

        SessionLoadResult loaded = await store.LoadAsync();
        Assert.False(loaded.Recovered);
        Assert.Equal(new[] { SuppressedUrl }, loaded.Snapshot.ThreadUrls);
        Assert.Equal(primary, File.ReadAllText(SessionPath(directory)));
        Assert.Equal(backup, File.ReadAllText(SessionPath(directory) + ".bak"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.corrupt-*"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LockedBackupFailsRecoveryInsteadOfActivatingEmptySession(bool missingPrimary)
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        const string damaged = "{invalid";
        string backup = JsonSerializer.Serialize(FullSnapshot(directory.Path));
        if (!missingPrimary)
            File.WriteAllText(SessionPath(directory), damaged);
        File.WriteAllText(SessionPath(directory) + ".bak", backup);

        using (FileStream locked = new FileStream(SessionPath(directory) + ".bak", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => store.LoadAsync());
        }

        SessionLoadResult recovered = await store.LoadAsync();
        Assert.True(recovered.Recovered);
        Assert.Equal(new[] { ThreadUrl }, recovered.Snapshot.ThreadUrls);
        if (missingPrimary)
            Assert.False(File.Exists(SessionPath(directory)));
        else
            Assert.Equal(damaged, File.ReadAllText(SessionPath(directory)));
        Assert.Equal(backup, File.ReadAllText(SessionPath(directory) + ".bak"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.corrupt-*"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LockedPrimaryOrBackupCannotBeReplacedOrQuarantinedBySave(bool lockBackup)
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        await store.SaveAsync(FullSnapshot(directory.Path));
        await store.SaveAsync(new SessionSnapshot { ThreadUrls = new[] { SuppressedUrl } });
        string primary = File.ReadAllText(SessionPath(directory));
        string backup = File.ReadAllText(SessionPath(directory) + ".bak");
        string lockedPath = SessionPath(directory) + (lockBackup ? ".bak" : string.Empty);

        using (FileStream locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => store.SaveAsync(new SessionSnapshot()));
            Assert.Empty(Directory.GetFiles(directory.Path, "*.corrupt-*"));
            Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
        }

        Assert.Equal(primary, File.ReadAllText(SessionPath(directory)));
        Assert.Equal(backup, File.ReadAllText(SessionPath(directory) + ".bak"));
        SessionLoadResult loaded = await store.LoadAsync();
        Assert.False(loaded.Recovered);
        Assert.Equal(new[] { SuppressedUrl }, loaded.Snapshot.ThreadUrls);
    }

    [Fact]
    public async Task CorruptPrimaryRecoversValidBackupAndExplicitSavePreservesDamagedInput()
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        await store.SaveAsync(FullSnapshot(directory.Path));
        string original = File.ReadAllText(SessionPath(directory));
        await store.SaveAsync(new SessionSnapshot());
        const string damaged = "{partial-session";
        File.WriteAllText(SessionPath(directory), damaged);

        SessionLoadResult recovered = await store.LoadAsync();

        Assert.True(recovered.Recovered);
        Assert.Contains("Recovered the session from backup", recovered.Warning);
        Assert.Equal(new[] { ThreadUrl }, recovered.Snapshot.ThreadUrls);
        Assert.Equal(damaged, File.ReadAllText(SessionPath(directory)));
        await store.SaveAsync(recovered.Snapshot);

        Assert.Equal(original, File.ReadAllText(SessionPath(directory) + ".bak"));
        string preserved = Assert.Single(Directory.GetFiles(directory.Path, "saved_urls.json.corrupt-*"));
        Assert.Equal(damaged, File.ReadAllText(preserved));
        Assert.False((await store.LoadAsync()).Recovered);
    }

    [Fact]
    public async Task CorruptPrimaryAndBackupRemainUntouchedWhenUsingEmptyRecovery()
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        File.WriteAllText(SessionPath(directory), "null");
        File.WriteAllText(SessionPath(directory) + ".bak", "{broken-backup");

        SessionLoadResult recovered = await store.LoadAsync();

        Assert.True(recovered.Recovered);
        Assert.NotNull(recovered.Warning);
        Assert.Empty(recovered.Snapshot.ThreadUrls);
        Assert.Equal("null", File.ReadAllText(SessionPath(directory)));
        Assert.Equal("{broken-backup", File.ReadAllText(SessionPath(directory) + ".bak"));
    }

    [Fact]
    public async Task InvalidNewSnapshotCannotOverwriteExistingSession()
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        await store.SaveAsync(FullSnapshot(directory.Path));
        string original = File.ReadAllText(SessionPath(directory));

        SessionSnapshot invalid = new SessionSnapshot { ThreadUrls = new[] { "not-a-url" } };
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(invalid));

        Assert.Equal(original, File.ReadAllText(SessionPath(directory)));
        Assert.False(File.Exists(SessionPath(directory) + ".bak"));
    }

    [Fact]
    public async Task PreCancelledSaveDoesNotChangeCurrentOrBackupSnapshot()
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        await store.SaveAsync(FullSnapshot(directory.Path));
        await store.SaveAsync(new SessionSnapshot { ThreadUrls = new[] { ThreadUrl } });
        string current = File.ReadAllText(SessionPath(directory));
        string backup = File.ReadAllText(SessionPath(directory) + ".bak");
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(new SessionSnapshot(), cancellation.Token));

        Assert.Equal(current, File.ReadAllText(SessionPath(directory)));
        Assert.Equal(backup, File.ReadAllText(SessionPath(directory) + ".bak"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnreadableSessionPathsPropagateAccessErrorsOnLoadAndSave(bool inaccessibleBackup)
    {
        using TempDirectory directory = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        string unreadablePath = SessionPath(directory) + (inaccessibleBackup ? ".bak" : string.Empty);
        Directory.CreateDirectory(unreadablePath);
        string sentinelPath = Path.Combine(unreadablePath, "preserve.txt");
        File.WriteAllText(sentinelPath, "keep-me");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.LoadAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.SaveAsync(FullSnapshot(directory.Path)));

        Assert.True(Directory.Exists(unreadablePath));
        Assert.Equal("keep-me", File.ReadAllText(sentinelPath));
        Assert.False(File.Exists(SessionPath(directory)));
        Assert.False(File.Exists(SessionPath(directory) + ".bak"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.corrupt-*"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public void LeaseRejectsAnotherHandleUntilDisposedAndAllowsIndependentProfiles()
    {
        using TempDirectory directory = new TempDirectory();
        string firstProfile = Path.Combine(directory.Path, "first");
        string secondProfile = Path.Combine(directory.Path, "second");
        ProfileLease first = ProfileLease.Acquire(firstProfile);
        try
        {
            Assert.ThrowsAny<IOException>(() => ProfileLease.Acquire(firstProfile));
            using ProfileLease independent = ProfileLease.Acquire(secondProfile);
            Assert.Equal(secondProfile, independent.ProfileDirectory);
            Assert.Throws<ArgumentException>(() => new SessionStore(secondProfile, first));
        }
        finally
        {
            first.Dispose();
        }

        using ProfileLease reopened = ProfileLease.Acquire(firstProfile);
        Assert.Equal(firstProfile, reopened.ProfileDirectory);
    }

    [Fact]
    public void FreshProfileUsesOnlyNewLockAndPersistsProtocolMarker()
    {
        using TempDirectory directory = new TempDirectory();
        using (ProfileLease lease = ProfileLease.Acquire(directory.Path))
        {
            Assert.True(File.Exists(Path.Combine(directory.Path, ".meowchan-profile.lock")));
            Assert.True(File.Exists(Path.Combine(directory.Path, ".meowchan-profile.protocol")));
            Assert.False(File.Exists(Path.Combine(directory.Path, ".ochan-profile.lock")));
        }

        using ProfileLease reopened = ProfileLease.Acquire(directory.Path);
        Assert.False(File.Exists(Path.Combine(directory.Path, ".ochan-profile.lock")));
    }

    [Fact]
    public void ActiveLegacyOwnerPreventsAdoptionBeforeUserDataChangesAndAllowsRetry()
    {
        using TempDirectory directory = new TempDirectory();
        string session = SessionPath(directory);
        string legacyLock = Path.Combine(directory.Path, ".ochan-profile.lock");
        string marker = Path.Combine(directory.Path, ".meowchan-profile.protocol");
        File.WriteAllText(session, "legacy-session");

        using (FileStream oldOwner = new FileStream(legacyLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            IOException error = Assert.Throws<IOException>(() => ProfileLease.Acquire(directory.Path));
            Assert.Contains("older app", error.Message);
            Assert.Equal("legacy-session", File.ReadAllText(session));
            Assert.False(File.Exists(marker));
        }

        using ProfileLease adopted = ProfileLease.Acquire(directory.Path);
        Assert.True(File.Exists(marker));
        Assert.Equal("legacy-session", File.ReadAllText(session));
        using FileStream legacyAvailable = new FileStream(legacyLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public void CompletedAdoptionReopensWithoutHoldingLegacyLock()
    {
        using TempDirectory directory = new TempDirectory();
        string legacyLock = Path.Combine(directory.Path, ".ochan-profile.lock");
        File.WriteAllText(SessionPath(directory), "legacy-session");
        using (ProfileLease adopted = ProfileLease.Acquire(directory.Path))
        {
            using FileStream legacyAvailable = new FileStream(legacyLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }

        using FileStream oldOwner = new FileStream(legacyLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using ProfileLease reopened = ProfileLease.Acquire(directory.Path);
    }

    [Fact]
    public void InterruptedMarkerPublicationCanRetryUnderLegacyLock()
    {
        using TempDirectory directory = new TempDirectory();
        string marker = Path.Combine(directory.Path, ".meowchan-profile.protocol");
        string pending = marker + ".pending-interrupted";
        string legacyLock = Path.Combine(directory.Path, ".ochan-profile.lock");
        File.WriteAllText(SessionPath(directory), "legacy-session");
        File.WriteAllText(pending, "partial");

        using (FileStream oldOwner = new FileStream(legacyLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => ProfileLease.Acquire(directory.Path));
            Assert.False(File.Exists(marker));
        }

        using ProfileLease adopted = ProfileLease.Acquire(directory.Path);
        Assert.Equal("MeowChan profile protocol v1\n", File.ReadAllText(marker));
        Assert.Equal("legacy-session", File.ReadAllText(SessionPath(directory)));
    }

    [Fact]
    public async Task DisposedLeaseCannotBeUsedForFurtherStoreOperations()
    {
        using TempDirectory directory = new TempDirectory();
        ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        lease.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.SaveAsync(new SessionSnapshot()));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.LoadAsync());
        Assert.Throws<ObjectDisposedException>(() => new SessionStore(directory.Path, lease));
        Assert.False(File.Exists(SessionPath(directory)));
    }

    [Fact]
    public async Task LeaseIsExclusiveAcrossProcessesAndReleasesOnDispose()
    {
        await using CoreProcessProbe probe = new(typeof(SessionStoreTests), nameof(ProfileLeaseChildProbe));
        string profile = Path.Combine(probe.Root, "profile");
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            await probe.RunAsync(LeaseProbeRequest.Held, "lease while held by parent");
        }
        await probe.RunAsync(LeaseProbeRequest.Available, "lease after parent Dispose");
        using ProfileLease reacquired = ProfileLease.Acquire(profile);
    }

    [Fact]
    public async Task ProcessWatchdogReapsAChildThatBlocksInsideTheOperation()
    {
        string root;
        await using (CoreProcessProbe probe = new(typeof(SessionStoreTests), nameof(ProfileLeaseChildProbe),
            operationLimit: TimeSpan.FromSeconds(1)))
        {
            root = probe.Root;
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                probe.RunAsync(LeaseProbeRequest.Block, "deliberately blocked child"));
            var timeout = Assert.IsType<TimeoutException>(failure.InnerException);
            Assert.Contains("timed out while inside the operation", timeout.Message);
        }
        Assert.False(Directory.Exists(root));
    }

    private enum LeaseProbeRequest { Held, Available, Block }

    [ProfileLeaseProbeFact]
    public Task ProfileLeaseChildProbe() => CoreProcessProbe.ServeAsync<LeaseProbeRequest>((root, _, request, steps) =>
    {
        string profile = Path.Combine(root, "profile");
        steps.EnterOperation();
        if (request == LeaseProbeRequest.Block)
        {
            using ManualResetEventSlim blocked = new();
            blocked.Wait();
        }
        else if (request == LeaseProbeRequest.Available)
        {
            using ProfileLease lease = ProfileLease.Acquire(profile);
            steps.OperationReturned();
        }
        else
        {
            Assert.Equal(LeaseProbeRequest.Held, request);
            IOException error = Assert.ThrowsAny<IOException>(() => { using ProfileLease conflicting = ProfileLease.Acquire(profile); });
            Assert.True(ProfileLease.IsLockConflict(error));
            using ProfileLease independent = ProfileLease.Acquire(Path.Combine(profile, "independent-child-profile"));
            steps.OperationReturned();
        }
        return Task.CompletedTask;
    });

    [MeowChan.Tests.PersistenceCorruption.SymbolicLinkTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADanglingSessionLinkLoadsWithAWarningAndTheNextSavesSucceed(bool withBackup)
    {
        if (!AtomicJsonFile.CanAtomicallyReplaceSymbolicLink) return; // Windows refuses to replace a link; covered elsewhere.
        using TempDirectory directory = new TempDirectory();
        using TempDirectory outside = new TempDirectory();
        string backupPath = SessionPath(directory) + ".bak";
        byte[]? backupBytes = null;
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        if (withBackup)
        {
            await store.SaveAsync(FullSnapshot(directory.Path));
            await store.SaveAsync(FullSnapshot(directory.Path));
            backupBytes = File.ReadAllBytes(backupPath);
        }
        File.Delete(SessionPath(directory));
        string linkText = Path.Combine(outside.Path, "saved_urls.json");
        File.CreateSymbolicLink(SessionPath(directory), linkText);

        SessionLoadResult loaded = await store.LoadAsync();

        Assert.True(loaded.Recovered);
        Assert.NotNull(loaded.Warning);
        Assert.Contains("symbolic link target is missing", loaded.Warning);
        Assert.Equal(withBackup ? new[] { ThreadUrl } : Array.Empty<string>(), loaded.Snapshot.ThreadUrls);

        await store.SaveAsync(FullSnapshot(directory.Path));
        if (withBackup) Assert.Equal(backupBytes, File.ReadAllBytes(backupPath));
        await store.SaveAsync(new SessionSnapshot { BoardUrls = new[] { BoardUrl } });

        SessionLoadResult reloaded = await store.LoadAsync();
        Assert.False(reloaded.Recovered);
        Assert.Null(reloaded.Warning);
        Assert.Equal(new[] { BoardUrl }, reloaded.Snapshot.BoardUrls);
        Assert.Null(new FileInfo(SessionPath(directory)).LinkTarget);
        string sidecar = Assert.Single(Directory.GetFileSystemEntries(directory.Path, "saved_urls.json.dangling-link-*"));
        Assert.Equal(linkText, new FileInfo(sidecar).LinkTarget);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside.Path));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [MeowChan.Tests.PersistenceCorruption.SymbolicLinkTheory]
    [InlineData("dangling")]
    public async Task ADanglingSessionBackupLinkIsKeptAndDoesNotBlockSaves(string kind)
    {
        if (!AtomicJsonFile.CanAtomicallyReplaceSymbolicLink) return;
        using TempDirectory directory = new TempDirectory();
        using TempDirectory outside = new TempDirectory();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SessionStore store = new SessionStore(directory.Path, lease);
        await store.SaveAsync(FullSnapshot(directory.Path));
        string backupPath = SessionPath(directory) + ".bak";
        string linkText = Path.Combine(outside.Path, kind + ".json");
        File.CreateSymbolicLink(backupPath, linkText);
        string primary = File.ReadAllText(SessionPath(directory));

        Assert.Null((await store.LoadAsync()).Warning);
        await store.SaveAsync(new SessionSnapshot { BoardUrls = new[] { BoardUrl } });

        Assert.Equal(primary, File.ReadAllText(backupPath));
        string sidecar = Assert.Single(Directory.GetFileSystemEntries(directory.Path, "saved_urls.json.bak.dangling-link-*"));
        Assert.Equal(linkText, new FileInfo(sidecar).LinkTarget);
        Assert.Equal(new[] { BoardUrl }, (await store.LoadAsync()).Snapshot.BoardUrls);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside.Path));
    }

    private static SessionSnapshot FullSnapshot(string downloadRoot)
    {
        return new SessionSnapshot
        {
            ThreadUrls = new[] { ThreadUrl },
            BoardUrls = new[] { BoardUrl },
            SuppressedThreadUrls = new[] { SuppressedUrl },
            DownloadDirectories = new Dictionary<string, string>
            {
                [ThreadUrl] = downloadRoot,
                [BoardUrl] = downloadRoot
            }
        };
    }

    private static string SessionPath(TempDirectory directory) => Path.Combine(directory.Path, "saved_urls.json");
}

public sealed class ProfileLeaseProbeFactAttribute : FactAttribute
{
    public ProfileLeaseProbeFactAttribute()
    {
        if (!CoreProcessProbe.IsChild(typeof(SessionStoreTests), nameof(SessionStoreTests.ProfileLeaseChildProbe)))
            Skip = "Child entry point for the profile lease process test.";
    }
}

// The launcher and testhost are distinct processes. Keep their lifetime separate from
// the watchdog for the product call, and only remove the workspace after both exit.
internal sealed class CoreProcessProbe(Type testClass, string childMethod, TimeSpan? operationLimit = null) : IAsyncDisposable
{
    private const string RootVariable = "MEOWCHAN_CORE_PROCESS_PROBE_ROOT";
    private const string TestVariable = "MEOWCHAN_CORE_PROCESS_PROBE_TEST";
    // On hosted Windows the nested VSTest host can take more than a minute
    // to signal ready. The operation still runs against its own child timestamp.
    private static readonly TimeSpan StartupLimit = TimeSpan.FromSeconds(OperatingSystem.IsWindows() ? 120 : 60);
    private static readonly TimeSpan SetupLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ExitLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReapLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(2);

    private readonly TempDirectory _workspace = new();
    private readonly string _test = TestName(testClass, childMethod);
    private readonly TimeSpan _operationLimit = operationLimit ?? TimeSpan.FromSeconds(30);
    private Process? _launcher;
    private Process? _testHost;
    private Task<string[]>? _output;
    private Exception? _failure;
    private int _requestNumber;
    private bool _joined;
    private bool _disposed;

    internal string Root => _workspace.Path;

    private static string TestName(Type testClass, string method) => $"{testClass.FullName}.{method}";

    internal static bool IsChild(Type testClass, string method) =>
        Environment.GetEnvironmentVariable(TestVariable) == TestName(testClass, method);

    internal static async Task RunOnceAsync<T>(Type testClass, string method, T request, string description)
    {
        await using CoreProcessProbe probe = new(testClass, method);
        await probe.RunAsync(request, description);
    }

    internal async Task RunAsync<T>(T request, string description)
    {
        if (_failure != null || _joined || _disposed)
            throw new InvalidOperationException("The probe process is no longer available.", _failure);
        try
        {
            if (_launcher == null) await StartAsync();
            string directory = RequestDirectory(Root, ++_requestNumber);
            Directory.CreateDirectory(Path.Combine(directory, "workspace"));
            Publish(Path.Combine(directory, "request"), JsonSerializer.Serialize(request));

            using CancellationTokenSource setup = new(SetupLimit);
            long entered = ReadTimestamp(await WaitForSignalAsync(Path.Combine(directory, "entered"),
                "preparing the operation", setup.Token));

            // Charge the operation from the child's timestamp even if the parent is
            // descheduled between publication and observing that it entered the call.
            TimeSpan remaining = _operationLimit - Stopwatch.GetElapsedTime(entered);
            using CancellationTokenSource operation = new(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
            await WaitForSignalAsync(Path.Combine(directory, "returned"), "inside the operation", operation.Token);
            long completed = ReadTimestamp(await WaitForSignalAsync(Path.Combine(directory, "completed"),
                "verifying results or disposing the operation's resources", operation.Token));
            if (Stopwatch.GetElapsedTime(entered, completed) > _operationLimit)
                throw new TimeoutException($"The operation and its cleanup exceeded the {_operationLimit} watchdog.");
        }
        catch (Exception failure)
        {
            throw await FailAndReapAsync(description, failure);
        }
    }

    private async Task StartAsync()
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            WorkingDirectory = Root,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("vstest"); // Use the existing assembly without restore or build.
        start.ArgumentList.Add(typeof(CoreProcessProbe).Assembly.Location);
        start.ArgumentList.Add("--TestCaseFilter:FullyQualifiedName=" + _test);
        start.ArgumentList.Add("--ResultsDirectory:" + Path.Combine(Root, "results"));
        start.Environment[TestVariable] = _test;
        start.Environment[RootVariable] = Root;
        _launcher = Process.Start(start) ?? throw new InvalidOperationException("Could not start the probe launcher.");
        _output = Task.WhenAll(_launcher.StandardOutput.ReadToEndAsync(), _launcher.StandardError.ReadToEndAsync());

        using CancellationTokenSource startup = new(StartupLimit);
        await WaitForSignalAsync(Path.Combine(Root, "ready"), "starting the testhost and waiting for readiness", startup.Token);
        AttachTestHost();
        if (_testHost == null) throw new InvalidOperationException("The ready testhost has already exited.");
    }

    private async Task<string> WaitForSignalAsync(string path, string phase, CancellationToken cancellation)
    {
        try
        {
            while (!File.Exists(path))
            {
                if (_launcher is { HasExited: true } || _testHost is { HasExited: true })
                {
                    // The marker may have been published between the first check and exit.
                    if (File.Exists(path)) break;
                    throw new InvalidOperationException($"The probe exited while {phase}.");
                }
                await Task.Delay(25, cancellation);
            }
            return File.ReadAllText(path);
        }
        catch (OperationCanceledException error) when (cancellation.IsCancellationRequested)
        {
            throw new TimeoutException($"The probe timed out while {phase}.", error);
        }
    }

    private void AttachTestHost()
    {
        string ready = Path.Combine(Root, "ready");
        if (_testHost != null || !File.Exists(ready)) return;
        string[] identity = File.ReadAllText(ready).Split(' ');
        int pid = int.Parse(identity[0], CultureInfo.InvariantCulture);
        Process? host = null;
        try
        {
            host = Process.GetProcessById(pid);
            if (ProcessStartIdentity(host) != identity[1]) return;
            _testHost = host;
            host = null;
        }
        catch (ArgumentException) { } // The published PID has already exited.
        catch (IOException) when (host is { HasExited: true }) { }
        catch (InvalidOperationException) when (host is { HasExited: true }) { }
        finally { host?.Dispose(); }
    }

    private static string ProcessStartIdentity(Process process)
    {
        if (!OperatingSystem.IsLinux()) return process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);

        // On Linux Process.StartTime uses a boot-time estimate per .NET process.
        // The kernel starttime field is identical for the sender and receiver.
        string stat = File.ReadAllText(FormattableString.Invariant($"/proc/{process.Id}/stat"));
        string[] fieldsAfterCommand = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        const int startTimeAfterCommand = 19;
        return fieldsAfterCommand[startTimeAfterCommand];
    }

    private async Task<Exception> FailAndReapAsync(string description, Exception failure)
    {
        try { await JoinAsync(kill: true); }
        catch (Exception cleanup) { failure = new AggregateException(failure, cleanup); }

        string diagnostics = "";
        if (_output != null)
        {
            try { diagnostics = string.Join(Environment.NewLine, await _output.WaitAsync(ReapLimit)); }
            catch (Exception capture) { diagnostics = $"Could not collect launcher output: {capture.Message}"; }
        }
        string exit = _launcher is { HasExited: true } launcher ? $"exit code {launcher.ExitCode}" : "no launcher exit";
        string cleanupStatus = _joined ? "processes joined" : "process join unconfirmed";
        _failure = new InvalidOperationException($"{_test}: {description}. Launcher PID {_launcher?.Id}, testhost PID {_testHost?.Id}, " +
            $"{exit}, {cleanupStatus}. {failure.Message}\n{diagnostics}", failure);
        return _failure;
    }

    private async Task JoinAsync(bool kill)
    {
        if (_launcher == null || _joined) return;
        if (!kill)
        {
            await WaitForProcessesAsync(ExitLimit);
            return;
        }

        try
        {
            AttachTestHost();
            if (_testHost != null)
            {
                // Give vstest a chance to reap its own testhost before terminating
                // the launcher tree. This also covers a host whose launcher already exited.
                Kill(_testHost);
                try { await WaitForProcessesAsync(TimeSpan.FromSeconds(2)); }
                catch (OperationCanceledException)
                {
                    // Finish termination under the separate reap budget below.
                }
            }
        }
        finally
        {
            if (!_joined)
            {
                try { Kill(_launcher); }
                finally { await WaitForProcessesAsync(ReapLimit); }
            }
        }
    }

    private async Task WaitForProcessesAsync(TimeSpan limit)
    {
        using CancellationTokenSource timeout = new(limit);
        await Task.WhenAll(_launcher!.WaitForExitAsync(timeout.Token),
            _testHost?.WaitForExitAsync(timeout.Token) ?? Task.CompletedTask);
        _joined = true;
    }

    private static void Kill(Process? process)
    {
        if (process == null || process.HasExited) return;
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        try
        {
            if (_launcher == null) return;
            if (_failure != null)
            {
                try { await JoinAsync(kill: true); }
                catch (Exception cleanup) { throw new AggregateException(_failure, cleanup); }
                return;
            }
            try
            {
                Publish(Path.Combine(Root, "stop"), "");
                await JoinAsync(kill: false);
                Assert.Equal(0, _launcher.ExitCode);
            }
            catch (Exception failure)
            {
                throw await FailAndReapAsync("waiting for testhost and launcher exit after completion", failure);
            }
        }
        finally
        {
            if (_launcher == null || _joined)
            {
                _disposed = true;
                _testHost?.Dispose();
                _launcher?.Dispose();
                _workspace.Dispose();
            }
        }
    }

    internal static async Task ServeAsync<T>(Func<string, string, T, Steps, Task> execute)
    {
        string root = Environment.GetEnvironmentVariable(RootVariable)
            ?? throw new InvalidOperationException("Missing parent-owned probe workspace.");
        using (Process self = Process.GetCurrentProcess())
        {
            Publish(Path.Combine(root, "ready"), FormattableString.Invariant($"{self.Id} {ProcessStartIdentity(self)}"));
        }
        string stop = Path.Combine(root, "stop");
        for (int requestNumber = 1; ; requestNumber++)
        {
            string directory = RequestDirectory(root, requestNumber);
            string request = Path.Combine(directory, "request");
            using CancellationTokenSource idle = new(IdleLimit);
            while (!File.Exists(request))
            {
                if (File.Exists(stop)) return;
                await Task.Delay(25, idle.Token);
            }

            T input = JsonSerializer.Deserialize<T>(File.ReadAllText(request))!;
            await execute(root, Path.Combine(directory, "workspace"), input, new Steps(directory));
            WriteTimestamp(Path.Combine(directory, "completed"));
        }
    }

    private static string RequestDirectory(string root, int number) =>
        Path.Combine(root, "request-" + number.ToString(CultureInfo.InvariantCulture));

    // Both sides see either a complete receipt or no receipt, on the same physical volume.
    private static void Publish(string path, string text)
    {
        string pending = path + ".pending";
        File.WriteAllText(pending, text);
        File.Move(pending, path);
    }

    private static long ReadTimestamp(string value) => long.Parse(value, CultureInfo.InvariantCulture);

    private static void WriteTimestamp(string path) => Publish(path, Stopwatch.GetTimestamp().ToString(CultureInfo.InvariantCulture));

    internal sealed class Steps(string directory)
    {
        internal void EnterOperation() => WriteTimestamp(Path.Combine(directory, "entered"));
        internal void OperationReturned() => WriteTimestamp(Path.Combine(directory, "returned"));
    }
}
