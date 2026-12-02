using System.Security.AccessControl;
using System.Security.Principal;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

public sealed class ProfileSnapshotCopyAccessTests
{
    [Theory]
    [InlineData(3, 3, true, true)]
    [InlineData(7, 3, true, true)]
    [InlineData(3, 7, true, false)]
    [InlineData(3, 3, false, false)]
    public void CopyRequiresProtectedAccessWithinTheSourceRights(int source, int copy, bool ownerOnly, bool accepted)
    {
        var access = new CopyAccess((uint)source, (uint)copy, ownerOnly);
        if (accepted) ProfileCopyAccess.CreateVerified("source", "copy", access);
        else Assert.Throws<UnauthorizedAccessException>(() => ProfileCopyAccess.CreateVerified("source", "copy", access));
        Assert.Equal(new[] { "read source", "create protected copy", "read copy" }, access.Calls);
    }

    private sealed class CopyAccess(uint source, uint copy, bool ownerOnly) : IProfileCopyAccess
    {
        internal List<string> Calls { get; } = [];

        public void CreateProtectedDirectory(string path) => Calls.Add("create protected " + path);

        public ProfileDirectoryAccess Inspect(string path)
        {
            Calls.Add("read " + path);
            return path == "source" ? new(source, false) : new(copy, ownerOnly);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScheduledBackupStagesExplicitAclsBesideTheUpgradeGeneration(bool backupRootExists)
    {
        using TempDirectory temp = new();
        string source = Directory.CreateDirectory(Path.Combine(temp.Path, "legacy")).FullName;
        new Config { DownloadPath = Path.Combine(source, "downloads") }.SaveConfig(source);
        string profile;
        using (ProfileLease working = ProfileUpgrade.Open(source, temp.Path))
        {
            profile = working.ProfileDirectory;
            ProfileUpgrade.Complete(working, []);
            using ProfileAdmissionToken admission = working.Admission.EnterStartupWriter();
            ProfileSnapshotRequest.Schedule(working, admission);
        }
        string backupRoot = profile + ".backups";
        if (backupRootExists) Directory.CreateDirectory(backupRoot);

        var access = new ModifyOnlyGenerationAccess(temp.Path);
        using ProfileLease restarted = ProfileUpgrade.Open(source, temp.Path, copyAccess: access);
        ProfileSnapshotStatus status = ProfileSnapshotRequest.ReadStatus(restarted.ProfileDirectory);
        Assert.False(status.Pending);
        ProfileSnapshotEntry backup = Assert.Single(status.Entries, entry => !entry.BeforeUpgrade);
        Assert.Equal(backupRoot, Path.GetDirectoryName(backup.Path));
        Assert.Equal(backupRootExists ? 2 : 3, access.Created.Count);
        Assert.All(access.Created, path => Assert.False(Directory.Exists(path)));
        Assert.Equal(!backupRootExists, access.Inspected.Contains(backupRoot));
        Assert.Contains(access.Inspected, path => Path.GetDirectoryName(path) == backupRoot);
        Assert.Contains(access.Inspected, path => Path.GetFileName(path).StartsWith("trial-restore.pending-", StringComparison.Ordinal));
        ProfileSnapshot.Read(backup.Path).VerifyData(backup.Path);
    }

    private sealed class ModifyOnlyGenerationAccess(string stagingParent) : IProfileCopyAccess
    {
        internal List<string> Created { get; } = [];
        internal List<string> Inspected { get; } = [];

        public void CreateProtectedDirectory(string path)
        {
            if (Path.GetDirectoryName(path) != stagingParent) throw new UnauthorizedAccessException("Modify-only parent.");
            Directory.CreateDirectory(path);
            Created.Add(path);
        }

        public ProfileDirectoryAccess Inspect(string path)
        {
            Assert.True(Directory.Exists(path));
            Inspected.Add(path);
            return new(3, true);
        }
    }

    [WindowsProfileAclFact]
    public void UpgradeAndReturnProtectTheCopyUnderASharedParent()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory temp = new();
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = Assert.IsType<SecurityIdentifier>(identity.User);
        SecurityIdentifier everyone = new(WellKnownSidType.WorldSid, null);
        DirectoryInfo shared = new(Path.Combine(temp.Path, "shared"));
        DirectorySecurity sharedAcl = OwnerOnly(user);
        sharedAcl.AddAccessRule(Rule(everyone, FileSystemRights.ReadAndExecute));
        shared.Create(sharedAcl);

        DirectoryInfo source = new(Path.Combine(shared.FullName, "legacy"));
        source.Create(OwnerOnly(user, FileSystemRights.Modify));
        new Config { DownloadPath = Path.Combine(source.FullName, "downloads") }.SaveConfig(source.FullName);

        using ProfileLease working = ProfileUpgrade.Open(source.FullName, temp.Path);
        string snapshot = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        string restored = Path.Combine(shared.FullName, "restored");
        ProfileSnapshot.Read(snapshot).Restore(snapshot, restored);

        AssertProtected(Path.GetDirectoryName(working.ProfileDirectory)!, user);
        AssertProtected(working.ProfileDirectory, user);
        AssertProtected(snapshot, user);
        AssertProtected(restored, user);
    }

