using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using MeowChan.Gallery;
using MeowChan.Lifecycle;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    internal Task ExportManagedImageAsync(ManagedMediaEntry entry, IStorageFile destination, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return ExportManagedImagePathAsync(entry, LocalPath(destination), token);
    }

    internal Task ExportManagedImagePathAsync(ManagedMediaEntry entry, string destination, CancellationToken token) =>
        RunManagedImageCommandAsync(nameof(ExportManagedImageAsync), entry, async _ =>
        {
            string path = Path.GetFullPath(destination);
            string parent = Path.GetDirectoryName(path) ?? throw new InvalidDataException("Choose a local destination file.");
            ProfileDirectoryIdentity directory = ProfileDirectoryIdentity.Capture(parent);
            if (Path.Exists(path)) throw new IOException("Choose a new file to export the original image.");

            await using Stream original = await ManagedImages.OpenOriginalAsync(entry.Id, entry.Revision, token).ConfigureAwait(false);
            directory.EnsureMatches(parent);
            string stage = Path.Combine(parent, ".meowchan-image-" + Guid.NewGuid().ToString("N") + ".pending");
            FileStreamOptions options = new()
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read | FileShare.Delete,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using FileStream output = new(stage, options);
            try
            {
                using (GalleryDiskReadStream? metered = GalleryDiskReadStream.TryWrapFile(original))
                    await (metered ?? original).CopyToAsync(output, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
                directory.EnsureMatches(parent);
                if (RegularProfileFile.TryGetIdentity(output) is not { } identity || identity.Size != original.Length
                    || RegularProfileFile.TryGetIdentity(stage) != identity)
                    throw new InvalidDataException("The export staging file changed.");
                token.ThrowIfCancellationRequested();
                if (OperatingSystem.IsWindows()) File.Move(stage, path, overwrite: false);
                else
                {
                    using SafeFileHandle pinned = directory.OpenMatchingDirectory(parent);
                    PublishManagedImageNoOverwrite(pinned, Path.GetFileName(stage), Path.GetFileName(path));
                }
                directory.EnsureMatches(parent);
                if (RegularProfileFile.TryGetIdentity(output) is not { } published || RegularProfileFile.TryGetIdentity(path) != published)
                    throw new InvalidDataException("The published export file changed.");
                return true;
            }
            finally
            {
                // A failed publish or the hardlink path may leave the staging name behind.
                if (directory.Matches(parent) && RegularProfileFile.TryGetIdentity(output) is { } owned
                    && RegularProfileFile.TryGetIdentity(stage) == owned)
                {
                    try { File.Delete(stage); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        });

    internal static void PublishManagedImageNoOverwrite(SafeFileHandle directory, string stageName, string destinationName)
    {
        int error = PosixExclusiveRename.Move(directory, stageName, directory, destinationName);
        if (error == 0) return;

        // A filesystem can support hardlinks without supporting exclusive rename.
        bool unsupported = OperatingSystem.IsMacOS()
            ? error is 45 or 78 or 102 // ENOTSUP, ENOSYS, EOPNOTSUPP
            : error is 22 or 38 or 95; // EINVAL for unsupported flags, ENOSYS, EOPNOTSUPP
        if (unsupported && LinkManagedImageNoOverwrite(directory, stageName, directory, destinationName, 0) == 0) return;

        throw new IOException("The original could not be published without replacing an existing entry.");
    }

    [DllImport("libc", EntryPoint = "linkat", SetLastError = true)]
    private static extern int LinkManagedImageNoOverwrite(SafeFileHandle sourceDirectory,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string source, SafeFileHandle destinationDirectory,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, int flags);
}
