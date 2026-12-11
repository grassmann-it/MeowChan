using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Lifecycle;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ManagedMediaStopCountTests
{
    private static readonly byte[] SamplePng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII=");

    [Theory]
    [InlineData(2, 1, "de", "Angehalten. 2 Bilder endgültig gelöscht.")]
    [InlineData(0, 3, "de", "Angehalten. 0 Bilder endgültig gelöscht.")]
    [InlineData(2, 1, "en", "Stopped. Permanently deleted 2 images.")]
    [InlineData(0, 3, "en", "Stopped. Permanently deleted 0 images.")]
    public void EmptyTrashStopReportsConfirmedCountAndMatchesReloadedList(int stopAt, int remaining, string language,
        string expectedStatus) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage(language);
        try
        {
            using TempDirectory folder = new();
            await using DesktopSessionHost host = new(CreateProfile(folder.Path), providers: []);
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            for (int index = 1; index <= 3; index++)
            {
                string path = await WriteFileAsync(folder.Path, $"trash-{index}.png", SamplePng);
                ManagedMediaEntry entry = await host.ImportManagedImagePathAsync(path, default);
                await host.MoveManagedImageToTrashAsync(entry, default);
            }

            Window owner = new() { Width = 900, Height = 750 };
            owner.Show();
            ManagedMediaDialog dialog = new(host, _ => throw new InvalidOperationException("Unexpected legacy trash."));
            try
            {
                Task shown = dialog.ShowDialog(owner);
                TabControl tabs = Find<TabControl>(dialog, "ManagedMediaTabs");
                TabItem trashTab = Find<TabItem>(dialog, "ManagedMediaTrashTab");
                Button stop = Find<Button>(dialog, "ManagedMediaStop");
                Button close = Find<Button>(dialog, "ManagedMediaClose");
                TextBlock status = Find<TextBlock>(dialog, "ManagedMediaStatus");

                await BooruTestSupport.WaitAsync(
                    () => close.IsEffectivelyEnabled && Equals(trashTab.Header, ManagedMediaDialog.TabHeader(Texts.T("media.managed.trash"), 3)),
                    "managed trash loaded");

                tabs.SelectedIndex = 1;
                dialog.UpdateLayout();
                ListBox trash = Find<ListBox>(dialog, "ManagedMediaTrash");
                Assert.Equal(3, trash.ItemCount);
                await BooruTestSupport.WaitAsync(() => trash.IsEffectivelyVisible, "managed trash tab visible");
                Button emptyTrash = Find<Button>(tabs, "ManagedMediaEmptyTrash");
                await BooruTestSupport.WaitAsync(() => emptyTrash.IsEffectivelyVisible && emptyTrash.IsEffectivelyEnabled,
                    "empty trash action ready");

                TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
                dialog.BeforeBatchStepForTests = (index, token) =>
                {
                    if (index != stopAt) return Task.CompletedTask;
                    reached.TrySetResult();
                    return Task.Delay(TimeSpan.FromSeconds(10), token);
                };

                Click(emptyTrash);
                Window confirm = await PromptAsync(dialog, "ManagedMediaPurgeConfirm");
                Click(Find<Button>(confirm, "ManagedMediaPurgeConfirm.accept"));
                await BooruTestSupport.WaitAsync(() => reached.Task.IsCompleted && stop.IsVisible && stop.IsEffectivelyEnabled,
                    "purge batch reached stop point");

                Click(stop);
                await BooruTestSupport.WaitAsync(() => !stop.IsVisible && close.IsEffectivelyEnabled,
                    "stopped purge reloaded");
                dialog.UpdateLayout();

                Assert.True(status.IsVisible);
                Assert.Equal(expectedStatus, status.Text);
                Assert.Equal(Texts.T("media.managed.stoppedSummary", Texts.Count("media.managed.purged", stopAt)), status.Text);
                Assert.Equal(remaining, trash.ItemCount);
                Assert.Equal(ManagedMediaDialog.TabHeader(Texts.T("media.managed.trash"), remaining), trashTab.Header);
                IReadOnlyList<ManagedMediaEntry> storedTrash = await host.ListManagedImagesAsync(true, default);
                Assert.Equal(remaining, storedTrash.Count);
                Assert.Equal(
                    storedTrash.Select(entry => entry.Id).Order().ToArray(),
                    trash.Items.OfType<ManagedMediaEntry>().Select(entry => entry.Id).Order().ToArray());

                Click(close);
                await shown;
            }
            finally { owner.Close(); }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    });

    [Theory]
    [InlineData(2, "de", "Angehalten. 2 Bilder importiert.")]
    [InlineData(0, "de", "Angehalten. 0 Bilder importiert.")]
    [InlineData(2, "en", "Stopped. Imported 2 images.")]
    [InlineData(0, "en", "Stopped. Imported 0 images.")]
    public void ImportStopReportsConfirmedCountAndMatchesReloadedList(int stopAt, string language, string expectedStatus) =>
        BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage(language);
        try
        {
            using TempDirectory folder = new();
            await using DesktopSessionHost host = new(CreateProfile(folder.Path), providers: []);
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            string firstPath = await WriteFileAsync(folder.Path, "import-1.png", SamplePng);
            string secondPath = await WriteFileAsync(folder.Path, "import-2.png", SamplePng);
            string thirdPath = await WriteFileAsync(folder.Path, "import-3.png", SamplePng);
            using PickedLocalFile first = new(firstPath);
            using PickedLocalFile second = new(secondPath);
            using PickedLocalFile third = new(thirdPath);

            Window owner = new() { Width = 900, Height = 750 };
            owner.Show();
            ManagedMediaDialog dialog = new(host, _ => throw new InvalidOperationException("Unexpected legacy trash."))
            {
                StorageProviderForTests = new FixedOpenPicker([first, second, third])
            };
            try
            {
                Task shown = dialog.ShowDialog(owner);
                TabItem imagesTab = Find<TabItem>(dialog, "ManagedMediaImagesTab");
                ListBox images = Find<ListBox>(dialog, "ManagedMediaImages");
                Button import = Find<Button>(dialog, "ManagedMediaImport");
                Button stop = Find<Button>(dialog, "ManagedMediaStop");
                Button close = Find<Button>(dialog, "ManagedMediaClose");
                TextBlock status = Find<TextBlock>(dialog, "ManagedMediaStatus");

                await BooruTestSupport.WaitAsync(
                    () => import.IsEffectivelyEnabled && close.IsEffectivelyEnabled
                        && Equals(imagesTab.Header, ManagedMediaDialog.TabHeader(Texts.T("media.managed.open"), 0)),
                    "managed images loaded");

                TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
                dialog.BeforeBatchStepForTests = (index, token) =>
                {
                    if (index != stopAt) return Task.CompletedTask;
                    reached.TrySetResult();
                    return Task.Delay(TimeSpan.FromSeconds(10), token);
                };

                Click(import);
                await BooruTestSupport.WaitAsync(() => reached.Task.IsCompleted && stop.IsVisible && stop.IsEffectivelyEnabled,
                    "import batch reached stop point");

                Click(stop);
                await BooruTestSupport.WaitAsync(() => !stop.IsVisible && close.IsEffectivelyEnabled,
                    "stopped import reloaded");
                dialog.UpdateLayout();

                Assert.True(status.IsVisible);
                Assert.Equal(expectedStatus, status.Text);
                Assert.Equal(Texts.T("media.managed.stoppedSummary", Texts.Count("media.managed.imported", stopAt)), status.Text);
                Assert.Equal(stopAt, images.ItemCount);
                Assert.Equal(ManagedMediaDialog.TabHeader(Texts.T("media.managed.open"), stopAt), imagesTab.Header);
                IReadOnlyList<ManagedMediaEntry> storedImages = await host.ListManagedImagesAsync(false, default);
                Assert.Equal(stopAt, storedImages.Count);
                Assert.Equal(
                    storedImages.Select(entry => entry.Id).Order().ToArray(),
                    images.Items.OfType<ManagedMediaEntry>().Select(entry => entry.Id).Order().ToArray());
                Assert.True(first.Disposed && second.Disposed && third.Disposed);

                Click(close);
                await shown;
            }
            finally { owner.Close(); }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    });

    [Fact]
    public void ImportStopKeepsConfirmedSingularCountAndEarlierFailureDetail() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory folder = new();
            await using DesktopSessionHost host = new(CreateProfile(folder.Path), providers: []);
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            string validPath = await WriteFileAsync(folder.Path, "valid.png", SamplePng);
            string brokenPath = await WriteFileAsync(folder.Path, "broken.png", "not an image"u8.ToArray());
            string skippedPath = await WriteFileAsync(folder.Path, "skipped.png", SamplePng);
            using PickedLocalFile valid = new(validPath);
            using PickedLocalFile broken = new(brokenPath);
            using PickedLocalFile skipped = new(skippedPath);

            Window owner = new() { Width = 900, Height = 750 };
            owner.Show();
            ManagedMediaDialog dialog = new(host, _ => throw new InvalidOperationException("Unexpected legacy trash."))
            {
                StorageProviderForTests = new FixedOpenPicker([valid, broken, skipped])
            };
            try
            {
                Task shown = dialog.ShowDialog(owner);
                ListBox images = Find<ListBox>(dialog, "ManagedMediaImages");
                Button import = Find<Button>(dialog, "ManagedMediaImport");
                Button stop = Find<Button>(dialog, "ManagedMediaStop");
                Button close = Find<Button>(dialog, "ManagedMediaClose");
                TextBlock status = Find<TextBlock>(dialog, "ManagedMediaStatus");

                await BooruTestSupport.WaitAsync(() => import.IsEffectivelyEnabled && close.IsEffectivelyEnabled,
                    "managed images loaded");

                TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
                dialog.BeforeBatchStepForTests = (index, token) =>
                {
                    if (index != 2) return Task.CompletedTask;
                    reached.TrySetResult();
                    return Task.Delay(TimeSpan.FromSeconds(10), token);
                };

                Click(import);
                await BooruTestSupport.WaitAsync(() => reached.Task.IsCompleted && stop.IsVisible && stop.IsEffectivelyEnabled,
                    "import batch reached third item");

                Click(stop);
                await BooruTestSupport.WaitAsync(() => !stop.IsVisible && close.IsEffectivelyEnabled,
                    "stopped import with failure reloaded");

                Assert.True(status.IsVisible);
                Assert.Equal(
                    "Stopped. Imported 1 image. 1 import failed. The selected file is not a supported image format.",
                    status.Text);
                Assert.Equal(1, images.ItemCount);
                Assert.Single(await host.ListManagedImagesAsync(false, default));
                Assert.True(valid.Disposed && broken.Disposed && skipped.Disposed);

                Click(close);
                await shown;
            }
            finally { owner.Close(); }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    });

    private static string CreateProfile(string root)
    {
        string profile = Path.Combine(root, "profile");
        new Config
        {
            DownloadPath = Path.Combine(root, "downloads"), DownloadsPaused = true,
            AutomaticUpdateChecks = false, MinimumFreeSpaceGiB = 0
        }.SaveConfig(profile);
        return profile;
    }

    private static async Task<string> WriteFileAsync(string directory, string name, byte[] bytes)
    {
        string path = Path.Combine(directory, name);
        await File.WriteAllBytesAsync(path, bytes);
        return path;
    }

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static T Find<T>(Control parent, string id) where T : Control => Assert.Single(parent.GetVisualDescendants().OfType<T>(),
        control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);

    private static async Task<Window> PromptAsync(Window owner, string id)
    {
        await BooruTestSupport.WaitAsync(() => owner.OwnedWindows.Any(Matches), id);
        return Assert.Single(owner.OwnedWindows, Matches);
        bool Matches(Window window) => window.IsVisible && AutomationProperties.GetAutomationId(window) == id;
    }

    private sealed class FixedOpenPicker(IReadOnlyList<IStorageFile> files) : IStorageProvider
    {
        public bool CanOpen => true;
        public bool CanSave => false;
        public bool CanPickFolder => false;
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) => Task.FromResult(files);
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

    private sealed class PickedLocalFile(string localPath) : IStorageFile
    {
        public string Name => System.IO.Path.GetFileName(localPath);
        public Uri Path { get; } = new Uri(localPath);
        public bool CanBookmark => false;
        internal bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
        public Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
    }
}

