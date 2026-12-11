using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;

namespace MeowChan.Desktop.Theming;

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
                await AtomicFilePickerExport.WriteAsync(file, bytes, cancellationToken, writeStageForTests).ConfigureAwait(false);
            }
        }, CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    private static FilePickerFileType JsonFileType(string name) => new(name)
    {
        Patterns = ["*.json"],
        MimeTypes = ["application/json"],
        AppleUniformTypeIdentifiers = ["public.json"]
    };
}
