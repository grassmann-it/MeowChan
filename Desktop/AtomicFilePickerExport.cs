using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

internal sealed class UnsafeFilePickerExportTargetException : IOException { }

internal static class AtomicFilePickerExport
{
    internal static Task WriteAsync(IStorageFile file, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken,
        Func<Stream, ReadOnlyMemory<byte>, CancellationToken, Task>? writeStageForTests = null) =>
        file.TryGetLocalPath() is { } path && Path.IsPathFullyQualified(path)
            ? WriteLocalAsync(file, Path.GetFullPath(path), bytes, writeStageForTests ?? WriteAndFlushAsync, cancellationToken)
            : WriteVacantResultAsync(file, bytes, cancellationToken);

    private static async Task WriteLocalAsync(IStorageFile file, string path, ReadOnlyMemory<byte> bytes,
        Func<Stream, ReadOnlyMemory<byte>, CancellationToken, Task> writeStage, CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(path) ?? throw new UnsafeFilePickerExportTargetException();
        RegularProfileFileIdentity? destination = ReadDestinationIdentity(path);
        string stagingPath = Path.Combine(directory, ".meowchan-export-" + Guid.NewGuid().ToString("N") + ".pending");
        bool stagingOwned = false;
        try
        {
            await using (FileStream? stage = OpenLocalStage(stagingPath, IsLinuxDocumentPortalPath(path)))
            {
                if (stage == null)
                {
                    // A document portal can grant access to only the selected file. Use that grant for a blank target.
                    if (destination is { Size: > 0 }) throw new UnsafeFilePickerExportTargetException();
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
            if (ReadDestinationIdentity(path) != destination) throw new UnsafeFilePickerExportTargetException();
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
            throw new UnsafeFilePickerExportTargetException();
        return RegularProfileFile.TryGetIdentity(path) ?? throw new UnsafeFilePickerExportTargetException();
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
                    throw new UnsafeFilePickerExportTargetException();
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await using Stream output = await file.OpenWriteAsync().ConfigureAwait(false);
        if (output.CanSeek && (output.Length != 0 || output.Position != 0))
            throw new UnsafeFilePickerExportTargetException();
        // Finish a started provider write even if the dialog closes.
        await WriteAndFlushAsync(output, bytes, CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task<Stream?> OpenDestinationProbeAsync(IStorageFile file)
    {
        try { return await file.OpenReadAsync().ConfigureAwait(false); }
        catch (FileNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { throw new UnsafeFilePickerExportTargetException(); }
    }

    private static async Task WriteAndFlushAsync(Stream stream, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
