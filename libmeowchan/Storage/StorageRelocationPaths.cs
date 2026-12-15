using System;
using System.IO;
using MeowChan.Persistence;
using MeowChan.Downloader;

namespace MeowChan.Storage;

internal static class StorageRelocationPaths
{
    internal static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static bool Equal(string? left, string? right) => Comparer.Equals(left, right);

    internal static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length > StorageRelocationPreflight.MaximumPathCharacters
            || path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).AsSpan().ContainsAnyDotSegment())
            throw new InvalidDataException($"Invalid relocation path '{path}'.");
        return ProfileLease.NormalizeDirectory(path);
    }

    // Keep comparisons conservative on filesystems which may fold case.
    internal static bool Inside(string parent, string path)
    {
        string prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        return string.Equals(parent, path, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    internal static ProfileDirectoryIdentity DirectoryIdentity(string path)
    {
        ProfileSnapshot.CheckProfileEntry(path);
        return ProfileDirectoryIdentity.Capture(path);
    }

    internal static ProfileDirectoryIdentity VerifyDirectory(string path, string identity, string? volume = null)
    {
        ProfileSnapshot.CheckProfileEntry(path);
        var current = ProfileDirectoryIdentity.TryCapture(path);
        if (current == null || volume != null && DownloadVolumeIdentity.Read(path, requireExistingDirectory: true) != volume
            || !current.MatchesRelocationToken(identity, confirmedVolume: volume != null))
            throw new StorageRelocationFileException(StorageRelocationIssueCode.DeviceChanged, path, "The recorded directory is unavailable or changed.");
        return current;
    }

    internal static void VerifySeparate(string source, string destination)
    {
        if (Inside(source, destination) || Inside(destination, source))
            throw new StorageRelocationFileException(StorageRelocationIssueCode.UnsafePath, source, "The source and destination overlap.");
        ProfileDirectoryIdentity sourceIdentity = DirectoryIdentity(source);
        ProfileDirectoryIdentity destinationIdentity = DirectoryIdentity(destination);
        for (string? parent = destination; parent != null; parent = Path.GetDirectoryName(parent))
            if (sourceIdentity.Matches(parent))
                throw new StorageRelocationFileException(StorageRelocationIssueCode.UnsafePath, source, "The destination aliases a source directory.");
        for (string? parent = source; parent != null; parent = Path.GetDirectoryName(parent))
            if (destinationIdentity.Matches(parent))
                throw new StorageRelocationFileException(StorageRelocationIssueCode.UnsafePath, source, "The source aliases the destination.");
    }

    internal static bool Exists(string path)
    {
        try { _ = RegularProfileFile.GetEntryAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool ContainsAnyDotSegment(this Span<string> segments)
    {
        foreach (string segment in segments)
            if (segment is "." or "..") return true;
        return false;
    }
}

internal sealed class StorageRelocationFileException(StorageRelocationIssueCode code, string path, string message) : IOException(message)
{
    internal StorageRelocationIssue Issue { get; } = new(code, path, message);
}

internal sealed class StorageRelocationTargetRecoveryException(string destinationRoot, StorageRelocationFileException inner)
    : IOException($"The interrupted transfer cannot verify its recorded destination '{destinationRoot}'.", inner)
{
    internal string DestinationRoot { get; } = destinationRoot;
}
