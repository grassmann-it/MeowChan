using MeowChan.Persistence;
using MeowChan.PluginHost.Secrets;
using MeowChan.Secrets;

namespace MeowChan.PluginRuntime.Tests;

public sealed partial class BooruSecretStoreTests
{
    private const string MacCleanupRoot = "MEOWCHAN_TEST_MAC_CLEANUP_ROOT";
    private static readonly BooruAccountScope Removed = Scope(plugin: "removed-fixture");
    private static readonly BooruAccountScope Sibling = Scope(plugin: "sibling-fixture");

    private static ProfileLease OpenFixture(string profile = "primary") =>
        ProfileLease.Acquire(Path.Combine(Environment.GetEnvironmentVariable(MacCleanupRoot)!, profile));

    [Fact]
    public async Task MacRetryAcknowledgesOnlyTheDetachedItemDeletedFromTheCurrentKeychain()
    {
        FakeStore keychainA = new();
        FakeStore keychainB = new();
        Guid inA = Guid.NewGuid(), inB = Guid.NewGuid();
        using (ProfileLease lease = ProfileLease.Acquire(_root))
        {
            ProfileInstanceIdentity.ReadOrCreate(lease);
            string addressA = BooruSecretReference.Address(lease, inA);
            keychainA.Entries[addressA] = "A"u8.ToArray();
            keychainB.Entries[BooruSecretReference.Address(lease, inB)] = "B"u8.ToArray();
            // Existing profiles have only reference GUIDs, including queues spanning multiple defaults.
            File.WriteAllText(Path.Combine(_root, BooruSecretReference.FileName + "-" + Removed.Slot),
                $$"""{"reference":null,"grants":0,"pendingDeletion":["{{inA}}","{{inB}}"]}""");
            BooruAccountBinding binding = new(lease, new MacBooruSecretStore(target => keychainB.Delete(target, default)));
            Assert.Equal(new BooruAccountCleanupStatus(1, false), await binding.RetryCleanupAsync(default));
            Assert.Equal(inA, Assert.Single(BooruAccountSelection.Read(lease, Removed.Slot).PendingDeletion));
            Assert.Empty(keychainB.Entries);
            Assert.Equal(addressA, Assert.Single(keychainA.Entries).Key);
        }

        using ProfileLease reopened = ProfileLease.Acquire(_root);
        BooruAccountBinding returned = new(reopened, new MacBooruSecretStore(target => keychainA.Delete(target, default)));
        Assert.Equal(new BooruAccountCleanupStatus(1, false), await returned.GetCleanupStatusAsync(default));
        Assert.Equal(new BooruAccountCleanupStatus(0, false), await returned.RetryCleanupAsync(default));
        Assert.Empty(keychainA.Entries);
        Assert.Empty(BooruAccountSelection.Read(reopened, Removed.Slot).PendingDeletion);
    }

    // Each phase runs in a fresh process. The runner owns both keychains and the profile directory.
    [MacCleanupFact]
    public async Task MacCleanup01SaveInA()
    {
        using ProfileLease lease = OpenFixture();
        IBooruSecretStore store = NativeBooruSecretStore.Create();
        BooruAccountBinding binding = new(lease, store);
        var values = new Dictionary<string, string> { ["login"] = Account, ["api-key"] = Marker };
        Assert.Equal(BooruAccountState.Saved, (await binding.SaveAsync(Removed, CleanupDescriptor, values)).State);
        Assert.Equal(BooruAccountState.Saved, (await binding.SaveAsync(Sibling, CleanupDescriptor, values)).State);
        Assert.Equal(BooruAccountGrant.Watcher, (await binding.GrantAsync(Sibling, CleanupDescriptor, BooruAccountGrant.Watcher)).Grants);

        // Even the same reference GUID has a different native address in another profile.
        Guid id = Assert.IsType<Guid>(BooruAccountSelection.Read(lease, Removed.Slot).Reference);
        using ProfileLease other = OpenFixture("other");
        ProfileInstanceIdentity.ReadOrCreate(other, ProfileInstanceIdentity.ReadOrCreate(lease).Id);
        string otherAddress = BooruSecretReference.Address(other, id);
        Assert.NotEqual(BooruSecretReference.Address(lease, id), otherAddress);
        Assert.Equal(SecretStoreStatus.Available, store.Write(otherAddress, "other-profile"u8.ToArray(), default));
    }

