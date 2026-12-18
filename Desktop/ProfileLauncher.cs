using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

/// <summary>The <c>--profile &lt;folder&gt;</c> start argument (plan PLAN-POWER-TAGGEN PR1). It selects the profile of this
/// process like <c>MEOWCHAN_PROFILE</c>, without the environment; every other argument passes through unchanged.</summary>
internal static class ProfileCommandLine
{
    internal const string Switch = "--profile";

    /// <summary>Removes <c>--profile &lt;folder&gt;</c> or <c>--profile=&lt;folder&gt;</c> from <paramref name="args"/>.
    /// <paramref name="profile"/> is the absolute folder, or null without the argument.</summary>
    /// <exception cref="ArgumentException">The argument has no folder or is given twice.</exception>
    internal static string[] Extract(IReadOnlyList<string> args, out string? profile)
    {
        ArgumentNullException.ThrowIfNull(args);
        profile = null;
        List<string> rest = new(args.Count);
        for (int index = 0; index < args.Count; index++)
        {
            string arg = args[index];
            string? value;
            if (arg == Switch)
            {
                if (index + 1 >= args.Count || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException("Usage: MeowChan --profile <folder>");
                value = args[++index];
            }
            else if (arg.StartsWith(Switch + "=", StringComparison.Ordinal)) value = arg[(Switch.Length + 1)..];
            else { rest.Add(arg); continue; }
            if (profile != null) throw new ArgumentException("--profile may be given only once.");
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) throw new ArgumentException("Usage: MeowChan --profile <folder>");
            profile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        }
        return rest.ToArray();
    }
}

internal static class BundledPluginCommandLine
{
    internal const string Switch = "--accept-bundled-plugins";

    internal static string[] Extract(IReadOnlyList<string> args, out bool acceptBundledPlugins)
    {
        ArgumentNullException.ThrowIfNull(args);
        acceptBundledPlugins = false;
        List<string> rest = new(args.Count);
        foreach (string arg in args)
        {
            if (arg != Switch)
            {
                rest.Add(arg);
                continue;
            }
            if (acceptBundledPlugins) throw new ArgumentException(Switch + " may be given only once.");
            acceptBundledPlugins = true;
        }
        return rest.ToArray();
    }
}

internal static class MinimizedStartupCommandLine
{
    internal const string Switch = "--minimized";

    internal static string[] Extract(IReadOnlyList<string> args, out bool startMinimized)
    {
        ArgumentNullException.ThrowIfNull(args);
        startMinimized = false;
        List<string> rest = new(args.Count);
        foreach (string arg in args)
        {
            if (arg != Switch)
            {
                rest.Add(arg);
                continue;
            }
            if (startMinimized) throw new ArgumentException(Switch + " may be given only once.");
            startMinimized = true;
        }
        return rest.ToArray();
    }
}

/// <summary>Why the <c>--media-folder</c> start argument cannot be used as given.</summary>
internal enum StartupMediaFolderProblem
{
    None,
    /// <summary>No folder after the switch, an empty or control-character value, or the switch twice.</summary>
    Malformed,
    /// <summary>The argument came without <c>--profile</c>: it belongs to a new profile's first start only.</summary>
    NeedsProfile
}

/// <summary>The <c>--media-folder &lt;folder&gt;</c> start argument as read from the command line. A problem never stops the
/// start; the window explains it once the session is up.</summary>
internal sealed record StartupMediaFolderArgument(string? Path, StartupMediaFolderProblem Problem, bool OpenMediaView = false);

/// <summary>Reads <c>--media-folder &lt;folder&gt;</c> (or <c>=&lt;folder&gt;</c>) and removes it from the arguments. The folder
/// is the one the "New profile" dialog picked: the new process registers it as a read-only folder source on its first start.</summary>
internal static class StartupMediaFolderCommandLine
{
    internal const string Switch = "--media-folder";

