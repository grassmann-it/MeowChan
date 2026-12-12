using MeowChan.Storage;

namespace MeowChan.Tests.Storage;

public sealed class MediaReclaimLeaseTests
{
    [Fact]
    public async Task ReclaimExcludesReadersUntilRenameOnPosixAndCanRenameOnWindows()
    {
        using TempDirectory temp = new();
        string root = Directory.CreateDirectory(Path.Combine(temp.Path, ".meowchan-passive-" + Guid.NewGuid().ToString("N"))).FullName;
        string lease = Path.Combine(root, ".meowchan-store.lock");
        File.WriteAllBytes(lease, []);
        File.WriteAllBytes(Path.Combine(root, "payload"), [1, 2, 3]);
        MediaStore store = new();
        bool observed = false;
        store.BeforeReclaimMoveForTests = () =>
        {
            observed = true;
            if (!OperatingSystem.IsWindows())
                Assert.ThrowsAny<IOException>(() => { using var reader = File.Open(lease, FileMode.Open, FileAccess.ReadWrite, FileShare.None); });
        };

        Assert.Equal(3, await store.ReclaimCandidateRootAsync(temp.Path, root));
        Assert.True(observed);
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path));
    }
}
