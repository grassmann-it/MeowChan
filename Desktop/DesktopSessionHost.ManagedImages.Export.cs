using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using MeowChan.Lifecycle;
using MeowChan.Persistence;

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
                await original.CopyToAsync(output, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
                directory.EnsureMatches(parent);
                if (RegularProfileFile.TryGetIdentity(output) is not { } identity || identity.Size != original.Length
                    || RegularProfileFile.TryGetIdentity(stage) != identity)
                    throw new InvalidDataException("The export staging file changed.");
                token.ThrowIfCancellationRequested();
                if (OperatingSystem.IsWindows()) File.Move(stage, path, overwrite: false);
                // File.Move's Unix existence check does not reserve the destination. Link fails atomically if occupied.
                else if (LinkManagedImageNoOverwrite(stage, path) != 0)
                    throw new IOException("The original could not be published without replacing an existing entry.");
                directory.EnsureMatches(parent);
                if (RegularProfileFile.TryGetIdentity(output) is not { } published || RegularProfileFile.TryGetIdentity(path) != published)
                    throw new InvalidDataException("The published export file changed.");
                return true;
            }
            finally
            {
                // `link` changes ctime. Check the still-open object after publication before removing the staging name.
                if (directory.Matches(parent) && RegularProfileFile.TryGetIdentity(output) is { } owned
                    && RegularProfileFile.TryGetIdentity(stage) == owned)
                {
                    try { File.Delete(stage); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        });

    [DllImport("System.Native", EntryPoint = "SystemNative_Link", SetLastError = true)]
    private static extern int LinkManagedImageNoOverwrite([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination);
}
