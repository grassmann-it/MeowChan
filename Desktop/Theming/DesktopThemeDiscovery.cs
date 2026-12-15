using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace MeowChan.Desktop.Theming;

/// <summary>One snapshot of installed Linux color themes, taken only when the import picker is opened.</summary>
internal static class DesktopThemeDiscovery
{
    internal enum Kind { Kde, Gtk }

    internal sealed record Entry(string Name, Kind Format, bool Active, string Root, string RelativePath = "",
        string? GtkConfigRoot = null, bool PreferDark = false, Entry? KdeFallback = null);

    internal sealed record Locations(string ConfigHome, string[] GtkRoots, string[] KdeRoots, string? GtkTheme,
        string? Desktop, bool PreferDark)
    {
        internal static Locations Current(bool preferDark)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? string.Empty;
            string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? string.Empty;
            if (!Path.IsPathFullyQualified(config)) config = Path.Combine(home, ".config");
            if (!Path.IsPathFullyQualified(data)) data = Path.Combine(home, ".local", "share");
            string? system = Environment.GetEnvironmentVariable("XDG_DATA_DIRS");
            if (string.IsNullOrEmpty(system)) system = "/usr/local/share:/usr/share";
            string[] roots = new[] { data }.Concat(system.Split(':').Take(32)).Where(Path.IsPathFullyQualified).ToArray();
            return new Locations(config,
                new[] { Path.Combine(home, ".themes") }.Concat(roots.Select(root => Path.Combine(root, "themes"))).ToArray(),
                roots.Select(root => Path.Combine(root, "color-schemes")).ToArray(),
                Environment.GetEnvironmentVariable("GTK_THEME"), Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"), preferDark);
        }
    }

    private const int MaximumCatalogEntries = 256;
    private const int MaximumDirectoryEntries = 1024;
    private static readonly string[] GtkVersions = ["gtk-4.0", "gtk-3.0"];

    internal static bool IsAvailable => OperatingSystem.IsLinux()
        && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

    internal static async Task<IReadOnlyList<Entry>> DiscoverCurrentAsync(bool preferDark, CancellationToken cancellationToken)
    {
        if (!IsAvailable) return [];
        Locations locations = Locations.Current(preferDark);
        if (string.IsNullOrWhiteSpace(locations.GtkTheme))
        {
            string? portalTheme = await ReadGtkThemeFromPortalAsync(cancellationToken).ConfigureAwait(false);
            if (IsThemeName(portalTheme)) locations = locations with { GtkTheme = portalTheme };
        }
        return Discover(locations, cancellationToken);
    }

