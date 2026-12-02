using System.Security.Cryptography;
using System.Text;
using MeowChan.Persistence;
using MeowChan.PluginHost.Secrets;
using MeowChan.Secrets;

namespace MeowChan.PluginRuntime.Tests;

public sealed partial class BooruSecretStoreTests
{
    [Fact]
    public async Task ProfileAliasReadsAndRevokesTheSameEntryButAnIndependentCopyCannot()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (original, alias) = CreateProfileAlias();
        BooruAccountScope scope = Scope();
        string selectionFile = BooruSecretReference.FileName + "-" + scope.Slot;
        Guid reference;
        using (ProfileLease lease = ProfileLease.Acquire(original))
        {
            BooruAccountBinding binding = new(lease, _store);
            Assert.Equal(BooruAccountState.Saved, (await binding.SaveAsync(scope, CleanupDescriptor, AliasValues())).State);
            await binding.GrantAsync(scope, CleanupDescriptor, BooruAccountGrant.Foreground);
            await binding.GrantAsync(scope, CleanupDescriptor, BooruAccountGrant.Watcher);
            reference = Assert.IsType<Guid>(BooruAccountSelection.Read(lease, scope.Slot).Reference);
        }
        string originalAddress = Assert.Single(_store.Entries).Key;

        string copy = Directory.CreateDirectory(Path.Combine(_root, "copy")).FullName;
        foreach (string file in new[] { ProfileInstanceIdentity.FileName, selectionFile })
            File.Copy(Path.Combine(original, file), Path.Combine(copy, file));
        using (ProfileLease lease = ProfileLease.Acquire(copy))
        {
            string copyAddress = BooruSecretReference.Address(lease, reference);
            Assert.NotEqual(originalAddress, copyAddress);
            using SecretStoreRead copyEntry = _store.Read(copyAddress, default);
            Assert.Equal(SecretStoreStatus.Missing, copyEntry.Status);
            BooruAccountBinding binding = new(lease, _store);
            Assert.Equal(BooruAccountState.ConfirmationRequired, (await binding.GetStatusAsync(scope, CleanupDescriptor)).State);
            Assert.Equal(new BooruAccountChange(BooruAccountState.Anonymous), await binding.RevokeAsync(scope));
            Assert.False(File.Exists(Path.Combine(copy, selectionFile)));
            Assert.Equal(originalAddress, Assert.Single(_store.Entries).Key);
        }

        using (ProfileLease lease = ProfileLease.Acquire(alias))
        {
            BooruAccountBinding binding = new(lease, _store);
            Assert.Equal(new BooruAccountStatus(BooruAccountState.Ready,
                BooruAccountGrant.Foreground | BooruAccountGrant.Watcher, false),
                await binding.GetStatusAsync(scope, CleanupDescriptor));
            _store.Status = SecretStoreStatus.Locked;
            Assert.Equal(new BooruAccountChange(BooruAccountState.Anonymous, SecretStoreStatus.Locked),
                await binding.RevokeAsync(scope));
            Assert.Equal(new BooruAccountStatus(BooruAccountState.Anonymous, BooruAccountGrant.None, true),
                await binding.GetStatusAsync(scope, CleanupDescriptor));
        }