    internal static string[] Extract(IReadOnlyList<string> args, bool hasProfile, out StartupMediaFolderArgument? argument)
    {
        ArgumentNullException.ThrowIfNull(args);
        argument = null;
        List<string> rest = new(args.Count);
        bool seen = false, malformed = false;
        string? path = null;
        for (int index = 0; index < args.Count; index++)
        {
            string arg = args[index];
            string? value;
            if (arg == Switch)
            {
                if (index + 1 >= args.Count || args[index + 1].StartsWith("--", StringComparison.Ordinal)) { malformed = true; seen = true; continue; }
                value = args[++index];
            }
            else if (arg.StartsWith(Switch + "=", StringComparison.Ordinal)) value = arg[(Switch.Length + 1)..];
            else { rest.Add(arg); continue; }
            malformed |= seen || string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl);
            seen = true;
            if (!malformed) path = Normalize(value);
            malformed |= path == null;
        }
        if (!seen) return rest.ToArray();
        argument = malformed ? new(null, StartupMediaFolderProblem.Malformed)
            : !hasProfile ? new(path, StartupMediaFolderProblem.NeedsProfile) : new(path, StartupMediaFolderProblem.None);
        return rest.ToArray();
    }

    private static string? Normalize(string value)
    {
        try { return System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(value)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or System.IO.PathTooLongException) { return null; }
    }
}

/// <summary>How the profile of this process was chosen. Only a profile opened by <c>--profile</c> or the default
/// profile records itself in the profile list; a profile chosen by an environment variable (tests, smokes,
/// scripted starts) leaves the list as it is, so the variables keep their exact former behaviour.</summary>
internal static class ProfileStartup
{
    internal static StartupFolderSession? FolderSession { get; set; }
    internal static StartupUrlRequest? UrlRequest { get; set; }
    internal static bool AcceptBundledPlugins { get; set; }
    // A real lease conflict can still arise between the entry-point probe and opening the profile.
    internal static bool TryActivationOnLockConflict { get; set; }
    internal static bool StartMinimized { get; set; }

    /// <summary>Set by the app's entry point for an ordinary start; false everywhere else (tests, smokes, tools).</summary>
    internal static bool RecordsInProfileList { get; set; }

    private static StartupMediaFolderArgument? s_mediaFolder;

    /// <summary>Set by the app's entry point from <c>--media-folder</c>; the window takes it once.</summary>
    internal static StartupMediaFolderArgument? MediaFolder
    {
        get => System.Threading.Volatile.Read(ref s_mediaFolder);
        set => System.Threading.Volatile.Write(ref s_mediaFolder, value);
    }

    /// <summary>The start argument for a media folder, once: a second call (or another window) gets nothing.</summary>
    internal static StartupMediaFolderArgument? TakeMediaFolder() => System.Threading.Interlocked.Exchange(ref s_mediaFolder, null);

    internal static bool SelectedByEnvironment(string? meowChanProfile, string? oChanProfile, string? argument) =>
        string.IsNullOrWhiteSpace(argument) && (!string.IsNullOrWhiteSpace(meowChanProfile) || !string.IsNullOrWhiteSpace(oChanProfile));
}

/// <summary>Opens a profile in a new app process. The test seam: smokes use a fake that records instead of starting.</summary>
internal interface IProfileLauncher
{
    /// <param name="profileDirectory">The profile folder to open.</param>
    /// <param name="mediaFolder">A validated media folder the new window adds as a read-only folder source, or null.</param>
    void Launch(string profileDirectory, string? mediaFolder = null);
}

/// <summary>Starts this app again with <c>--profile</c>. The child never inherits <c>MEOWCHAN_PROFILE</c>/<c>OCHAN_PROFILE</c>:
/// the argument alone chooses its profile.</summary>
internal sealed class ProcessProfileLauncher : IProfileLauncher
{
    private const string ExtractAndRun = "--appimage-extract-and-run";

    public void Launch(string profileDirectory, string? mediaFolder = null)
    {
        string? appImage = OperatingSystem.IsLinux() ? Environment.GetEnvironmentVariable("APPIMAGE") : null;
        string? appDir = OperatingSystem.IsLinux() ? Environment.GetEnvironmentVariable("APPDIR") : null;
        ProcessStartInfo info = CreateStartInfo(profileDirectory, Environment.ProcessPath,
            System.Reflection.Assembly.GetEntryAssembly()?.Location, appImage, mediaFolder, appDir,
            appImage != null && appDir != null ? InstallChannelDetector.ReadLinuxMountInfo() : null,
            appImage != null && appDir != null ? ReadLinuxParentExecutable() : null);

        if (info.ArgumentList[0] == ExtractAndRun)
        {
            StartExtractedImage(info);
            return;
        }

        using Process process = Process.Start(info) ?? throw new InvalidOperationException("The new window could not be started.");
    }

    private static void StartExtractedImage(ProcessStartInfo info)
    {
        Task running = StartAndWaitForExtractionAsync(info);
        if (running.IsCompleted)
            running.GetAwaiter().GetResult();
        else
            OpenActions.Start(() => running, "profile.appImageExtraction");
    }

