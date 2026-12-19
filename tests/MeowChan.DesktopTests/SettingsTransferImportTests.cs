using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsTransferImportTests : IDisposable
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    public SettingsTransferImportTests() => ResetLanguage();
    public void Dispose() => ResetLanguage();

    private static void ResetLanguage()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void OldPortableColumnsWidthIsIgnoredWhileKnownFieldsAreImported()
    {
        JsonObject oldExport = SettingsTransfer.Export(new Config { Language = "de" });
        oldExport["SettingsColumnsWidth"] = 1640;
        Config imported = Assert.IsType<Config>(SettingsTransfer.TryImport(oldExport.ToJsonString()).Settings);
        Assert.Equal("de", imported.Language);
        Assert.Null(SettingsTransfer.Export(imported)["SettingsColumnsWidth"]);
        Assert.Null(SettingsTransfer.TryImport("""{"SettingsColumnsWidth":1640}""").Settings);
    }

    [Fact]
    public void DiscardRestoresTheMascotModeAndLicenseBeforeAnUnrelatedSave() => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using TempDirectory downloads = new();
        Config live = new() { DownloadPath = downloads.Path, MascotMode = Config.MascotModeBuiltin, MascotLicense = "Confirmed license" };
        Config? saved = null;
        using SettingsEditor editor = new(live, candidate =>
        {
            saved = candidate;
            return Task.CompletedTask;
        }) { IsAvailable = true };
        editor.SelectedMascotMode = editor.MascotModeChoices.Single(choice => choice.Value == Config.MascotModeHidden);
        editor.MascotLicense = "Unsaved license";
        editor.CancelChanges();
        Assert.Equal(Config.MascotModeBuiltin, editor.SelectedMascotMode?.Value);
        Assert.Equal("Confirmed license", editor.MascotLicense);

        editor.ShowShortcutHelp = !editor.ShowShortcutHelp;
        editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => saved != null && !editor.IsBusy, "settings saved");
        Config persisted = Assert.IsType<Config>(saved);
        Assert.Equal(Config.MascotModeBuiltin, persisted.MascotMode);
        Assert.Equal("Confirmed license", persisted.MascotLicense);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportedLayoutAndArchiveValuesSurviveSaveAndRespectMissingKeys(bool legacy) => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using TempDirectory downloads = new();
        Config live = new()
        {
            DownloadPath = downloads.Path,
            ArchiveThreadListHidden = true,
            DownloadsInspectorDockWidth = 500,
            MediaSidebarPostExpanded = false,
        };
        Config source = live.Clone();
        source.ThreadPreviewPlacement = ThreadPreviewPlacement.Left;
        source.DownloadsLayoutLocked = source.MediaLayoutLocked = source.ReaderMediaSidebarLayoutLocked = true;
        source.TaggingPanelLayoutLocked = source.BooruMediaSidebarLayoutLocked = true;
        source.DownloadsPanelDrag = source.MediaPanelDrag = false;
        source.TaggingPanelStageWidth = 480;
        source.ArchiveThreadListRight = true;
        source.ArchiveIndexRetryMaxSeconds = 24;
        source.ArchiveInventoryCacheKiB = 0;
        source.DownloadsInspectorDockWidth = null;

        JsonObject portable = SettingsTransfer.Export(source, "1.2.0");
        // These two values are emitted by the parallel export fix.
        portable[nameof(Config.InspectorSplitFacts)] = true;
        portable[nameof(Config.MediaSidebarPostExpanded)] = true;
        portable.Remove(nameof(Config.ArchiveThreadListHidden));
        if (legacy)
        {
            portable.Remove(nameof(Config.DownloadsInspectorDockWidth));
            portable.Remove(nameof(Config.MediaSidebarPostExpanded));
            portable.Remove(nameof(Config.ArchiveInventoryCacheKiB));
        }

        int saves = 0;
        using SettingsEditor editor = new(live, candidate =>
        {
            live.CopySettingsFieldsFrom(candidate.Clone());
            return Task.CompletedTask;
        }) { IsAvailable = true };
        editor.Saved += (_, _) => saves++;
        Button save = editor.FindControl<Button>("SaveSettingsButton")!;
        Config imported = Assert.IsType<Config>(SettingsTransfer.TryImport(portable.ToJsonString()).Settings);
        editor.LoadPortableSettingsIntoDraft(imported);
        Assert.True(editor.HasUnsavedChanges);
        Assert.False(live.DownloadsLayoutLocked);
        Assert.False(live.InspectorSplitFacts);
        Assert.True(live.MediaPanelDrag);

        editor.CancelChanges();
        Assert.False(editor.HasUnsavedChanges);
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => saves == 1 && !editor.IsBusy, "settings saved after discarding import");
        Assert.False(live.DownloadsLayoutLocked);
        Assert.False(live.InspectorSplitFacts);
        editor.LoadPortableSettingsIntoDraft(imported);
        int previousCacheKiB = live.ArchiveInventoryCacheKiB;
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => saves == 2 && !editor.IsBusy, "imported layout and archive settings saved");

        Assert.Equal(ThreadPreviewPlacement.Left, live.ThreadPreviewPlacement);
        Assert.True(live.DownloadsLayoutLocked);
        Assert.True(live.MediaLayoutLocked);
        Assert.True(live.ReaderMediaSidebarLayoutLocked);
        Assert.True(live.TaggingPanelLayoutLocked);
        Assert.True(live.BooruMediaSidebarLayoutLocked);
        Assert.False(live.DownloadsPanelDrag);
        Assert.False(live.MediaPanelDrag);
        Assert.Equal(480, live.TaggingPanelStageWidth);
        Assert.True(live.ArchiveThreadListHidden);
        Assert.True(live.ArchiveThreadListRight);
        Assert.True(live.InspectorSplitFacts);
        Assert.Equal(!legacy, live.MediaSidebarPostExpanded);
        Assert.Equal(legacy ? 500d : (double?)null, live.DownloadsInspectorDockWidth);
        Assert.Equal(24, live.ArchiveIndexRetryMaxSeconds);
        Assert.Equal(legacy ? previousCacheKiB : 0, live.ArchiveInventoryCacheKiB);

        live.DownloadsLayoutLocked = false;
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => saves == 3 && !editor.IsBusy, "unrelated settings saved");
        Assert.False(live.DownloadsLayoutLocked);
    });

    [Fact]
    public void ExportedSettingsImportIntoDraftOnlyAndDiscardRestoresSavedConfig() => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        FooterLayout importedFooter = FooterLayout.Default
            .Move("navigation.sources", -2)
            .WithVisible("navigation.booru", true)
            .WithVisible("navigation.archive", false);
        ShortcutBindingsSection importedShortcuts = new ShortcutBindingsSection()
            .WithSingleKeyShortcuts(false)
            .Set("navigation.about", [ShortcutGesture.Parse("Primary+Shift+F12")]);

        using TempDirectory importedRoot = new();
        using TempDirectory savedRoot = new();
        Config exportedSource = new()
        {
            DownloadPath = importedRoot.Path,
            RecheckTimer = 185,
            Theme = "Light",
            Language = "de",
            FooterPages = importedFooter.ToStored(),
            ShortcutBindings = importedShortcuts,
        };
        byte[] exportedBytes = Encoding.UTF8.GetBytes(SettingsTransfer.Export(exportedSource, "1.2.0").ToJsonString());

        SettingsImportResult domainResult = SettingsTransfer.TryImport(exportedBytes);
        Assert.True(domainResult.IsSuccess);
        Assert.Equal(SettingsImportError.None, domainResult.Error);
        Assert.Empty(domainResult.SkippedPaths);
        Assert.Equal(importedRoot.Path, domainResult.Settings!.DownloadPath);
        Assert.Equal(185, domainResult.Settings.RecheckTimer);
        Assert.Equal("Light", domainResult.Settings.Theme);
        Assert.Equal(importedFooter, domainResult.Settings.FooterLayout);
        Assert.False(domainResult.Settings.ShortcutBindings.SingleKeyShortcuts);
        Assert.True(domainResult.Settings.ShortcutBindings.HasOverride("navigation.about"));

        Config saved = new()
        {
            DownloadPath = savedRoot.Path,
            RecheckTimer = 60,
            Theme = "Dark",
            Language = "en",
            FooterPages = FooterLayout.Default.ToStored(),
            ShortcutBindings = new ShortcutBindingsSection(),
        };
        int commits = 0;
        using SettingsEditor editor = new(saved, _ => { commits++; return Task.CompletedTask; });
        using ImportMemoryFile file = new(exportedBytes);
        OpenProvider provider = new() { Result = Task.FromResult<IReadOnlyList<IStorageFile>>([file]) };

        BooruComponentDispatcher.Wait(editor.ImportSettingsIntoDraftAsync(provider).WaitAsync(Watchdog));

        Assert.False(editor.HasError, editor.ErrorMessage);
        Assert.Null(editor.ErrorDetails);
        Assert.False(editor.IsBusy);
        Assert.Equal(Texts.T("settings.transfer.imported"), editor.StatusMessage);
        Assert.Equal(1, provider.Calls);
        Assert.Equal(1, file.ReadCalls);
        Assert.Null(file.ReadContext);
        Assert.Equal(1, file.DisposeCalls);
        Assert.Null(file.DisposeContext);
        Assert.Equal(0, commits);

        // Draft reflects the imported portable settings.
        Assert.Equal(importedRoot.Path, editor.DownloadPath);
        Assert.Equal(185m, editor.RecheckTimer);
        Assert.Equal("Light", editor.SelectedTheme?.Value);
        Assert.Equal("de", editor.SelectedLanguage?.Code);
        Assert.Equal(importedFooter, editor.FooterEditor.Layout);
        ShortcutDraftSession shortcuts = ((IShortcutDraftHost)editor).ShortcutSession;
        Assert.False(shortcuts.Draft.SingleKeyShortcuts);
        Assert.True(shortcuts.Draft.HasOverride("navigation.about"));
        Assert.True(shortcuts.IsDirty);
        Assert.True(shortcuts.Baseline.SingleKeyShortcuts);
        Assert.False(shortcuts.Baseline.HasOverride("navigation.about"));

        // Confirmed saved Config remains untouched until explicit Save.
        Assert.Equal(savedRoot.Path, saved.DownloadPath);
        Assert.Equal(60, saved.RecheckTimer);
        Assert.Equal("Dark", saved.Theme);
        Assert.Equal("en", saved.Language);
        Assert.Equal(FooterLayout.Default, saved.FooterLayout);
        Assert.True(saved.ShortcutBindings.SingleKeyShortcuts);
        Assert.False(saved.ShortcutBindings.HasOverride("navigation.about"));

        // Discard restores every saved value including footer layout and shortcuts.
        editor.CancelChanges();
        Assert.Equal(savedRoot.Path, editor.DownloadPath);
        Assert.Equal(60m, editor.RecheckTimer);
        Assert.Equal("Dark", editor.SelectedTheme?.Value);
        Assert.Equal("en", editor.SelectedLanguage?.Code);
        Assert.Equal(FooterLayout.Default, editor.FooterEditor.Layout);
        Assert.True(shortcuts.Draft.SingleKeyShortcuts);
        Assert.False(shortcuts.Draft.HasOverride("navigation.about"));
        Assert.False(shortcuts.IsDirty);
        Assert.False(editor.HasError);
        Assert.Null(editor.StatusMessage);
    });

    [Fact]
    public void ForeignSchemasInvalidJsonTooLargeAndOutOfRangeValuesAreRejectedCleanly() => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        byte[] tooLargePayload = new byte[SettingsTransfer.MaxImportBytes + 1];
        Array.Fill(tooLargePayload, (byte)' ');

        (string Name, byte[] Payload, SettingsImportError ExpectedError, string ExpectedMessageKey)[] cases =
        [
            ("schema-v99", Encoding.UTF8.GetBytes("""{"SchemaVersion":99,"RecheckTimer":60}"""),
                SettingsImportError.UnsupportedSchema, "settings.transfer.importUnsupported"),
            ("foreign-json", Encoding.UTF8.GetBytes("""{"foreign":1}"""),
                SettingsImportError.UnsupportedSchema, "settings.transfer.importUnsupported"),
            ("foreign-schema-marker", Encoding.UTF8.GetBytes("""{"$schema":"https://example.invalid/app.json","RecheckTimer":60}"""),
                SettingsImportError.UnsupportedSchema, "settings.transfer.importUnsupported"),
            ("foreign-producer", Encoding.UTF8.GetBytes("""{"SchemaVersion":1,"ExportedBy":"OtherApp 1.0","RecheckTimer":60}"""),
                SettingsImportError.UnsupportedSchema, "settings.transfer.importUnsupported"),
            ("unsupported-shortcuts", Encoding.UTF8.GetBytes("""{"SchemaVersion":1,"RecheckTimer":60,"ShortcutBindings":{"SchemaVersion":2,"Overrides":{}}}"""),
                SettingsImportError.UnsupportedSchema, "settings.transfer.importUnsupported"),
            ("broken-json", Encoding.UTF8.GetBytes("{broken json"),
                SettingsImportError.InvalidJson, "settings.transfer.importFailed"),
            ("non-object-json", Encoding.UTF8.GetBytes("[1, 2, 3]"),
                SettingsImportError.InvalidJson, "settings.transfer.importFailed"),
            ("duplicate-keys", Encoding.UTF8.GetBytes("""{"SchemaVersion":1,"RecheckTimer":60,"RecheckTimer":120}"""),
                SettingsImportError.InvalidJson, "settings.transfer.importFailed"),
            ("too-large", tooLargePayload,
                SettingsImportError.TooLarge, "settings.transfer.importFailed"),
            ("parallel-out-of-range", Encoding.UTF8.GetBytes("""{"SchemaVersion":1,"MaxParallelDownloads":99999}"""),
                SettingsImportError.OutOfRange, "settings.transfer.importOutOfRange"),
            ("recheck-negative", Encoding.UTF8.GetBytes("""{"SchemaVersion":1,"RecheckTimer":-5}"""),
                SettingsImportError.OutOfRange, "settings.transfer.importOutOfRange"),
            ("volume-out-of-range", Encoding.UTF8.GetBytes("""{"SchemaVersion":1,"VideoVolume":999}"""),
                SettingsImportError.OutOfRange, "settings.transfer.importOutOfRange"),
        ];

        Config saved = new() { DownloadPath = "/tmp/saved-keep", RecheckTimer = 60, Theme = "Dark" };
        using SettingsEditor editor = new(saved);
        editor.DownloadPath = "/tmp/existing-draft";
        editor.RecheckTimer = 145;

        foreach ((string name, byte[] payload, SettingsImportError expectedError, string expectedMessageKey) in cases)
        {
            SettingsImportResult direct = SettingsTransfer.TryImport(payload);
            Assert.False(direct.IsSuccess, name);
            Assert.Null(direct.Settings);
            Assert.Equal(expectedError, direct.Error);

            using ImportMemoryFile file = new(payload);
            OpenProvider provider = new() { Result = Task.FromResult<IReadOnlyList<IStorageFile>>([file]) };
            BooruComponentDispatcher.Wait(editor.ImportSettingsIntoDraftAsync(provider).WaitAsync(Watchdog));

            Assert.True(editor.HasError, name);
            Assert.Equal(Texts.T(expectedMessageKey), editor.ErrorMessage);
            Assert.Null(editor.ErrorDetails);
            Assert.False(editor.IsBusy, name);
            Assert.Equal(1, file.DisposeCalls);
            Assert.Equal("/tmp/existing-draft", editor.DownloadPath);
            Assert.Equal(145m, editor.RecheckTimer);
            Assert.Equal("/tmp/saved-keep", saved.DownloadPath);
            Assert.Equal(60, saved.RecheckTimer);
        }

        // Provider failure containing a private path must never leak the path into the UI banner.
        OpenProvider failingProvider = new()
        {
            Result = Task.FromException<IReadOnlyList<IStorageFile>>(new IOException("/home/secret-user/private/settings.json"))
        };
        BooruComponentDispatcher.Wait(editor.ImportSettingsIntoDraftAsync(failingProvider).WaitAsync(Watchdog));
        Assert.True(editor.HasError);
        Assert.Equal(Texts.T("settings.transfer.importFailed"), editor.ErrorMessage);
        Assert.DoesNotContain("secret-user", editor.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(editor.ErrorDetails);
        Assert.Equal("/tmp/existing-draft", editor.DownloadPath);
        Assert.Equal(145m, editor.RecheckTimer);

        // Cancelling the file picker leaves the draft and error state untouched.
        editor.CancelChanges();
        editor.RecheckTimer = 155;
        OpenProvider cancelledProvider = new() { Result = Task.FromResult<IReadOnlyList<IStorageFile>>(Array.Empty<IStorageFile>()) };
        BooruComponentDispatcher.Wait(editor.ImportSettingsIntoDraftAsync(cancelledProvider).WaitAsync(Watchdog));
        Assert.False(editor.HasError);
        Assert.Equal(155m, editor.RecheckTimer);
        Assert.False(editor.IsBusy);
    });

    [Fact]
    public void ExcludedProfileLocalKeysAreIgnoredAndLegacyMinimizeToTrayMigrates()
    {
        JsonObject handEdited = SettingsTransfer.Export(new Config { RecheckTimer = 120, Theme = "Sepia" }, "1.2.0");
        handEdited[nameof(Config.WindowWidth)] = 1910;
        handEdited[nameof(Config.DownloadsPaused)] = true;
        handEdited[nameof(Config.WorkViewNoticePending)] = true;
        handEdited[nameof(Config.FirstRunSetupPending)] = true;
        handEdited[nameof(Config.FirstRunSetupVersion)] = 1;
        handEdited[nameof(Config.LastExportDirectory)] = "/tmp/private-export";
        handEdited[nameof(Config.SourceMediaIntegrityPermissions)] = new JsonObject
        {
            ["owner:source"] = new JsonObject { ["PluginOwnerId"] = "owner", ["SourceId"] = "source", ["Allowed"] = true, ["Revision"] = 3 }
        };

        SettingsImportResult stripped = SettingsTransfer.TryImport(handEdited.ToJsonString());
        Assert.True(stripped.IsSuccess);
        Config defaults = new();
        Assert.Equal(120, stripped.Settings!.RecheckTimer);
        Assert.Equal("Sepia", stripped.Settings.Theme);
        Assert.Equal(defaults.WindowWidth, stripped.Settings.WindowWidth);
        Assert.False(stripped.Settings.DownloadsPaused);
        Assert.False(stripped.Settings.WorkViewNoticePending);
        Assert.False(stripped.Settings.FirstRunSetupPending);
        Assert.Equal(0, stripped.Settings.FirstRunSetupVersion);
        Assert.Empty(stripped.Settings.LastExportDirectory);
        Assert.Empty(stripped.Settings.SourceMediaIntegrityPermissions);

        // Legacy MinimizeToTray without CloseToTray migrates to CloseToTray and keeps default DownloadPath when omitted.
        SettingsImportResult legacy = SettingsTransfer.TryImport("""{"SchemaVersion":1,"MinimizeToTray":true,"RecheckTimer":95}""");
        Assert.True(legacy.IsSuccess);
        Assert.True(legacy.Settings!.CloseToTray);
        Assert.False(legacy.Settings.MinimizeToTray);
        Assert.Equal(95, legacy.Settings.RecheckTimer);
        Assert.Equal(defaults.DownloadPath, legacy.Settings.DownloadPath);

        // Explicit pre-1.1.0 export caps the documented uncapped limits instead of failing.
        SettingsImportResult pre110 = SettingsTransfer.TryImport("""{"SchemaVersion":1,"ExportedBy":"MeowChan 1.0.2","MaxParallelDownloads":99999}""");
        Assert.True(pre110.IsSuccess);
        Assert.Equal(Config.MaxParallelDownloadsMaximum, pre110.Settings!.MaxParallelDownloads);
    }

    [Theory]
    [InlineData("""{"SchemaVersion":1,"ExportedBy":"MeowChan 1.0.2","MaxParallelDownloads":99999}""", 1_048_576L)]
    [InlineData("""{"SchemaVersion":1,"RecheckTimer":95}""", 1_048_576L)]
    [InlineData("""{"SchemaVersion":1,"BandwidthLimiter":0}""", 0L)]
    [InlineData("""{"SchemaVersion":1,"BandwidthLimiter":2621441}""", 2_621_441L)]
    public void ImportUsesTheLegacyBandwidthDefaultOnlyWhenTheFieldIsMissing(string json, long expectedBytesPerSecond)
    {
        SettingsImportResult result = SettingsTransfer.TryImport(json);

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedBytesPerSecond, result.Settings!.BandwidthLimiter);
    }

    [Fact]
    public void ExportImportSaveAndReloadRoundTripsEveryPortableKey()
        => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using TempDirectory downloads = new();
        using TempDirectory target = new();
        Config source = new()
        {
            DownloadPath = downloads.Path,
            WorkspaceMode = "Advanced",
            RecheckTimer = 237,
            MaxParallelDownloads = 7,
            BandwidthLimiter = 3_927_111,
            MediaSort = "Size",
            MediaSortDirection = "Reversed",
            MediaTagListSort = "Name",
            GalleryFitMode = "Width",
            ReaderInlineVideo = true,
            DeletionMarkLimit = 350,
            HeaderTaglineFixedId = "r130",
            FollowSystemAccent = true,
            ToolbarLayouts = """{"ReaderToolbar":{"labels":"icons","order":["reader.find","reader.media"]}}""",
            PersonalAppearance = new() { ReaderFontDip = 19, DensityPercent = 110 },
            ThemeOverrides = ThemeColorOverrides.Create([new("Workspace.Accent", "#1D5E3A")], null),
            PluginEditorExecutable = "editor",
            PluginEditorArguments = ["{file}", "--canary"],
            ShortcutBindings = new ShortcutBindingsSection().WithSingleKeyShortcuts(false),
            WindowWidth = 1777,
            WindowHeight = 955,
            DownloadsPaused = true,
            LastExportDirectory = downloads.Path,
        };
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd("Round trip", ThemeTokenTheme.Dark,
            ThemeColorOverrides.Create(null, [new("Workspace.Accent", "#8AACFF")]), out var library, out var theme));
        source.UserThemes = library;
        source.Theme = theme!.Preference;
        foreach (string view in new[] { "Advanced", "Simple", "Barebones" })
        {
            PresentationProfile layout = source.GetLayoutProfile(view);
            layout.ArchiveSplitWidth = 410 + view.Length;
            layout.ColumnWidths["Thread.Title"] = 143 + view.Length;
            layout.ColumnVisibility["Thread.Title"] = view != "Simple";
            layout.ColumnOrder["Thread.Title"] = view.Length;
            layout.ReadingFontSize = view == "Barebones" ? "Small" : "Large";
            layout.CompactDensity = view == "Advanced";
        }

        source.Validate();
        JsonObject exported = SettingsTransfer.Export(source, "1.2.0");
        SettingsImportResult result = SettingsTransfer.TryImport(exported.ToJsonString());
        Assert.True(result.IsSuccess, result.Error.ToString());
        Config live = Config.LoadConfig(target.Path);
        live.DownloadPath = downloads.Path;
        live.WindowWidth = 1120;
        live.WindowHeight = 810;
        live.SaveConfig();
        int saves = 0;
        using SettingsEditor editor = new(live, candidate =>
        {
            Config committed = live.Clone();
            committed.CopySettingsFieldsFrom(candidate.Clone());
            committed.SaveConfig();
            return Task.CompletedTask;
        }) { IsAvailable = true };
        editor.Saved += (_, _) => saves++;
        editor.LoadPortableSettingsIntoDraft(result.Settings!);
        Assert.Equal(theme.Preference, editor.SelectedTheme?.Value);
        Assert.NotEqual(source.MediaSort, live.MediaSort);

        editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => !editor.IsBusy, "settings round trip saved");
        Assert.False(editor.HasError, editor.ErrorDetails ?? editor.ErrorMessage);
        Assert.Equal(1, saves);

        Config reloaded = Config.LoadConfig(target.Path);
        JsonObject reexported = SettingsTransfer.Export(reloaded, "1.2.0");
        Assert.Equal(exported.Select(pair => pair.Key).Order(), reexported.Select(pair => pair.Key).Order());
        Assert.Empty(exported.Where(pair => !JsonNode.DeepEquals(pair.Value, reexported[pair.Key]))
            .Select(pair => $"{pair.Key}: {pair.Value} != {reexported[pair.Key]}"));
        Assert.Equal(1120, reloaded.WindowWidth);
        Assert.Equal(810, reloaded.WindowHeight);
        Assert.False(reloaded.DownloadsPaused);
        Assert.Empty(reloaded.LastExportDirectory);
    });

    [Fact]
    public void DirtyDraftPromptsBeforeReplacementAndForeignPathsKeepTheLocalValues()
        => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory downloads = new();
        string localExecutable = Path.Combine(downloads.Path, "yt-dlp");
        string foreignExecutable = OperatingSystem.IsWindows() ? "/opt/yt-dlp" : @"C:\tools\yt-dlp.exe";
        string foreignDownloadRoot = OperatingSystem.IsWindows() ? "/opt/downloads" : @"C:\downloads";
        Config live = new() { DownloadPath = downloads.Path, YtDlpExecutablePath = localExecutable, RecheckTimer = 140 };
        using SettingsEditor editor = new(live, _ => Task.CompletedTask) { IsAvailable = true };
        Window owner = new() { Content = editor };
        owner.Show();
        try
        {
            JsonObject portable = new()
            {
                ["SchemaVersion"] = 1,
                ["RecheckTimer"] = 215,
                ["DownloadPath"] = foreignDownloadRoot,
                ["YtDlpExecutablePath"] = foreignExecutable,
                ["MediaSort"] = "Size",
            };
            byte[] bytes = Encoding.UTF8.GetBytes(portable.ToJsonString());
            SettingsImportResult parsed = SettingsTransfer.TryImport(bytes);
            Assert.True(parsed.IsSuccess, parsed.Error.ToString());
            Assert.Equal(new[] { "DownloadPath", "YtDlpExecutablePath" }, parsed.SkippedPaths);

            editor.RecheckTimer = 199;
            Assert.True(editor.HasUnsavedChanges);
            Task Start() => editor.ImportSettingsIntoDraftAsync(new OpenProvider
            {
                Result = Task.FromResult<IReadOnlyList<IStorageFile>>([new ImportMemoryFile(bytes)])
            });
            Window Prompt()
            {
                BooruComponentDispatcher.WaitUntil(() => owner.OwnedWindows.Any(window =>
                    AutomationProperties.GetAutomationId(window) == "SettingsImportReplaceDraft"), "import confirmation");
                return Assert.Single(owner.OwnedWindows);
            }

            Task rejected = Start();
            Prompt().Close(false);
            BooruComponentDispatcher.Wait(rejected.WaitAsync(Watchdog));
            Assert.Equal(199m, editor.RecheckTimer);
            Assert.Equal(140, live.RecheckTimer);

            Task accepted = Start();
            Prompt().Close(true);
            BooruComponentDispatcher.Wait(accepted.WaitAsync(Watchdog));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.Equal(215m, editor.RecheckTimer);
            Assert.Equal(downloads.Path, editor.DownloadPath);
            Assert.Equal(localExecutable, editor.YtDlpExecutablePath);
            Assert.Contains("YtDlpExecutablePath", editor.StatusMessage);
            Assert.Equal(140, live.RecheckTimer);

            editor.RecheckTimer = 231;
            int saves = 0;
            editor.Saved += (_, _) => saves++;
            editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => !editor.IsBusy, "edited import saved");
            Assert.False(editor.HasError, editor.ErrorDetails ?? editor.ErrorMessage);
            Assert.Equal(1, saves);
            Assert.Equal(231, live.RecheckTimer);
            Assert.Equal("Size", live.MediaSort);
            Assert.Equal(localExecutable, live.YtDlpExecutablePath);
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void AllNewTransferKeysExistAndDifferFromEnglishInBundledPacks()
    {
        string[] keys =
        [
            "settings.transfer.exportNeedsSafeTarget",
            "settings.transfer.import",
            "settings.transfer.importTitle",
            "settings.transfer.imported",
            "settings.transfer.importReplaceTitle",
            "settings.transfer.importReplaceQuestion",
            "settings.transfer.importReplaceSummary",
            "settings.transfer.importReplaceAccept",
            "settings.transfer.importSkippedPaths",
            "settings.transfer.importedWithSkippedPaths",
            "settings.transfer.importUnsupported",
            "settings.transfer.importOutOfRange",
            "settings.transfer.importFailed",
        ];

        Texts.Initialize();
        Assert.Empty(Texts.Warnings);
        foreach (string key in keys)
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? english) && !string.IsNullOrWhiteSpace(english), key);
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? german) && !string.IsNullOrWhiteSpace(german), key);
            Assert.NotEqual(english, german);
        }

        FilePickerOpenOptions options = SettingsImportUi.OpenOptions();
        Assert.False(options.AllowMultiple);
        Assert.Equal(BuiltInCatalog.English["settings.transfer.importTitle"], options.Title);
        Assert.Equal("*.json", Assert.Single(Assert.Single(options.FileTypeFilter!).Patterns!));

        foreach (string code in Texts.BundledPackCodes())
        {
            Texts.SetLanguage(code);
            Assert.Empty(Texts.Warnings);
            foreach (string key in keys)
            {
                string localized = Texts.T(key);
                Assert.False(string.IsNullOrWhiteSpace(localized), $"{code}/{key}");
                Assert.NotEqual(key, localized);
                Assert.NotEqual(BuiltInCatalog.English[key], localized);
            }
        }
    }

    private sealed class OpenProvider : IStorageProvider
    {
        public bool CanOpen { get; init; } = true;
        public bool CanSave => false;
        public bool CanPickFolder => false;
        public int Calls { get; private set; }
        public FilePickerOpenOptions? Options { get; private set; }
        public Task<IReadOnlyList<IStorageFile>> Result { get; init; } = Task.FromResult<IReadOnlyList<IStorageFile>>(Array.Empty<IStorageFile>());

        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options)
        {
            Calls++;
            Options = options;
            return Result;
        }

        public Task<OpenFilePickerResult> OpenFilePickerWithResultAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<SaveFilePickerResult> SaveFilePickerWithResultAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri filePath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri folderPath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder wellKnownFolder) => throw new NotSupportedException();
    }

    // URI/Name/metadata APIs intentionally throw: import must never query or reopen a path.
    private sealed class ImportMemoryFile : IStorageFile
    {
        private readonly MemoryStream _stream;

        internal ImportMemoryFile(byte[] content) => _stream = new MemoryStream(content, writable: false);

        internal int ReadCalls { get; private set; }
        internal int DisposeCalls { get; private set; }
        internal SynchronizationContext? ReadContext { get; private set; }
        internal SynchronizationContext? DisposeContext { get; private set; }

        public string Name => throw new NotSupportedException();
        public Uri Path => throw new NotSupportedException();
        public bool CanBookmark => false;

        public void Dispose()
        {
            DisposeCalls++;
            DisposeContext = SynchronizationContext.Current;
            _stream.Dispose();
        }

        public Task<Stream> OpenReadAsync()
        {
            ReadCalls++;
            ReadContext = SynchronizationContext.Current;
            return Task.FromResult<Stream>(_stream);
        }

        public Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
    }
}