[Collection("Localization")]
public sealed class ManagedMediaStopLocalizationTests : IDisposable
{
    public ManagedMediaStopLocalizationTests() => Reset();
    public void Dispose() => Reset();

    private static void Reset()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public static TheoryData<string> AllLanguages()
    {
        Texts.Initialize();
        TheoryData<string> data = new();
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes())) data.Add(code);
        return data;
    }

    [Theory]
    [InlineData("en", 0, "Stopped. Imported 0 images.", "Stopped. Permanently deleted 0 images.")]
    [InlineData("en", 1, "Stopped. Imported 1 image.", "Stopped. Permanently deleted 1 image.")]
    [InlineData("en", 2, "Stopped. Imported 2 images.", "Stopped. Permanently deleted 2 images.")]
    [InlineData("de", 0, "Angehalten. 0 Bilder importiert.", "Angehalten. 0 Bilder endgültig gelöscht.")]
    [InlineData("de", 1, "Angehalten. 1 Bild importiert.", "Angehalten. 1 Bild endgültig gelöscht.")]
    [InlineData("de", 2, "Angehalten. 2 Bilder importiert.", "Angehalten. 2 Bilder endgültig gelöscht.")]
    public void StoppedSummaryJoinsExistingPluralTextsInEnglishAndGerman(string code, int count,
        string expectedImport, string expectedPurge)
    {
        Texts.SetLanguage(code);
        Assert.Equal(expectedImport, Texts.T("media.managed.stoppedSummary", Texts.Count("media.managed.imported", count)));
        Assert.Equal(expectedPurge, Texts.T("media.managed.stoppedSummary", Texts.Count("media.managed.purged", count)));
    }

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public void StoppedSummaryIsTranslatedAndPreservesTheCountSentenceInEveryLanguage(string code)
    {
        Texts.SetLanguage(code);
        string purged = Texts.Count("media.managed.purged", 2);
        string text = Texts.T("media.managed.stoppedSummary", purged);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.Contains(purged, text, StringComparison.Ordinal);
        Assert.DoesNotContain("{0}", text, StringComparison.Ordinal);
        if (code != "en") Assert.NotEqual("Stopped. " + purged, text);
    }
}
