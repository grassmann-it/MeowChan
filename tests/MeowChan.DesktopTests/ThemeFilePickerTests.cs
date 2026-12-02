using System.Text;
using Avalonia.Platform.Storage;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

public sealed class ThemeFilePickerTests
{
    [Fact]
    public async Task PickedStreamsRoundTripWithoutUsingProviderPaths()
    {
        Assert.Equal(UserThemeError.None, UserThemeLibrary.Empty.TryAdd("../Ocean", ThemeTokenTheme.Dark,
            ThemeColorOverrides.Empty, out _, out UserTheme? theme));
        Assert.NotNull(theme);

        using var output = new MemoryStream();
        output.Write(new byte[512]);
        using var destination = new PickedFile(openWrite: () => output);
        var picker = new Picker { Destination = destination };
        Assert.True(await ThemeFilePicker.ExportAsync(picker, theme, "Save theme", "Theme files"));
        Assert.True(destination.Disposed);
        Assert.False(output.CanWrite);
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

    private sealed class PickedFile(Func<Stream>? openRead = null, Func<Stream>? openWrite = null) : IStorageFile
    {
        public string Name => throw new NotSupportedException();
        public Uri Path => throw new NotSupportedException();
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
