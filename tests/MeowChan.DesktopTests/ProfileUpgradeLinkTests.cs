using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ProfileUpgradeLinkTests
{
    [LinuxLinksFact]
    public void ExternalFileAndDirectoryLinksAreSkippedInUpgradeAndReturn()
    {
        using TempDirectory root = new();
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(downloads, "nested")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(root.Path, "outside")).FullName;
        string original = Path.Combine(outside, "private.png");
        File.WriteAllText(original, "private");
        File.WriteAllText(Path.Combine(downloads, "top.png"), "top");
        File.WriteAllText(Path.Combine(nested, "nested.png"), "nested");
        string source = WriteLegacyProfile(root.Path, downloads);
        var links = new FileSystemInfo[]
        {
            File.CreateSymbolicLink(Path.Combine(downloads, "file-link"), original),
            Directory.CreateSymbolicLink(Path.Combine(downloads, "FK"), outside),
            File.CreateSymbolicLink(Path.Combine(nested, "dangling-link"), original + ".missing"),
            Directory.CreateSymbolicLink(Path.Combine(nested, "cycle-link"), downloads),
        };
        string?[] targets = links.Select(link => link.LinkTarget).ToArray();
        string[] expected = links.Select(link => link.FullName).Order(StringComparer.Ordinal).ToArray();
        string assignment = Path.Combine(links[1].FullName, "board");
        File.WriteAllText(Path.Combine(source, "saved_urls.json"), JsonSerializer.Serialize(new
        {
            DownloadDirectories = new Dictionary<string, string> { ["test"] = assignment }
        }));
        var log = new LogCapture();
        using var logger = new LoggerConfiguration().WriteTo.Sink(log).CreateLogger();
        var startup = DesktopSessionHost.OpenProfileForStartup(source, logger, temporary: false, progress: null, CancellationToken.None);
        using ProfileLease working = startup.Lease;
        Assert.Equal(expected.Length, startup.MediaLinksSkipped);
        LogEvent warning = Assert.Single(log.Events, entry => entry.Level == LogEventLevel.Warning);
        Assert.Equal(expected.Length, Assert.IsType<ScalarValue>(warning.Properties["Count"]).Value);
        Assert.Equal(expected, Assert.IsType<SequenceValue>(warning.Properties["LinkedPaths"]).Elements
            .Select(value => Assert.IsType<string>(Assert.IsType<ScalarValue>(value).Value)));

        string backup = Assert.IsType<string>(startup.Snapshot);
        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(expected, snapshot.ExcludedMediaLinks);
        var media = Assert.Single(snapshot.ManagedMedia!);
        Assert.Equal(new[] { Path.Combine("nested", "nested.png"), "top.png" }, media.Files.Select(file => file.Name));
        Assert.Equal("nested", Assert.Single(media.Directories!));
        snapshot.VerifyExternalMedia(backup);
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        foreach (string profile in new[] { working.ProfileDirectory, restored })
        {
            string owned = ReadDownloadPath(profile);
            Assert.StartsWith(profile + Path.DirectorySeparatorChar, owned, StringComparison.Ordinal);
            Assert.Equal("top", File.ReadAllText(Path.Combine(owned, "top.png")));
            Assert.Equal("nested", File.ReadAllText(Path.Combine(owned, "nested", "nested.png")));
            foreach (FileSystemInfo link in links)
            {
                string absent = Path.Combine(owned, Path.GetRelativePath(downloads, link.FullName));
                Assert.False(Path.Exists(absent));
                Assert.Null(new FileInfo(absent).LinkTarget);
            }
            string mapped = JsonNode.Parse(File.ReadAllText(Path.Combine(profile, "saved_urls.json")))!["DownloadDirectories"]!["test"]!.GetValue<string>();
            Assert.Equal(Path.Combine(owned, "FK", "board"), mapped);
        }
        Assert.Equal(downloads, ReadDownloadPath(source));
        Assert.Equal("private", File.ReadAllText(original));
        Assert.Equal(targets, links.Select(link => new FileInfo(link.FullName).LinkTarget));

        ProfileUpgrade.Complete(working, []);
        working.Dispose();
        var reopened = DesktopSessionHost.OpenProfileForStartup(source, logger, temporary: false, progress: null, CancellationToken.None);
        using (reopened.Lease) Assert.Equal(0, reopened.MediaLinksSkipped);
        Assert.Single(log.Events, entry => entry.Level == LogEventLevel.Warning);
    }

    [LinuxLinksFact]
    public void SelectedBooruFileLinkIsRecordedAndItsRelocatedPathStaysAbsent()
    {
        using TempDirectory root = new();
        string original = Path.Combine(root.Path, "private.png");
        File.WriteAllText(original, "private");
        string shared = Directory.CreateDirectory(Path.Combine(root.Path, "shared")).FullName;
        string linked = Path.Combine(shared, "original.png");
        File.CreateSymbolicLink(linked, original);
        string source = WriteLegacyProfile(root.Path, Path.Combine(root.Path, "downloads"));
        File.WriteAllText(Path.Combine(source, "booru-catalog.json"), JsonSerializer.Serialize(new
        {
            version = 1, posts = new[] { new { localAssetId = "asset", localPath = linked } }
        }));
        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(linked, Assert.Single(snapshot.ExcludedMediaLinks!));
        Assert.Empty(Assert.Single(snapshot.ManagedMedia!, media => media.Root == shared).Files);
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        foreach (string profile in new[] { working.ProfileDirectory, restored })
        {
            string mapped = JsonNode.Parse(File.ReadAllText(Path.Combine(profile, "booru-catalog.json")))!["posts"]![0]!["localPath"]!.GetValue<string>();
            Assert.StartsWith(profile + Path.DirectorySeparatorChar, mapped, StringComparison.Ordinal);
            Assert.Null(new FileInfo(mapped).LinkTarget);
            Assert.False(File.Exists(mapped));
        }
        Assert.Equal(original, new FileInfo(linked).LinkTarget);
        Assert.Equal("private", File.ReadAllText(linked));
    }

    [LinuxLinksFact]
    public void LinkedRootItsDescendantAndDanglingRootAreLeftAlone()
    {
        using TempDirectory root = new();
        string target = Directory.CreateDirectory(Path.Combine(root.Path, "target")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(target, "nested")).FullName;
        File.WriteAllText(Path.Combine(target, "outside.png"), "outside");
        File.WriteAllText(Path.Combine(nested, "outside.png"), "outside");
        string link = Path.Combine(root.Path, "root-link");
        Directory.CreateSymbolicLink(link, target);
        AssertSkippedRoot(root.Path, "root", link, link);
        AssertSkippedRoot(root.Path, "ancestor", Path.Combine(link, "nested"), link);
        Assert.Equal(target, new DirectoryInfo(link).LinkTarget);

        string dangling = Path.Combine(root.Path, "dangling");
        Directory.CreateSymbolicLink(dangling, target + ".missing");
        AssertSkippedRoot(root.Path, "dangling-profile", dangling, dangling);
        Assert.Equal(target + ".missing", new DirectoryInfo(dangling).LinkTarget);
        Assert.Equal("outside", File.ReadAllText(Path.Combine(target, "outside.png")));
        Assert.Equal("outside", File.ReadAllText(Path.Combine(nested, "outside.png")));
    }

    [WindowsJunctionFact]
    public void WindowsJunctionRootUsesTheSameExclusion()
    {
        using TempDirectory root = new();
        string target = Directory.CreateDirectory(Path.Combine(root.Path, "target")).FullName;
        File.WriteAllText(Path.Combine(target, "outside.png"), "outside");
        string link = Path.Combine(root.Path, "junction");
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/d", "/c", "mklink", "/J", link, target },
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(0, process.ExitCode);
        AssertSkippedRoot(root.Path, "profile", link, link);
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("outside", File.ReadAllText(Path.Combine(target, "outside.png")));
    }

    [LinuxLinksFact]
    public void LinksInTheProfileFailBeforeTheLeaseCanWrite()
    {
        using TempDirectory root = new();
        string source = WriteLegacyProfile(root.Path, Path.Combine(root.Path, "downloads"));
        string nested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
        string link = Path.Combine(nested, "link");
        File.CreateSymbolicLink(link, Path.Combine(root.Path, "missing"));
        string[] before = Directory.GetFileSystemEntries(source).Order(StringComparer.Ordinal).ToArray();
        string settings = File.ReadAllText(Path.Combine(source, "settings.json"));
        Assert.Equal(link, Assert.Throws<ProfileLinkedEntryException>(() => ProfileUpgrade.Open(source, root.Path)).Path);
        Assert.Equal(before, Directory.GetFileSystemEntries(source).Order(StringComparer.Ordinal));
        Assert.Equal(settings, File.ReadAllText(Path.Combine(source, "settings.json")));
        Assert.Equal(Path.Combine(root.Path, "missing"), new FileInfo(link).LinkTarget);
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));

        string alias = Path.Combine(root.Path, "profile-link");
        Directory.CreateSymbolicLink(alias, source);
        Assert.Equal(alias, Assert.Throws<ProfileLinkedEntryException>(() => ProfileUpgrade.Open(alias, root.Path)).Path);
        Assert.Equal(before, Directory.GetFileSystemEntries(source).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void StartupLinkMessagesAreAvailableInAllTwelveLanguages()
    {
        string previous = Texts.Language;
        Texts.Initialize();
        try
        {
            Assert.Equal(12, Texts.Languages.Count);
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                Assert.NotNull(Texts.Own("profile.upgrade.startupTitle"));
                Assert.NotNull(Texts.Own("profile.upgrade.mediaLinksSkipped"));
                Assert.NotNull(Texts.Own("profile.upgrade.linkedProfileEntry"));
                Assert.Contains(4.ToString(Texts.Culture), ProfileUpgradeCatalog.MediaLinksSkipped(4), StringComparison.Ordinal);
                const string path = "profile/nested/link";
                string message = App.StartupFailureMessage(new ProfileLinkedEntryException(path));
                Assert.Contains(path, message, StringComparison.Ordinal);
                Assert.NotEqual(Texts.T("profile.status.unexpected"), message);
            }
            Texts.SetLanguage("de");
            Assert.Equal("4 verknüpfte Einträge wurden unverändert gelassen.", ProfileUpgradeCatalog.MediaLinksSkipped(4));
            Assert.Contains("starte MeowChan neu", App.StartupFailureMessage(new ProfileLinkedEntryException("profile/link")),
                StringComparison.Ordinal);
        }
        finally { Texts.SetLanguage(previous); }
    }

    private static void AssertSkippedRoot(string parent, string name, string downloads, string link)
    {
        string source = WriteLegacyProfile(parent, downloads, name);
        using ProfileLease working = ProfileUpgrade.Open(source, parent);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(link, Assert.Single(snapshot.ExcludedMediaLinks!));
        var media = Assert.Single(snapshot.ManagedMedia!);
        Assert.Empty(media.Files);
        Assert.Empty(media.Directories!);
        snapshot.VerifyExternalMedia(backup);
        string restored = Path.Combine(parent, name + "-restored");
        snapshot.Restore(backup, restored);
        foreach (string profile in new[] { working.ProfileDirectory, restored })
        {
            string owned = ReadDownloadPath(profile);
            Assert.StartsWith(profile + Path.DirectorySeparatorChar, owned, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFileSystemEntries(owned));
        }
        Assert.Equal(downloads, ReadDownloadPath(source));
    }

    private static string WriteLegacyProfile(string parent, string downloads, string name = "legacy")
    {
        string profile = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
        File.WriteAllText(Path.Combine(profile, "settings.json"),
            JsonSerializer.Serialize(new { DownloadPath = downloads, Language = "de", AutomaticUpdateChecks = false }));
        return profile;
    }

    private static string ReadDownloadPath(string profile) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(profile, "settings.json")))!["DownloadPath"]!.GetValue<string>();

    private sealed class LogCapture : ILogEventSink
    {
        internal List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}

internal sealed class LinuxLinksFactAttribute : FactAttribute
{
    public LinuxLinksFactAttribute()
    {
        if (!OperatingSystem.IsLinux()) Skip = "Exercises Linux filesystem symlinks.";
    }
}

internal sealed class WindowsJunctionFactAttribute : FactAttribute
{
    public WindowsJunctionFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Requires a Windows directory junction.";
    }
}
