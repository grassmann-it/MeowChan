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
        var picker = new Picker(failMetadata ? failure : new IOException(), failMetadata ? null : failure)
        {
            DisposeError = new InvalidOperationException("Cleanup failure")
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            MascotStore.PickAsync(picker, "Pick", "Images", CancellationToken.None));
        Assert.Same(failure, error);
        Assert.Equal(1, picker.DisposeCount);
    }

    [Fact]
    public async Task UnavailableLengthLeavesOwnershipWithThePick()
    {
        var picker = new Picker(new IOException());
        using (var pick = await MascotStore.PickAsync(picker, "Pick", "Images", CancellationToken.None))
        {
            Assert.NotNull(pick);
            Assert.Equal(0, pick.Length);
            Assert.Equal("cat.png", pick.Name);
            Assert.Equal(0, picker.DisposeCount);
        }
        Assert.Equal(1, picker.DisposeCount);
    }

    private sealed class PickedFile(Exception metadataError, Exception? nameError, Action dispose) : IStorageFile
    {
        public string Name => nameError == null ? "cat.png" : throw nameError;
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => Task.FromException<StorageItemProperties>(metadataError);
        public void Dispose() => dispose();
        public Uri Path => throw new NotSupportedException();
        public bool CanBookmark => false;
        public Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
    }

    private sealed class Picker(Exception metadataError, Exception? nameError = null) : IStorageProvider
    {
        internal int DisposeCount { get; private set; }
        internal Exception? DisposeError { get; init; }
        private void OnDispose()
        {
            DisposeCount++;
            if (DisposeError != null) throw DisposeError;
        }

        public bool CanOpen => true;
        public bool CanSave => false;
        public bool CanPickFolder => false;
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options)
        {
            PickedFile? file = new(metadataError, nameError, OnDispose);
            try
            {
                var result = Task.FromResult<IReadOnlyList<IStorageFile>>([file]);
                file = null; // The caller owns the returned storage item.
                return result;
            }
            finally { file?.Dispose(); }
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
}
