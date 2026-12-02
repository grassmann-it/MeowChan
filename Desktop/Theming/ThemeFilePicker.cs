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
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!provider.CanOpen) throw new NotSupportedException();
        IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [JsonFileType(filterName)]
        });
        if (files.Count == 0) return null;

        // The returned items authorize stream access. A portal item may have no local path.
        return await Task.Run(async () =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (files.Count != 1) throw new ThemeFileException(ThemeFileError.Invalid);
                await using Stream stream = await files[0].OpenReadAsync().ConfigureAwait(false);
                return await ThemeFile.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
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

    internal static async Task<bool> ExportAsync(IStorageProvider provider, UserTheme theme, string title, string filterName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!provider.CanSave) throw new NotSupportedException();
        byte[] bytes = ThemeFile.Serialize(theme);
        IStorageFile? file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = "meowchan.theme.json",
            DefaultExtension = "json",
            ShowOverwritePrompt = true,
            FileTypeChoices = [JsonFileType(filterName)]
        });
        if (file == null) return false;

        await Task.Run(async () =>
        {
            using (file)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await using Stream stream = await file.OpenWriteAsync().ConfigureAwait(false);
                if (stream.CanSeek)
                {
                    stream.Position = 0;
                    stream.SetLength(0);
                }
                // Once the provider opens the destination, finish the write even if the dialog closes.
                await stream.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false);
                await stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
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
