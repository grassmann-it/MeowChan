using MeowChan.Downloader;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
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

    internal static void Delete(SafeFileHandle parent, string name, ArchiveCleanupFile file, FileStream held,
        RegularProfileFileIdentity identity, bool alreadyStaged, Action? beforeMove, Action? afterMoveForTests,
        Action? checkAuthority, Action? afterUnlinkForTests, ref bool removed)
    {
        ProfileDirectoryIdentity.FlushPosixDirectory(parent);
        using SafeFileHandle stage = LegacyMediaPosixFile.TryOpenPrivateChild(parent, name)
            ?? LegacyMediaPosixFile.CreatePrivateChild(parent, name);
        ProfileDirectoryIdentity.FlushPosixDirectory(stage);
        string original = Path.GetFileName(file.Path);
        if (!alreadyStaged)
        {
            ProfileDirectoryIdentity.FlushPosixDirectory(parent);
            beforeMove?.Invoke();
            int error = PosixExclusiveRename.Move(parent, original, stage, Entry);
            if (error != 0) throw new IOException($"The owned media could not be staged (native error {error}).");
        }

        RegularProfileFileIdentity staged;
        try
        {
            using FileStream moved = RegularProfileFile.OpenReadRelative(stage, Entry);
            if (RegularProfileFile.TryGetIdentity(moved) is not { } actual
                || !MatchesAfterRename(identity, actual) || RegularProfileFile.TryGetIdentity(held) != actual
                || !LegacyMediaPosixFile.HasSingleLink(held.SafeFileHandle))
                throw new InvalidDataException("Owned media changed at the deletion boundary.");
            held.Position = 0;
            // The destructive commit fence completes the current file even if the batch is canceled.
            byte[] digest = ArchiveCleanupExecutionFiles.HashCleanupFileAsync(held, CancellationToken.None, synchronousRead: true)
                .GetAwaiter().GetResult();
            if (!string.Equals(Convert.ToHexString(digest), file.Sha256, StringComparison.OrdinalIgnoreCase)
                || RegularProfileFile.TryGetIdentity(held) != actual)
                throw new InvalidDataException("Owned media bytes changed at the deletion boundary.");
            staged = actual;
        }
        catch (Exception error) when (!alreadyStaged && error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Return the entry we moved without replacing anything that has since appeared at its old name.
            if (PosixExclusiveRename.Move(stage, Entry, parent, original) != 0)
                throw new IOException("A displaced media entry was retained in the private cleanup stage.", error);
            RemoveEmpty(parent, stage, name);
            throw;
        }

        // Make the move durable first. If either flush fails, the journal still names the
        // private stage and the actual file is intact for a retry.
        ProfileDirectoryIdentity.FlushPosixDirectory(stage);
        ProfileDirectoryIdentity.FlushPosixDirectory(parent);
        afterMoveForTests?.Invoke();
        checkAuthority?.Invoke();
        using FileStream current = RegularProfileFile.OpenReadRelative(stage, Entry);
        if (RegularProfileFile.TryGetIdentity(current) != staged || RegularProfileFile.TryGetIdentity(held) != staged)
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
        using SafeFileHandle? current = LegacyMediaPosixFile.TryOpenPrivateChild(parent, name);
        if (current == null || !ProfileDirectoryIdentity.Capture(stage).SameDirectory(ProfileDirectoryIdentity.Capture(current)))
            throw new InvalidDataException("The private cleanup stage changed.");
        Unlink(parent, name, OperatingSystem.IsMacOS() ? 0x80 : 0x200 /* AT_REMOVEDIR */);
        ProfileDirectoryIdentity.FlushPosixDirectory(parent);
    }

    private static void Unlink(SafeFileHandle directory, string name, int flags)
    {
        if (UnixUnlinkAt(directory, name, flags) != 0)
            throw new IOException($"The cleanup entry could not be removed (native error {Marshal.GetLastPInvokeError()}).");
    }

    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnixUnlinkAt(SafeFileHandle directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
}
