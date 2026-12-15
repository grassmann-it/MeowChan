using MeowChan.Downloader;

namespace MeowChan.Tests;

public sealed class DownloadVolumeIdentityTests
{
    [Theory]
    [InlineData("vfat")]
    [InlineData("exfat")]
    public void LinuxBlockIdentitySurvivesDeviceNumberAndMountLocationChanges(string type)
    {
        string? Resolve(string source) => source switch
        {
            "/dev/sdb1" or "/dev/sdc1" => "uuid:medium-one",
            "/dev/sdd1" => "uuid:medium-two",
            _ => null
        };

        string? first = DownloadVolumeIdentity.ReadLinuxMountIdentity(
            [$"12 1 8:17 / /media/a rw - {type} /dev/sdb1 rw"], "12", null, Resolve);
        Assert.NotNull(first);
        Assert.Equal(first, DownloadVolumeIdentity.ReadLinuxMountIdentity(
            [$"98 1 8:33 / /media/b rw - {type} /dev/sdc1 rw"], "98", null, Resolve));
        Assert.NotEqual(first, DownloadVolumeIdentity.ReadLinuxMountIdentity(
            [$"98 1 8:49 / /media/a rw - {type} /dev/sdd1 rw"], "98", null, Resolve));
        Assert.Null(DownloadVolumeIdentity.ReadLinuxMountIdentity(
            [$"98 1 8:65 / /media/a rw - {type} /dev/sde1 rw"], "98", null, Resolve));
    }

    [Theory]
    [InlineData("cifs", "//nas/photos", "//nas/other")]
    [InlineData("nfs", "nas:/photos", "nas:/other")]
    [InlineData("fuse.sshfs", "user@nas:/photos", "user@nas:/other")]
    public void LinuxSourceIdentityUsesActualMountAndStableEndpoint(string type, string source, string replacement)
    {
        static string? NoBlockIdentity(string _) => null;
        string? first = DownloadVolumeIdentity.ReadLinuxMountIdentity(
            ["8 1 0:80 / /media rw - overlay overlay rw,upperdir=/upper",
             $@"42 8 0:90 / /media/my\040photos rw - {type} {source} rw"],
            null, "/media/my photos/downloads", NoBlockIdentity);

        Assert.NotNull(first);
        Assert.Equal(first, DownloadVolumeIdentity.ReadLinuxMountIdentity(
            [$"77 1 0:112 / /remounted rw - {type} {source} rw"], "77", null, NoBlockIdentity));
        Assert.NotEqual(first, DownloadVolumeIdentity.ReadLinuxMountIdentity(
            [$"42 8 0:90 / /media/photos rw - {type} {replacement} rw"], "42", null, NoBlockIdentity));
    }

    [Fact]
    public void LinuxMountPathFallbackMatchesWholeComponentsAndTheRoot()
    {
        string[] mounts = ["1 0 0:80 / / rw - nfs nas:/root rw", "2 1 0:90 / /media rw - nfs nas:/media rw"];
        string? Read(string? id, string? path) => DownloadVolumeIdentity.ReadLinuxMountIdentity(mounts, id, path, _ => null);
        string root = Assert.IsType<string>(Read("1", null));
        string media = Assert.IsType<string>(Read("2", null));
        Assert.NotEqual(root, media);
        Assert.Equal(root, Read(null, "/media-old/downloads"));
        Assert.Equal(media, Read(null, "/media"));
        Assert.Equal(media, Read(null, "/media/downloads"));
    }

    [Fact]
    public void OverlayFallbackDoesNotUseBootLocalMountNumbersOrCrossBackingConfigurations()
    {
        static string? Read(string line, string id) =>
            DownloadVolumeIdentity.ReadLinuxMountIdentity([line], id, null, _ => null);
        string? first = Read("42 1 0:80 / /media rw - overlay overlay rw,upperdir=/upper", "42");
        Assert.NotNull(first);
        Assert.Equal(first, Read("66 2 0:90 / /media rw - overlay overlay rw,upperdir=/upper", "66"));
        Assert.NotEqual(first, Read("66 2 0:90 / /media rw - overlay overlay rw,upperdir=/replacement", "66"));
    }

    [Fact]
    public void WindowsShareIdentityIsIndependentOfCaseSubdirectoryAndExtendedPrefix()
    {
        string? share = DownloadVolumeIdentity.WindowsShareIdentity(@"\\nas\photos");
        Assert.NotNull(share);
        Assert.Equal(share, DownloadVolumeIdentity.WindowsShareIdentity(@"\\?\UNC\NAS\Photos\downloads"));
        Assert.NotEqual(share, DownloadVolumeIdentity.WindowsShareIdentity(@"\\nas\other"));
        Assert.Null(DownloadVolumeIdentity.WindowsShareIdentity(@"\\?\Volume{abcd}\"));
    }

    [Fact]
    public async Task CreatingADownloadDirectoryKeepsItsVolumeIdentifiableDuringAdmission()
    {
        using TempDirectory directory = new();
        string volume = Assert.IsType<string>(DownloadVolumeIdentity.Read(directory.Path));
        for (int i = 0; i < 128; i++)
        {
            string target = Path.Combine(directory.Path, $"thread-{i}");
            Task creator = Task.Run(() => Directory.CreateDirectory(target));
            string? observed = DownloadVolumeIdentity.Read(target);
            await creator;
            Assert.Equal(volume, observed);
        }
    }

    [Fact]
    public void WindowsVolumeAndFreeSpaceRemainReadableAfterCreatingALongTargetDirectory()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory directory = new();
        string target = Path.Combine(directory.Path, new string('a', 100), new string('b', 100), new string('c', 100));
        string acceptedVolume = Assert.IsType<string>(DownloadVolumeIdentity.Read(target));

        Directory.CreateDirectory(target);

        Assert.Equal(acceptedVolume, DownloadVolumeIdentity.Read(target, requireExistingDirectory: true));
        Assert.True(DownloadVolumeIdentity.TryGetWindowsFreeSpace(target, out long available));
        Assert.True(available >= 0);
    }

    [Fact]
    public void LinuxDanglingTargetDoesNotInheritParentIdentity()
    {
        if (!OperatingSystem.IsLinux()) return;
        using TempDirectory directory = new();
        string missing = Path.Combine(directory.Path, "missing");
        string link = Path.Combine(directory.Path, "target");
        Directory.CreateSymbolicLink(link, missing);
        string downstream = Path.Combine(link, "downloads");
        Assert.Null(DownloadVolumeIdentity.Read(downstream));
        Directory.CreateDirectory(missing);
        Assert.Equal(DownloadVolumeIdentity.Read(directory.Path), Assert.IsType<string>(DownloadVolumeIdentity.Read(downstream)));
    }
}
