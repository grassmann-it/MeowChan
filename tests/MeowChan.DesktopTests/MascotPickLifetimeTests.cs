using Avalonia.Platform.Storage;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class MascotPickLifetimeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedHandoffReleasesFileOnceAndKeepsOriginalError(bool failMetadata)
    {
        var failure = new InvalidOperationException();
        using var file = new PickedFile(failMetadata ? failure : new IOException(), failMetadata ? null : failure)
        {
            DisposeError = new InvalidOperationException("Cleanup failure")
        };
        var picker = new Picker([file]);
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                MascotStore.PickAsync(picker, "Pick", "Images", CancellationToken.None));
            Assert.Same(failure, error);
            Assert.Equal(1, file.DisposeCount);
        }
        finally
        {
            file.DisarmCleanup();
        }
    }

    [Fact]
    public async Task UnavailableLengthLeavesOwnershipWithThePick()
    {
        using var file = new PickedFile(new IOException());
        var picker = new Picker([file]);
        try
        {
            using (var pick = await MascotStore.PickAsync(picker, "Pick", "Images", CancellationToken.None))
            {
                Assert.NotNull(pick);
                Assert.Equal(0, pick.Length);
                Assert.Equal("cat.png", pick.Name);
                Assert.Equal(0, file.DisposeCount);
            }
            Assert.Equal(1, file.DisposeCount);
        }
        finally
        {
            file.DisarmCleanup();
        }
    }

    private sealed class PickedFile(Exception metadataError, Exception? nameError = null) : IStorageFile
    {
        private bool _cleanupDisarmed;
        internal int DisposeCount { get; private set; }
        internal Exception? DisposeError { get; init; }
        internal void DisarmCleanup() => _cleanupDisarmed = true;

        public string Name => nameError == null ? "cat.png" : throw nameError;
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => Task.FromException<StorageItemProperties>(metadataError);
        public void Dispose()
        {
            if (_cleanupDisarmed) return;
            DisposeCount++;
            if (DisposeError != null) throw DisposeError;
        }
        public Uri Path => throw new NotSupportedException();
        public bool CanBookmark => false;
        public Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
    }

    private sealed class Picker(IReadOnlyList<IStorageFile> files) : IStorageProvider
    {
        public bool CanOpen => true;
        public bool CanSave => false;
        public bool CanPickFolder => false;
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) =>
            Task.FromResult(files);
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
}
