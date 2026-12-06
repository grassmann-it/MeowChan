using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MeowChan.Persistence;
using Serilog;

namespace MeowChan.Desktop.Theming;

internal sealed record PendingThemePack(Guid Id, ThemePack Pack);

/// <summary>Persists validated packages using the same relative file layout as the archive.</summary>
internal static class ThemePackStore
{
    internal static void Install(string profile, PendingThemePack pending, UserTheme theme, ThemePackageLimits limits)
    {
        if (theme.PackageId != pending.Id || theme.Document == null)
            throw new InvalidOperationException("The theme package has no matching library entry.");
        IReadOnlyDictionary<string, byte[]> files = pending.Pack.Files;
        ThemePackArchive.ValidateFiles(files, limits);

        string root = Root(profile, create: true);
        string destination = Path.Combine(root, pending.Id.ToString("N"));
        string stage = Path.Combine(root, ".pending-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        bool installed = false;
        try
        {
            foreach (var (name, bytes) in files)
            {
                string target = Path.Combine(stage, name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using FileStream output = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            Directory.Move(stage, destination);
            installed = true;
        }
        finally
        {
            if (!installed) TryDelete(stage);
        }
    }

    internal static IReadOnlyDictionary<string, byte[]> Read(string profile, Guid id, ThemePackageLimits limits,
        CancellationToken token)
    {
        string directory = Path.Combine(Root(profile, create: false), id.ToString("N"));
        EnsureDirectory(directory, create: false);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var paths = new ThemePackArchive.EntryPaths();
        var budget = new ThemePackageLimits.Budget(limits);
        ReadDirectory(directory, string.Empty);
        ThemePackArchive.ValidateFiles(files, limits);
        return files;

        void ReadDirectory(string folder, string prefix)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                token.ThrowIfCancellationRequested();
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw ThemePackArchive.Invalid();
                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                string name = prefix + Path.GetFileName(path);
                paths.Add(name, isDirectory);
                if (isDirectory)
                {
                    ReadDirectory(path, name + "/");
                    continue;
                }

                using FileStream input = RegularProfileFile.OpenRead(path);
                long length = input.Length;
                ThemePackArchive.Admit(budget, limits, name, length);
                var content = new byte[(int)length];
                input.ReadExactly(content);
                RegularProfileFile.CountLocalDiskRead(length);
                if (input.ReadByte() != -1) throw ThemePackArchive.Invalid();
                files.Add(name, content);
            }
        }
    }

    internal static byte[] ReadAsset(string profile, Guid id, string name, int maximumBytes) =>
        ReadOptionalAsset(profile, id, name, maximumBytes) ?? throw ThemePackArchive.Invalid();

    internal static byte[]? ReadOptionalAsset(string profile, Guid id, string name, int maximumBytes)
    {
        new ThemePackArchive.EntryPaths().Add(name, directory: false);
        string directory = Path.Combine(Root(profile, create: false), id.ToString("N"));
        EnsureDirectory(directory, create: false);
        string[] parts = name.Split('/');
        for (int i = 0; i < parts.Length - 1; i++)
        {
            directory = Path.Combine(directory, parts[i]);
            EnsureDirectory(directory, create: false);
        }

        return RegularProfileFile.ReadBoundedBytes(Path.Combine(directory, parts[^1]), maximumBytes);
    }

    internal static void Retire(string profile, Guid id)
    {
        try { TryDelete(Path.Combine(Root(profile, create: false), id.ToString("N"))); }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Log.Warning("Could not retire a theme package directory."); }
    }

    private static void TryDelete(string directory)
    {
        try
        {
            EnsureDirectory(directory, create: false);
            Directory.Delete(directory, recursive: true);
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Log.Warning("Could not remove a theme package directory."); }
    }

    private static string Root(string profile, bool create)
    {
        string distribution = Path.Combine(profile, "distribution");
        EnsureDirectory(distribution, create);
        string themes = Path.Combine(distribution, "themes");
        EnsureDirectory(themes, create);
        return themes;
    }

    private static void EnsureDirectory(string path, bool create)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            if (!create) throw new DirectoryNotFoundException();
            Directory.CreateDirectory(path);
            attributes = File.GetAttributes(path);
        }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("The theme package store needs an ordinary directory.");
    }
}
