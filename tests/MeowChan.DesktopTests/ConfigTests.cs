using System.Text.Json;
using MeowChan.Desktop;
using System.Text.Json.Nodes;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan.DesktopTests;

public sealed class ConfigTests
{
    [Fact]
    public void BooruSearchMemoryLimitsSurviveSettingsSaveReloadAndPortableExport()
    {
        using TempDirectory directory = new();
        Config live = Config.LoadConfig(directory.Path);
        Assert.Equal((20, 12, 32), (live.BooruSearchHistoryLimit, live.BooruPinnedTagLimit, live.BooruSearchMemoryScopeLimit));
        Config draft = live.Clone();
        draft.BooruSearchHistoryLimit = 50;
        draft.BooruPinnedTagLimit = 41;
        draft.BooruSearchMemoryScopeLimit = 42;
        live.CopySettingsFieldsFrom(draft);
        live.SaveConfig(directory.Path);

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal((50, 41, 42), (loaded.BooruSearchHistoryLimit, loaded.BooruPinnedTagLimit, loaded.BooruSearchMemoryScopeLimit));
        var portable = SettingsTransfer.Export(loaded, "1.2.0");
        Assert.Equal(50, portable[nameof(Config.BooruSearchHistoryLimit)]!.GetValue<int>());
        Assert.Equal(41, portable[nameof(Config.BooruPinnedTagLimit)]!.GetValue<int>());
        Assert.Equal(42, portable[nameof(Config.BooruSearchMemoryScopeLimit)]!.GetValue<int>());
    }