    private static async Task<string?> ReadGtkThemeFromPortalAsync(CancellationToken cancellationToken)
    {
        if (DBusAddress.Session is not { Length: > 0 } address) return null;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(750));
        Task? pending = null;
        try
        {
            using DBusConnection connection = new(address);
            pending = connection.ConnectAsync().AsTask();
            await pending.WaitAsync(timeout.Token).ConfigureAwait(false);
            Task<string?> read = connection.CallMethodAsync(PortalGtkThemeRequest(connection), static (message, _) =>
            {
                var reader = message.GetBodyReader();
                return reader.ReadSignatureAsString() == "s" ? reader.ReadString() : null;
            }, null);
            pending = read;
            return await read.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException)) { return null; }
        finally
        {
            // A timed-out wait leaves the operation to finish as the disposed connection closes.
            if (pending != null && !pending.IsCompletedSuccessfully)
                _ = pending.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private static MessageBuffer PortalGtkThemeRequest(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: "org.freedesktop.portal.Desktop", path: "/org/freedesktop/portal/desktop",
            @interface: "org.freedesktop.portal.Settings", member: "ReadOne", signature: "ss");
        writer.WriteString("org.gnome.desktop.interface");
        writer.WriteString("gtk-theme");
        return writer.CreateMessage();
    }

    internal static IReadOnlyList<Entry> Discover(Locations locations, CancellationToken cancellationToken)
    {
        if (!IsAvailable) return [];
        var kde = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var gtk = new Dictionary<string, Entry>(StringComparer.Ordinal);
        bool inKde = locations.Desktop?.Split(':').Any(name =>
            name.Equals("KDE", StringComparison.OrdinalIgnoreCase) || name.Equals("Plasma", StringComparison.OrdinalIgnoreCase)) == true;
        string? kdeConfig = ReadConfig(locations.ConfigHome, "kdeglobals", "General", "ColorScheme", cancellationToken);
        string? gtkTheme = locations.GtkTheme;
        bool preferDark = locations.PreferDark;
        if (!string.IsNullOrWhiteSpace(gtkTheme))
        {
            string[] variant = gtkTheme.Split(':', 2);
            gtkTheme = variant[0];
            if (variant.Length == 2) preferDark = variant[1].Equals("dark", StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            foreach (string version in GtkVersions)
            {
                string settings = version + "/settings.ini";
                gtkTheme = ReadConfig(locations.ConfigHome, settings, "Settings", "gtk-theme-name", cancellationToken);
                string? prefer = ReadConfig(locations.ConfigHome, settings, "Settings", "gtk-application-prefer-dark-theme", cancellationToken);
                if (prefer is "true" or "1") preferDark = true;
                if (!string.IsNullOrWhiteSpace(gtkTheme)) break;
            }
        }

        gtkTheme ??= "Adwaita";
        foreach (string root in locations.KdeRoots.Distinct(StringComparer.Ordinal))
        {
            foreach (string item in CatalogNames(root, cancellationToken))
            {
                if (kde.Count == MaximumCatalogEntries) break;
                if (!item.EndsWith(".colors", StringComparison.OrdinalIgnoreCase)) continue;
                string name = Path.GetFileNameWithoutExtension(item);
                if (UserThemeLibrary.TryNormalizeName(name, out _) && CanRead(root, item))
                    kde.TryAdd(name, new Entry(name, Kind.Kde, false, root, item));
            }
        }

        foreach (string root in locations.GtkRoots.Distinct(StringComparer.Ordinal))
        {
            foreach (string name in CatalogNames(root, cancellationToken))
            {
                if (gtk.Count == MaximumCatalogEntries) break;
                if (IsThemeName(name) && HasGtkSheet(root, name))
                    gtk.TryAdd(name, new Entry(name, Kind.Gtk, false, root, name, PreferDark: preferDark));
            }
        }

        Entry? activeKde = null;
        if (inKde || string.IsNullOrEmpty(locations.Desktop))
        {
            Entry? fallback = null;
            if (IsThemeName(kdeConfig))
            {
                string item = kdeConfig + ".colors";
                string? root = locations.KdeRoots.FirstOrDefault(root => CanRead(root, item));
                if (root != null) fallback = new Entry(kdeConfig!, Kind.Kde, false, root, item);
            }
            if (CanRead(locations.ConfigHome, "kdeglobals"))
                activeKde = new Entry(IsThemeName(kdeConfig) ? kdeConfig! : "KDE", Kind.Kde, true,
                    locations.ConfigHome, "kdeglobals", KdeFallback: fallback);
            else if (fallback != null)
                activeKde = fallback with { Active = true };
        }

        string? gtkRoot = IsThemeName(gtkTheme) ? locations.GtkRoots.FirstOrDefault(root => HasGtkSheet(root, gtkTheme)) : null;
        bool hasOverrides = GtkVersions.Any(version => CanRead(locations.ConfigHome, version + "/gtk.css")
            || CanRead(locations.ConfigHome, version + "/colors.css"));
        bool gtkIsActive = !inKde || locations.GtkTheme != null || hasOverrides || gtkRoot != null;
        Entry? activeGtk = gtkIsActive && (gtkRoot != null || hasOverrides || GtkCssColorExtractor.IsAdwaita(gtkTheme))
            ? new Entry(IsThemeName(gtkTheme) ? gtkTheme : "GTK", Kind.Gtk, true, gtkRoot ?? string.Empty,
                gtkRoot == null ? string.Empty : gtkTheme, locations.ConfigHome, preferDark)
            : null;

        var result = new List<Entry>();
        if (activeKde != null) { result.Add(activeKde); kde.Remove(activeKde.Name); }
        if (activeGtk != null) { result.Add(activeGtk); gtk.Remove(activeGtk.Name); }
        result.AddRange(kde.Values.Concat(gtk.Values).OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Format));
        return result;
    }

    internal static async Task<ThemeFileData> ReadAsync(Entry entry, int limitKiB, CancellationToken cancellationToken)
    {
        if (!IsAvailable) throw new PlatformNotSupportedException();
        if (entry.Format == Kind.Kde)
        {
            try { return await ReadKdeAsync(entry, cancellationToken).ConfigureAwait(false); }
            catch (ThemeFileException error) when (error.Reason == ThemeFileError.Invalid && entry.KdeFallback != null)
            { return await ReadKdeAsync(entry.KdeFallback, cancellationToken).ConfigureAwait(false); }
        }

        var import = new GtkImport(limitKiB, cancellationToken);
        if (entry.RelativePath.Length != 0)
        {
            foreach (string version in GtkVersions)
            {
                string directory = entry.RelativePath + "/" + version;
                string primary = entry.PreferDark ? "gtk-dark.css" : "gtk.css";
                string alternate = entry.PreferDark ? "gtk.css" : "gtk-dark.css";
                await import.ReadAsync(entry.Root, directory + "/" + primary).ConfigureAwait(false);
                if (!import.Extractor.HasPalette())
                    await import.ReadAsync(entry.Root, directory + "/" + alternate).ConfigureAwait(false);
                if (import.Extractor.HasPalette()) break;
            }
        }

        if (entry.GtkConfigRoot != null)
        {
            foreach (string version in GtkVersions)
            {
                string directory = Path.Combine(entry.GtkConfigRoot, version);
                bool colors = await import.ReadAsync(directory, "colors.css").ConfigureAwait(false);
                bool css = await import.ReadAsync(directory, "gtk.css").ConfigureAwait(false);
                if (colors || css) break;
            }
        }

        return import.Extractor.Build(entry.Name, entry.PreferDark)
            ?? throw new ThemeFileException(import.Extractor.UsesResources || GtkCssColorExtractor.IsAdwaita(entry.Name)
                ? ThemeFileError.GtkResources : ThemeFileError.Invalid);
    }

    private static async Task<ThemeFileData> ReadKdeAsync(Entry entry, CancellationToken cancellationToken)
    {
        using SafeFileHandle? root = OpenRoot(entry.Root);
        using FileStream? stream = root == null ? null : OpenFile(root, entry.RelativePath);
        if (stream == null) throw new ThemeFileException(ThemeFileError.Invalid);
        return await ThemeFile.ReadAsync(stream, entry.Name + ".colors", cancellationToken).ConfigureAwait(false);
    }

    private static bool IsThemeName(string? name) => UserThemeLibrary.TryNormalizeName(name, out string normalized)
        && normalized == name && name is not ("." or "..") && normalized.IndexOfAny(['/', '\\', ':']) < 0;

    private static bool HasGtkSheet(string root, string name) => GtkVersions.Any(version =>
        CanRead(root, name + "/" + version + "/gtk.css") || CanRead(root, name + "/" + version + "/gtk-dark.css"));

    private static bool CanRead(string directory, string relative)
    {
        using SafeFileHandle? root = OpenRoot(directory);
        using FileStream? file = root == null ? null : OpenFile(root, relative);
        return file != null;
    }

    private static string[] CatalogNames(string path, CancellationToken cancellationToken)
    {
        using SafeFileHandle? root = OpenRoot(path);
        if (root == null) return [];
        try
        {
            // Enumerate the opened directory even if its old path is concurrently renamed or replaced.
            string descriptor = "/proc/self/fd/" + root.DangerousGetHandle().ToInt64();
            var names = new List<string>();
            foreach (string entry in Directory.EnumerateFileSystemEntries(descriptor).Take(MaximumDirectoryEntries))
            {
                cancellationToken.ThrowIfCancellationRequested();
                names.Add(Path.GetFileName(entry));
            }
            names.Sort(StringComparer.Ordinal);
            return names.ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string? ReadConfig(string rootPath, string path, string group, string key, CancellationToken cancellationToken)
    {
        using SafeFileHandle? root = OpenRoot(rootPath);
        using FileStream? stream = root == null ? null : OpenFile(root, path);
        if (stream == null) return null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = new byte[ThemeFile.MaximumBytes + 1];
            int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length == bytes.Length) return null;
            using var reader = new StringReader(System.Text.Encoding.UTF8.GetString(bytes, 0, length).TrimStart('\uFEFF'));
            bool inGroup = false;
            while (reader.ReadLine() is { } line)
            {
                line = line.Trim();
                if (line.StartsWith('[')) inGroup = line == "[" + group + "]";
                if (!inGroup) continue;
                int equals = line.IndexOf('=');
                if (equals > 0 && line.AsSpan(0, equals).Trim().SequenceEqual(key.AsSpan()))
                    return line[(equals + 1)..].Trim();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private sealed class GtkImport(int limitKiB, CancellationToken cancellationToken)
    {
        private const int MaximumFiles = 4;
        private const int MaximumImportDepth = 3;
        private readonly HashSet<(string Root, string Relative)> _loaded = [];
        internal GtkCssColorExtractor Extractor { get; } = new(limitKiB);

        internal async Task<bool> ReadAsync(string rootPath, string relative)
        {
            if (!Path.IsPathFullyQualified(rootPath)) return false;
            rootPath = Path.GetFullPath(rootPath);
            using SafeFileHandle? root = OpenRoot(rootPath);
            return root != null && await ReadSheetAsync(root, rootPath, relative, new HashSet<string>(StringComparer.Ordinal), 0)
                .ConfigureAwait(false);
        }

        private async Task<bool> ReadSheetAsync(SafeFileHandle root, string rootPath, string relative, HashSet<string> chain, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (depth > MaximumImportDepth || !chain.Add(relative)) return false;
            try
            {
                if (_loaded.Contains((rootPath, relative))) return true;
                if (_loaded.Count >= MaximumFiles) return false;
                using FileStream? stream = OpenFile(root, relative);
                if (stream == null) return false;
                _loaded.Add((rootPath, relative));
                foreach (GtkCssColorExtractor.Statement statement in await Extractor.ScanAsync(stream, cancellationToken).ConfigureAwait(false))
                {
                    if (statement.Name != null) Extractor.Define(statement);
                    else if (ResolveImport(rootPath, relative, statement.Value) is not { } target
                        || !await ReadSheetAsync(root, rootPath, target, chain, depth + 1).ConfigureAwait(false))
                        Extractor.SkipImport(statement.Value);
                }
                return true;
            }
            finally { chain.Remove(relative); }
        }

        private static string? ResolveImport(string root, string current, string target)
        {
            if (target.Length == 0 || target[0] == '/' || target.IndexOfAny([':', '\\', '%', '?', '#']) >= 0
                || target.Any(char.IsControl) || !target.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
                return null;

            string directory = Path.GetDirectoryName(Path.Combine(root, current))!;
            string full = Path.GetFullPath(target, directory);
            string prefix = Path.TrimEndingDirectorySeparator(root) + "/";
            return full.StartsWith(prefix, StringComparison.Ordinal) ? full[prefix.Length..] : null;
        }
    }

    private static SafeFileHandle? OpenRoot(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return null;
        using SafeFileHandle slash = ProfileDirectoryIdentity.OpenDirectory("/");
        string canonical = Path.GetFullPath(path);
        return canonical == "/" ? ProfileDirectoryIdentity.OpenDirectory("/") : OpenDirectories(slash, canonical[1..]);
    }

    private static FileStream? OpenFile(SafeFileHandle root, string relative)
    {
        int slash = relative.LastIndexOf('/');
        using SafeFileHandle? directory = slash < 0 ? null : OpenDirectories(root, relative[..slash]);
        if (slash >= 0 && directory == null) return null;
        try { return RegularProfileFile.OpenReadRelative(directory ?? root, relative[(slash + 1)..], bufferSize: 4096); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    // Pin each directory via openat and refuse symlinks at every component, including the final file.
    // The lookup cannot be redirected by exchanging an already inspected path for a symlink.
    private static SafeFileHandle? OpenDirectories(SafeFileHandle root, string path)
    {
        int flags = RegularProfileFile.GetUnixReadFlags(macOS: false, RuntimeInformation.ProcessArchitecture)
            | (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x4000 : 0x10000); // O_DIRECTORY
        SafeFileHandle? directory = null;
        try
        {
            foreach (string name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (name is "." or ".." || name.Contains('\0')) return null;
                int descriptor = OpenAt(directory ?? root, name, flags, 0);
                if (descriptor < 0) return null;
                directory?.Dispose();
                directory = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
            }
            SafeFileHandle? result = directory;
            directory = null;
            return result;
        }
        finally { directory?.Dispose(); }
    }

    [DllImport("libc", EntryPoint = "openat")]
    private static extern int OpenAt(SafeFileHandle directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags, int mode);
}
