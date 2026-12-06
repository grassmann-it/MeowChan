using MeowChan.Downloader;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Desktop;

internal static class ArchiveCleanupPosixStage
{
    private const string Entry = ArchiveCleanupJournal.StageEntryName;

    internal static RegularProfileFileIdentity? Observe(string directory, ArchiveCleanupJournal journal)
    {
        if (journal.StageName is not { } name) return null;
        ProfileDirectoryIdentity identity = ProfileDirectoryIdentity.Capture(directory);
        using SafeFileHandle parent = identity.OpenMatchingDirectory(directory);
        if (!journal.MatchesDirectory(identity, DownloadVolumeIdentity.Read(directory, requireExistingDirectory: true)))
            throw new InvalidDataException("The media directory changed since cleanup began.");
        using SafeFileHandle? stage = LegacyMediaPosixFile.TryOpenPrivateChild(parent, name);
        if (stage == null) return null;
        string path = Path.Combine(directory, name);
        ProfileDirectoryIdentity physicalStage = ProfileDirectoryIdentity.Capture(stage);
        physicalStage.EnsureMatches(path);
        string[] entries = Directory.GetFileSystemEntries(path);
        physicalStage.EnsureMatches(path);
        if (entries.Length == 0) return null;
        if (entries.Length != 1 || Path.GetFileName(entries[0]) != Entry)
            throw new InvalidDataException("The cleanup stage contains unrecognized entries.");
        using FileStream moved = RegularProfileFile.OpenReadRelative(stage, Entry);
        if (RegularProfileFile.TryGetIdentity(moved) is not { } staged
            || !MatchesAfterRename(journal.PendingFile.Identity!.Value, staged) || !LegacyMediaPosixFile.HasSingleLink(moved.SafeFileHandle))
            throw new InvalidDataException("A staged media file does not match the recorded cleanup step.");
        return staged;
    }

    // POSIX rename can change ctime. Only the recorded in-flight file can use this
    // comparison and its bytes are always verified again before a resumed deletion.
    private static bool MatchesAfterRename(RegularProfileFileIdentity before, RegularProfileFileIdentity after) =>
        before == (after with { ChangedSeconds = before.ChangedSeconds, ChangedNanoseconds = before.ChangedNanoseconds });

    internal static SafeFileHandle Move(SafeFileHandle parent, string name, ArchiveCleanupFile file, FileStream held,
        RegularProfileFileIdentity identity, bool alreadyStaged, Action? beforeMove, out RegularProfileFileIdentity staged)
    {
        ProfileDirectoryIdentity.FlushPosixDirectory(parent);
        SafeFileHandle stage = LegacyMediaPosixFile.TryOpenPrivateChild(parent, name)
            ?? LegacyMediaPosixFile.CreatePrivateChild(parent, name);
        try
        {
            ProfileDirectoryIdentity.FlushPosixDirectory(stage);
            string original = Path.GetFileName(file.Path);
            if (!alreadyStaged)
            {
                ProfileDirectoryIdentity.FlushPosixDirectory(parent);
                beforeMove?.Invoke();
                int error = PosixExclusiveRename.Move(parent, original, stage, Entry);
                if (error != 0) throw new IOException($"The owned media could not be staged (native error {error}).");
            }

            try
            {
                using FileStream moved = RegularProfileFile.OpenReadRelative(stage, Entry);
                if (RegularProfileFile.TryGetIdentity(moved) is not { } actual
                    || !MatchesAfterRename(identity, actual) || RegularProfileFile.TryGetIdentity(held) != actual
                    || !LegacyMediaPosixFile.HasSingleLink(held.SafeFileHandle))
                    throw new InvalidDataException("Owned media changed at the deletion boundary.");
                staged = actual;
            }
            catch (Exception error) when (!alreadyStaged && error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // Return the entry we moved without replacing anything at its old name.
                if (PosixExclusiveRename.Move(stage, Entry, parent, original) != 0)
                    throw new IOException("A displaced media entry was retained in the private cleanup stage.", error);
                RemoveEmpty(parent, stage, name);
                throw;
            }

            // Persist the move before releasing the commit fence. The journal owns the entry until unlink.
            ProfileDirectoryIdentity.FlushPosixDirectory(stage);
            ProfileDirectoryIdentity.FlushPosixDirectory(parent);
            return stage;
        }
        catch
        {
            stage.Dispose();
            throw;
        }
    }

    internal static async Task VerifyAsync(FileStream held, RegularProfileFileIdentity staged, string sha256,
        CancellationToken token)
    {
        held.Position = 0;
        byte[] digest = await ArchiveCleanupExecutionFiles.HashCleanupFileAsync(held, token).ConfigureAwait(false);
        if (!string.Equals(Convert.ToHexString(digest), sha256, StringComparison.OrdinalIgnoreCase)
            || RegularProfileFile.TryGetIdentity(held) != staged)
            throw new InvalidDataException("Owned media bytes changed at the deletion boundary.");
    }

    internal static void Delete(SafeFileHandle parent, SafeFileHandle stage, string name, FileStream held,
        RegularProfileFileIdentity staged, Action? afterUnlinkForTests, ref bool removed)
    {
        RequireCurrentStage(parent, stage, name);
        using FileStream current = RegularProfileFile.OpenReadRelative(stage, Entry);
        if (RegularProfileFile.TryGetIdentity(current) != staged || RegularProfileFile.TryGetIdentity(held) != staged
            || !LegacyMediaPosixFile.HasSingleLink(held.SafeFileHandle))
            throw new InvalidDataException("The staged media changed before removal.");
        Unlink(stage, Entry, 0);
        removed = true;
        afterUnlinkForTests?.Invoke();
        RemoveEmpty(parent, stage, name);
    }

    internal static void Finish(SafeFileHandle parent, string? stageName)
    {
        if (stageName != null)
        {
            using SafeFileHandle? stage = LegacyMediaPosixFile.TryOpenPrivateChild(parent, stageName);
            if (stage != null)
            {
                RemoveEmpty(parent, stage, stageName);
                return;
            }
        }
        ProfileDirectoryIdentity.FlushPosixDirectory(parent);
    }

    private static void RemoveEmpty(SafeFileHandle parent, SafeFileHandle stage, string name)
    {
        ProfileDirectoryIdentity.FlushPosixDirectory(stage);
        RequireCurrentStage(parent, stage, name);
        Unlink(parent, name, OperatingSystem.IsMacOS() ? 0x80 : 0x200 /* AT_REMOVEDIR */);
        ProfileDirectoryIdentity.FlushPosixDirectory(parent);
    }

    private static void RequireCurrentStage(SafeFileHandle parent, SafeFileHandle stage, string name)
    {
        using SafeFileHandle? current = LegacyMediaPosixFile.TryOpenPrivateChild(parent, name);
        if (current == null || !ProfileDirectoryIdentity.Capture(stage).SameDirectory(ProfileDirectoryIdentity.Capture(current)))
            throw new InvalidDataException("The private cleanup stage changed.");
    }

    private static void Unlink(SafeFileHandle directory, string name, int flags)
    {
        if (UnixUnlinkAt(directory, name, flags) != 0)
            throw new IOException($"The cleanup entry could not be removed (native error {Marshal.GetLastPInvokeError()}).");
    }

    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnixUnlinkAt(SafeFileHandle directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
}
