using Avalonia.Platform.Storage;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class LocalFolderPickerTests
{
    [Fact]
    public async Task UnavailableAndCancelDoNotSynthesizePaths()
    {
        Assert.Equal(LocalFolderPickStatus.Unavailable, (await LocalFolderPicker.PickAsync(null, "Pick")).Status);
        var provider = new FixtureStorageProvider { CanPickFolder = false };
        Assert.Equal(LocalFolderPickStatus.Unavailable, (await LocalFolderPicker.PickAsync(provider, "Pick")).Status);
        Assert.Equal(0, provider.PickerCalls);
        provider.CanPickFolder = true;
        var cancelled = await LocalFolderPicker.PickAsync(provider, "Pick");
        Assert.Equal(LocalFolderPickStatus.Cancelled, cancelled.Status);
        Assert.Null(cancelled.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuggestsTheEnteredFolderOrItsClosestExistingParent(bool missingChild)
    {
        using TempDirectory temp = new();
        string folderPath = Directory.CreateDirectory(Path.Combine(temp.Path, "folder ü")).FullName;
        var folder = new FixtureStorageFolder(new Uri(folderPath));
        var provider = new FixtureStorageProvider { StartFolder = folder };
        string input = missingChild ? Path.Combine(folderPath, "missing", "new") : folderPath;

        Assert.Equal(LocalFolderPickStatus.Cancelled, (await LocalFolderPicker.PickAsync(provider, "Pick", input)).Status);
        Assert.Equal(Path.TrimEndingDirectorySeparator(folderPath),
            Path.TrimEndingDirectorySeparator(Assert.IsType<Uri>(provider.RequestedStartPath).LocalPath));
        Assert.Same(folder, provider.SuggestedStartLocation);
        Assert.True(folder.Disposed);
        if (missingChild) Assert.False(Directory.Exists(input));
    }

    [Fact]
    public async Task ProviderWithoutStartFolderLookupStillOpensThePicker()
    {
        using TempDirectory temp = new();
        var provider = new FixtureStorageProvider();
        Assert.Equal(LocalFolderPickStatus.Cancelled, (await LocalFolderPicker.PickAsync(provider, "Pick", temp.Path)).Status);
        Assert.Equal(1, provider.PickerCalls);
        Assert.Null(provider.SuggestedStartLocation);
    }

    [Fact]
    public async Task AcceptsLocalUnicodePathAndDisposesEveryResult()
    {
        string path = Path.Combine(Path.GetTempPath(), "local folder ünicode 日本");
        var first = new FixtureStorageFolder(new Uri(path));
        var extra = new FixtureStorageFolder(new Uri("content://unexpected/provider"));
        var provider = new FixtureStorageProvider { Result = Task.FromResult<IReadOnlyList<IStorageFolder>>(new IStorageFolder[] { first, extra }) };
        var result = await LocalFolderPicker.PickAsync(provider, "Pick");
        Assert.Equal(LocalFolderPickStatus.Selected, result.Status);
        Assert.Equal(path, result.Path);
        Assert.True(first.Disposed && extra.Disposed);
    }

    [Fact]
    public async Task NonLocalAndFailureNeverReturnDisplayNameOrUri()
    {
        var remote = new FixtureStorageFolder(new Uri("content://fixture/remote"));
        var provider = new FixtureStorageProvider { Result = Task.FromResult<IReadOnlyList<IStorageFolder>>(new IStorageFolder[] { remote }) };
        var result = await LocalFolderPicker.PickAsync(provider, "Pick");
        Assert.Equal(LocalFolderPickStatus.NonLocal, result.Status);
        Assert.Null(result.Path);
        Assert.True(remote.Disposed);
        provider.Result = Task.FromException<IReadOnlyList<IStorageFolder>>(new IOException("Picker failure"));
        result = await LocalFolderPicker.PickAsync(provider, "Pick");
        Assert.Equal(LocalFolderPickStatus.Failed, result.Status);
        Assert.Equal("Picker failure", result.Error);
        Assert.Null(result.Path);
    }
    [Fact]
    public async Task FileUriDecodesSpacesAndUnicodeButPreservesLiteralPercentEscapeInTheLocalPath()
    {
        string root = Path.GetPathRoot(Path.GetTempPath())!;
        string expected = Path.Combine(root, "folder with literal%20 ü");
        var folder = new FixtureStorageFolder(new Uri(new Uri(root).AbsoluteUri + "folder%20with%20literal%2520%20%C3%BC"));
        var provider = new FixtureStorageProvider { Result = Task.FromResult<IReadOnlyList<IStorageFolder>>(new IStorageFolder[] { folder }) };
        LocalFolderPickResult result = await LocalFolderPicker.PickAsync(provider, "Pick");
        Assert.Equal(LocalFolderPickStatus.Selected, result.Status);
        Assert.Equal(expected, result.Path);
        Assert.True(folder.Disposed);
    }

    [Theory]
    [InlineData("https://fixture.test/folder")]
    [InlineData("ftp://fixture.test/folder")]
    public async Task NonFileSchemesNeverBecomeFilesystemPaths(string uri)
    {
        var folder = new FixtureStorageFolder(new Uri(uri));
        var provider = new FixtureStorageProvider { Result = Task.FromResult<IReadOnlyList<IStorageFolder>>(new IStorageFolder[] { folder }) };
        LocalFolderPickResult result = await LocalFolderPicker.PickAsync(provider, "Pick");
        Assert.Equal(LocalFolderPickStatus.NonLocal, result.Status);
        Assert.Null(result.Path);
        Assert.True(folder.Disposed);
    }

    [Fact]
    public async Task DisposalFailureStillReleasesLaterResultsAndDoesNotPublishTheSelectedPath()
    {
        var first = new FixtureStorageFolder(new Uri(Path.Combine(Path.GetTempPath(), "fixture folder"))) { ThrowOnDispose = true };
        var later = new FixtureStorageFolder(new Uri("content://fixture/extra"));
        var provider = new FixtureStorageProvider { Result = Task.FromResult<IReadOnlyList<IStorageFolder>>(new IStorageFolder[] { first, later }) };
        LocalFolderPickResult result = await LocalFolderPicker.PickAsync(provider, "Pick");
        Assert.Equal(LocalFolderPickStatus.Failed, result.Status);
        Assert.Null(result.Path);
        Assert.Equal("Synthetic disposal failure", result.Error);
        Assert.True(first.Disposed && later.Disposed);
    }

    private sealed class FixtureStorageProvider : IStorageProvider
    {
        public bool CanOpen => false;
        public bool CanSave => false;
        public bool CanPickFolder { get; set; } = true;
        public int PickerCalls { get; private set; }
        public FixtureStorageFolder? StartFolder { get; init; }
        public Uri? RequestedStartPath { get; private set; }
        public IStorageFolder? SuggestedStartLocation { get; private set; }
        public Task<IReadOnlyList<IStorageFolder>> Result { get; set; } = Task.FromResult<IReadOnlyList<IStorageFolder>>(Array.Empty<IStorageFolder>());
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options)
        {
            Assert.False(options.AllowMultiple);
            SuggestedStartLocation = options.SuggestedStartLocation;
            PickerCalls++;
            return Result;
        }
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<OpenFilePickerResult> OpenFilePickerWithResultAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<SaveFilePickerResult> SaveFilePickerWithResultAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri filePath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri folderPath)
        {
            RequestedStartPath = folderPath;
            return Task.FromResult<IStorageFolder?>(StartFolder ?? throw new NotSupportedException());
        }
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder wellKnownFolder) => throw new NotSupportedException();
    }

    private sealed class FixtureStorageFolder : IStorageFolder
    {
        public FixtureStorageFolder(Uri path) => Path = path;
        public string Name => "Fixture folder";
        public Uri Path { get; }
        public bool CanBookmark => false;
        public bool Disposed { get; private set; }
        public bool ThrowOnDispose { get; init; }
        public void Dispose()
        {
            Disposed = true;
            if (ThrowOnDispose) throw new IOException("Synthetic disposal failure");
        }
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
        public IAsyncEnumerable<IStorageItem> GetItemsAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetFolderAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFile?> GetFileAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFile?> CreateFileAsync(string name) => throw new NotSupportedException();
        public Task<IStorageFolder?> CreateFolderAsync(string name) => throw new NotSupportedException();
    }
}
