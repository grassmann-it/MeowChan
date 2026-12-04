using MeowChan.Archive;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class ArchiveCleanupJournalTests
{
    [Fact]
    public void LinuxDeviceChangeRequiresTheSameDurableVolumeIdentity()
    {
        if (!OperatingSystem.IsLinux()) return;
        using TempDirectory directory = new();
        ProfileDirectoryIdentity current = ProfileDirectoryIdentity.Capture(directory.Path);
        ArchiveCleanupJournal journal = new(2, "binding", "profile", current.RelocationToken, "linux:block:stable",
            [], 0, null, [], new Dictionary<string, MediaAttachmentBinding>(), []);
        string changedDevice = new string('0', 16) + current.RelocationToken[16..];
        Assert.NotEqual(current.RelocationToken, changedDevice);
        ArchiveCleanupJournal remounted = journal with { DirectoryIdentity = changedDevice };

        Assert.True(remounted.MatchesDirectory(current, "linux:block:stable"));
        Assert.False(remounted.MatchesDirectory(current, "linux:block:other"));
        Assert.False(remounted.MatchesDirectory(current, null));
        Assert.True(journal.MatchesDirectory(current, null));
    }
}
