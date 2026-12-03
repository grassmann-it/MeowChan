using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using MeowChan.Persistence;

namespace MeowChan.Storage;

// One read-only projection round. A physical alias is matched against the attested parent token
// and the same leaf; a persisted lexical reservation also survives an offline or replaced volume.
internal sealed class LegacyTrashReservations
{
    internal static StringComparer Paths => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, HashSet<string>> _directories = new(Paths);
    private readonly Dictionary<string, HashSet<string>> _tokens = new(StringComparer.Ordinal);
    private readonly HashSet<string> _names = new(Paths);
    internal bool IsEmpty => _names.Count == 0;
    internal bool ContainsName(string name) => _names.Contains(name);

    internal void Add(string directory, string name, string token)
    {
        if (!Path.IsPathFullyQualified(directory) || !LegacyTrashService.ValidLeaf(name))
            throw new InvalidDataException("Invalid reserved legacy path.");
        if (!_directories.TryGetValue(directory, out var names)) _directories.Add(directory, names = new(Paths));
        names.Add(name);
        if (!_tokens.TryGetValue(token, out var physical)) _tokens.Add(token, physical = new(Paths));
        physical.Add(name);
        _names.Add(name);
    }

    internal bool Contains(string path)
    {
        if (IsEmpty || !Path.IsPathFullyQualified(path)) return false;
        string name = Path.GetFileName(path);
        if (!_names.Contains(name)) return false;
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (_directories.TryGetValue(directory, out var names) && names.Contains(name)) return true;
        string? token = TryDirectoryToken(directory);
        return token == null || _tokens.TryGetValue(token, out var held) && held.Contains(name)
            || _tokens.TryGetValue("", out var unresolved) && unresolved.Contains(name);
    }

    internal bool ContainsDirectory(string directory)
    {
        if (IsEmpty) return false;
        string canonical = ProfileLease.NormalizeDirectory(directory);
        if (_directories.ContainsKey(canonical) || _tokens.ContainsKey("")) return true;
        return TryDirectoryToken(canonical) is not { } token || _tokens.ContainsKey(token);
    }

    internal IReadOnlySet<string> PathsIn(string directory)
    {
        if (IsEmpty) return FrozenSet<string>.Empty;
        string canonical = ProfileLease.NormalizeDirectory(directory);
        var result = new HashSet<string>(Paths);
        void Add(IEnumerable<string> names)
        {
            foreach (string name in names) result.Add(Path.Combine(canonical, name));
        }
        if (_directories.TryGetValue(canonical, out var lexical)) Add(lexical);
        if (_tokens.TryGetValue("", out var unresolved)) Add(unresolved);
        if (TryDirectoryToken(canonical) is not { } token) Add(_names);
        else if (_tokens.TryGetValue(token, out var physical)) Add(physical);
        return result.ToFrozenSet(Paths);
    }

    internal static string? TryDirectoryToken(string directory)
    {
        try
        {
            // Path/. deliberately follows a directory alias for observation only. POSIX native
            // parking stores exactly this directory token. Windows uses a volume GUID and 128-bit file id.
            if (!OperatingSystem.IsWindows()) return ProfileDirectoryIdentity.Capture(Path.Combine(directory, ".")).RelocationToken;
            string physical = ProfileDirectoryIdentity.ResolvePhysicalDirectory(directory).Path;
            return LegacyMediaWindowsFile.CaptureDirectoryToken(physical);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException) { return null; }
    }
}