    [MacCleanupFact]
    public async Task MacCleanup02RevokeInLockedA()
    {
        using ProfileLease lease = OpenFixture();
        BooruAccountBinding binding = new(lease, NativeBooruSecretStore.Create());
        Guid id = Assert.IsType<Guid>(BooruAccountSelection.Read(lease, Removed.Slot).Reference);
        Assert.Equal(new BooruAccountChange(BooruAccountState.Anonymous, SecretStoreStatus.Locked),
            await binding.RevokeAsync(Removed));
        Assert.Equal(id, Assert.Single(BooruAccountSelection.Read(lease, Removed.Slot).PendingDeletion));
        Assert.Equal(new BooruAccountStatus(BooruAccountState.Anonymous, BooruAccountGrant.None, true),
            await binding.GetStatusAsync(Removed, CleanupDescriptor));
    }

    [MacCleanupFact]
    public async Task MacCleanup03RetryInB()
    {
        using ProfileLease lease = OpenFixture();
        IBooruSecretStore store = NativeBooruSecretStore.Create();
        Guid id = Assert.Single(BooruAccountSelection.Read(lease, Removed.Slot).PendingDeletion);
        using ProfileLease other = OpenFixture("other");
        string otherAddress = BooruSecretReference.Address(other, id);
        Assert.Equal(SecretStoreStatus.Available, store.Write(otherAddress, "other-in-B"u8.ToArray(), default));
        using SecretStoreRead absent = store.Read(BooruSecretReference.Address(lease, id), default);
        Assert.Equal(SecretStoreStatus.Missing, absent.Status);
        BooruAccountBinding binding = new(lease, store);
        Assert.Equal(new BooruAccountCleanupStatus(1, false), await binding.RetryCleanupAsync(default));
        Assert.Equal(id, Assert.Single(BooruAccountSelection.Read(lease, Removed.Slot).PendingDeletion));
        using SecretStoreRead sentinel = store.Read(otherAddress, default);
        Assert.Equal("other-in-B"u8.ToArray(), sentinel.Bytes);
    }

    [MacCleanupFact]
    public async Task MacCleanup04RetryInOriginalA()
    {
        using ProfileLease lease = OpenFixture();
        IBooruSecretStore store = NativeBooruSecretStore.Create();
        BooruAccountBinding binding = new(lease, store);
        Guid id = Assert.Single(BooruAccountSelection.Read(lease, Removed.Slot).PendingDeletion);
        string address = BooruSecretReference.Address(lease, id);
        using SecretStoreRead before = store.Read(address, default);
        Assert.Equal(SecretStoreStatus.Available, before.Status);
        Assert.Equal(new BooruAccountCleanupStatus(0, false), await binding.RetryCleanupAsync(default));
        using SecretStoreRead after = store.Read(address, default);
        Assert.Equal(SecretStoreStatus.Missing, after.Status);
        Assert.Equal(new BooruAccountCleanupStatus(0, false), await binding.GetCleanupStatusAsync(default));
        Assert.Equal(new BooruAccountStatus(BooruAccountState.Ready, BooruAccountGrant.Watcher, false),
            await binding.GetStatusAsync(Sibling, CleanupDescriptor));
        using ProfileLease other = OpenFixture("other");
        using SecretStoreRead sentinel = store.Read(BooruSecretReference.Address(other, id), default);
        Assert.Equal("other-profile"u8.ToArray(), sentinel.Bytes);
    }

    public sealed class MacCleanupFactAttribute : FactAttribute
    {
        public MacCleanupFactAttribute()
        {
            if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted"
                || !Guid.TryParseExact(Environment.GetEnvironmentVariable(NativeRun), "N", out Guid id) || id == Guid.Empty
                || !Path.IsPathFullyQualified(Environment.GetEnvironmentVariable(MacCleanupRoot) ?? ""))
                Skip = "Requires the isolated two-keychain macOS cleanup runner.";
        }
    }
}
