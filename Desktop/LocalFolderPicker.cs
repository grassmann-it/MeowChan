using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;

namespace MeowChan.Desktop;

public enum LocalFolderPickStatus { Selected, Cancelled, Unavailable, NonLocal, Failed }
public sealed record LocalFolderPickResult(LocalFolderPickStatus Status, string? Path = null, string? Error = null);

/// <summary>The settings draft owns the result; storage objects never escape this boundary.</summary>
public static class LocalFolderPicker
{
    public static async Task<LocalFolderPickResult> PickAsync(IStorageProvider? provider, string title, string? startPath = null)
    {
        try
        {
            if (provider?.CanPickFolder != true)
                return new(LocalFolderPickStatus.Unavailable);
            using IStorageFolder? start = await ResolveStartFolderAsync(provider, startPath);
            IReadOnlyList<IStorageFolder> folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title, AllowMultiple = false, SuggestedStartLocation = start
            });
            try
            {
                if (folders.Count == 0) return new(LocalFolderPickStatus.Cancelled);
                string? path = folders[0].TryGetLocalPath();
                return string.IsNullOrWhiteSpace(path)
                    ? new(LocalFolderPickStatus.NonLocal)
                    : new(LocalFolderPickStatus.Selected, path);
            }
            finally
            {
                // Dispose every result even if a provider ignores AllowMultiple or one disposal fails.
                Exception? failure = null;
                foreach (IStorageFolder folder in folders)
                    try { folder.Dispose(); } catch (Exception error) { failure ??= error; }
                if (failure != null) throw failure;
            }
        }
        catch (Exception error) { return new(LocalFolderPickStatus.Failed, Error: error.Message); }
    }
    private static async Task<IStorageFolder?> ResolveStartFolderAsync(IStorageProvider provider, string? path)
    {
        if (path == null || !Path.IsPathFullyQualified(path)) return null;
        try
        {
            string? existing = await Task.Run(() =>
            {
                string? candidate = Path.TrimEndingDirectorySeparator(path);
                while (candidate != null && !Directory.Exists(candidate))
                    candidate = Path.GetDirectoryName(candidate);
                return candidate;
            });
            return existing == null ? null : await provider.TryGetFolderFromPathAsync(existing);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

}
