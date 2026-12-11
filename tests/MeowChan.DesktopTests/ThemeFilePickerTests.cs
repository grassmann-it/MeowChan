using System.Text;
using System.Text.Json;
using Avalonia.Platform.Storage;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

public sealed class ThemeFilePickerTests
{
    [Fact]
    public async Task BlankPathlessDestinationRoundTripsThroughPickedStreams()
    {
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd("../Ocean", ThemeTokenTheme.Dark,
            ThemeColorOverrides.Empty, out _, out UserTheme? theme));
        Assert.NotNull(theme);

        using var output = new MemoryStream();
        using var blank = new MemoryStream();
        using var destination = new PickedFile(openRead: () => blank, openWrite: () => output);
        var picker = new Picker { Destination = destination };
        Assert.True(await ThemeFilePicker.ExportAsync(picker, theme, "Save theme", "Theme files"));
        Assert.True(destination.Disposed);
        Assert.False(output.CanWrite);
        Assert.False(blank.CanRead);
        Assert.Equal("meowchan.theme.json", picker.SaveOptions?.SuggestedFileName);
        Assert.True(picker.SaveOptions?.ShowOverwritePrompt);
        Assert.True(output.ToArray().Length < 512);

        using var input = new MemoryStream(output.ToArray(), writable: false);
        using var source = new PickedFile(openRead: () => input);
        picker.Sources = [source];
        ThemeFileData? imported = await ThemeFilePicker.ImportAsync(picker, "Open theme", "Theme files");
        Assert.NotNull(imported);
        Assert.Equal(theme.Name, imported.Name);
        Assert.Equal(theme.BaseTheme, imported.BaseTheme);
        Assert.Equal(theme.Overrides, imported.Overrides);
        Assert.True(source.Disposed);
        Assert.False(input.CanRead);
        Assert.False(picker.OpenOptions?.AllowMultiple);
        Assert.Equal(["*.json", "*.jsonc", "*.colors", "*.yaml", "*.yml", "*.css", "*.meowpack"], Assert.Single(picker.OpenOptions!.FileTypeFilter!).Patterns);
    }

    [Fact]
    public async Task PackExportAndImportWorkWithPathlessPickerGrants()
    {
        using var output = new MemoryStream();
        using var destination = new PickedFile(openRead: () => new MemoryStream(), openWrite: () => output)
            { Name = "wallpaper.meowpack" };
        var picker = new Picker { Destination = destination };
        UserTheme theme = MakeTheme();
        Assert.True(await ThemeFilePicker.ExportPackAsync(picker, theme, string.Empty, "Export pack", "CC0-1.0",
            ThemePackageLimits.Default, CancellationToken.None));
        Assert.Equal("theme.meowpack", picker.SaveOptions?.SuggestedFileName);
        Assert.Equal("meowpack", picker.SaveOptions?.DefaultExtension);
        Assert.True(destination.Disposed);

        using var source = new PickedFile(openRead: () => new MemoryStream(output.ToArray())) { Name = "wallpaper.MEOWPACK" };
        picker.Sources = [source];
        ThemeFileData? imported = await ThemeFilePicker.ImportAsync(picker, "Open pack", "Theme files");
        Assert.NotNull(imported);
        Assert.NotNull(imported.Pack);
        Assert.Equal(theme.Name, imported.Name);
        Assert.Equal(theme.BaseTheme, imported.BaseTheme);
        Assert.Equal(theme.Overrides, imported.Overrides);
        Assert.Equal("CC0-1.0", imported.Document!.Meta.License);
        Assert.True(source.Disposed);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task ThemeFromPortableSettingsCanBeExportedInAFreshProfile(bool olderSettings, bool bundledIcons)
    {
        using TempDirectory originalProfile = new();
        using TempDirectory freshProfile = new();
        string icons = bundledIcons ? "pack:icons/paper" : "builtin:feather";
        string mascot = bundledIcons ? "builtin:mila" : "pack:mascots/paper";
        string manifest = $$$$"""
            {"format":"meowchan-theme","version":2,"tokens":1,
             "meta":{"id":"example.paper","name":"Paper","version":"2.0.0","license":"CC0-1.0"},
             "variants":{
               "Dark":{"type":{"ui":{"source":"bundled","family":"Noto Sans",
                   "asset":"pack:fonts/NotoSans-Regular.ttf","license":"OFL-1.1","fallback":["Inter"],"scale":1.1,
                   "faces":[{"asset":"pack:fonts/NotoSans-Bold.ttf","license":"fonts/OFL.txt"}]}}},
               "Light":{"shape":{"scale":0},"type":{"mono":{"source":"bundled","family":"Noto Sans",
                   "asset":"pack:fonts/NotoSans-Bold.ttf","license":"fonts/OFL.txt"}}}
             },
             "assets":{"icons":"{{{{icons}}}}","mascot":"{{{{mascot}}}}"}}
            """;
        const string iconManifest = """
            {"format":"meowchan-icon-pack","version":1,"meta":{"id":"paper","name":"Paper symbols","author":"Example","license":"CC0-1.0"},
             "icons":{"search":{"path":"M2,2 L14,2 L8,14 Z","viewBox":16}}}
            """;
        Config config = new() { DownloadPath = Path.Combine(originalProfile.Path, "media"), ThemePackMiB = 2 };
        using var package = new MemoryStream(ThemeFontValidatorTests.Zip(manifest, extra: archive =>
        {
            using Stream asset = archive.CreateEntry(bundledIcons ? "icons/paper/icons.json" : "mascots/paper/light.png").Open();
            if (bundledIcons) asset.Write(Encoding.UTF8.GetBytes(iconManifest));
            else asset.Write(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jf2sAAAAASUVORK5CYII="));
        }));
        ThemePack original = await ThemePackArchive.ReadAsync(package, "paper.meowpack", config.ThemeLimits);
        ThemeFileData source = original.Theme;
        Guid packageId = Guid.NewGuid();
        Assert.Equal(UserThemeError.None, config.UserThemes.TryAdd("Local paper", source.BaseTheme, source.Overrides,
            out UserThemeLibrary library, out UserTheme? theme, source.Document, packageId));
        config.UserThemes = library;
        config.Theme = theme!.Preference;
        config.PendingThemePack = new PendingThemePack(packageId, original);
        config.SaveConfig(originalProfile.Path);
        Config saved = Config.LoadConfig(originalProfile.Path);

        var settings = olderSettings ? JsonSerializer.SerializeToNode(saved, ConfigJsonContext.Default.Config)!.AsObject()
            : SettingsTransfer.Export(saved, "1.2.0");
        if (olderSettings)
            Assert.True(settings[nameof(Config.UserThemes)]!.AsArray()[0]!.AsObject().Remove("PackageId"));
        else
            Assert.DoesNotContain("pack:", settings.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(packageId, saved.ActiveUserTheme!.PackageId);
        Assert.Equal(3, saved.ActiveUserTheme.Document!.PackageAssetPaths().Count());
        Assert.Equal("fonts/OFL.txt", Assert.Single(saved.ActiveUserTheme.Document.Variants[ThemeTokenTheme.Dark].Typography!.Ui!.Faces!).License);

        string settingsJson = settings.ToJsonString();
        SettingsImportResult import = SettingsTransfer.TryImport(settingsJson);
        Assert.Equal(SettingsImportError.None, import.Error);
        UserTheme imported = Assert.IsType<UserTheme>(import.Settings?.ActiveUserTheme);
        Assert.Equal(theme.Id, imported.Id);
        Assert.Null(imported.PackageId);
        Assert.Empty(imported.Document!.PackageAssetPaths());

        await File.WriteAllTextAsync(Path.Combine(freshProfile.Path, "settings.json"), settingsJson);
        Config transferred = Config.LoadConfig(freshProfile.Path);
        UserTheme active = Assert.IsType<UserTheme>(transferred.ActiveUserTheme);
        Assert.Equal(theme.Id, active.Id);
        Assert.Null(active.PackageId);
        Assert.Equal(saved.ThemeLimits, transferred.ThemeLimits);

        using var output = new MemoryStream();
        using var destination = new PickedFile(openRead: () => new MemoryStream(), openWrite: () => output)
            { Name = "paper.meowpack" };
        Assert.True(await ThemeFilePicker.ExportPackAsync(new Picker { Destination = destination }, active,
            freshProfile.Path, "Export pack", active.Document!.Meta.License!, transferred.ThemeLimits, CancellationToken.None));
        using var exported = new MemoryStream(output.ToArray());
        ThemePack reopened = await ThemePackArchive.ReadAsync(exported, destination.Name, transferred.ThemeLimits);

        ThemeTokenDocument document = reopened.Theme.Document!;
        Assert.Equal("Local paper", reopened.Theme.Name);
        Assert.Equal(source.Document!.Meta with { Name = "Local paper" }, document.Meta);
        Assert.False(reopened.HasReferencedAssets);
        Assert.Equal(new[] { "manifest.json", "theme.json" }, reopened.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(bundledIcons ? null : "builtin:feather", document.Assets!.Icons);
        Assert.Equal(bundledIcons ? "builtin:mila" : null, document.Assets.Mascot);
        ThemeTypographySection dark = document.Variants[ThemeTokenTheme.Dark].Typography!;
        Assert.Equal(1.1d, dark.UiScale);
        Assert.Equal("family", dark.Ui!.Source);
        Assert.Equal("Noto Sans", dark.Ui.Family);
        Assert.Equal(new[] { "Inter" }, dark.Ui.Fallback);
        Assert.Null(dark.Ui.Asset);
        Assert.Null(dark.Ui.License);
        Assert.Null(dark.Ui.Faces);
        ThemeVariantLayer light = document.Variants[ThemeTokenTheme.Light];
        Assert.Equal(0d, light.Shape!.Scale);
        Assert.Equal("family", light.Typography!.Mono!.Source);
        Assert.Equal("Noto Sans", light.Typography.Mono.Family);
        Assert.Null(light.Typography.Mono.License);
    }

    [Fact]
    public async Task PackExportRefusesWrongExtensionBeforeOpeningTheDestination()
    {
        using var file = new PickedFile(openWrite: () => throw new InvalidOperationException("The destination was opened."));
        var picker = new Picker { Destination = file };
        ThemeFileException error = await Assert.ThrowsAsync<ThemeFileException>(() => ThemeFilePicker.ExportPackAsync(
            picker, MakeTheme(), string.Empty, "Export pack", "CC0-1.0", ThemePackageLimits.Default, CancellationToken.None));
        Assert.Equal(ThemeFileError.Invalid, error.Reason);
        Assert.True(file.Disposed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PathlessProviderWithExistingOrUnreadableContentNeverOpensForWrite(bool readable)
    {
        byte[] previous = "existing contents"u8.ToArray();
        using var input = new MemoryStream(previous);
        using var destination = new PickedFile(openRead: () => readable ? input : throw new NotSupportedException(),
            openWrite: () => throw new InvalidOperationException("The selected content was opened for write."));
        var picker = new Picker { Destination = destination };
        await Assert.ThrowsAsync<UnsafeFilePickerExportTargetException>(() =>
            ThemeFilePicker.ExportAsync(picker, MakeTheme(), "Save theme", "Theme files"));
        Assert.True(destination.Disposed);
        Assert.Equal("existing contents"u8.ToArray(), previous);
    }

    [Theory]
    [InlineData("write")]
    [InlineData("flush")]
    public async Task StagingFailureRetainsExistingLocalBytes(string operation)
    {
        string directory = Directory.CreateTempSubdirectory("meowchan-theme-").FullName;
        try
        {
            string path = Path.Combine(directory, "existing.theme.json");
            byte[] previous = "previous export"u8.ToArray();
            await File.WriteAllBytesAsync(path, previous);
            using var destination = new PickedFile(path: new Uri(path));
            var picker = new Picker { Destination = destination };
            var failure = new IOException("Simulated stage " + operation + " failure.");
            Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => ThemeFilePicker.ExportAsync(picker, MakeTheme(),
                "Save theme", "Theme files", writeStageForTests: async (stage, bytes, cancellation) =>
                {
                    // Fail after a partial write, or after the whole write when it is time to flush the stage.
                    await stage.WriteAsync(operation == "write" ? bytes[..1] : bytes, cancellation);
                    throw failure;
                })));
            Assert.Equal(previous, await File.ReadAllBytesAsync(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(directory)));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LocalPublicationCreatesOrReplacesWithCompleteTheme(bool replace)
    {
        string directory = Directory.CreateTempSubdirectory("meowchan-theme-").FullName;
        try
        {
            string path = Path.Combine(directory, "chosen.theme.json");
            const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
            if (replace)
            {
                await File.WriteAllBytesAsync(path, new byte[512]);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
            }
            using var destination = new PickedFile(path: new Uri(path));
            var picker = new Picker { Destination = destination };
            UserTheme theme = MakeTheme();
            Assert.True(await ThemeFilePicker.ExportAsync(picker, theme, "Save theme", "Theme files"));
            Assert.Equal(ThemeFile.Serialize(theme), await File.ReadAllBytesAsync(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(directory)));
            if (!OperatingSystem.IsWindows() && replace) Assert.Equal(mode, File.GetUnixFileMode(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static UserTheme MakeTheme()
    {
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd("Ocean", ThemeTokenTheme.Dark,
            ThemeColorOverrides.Empty, out _, out UserTheme? theme));
        return Assert.IsType<UserTheme>(theme);
    }

    [Fact]
    public async Task PickerCancellationReturnsNoDraftAndOpensNoDestination()
    {
        var picker = new Picker();
        Assert.Null(await ThemeFilePicker.ImportAsync(picker, "Open theme", "Theme files"));
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd("Ocean", ThemeTokenTheme.Light,
            ThemeColorOverrides.Empty, out _, out UserTheme? theme));
        Assert.NotNull(theme);
        Assert.False(await ThemeFilePicker.ExportAsync(picker, theme, "Save theme", "Theme files"));
    }

    [Fact]
    public async Task InvalidInputClosesBothTheStreamAndThePickedItem()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("not json"), writable: false);
        using var source = new PickedFile(openRead: () => input);
        var picker = new Picker { Sources = [source] };
        ThemeFileException failure = await Assert.ThrowsAsync<ThemeFileException>(() =>
            ThemeFilePicker.ImportAsync(picker, "Open theme", "Theme files"));
        Assert.Equal(ThemeFileError.Invalid, failure.Reason);
        Assert.True(source.Disposed);
        Assert.False(input.CanRead);
    }

    [Fact]
    public async Task KdeImportUsesThePathlessItemsNameAndClosesTheStream()
    {
        const string colors = """
            [Colors:Window]
            BackgroundNormal=32,35,38
            [Colors:View]
            BackgroundNormal=20,22,24
            ForegroundNormal=252,252,252
            ForegroundInactive=161,169,177
            [Colors:Selection]
            BackgroundNormal=61,174,233
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(colors), writable: false);
        using var source = new PickedFile(openRead: () => input) { Name = "Example.colors" };
        var picker = new Picker { Sources = [source] };

        ThemeFileData? imported = await ThemeFilePicker.ImportAsync(picker, "Open theme", "Theme files");
        Assert.NotNull(imported);
        Assert.Equal("Example", imported.Name);
        Assert.Equal(ThemeImportOrigin.Kde, imported.Origin);
        Assert.True(source.Disposed);
        Assert.False(input.CanRead);
    }

    [Fact]
    public async Task PathlessCssUsesTheScanLimitAndLeavesImportsUnopened()
    {
        const string css = "@import \"colors.css\"; @define-color theme_bg_color black;";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(css.PadRight(40 * 1024)), writable: false);
        using var source = new PickedFile(openRead: () => input) { Name = "GTK.css" };
        var picker = new Picker { Sources = [source] };

        ThemeFileData? imported = await ThemeFilePicker.ImportAsync(picker, "Open theme", "Theme files", gtkCssLimitKiB: 64);
        Assert.NotNull(imported);
        Assert.Equal(ThemeImportOrigin.Gtk, imported.Origin);
        Assert.Equal("#000000", imported.Overrides.Dark["Workspace.Background"]);
        Assert.NotNull(imported.ImportReport?.ForSource("@import"));
        Assert.True(source.Disposed);
        Assert.False(input.CanRead);
    }

    private sealed class Picker : IStorageProvider
    {
        public bool CanOpen => true;
        public bool CanSave => true;
        public bool CanPickFolder => false;
        internal IReadOnlyList<IStorageFile> Sources { get; set; } = [];
        internal IStorageFile? Destination { get; init; }
        internal FilePickerOpenOptions? OpenOptions { get; private set; }
        internal FilePickerSaveOptions? SaveOptions { get; private set; }

        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options)
        {
            OpenOptions = options;
            return Task.FromResult(Sources);
        }

        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options)
        {
            SaveOptions = options;
            return Task.FromResult(Destination);
        }

        public Task<OpenFilePickerResult> OpenFilePickerWithResultAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<SaveFilePickerResult> SaveFilePickerWithResultAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri filePath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri folderPath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder wellKnownFolder) => throw new NotSupportedException();
    }

    private sealed class PickedFile(Func<Stream>? openRead = null, Func<Stream>? openWrite = null, Uri? path = null) : IStorageFile
    {
        public string Name { get; init; } = "fixture.theme.json";
        public Uri Path => path ?? new Uri("content://fixture/theme");
        public bool CanBookmark => false;
        internal bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
        public Task<Stream> OpenReadAsync() => Task.FromResult(openRead?.Invoke() ?? throw new NotSupportedException());
        public Task<Stream> OpenWriteAsync() => Task.FromResult(openWrite?.Invoke() ?? throw new NotSupportedException());
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
    }
}
