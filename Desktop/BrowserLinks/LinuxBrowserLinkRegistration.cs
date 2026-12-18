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
    private const string MimeType = "x-scheme-handler/meowchan";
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

    public BrowserLinkRegistrationStatus Read()
    {
        bool owned = IsManaged(files.Read(EntryPath));
        string selected;
        try { selected = xdgMime(["query", "default", MimeType]).Trim(); }
        catch (Exception error) when (error is IOException or Win32Exception)
        {
            return new(BrowserLinkRegistrationState.Unavailable, owned);
        }
        if (selected.Length == 0) return new(BrowserLinkRegistrationState.NotRegistered, owned);
        string? entry = Path.GetFileName(selected) == selected && selected.EndsWith(".desktop", StringComparison.Ordinal)
            ? applicationDirectories.Select(dir => files.Read(Path.Combine(dir, selected))).FirstOrDefault(text => text != null)
            : null;
        string? command = EntryLines(entry).FirstOrDefault(line => line.StartsWith("Exec=", StringComparison.Ordinal))?[5..];
        bool match = executable != null && command != null &&
            (command.StartsWith(DesktopLauncher(executable) + " ", StringComparison.Ordinal) ||
                (!executable.Any(char.IsWhiteSpace) && command.StartsWith(executable + " ", StringComparison.Ordinal)));
        return new(match ? BrowserLinkRegistrationState.Registered : BrowserLinkRegistrationState.OtherPath, owned);
    }

    public void Register()
    {
        if (executable == null) throw new InvalidOperationException("No Linux launcher path.");
        string? previousEntry = files.Read(EntryPath);
        if (previousEntry != null && !IsManaged(previousEntry)) throw new IOException("The desktop entry is already in use.");
        string entry = $"[Desktop Entry]\nType=Application\nName=MeowChan\nExec={DesktopLauncher(executable)} %u\n" +
            $"Icon=MeowChan\nTerminal=false\nNoDisplay=true\nMimeType={MimeType};\n{ManagedEntry}\n";

        files.Write(EntryPath, entry);
        try
        {
            xdgMime(["default", DesktopId, MimeType]);
            if (xdgMime(["query", "default", MimeType]).Trim() != DesktopId)
                throw new IOException("The desktop did not select the MeowChan URL handler.");
        }
        catch
        {
            if (files.Read(EntryPath) == entry)
            {
                if (previousEntry == null)
                {
                    ClearDefault();
                    files.Remove(EntryPath);
                }
                else files.Write(EntryPath, previousEntry);
            }
            throw;
        }
    }

    public void Remove()
    {
        if (!IsManaged(files.Read(EntryPath))) return;
        ClearDefault();
        files.Remove(EntryPath);
    }

    private void ClearDefault()
    {
        foreach (string path in associationFiles)
        {
            if (files.Read(path) is not { } contents) continue;
            string?[] lines = contents.Split('\n');
            bool defaults = false;
            bool changed = false;
            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index]!.Trim();
                if (line.StartsWith('[')) defaults = line == DefaultHeader || line == "[Added Associations]";
                if (!defaults || !line.StartsWith(MimeType + "=", StringComparison.Ordinal)) continue;

                string[] entries = line[(MimeType.Length + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (!entries.Contains(DesktopId, StringComparer.Ordinal)) continue;
                string[] remaining = entries.Where(id => id != DesktopId).ToArray();
                lines[index] = remaining.Length > 0 ? $"{MimeType}={string.Join(';', remaining)};" : null;
                changed = true;
            }
            if (changed) files.Write(path, string.Join('\n', lines.Where(line => line != null)));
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