    private static async Task StartAndWaitForExtractionAsync(ProcessStartInfo info)
    {
        // The runtime otherwise shares one extraction directory per image and removes it on exit.
        DirectoryInfo temp = Directory.CreateTempSubdirectory("meowchan-appimage-");
        try
        {
            info.Environment["TMPDIR"] = temp.FullName;
            using Process process = Process.Start(info) ?? throw new InvalidOperationException("The new window could not be started.");
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        finally { DeleteEmptyTempDirectory(temp); }
    }

    private static void DeleteEmptyTempDirectory(DirectoryInfo temp)
    {
        try { temp.Delete(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static ProcessStartInfo CreateStartInfo(string profileDirectory, string? processPath, string? entryAssembly, string? appImage,
        string? mediaFolder = null, string? appDir = null, string[]? mountInfo = null, string? parentExecutable = null)
    {
        if (!Path.IsPathFullyQualified(profileDirectory)) throw new ArgumentException("The profile folder must be absolute.", nameof(profileDirectory));
        string executable = processPath ?? throw new InvalidOperationException("The app's own executable is unknown.");
        bool mounted = false, extracted = false;
        if (OperatingSystem.IsLinux() && appImage != null && Path.IsPathFullyQualified(appImage) && appDir != null
            && Path.IsPathFullyQualified(appDir) && File.Exists(appImage))
        {
            string root = Path.TrimEndingDirectorySeparator(appDir);
            string payload = Path.Combine(root, "usr/lib/meowchan");
            if (executable == Path.Combine(payload, "MeowChan"))
            {
                mounted = InstallChannelDetector.IsMountedAppImage(payload, appImage, root, mountInfo);
                // The pinned type-2 runtime forks for extract-and-run and waits as the app's direct parent.
                extracted = !mounted && parentExecutable == appImage
                    && Path.GetFileName(root).StartsWith("appimage_extracted_", StringComparison.Ordinal);
            }
        }

        ProcessStartInfo info = new(mounted || extracted ? appImage! : executable) { UseShellExecute = false };
        if (mounted || extracted)
        {
            // The type-2 runtime consumes this override before it considers its own executable.
            info.Environment.Remove("TARGET_APPIMAGE");
            info.Environment.Remove("APPIMAGE_EXTRACT_AND_RUN");
        }
        if (extracted) info.ArgumentList.Add(ExtractAndRun);
        // A framework-dependent start (dotnet MeowChan.dll) needs the app assembly as the first argument.
        if (!mounted && !extracted && IsDotnetHost(executable) && !string.IsNullOrWhiteSpace(entryAssembly))
            info.ArgumentList.Add(entryAssembly);
        info.ArgumentList.Add(ProfileCommandLine.Switch);
        info.ArgumentList.Add(ProfileLease.NormalizeDirectory(profileDirectory));
        if (mediaFolder != null)
        {
            if (!Path.IsPathFullyQualified(mediaFolder)) throw new ArgumentException("The media folder must be absolute.", nameof(mediaFolder));
            info.ArgumentList.Add(StartupMediaFolderCommandLine.Switch);
            info.ArgumentList.Add(ProfileLease.NormalizeDirectory(mediaFolder));
        }
        info.Environment.Remove("MEOWCHAN_PROFILE");
        info.Environment.Remove("OCHAN_PROFILE");
        return info;
    }

    private static string? ReadLinuxParentExecutable()
    {
        try { return new FileInfo($"/proc/{GetParentProcessId()}/exe").LinkTarget; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    [DllImport("libc", EntryPoint = "getppid", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetParentProcessId();

    private static bool IsDotnetHost(string path) =>
        string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase);
}

internal enum ProfileFolderKind
{
    /// <summary>Nothing there yet, or an empty folder: a new profile.</summary>
    New,
    /// <summary>A folder that already holds a MeowChan profile.</summary>
    Existing,
    /// <summary>A folder with other content: never turned into a profile.</summary>
    Foreign,
    /// <summary>A file, link or unreadable entry.</summary>
    Unusable
}

internal enum ProfileOpenCheck { Ready, Current, InUse, Missing, NotAProfile }

/// <summary>The decisions before a profile opens in a new window. Pure checks on the file system; nothing is written.</summary>
internal static class ProfileOpenPolicy
{
    // Only the lease's own files prove a profile: a settings.json alone could belong to any other program.
    private static readonly string[] ProfileMarkers = { ".meowchan-profile.protocol", ".meowchan-profile.lock", ".ochan-profile.lock" };

    internal static ProfileFolderKind Classify(string folder) => Classify(folder, static path => Directory.EnumerateFileSystemEntries(path));

    /// <summary>
    /// Classifies <paramref name="folder"/> without listing it: the three marker files are looked up by name, and "empty" needs only the
    /// first entry of <paramref name="enumerate"/>. A folder with 100 000 entries (a pictures folder) or on a slow network share costs
    /// the same as an empty one. <paramref name="enumerate"/> is the test seam for the directory listing.
    /// </summary>
    internal static ProfileFolderKind Classify(string folder, Func<string, IEnumerable<string>> enumerate)
    {
        try
        {
            string path = ProfileLease.NormalizeDirectory(folder);
            FileSystemInfo info = new DirectoryInfo(path);
            if (!info.Exists) return File.Exists(path) || new FileInfo(path).LinkTarget != null ? ProfileFolderKind.Unusable : ProfileFolderKind.New;
            foreach (string marker in ProfileMarkers)
                if (MarkerExists(Path.Combine(path, marker))) return ProfileFolderKind.Existing;
            using IEnumerator<string> entries = enumerate(path).GetEnumerator();
            return entries.MoveNext() ? ProfileFolderKind.Foreign : ProfileFolderKind.New;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return ProfileFolderKind.Unusable; }
    }

    // Whatever sits under a marker's name counts (a file, a folder, even a dangling link), as the former name comparison did.
    private static bool MarkerExists(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget != null;

    /// <summary>Whether <paramref name="target"/> can open in a new window now. The current profile and a profile another
    /// window holds are not started again (one window per profile); a vanished folder is not recreated from the list.</summary>
    internal static ProfileOpenCheck CheckOpen(string target, string currentProfile)
    {
        target = ProfileUpgrade.WorkingDirectoryFor(target);
        if (ProfileRegistry.SamePath(target, currentProfile)) return ProfileOpenCheck.Current;
        switch (Classify(target))
        {
            case ProfileFolderKind.New when !Directory.Exists(target): return ProfileOpenCheck.Missing;
            case ProfileFolderKind.Foreign or ProfileFolderKind.Unusable: return ProfileOpenCheck.NotAProfile;
        }
        return ProfileLease.IsInUse(target) ? ProfileOpenCheck.InUse : ProfileOpenCheck.Ready;
    }

    /// <summary>True when one folder is the other or lies inside it.</summary>
    internal static bool Overlaps(string left, string right)
    {
        string a = ProfileLease.NormalizeDirectory(left) + Path.DirectorySeparatorChar;
        string b = ProfileLease.NormalizeDirectory(right) + Path.DirectorySeparatorChar;
        return a.StartsWith(b, ProfileRegistry.PathComparison) || b.StartsWith(a, ProfileRegistry.PathComparison);
    }

    /// <summary>The folder name for a profile called <paramref name="name"/>: letters, digits, '-' and '_' only.</summary>
    internal static string Slug(string name)
    {
        char[] characters = name.Trim().Select(character => char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-').ToArray();
        string slug = string.Join('-', new string(characters).Split('-', StringSplitOptions.RemoveEmptyEntries));
        if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
        return slug.Length == 0 ? "profile" : slug;
    }

    /// <summary>The first of <c>base</c>, <c>base-2</c>, <c>base-3</c>, … that does not exist yet.</summary>
    internal static string FreeFolder(string parent, string slug)
    {
        string candidate = Path.Combine(parent, slug);
        for (int number = 2; (Directory.Exists(candidate) || File.Exists(candidate)) && number < 1000; number++)
            candidate = Path.Combine(parent, slug + "-" + number);
        return candidate;
    }

    /// <summary>Where new profiles go by default: <c>.MeowChan-profiles</c> next to the default profile.</summary>
    internal static string? DefaultProfilesParent()
    {
        string home = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(home) || !Path.IsPathFullyQualified(home) ? null : Path.Combine(home, ".MeowChan-profiles");
    }

    /// <summary>Where a new profile downloads by default: <c>MeowChan-&lt;name&gt;</c> beside the current download folder,
    /// never inside it, so two profiles never share (and clean up) the same download folder.</summary>
    internal static string SuggestDownloadFolder(string currentDownloadPath, string slug)
    {
        string current = ProfileLease.NormalizeDirectory(currentDownloadPath);
        string parent = Path.GetDirectoryName(current) ?? current;
        return FreeFolder(parent, "MeowChan-" + slug);
    }
}
