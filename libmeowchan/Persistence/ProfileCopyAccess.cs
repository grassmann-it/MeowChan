using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Persistence;

internal readonly record struct ProfileDirectoryAccess(uint EffectiveRights, bool ProtectedOwnerOnly);

internal interface IProfileCopyAccess
{
    void CreateProtectedDirectory(string path);
    ProfileDirectoryAccess Inspect(string path);
}

internal static class ProfileCopyAccess
{
    internal static void CreateVerified(string source, string copy, IProfileCopyAccess access)
    {
        uint originalRights = access.Inspect(source).EffectiveRights;
        access.CreateProtectedDirectory(copy);
        Verify(copy, originalRights, access);
    }

    internal static void Verify(string path, uint originalRights, IProfileCopyAccess access)
    {
        ProfileDirectoryAccess copied = access.Inspect(path);
        if (!copied.ProtectedOwnerOnly || (copied.EffectiveRights & ~originalRights) != 0)
            throw new UnauthorizedAccessException("The profile copy would widen Windows access rights.");
    }

    internal static void CreateVerifiedChild(string source, string destination, string stagingParent, IProfileCopyAccess access)
    {
        // Creating an explicit ACL beneath a Modify-only directory fails on Windows.
        string staging = Path.Combine(stagingParent, ".profile-copy-" + Guid.NewGuid().ToString("N"));
        uint originalRights = access.Inspect(source).EffectiveRights;
        try
        {
            access.CreateProtectedDirectory(staging);
            Verify(staging, originalRights, access);
            Directory.Move(staging, destination);
            try { Verify(destination, originalRights, access); }
            catch
            {
                Directory.Delete(destination);
                throw;
            }
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging);
        }
    }
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsProfileCopyAccess : IProfileCopyAccess
{
    internal static WindowsProfileCopyAccess Instance { get; } = new();

    private const FileSystemRights CopyRights = FileSystemRights.Modify | FileSystemRights.Synchronize;
    private const FileSystemRights LegacyWriterRights = CopyRights | FileSystemRights.ChangePermissions;
    private const AccessControlSections ReplacementSecurity = AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group;
    private const uint AttributeSecurityInformation = 0x00000020;
    private const uint IgnoreAclMergeErrors = 0x00000004;
    private const int ErrorAccessDenied = 5;
    private static readonly SecurityIdentifier OwnerRights = new(WellKnownSidType.WinCreatorOwnerRightsSid, null);
    private const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    public void CreateProtectedDirectory(string path) => CreateProtectedDirectory(path, CopyRights);

    internal static string CaptureLegacyWriterSid(string source, IEnumerable<string> entries, CancellationToken token)
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
            token.ThrowIfCancellationRequested();
            ProfileSnapshot.CheckProfileEntry(source);
            if (!AllowsLegacyWriter(new DirectoryInfo(source), identity)) return string.Empty;
            foreach (string entry in entries)
            {
                token.ThrowIfCancellationRequested();
                string path = ProfileSnapshot.Child(source, entry);
                ProfileSnapshot.CheckProfileEntry(path);
                FileSystemInfo info = (File.GetAttributes(path) & FileAttributes.Directory) != 0
                    ? new DirectoryInfo(path) : new FileInfo(path);
                if (!AllowsLegacyWriter(info, identity)) return string.Empty;
            }
            return GetUser(identity).Value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return string.Empty;
        }
    }

    private static bool AllowsLegacyWriter(FileSystemInfo entry, WindowsIdentity identity)
    {
        FileSystemSecurity security = entry is DirectoryInfo directory
            ? directory.GetAccessControl(ReplacementSecurity) : ((FileInfo)entry).GetAccessControl(ReplacementSecurity);
        return (EffectiveRights(security, identity.AccessToken) & (uint)LegacyWriterRights) == (uint)LegacyWriterRights;
    }

    internal static void CreateLegacyWriterDirectory(string path, string authorizedSid)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        if (GetUser(identity).Value != authorizedSid) throw new ProfileLegacyWriterAccessException();
        CreateProtectedDirectory(path, LegacyWriterRights);
        ProfileDirectoryAccess actual = Inspect(path, LegacyWriterRights, inherited: false);
        if (!actual.ProtectedOwnerOnly || actual.EffectiveRights != (uint)LegacyWriterRights)
            throw new ProfileLegacyWriterAccessException();
    }

    internal static void VerifyLegacyWriterReplacement(string directory)
    {
        string path = Path.Combine(directory, ".legacy-write-test-" + Guid.NewGuid().ToString("N"));
        string stage = path + ".tmp", backup = path + ".bak";
        try
        {
            File.WriteAllText(path, "initial");
            foreach (string text in new[] { "first", "second" })
            {
                string previous = File.ReadAllText(path);
                RegularProfileFile.CountLocalDiskRead(System.Text.Encoding.UTF8.GetByteCount(previous));
                File.WriteAllText(stage, text);
                File.Replace(stage, path, backup);
                string current = File.ReadAllText(path);
                RegularProfileFile.CountLocalDiskRead(System.Text.Encoding.UTF8.GetByteCount(current));
                string backedUp = File.ReadAllText(backup);
                RegularProfileFile.CountLocalDiskRead(System.Text.Encoding.UTF8.GetByteCount(backedUp));
                if (current != text || backedUp != previous)
                    throw new ProfileLegacyWriterAccessException();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ProfileLegacyWriterAccessException(error);
        }
        finally
        {
            File.Delete(stage);
            File.Delete(path);
            File.Delete(backup);
        }
    }

    private static void CreateProtectedDirectory(string path, FileSystemRights rights)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = GetUser(identity);
        DirectorySecurity security = new();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        // An OWNER RIGHTS ACE also suppresses the owner's implicit WRITE_DAC privilege.
        security.AddAccessRule(new FileSystemAccessRule(OwnerRights, FileSystemRights.ReadPermissions, Inherit,
            PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(user, rights, Inherit,
            PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).Create(security);
    }

    public ProfileDirectoryAccess Inspect(string path) => Inspect(path, CopyRights, inherited: false);

    private static ProfileDirectoryAccess Inspect(string path, FileSystemRights rights, bool inherited)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        SecurityIdentifier user = GetUser(identity);
        DirectorySecurity security = new DirectoryInfo(path).GetAccessControl(
            AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);
        AuthorizationRuleCollection rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
        bool ownerOnly = security.AreAccessRulesProtected != inherited && user.Equals(security.GetOwner(typeof(SecurityIdentifier)))
            && rules.Count == 2 && HasGrant(rules, user, rights, inherited)
            && HasGrant(rules, OwnerRights, FileSystemRights.ReadPermissions | FileSystemRights.Synchronize, inherited);
        return new(EffectiveRights(security, identity.AccessToken), ownerOnly);
    }

    internal static bool TryReplaceWithEquivalentAcl(string stagedPath, string currentPath, string? backupPath,
        string? inheritedFromProfile = null)
    {
        try
        {
            FileSecurity staged = new FileInfo(stagedPath).GetAccessControl(ReplacementSecurity);
            if (!HasInheritedOwnerRestriction(staged)) return false;
            if (Path.GetDirectoryName(currentPath) is not string directory) return false;
            if (inheritedFromProfile is null)
            {
                if (!Instance.Inspect(directory).ProtectedOwnerOnly) return false;
            }
            else
            {
                // Plugin state is one direct child of the protected profile. Both
                // files must inherit the private ACL through that exact directory.
                if (!ProfileSnapshot.PathComparer.Equals(Path.GetDirectoryName(directory), inheritedFromProfile)
                    || !ProfileSnapshot.PathComparer.Equals(Path.GetDirectoryName(stagedPath), directory)) return false;
                ProfileSnapshot.CheckProfileEntry(currentPath);
                ProfileSnapshot.CheckProfileEntry(stagedPath);
                if (!Instance.Inspect(inheritedFromProfile).ProtectedOwnerOnly
                    || !Inspect(directory, CopyRights, inherited: true).ProtectedOwnerOnly) return false;
            }
            FileSecurity current = new FileInfo(currentPath).GetAccessControl(ReplacementSecurity);
            if (!staged.GetSecurityDescriptorBinaryForm().AsSpan().SequenceEqual(current.GetSecurityDescriptorBinaryForm())) return false;
            if (!HasNoResourceProperties(currentPath) || !HasNoResourceProperties(stagedPath)) return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false; // Let the usual replacement handle files whose security could not be verified.
        }

        // The migrated profile's owner may change file contents but lacks WRITE_DAC. The staged file
        // already matches the destination's owner, group and DACL. Keep the native merge for other metadata.
        if (!ReplaceFileW(ExtendedPath(currentPath), ExtendedPath(stagedPath), backupPath is null ? null : ExtendedPath(backupPath),
            IgnoreAclMergeErrors, IntPtr.Zero, IntPtr.Zero))
        {
            int code = Marshal.GetLastPInvokeError();
            Win32Exception error = new(code);
            if (code == ErrorAccessDenied) throw new UnauthorizedAccessException(error.Message, error);
            throw new IOException(error.Message, unchecked((int)0x80070000) | code);
        }
        return true;
    }

    private static bool HasInheritedOwnerRestriction(FileSecurity security)
    {
        foreach (FileSystemAccessRule rule in security.GetAccessRules(false, true, typeof(SecurityIdentifier)))
            if (rule.IdentityReference.Equals(OwnerRights) && rule.AccessControlType == AccessControlType.Allow
                && rule.FileSystemRights == (FileSystemRights.ReadPermissions | FileSystemRights.Synchronize))
                return true;
        return false;
    }

    private static bool HasNoResourceProperties(string path)
    {
        // This query needs READ_CONTROL. A descriptor that does not fit, or cannot be read, keeps the standard merge.
        byte[] descriptor = new byte[128];
        return GetFileSecurityW(ExtendedPath(path), AttributeSecurityInformation, descriptor, descriptor.Length, out int length)
            && length > 0 && length <= descriptor.Length && IsResourcePropertyDescriptorEmpty(descriptor[..length]);
    }

    internal static bool IsResourcePropertyDescriptorEmpty(byte[] descriptor)
    {
        try { return new RawSecurityDescriptor(descriptor, 0).SystemAcl is null or { Count: 0 }; }
        catch (ArgumentException) { return false; }
    }

    internal static string ExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return path;
        string full = Path.GetFullPath(path);
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReplaceFileW(string currentName, string replacementName, string? backupName,
        uint flags, IntPtr exclude, IntPtr reserved);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileSecurityW(string fileName, uint information, [Out] byte[] securityDescriptor,
        int length, out int requiredLength);

    private static bool HasGrant(AuthorizationRuleCollection rules, SecurityIdentifier sid, FileSystemRights rights, bool inherited)
    {
        foreach (FileSystemAccessRule rule in rules)
            if (rule.IsInherited == inherited && rule.IdentityReference.Equals(sid) && rule.AccessControlType == AccessControlType.Allow
                && rule.FileSystemRights == rights && rule.InheritanceFlags == Inherit && rule.PropagationFlags == PropagationFlags.None)
                return true;
        return false;
    }

    private static SecurityIdentifier GetUser(WindowsIdentity identity) => identity.User
        ?? throw new UnauthorizedAccessException("The Windows profile owner could not be identified.");

    private static uint EffectiveRights(FileSystemSecurity security, SafeAccessTokenHandle primaryToken)
    {
        bool duplicated = DuplicateToken(primaryToken, 2 /* SecurityImpersonation */, out SafeAccessTokenHandle token);
        using (token)
        {
            if (!duplicated) throw NativeFailure();
            var mapping = new FileAccessMapping
            {
                Read = (uint)(FileSystemRights.Read | FileSystemRights.Synchronize),
                Write = (uint)(FileSystemRights.Write | FileSystemRights.ReadPermissions | FileSystemRights.Synchronize),
                Execute = (uint)(FileSystemRights.ExecuteFile | FileSystemRights.ReadAttributes
                    | FileSystemRights.ReadPermissions | FileSystemRights.Synchronize),
                All = (uint)FileSystemRights.FullControl
            };
            byte[] privileges = new byte[64];
            uint length = (uint)privileges.Length;
            if (!AccessCheck(security.GetSecurityDescriptorBinaryForm(), token, 0x02000000 /* MAXIMUM_ALLOWED */,
                ref mapping, privileges, ref length, out uint granted, out bool allowed)) throw NativeFailure();
            return allowed ? granted : 0;
        }
    }

    private static IOException NativeFailure() => new("Windows profile access rights could not be verified.",
        new Win32Exception(Marshal.GetLastPInvokeError()));

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAccessMapping
    {
        internal uint Read, Write, Execute, All;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateToken(SafeAccessTokenHandle token, int impersonationLevel,
        out SafeAccessTokenHandle duplicate);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AccessCheck(byte[] descriptor, SafeAccessTokenHandle token, uint desired,
        ref FileAccessMapping mapping, [Out] byte[] privileges, ref uint privilegesLength, out uint granted,
        [MarshalAs(UnmanagedType.Bool)] out bool allowed);
}

internal sealed class ProfileLegacyWriterAccessException(Exception? inner = null) : IOException(
    "The source permissions cannot support writing this restored profile with MeowChan 1.1.3.", inner);
