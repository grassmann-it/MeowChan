using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class ArchiveCleanupJournalTests
{
    [Fact]
    public void LinuxDeviceChangeRequiresTheSameDurableVolumeIdentity()
    {
        if (!ProfileDirectoryIdentity.UsesBootLocalDeviceNumber) return;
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

    [Fact]
    public void RelocationTokenAllowsBootLocalDeviceChangeOnlyWithConfirmedVolumeOnLinuxOrMacOS()
    {
        Assert.Equal(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), ProfileDirectoryIdentity.UsesBootLocalDeviceNumber);
        const string actual = "0000000001000004-0000000000123456-000000006789abcd-0000000011223344";
        const string remounted = "0000000001000005-0000000000123456-000000006789abcd-0000000011223344";
        const string differentInode = "0000000001000005-0000000000123457-000000006789abcd-0000000011223344";

        Assert.True(ProfileDirectoryIdentity.MatchesRelocationToken(actual, actual, confirmedVolume: false, allowsDeviceReassignment: false));
        Assert.True(ProfileDirectoryIdentity.MatchesRelocationToken(actual, remounted, confirmedVolume: true, allowsDeviceReassignment: true));
        Assert.False(ProfileDirectoryIdentity.MatchesRelocationToken(actual, remounted, confirmedVolume: false, allowsDeviceReassignment: true));
        Assert.False(ProfileDirectoryIdentity.MatchesRelocationToken(actual, remounted, confirmedVolume: true, allowsDeviceReassignment: false));
        Assert.False(ProfileDirectoryIdentity.MatchesRelocationToken(actual, differentInode, confirmedVolume: true, allowsDeviceReassignment: true));
        Assert.False(ProfileDirectoryIdentity.MatchesRelocationToken("short", "other", confirmedVolume: true, allowsDeviceReassignment: true));
    }
}
