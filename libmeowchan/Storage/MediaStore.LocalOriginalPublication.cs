using System;
using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    // A name checked while collision handling ran is no longer evidence after the queue's
    // publication fence. Verify the opened object and keep that handle through manifest save.
    private sealed class LocalOriginalPublication(SafeFileHandle directory, FileStream input, string path,
        RegularProfileFileIdentity identity, string directoryIdentity, bool ownsStagedPath) : IDisposable
    {
        private string _path = path;
        private RegularProfileFileIdentity _identity = identity;
        private bool _ownsStagedPath = ownsStagedPath;

        internal static async Task<LocalOriginalPublication> OpenAsync(string path, string directoryIdentity,
            RegularProfileFileIdentity? flushed, FileDigest digest, bool reused, CancellationToken token)
        {
            string parent = Path.GetDirectoryName(path)!;
            SafeFileHandle? directory = null;
            FileStream? file = null;
            LocalOriginalPublication? publication = null;
            try
            {
                directory = ProfileDirectoryIdentity.OpenDirectory(parent);
                if (ProfileDirectoryIdentity.Capture(directory).RelocationToken != directoryIdentity || !IsPlainLocalFile(path, directory))
                    throw new LocalOriginalUnavailableException(targetChanged: true);
                file = RegularProfileFile.OpenReadRelative(directory, Path.GetFileName(path), allowRecall: false, forRename: !reused, pinName: true);
                if (RegularProfileFile.TryGetIdentity(file) is not { } found || found.Inode == 0 && found.InodeHigh == 0
                    || !reused && found != flushed)
                    throw new LocalOriginalUnavailableException(preserveTemporary: !reused, targetChanged: true);
#pragma warning disable CA2000 // The pinned publication owns both handles after construction.
                var pinned = new LocalOriginalPublication(directory, file, path, found, directoryIdentity, !reused);
#pragma warning restore CA2000
                publication = pinned;
                directory = null;
                file = null;
                await pinned.VerifyBytesAsync(digest, token).ConfigureAwait(false);
                publication = null;
                return pinned;
            }
            catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
            { throw new LocalOriginalUnavailableException(targetChanged: true); }
            finally
            {
                publication?.Dispose();
                file?.Dispose();
                directory?.Dispose();
            }
        }

        internal RegularProfileFileIdentity EnsureCurrent()
        {
            if (ReadCurrentIdentity() != _identity) throw new LocalOriginalUnavailableException(_ownsStagedPath, targetChanged: true);
            return _identity;
        }

        internal void RenameTo(string path)
        {
            EnsureCurrent();
            try
            {
                // Both forms are no-replace. Windows can rename the held file itself.
                // POSIX requires a source name, so final verification also checks where the held object ended up.
                bool moved = OperatingSystem.IsWindows()
                    ? LegacyMediaWindowsFile.RenameLocalOriginal(input.SafeFileHandle, Path.GetDirectoryName(path)!,
                        directoryIdentity, Path.GetFileName(path))
                    : PosixExclusiveRename.Move(directory, Path.GetFileName(_path), directory, Path.GetFileName(path)) == 0;
                if (!moved) throw new LocalOriginalUnavailableException(targetChanged: true);
            }
            catch (Exception error) when (error is not LocalOriginalUnavailableException
                && (IsMissingLocalEvidence(error) || error is EntryPointNotFoundException))
            { throw new LocalOriginalUnavailableException(targetChanged: true); }
            _path = path;
            _ownsStagedPath = false;
        }

        internal async Task VerifyPublicationAsync(FileDigest digest, bool reused, CancellationToken token)
        {
            if (reused)
            {
                EnsureCurrent();
                return;
            }
            // Rename changes ctime even when bytes are stable. Re-establish the version on the
            // same held object and remeasure its bytes before any manifest can name the output.
            RegularProfileFileIdentity current = ReadCurrentIdentity();
            if (!NamesSameLocalFile(_identity, current)) throw new LocalOriginalUnavailableException(targetChanged: true);
            _identity = current;
            // Windows retains an exclusive write/delete share fence across its handle rename.
            if (!OperatingSystem.IsWindows()) await VerifyBytesAsync(digest, token).ConfigureAwait(false);
        }

        private async Task VerifyBytesAsync(FileDigest digest, CancellationToken token)
        {
            try
            {
                EnsureCurrent();
                input.Position = 0;
                byte[] sha = await HashLocalPublicationAsync(input, token).ConfigureAwait(false);
                if (_identity.Size != digest.Length || !Convert.ToHexString(sha).Equals(digest.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new LocalOriginalUnavailableException(_ownsStagedPath, targetChanged: true);
                EnsureCurrent();
            }
            catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
            { throw new LocalOriginalUnavailableException(_ownsStagedPath, targetChanged: true); }
        }

        private static async Task<byte[]> HashLocalPublicationAsync(FileStream input, CancellationToken token)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            SourceCounters counters = TransferMeter.For(TransferMeter.LocalKey);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(MediaBufferSize);
            try
            {
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, MediaBufferSize), token).ConfigureAwait(false)) != 0)
                {
                    Interlocked.Add(ref counters.DiskRead, read);
                    hash.AppendData(buffer, 0, read);
                }
                return hash.GetHashAndReset();
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }

        private RegularProfileFileIdentity ReadCurrentIdentity()
        {
            try
            {
                if (ProfileDirectoryIdentity.Capture(directory).RelocationToken != directoryIdentity
                    || !IsPlainLocalFile(_path, directory) || !RegularProfileFile.HasSingleLink(input.SafeFileHandle)
                    || RegularProfileFile.TryGetIdentity(input) is not { } opened
                    || RegularProfileFile.TryGetIdentity(_path) != opened)
                    throw new LocalOriginalUnavailableException(_ownsStagedPath, targetChanged: true);
                return opened;
            }
            catch (Exception error) when (error is not LocalOriginalUnavailableException && IsMissingLocalEvidence(error))
            { throw new LocalOriginalUnavailableException(_ownsStagedPath, targetChanged: true); }
        }

        public void Dispose()
        {
            input.Dispose();
            directory.Dispose();
        }
    }
}
