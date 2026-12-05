using System.Buffers.Binary;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

/// <summary>P-041: which file identities a session memo of verified previews may rely on.</summary>
public sealed class PreviewFileIdentityTests
{
    [Fact]
    public void OnlyAHandleIdentityWithARealFileIdIsStableOnWindows()
    {
        RegularProfileFileIdentity handle = RegularProfileFile.WindowsHandleIdentity(0x1234, 42, 0, 6, 100, 200);
        RegularProfileFileIdentity refs = RegularProfileFile.WindowsHandleIdentity(0x1234, 0, 7, 6, 100, 200);
        Assert.True(RegularProfileFile.IsStableWindowsHandleIdentity(handle));
        Assert.True(RegularProfileFile.IsStableWindowsHandleIdentity(refs)); // ReFS: the id lives in the high half

        // The path fallback has neither volume nor file id; an unknown id (FILE_INVALID_FILE_ID) and a missing volume are refused.
        Assert.False(RegularProfileFile.IsStableWindowsHandleIdentity(RegularProfileFile.WindowsPathIdentity(6, 100, 200)));
        Assert.False(RegularProfileFile.IsStableWindowsHandleIdentity(
            RegularProfileFile.WindowsHandleIdentity(0x1234, ulong.MaxValue, ulong.MaxValue, 6, 100, 200)));
        Assert.False(RegularProfileFile.IsStableWindowsHandleIdentity(RegularProfileFile.WindowsHandleIdentity(0, 42, 0, 6, 100, 200)));
    }

    [Fact]
    public void AHandleThatAllowsWritersOrAnotherPlatformYieldsNoStableIdentity()
    {
        string path = Path.Combine(Path.GetTempPath(), "meowchan-p041-" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        try
        {
            using FileStream read = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Assert.Null(RegularProfileFile.TryGetStableWindowsHandleIdentity(read, deniesWriters: false));
            if (!OperatingSystem.IsWindows())
                Assert.Null(RegularProfileFile.TryGetStableWindowsHandleIdentity(read, deniesWriters: true));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OnWindowsAStableIdentityChangesWithTheFileIdOrTheJournalRecord()
    {
        if (!OperatingSystem.IsWindows()) return;
        string path = Path.Combine(Path.GetTempPath(), "meowchan-p041-" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        try
        {
            (RegularProfileFileIdentity Identity, long ChangeSequence)? first;
            using (FileStream read = RegularProfileFile.OpenRead(path))
                first = RegularProfileFile.TryGetStableWindowsHandleIdentity(read, deniesWriters: true);
            if (first == null) return; // no change journal on this volume: the memo is not used, every read is hashed
            DateTime stamp = File.GetLastWriteTimeUtc(path);

            // Same length, time restored: the journal record moves on.
            File.WriteAllBytes(path, new byte[] { 9, 9, 9 });
            File.SetLastWriteTimeUtc(path, stamp);
            using (FileStream read = RegularProfileFile.OpenRead(path))
                Assert.NotEqual(first, RegularProfileFile.TryGetStableWindowsHandleIdentity(read, deniesWriters: true));

            // Replaced by rename-over: another file id.
            string other = path + ".other";
            File.WriteAllBytes(other, new byte[] { 1, 2, 3 });
            File.SetLastWriteTimeUtc(other, stamp);
            File.Move(other, path, overwrite: true);
            using (FileStream read = RegularProfileFile.OpenRead(path))
            {
                var replaced = RegularProfileFile.TryGetStableWindowsHandleIdentity(read, deniesWriters: true);
                Assert.NotEqual(first.Value.Identity, replaced?.Identity);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TheMemoNeedsTheSameJournalRecordAsWellAsTheSameIdentity()
    {
        VerifiedFileMemo memo = new();
        RegularProfileFileIdentity identity = RegularProfileFile.WindowsHandleIdentity(0x1234, 42, 0, 6, 100, 200);
        memo.Remember("a", identity, "AB", changeSequence: 10);
        Assert.True(memo.IsVerified("a", identity, "ab", changeSequence: 10));
        Assert.False(memo.IsVerified("a", identity, "ab", changeSequence: 11));
        Assert.False(memo.IsVerified("a", identity, "ab"));
        Assert.False(memo.IsVerified("a", null, "ab", changeSequence: 10));
    }

    [Fact]
    public void UsnRecordParserSupportsNtfsV2RefsV3AndRejectsInvalidBuffers()
    {
        Assert.Equal(4, RegularProfileFile.ReadFileUsnDataQuery.Length);
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(RegularProfileFile.ReadFileUsnDataQuery.AsSpan(0, 2)));
        Assert.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(RegularProfileFile.ReadFileUsnDataQuery.AsSpan(2, 2)));

        byte[] v2 = new byte[60];
        BinaryPrimitives.WriteUInt16LittleEndian(v2.AsSpan(4, 2), 2);
        BinaryPrimitives.WriteInt64LittleEndian(v2.AsSpan(24, 8), 0x0102030405060708L);
        Assert.Equal(0x0102030405060708L, RegularProfileFile.ParseWindowsUsnRecordSequence(v2));

        byte[] v3 = new byte[76];
        BinaryPrimitives.WriteUInt16LittleEndian(v3.AsSpan(4, 2), 3);
        BinaryPrimitives.WriteInt64LittleEndian(v3.AsSpan(40, 8), 0x1122334455667788L);
        Assert.Equal(0x1122334455667788L, RegularProfileFile.ParseWindowsUsnRecordSequence(v3));

        Assert.Null(RegularProfileFile.ParseWindowsUsnRecordSequence(v2.AsSpan(0, 31)));
        Assert.Null(RegularProfileFile.ParseWindowsUsnRecordSequence(v3.AsSpan(0, 47)));

        byte[] unsupported = new byte[76];
        BinaryPrimitives.WriteUInt16LittleEndian(unsupported.AsSpan(4, 2), 4);
        BinaryPrimitives.WriteInt64LittleEndian(unsupported.AsSpan(40, 8), 99);
        Assert.Null(RegularProfileFile.ParseWindowsUsnRecordSequence(unsupported));

        BinaryPrimitives.WriteInt64LittleEndian(v2.AsSpan(24, 8), 0);
        Assert.Null(RegularProfileFile.ParseWindowsUsnRecordSequence(v2));
        BinaryPrimitives.WriteInt64LittleEndian(v2.AsSpan(24, 8), -1);
        Assert.Null(RegularProfileFile.ParseWindowsUsnRecordSequence(v2));
    }

    [Fact]
    public void OnWindowsAnAsynchronousPreviewHandleMatchesASynchronousStableIdentity()
    {
        if (!OperatingSystem.IsWindows()) return;
        string path = Path.Combine(Path.GetTempPath(), "meowchan-p041-async-" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        try
        {
            using FileStream syncRead = RegularProfileFile.OpenRead(path);
            using FileStream asyncRead = new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            Assert.True(asyncRead.SafeFileHandle.IsAsync);
            var syncIdentity = RegularProfileFile.TryGetStableWindowsHandleIdentity(syncRead, deniesWriters: true);
            var asyncIdentity = RegularProfileFile.TryGetStableWindowsHandleIdentity(asyncRead, deniesWriters: true);
            Assert.Equal(syncIdentity, asyncIdentity);
        }
        finally { File.Delete(path); }
    }
}