    [WindowsProfileAclFact]
    public void MigratedSettingsRotateTheBackupWithModifyOnlyAccess()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory temp = new();
        string source = Directory.CreateDirectory(Path.Combine(temp.Path, "legacy")).FullName;
        new Config { DownloadPath = Path.Combine(source, "downloads"), Language = "en" }.SaveConfig(source);
        using ProfileLease working = ProfileUpgrade.Open(source, temp.Path);
        ProfileDirectoryAccess access = WindowsProfileCopyAccess.Instance.Inspect(working.ProfileDirectory);
        Assert.True(access.ProtectedOwnerOnly);
        Assert.Equal(0u, access.EffectiveRights & (uint)FileSystemRights.ChangePermissions);
        Config settings = Config.LoadConfig(working.ProfileDirectory, working);
        string primary = Path.Combine(working.ProfileDirectory, "settings.json");
        string backup = primary + ".bak";
        string stream = primary + ":fixture-metadata";
        byte[] security = ReadSecurity(primary);
        byte[] initial = File.ReadAllBytes(primary);
        DateTime creation = new(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(primary, creation);
        File.WriteAllText(stream, "metadata");

        settings.Language = "de";
        settings.SaveConfig();
        Assert.Equal("de", Config.LoadConfig(working.ProfileDirectory).Language);
        Assert.Equal(initial, File.ReadAllBytes(backup));
        Assert.Equal(security, ReadSecurity(primary));
        Assert.Equal(security, ReadSecurity(backup));
        Assert.Equal(creation, File.GetCreationTimeUtc(primary));
        Assert.Equal("metadata", File.ReadAllText(stream));

        byte[] saved = File.ReadAllBytes(primary);
        settings.Language = "fr";
        using (FileStream held = new(primary, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception? error = Record.Exception(settings.SaveConfig);
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        }
        Assert.Equal(saved, File.ReadAllBytes(primary));
        Assert.Equal(initial, File.ReadAllBytes(backup));
        Assert.Equal(security, ReadSecurity(primary));
        Assert.Equal(security, ReadSecurity(backup));
        Assert.Equal(creation, File.GetCreationTimeUtc(primary));
        Assert.Equal("metadata", File.ReadAllText(stream));
        Assert.Empty(Directory.GetFiles(working.ProfileDirectory, ".settings.json.*.tmp"));

        settings.SaveConfig();
        Assert.Equal("fr", Config.LoadConfig(working.ProfileDirectory).Language);
        Assert.Equal(saved, File.ReadAllBytes(backup));
        Assert.Equal(security, ReadSecurity(primary));
        Assert.Equal(security, ReadSecurity(backup));
        Assert.Equal(creation, File.GetCreationTimeUtc(primary));
        Assert.Equal("metadata", File.ReadAllText(stream));
    }

    [WindowsProfileAclFact]
    public void EquivalentFileAclsInASharedDirectoryDoNotSelectThePrivateReplacement()
    {
        if (!OperatingSystem.IsWindows()) return;
        using TempDirectory temp = new();
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = Assert.IsType<SecurityIdentifier>(identity.User);
        SecurityIdentifier everyone = new(WellKnownSidType.WorldSid, null);
        var shared = new DirectoryInfo(Path.Combine(temp.Path, "shared"));
        DirectorySecurity acl = OwnerOnly(user, FileSystemRights.Modify);
        acl.AddAccessRule(Rule(everyone, FileSystemRights.ReadAndExecute));
        shared.Create(acl);

        string primary = Path.Combine(shared.FullName, "settings.json");
        string staged = Path.Combine(shared.FullName, "stage.json");
        string backup = primary + ".bak";
        File.WriteAllText(primary, "current");
        File.WriteAllText(staged, "proposed");
        File.WriteAllText(backup, "previous");
        Assert.Equal(ReadSecurity(primary), ReadSecurity(staged));
        SecurityIdentifier ownerRights = new(WellKnownSidType.WinCreatorOwnerRightsSid, null);
        Assert.Contains(new FileInfo(staged).GetAccessControl().GetAccessRules(false, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>(), rule => rule.IdentityReference.Equals(ownerRights)
                && rule.FileSystemRights == (FileSystemRights.ReadPermissions | FileSystemRights.Synchronize));

        Assert.False(WindowsProfileCopyAccess.TryReplaceWithEquivalentAcl(staged, primary, backup));

        Assert.Equal("current", File.ReadAllText(primary));
        Assert.Equal("proposed", File.ReadAllText(staged));
        Assert.Equal("previous", File.ReadAllText(backup));
    }

    [WindowsProfileAclFact]
    public void OnlyAnEmptyResourcePropertyDescriptorAllowsThePrivateReplacement()
    {
        if (!OperatingSystem.IsWindows()) return;
        var noAcl = new RawSecurityDescriptor(ControlFlags.SelfRelative, null, null, null, null);
        var emptyAcl = new RawSecurityDescriptor(ControlFlags.SystemAclPresent, null, null, new RawAcl(GenericAcl.AclRevision, 0), null);
        var resourceProperty = new RawSecurityDescriptor("""S:(RA;;;;;S-1-1-0;("Project",TS,0,"Fixture"))""");

        Assert.True(IsEmpty(noAcl));
        Assert.True(IsEmpty(emptyAcl));
        Assert.Equal(1, resourceProperty.SystemAcl?.Count);
        Assert.False(IsEmpty(resourceProperty));
        Assert.False(WindowsProfileCopyAccess.IsResourcePropertyDescriptorEmpty([]));

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        static bool IsEmpty(RawSecurityDescriptor security)
        {
            byte[] binary = new byte[security.BinaryLength];
            security.GetBinaryForm(binary, 0);
            return WindowsProfileCopyAccess.IsResourcePropertyDescriptorEmpty(binary);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static byte[] ReadSecurity(string path) => new FileInfo(path)
        .GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group)
        .GetSecurityDescriptorBinaryForm();

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static DirectorySecurity OwnerOnly(SecurityIdentifier user, FileSystemRights rights = FileSystemRights.FullControl)
    {
        DirectorySecurity acl = new();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.SetOwner(user);
        acl.AddAccessRule(Rule(user, rights));
        if (rights == FileSystemRights.Modify)
            acl.AddAccessRule(Rule(new SecurityIdentifier(WellKnownSidType.WinCreatorOwnerRightsSid, null), FileSystemRights.ReadPermissions));
        return acl;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static FileSystemAccessRule Rule(SecurityIdentifier user, FileSystemRights rights) =>
        new(user, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AssertProtected(string path, SecurityIdentifier user)
    {
        DirectorySecurity acl = new DirectoryInfo(path).GetAccessControl();
        Assert.True(acl.AreAccessRulesProtected);
        Assert.Equal(user, acl.GetOwner(typeof(SecurityIdentifier)));
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        Assert.All(rules, rule => Assert.True(rule.IdentityReference.Equals(user)
            || rule.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.WinCreatorOwnerRightsSid, null))));
        FileSystemAccessRule rule = Assert.Single(rules, rule => rule.IdentityReference.Equals(user));
        Assert.Equal(user, rule.IdentityReference);
        Assert.Equal(FileSystemRights.Modify | FileSystemRights.Synchronize, rule.FileSystemRights);
    }

    private sealed class WindowsProfileAclFactAttribute : FactAttribute
    {
        public WindowsProfileAclFactAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "Requires native Windows ACLs.";
        }
    }
}
