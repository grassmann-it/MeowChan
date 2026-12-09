using MeowChan.Persistence;
using MeowChan.PluginHost.Http;

namespace MeowChan.PluginRuntime.Tests;

public sealed class BooruPlaybackTempDirectoryTests : IDisposable
{
    private const string Prefix = "meowchan-booru-";
    private const string Marker = "playback.owner";
    private const string Payload = "media.webm";
    private const int AbsentPid = int.MaxValue;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("meowchan-playback-cleanup-test-");

    [Fact]
    public void StartupRemovesAgedOrphansAndRetainsOtherDirectoriesAndLiveOwners()
    {
        string orphan = CreateMarkedDirectory(AbsentPid, old: true);
        string emptyOrphan = CreateMarkedDirectory(AbsentPid, old: true);
        File.Delete(Path.Combine(emptyOrphan, Payload));
        string fresh = CreateMarkedDirectory(AbsentPid, old: false);
        string live = CreateMarkedDirectory(Environment.ProcessId, old: true);
        string unrelatedContents = CreateMarkedDirectory(AbsentPid, old: true);
        File.WriteAllText(Path.Combine(unrelatedContents, "foreign.txt"), "keep");
        string unrecognizedMarker = CreateMarkedDirectory(AbsentPid, old: true);
        string copiedMarker = Path.Combine(unrecognizedMarker, Marker);
        File.Copy(Path.Combine(orphan, Marker), copiedMarker, overwrite: true);
        File.SetLastWriteTimeUtc(copiedMarker, DateTime.UtcNow.AddHours(-2));
        string legacy = NewDirectory(Prefix + "legacy");
        File.WriteAllText(Path.Combine(legacy, Payload), "keep");

        BooruPlaybackTempDirectory.CleanupOrphans(_root.FullName, DateTime.UtcNow);

        Assert.False(Directory.Exists(orphan));
        Assert.False(Directory.Exists(emptyOrphan));
        Assert.True(File.Exists(Path.Combine(fresh, Payload)));
        Assert.True(File.Exists(Path.Combine(live, Payload)));
        Assert.True(File.Exists(Path.Combine(unrelatedContents, Payload)));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(unrelatedContents, "foreign.txt")));
        Assert.True(File.Exists(Path.Combine(unrecognizedMarker, Payload)));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(legacy, Payload)));
    }

    [Fact]
    public void StartupSkipsLockedPlaybackAndCanRecoverItAfterTheLockIsReleased()
    {
        string directory = CreateMarkedDirectory(AbsentPid, old: true);
        using (FileStream held = new(Path.Combine(directory, Marker), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            BooruPlaybackTempDirectory.CleanupOrphans(_root.FullName, DateTime.UtcNow);
            Assert.True(File.Exists(Path.Combine(directory, Payload)));
        }

        BooruPlaybackTempDirectory.CleanupOrphans(_root.FullName, DateTime.UtcNow);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void PlaybackOwnsTheLeaseUntilItsFileIsRetired()
    {
        using BooruPlaybackTempDirectory directory = BooruPlaybackTempDirectory.Create(".webm", _root.FullName);
        string path = directory.MediaPath;
        File.WriteAllText(path, "playing");

        BooruPlaybackTempDirectory.CleanupOrphans(_root.FullName, DateTime.UtcNow.AddHours(2));
        Assert.Equal("playing", File.ReadAllText(path));

        directory.Dispose();
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [Fact]
    public void WindowsKeepsTheMarkerWhenThePlayerStillHoldsTheFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        using BooruPlaybackTempDirectory playback = BooruPlaybackTempDirectory.Create(".webm", _root.FullName);
        string directory = Path.GetDirectoryName(playback.MediaPath)!;
        File.WriteAllText(playback.MediaPath, "playing");
        using (FileStream player = new(playback.MediaPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            playback.Dispose();
            Assert.True(File.Exists(playback.MediaPath));
            Assert.True(File.Exists(Path.Combine(directory, Marker)));
        }

        WriteMarker(directory, Path.GetFileName(directory), AbsentPid, old: true);
        BooruPlaybackTempDirectory.CleanupOrphans(_root.FullName, DateTime.UtcNow);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void StartupNeverTraversesLinkedDirectoriesMarkersOrPayloads()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        string linkedName = NewName();
        string unrelated = NewDirectory("outside-scan");
        WriteMarker(unrelated, linkedName, AbsentPid, old: true);
        string unrelatedFile = Path.Combine(unrelated, Payload);
        File.WriteAllText(unrelatedFile, "keep");
        string linkedDirectory = Path.Combine(_root.FullName, linkedName);
        Directory.CreateSymbolicLink(linkedDirectory, unrelated);

        string linkedPayloadDirectory = CreateMarkedDirectory(AbsentPid, old: true);
        string linkedPayload = Path.Combine(linkedPayloadDirectory, Payload);
        File.Delete(linkedPayload);
        File.CreateSymbolicLink(linkedPayload, unrelatedFile);

        string linkedMarkerDirectory = CreateMarkedDirectory(AbsentPid, old: true);
        string linkedMarker = Path.Combine(linkedMarkerDirectory, Marker);
        string externalMarker = Path.Combine(_root.FullName, "external-marker");
        File.Move(linkedMarker, externalMarker);
        File.CreateSymbolicLink(linkedMarker, externalMarker);

        BooruPlaybackTempDirectory.CleanupOrphans(_root.FullName, DateTime.UtcNow);

        Assert.Equal(unrelated, new DirectoryInfo(linkedDirectory).LinkTarget);
        Assert.Equal(unrelatedFile, new FileInfo(linkedPayload).LinkTarget);
        Assert.Equal(externalMarker, new FileInfo(linkedMarker).LinkTarget);
        Assert.Equal("keep", File.ReadAllText(unrelatedFile));
        Assert.True(File.Exists(externalMarker));
        Assert.True(File.Exists(Path.Combine(linkedMarkerDirectory, Payload)));
    }

    private string CreateMarkedDirectory(int owner, bool old)
    {
        string name = NewName();
        string directory = NewDirectory(name);
        WriteMarker(directory, name, owner, old);
        File.WriteAllText(Path.Combine(directory, Payload), "fixture");
        return directory;
    }

    private static void WriteMarker(string directory, string name, int owner, bool old)
    {
        string marker = Path.Combine(directory, Marker);
        File.WriteAllText(marker, FormattableString.Invariant($"MeowChan Booru playback 1\n{name}\n{owner}\n{Payload}"));
        if (old) File.SetLastWriteTimeUtc(marker, DateTime.UtcNow.AddHours(-2));
    }

    private string NewDirectory(string name)
    {
        string path = Path.Combine(_root.FullName, name);
        if (OperatingSystem.IsWindows()) WindowsProfileCopyAccess.Instance.CreateProtectedDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private static string NewName() => Prefix + Guid.NewGuid().ToString("N");

    public void Dispose() => _root.Delete(recursive: true);
}
