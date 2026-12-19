using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace MeowChan.Desktop;

internal interface IBrowserLinkFiles
{
    string? Read(string path);
    void Write(string path, string content);
    void Remove(string path);
}

internal sealed class LinuxBrowserLinkRegistration(
    string? executable, string[] applicationDirectories, string[] associationFiles,
    IBrowserLinkFiles files, Func<string[], string> xdgMime) : IBrowserLinkRegistration
{
    internal const string DesktopId = "org.meowchan.desktop.url-handler.desktop";
    private const string MimePrefix = "x-scheme-handler/";
    private static string MimeType(string scheme) => MimePrefix + scheme;
    private const string ManagedEntry = "X-MeowChan-Managed=true";
    private const string DefaultHeader = "[Default Applications]";

    private string EntryPath => Path.Combine(applicationDirectories[0], DesktopId);

    internal LinuxBrowserLinkRegistration(string? executable)
        : this(executable, ApplicationDirectories(), AssociationFiles(), new BrowserLinkFiles(), RunXdgMime) { }

    internal static string? LauncherPath(string? appImage, string? processPath)
    {
        string? path = string.IsNullOrEmpty(appImage) ? processPath : appImage;
        return path is { Length: > 1 } && path[0] == '/' && IsDesktopExecutable(path) &&
            !string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.Ordinal) ? path : null;
    }

    public bool CanRegister => executable != null;

    public BrowserLinkRegistrationStatus Read(IReadOnlyList<string> schemes)
    {
        string? entry = files.Read(EntryPath);
        bool owned = IsManaged(entry);
        try
        {
            var active = schemes.Select(MimeType).ToHashSet(StringComparer.Ordinal);
            if (owned)
            {
                // The marked entry's MimeType line doubles as the inventory, including r323.
                var advertised = EntryLines(entry).Where(line => line.StartsWith("MimeType=", StringComparison.Ordinal))
                    .SelectMany(line => line[9..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                if (active.Count == 0 || !active.SetEquals(advertised)) return new(BrowserLinkRegistrationState.OtherPath, true);
            }
            if (owned || entry == null)
            {
                foreach (string path in associationFiles)
                {
                    if (files.Read(path) is not { } contents) continue;
                    if (SchemeAssociations(contents.Split('\n')).Any(item =>
                        (!owned || !active.Contains(item.Mime)) && item.Entries.Contains(DesktopId, StringComparer.Ordinal)))
                        return new(BrowserLinkRegistrationState.OtherPath, true);
                }
            }
            return BrowserLinkRegistration.ReadAll(schemes, ReadScheme, owned);
        }
        catch (Exception error) when (error is IOException or Win32Exception)
        {
            return new(BrowserLinkRegistrationState.Unavailable, owned);
        }
    }

    private BrowserLinkRegistrationState ReadScheme(string scheme)
    {
        string selected = xdgMime(["query", "default", MimeType(scheme)]).Trim();
        if (selected.Length == 0) return BrowserLinkRegistrationState.NotRegistered;
        string? entry = Path.GetFileName(selected) == selected && selected.EndsWith(".desktop", StringComparison.Ordinal)
            ? applicationDirectories.Select(dir => files.Read(Path.Combine(dir, selected))).FirstOrDefault(text => text != null)
            : null;
        string? command = EntryLines(entry).FirstOrDefault(line => line.StartsWith("Exec=", StringComparison.Ordinal))?[5..];
        bool match = executable != null && command != null &&
            (command.StartsWith(DesktopLauncher(executable) + " ", StringComparison.Ordinal) ||
                (!executable.Any(char.IsWhiteSpace) && command.StartsWith(executable + " ", StringComparison.Ordinal)));
        return match ? BrowserLinkRegistrationState.Registered : BrowserLinkRegistrationState.OtherPath;
    }

    internal void Register() => Register(UrlCommandParser.Schemes);
    internal BrowserLinkRegistrationStatus Read() => Read(UrlCommandParser.Schemes);

    public void Register(IReadOnlyList<string> schemes)
    {
        if (executable == null) throw new InvalidOperationException("No Linux launcher path.");
        string? previousEntry = files.Read(EntryPath);
        if (previousEntry != null && !IsManaged(previousEntry)) throw new IOException("The desktop entry is already in use.");
        if (schemes.Count == 0) { Remove(); return; }
        string[] mimeTypes = schemes.Select(MimeType).ToArray();
        string entry = $"[Desktop Entry]\nType=Application\nName=MeowChan\nExec={DesktopLauncher(executable)} %u\n" +
            $"Icon=MeowChan\nTerminal=false\nNoDisplay=true\nMimeType={string.Join(';', mimeTypes)};\n{ManagedEntry}\n";

        // Each xdg-mime call can change a different key before a later call fails.
        var previousFiles = associationFiles.ToDictionary(path => path, files.Read, StringComparer.Ordinal);
        var cleanup = new List<(string Path, string Before, string After)>();
        files.Write(EntryPath, entry);
        try
        {
            foreach (string mime in mimeTypes)
                xdgMime(["default", DesktopId, mime]);
            foreach (string mime in mimeTypes)
                if (xdgMime(["query", "default", mime]).Trim() != DesktopId)
                    throw new IOException($"The desktop did not select the MeowChan URL handler for {mime}.");
            ClearDefaults(mime => !mimeTypes.Contains(mime, StringComparer.Ordinal), cleanup: cleanup);
        }
        catch
        {
            if (files.Read(EntryPath) == entry)
            {
                if (previousEntry == null) files.Remove(EntryPath);
                else files.Write(EntryPath, previousEntry);
                foreach (var change in cleanup)
                    if (files.Read(change.Path) == change.After) files.Write(change.Path, change.Before);
                ClearDefaults(mime => mimeTypes.Contains(mime, StringComparer.Ordinal), previousFiles);
            }
            throw;
        }
    }

    public void Remove()
    {
        string? entry = files.Read(EntryPath);
        if (entry != null && !IsManaged(entry)) return;
        ClearDefaults(_ => true);
        if (entry != null) files.Remove(EntryPath);
    }

    private void ClearDefaults(Func<string, bool> include, IReadOnlyDictionary<string, string?>? previousFiles = null,
        List<(string Path, string Before, string After)>? cleanup = null)
    {
        foreach (string path in associationFiles)
        {
            if (files.Read(path) is not { } contents) continue;
            string?[] lines = contents.Split('\n');
            string[] previous = previousFiles?[path]?.Split('\n') ?? [];
            var originals = SchemeAssociations(previous).ToLookup(item => (item.Section, item.Mime), item => previous[item.Index]);
            bool changed = false;
            foreach (var item in SchemeAssociations(lines))
            {
                if (!include(item.Mime) || !item.Entries.Contains(DesktopId, StringComparer.Ordinal)) continue;

                // Roll back only our own changes, without replacing unrelated sections or MIME types.
                string? original = originals[(item.Section, item.Mime)].FirstOrDefault();
                string[] remaining = item.Entries.Where(id => id != DesktopId).ToArray();
                string? replacement = original ?? (remaining.Length > 0 ? $"{item.Mime}={string.Join(';', remaining)};" : null);
                if (replacement == lines[item.Index]) continue;
                lines[item.Index] = replacement;
                changed = true;
            }
            if (!changed) continue;
            string updated = string.Join('\n', lines.Where(line => line != null));
            cleanup?.Add((path, contents, updated));
            files.Write(path, updated);
        }
    }

    private static IEnumerable<(int Index, string Section, string Mime, string[] Entries)> SchemeAssociations(string?[] lines)
    {
        string section = "";
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index]!.Trim();
            if (line.StartsWith('[')) section = line;
            if (section is not (DefaultHeader or "[Added Associations]")) continue;
            int separator = line.IndexOf('=');
            if (separator < 0) continue;
            string mime = line[..separator].TrimEnd();
            if (!mime.StartsWith(MimePrefix, StringComparison.Ordinal)) continue;
            yield return (index, section, mime, line[(separator + 1)..].Split(';',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
    }

    private static bool IsManaged(string? entry) => EntryLines(entry).Contains(ManagedEntry, StringComparer.Ordinal);
    private static IEnumerable<string> EntryLines(string? text) => text?.Split('\n', StringSplitOptions.TrimEntries) ?? [];

    private static bool IsDesktopExecutable(string path) => path.IndexOfAny(['\n', '\r', '\t', '=', '\0']) < 0;

    // GIO checks the first token before it expands %% to a literal percent sign.
    private static string DesktopLauncher(string path) =>
        path.Contains('%') ? "env -- " + QuoteExecutable(path) : QuoteExecutable(path);

    // Exec has its own quoting layer over the desktop entry's string escapes.
    internal static string QuoteExecutable(string path)
    {
        var quoted = new StringBuilder("\"");
        foreach (char character in path)
        {
            quoted.Append(character switch
            {
                '\\' => @"\\\\",
                '"' => @"\\" + '"',
                '$' => @"\\$",
                '`' => @"\\`",
                '%' => "%%",
                _ => character.ToString()
            });
        }
        return quoted.Append('"').ToString();
    }

    private static string[] ApplicationDirectories() => new[] { DataHome() }
        .Concat((Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } dirs ? dirs : "/usr/local/share:/usr/share").Split(':'))
        .Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir, "applications")).ToArray();

    private static string DataHome() => XdgHome("XDG_DATA_HOME", ".local/share");
    private static string XdgHome(string variable, string fallback) =>
        Environment.GetEnvironmentVariable(variable) is { } dir && Path.IsPathFullyQualified(dir)
            ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), fallback);

    private static string[] AssociationFiles()
    {
        string configHome = XdgHome("XDG_CONFIG_HOME", ".config");
        string applications = Path.Combine(DataHome(), "applications");
        IEnumerable<string> desktops = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Split(':')
            .Where(name => name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            .Select(name => name.ToLowerInvariant() + "-mimeapps.list");
        return desktops.Append("mimeapps.list").SelectMany(name => new[] { Path.Combine(configHome, name), Path.Combine(applications, name) })
            .Append(Path.Combine(applications, "defaults.list")).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string RunXdgMime(string[] arguments)
    {
        var start = new ProcessStartInfo("xdg-mime") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        // Keep the command's write and search locations consistent with our absolute XDG paths.
        start.Environment["XDG_DATA_HOME"] = DataHome();
        string configHome = XdgHome("XDG_CONFIG_HOME", ".config");
        start.Environment["XDG_CONFIG_HOME"] = configHome;
        if (arguments[0] == "default") Directory.CreateDirectory(configHome);
        using Process process = Process.Start(start) ?? throw new IOException("Could not start xdg-mime.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            string output = process.StandardOutput.ReadToEndAsync(deadline.Token).GetAwaiter().GetResult();
            process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult();
            if (process.ExitCode != 0) throw new IOException($"xdg-mime exited with code {process.ExitCode}.");
            return output;
        }
        catch (OperationCanceledException error)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception problem) when (problem is InvalidOperationException or Win32Exception) { }
            throw new IOException("xdg-mime timed out.", error);
        }
    }

    private sealed class BrowserLinkFiles : IBrowserLinkFiles
    {
        public string? Read(string path)
        {
            try { return File.ReadAllText(path); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        }

        public void Write(string path, string content)
        {
            // xdg-mime edits an existing mimeapps.list symlink at its target.
            if (File.Exists(path)) path = new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(staging, content);
                if (OperatingSystem.IsLinux() && File.Exists(path)) File.SetUnixFileMode(staging, File.GetUnixFileMode(path));
                File.Move(staging, path, overwrite: true);
            }
            finally { File.Delete(staging); }
        }

        public void Remove(string path) => File.Delete(path);
    }
}
