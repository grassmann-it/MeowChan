using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class MediaReclaimDeletionTests
{
    [Fact]
    public async Task FailedParkedDeletionPropagatesAndRetryDoesNotCreditLeftovers()
    {
        if (!OperatingSystem.IsWindows() && Environment.UserName == "root") return;
        using TempDirectory parent = new();
        MediaStore store = new();
        string root = Path.Combine(parent.Path, ".meowchan-passive-" + Guid.NewGuid().ToString("N"));
        string folder = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        string file = Path.Combine(folder, "original");
        File.WriteAllBytes(file, [1, 2, 3]);
        Assert.Equal(3, MediaStore.MeasureCandidateRoot(parent.Path, root));

        // Keep the rename possible but deny removal of the file inside the parked tree.
        if (OperatingSystem.IsWindows()) File.SetAttributes(file, FileAttributes.ReadOnly);
        else File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Exception? error = await Record.ExceptionAsync(() => store.ReclaimCandidateRootAsync(parent.Path, root));
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.False(Directory.Exists(root));
            string parked = Assert.Single(Directory.GetDirectories(parent.Path, ".reclaim-*"));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(parked, "data", "original")));
        }
        finally
        {
            foreach (string directory in Directory.GetDirectories(parent.Path))
            {
                string data = Path.Combine(directory, "data");
                if (OperatingSystem.IsWindows()) File.SetAttributes(Path.Combine(data, "original"), FileAttributes.Normal);
                else File.SetUnixFileMode(data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        Assert.Equal(0, await store.ReclaimCandidateRootAsync(parent.Path, root));
        Assert.Empty(Directory.GetDirectories(parent.Path));
    }

    [Fact]
    public async Task CompletedDeletionCreditsBytesOnce()
    {
        using TempDirectory parent = new();
        MediaStore store = new();
        string root = Directory.CreateDirectory(Path.Combine(parent.Path, ".meowchan-passive-" + Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllBytes(Path.Combine(root, "original"), [1, 2, 3]);

        Assert.Equal(3, await store.ReclaimCandidateRootAsync(parent.Path, root));
        Assert.Empty(Directory.GetDirectories(parent.Path));
        Assert.Equal(0, await store.ReclaimCandidateRootAsync(parent.Path, root));
    }
}
