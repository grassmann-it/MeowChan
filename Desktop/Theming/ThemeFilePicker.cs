using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Desktop.Theming;

internal sealed class ThemeExportUnsafeTargetException : IOException { }

internal static class ThemeFilePicker
{
    internal static async Task<ThemeFileData?> ImportAsync(IStorageProvider provider, string title, string filterName,
        CancellationToken cancellationToken = default, int foreignLimitKiB = Config.ForeignThemeFileKiBDefault,
        ThemeSchemeSelector? selectScheme = null, int gtkCssLimitKiB = GtkCssColorExtractor.DefaultKiB, ThemePackageLimits? themeLimits = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!provider.CanOpen) throw new NotSupportedException();
        IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(filterName) { Patterns = ["*.json", "*.jsonc", "*.colors", "*.yaml", "*.yml", "*.css", "*.meowpack"] }]
        });
        if (files.Count == 0) return null;

        // The returned items authorize stream access. A portal item may have no local path.
        return await Task.Run(async () =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (files.Count != 1) throw new ThemeFileException(ThemeFileError.Invalid);
                IStorageFile file = files[0];
                await using Stream stream = await file.OpenReadAsync().ConfigureAwait(false);
                ThemePackageLimits limits = themeLimits ?? ThemePackageLimits.Default;
                if (!ThemePackArchive.IsPack(file.Name))
                    return await ThemeFile.ReadAsync(stream, file.Name, cancellationToken, foreignLimitKiB, selectScheme, gtkCssLimitKiB, limits.ManifestKiB, limits.TokenEntries).ConfigureAwait(false);
                ThemePack pack = await ThemePackArchive.ReadAsync(stream, file.Name, limits, cancellationToken).ConfigureAwait(false);
                return pack.Theme with { Pack = pack };
            }
            finally
            {
                Exception? failure = null;
                foreach (IStorageFile file in files)
                    try { file.Dispose(); } catch (Exception error) { failure ??= error; }
                if (failure != null) throw failure;
            }
        }, CancellationToken.None).ConfigureAwait(false);
    }

    internal static Task<bool> ExportAsync(IStorageProvider provider, UserTheme theme, string title, string filterName,
        CancellationToken cancellationToken = default,
        Func<Stream, ReadOnlyMemory<byte>, CancellationToken, Task>? writeStageForTests = null) =>
        ExportBytesAsync(provider, ThemeFile.Serialize(theme), title, JsonFileType(filterName),
            theme.Document != null ? "theme.meowtheme.json" : "meowchan.theme.json", "json", cancellationToken, writeStageForTests);

    internal static async Task<bool> ExportPackAsync(IStorageProvider provider, UserTheme theme, string profile,
        string title, string license, ThemePackageLimits limits, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!provider.CanSave) throw new NotSupportedException();
        byte[] bytes = await Task.Run(() =>
        {
            ThemeTokenDocument document = theme.Document ?? ThemeTokenDocument.FromV1(new ThemeFileData(theme.Name, theme.BaseTheme, theme.Overrides));
            document = document with { Meta = document.Meta with { License = license } };
            IReadOnlyDictionary<string, byte[]>? files = theme.PackageId is { } id
                ? ThemePackStore.Read(profile, id, limits, token) : null;
            // Older settings exports can still contain references to files from the original profile.
            if (files == null) document = UserThemeLibrary.PortableDocument(document);
            return ThemePackArchive.Serialize(document, files, limits, token);
        }, token);
        return await ExportBytesAsync(provider, bytes, title, new FilePickerFileType(title) { Patterns = ["*.meowpack"] },
            "theme.meowpack", "meowpack", token);
    }

    private static async Task<bool> ExportBytesAsync(IStorageProvider provider, byte[] bytes, string title, FilePickerFileType fileType,
        string name, string extension, CancellationToken cancellationToken,
        Func<Stream, ReadOnlyMemory<byte>, CancellationToken, Task>? writeStageForTests = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!provider.CanSave) throw new NotSupportedException();
        IStorageFile? file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = name,
            DefaultExtension = extension,
            ShowOverwritePrompt = true,
            FileTypeChoices = [fileType]
        });
        if (file == null) return false;

        await Task.Run(async () =>
        {
            using (file)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (extension == "meowpack" && !ThemePackArchive.IsPack(file.Name))
                    throw ThemePackArchive.Invalid();
                if (file.TryGetLocalPath() is { } path && Path.IsPathFullyQualified(path))
                    await WriteLocalAsync(file, Path.GetFullPath(path), bytes, writeStageForTests ?? WriteAndFlushAsync,
                        cancellationToken).ConfigureAwait(false);
                else
                    await WriteVacantResultAsync(file, bytes, cancellationToken).ConfigureAwait(false);
            }
        }, CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    private static async Task WriteLocalAsync(IStorageFile file, string path, ReadOnlyMemory<byte> bytes,
        Func<Stream, ReadOnlyMemory<byte>, CancellationToken, Task> writeStage, CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(path) ?? throw new ThemeExportUnsafeTargetException();
        RegularProfileFileIdentity? destination = ReadDestinationIdentity(path);
        string stagingPath = Path.Combine(directory, ".meowchan-theme-" + Guid.NewGuid().ToString("N") + ".pending");
        bool stagingOwned = false;
        try
        {
            await using (FileStream? stage = OpenLocalStage(stagingPath, IsLinuxDocumentPortalPath(path)))
            {
                if (stage == null)
                {
                    // A document portal can grant access to only the selected file. Use that grant for a blank target.
                    if (destination is { Size: > 0 }) throw new ThemeExportUnsafeTargetException();
                    await WriteVacantResultAsync(file, bytes, cancellationToken).ConfigureAwait(false);
                    return;
                }
                stagingOwned = true;
                await writeStage(stage, bytes, cancellationToken).ConfigureAwait(false);
                if (!OperatingSystem.IsWindows() && destination.HasValue)
                {
                    // Copy plain permission bits. A fresh export does not inherit set-id bits.
                    UnixFileMode mode = File.GetUnixFileMode(path) & (UnixFileMode)0x1FF;
                    File.SetUnixFileMode(stage.SafeFileHandle, mode);
                }
                stage.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (ReadDestinationIdentity(path) != destination) throw new ThemeExportUnsafeTargetException();
            // Same-directory publication replaces the prior file only after the stage is complete and closed.
            File.Move(stagingPath, path, overwrite: destination.HasValue);
            stagingOwned = false;
        }
        finally
        {
            if (stagingOwned)
            {
                try { File.Delete(stagingPath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static RegularProfileFileIdentity? ReadDestinationIdentity(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0)
            throw new ThemeExportUnsafeTargetException();
        return RegularProfileFile.TryGetIdentity(path) ?? throw new ThemeExportUnsafeTargetException();
    }

    private static FileStream? OpenLocalStage(string path, bool portal)
    {
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try { return new FileStream(path, options); }
        catch (Exception error) when (portal && error is (IOException or UnauthorizedAccessException)) { return null; }
    }

    private static bool IsLinuxDocumentPortalPath(string path) => OperatingSystem.IsLinux()
        && Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime
        && Path.IsPathFullyQualified(runtime)
        && path.StartsWith(Path.Combine(runtime, "doc") + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static async Task WriteVacantResultAsync(IStorageFile file, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        // The provider exposes no atomic replacement. Verify the selected item has no bytes before opening its writer.
        await using (Stream? reader = await OpenDestinationProbeAsync(file).ConfigureAwait(false))
        {
            if (reader != null)
            {
                var firstByte = new byte[1];
                int probed = await reader.ReadAsync(firstByte, cancellationToken).ConfigureAwait(false);
                if (probed > 0 && reader is FileStream)
                    Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, probed);
                if (probed != 0)
                    throw new ThemeExportUnsafeTargetException();
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await using Stream output = await file.OpenWriteAsync().ConfigureAwait(false);
        if (output.CanSeek && (output.Length != 0 || output.Position != 0))
            throw new ThemeExportUnsafeTargetException();
        // Finish a started provider write even if the dialog closes.
        await WriteAndFlushAsync(output, bytes, CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task<Stream?> OpenDestinationProbeAsync(IStorageFile file)
    {
        try { return await file.OpenReadAsync().ConfigureAwait(false); }
        catch (FileNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { throw new ThemeExportUnsafeTargetException(); }
    }

    private static async Task WriteAndFlushAsync(Stream stream, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static FilePickerFileType JsonFileType(string name) => new(name)
    {
        Patterns = ["*.json"],
        MimeTypes = ["application/json"],
        AppleUniformTypeIdentifiers = ["public.json"]
    };
}