    [Fact]
    public void UnchangedVideoVolumeDraftPreservesDirectPreferenceButExplicitEditWins()
    {
        Config live = new() { VideoVolume = 70 };
        Config draft = live.Clone();
        live.VideoVolume = 29;
        live.CopySettingsFieldsFrom(draft);
        Assert.Equal(29, live.VideoVolume);

        draft.VideoVolume = 0;
        live.CopySettingsFieldsFrom(draft);
        Assert.Equal(0, live.VideoVolume);
        live.CopySettingsFieldsFrom(new Config { VideoVolume = 43 });
        Assert.Equal(43, live.VideoVolume);
        Assert.DoesNotContain(nameof(Config.SettingsBaselineVideoVolume), JsonSerializer.Serialize(draft));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyTrayPreferenceRetainsCloseBehaviorOnly(bool enabled)
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"),
            "{\"MinimizeToTray\":" + enabled.ToString().ToLowerInvariant() + "}");
        Config config = Config.LoadConfig(directory.Path);
        Assert.Equal(enabled, config.CloseToTray);
        Assert.False(config.MinimizeToTray);
        config.SaveConfig(directory.Path);
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.Path, "settings.json")));
        Assert.Equal(enabled, saved.RootElement.GetProperty("CloseToTray").GetBoolean());
        Assert.Equal(enabled, Config.LoadConfig(directory.Path).CloseToTray);
        Assert.False(Config.LoadConfig(directory.Path).MinimizeToTray);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TrayPreferencesAreIndependentThroughCloneCopyAndReload(bool close, bool minimize)
    {
        using TempDirectory directory = new();
        Config original = new() { CloseToTray = close, MinimizeToTray = minimize };
        Config copy = new();
        copy.CopyFrom(original.Clone());
        copy.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(close, loaded.CloseToTray);
        Assert.Equal(minimize, loaded.MinimizeToTray);
        Assert.False(new Config().CloseToTray);
        Assert.False(new Config().MinimizeToTray);
    }

    [Fact]
    public void BoardWizardPreferenceDefaultsOnAndSurvivesCloneCopyAndPersistence()
    {
        using TempDirectory directory = new();
        Assert.True(Config.LoadConfig(directory.Path).ShowBoardAdmissionWizard);
        Config config = new();
        Config draft = config.Clone(); draft.ShowBoardAdmissionWizard = false;
        Assert.True(config.ShowBoardAdmissionWizard);
        config.CopyFrom(draft); config.SaveConfig(directory.Path);
        Assert.False(Config.LoadConfig(directory.Path).ShowBoardAdmissionWizard);
        Assert.False(config.Clone().ShowBoardAdmissionWizard);
    }

    [Fact]
    public void LoadingMissingProfileReturnsDefaultsWithoutCreatingDirectories()
    {
        using TempDirectory directory = new TempDirectory();
        string profile = Path.Combine(directory.Path, "not-created");

        Config config = Config.LoadConfig(profile);

        Assert.False(Directory.Exists(profile));
        Assert.Null(config.LoadWarning);
        Assert.Equal("Simple", config.WorkspaceMode);
        Assert.Equal(60, config.RecheckTimer);
        Assert.Equal(5, config.MaxParallelDownloads);
        Assert.Equal(1024 * 1024, config.BandwidthLimiter);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MeowChan"), config.DownloadPath);
        Assert.True(Path.IsPathFullyQualified(config.DownloadPath));
        config.Validate();
    }

    [Theory]
    [InlineData(false, false, ".MeowChan")]
    [InlineData(false, true, ".oChan")]
    [InlineData(true, false, ".MeowChan")]
    public void DefaultProfileDiscoveryChoosesTheOnlyExistingProfileWithoutWriting(
        bool newProfileExists, bool oldProfileExists, string expectedName)
    {
        using TempDirectory home = new TempDirectory();
        string newProfile = Path.Combine(home.Path, ".MeowChan");
        string oldProfile = Path.Combine(home.Path, ".oChan");
        if (newProfileExists) Directory.CreateDirectory(newProfile);
        if (oldProfileExists) Directory.CreateDirectory(oldProfile);

        Assert.Equal(Path.Combine(home.Path, expectedName), Config.ResolveDefaultProfileDirectory(home.Path));
        Assert.Equal(newProfileExists, Directory.Exists(newProfile));
        Assert.Equal(oldProfileExists, Directory.Exists(oldProfile));
    }

    [Fact]
    public void BothDefaultProfilesRequireExplicitSelection()
    {
        using TempDirectory home = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(home.Path, ".MeowChan"));
        Directory.CreateDirectory(Path.Combine(home.Path, ".oChan"));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => Config.ResolveDefaultProfileDirectory(home.Path));

        Assert.Contains("MEOWCHAN_PROFILE", error.Message);
        Assert.Empty(Directory.GetFiles(home.Path, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(".MeowChan")]
    [InlineData(".oChan")]
    public void FileAtDefaultProfilePathIsAnError(string profileName)
    {
        using TempDirectory home = new TempDirectory();
        string path = Path.Combine(home.Path, profileName);
        File.WriteAllText(path, "keep-me");

        Assert.ThrowsAny<IOException>(() => Config.ResolveDefaultProfileDirectory(home.Path));

        Assert.Equal("keep-me", File.ReadAllText(path));
    }

    [Fact]
    public void InaccessibleDefaultProfileIsNotTreatedAsMissingWherePermissionsApply()
    {
        if (OperatingSystem.IsWindows()) return;

        using TempDirectory directory = new TempDirectory();
        string home = Path.Combine(directory.Path, "restricted-home");
        string profile = Path.Combine(home, ".MeowChan");
        Directory.CreateDirectory(profile);
        UnixFileMode originalMode = File.GetUnixFileMode(home);
        try
        {
            File.SetUnixFileMode(home, UnixFileMode.None);
            try
            {
                _ = File.GetAttributes(profile);
                return; // A privileged test process can still traverse this directory.
            }
            catch (UnauthorizedAccessException)
            {
                Assert.Throws<UnauthorizedAccessException>(() => Config.ResolveDefaultProfileDirectory(home));
            }
        }
        finally
        {
            File.SetUnixFileMode(home, originalMode);
        }
    }

    [Fact]
    public void OverridesAreNormalizedBeforeComparisonAndConflictFailsBeforeProfileAccess()
    {
        using TempDirectory directory = new TempDirectory();
        string profile = Path.Combine(directory.Path, "profile");
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, profile);
        string other = Path.Combine(directory.Path, "other");
        File.WriteAllText(other, "not-a-profile");

        Assert.Equal(profile, Config.ResolveProfileOverrides(relative, profile));
        Assert.Equal(profile, Config.ResolveProfileOverrides(profile + Path.DirectorySeparatorChar, profile));
        Assert.Equal(profile, Config.ResolveProfileOverrides(profile, profile + Path.DirectorySeparatorChar));
        Assert.Equal(profile, Config.ResolveProfileOverrides(null, relative));
        Assert.Equal(profile, Config.ResolveProfileOverrides(profile, null));
        Assert.Null(Config.ResolveProfileOverrides(null, null));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => Config.ResolveProfileOverrides(profile, other));
        Assert.Contains("MEOWCHAN_PROFILE", error.Message);
        Assert.Contains("OCHAN_PROFILE", error.Message);
        Assert.Equal("not-a-profile", File.ReadAllText(other));
        Assert.False(Directory.Exists(profile));
    }

    [Fact]
    public void LegacyProfileWithMissingSettingsRetainsOldDownloadDefaultWithoutWriting()
    {
        using TempDirectory home = new TempDirectory();
        string profile = Path.Combine(home.Path, ".oChan");
        Directory.CreateDirectory(profile);

        Config config = Config.LoadConfig(profile);

        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "oChan"), config.DownloadPath);
        Assert.Null(config.LoadWarning);
        Assert.Empty(Directory.GetFiles(profile));
    }

    [Fact]
    public void LegacySettingsWithoutDownloadPathRetainOldDefaultAndOriginalDocument()
    {
        using TempDirectory directory = new TempDirectory();
        const string original = "{\"RecheckTimer\":120}";
        File.WriteAllText(SettingsPath(directory), original);

        Config config = Config.LoadConfig(directory.Path);

        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "oChan"), config.DownloadPath);
        Assert.Null(config.LoadWarning);
        Assert.Equal(original, File.ReadAllText(SettingsPath(directory)));
    }

    [Theory]
    [InlineData("saved_urls.json")]
    [InlineData(".ochan-profile.lock")]
    public void CustomLegacyProfileWithoutSettingsRetainsOldDownloadDefaultAfterLeaseAdoption(string evidenceName)
    {
        using TempDirectory directory = new TempDirectory();
        string evidencePath = Path.Combine(directory.Path, evidenceName);
        File.WriteAllText(evidencePath, "existing-data");
        File.WriteAllText(Path.Combine(directory.Path, ".meowchan-profile.lock"), "new-lock");
        File.WriteAllText(Path.Combine(directory.Path, ".meowchan-profile.protocol"), "marker");

        Config config = Config.LoadConfig(directory.Path);

        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "oChan"), config.DownloadPath);
        Assert.Null(config.LoadWarning);
        Assert.Equal("existing-data", File.ReadAllText(evidencePath));
        Assert.False(File.Exists(SettingsPath(directory)));
    }

    [Fact]
    public void NewProfileWithoutLegacyEvidenceUsesNewDownloadDefault()
    {
        using TempDirectory directory = new TempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, ".meowchan-profile.lock"), "new-lock");
        File.WriteAllText(Path.Combine(directory.Path, ".meowchan-profile.protocol"), "marker");

        Config config = Config.LoadConfig(directory.Path);

        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MeowChan"), config.DownloadPath);
        Assert.False(File.Exists(SettingsPath(directory)));
    }

    [Fact]
    public void DirectoryAtLegacyEvidencePathDoesNotSilentlyActivateNewDefaults()
    {
        using TempDirectory directory = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(directory.Path, "saved_urls.json"));

        Assert.ThrowsAny<IOException>(() => Config.LoadConfig(directory.Path));
    }

    [Fact]
    public void SaveRoundTripsAndKeepsThePreviousValidSettingsAsBackup()
    {
        using TempDirectory directory = new TempDirectory();
        Config config = Config.LoadConfig(directory.Path);
        config.DownloadPath = Path.Combine(directory.Path, "downloads");
        config.RecheckTimer = 120;
        config.SaveConfig();
        string original = File.ReadAllText(SettingsPath(directory));

        config.RecheckTimer = 180;
        config.MaxParallelDownloads = 7;
        config.SaveConfig();

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(180, loaded.RecheckTimer);
        Assert.Equal(7, loaded.MaxParallelDownloads);
        Assert.Equal(config.DownloadPath, loaded.DownloadPath);
        Assert.Equal(original, File.ReadAllText(SettingsPath(directory) + ".bak"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"RecheckTimer\":0}")]
    [InlineData("{\"RecheckTimer\":9}")]
    [InlineData("{\"RecheckTimer\":4294968}")]
    [InlineData("{\"BandwidthLimiter\":-1}")]
    [InlineData("{\"MaxParallelDownloads\":0}")]
    [InlineData("{\"DownloadPath\":null}")]
    [InlineData("{\"DownloadPath\":\" \"}")]
    [InlineData("{\"SchemaVersion\":2}")]
    public void InvalidSettingsUseDefaultsAndPreserveOriginal(string invalidJson)
    {
        using TempDirectory directory = new TempDirectory();
        File.WriteAllText(SettingsPath(directory), invalidJson);

        Config config = Config.LoadConfig(directory.Path);

        Assert.NotNull(config.LoadWarning);
        Assert.Contains("Default settings", config.LoadWarning);
        Assert.Equal(60, config.RecheckTimer);
        Assert.Equal(5, config.MaxParallelDownloads);
        Assert.Equal(invalidJson, File.ReadAllText(SettingsPath(directory)));
        Assert.Single(Directory.GetFiles(directory.Path));
        config.Validate();
    }

    [Fact]
    public void AnOldProfileWithAnOutOfRangeCatalogLimitLoadsWithoutABackup()
    {
        using TempDirectory directory = new();
        string settings = SettingsPath(directory);
        string downloads = Path.Combine(directory.Path, "media");
        string original = JsonSerializer.Serialize(new { BooruCatalogLimitMiB = 129, RecheckTimer = 120, DownloadPath = downloads });
        File.WriteAllText(settings, original);

        Config config = Config.LoadConfig(directory.Path);

        Assert.Null(config.LoadWarning);
        Assert.Equal(Config.BooruCatalogMaximumLimitMiB, config.BooruCatalogLimitMiB);
        Assert.Equal(120, config.RecheckTimer);
        Assert.Equal(downloads, config.DownloadPath);
        Assert.Equal(original, File.ReadAllText(settings));
    }

    [Fact]
    public void CorruptPrimaryRecoversBackupButOrdinarySaveCannotAuthorizeRecovery()
    {
        using TempDirectory directory = new TempDirectory();
        Config original = Config.LoadConfig(directory.Path);
        original.RecheckTimer = 120;
        original.SaveConfig();
        original.RecheckTimer = 180;
        original.SaveConfig();
        string backup = File.ReadAllText(SettingsPath(directory) + ".bak");
        const string damaged = "{interrupted-write";
        File.WriteAllText(SettingsPath(directory), damaged);

        Config recovered = Config.LoadConfig(directory.Path);

        Assert.Equal(120, recovered.RecheckTimer);
        Assert.Contains("Recovered settings", recovered.LoadWarning);
        Assert.Equal(damaged, File.ReadAllText(SettingsPath(directory)));
        Assert.Equal(backup, File.ReadAllText(SettingsPath(directory) + ".bak"));

        recovered.RecheckTimer = 240;
        Assert.Throws<InvalidOperationException>(() => recovered.SaveConfig());

        Assert.NotNull(recovered.LoadWarning);
        Assert.Equal(damaged, File.ReadAllText(SettingsPath(directory)));
        Assert.Equal(120, Config.LoadConfig(directory.Path).RecheckTimer);
        Assert.Equal(backup, File.ReadAllText(SettingsPath(directory) + ".bak"));
        Assert.Empty(Directory.GetFiles(directory.Path, "settings.json.corrupt-*"));
        Assert.DoesNotContain("LoadWarning", File.ReadAllText(SettingsPath(directory)));
    }

    [Fact]
    public void MissingPrimaryCanRecoverBackupWithoutWritingThePrimary()
    {
        using TempDirectory directory = new TempDirectory();
        File.WriteAllText(SettingsPath(directory) + ".bak", "{\"RecheckTimer\":120}");

        Config recovered = Config.LoadConfig(directory.Path);

        Assert.Equal(120, recovered.RecheckTimer);
        Assert.NotNull(recovered.LoadWarning);
        Assert.False(File.Exists(SettingsPath(directory)));
    }

    [Fact]
    public void LockedPrimaryFailsLoadingInsteadOfRecoveringAnOlderBackup()
    {
        using TempDirectory directory = new TempDirectory();
        Config config = Config.LoadConfig(directory.Path);
        config.RecheckTimer = 120;
        config.SaveConfig();
        config.RecheckTimer = 180;
        config.SaveConfig();
        string primary = File.ReadAllText(SettingsPath(directory));
        string backup = File.ReadAllText(SettingsPath(directory) + ".bak");

        using (FileStream locked = new FileStream(SettingsPath(directory), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => Config.LoadConfig(directory.Path));
        }

        Assert.Equal(180, Config.LoadConfig(directory.Path).RecheckTimer);
        Assert.Equal(primary, File.ReadAllText(SettingsPath(directory)));
        Assert.Equal(backup, File.ReadAllText(SettingsPath(directory) + ".bak"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.corrupt-*"));
    }

    [Fact]
    public void LockedBackupFailsRecoveryInsteadOfActivatingDefaults()
    {
        using TempDirectory directory = new TempDirectory();
        const string damaged = "{invalid";
        const string backup = "{\"RecheckTimer\":120}";
        File.WriteAllText(SettingsPath(directory), damaged);
        File.WriteAllText(SettingsPath(directory) + ".bak", backup);

        using (FileStream locked = new FileStream(SettingsPath(directory) + ".bak", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => Config.LoadConfig(directory.Path));
        }

        Assert.Equal(120, Config.LoadConfig(directory.Path).RecheckTimer);
        Assert.Equal(damaged, File.ReadAllText(SettingsPath(directory)));
        Assert.Equal(backup, File.ReadAllText(SettingsPath(directory) + ".bak"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LockedPrimaryOrBackupCannotBeReplacedOrQuarantinedBySave(bool lockBackup)
    {
        using TempDirectory directory = new TempDirectory();
        Config config = Config.LoadConfig(directory.Path);
        config.RecheckTimer = 120;
        config.SaveConfig();
        config.RecheckTimer = 180;
        config.SaveConfig();
        string primary = File.ReadAllText(SettingsPath(directory));
        string backup = File.ReadAllText(SettingsPath(directory) + ".bak");
        string lockedPath = SettingsPath(directory) + (lockBackup ? ".bak" : string.Empty);
        config.RecheckTimer = 240;

        using (FileStream locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => config.SaveConfig());
            Assert.Empty(Directory.GetFiles(directory.Path, "*.corrupt-*"));
            Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
        }

        Assert.Equal(primary, File.ReadAllText(SettingsPath(directory)));
        Assert.Equal(backup, File.ReadAllText(SettingsPath(directory) + ".bak"));
        Assert.Equal(180, Config.LoadConfig(directory.Path).RecheckTimer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnreadableSettingsPathsPropagateAccessErrorsOnLoadAndSave(bool inaccessibleBackup)
    {
        using TempDirectory directory = new TempDirectory();
        string unreadablePath = SettingsPath(directory) + (inaccessibleBackup ? ".bak" : string.Empty);
        Directory.CreateDirectory(unreadablePath);
        Config config = new Config();

        Assert.Throws<UnauthorizedAccessException>(() => Config.LoadConfig(directory.Path));
        Assert.Throws<UnauthorizedAccessException>(() => config.SaveConfig(directory.Path));

        Assert.True(Directory.Exists(unreadablePath));
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public void SavingDefaultsAfterInvalidPrimaryIsDeniedAndPreservesTheOriginal()
    {
        using TempDirectory directory = new TempDirectory();
        const string damaged = "null";
        File.WriteAllText(SettingsPath(directory), damaged);
        Config defaults = Config.LoadConfig(directory.Path);

        Assert.Throws<InvalidOperationException>(() => defaults.SaveConfig());

        Assert.NotNull(Config.LoadConfig(directory.Path).LoadWarning);
        Assert.Equal(damaged, File.ReadAllText(SettingsPath(directory)));
        Assert.Empty(Directory.GetFiles(directory.Path, "settings.json.corrupt-*"));
    }

    [Fact]
    public void ReplacingAnInvalidBackupPreservesItsOriginalContents()
    {
        using TempDirectory directory = new TempDirectory();
        Config config = Config.LoadConfig(directory.Path);
        config.SaveConfig();
        string valid = File.ReadAllText(SettingsPath(directory));
        const string damaged = "broken-backup";
        File.WriteAllText(SettingsPath(directory) + ".bak", damaged);

        config.RecheckTimer = 120;
        config.SaveConfig();

        Assert.Equal(valid, File.ReadAllText(SettingsPath(directory) + ".bak"));
        string preserved = Assert.Single(Directory.GetFiles(directory.Path, "settings.json.bak.corrupt-*"));
        Assert.Equal(damaged, File.ReadAllText(preserved));
    }

    [Fact]
    public void InvalidEditedValuesCannotOverwriteValidSettings()
    {
        using TempDirectory directory = new TempDirectory();
        Config config = Config.LoadConfig(directory.Path);
        config.SaveConfig();
        string original = File.ReadAllText(SettingsPath(directory));
        config.MaxParallelDownloads = 0;

        Assert.Throws<ArgumentOutOfRangeException>(() => config.SaveConfig());

        Assert.Equal(original, File.ReadAllText(SettingsPath(directory)));
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(4294967)]
    public void SupportedRecheckTimerBoundariesRoundTrip(int seconds)
    {
        using TempDirectory directory = new TempDirectory();
        Config config = Config.LoadConfig(directory.Path);
        config.RecheckTimer = seconds;

        config.Validate();
        config.SaveConfig();

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(seconds, loaded.RecheckTimer);
    }

    [Theory]
    [InlineData(4294968)]
    [InlineData(int.MaxValue)]
    public void RecheckTimerAboveRuntimeMaximumCannotReplaceValidSettings(int seconds)
    {
        using TempDirectory directory = new TempDirectory();
        Config config = Config.LoadConfig(directory.Path);
        config.SaveConfig();
        string original = File.ReadAllText(SettingsPath(directory));
        config.RecheckTimer = seconds;

        Assert.Throws<ArgumentOutOfRangeException>(() => config.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => config.SaveConfig());

        Assert.Equal(original, File.ReadAllText(SettingsPath(directory)));
        Assert.Equal(60, Config.LoadConfig(directory.Path).RecheckTimer);
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public void SaveFailureIsObservableAndDoesNotReplaceAnExistingPath()
    {
        using TempDirectory directory = new TempDirectory();
        string blockedProfile = Path.Combine(directory.Path, "profile-is-a-file");
        File.WriteAllText(blockedProfile, "keep-me");
        Config config = new Config();

        Assert.ThrowsAny<IOException>(() => config.SaveConfig(blockedProfile));

        Assert.Equal("keep-me", File.ReadAllText(blockedProfile));
    }

    [Fact]
    public void LegacyRelativeDownloadPathKeepsItsEffectiveLocationAndSavesAsAbsolute()
    {
        using TempDirectory directory = new TempDirectory();
        File.WriteAllText(SettingsPath(directory), "{\"DownloadPath\":\"Downloads\"}");
        string expected = Path.GetFullPath("Downloads", Environment.CurrentDirectory);

        Config config = Config.LoadConfig(directory.Path);

        Assert.Equal(expected, config.DownloadPath);
        Assert.Equal(1, config.SchemaVersion);
        Assert.Equal(5, config.MaxParallelDownloads);
        config.SaveConfig();
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(SettingsPath(directory)));
        Assert.Equal(expected, saved.RootElement.GetProperty("DownloadPath").GetString());
    }

    [Fact]
    public void CandidateCloneKeepsProfileBindingAndOnlyCopiesValidatedValues()
    {
        using TempDirectory directory = new TempDirectory();
        Config config = Config.LoadConfig(directory.Path);
        Config candidate = config.Clone();
        candidate.RecheckTimer = 120;

        candidate.SaveConfig();

        Assert.Equal(60, config.RecheckTimer);
        Assert.Equal(120, Config.LoadConfig(directory.Path).RecheckTimer);
        config.CopyFrom(candidate);
        Assert.Equal(120, config.RecheckTimer);

        candidate.RecheckTimer = 0;
        candidate.DownloadPath = Path.Combine(directory.Path, "must-not-apply");
        Assert.Throws<ArgumentOutOfRangeException>(() => config.CopyFrom(candidate));
        Assert.Equal(120, config.RecheckTimer);
        Assert.NotEqual(candidate.DownloadPath, config.DownloadPath);
    }

    private static string SettingsPath(TempDirectory directory) => Path.Combine(directory.Path, "settings.json");

    [Fact]
    public void LegacySettingsReceivePresentationDefaultsWithoutRecoveryOrSchemaChange()
    {
        using TempDirectory directory = new TempDirectory();
        const string original = "{\"RecheckTimer\":120,\"MaxParallelDownloads\":7}";
        File.WriteAllText(SettingsPath(directory), original);

        Config config = Config.LoadConfig(directory.Path);

        Assert.Null(config.LoadWarning);
        Assert.Equal(1, config.SchemaVersion);
        Assert.Equal(120, config.RecheckTimer);
        Assert.Equal(7, config.MaxParallelDownloads);
        Assert.Equal("Dark", config.Theme);
        Assert.Equal("en", config.Language);
        Assert.Equal("Barebones", config.WorkspaceMode);
        Assert.False(config.CompactDensity);
        Assert.Equal(original, File.ReadAllText(SettingsPath(directory)));
    }

    [Fact]
    public void OnlyAPositivelyNewProfileStartsInSimpleAndKeepsItAfterSaving()
    {
        using TempDirectory fresh = new TempDirectory();
        Config created = Config.LoadConfig(fresh.Path);
        Assert.Equal(ProfileOrigin.ConfirmedNew, created.Origin);
        Assert.Equal("Simple", created.WorkspaceMode);
        created.SaveConfig();
        Assert.Equal("Simple", Config.LoadConfig(fresh.Path).WorkspaceMode);

        // Other files but no settings.json is not a new profile: it keeps the historical default.
        using TempDirectory legacy = new TempDirectory();
        File.WriteAllText(Path.Combine(legacy.Path, "saved_urls.json"), "[]");
        Config existing = Config.LoadConfig(legacy.Path);
        Assert.Equal(ProfileOrigin.ExistingMissingSettings, existing.Origin);
        Assert.Equal("Barebones", existing.WorkspaceMode);

        // A stored mode wins, and a stored file without a mode keeps Barebones.
        using TempDirectory stored = new TempDirectory();
        File.WriteAllText(SettingsPath(stored), "{\"WorkspaceMode\":\"Barebones\"}");
        Assert.Equal("Barebones", Config.LoadConfig(stored.Path).WorkspaceMode);
        using TempDirectory unset = new TempDirectory();
        File.WriteAllText(SettingsPath(unset), "{\"RecheckTimer\":120}");
        Assert.Equal("Barebones", Config.LoadConfig(unset.Path).WorkspaceMode);
    }

    [Fact]
    public void PresentationPreferencesCloneCopyAndRoundTripThroughTheBoundProfile()
    {
        using TempDirectory directory = new TempDirectory();
        Config original = Config.LoadConfig(directory.Path);
        Config candidate = original.Clone();
        candidate.Theme = "Light";
        candidate.Language = "de";
        candidate.WorkspaceMode = "Advanced";
        candidate.CompactDensity = true;
        candidate.SaveConfig();

        Assert.Equal("Dark", original.Theme);
        Assert.Equal("en", original.Language);
        Assert.Equal("Simple", original.WorkspaceMode);
        Assert.False(original.CompactDensity);

        original.CopyFrom(candidate);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal("Light", loaded.Theme);
        Assert.Equal("de", loaded.Language);
        Assert.Equal("Advanced", loaded.WorkspaceMode);
        Assert.True(loaded.CompactDensity);
        Assert.Equal(loaded.Theme, original.Theme);
        Assert.Equal(loaded.Language, original.Language);
        Assert.Equal(loaded.WorkspaceMode, original.WorkspaceMode);
        Assert.Equal(loaded.CompactDensity, original.CompactDensity);
    }

    [Theory]
    [InlineData("{\"Theme\":\"future-theme\",\"Language\":\"../bad\",\"WorkspaceMode\":\"future-mode\"}")]
    [InlineData("{\"Theme\":null,\"Language\":null,\"WorkspaceMode\":null,\"CompactDensity\":null}")]
    [InlineData("{\"Theme\":42,\"Language\":false,\"WorkspaceMode\":{},\"CompactDensity\":\"true\"}")]
    [InlineData("{\"Theme\":[],\"Language\":{},\"WorkspaceMode\":[],\"CompactDensity\":[true]}")]
    public void UnknownOrMalformedPresentationPreferencesKeepValidDownloadSettings(string preferences)
    {
        using TempDirectory directory = new TempDirectory();
        string json = "{\"RecheckTimer\":120,\"MaxParallelDownloads\":7," + preferences[1..];
        File.WriteAllText(SettingsPath(directory), json);

        Config config = Config.LoadConfig(directory.Path);

        Assert.Null(config.LoadWarning);
        Assert.Equal(120, config.RecheckTimer);
        Assert.Equal(7, config.MaxParallelDownloads);
        Assert.Equal("Dark", config.Theme);
        Assert.Equal("en", config.Language);
        Assert.Equal("Barebones", config.WorkspaceMode);
        Assert.False(config.CompactDensity);
        Assert.Equal(json, File.ReadAllText(SettingsPath(directory)));
    }

    [Theory]
    [InlineData(" light ", " advanced ", " DE-de ", "Light", "Advanced", "de-DE")]
    [InlineData("DARK", "bareBONES", "en-US", "Dark", "Barebones", "en-US")]
    [InlineData("DARK", " simple ", "en-US", "Dark", "Simple", "en-US")]
    [InlineData("system", "unknown", "not_a_language", "System", "Barebones", "en")]
    public void PresentationPreferenceValuesNormalizeConservatively(string theme, string mode, string language,
        string expectedTheme, string expectedMode, string expectedLanguage)
    {
        Config config = new Config { Theme = theme, WorkspaceMode = mode, Language = language };

        config.Validate();

        Assert.Equal(expectedTheme, config.Theme);
        Assert.Equal(expectedMode, config.WorkspaceMode);
        Assert.Equal(expectedLanguage, config.Language);
    }

    [Theory]
    [InlineData("Barebones")]
    [InlineData("Simple")]
    [InlineData("Advanced")]
    public void ExplicitSavedWorkspaceModesSurviveLoadCloneCopyAndSave(string mode)
    {
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory), JsonSerializer.Serialize(new { WorkspaceMode = mode }));

        Config loaded = Config.LoadConfig(directory.Path);
        Config copied = new();
        copied.CopyFrom(loaded.Clone());
        copied.SaveConfig(directory.Path);

        Assert.Null(loaded.LoadWarning);
        Assert.Equal(mode, loaded.WorkspaceMode);
        Assert.Equal(mode, copied.WorkspaceMode);
        Assert.Equal(mode, Config.LoadConfig(directory.Path).WorkspaceMode);
    }

    [Fact]
    public void ReadingAndMediaPreferencesUseMigrationDefaultsAndRoundTrip()
    {
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory), "{\"RecheckTimer\":120}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal("Normal", loaded.ReadingFontSize);
        Assert.True(loaded.VideoAutoplay);
        Assert.False(loaded.VideoStartMuted);
        Assert.Equal(70, loaded.VideoVolume);
        Assert.True(loaded.ShowShortcutHelp);
        Assert.False(loaded.GalleryContextOpen);
        Assert.Equal("List", loaded.ArchiveThreadLayout);
        Assert.Equal(Config.ArchiveSplitWidthDefault, loaded.ArchiveSplitWidth);

        Config changed = loaded.Clone();
        changed.Theme = "System";
        changed.ReadingFontSize = "Large";
        changed.VideoAutoplay = false;
        changed.VideoStartMuted = true;
        changed.VideoVolume = 42;
        changed.ShowShortcutHelp = false;
        changed.GalleryContextOpen = true;
        changed.ArchiveThreadLayout = "Table";
        changed.ArchiveSplitWidth = 360;
        changed.SaveConfig();
        Config roundTrip = Config.LoadConfig(directory.Path);
        Assert.Equal("System", roundTrip.Theme);
        Assert.Equal("Large", roundTrip.ReadingFontSize);
        Assert.False(roundTrip.VideoAutoplay);
        Assert.True(roundTrip.VideoStartMuted);
        Assert.Equal(42, roundTrip.VideoVolume);
        Assert.False(roundTrip.ShowShortcutHelp);
        Assert.True(roundTrip.GalleryContextOpen);
        Assert.Equal("Table", roundTrip.ArchiveThreadLayout);
        Assert.Equal(360, roundTrip.ArchiveSplitWidth);
    }

    [Theory]
    [InlineData(270d, 330d)]     // the previous default reads as "never customised" and follows the new default
    [InlineData(300d, 300d)]     // any other saved width stays
    [InlineData(331d, 331d)]
    [InlineData(100d, 180d)]     // outside the limits: clamped
    [InlineData(5000d, 1200d)]
    public void ASavedArchiveListWidthKeepsItsValueAndOnlyThePreviousDefaultMovesToTheNewOne(double saved, double expected)
    {
        Assert.Equal(330d, Config.ArchiveSplitWidthDefault);
        Assert.Equal(180d, Config.ArchiveSplitWidthMinimum);
        Assert.Equal(1200d, Config.ArchiveSplitWidthMaximum);
        string width = saved.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (string json in new[]
        {
            "{\"ArchiveSplitWidth\":" + width + "}",
            "{\"LayoutProfiles\":{\"Barebones\":{\"ArchiveSplitWidth\":" + width + "}}}",
        })
        {
            using TempDirectory directory = new();
            File.WriteAllText(SettingsPath(directory), json);
            Assert.Equal(expected, Config.LoadConfig(directory.Path).ArchiveSplitWidth);
        }
    }

    [Fact]
    public void ARevisionOneFileKeepsA270ListWidthThroughLoadCloneCopyAndSaveWhileAnOldFileMovesOnceAndIsStampedOnSave()
    {
        // Astra W112-69 B §4: a newly selected 12 must survive restart, so Booru adds a second one-shot migration.
        Assert.Equal(Config.CurrentPreferenceDefaultsRevision, new Config().PreferenceDefaultsRevision);
        const string old = "{\"LayoutProfiles\":{\"Barebones\":{\"ArchiveSplitWidth\":270},\"Advanced\":{\"ArchiveSplitWidth\":270}}}";
        using (TempDirectory directory = new())
        {
            File.WriteAllText(SettingsPath(directory), old);
            Config loaded = Config.LoadConfig(directory.Path);
            Assert.Equal(Config.CurrentPreferenceDefaultsRevision, loaded.PreferenceDefaultsRevision);
            Assert.Equal(330d, loaded.GetLayoutProfile("Barebones").ArchiveSplitWidth);
            Assert.Equal(330d, loaded.GetLayoutProfile("Advanced").ArchiveSplitWidth);
            // The person drags it back to 270 (keyboard steps of 10): neither a clone nor a save nor the next load may move it again.
            loaded.GetLayoutProfile("Barebones").ArchiveSplitWidth = 270;
            Config copy = new();
            copy.CopyFrom(loaded.Clone());
            Assert.Equal(270d, loaded.Clone().GetLayoutProfile("Barebones").ArchiveSplitWidth);
            Assert.Equal(270d, copy.GetLayoutProfile("Barebones").ArchiveSplitWidth);
            loaded.SaveConfig();
            using (JsonDocument saved = JsonDocument.Parse(File.ReadAllText(SettingsPath(directory))))
                Assert.Equal(Config.CurrentPreferenceDefaultsRevision, saved.RootElement.GetProperty("PreferenceDefaultsRevision").GetInt32());
            Config again = Config.LoadConfig(directory.Path);
            Assert.Equal(270d, again.GetLayoutProfile("Barebones").ArchiveSplitWidth);
            Assert.Equal(330d, again.GetLayoutProfile("Advanced").ArchiveSplitWidth);
        }
        foreach (string json in new[]
        {
            "{\"PreferenceDefaultsRevision\":1,\"LayoutProfiles\":{\"Barebones\":{\"ArchiveSplitWidth\":270}}}",
            "{\"LayoutProfiles\":{\"Barebones\":{\"ArchiveSplitWidth\":270}},\"PreferenceDefaultsRevision\":1}",
        })
        {
            using TempDirectory directory = new();
            File.WriteAllText(SettingsPath(directory), json);
            Assert.Equal(270d, Config.LoadConfig(directory.Path).GetLayoutProfile("Barebones").ArchiveSplitWidth);
        }
    }

    [Fact]
    public void TheSettingsBoxOfThePanelSuggestionLimitReadsTheConfigConstants()
    {
        Assert.Equal((decimal)Config.QuickTagPanelSuggestionLimitMinimum, SettingsEditor.QuickTagPanelSuggestionLimitMinimum);
        Assert.Equal((decimal)Config.QuickTagPanelSuggestionLimitMaximum, SettingsEditor.QuickTagPanelSuggestionLimitMaximum);
    }

    [Fact]
    public void AnUnsavedArchiveListWidthIsTheNewDefaultAndAnExplicitChoiceOfThePreviousDefaultSurvivesTheSession()
    {
        using TempDirectory directory = new();
        Config config = Config.LoadConfig(directory.Path);
        Assert.Equal(Config.ArchiveSplitWidthDefault, config.ArchiveSplitWidth);
        config.ArchiveSplitWidth = Config.ArchiveSplitWidthPreviousDefault;
        Assert.Equal(Config.ArchiveSplitWidthPreviousDefault, config.ArchiveSplitWidth);
    }

    [Fact]
    public void MalformedNewPresentationPreferencesDoNotDiscardDownloadSettings()
    {
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory),
            "{\"RecheckTimer\":120,\"ReadingFontSize\":{},\"ArchiveThreadLayout\":null," +
            "\"VideoAutoplay\":null,\"ShowShortcutHelp\":[],\"VideoVolume\":\"loud\",\"ArchiveSplitWidth\":false}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(120, loaded.RecheckTimer);
        Assert.Equal("Normal", loaded.ReadingFontSize);
        Assert.Equal("List", loaded.ArchiveThreadLayout);
        Assert.True(loaded.VideoAutoplay);
        Assert.True(loaded.ShowShortcutHelp);
        Assert.Equal(70, loaded.VideoVolume);
        Assert.Equal(Config.ArchiveSplitWidthDefault, loaded.ArchiveSplitWidth);
    }

    [Fact]
    public void DirectViewGeometryColumnsAndExportFolderRoundTripWithoutEnteringSettingsDraft()
    {
        using TempDirectory directory = new();
        Config config = Config.LoadConfig(directory.Path);
        config.WindowWidth = 1100;
        config.WindowHeight = 720;
        config.WindowPositionX = -200;
        config.WindowPositionY = 80;
        config.WindowMaximized = true;
        config.ColumnWidths["archive.title"] = 320;
        config.LastExportDirectory = Path.Combine(directory.Path, "exports");
        Config draft = config.Clone();
        draft.WindowWidth = 900;
        draft.ColumnWidths["archive.title"] = 240;
        Assert.Equal(320, config.ColumnWidths["archive.title"]);
        config.SaveConfig();

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(1100, loaded.WindowWidth);
        Assert.Equal(720, loaded.WindowHeight);
        Assert.Equal(-200, loaded.WindowPositionX);
        Assert.Equal(80, loaded.WindowPositionY);
        Assert.True(loaded.WindowMaximized);
        Assert.Equal(320, loaded.ColumnWidths["archive.title"]);
        Assert.Equal(config.LastExportDirectory, loaded.LastExportDirectory);
        Assert.False(Directory.Exists(config.LastExportDirectory));
    }

    [Theory]
    [InlineData("Tiles", "List")]
    [InlineData("Table", "Table")]
    [InlineData("List", "List")]
    public void ArchivedThreadLayoutMigratesToSupportedViews(string stored, string expected)
    {
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory), "{\"ArchiveThreadLayout\":\"" + stored + "\"}");
        Assert.Equal(expected, Config.LoadConfig(directory.Path).ArchiveThreadLayout);
    }

    [Fact]
    public void PresentationProfilesRemainIndependentAcrossModeSwitchAndRestart()
    {
        using TempDirectory directory = new();
        Config config = Config.LoadConfig(directory.Path);
        config.WorkspaceMode = "Barebones";
        config.ColumnWidths["ThreadsDataGrid.Title"] = 260;
        config.ColumnVisibility["ThreadsDataGrid.Status"] = false;
        config.ColumnOrder["ThreadsDataGrid.Title"] = 2;
        config.ArchiveThreadLayout = "Table";
        config.ArchiveSplitWidth = 380;
        config.ArchiveMediaTiles = false;
        config.CompactDensity = true;
        config.ReadingFontSize = "Large";
        config.WorkspaceMode = "Simple";
        Assert.Empty(config.ColumnWidths);
        Assert.Empty(config.ColumnVisibility);
        Assert.Empty(config.ColumnOrder);
        Assert.Equal("List", config.ArchiveThreadLayout);
        Assert.Equal(Config.ArchiveSplitWidthDefault, config.ArchiveSplitWidth);
        Assert.True(config.ArchiveMediaTiles);
        Assert.False(config.CompactDensity);
        Assert.Equal("Normal", config.ReadingFontSize);
        config.ColumnWidths["ThreadsDataGrid.Title"] = 420;
        config.SaveConfig();

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal("Simple", loaded.WorkspaceMode);
        Assert.Equal(420, loaded.ColumnWidths["ThreadsDataGrid.Title"]);
        loaded.WorkspaceMode = "Barebones";
        Assert.Equal(260, loaded.ColumnWidths["ThreadsDataGrid.Title"]);
        Assert.False(loaded.ColumnVisibility["ThreadsDataGrid.Status"]);
        Assert.Equal(2, loaded.ColumnOrder["ThreadsDataGrid.Title"]);
        Assert.Equal("Table", loaded.ArchiveThreadLayout);
        Assert.Equal(380, loaded.ArchiveSplitWidth);
        Assert.False(loaded.ArchiveMediaTiles);
        Assert.True(loaded.CompactDensity);
        Assert.Equal("Large", loaded.ReadingFontSize);
        loaded.WorkspaceMode = "Advanced";
        Assert.Empty(loaded.ColumnWidths);
    }

    [Fact]
    public void OldPresentationSettingsMigrateOnlyIntoSelectedMode()
    {
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory),
            "{\"WorkspaceMode\":\"Advanced\",\"CompactDensity\":true,\"ArchiveThreadLayout\":\"Table\"," +
            "\"ColumnWidths\":{\"ThreadsDataGrid.Title\":333}}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.True(loaded.CompactDensity);
        Assert.Equal("Table", loaded.ArchiveThreadLayout);
        Assert.Equal(333, loaded.ColumnWidths["ThreadsDataGrid.Title"]);
        loaded.WorkspaceMode = "Simple";
        Assert.False(loaded.CompactDensity);
        Assert.Equal("List", loaded.ArchiveThreadLayout);
        Assert.Empty(loaded.ColumnWidths);
    }

    [Fact]
    public void SettingsMergePreservesDirectProfileChangesInSelectedAndOtherModes()
    {
        Config current = new();
        Config draft = current.Clone();
        current.ColumnWidths["ThreadsDataGrid.Title"] = 320;
        current.WorkspaceMode = "Advanced";
        current.ColumnWidths["ThreadsDataGrid.Title"] = 600;
        draft.WorkspaceMode = "Simple";
        current.CopySettingsFieldsFrom(draft);
        Assert.Equal("Simple", current.WorkspaceMode);
        current.WorkspaceMode = "Barebones";
        Assert.Equal(320, current.ColumnWidths["ThreadsDataGrid.Title"]);
        current.WorkspaceMode = "Advanced";
        Assert.Equal(600, current.ColumnWidths["ThreadsDataGrid.Title"]);
    }

    [Fact]
    public void ProfileDataWinsOverLegacyFieldsRegardlessOfJsonOrderAndNullMapsRecover()
    {
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory),
            "{\"WorkspaceMode\":\"Simple\",\"LayoutProfiles\":{\"Simple\":{" +
            "\"ColumnWidths\":null,\"ColumnVisibility\":null,\"ColumnOrder\":null," +
            "\"ArchiveThreadLayout\":\"Table\",\"CompactDensity\":true}}," +
            "\"ArchiveThreadLayout\":\"List\",\"CompactDensity\":false}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal("Table", loaded.ArchiveThreadLayout);
        Assert.True(loaded.CompactDensity);
        Assert.Empty(loaded.ColumnWidths);
        Assert.Empty(loaded.ColumnVisibility);
        Assert.Empty(loaded.ColumnOrder);
    }

    [Fact]
    public void SettingsDraftAppliesPresentationEditsToTheModeActuallyEdited()
    {
        Config current = new();
        Config draft = current.Clone();
        draft.WorkspaceMode = "Advanced";
        draft.CompactDensity = true;
        draft.ReadingFontSize = "Large";
        current.CopySettingsFieldsFrom(draft);
        Assert.Equal("Advanced", current.WorkspaceMode);
        Assert.True(current.CompactDensity);
        Assert.Equal("Large", current.ReadingFontSize);
        current.WorkspaceMode = "Barebones";
        Assert.False(current.CompactDensity);
        Assert.Equal("Normal", current.ReadingFontSize);
    }

    [Fact]
    public void TheInspectorDockWidthClampsBetweenTheSplitterBounds()
    {
        // Tom 05.12.2026 (ux-fable-details-actions): 600 instead of 520, so the German details row fits every label;
        // the splitter's column bounds (MainWindow.Presentation) and the saved width clamp to the same three numbers.
        // MR-06 (Tom 06.12.2026): the maximum grows to 720 for the mini-reader; 560 is the wide double-click step.
        Assert.Equal((288.0, 320.0, 720.0, 560.0), (Config.DownloadsInspectorDockWidthMinimum, Config.DownloadsInspectorDockWidthDefault,
            Config.DownloadsInspectorDockWidthMaximum, Config.DownloadsInspectorDockWidthWide));
        Config config = new();
        config.DownloadsInspectorDockWidth = 9_999;
        Assert.Equal(720, config.DownloadsInspectorDockWidth);
        config.DownloadsInspectorDockWidth = 0;
        Assert.Equal(288, config.DownloadsInspectorDockWidth);
        Assert.Equal(320, new Config { DownloadsInspectorDockWidth = double.NaN }.DownloadsInspectorDockWidth);
        Assert.Equal(320, new Config { DownloadsInspectorDockWidth = double.PositiveInfinity }.DownloadsInspectorDockWidth);
    }

    // ---- Bottom dock (BD-02): the three limits are settings; the state each view remembers is a view preference -----------------

    [Fact]
    public void BottomDockLimitsMatchTheDockPlanRangesAndDriveTheLimitsTheHostConsumes()
    {
        Assert.Equal((280, 160, 600), (Config.BottomDockDefaultHeightDefault, Config.BottomDockDefaultHeightMinimum, Config.BottomDockDefaultHeightMaximum));
        Assert.Equal((120, 96, 240), (Config.BottomDockMinHeightDefault, Config.BottomDockMinHeightMinimum, Config.BottomDockMinHeightMaximum));
        Assert.Equal((70, 40, 85), (Config.BottomDockMaxHeightPercentDefault, Config.BottomDockMaxHeightPercentMinimum, Config.BottomDockMaxHeightPercentMaximum));
        // The settings page, the validation and the dock plan of BD-01 share the numbers: a change on one side fails here.
        Assert.Equal(BottomDockLimits.DefaultHeightDefault, (double)Config.BottomDockDefaultHeightDefault);
        Assert.Equal(BottomDockLimits.DefaultHeightMin, (double)Config.BottomDockDefaultHeightMinimum);
        Assert.Equal(BottomDockLimits.DefaultHeightMax, (double)Config.BottomDockDefaultHeightMaximum);
        Assert.Equal(BottomDockLimits.MinHeightDefault, (double)Config.BottomDockMinHeightDefault);
        Assert.Equal(BottomDockLimits.MinHeightMin, (double)Config.BottomDockMinHeightMinimum);
        Assert.Equal(BottomDockLimits.MinHeightMax, (double)Config.BottomDockMinHeightMaximum);
        Assert.Equal(BottomDockLimits.MaxHeightPercentDefault, Config.BottomDockMaxHeightPercentDefault);
        Assert.Equal(BottomDockLimits.MaxHeightPercentMin, Config.BottomDockMaxHeightPercentMinimum);
        Assert.Equal(BottomDockLimits.MaxHeightPercentMax, Config.BottomDockMaxHeightPercentMaximum);
        Assert.Equal(BottomDockLimits.Default, new Config().GetBottomDockLimits());
        Config custom = new() { BottomDockDefaultHeight = 400, BottomDockMinHeight = 150, BottomDockMaxHeightPercent = 50 };
        Assert.Equal(new BottomDockLimits(400, 150, 50), custom.GetBottomDockLimits());
    }

    [Theory]
    [InlineData(160, 96, 40)]
    [InlineData(280, 120, 70)]
    [InlineData(600, 240, 85)]
    [InlineData(300, 240, 60)]
    public void BottomDockLimitsSurviveCloneBothCopiesAndPersistence(int defaultHeight, int minHeight, int percent)
    {
        using TempDirectory directory = new();
        Config source = new()
        {
            BottomDockDefaultHeight = defaultHeight, BottomDockMinHeight = minHeight, BottomDockMaxHeightPercent = percent,
            DownloadPath = Path.Combine(directory.Path, "downloads")
        };
        Config cloned = source.Clone();
        Config copied = new(); copied.CopyFrom(cloned);
        Config settings = new(); settings.CopySettingsFieldsFrom(cloned);
        foreach (Config candidate in new[] { cloned, copied, settings })
        {
            Assert.Equal((defaultHeight, minHeight, percent), (candidate.BottomDockDefaultHeight, candidate.BottomDockMinHeight, candidate.BottomDockMaxHeightPercent));
            Assert.Equal(new BottomDockLimits(defaultHeight, minHeight, percent), candidate.GetBottomDockLimits());
        }
        source.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal((defaultHeight, minHeight, percent), (loaded.BottomDockDefaultHeight, loaded.BottomDockMinHeight, loaded.BottomDockMaxHeightPercent));
    }

    [Theory]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockDefaultHeight\":100}", 160, 120, 70)]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockDefaultHeight\":900}", 600, 120, 70)]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockMinHeight\":50}", 280, 96, 70)]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockMinHeight\":900}", 280, 240, 70)]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockMaxHeightPercent\":10}", 280, 120, 40)]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockMaxHeightPercent\":99}", 280, 120, 85)]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockDefaultHeight\":160,\"BottomDockMinHeight\":240}", 240, 240, 70)]
    public void StoredBottomDockLimitsOutsideTheirRangeLoadClampedAndKeepUnrelatedSettings(string json, int defaultHeight, int minHeight, int percent)
    {
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory), json);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal((defaultHeight, minHeight, percent), (loaded.BottomDockDefaultHeight, loaded.BottomDockMinHeight, loaded.BottomDockMaxHeightPercent));
        Assert.Equal(120, loaded.RecheckTimer);
        loaded.Validate();
    }

    [Theory]
    [InlineData(159, 120, 70, nameof(Config.BottomDockDefaultHeight))]
    [InlineData(601, 120, 70, nameof(Config.BottomDockDefaultHeight))]
    [InlineData(280, 95, 70, nameof(Config.BottomDockMinHeight))]
    [InlineData(280, 241, 70, nameof(Config.BottomDockMinHeight))]
    [InlineData(280, 120, 39, nameof(Config.BottomDockMaxHeightPercent))]
    [InlineData(280, 120, 86, nameof(Config.BottomDockMaxHeightPercent))]
    // The default height is what Enter, a double-click on the grip and a new profile use: it cannot lie below the minimum height.
    [InlineData(200, 240, 70, nameof(Config.BottomDockDefaultHeight))]
    public void EditedBottomDockLimitsAreRejectedInsteadOfSilentlyClamped(int defaultHeight, int minHeight, int percent, string field)
    {
        Config candidate = new() { BottomDockDefaultHeight = defaultHeight, BottomDockMinHeight = minHeight, BottomDockMaxHeightPercent = percent };
        var error = Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate);
        Assert.Equal(field, error.ParamName);
        Assert.Equal((defaultHeight, minHeight, percent), (candidate.BottomDockDefaultHeight, candidate.BottomDockMinHeight, candidate.BottomDockMaxHeightPercent));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config().CopyFrom(candidate));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config().CopySettingsFieldsFrom(candidate));
    }

    [Fact]
    public void ViewsStartInTheirDefaultDockStateUntilSomethingIsRemembered()
    {
        Config config = new() { BottomDockDefaultHeight = 360 };
        Assert.Empty(config.BottomDockViews);
        Assert.Equal(new BottomDockViewState(DockMode.Hidden, 360, null), config.GetBottomDockState(BottomDockViewKind.Downloads));
        foreach (BottomDockViewKind view in new[] { BottomDockViewKind.Archive, BottomDockViewKind.Media, BottomDockViewKind.Gallery })
            Assert.Equal(new BottomDockViewState(DockMode.Rail, 360, null), config.GetBottomDockState(view));
    }

    [Theory]
    [InlineData(false, (int)DockMode.Hidden)]
    [InlineData(true, (int)DockMode.Pinned)]
    public void LegacyDownloadsDefaultIsHiddenAndAnExplicitHalfDockSurvives(bool explicitChoice, int expectedMode)
    {
        using TempDirectory directory = new();
        string downloads = explicitChoice ? """ ,"Downloads":{"Mode":"Pinned","Height":280,"TabId":"posts"} """ : "";
        File.WriteAllText(SettingsPath(directory),
            """{"BottomDockViews":{"Archive":{"Mode":"Full","Height":320,"TabId":"media"}""" + downloads + "}}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal((DockMode)expectedMode, loaded.GetBottomDockState(BottomDockViewKind.Downloads).Mode);
        Assert.Equal(new BottomDockViewState(DockMode.Full, 320, "media"), loaded.GetBottomDockState(BottomDockViewKind.Archive));
        loaded.SaveConfig(directory.Path);
        Assert.Equal((DockMode)expectedMode, Config.LoadConfig(directory.Path).GetBottomDockState(BottomDockViewKind.Downloads).Mode);
    }

    [Theory]
    [InlineData((int)DockMode.Pinned, (int)DockMode.Pinned)]
    [InlineData((int)DockMode.Rail, (int)DockMode.Rail)]
    [InlineData((int)DockMode.Hidden, (int)DockMode.Hidden)]
    [InlineData((int)DockMode.Full, (int)DockMode.Full)]
    // The overlay is transient and rests on the rail; it is never a remembered state of its own.
    [InlineData((int)DockMode.AutoHide, (int)DockMode.Rail)]
    public void RememberedDockStatesRoundTripAndTheOverlayRestsOnTheRail(int capturedValue, int rememberedValue)
    {
        DockMode captured = (DockMode)capturedValue;
        DockMode remembered = (DockMode)rememberedValue;
        Config config = new();
        config.SetBottomDockState(BottomDockViewKind.Gallery, new BottomDockViewState(captured, 280, "media"));
        Assert.Equal(new BottomDockViewState(remembered, 280, "media"), config.GetBottomDockState(BottomDockViewKind.Gallery));
        Assert.Equal(remembered, config.Clone().GetBottomDockState(BottomDockViewKind.Gallery).Mode);
    }

    [Fact]
    public void RememberedBottomDockStateRoundTripsPerViewThroughCloneSaveAndReload()
    {
        using TempDirectory directory = new();
        Config config = new() { DownloadPath = Path.Combine(directory.Path, "media"), BottomDockMinHeight = 140 };
        config.SetBottomDockState(BottomDockViewKind.Downloads, new BottomDockViewState(DockMode.Pinned, 328.5, "posts"));
        config.SetBottomDockState(BottomDockViewKind.Archive, new BottomDockViewState(DockMode.Hidden, 280, "media"));
        config.SetBottomDockState(BottomDockViewKind.Media, new BottomDockViewState(DockMode.Rail, 180.25, null));
        config.SetBottomDockState(BottomDockViewKind.Gallery, new BottomDockViewState(DockMode.Full, 400, "answers"));

        static void AssertRemembered(Config candidate)
        {
            Assert.Equal(new BottomDockViewState(DockMode.Pinned, 328.5, "posts"), candidate.GetBottomDockState(BottomDockViewKind.Downloads));
            Assert.Equal(new BottomDockViewState(DockMode.Hidden, 280, "media"), candidate.GetBottomDockState(BottomDockViewKind.Archive));
            Assert.Equal(new BottomDockViewState(DockMode.Rail, 180.25, null), candidate.GetBottomDockState(BottomDockViewKind.Media));
            Assert.Equal(new BottomDockViewState(DockMode.Full, 400, "answers"), candidate.GetBottomDockState(BottomDockViewKind.Gallery));
        }

        AssertRemembered(config);
        AssertRemembered(config.Clone());
        Config copied = new();
        copied.CopyFrom(config);
        AssertRemembered(copied);
        config.Validate();
        config.SaveConfig(directory.Path);

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        AssertRemembered(loaded);
        // The saved document stays readable: one small object per view, keyed by the view's name.
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(SettingsPath(directory)));
        JsonElement views = document.RootElement.GetProperty("BottomDockViews");
        Assert.Equal(new[] { "Archive", "Downloads", "Gallery", "Media" }, views.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal("Pinned", views.GetProperty("Downloads").GetProperty("Mode").GetString());
        Assert.Equal(328.5, views.GetProperty("Downloads").GetProperty("Height").GetDouble());
        Assert.Equal("posts", views.GetProperty("Downloads").GetProperty("TabId").GetString());
        Assert.Equal(JsonValueKind.Null, views.GetProperty("Media").GetProperty("TabId").ValueKind);
    }

    [Fact]
    public void ASettingsDraftChangesTheLimitsAndLeavesTheRememberedDockStateAlone()
    {
        Config live = new();
        live.SetBottomDockState(BottomDockViewKind.Downloads, new BottomDockViewState(DockMode.Pinned, 300, "posts"));
        Config draft = live.Clone();
        // The view moved on while the settings were open.
        live.SetBottomDockState(BottomDockViewKind.Downloads, new BottomDockViewState(DockMode.Pinned, 450, "media"));
        draft.BottomDockDefaultHeight = 400;
        draft.BottomDockMaxHeightPercent = 50;
        live.CopySettingsFieldsFrom(draft);
        Assert.Equal((400, 120, 50), (live.BottomDockDefaultHeight, live.BottomDockMinHeight, live.BottomDockMaxHeightPercent));
        Assert.Equal(new BottomDockViewState(DockMode.Pinned, 450, "media"), live.GetBottomDockState(BottomDockViewKind.Downloads));
        Assert.Equal(300, draft.GetBottomDockState(BottomDockViewKind.Downloads).Height);
    }

    [Fact]
    public void AViewPreferencePatchOfOneDockValueReachesTheLiveSettingsThroughCopyFrom()
    {
        // SaveViewPreferencesAsync writes a changed JSON path into a serialized copy and CopyFrom's the result back.
        Config live = new();
        live.SetBottomDockState(BottomDockViewKind.Downloads, new BottomDockViewState(DockMode.Pinned, 300, "posts"));
        live.SetBottomDockState(BottomDockViewKind.Archive, new BottomDockViewState(DockMode.Rail, 200, null));
        JsonObject document = (JsonObject)JsonSerializer.SerializeToNode(live, ConfigJsonContext.Default.Config)!;
        document["BottomDockViews"]!["Downloads"]!["Height"] = 352.5;
        live.CopyFrom(document.Deserialize(ConfigJsonContext.Default.Config)!);
        Assert.Equal(new BottomDockViewState(DockMode.Pinned, 352.5, "posts"), live.GetBottomDockState(BottomDockViewKind.Downloads));
        Assert.Equal(new BottomDockViewState(DockMode.Rail, 200, null), live.GetBottomDockState(BottomDockViewKind.Archive));
    }

    [Theory]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockViews\":null}")]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockViews\":5}")]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockViews\":[]}")]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockViews\":\"x\"}")]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockViews\":{\"Downloads\":\"half\"}}")]
    // A state this version does not know is not remembered: the view keeps its default state.
    [InlineData("{\"RecheckTimer\":120,\"BottomDockViews\":{\"Downloads\":{\"Mode\":\"Hover\"}}}")]
    [InlineData("{\"RecheckTimer\":120,\"BottomDockViews\":{\"\":{\"Mode\":\"Rail\"}}}")]
    public void DamagedBottomDockStateIsDroppedAndNeverDiscardsValidSettings(string json)
    {
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory), json);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(120, loaded.RecheckTimer);
        Assert.Empty(loaded.BottomDockViews);
        Assert.Equal(DockMode.Hidden, loaded.GetBottomDockState(BottomDockViewKind.Downloads).Mode);
        loaded.Validate();
    }

    [Theory]
    [InlineData("{\"Mode\":\"Pinned\",\"Height\":\"tall\",\"TabId\":7}", (int)DockMode.Pinned, 280, null)]
    [InlineData("{\"Mode\":\"Pinned\",\"Height\":-5}", (int)DockMode.Pinned, 280, null)]
    [InlineData("{\"Mode\":\"Pinned\",\"Height\":1e300}", (int)DockMode.Pinned, 4096, null)]
    [InlineData("{\"Mode\":\"Rail\",\"TabId\":\"posts\"}", (int)DockMode.Rail, 280, "posts")]
    [InlineData("{\"Mode\":\"Full\",\"TabId\":\"\"}", (int)DockMode.Full, 280, null)]
    public void PartiallyReadableDockEntriesRememberWhatCanBeRead(string entry, int modeValue, double height, string? tabId)
    {
        DockMode mode = (DockMode)modeValue;
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory), "{\"RecheckTimer\":120,\"BottomDockViews\":{\"Media\":" + entry + "}}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        // No usable height: the default height (280) applies; the other views are not remembered at all.
        Assert.Equal(new BottomDockViewState(mode, height, tabId), loaded.GetBottomDockState(BottomDockViewKind.Media));
        Assert.Equal(DockMode.Hidden, loaded.GetBottomDockState(BottomDockViewKind.Downloads).Mode);
        loaded.Validate();
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"Height\":null")]
    [InlineData(",\"Height\":\"tall\"")]
    [InlineData(",\"Height\":0")]
    [InlineData(",\"Height\":-1")]
    [InlineData(",\"Height\":1e999")]
    public void DamagedHeightKeepsDownloadsHiddenAndRetainsTheSelectedTabAcrossSaves(string height)
    {
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory),
            "{\"RecheckTimer\":120,\"BottomDockViews\":{\"Downloads\":{\"Mode\":\"Hidden\",\"TabId\":\"media\""
            + height + "}},\"BottomDockDefaultHeight\":410}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(new BottomDockViewState(DockMode.Hidden, 410, "media"), loaded.GetBottomDockState(BottomDockViewKind.Downloads));
        loaded.Validate();

        loaded.BottomDockDefaultHeight = 450;
        loaded.SaveConfig(directory.Path);
        Config reopened = Config.LoadConfig(directory.Path);
        Assert.Equal(new BottomDockViewState(DockMode.Hidden, 450, "media"), reopened.GetBottomDockState(BottomDockViewKind.Downloads));
    }

    [Fact]
    public void UnknownViewEntriesAreKeptForNewerVersionsAndInvalidStateCannotBeSaved()
    {
        using TempDirectory directory = new();
        File.WriteAllText(SettingsPath(directory),
            "{\"RecheckTimer\":120,\"BottomDockViews\":{\"Reader\":{\"Mode\":\"Pinned\",\"Height\":300}}}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal("Pinned", loaded.BottomDockViews["Reader"].Mode);
        Assert.Equal(DockMode.Hidden, loaded.GetBottomDockState(BottomDockViewKind.Downloads).Mode);
        loaded.SaveConfig(directory.Path);
        Assert.Equal("Pinned", Config.LoadConfig(directory.Path).BottomDockViews["Reader"].Mode);

        Config invalid = new();
        // The dictionary is public: Validate is the gate for what bypassed SetBottomDockState.
        invalid.BottomDockViews["Downloads"] = new BottomDockViewPreference("Hover", 280, null);
        Assert.Throws<InvalidDataException>(invalid.Validate);
        invalid.BottomDockViews["Downloads"] = new BottomDockViewPreference("Pinned", double.NaN, null);
        Assert.Throws<InvalidDataException>(invalid.Validate);
        invalid.BottomDockViews["Downloads"] = new BottomDockViewPreference("Pinned", 280, "tab\nid");
        Assert.Throws<InvalidDataException>(invalid.Validate);
        invalid.BottomDockViews["Downloads"] = new BottomDockViewPreference("Pinned", 280, new string('x', 65));
        Assert.Throws<InvalidDataException>(invalid.Validate);

        // An assigned dictionary keeps what can be saved and drops the rest; null never reaches the settings.
        invalid.BottomDockViews = new Dictionary<string, BottomDockViewPreference>
        {
            ["Downloads"] = new BottomDockViewPreference("Pinned", 280, "posts"),
            ["bad key"] = new BottomDockViewPreference("Rail", 200, null),
            [string.Empty] = new BottomDockViewPreference("Rail", 200, null)
        };
        Assert.Equal("Pinned", invalid.BottomDockViews["Downloads"].Mode);
        Assert.False(invalid.BottomDockViews.ContainsKey("bad key"));
        Assert.False(invalid.BottomDockViews.ContainsKey(string.Empty));
        invalid.Validate();
        invalid.BottomDockViews = null!;
        Assert.Empty(invalid.BottomDockViews);
    }

    [Fact]
    public void TheInspectorDockWidthSurvivesSaveReloadAndPortableExportAtTheNewMaximum()
    {
        using TempDirectory directory = new();
        Config live = Config.LoadConfig(directory.Path);
        live.DownloadsInspectorDockWidth = 720;
        live.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(720, loaded.DownloadsInspectorDockWidth);
        var portable = SettingsTransfer.Export(loaded, "1.2.0");
        Assert.Equal(720, portable[nameof(Config.DownloadsInspectorDockWidth)]!.GetValue<double>());
    }

    [Fact]
    public void TheSplitterDoubleClickAlternatesTheDefaultAndWideDockWidths()
    {
        Assert.Equal(560, MainWindow.NextInspectorDockWidth(320));
        Assert.Equal(320, MainWindow.NextInspectorDockWidth(560));
        // A dragged width that is neither step widens to the reading step first, then alternates.
        Assert.Equal(560, MainWindow.NextInspectorDockWidth(400));
        Assert.Equal(560, MainWindow.NextInspectorDockWidth(720));
        Assert.Equal(560, MainWindow.NextInspectorDockWidth(288));
        // A width within half a pixel of Wide counts as Wide, so a dragged 559.8 still toggles back.
        Assert.Equal(320, MainWindow.NextInspectorDockWidth(559.8));
    }
}