        string renamed = Path.Combine(_root, "renamed");
        Directory.Move(original, renamed);
        using ProfileLease reopened = ProfileLease.Acquire(renamed);
        Assert.Equal(originalAddress, BooruSecretReference.Address(reopened, reference));
        Assert.Equal(reference, Assert.Single(BooruAccountSelection.Read(reopened, scope.Slot).PendingDeletion));
        Assert.Equal(originalAddress, Assert.Single(_store.Entries).Key);
        _store.Status = SecretStoreStatus.Available;
        Assert.Equal(new BooruAccountCleanupStatus(0, false),
            await new BooruAccountBinding(reopened, _store).RetryCleanupAsync(default));
        Assert.Empty(_store.Entries);
        Assert.False(File.Exists(Path.Combine(renamed, selectionFile)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task OldPathAddressIsDeletedThroughAnAliasOrKeptPendingUntilTheOldSpellingIsUsed(
        bool unknownSpelling, bool unscopedReference)
    {
        if (!OperatingSystem.IsLinux()) return;
        var (original, alias) = CreateProfileAlias();
        string writer = unknownSpelling ? LinkToParent(original, "old-writer") : original;
        BooruAccountScope scope = unscopedReference
            ? Scope(plugin: "meowchan.official.danbooru", origin: "https://danbooru.donmai.us/") : Scope();
        Guid reference = Guid.NewGuid();
        string oldAddress;
        using (ProfileLease lease = ProfileLease.Acquire(writer))
        {
            var profile = ProfileInstanceIdentity.ReadOrCreate(lease);
            string directoryToken = ProfileDirectoryIdentity.Capture(writer).DiscardToken;
            string input = $"{profile.Id:N}:{ProfileInstanceIdentity.PathFingerprint(writer)}:{directoryToken}:{reference:N}";
            oldAddress = "MeowChan.Booru.ApiKey.v1." + Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(input)));
            byte[] credentials = BooruCredentials.Encode(scope, CleanupDescriptor, AliasValues());
            try { Assert.Equal(SecretStoreStatus.Available, _store.Write(oldAddress, credentials, default)); }
            finally { CryptographicOperations.ZeroMemory(credentials); }
            if (unscopedReference) BooruSecretReference.Change(lease, null, reference);
            else BooruAccountSelection.Write(lease, scope.Slot, new(reference,
                (int)(BooruAccountGrant.Foreground | BooruAccountGrant.Watcher), []));
        }

        using (ProfileLease lease = ProfileLease.Acquire(alias))
        {
            BooruAccountBinding binding = new(lease, _store);
            BooruAccountState expected = (unknownSpelling, unscopedReference) switch
            {
                (true, true) => BooruAccountState.Anonymous,
                (false, false) => BooruAccountState.Ready,
                _ => BooruAccountState.ConfirmationRequired
            };
            Assert.Equal(expected, (await binding.GetStatusAsync(scope, CleanupDescriptor)).State);
            Assert.Equal(new BooruAccountChange(BooruAccountState.Anonymous,
                unknownSpelling ? SecretStoreStatus.Unavailable : null), await binding.RevokeAsync(scope));
            Assert.Null(BooruSecretReference.Read(lease));
            Assert.Equal(new BooruAccountStatus(BooruAccountState.Anonymous, BooruAccountGrant.None, unknownSpelling),
                await binding.GetStatusAsync(scope, CleanupDescriptor));
            Assert.Equal(unknownSpelling, _store.Entries.ContainsKey(oldAddress));
            if (unknownSpelling)
            {
                Assert.Equal(new BooruAccountCleanupStatus(1, false), await binding.RetryCleanupAsync(default));
                Assert.Equal(reference, Assert.Single(BooruAccountSelection.Read(lease, scope.Slot).PendingDeletion));
                Assert.Equal(oldAddress, Assert.Single(_store.Entries).Key);
            }
        }

        using ProfileLease reopened = ProfileLease.Acquire(writer);
        Assert.Equal(new BooruAccountCleanupStatus(0, false),
            await new BooruAccountBinding(reopened, _store).RetryCleanupAsync(default));
        Assert.Empty(_store.Entries);
    }

    private (string Original, string Alias) CreateProfileAlias()
    {
        string parent = Directory.CreateDirectory(Path.Combine(_root, "parent")).FullName;
        string original = Directory.CreateDirectory(Path.Combine(parent, "Profil")).FullName;
        string caseAlias = Path.Combine(parent, "PROFIL");
        return (original, Directory.Exists(caseAlias) ? caseAlias : LinkToParent(original, "read-alias"));
    }

    private string LinkToParent(string original, string link)
    {
        string alias = Path.Combine(_root, link);
        Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(original)!);
        return Path.Combine(alias, Path.GetFileName(original));
    }

    private static Dictionary<string, string> AliasValues() => new() { ["login"] = Account, ["api-key"] = Marker };
}
