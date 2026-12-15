using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Import;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FolderPickerStatusDialogTests : IDisposable
{
    private readonly string _previous = Texts.Language;

    public FolderPickerStatusDialogTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previous);
    }

    [Fact]
    public void ManualImportDialogExplainsNonLocalAndProviderFailuresKeepsCancelSilentAndOnlyAddsLocalSelection() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string localFolder = Path.Combine(temp.Path, "picked-import");
            Directory.CreateDirectory(localFolder);
            FixtureStorageProvider provider = new();
            AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>().ToConstant(new FixtureStorageProviderFactory(provider));

            ManualImportPlan plan = new(
                [new ManualImportCandidate(Path.Combine(localFolder, "a.png"), "a.png", 10, SavedMediaKind.Image, ".png",
                    ManualImportDisposition.New, new string('a', 64), 0)],
                ManualImportPlanStatus.Ready, true, 1, 10, false, null);
            ManualImportSession session = new(
                (_, _, _) => Task.FromResult(plan),
                (_, _, _, _) => throw new InvalidOperationException(),
                DateTimeOffset.UnixEpoch);

            using ManualImportDialog dialog = new(session, () => temp.Path, () => null);
            dialog.Show();
            try
            {
                Assert.Same(provider, dialog.StorageProvider);
                dialog.BatchNameBox.Text = "Trip";
                Dispatcher.UIThread.RunJobs();
                Button addFolder = FindByName<Button>(dialog, "ManualImportAddFolder");
                TextBlock errorText = FindByName<TextBlock>(dialog, "ManualImportError");
                Border errorStrip = FindByName<Border>(dialog, DialogFrame.ErrorStripName);

                using FixtureStorageFolder remote = new(new Uri("content://fixture/remote"));
                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>([remote]);
                Click(addFolder);
                Assert.True(remote.Disposed);
                Assert.Empty(session.Roots);
                string englishLocalOnly = Texts.T("settings.pickerLocalOnly");
                Assert.Equal(englishLocalOnly, errorText.Text);
                Assert.True(errorStrip.IsVisible);
                Assert.Equal("Trip", dialog.BatchNameBox.Text);

                Texts.SetLanguage("de");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(Texts.T("settings.pickerLocalOnly"), errorText.Text);
                Assert.NotEqual(englishLocalOnly, errorText.Text);
                Texts.SetLanguage("en");
                Dispatcher.UIThread.RunJobs();

                int callsBeforeUnavailable = provider.PickerCalls;
                provider.CanPickFolder = false;
                Click(addFolder);
                Assert.Equal(callsBeforeUnavailable, provider.PickerCalls);
                Assert.Empty(session.Roots);
                Assert.Equal(Texts.T("setup.pickerFailed"), errorText.Text);
                Assert.True(errorStrip.IsVisible);

                provider.CanPickFolder = true;
                provider.Result = Task.FromException<IReadOnlyList<IStorageFolder>>(new IOException("Synthetic /private/secret picker failure"));
                Click(addFolder);
                Assert.Empty(session.Roots);
                Assert.Equal(Texts.T("setup.pickerFailed"), errorText.Text);
                Assert.DoesNotContain("secret", errorText.Text ?? string.Empty);
                Assert.DoesNotContain("/private/", errorText.Text ?? string.Empty);

                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>(Array.Empty<IStorageFolder>());
                Click(addFolder);
                Assert.Empty(session.Roots);
                Assert.Equal(string.Empty, errorText.Text);
                Assert.False(errorStrip.IsVisible);
                Assert.Equal("Trip", dialog.BatchNameBox.Text);

                using FixtureStorageFolder local = new(new Uri(localFolder));
                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>([local]);
                Click(addFolder);
                await session.WorkTask;
                Dispatcher.UIThread.RunJobs();
                Assert.True(local.Disposed);
                Assert.Equal([Path.TrimEndingDirectorySeparator(Path.GetFullPath(localFolder))], session.Roots);
                Assert.Equal(string.Empty, errorText.Text);
                Assert.False(errorStrip.IsVisible);
                Assert.Equal("Trip", dialog.BatchNameBox.Text);
            }
            finally { dialog.Close(); }
        });

    [Fact]
    public void FolderSourceDialogExplainsNonLocalAndProviderFailuresKeepsCancelSilentAndOnlyAppliesLocalSelection() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string existingDraft = Path.Combine(temp.Path, "existing-draft");
            string localFolder = Path.Combine(temp.Path, "picked-source");
            Directory.CreateDirectory(localFolder);
            FixtureStorageProvider provider = new();
            AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>().ToConstant(new FixtureStorageProviderFactory(provider));

            FolderSourceDialog dialog = new(new FolderSourceDialogServices(
                _ => FolderSourceError.None,
                (_, _, _) => throw new InvalidOperationException(),
                (_, _) => throw new InvalidOperationException()));
            dialog.Show();
            try
            {
                Assert.Same(provider, dialog.StorageProvider);
                dialog.FolderBox.Text = existingDraft;
                dialog.NameBox.Text = "Keep me";
                Dispatcher.UIThread.RunJobs();
                Button choose = FindByName<Button>(dialog, "FolderSourceChoose");
                Border errorStrip = FindByName<Border>(dialog, DialogFrame.ErrorStripName);

                using FixtureStorageFolder remote = new(new Uri("content://fixture/remote"));
                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>([remote]);
                Click(choose);
                Assert.True(remote.Disposed);
                Assert.Equal(existingDraft, dialog.FolderBox.Text);
                Assert.Equal("Keep me", dialog.NameBox.Text);
                string englishLocalOnly = Texts.T("settings.pickerLocalOnly");
                Assert.Equal(englishLocalOnly, dialog.ErrorText.Text);
                Assert.True(errorStrip.IsVisible);

                Texts.SetLanguage("de");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(Texts.T("settings.pickerLocalOnly"), dialog.ErrorText.Text);
                Assert.NotEqual(englishLocalOnly, dialog.ErrorText.Text);
                Texts.SetLanguage("en");
                Dispatcher.UIThread.RunJobs();

                int callsBeforeUnavailable = provider.PickerCalls;
                provider.CanPickFolder = false;
                Click(choose);
                Assert.Equal(callsBeforeUnavailable, provider.PickerCalls);
                Assert.Equal(existingDraft, dialog.FolderBox.Text);
                Assert.Equal(Texts.T("setup.pickerFailed"), dialog.ErrorText.Text);
                Assert.True(errorStrip.IsVisible);

                provider.CanPickFolder = true;
                provider.Result = Task.FromException<IReadOnlyList<IStorageFolder>>(new IOException("Synthetic /private/secret picker failure"));
                Click(choose);
                Assert.Equal(existingDraft, dialog.FolderBox.Text);
                Assert.Equal(Texts.T("setup.pickerFailed"), dialog.ErrorText.Text);
                Assert.DoesNotContain("secret", dialog.ErrorText.Text ?? string.Empty);
                Assert.DoesNotContain("/private/", dialog.ErrorText.Text ?? string.Empty);

                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>(Array.Empty<IStorageFolder>());
                Click(choose);
                Assert.Equal(existingDraft, dialog.FolderBox.Text);
                Assert.Equal("Keep me", dialog.NameBox.Text);
                Assert.Equal(string.Empty, dialog.ErrorText.Text);
                Assert.False(errorStrip.IsVisible);

                using FixtureStorageFolder local = new(new Uri(localFolder));
                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>([local]);
                Click(choose);
                Assert.True(local.Disposed);
                Assert.Equal(localFolder, dialog.FolderBox.Text);
                Assert.Equal("Keep me", dialog.NameBox.Text);
                Assert.Equal(string.Empty, dialog.ErrorText.Text);
                Assert.False(errorStrip.IsVisible);
            }
            finally { dialog.Close(); }
        });

    [Fact]
    public void FolderSourceDialogWithEmptyDraftKeepsNameEmptyUntilALocalFolderIsSelected() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string localFolder = Path.Combine(temp.Path, "holiday photos");
            Directory.CreateDirectory(localFolder);
            FixtureStorageProvider provider = new();
            AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>().ToConstant(new FixtureStorageProviderFactory(provider));

            FolderSourceDialog dialog = new(new FolderSourceDialogServices(
                _ => FolderSourceError.None,
                (_, _, _) => throw new InvalidOperationException(),
                (_, _) => throw new InvalidOperationException()));
            dialog.Show();
            try
            {
                Button choose = FindByName<Button>(dialog, "FolderSourceChoose");

                using FixtureStorageFolder remote = new(new Uri("content://fixture/remote"));
                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>([remote]);
                Click(choose);
                Assert.Equal(Texts.T("settings.pickerLocalOnly"), dialog.ErrorText.Text);
                Assert.True(string.IsNullOrEmpty(dialog.FolderBox.Text));
                Assert.True(string.IsNullOrEmpty(dialog.NameBox.Text));

                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>(Array.Empty<IStorageFolder>());
                Click(choose);
                Assert.Equal(string.Empty, dialog.ErrorText.Text);
                Assert.True(string.IsNullOrEmpty(dialog.FolderBox.Text));
                Assert.True(string.IsNullOrEmpty(dialog.NameBox.Text));

                using FixtureStorageFolder local = new(new Uri(localFolder));
                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>([local]);
                Click(choose);
                Assert.Equal(localFolder, dialog.FolderBox.Text);
                Assert.Equal("holiday photos", dialog.NameBox.Text);
                Assert.Equal(string.Empty, dialog.ErrorText.Text);
            }
            finally { dialog.Close(); }
        });

    [Theory]
    [InlineData("NewProfileChooseFolder")]
    [InlineData("NewProfileChooseDownloads")]
    [InlineData("NewProfileChooseMedia")]
    public void NewProfileDialogExplainsNonLocalAndProviderFailuresKeepsCancelSilentAndOnlyAppliesLocalSelection(string buttonName) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string initialFolder = Path.Combine(temp.Path, "initial-profile");
            string initialDownloads = Path.Combine(temp.Path, "initial-downloads");
            string initialMedia = Path.Combine(temp.Path, "initial-media");
            string localFolder = Path.Combine(temp.Path, "picked-folder");
            Directory.CreateDirectory(localFolder);
            FixtureStorageProvider provider = new();
            AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>().ToConstant(new FixtureStorageProviderFactory(provider));

            ProfileSwitchService service = new(null, new NoLauncher(), Path.Combine(temp.Path, "current-profile"),
                Path.Combine(temp.Path, "current-downloads"), () => Config.ProfileRegistryLimitDefault);
            using NewProfileDialog dialog = new(service, "en");
            dialog.Show();
            try
            {
                Assert.Same(provider, dialog.StorageProvider);
                dialog.NameBox.Text = "Cats";
                dialog.FolderBox.Text = initialFolder;
                dialog.DownloadsBox.Text = initialDownloads;
                dialog.MediaOption.IsChecked = true;
                dialog.MediaBox.Text = initialMedia;
                Dispatcher.UIThread.RunJobs();

                Button choose = FindByName<Button>(dialog, buttonName);
                Border errorStrip = FindByName<Border>(dialog, DialogFrame.ErrorStripName);
                void AssertUnchanged()
                {
                    Assert.Equal(initialFolder, dialog.FolderBox.Text);
                    Assert.Equal(initialDownloads, dialog.DownloadsBox.Text);
                    Assert.Equal(initialMedia, dialog.MediaBox.Text);
                }

                using FixtureStorageFolder remote = new(new Uri("content://fixture/remote"));
                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>([remote]);
                Click(choose);
                Assert.True(remote.Disposed);
                AssertUnchanged();
                string englishLocalOnly = Texts.T("settings.pickerLocalOnly");
                Assert.Equal(englishLocalOnly, dialog.ErrorText.Text);
                Assert.True(errorStrip.IsVisible);

                Texts.SetLanguage("de");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(Texts.T("settings.pickerLocalOnly"), dialog.ErrorText.Text);
                Assert.NotEqual(englishLocalOnly, dialog.ErrorText.Text);
                Texts.SetLanguage("en");
                Dispatcher.UIThread.RunJobs();

                int callsBeforeUnavailable = provider.PickerCalls;
                provider.CanPickFolder = false;
                Click(choose);
                Assert.Equal(callsBeforeUnavailable, provider.PickerCalls);
                AssertUnchanged();
                Assert.Equal(Texts.T("setup.pickerFailed"), dialog.ErrorText.Text);
                Assert.True(errorStrip.IsVisible);

                provider.CanPickFolder = true;
                provider.Result = Task.FromException<IReadOnlyList<IStorageFolder>>(new IOException("Synthetic /private/secret picker failure"));
                Click(choose);
                AssertUnchanged();
                Assert.Equal(Texts.T("setup.pickerFailed"), dialog.ErrorText.Text);
                Assert.DoesNotContain("secret", dialog.ErrorText.Text ?? string.Empty);
                Assert.DoesNotContain("/private/", dialog.ErrorText.Text ?? string.Empty);

                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>(Array.Empty<IStorageFolder>());
                Click(choose);
                AssertUnchanged();
                Assert.Equal(string.Empty, dialog.ErrorText.Text);
                Assert.False(errorStrip.IsVisible);

                using FixtureStorageFolder local = new(new Uri(localFolder));
                provider.Result = Task.FromResult<IReadOnlyList<IStorageFolder>>([local]);
                Click(choose);
                Assert.True(local.Disposed);
                Assert.Equal(buttonName == "NewProfileChooseFolder" ? localFolder : initialFolder, dialog.FolderBox.Text);
                Assert.Equal(buttonName == "NewProfileChooseDownloads" ? localFolder : initialDownloads, dialog.DownloadsBox.Text);
                Assert.Equal(buttonName == "NewProfileChooseMedia" ? localFolder : initialMedia, dialog.MediaBox.Text);
                Assert.Equal(string.Empty, dialog.ErrorText.Text);
                Assert.False(errorStrip.IsVisible);
            }
            finally { dialog.Close(); }
        });

    [Fact]
    public void ReusedFolderPickerMessagesExistInAllTwelveLanguagesWithoutRawPlaceholders()
    {
        Assert.Equal(12, Texts.Languages.Count);
        foreach (string code in Texts.Languages.Select(language => language.Code))
        {
            Texts.SetLanguage(code);
            foreach (string key in new[] { "settings.pickerLocalOnly", "setup.pickerFailed" })
            {
                string? own = Texts.Own(key);
                Assert.False(string.IsNullOrWhiteSpace(own), code + " lacks " + key);
                string text = Texts.T(key);
                Assert.NotEqual(key, text);
                Assert.DoesNotContain("{0}", text);
            }
        }
    }

    private static T FindByName<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetLogicalDescendants().OfType<T>(), control => control.Name == name);

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class NoLauncher : IProfileLauncher
    {
        public void Launch(string profileDirectory, string? mediaFolder = null) { }
    }

    private sealed class FixtureStorageProviderFactory(IStorageProvider provider) : IStorageProviderFactory
    {
        public IStorageProvider CreateProvider(TopLevel topLevel) => provider;
    }

    private sealed class FixtureStorageProvider : IStorageProvider
    {
        public bool CanOpen => false;
        public bool CanSave => false;
        public bool CanPickFolder { get; set; } = true;
        public int PickerCalls { get; private set; }
        public Task<IReadOnlyList<IStorageFolder>> Result { get; set; } = Task.FromResult<IReadOnlyList<IStorageFolder>>(Array.Empty<IStorageFolder>());

        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options)
        {
            Assert.False(options.AllowMultiple);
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
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri folderPath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder wellKnownFolder) => throw new NotSupportedException();
    }

    private sealed class FixtureStorageFolder(Uri path) : IStorageFolder
    {
        public string Name => "Fixture folder";
        public Uri Path => path;
        public bool CanBookmark => false;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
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
