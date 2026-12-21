using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaAlbumsDialogRetryTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public MediaAlbumsDialogRetryTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Theory]
    [InlineData("io")]
    [InlineData("json")]
    [InlineData("invalid-data")]
    public void TransientReadFailureOffersReloadAndRecoversAlbumsAndActionsInSameWindow(string errorKind) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            MediaAlbumStore store = new(lease);
            MediaLibraryEntry firstEntry = MediaTagCountsTests.Entry(1);
            MediaLibraryEntry secondEntry = MediaTagCountsTests.Entry(2);
            MediaAlbumMemberKey firstKey = MediaAlbumMemberKey.Of(firstEntry)!.Value;
            MediaAlbumMemberKey secondKey = MediaAlbumMemberKey.Of(secondEntry)!.Value;
            SavedMediaAlbum recoveredAlbum = new(Guid.NewGuid(), "Recovered", [firstKey]);
            MediaAlbumSnapshot recoveredSnapshot = new(1, [recoveredAlbum], "recovered-identity");
            Exception failure = errorKind switch
            {
                "io" => new IOException("Transient album read error."),
                "json" => new JsonException("Transient malformed album file."),
                "invalid-data" => new InvalidDataException("Transient invalid album snapshot."),
                _ => throw new ArgumentOutOfRangeException(nameof(errorKind))
            };
            int attempts = 0;

            MediaAlbumsDialog dialog = new(store, [secondKey],
                (album, token) => Task.FromResult(MediaAlbumResolver.Resolve(album, [firstEntry, secondEntry], token: token)),
                CancellationToken.None)
            {
                ReadAlbumsOverride = async _ =>
                {
                    await Task.Yield();
                    if (Interlocked.Increment(ref attempts) == 1) throw failure;
                    return recoveredSnapshot;
                }
            };
            Window owner = new();
            owner.Show();
            try
            {
                _ = DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(dialog, owner);
                dialog.PlatformImpl?.Activated?.Invoke();

                Button reload = Find<Button>(dialog, "MediaAlbumsReload");
                Button create = Find<Button>(dialog, "MediaAlbumsCreate");
                Button add = Find<Button>(dialog, "MediaAlbumsAdd");
                Button more = Find<Button>(dialog, "MediaAlbumsMore");
                Button open = Find<Button>(dialog, "MediaAlbumsOpen");
                Button filterInMedia = Find<Button>(dialog, "MediaAlbumsFilterInMedia");
                Button close = Find<Button>(dialog, "MediaAlbumsClose");
                ListBox albums = Find<ListBox>(dialog, "MediaAlbumsList");
                WorkspaceEmptyState albumsEmpty = Find<WorkspaceEmptyState>(dialog, "MediaAlbumsEmpty");
                TextBlock status = Find<TextBlock>(dialog, "MediaAlbumsStatus");

                await BooruTestSupport.WaitAsync(
                    () => reload.IsEffectivelyVisible && reload.IsEnabled && ReadFailureIsVisible(dialog),
                    "failed initial album read");
                TextBlock error = Find<TextBlock>(dialog, "MediaAlbumsError");

                Assert.Equal(1, attempts);
                Assert.Null(dialog.LoadedAlbums);
                Assert.True(reload.IsVisible);
                Assert.True(reload.IsEnabled);
                Assert.Equal("MediaAlbumsReload", AutomationProperties.GetAutomationId(reload));
                Assert.Equal(Texts.T("media.albums.reload"), reload.Content);
                Assert.Equal("refresh-cw", IconButtons.KeyOf(reload));
                Assert.Contains(reload.GetVisualAncestors().OfType<Border>(), b => b.Classes.Contains("workspace-dialog-footer"));
                Assert.False(albumsEmpty.IsVisible);
                Assert.False(albums.IsEnabled);
                Assert.False(create.IsEnabled);
                Assert.False(add.IsEnabled);
                Assert.False(more.IsEnabled);
                Assert.False(open.IsEnabled);
                Assert.False(filterInMedia.IsEnabled);
                Assert.True(close.IsEnabled);
                Assert.False(status.IsVisible);
                Assert.True(error.IsEffectivelyVisible);
                Assert.Equal(Texts.T("media.albums.failed"), error.Text);
                Assert.Same(reload, dialog.FocusManager?.GetFocusedElement());

                reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                await BooruTestSupport.WaitAsync(
                    () => dialog.LoadedAlbums is { Count: 1 } && !reload.IsVisible && open.IsEnabled,
                    "recovered album list and actions");
                await BooruTestSupport.WaitAsync(() => dialog.ClientSize.Height == 520, "one album and one thumbnail fit the shorter dialog");

                Assert.Equal(2, attempts);
                Assert.True(dialog.IsVisible);
                SavedMediaAlbum loaded = Assert.Single(dialog.LoadedAlbums!);
                Assert.Equal(recoveredAlbum.Id, loaded.Id);
                Assert.Equal("Recovered", loaded.Name);
                Assert.False(reload.IsVisible);
                Assert.False(reload.IsEnabled);
                Assert.False(albumsEmpty.IsVisible);
                Assert.True(albums.IsVisible);
                Assert.True(albums.IsEnabled);
                Assert.Equal(1, albums.ItemCount);
                Assert.True(create.IsEnabled);
                Assert.True(add.IsEnabled);
                Assert.True(more.IsEnabled);
                Assert.True(open.IsEnabled);
                Assert.True(filterInMedia.IsEnabled);
                Assert.False(status.IsVisible);
                Assert.True(string.IsNullOrEmpty(status.Text));
                Assert.False(error.IsEffectivelyVisible);
                Assert.True(albums.IsFocused || albums.IsKeyboardFocusWithin);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                owner.Close();
            }
        });

    [Fact]
    public void DoubleClickingReloadWhileReadingStartsOnlyOneAttemptAndRecoversInSameWindow() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            MediaAlbumStore store = new(lease);
            MediaLibraryEntry entry = MediaTagCountsTests.Entry(1);
            MediaAlbumMemberKey key = MediaAlbumMemberKey.Of(entry)!.Value;
            SavedMediaAlbum album = new(Guid.NewGuid(), "SingleAttempt", [key]);
            MediaAlbumSnapshot snapshot = new(1, [album], "single-attempt");
            int attempts = 0;
            TaskCompletionSource<MediaAlbumSnapshot> secondRead = new(TaskCreationOptions.RunContinuationsAsynchronously);

            MediaAlbumsDialog dialog = new(store, [],
                (target, token) => Task.FromResult(MediaAlbumResolver.Resolve(target, [entry], token: token)),
                CancellationToken.None)
            {
                ReadAlbumsOverride = async _ =>
                {
                    int attempt = Interlocked.Increment(ref attempts);
                    if (attempt == 1)
                    {
                        await Task.Yield();
                        throw new IOException("Transient album read error.");
                    }
                    return await secondRead.Task;
                }
            };
            Window owner = new();
            owner.Show();
            try
            {
                _ = DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(dialog, owner);
                dialog.PlatformImpl?.Activated?.Invoke();

                Button reload = Find<Button>(dialog, "MediaAlbumsReload");
                Button create = Find<Button>(dialog, "MediaAlbumsCreate");
                TextBlock status = Find<TextBlock>(dialog, "MediaAlbumsStatus");

                await BooruTestSupport.WaitAsync(
                    () => reload.IsEffectivelyVisible && reload.IsEnabled && ReadFailureIsVisible(dialog),
                    "failed initial read before double click");
                TextBlock error = Find<TextBlock>(dialog, "MediaAlbumsError");
                Assert.Equal(1, attempts);

                reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.Equal(2, attempts);
                Assert.True(reload.IsVisible);
                Assert.False(reload.IsEnabled);
                Assert.Equal(Texts.T("savedSearch.working"), status.Text);
                Assert.False(error.IsEffectivelyVisible);
                Assert.Null(dialog.LoadedAlbums);

                secondRead.SetResult(snapshot);
                await BooruTestSupport.WaitAsync(
                    () => dialog.LoadedAlbums is { Count: 1 } && !reload.IsVisible && create.IsEnabled,
                    "completed single retry");

                Assert.Equal(2, attempts);
                Assert.Equal("SingleAttempt", Assert.Single(dialog.LoadedAlbums!).Name);
                Assert.True(dialog.IsVisible);
                Assert.False(reload.IsVisible);
                Assert.False(reload.IsEnabled);
                Assert.True(create.IsEnabled);
                Assert.False(status.IsVisible);
                Assert.False(error.IsEffectivelyVisible);
            }
            finally
            {
                secondRead.TrySetCanceled();
                if (dialog.IsVisible) dialog.Close();
                owner.Close();
            }
        });

    [Fact]
    public void SuccessfullyLoadedEmptyCollectionKeepsEmptyStateWithoutReload() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            MediaAlbumStore store = new(lease);
            TaskCompletionSource<MediaAlbumSnapshot> initialRead = new(TaskCreationOptions.RunContinuationsAsynchronously);

            MediaAlbumsDialog dialog = new(store, [],
                (_, _) => Task.FromResult<IReadOnlyList<MediaAlbumResolvedMember>>([]),
                CancellationToken.None)
            {
                ReadAlbumsOverride = _ => initialRead.Task
            };
            Window owner = new();
            owner.Show();
            try
            {
                _ = DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(dialog, owner);
                dialog.PlatformImpl?.Activated?.Invoke();

                Button reload = Find<Button>(dialog, "MediaAlbumsReload");
                Button create = Find<Button>(dialog, "MediaAlbumsCreate");
                ListBox albums = Find<ListBox>(dialog, "MediaAlbumsList");
                WorkspaceEmptyState empty = Find<WorkspaceEmptyState>(dialog, "MediaAlbumsEmpty");
                TextBlock status = Find<TextBlock>(dialog, "MediaAlbumsStatus");

                Assert.False(reload.IsVisible);
                Assert.False(reload.IsEnabled);
                Assert.False(empty.IsVisible);
                Assert.False(create.IsEnabled);

                initialRead.SetResult(new MediaAlbumSnapshot(0, [], string.Empty));
                await BooruTestSupport.WaitAsync(() => empty.IsVisible && create.IsEnabled, "empty album collection");

                Assert.NotNull(dialog.LoadedAlbums);
                Assert.Empty(dialog.LoadedAlbums);
                Assert.True(empty.IsVisible);
                Assert.False(albums.IsVisible);
                Assert.True(create.IsEnabled);
                Assert.False(reload.IsVisible);
                Assert.False(reload.IsEnabled);
                Assert.False(status.IsVisible);
                Assert.Same(create, dialog.FocusManager?.GetFocusedElement());
            }
            finally
            {
                initialRead.TrySetCanceled();
                if (dialog.IsVisible) dialog.Close();
                owner.Close();
            }
        });

    [Fact]
    public void FailedReadRetryingToEmptyCollectionRestoresEmptyStateAndHidesReload() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            MediaAlbumStore store = new(lease);
            int attempts = 0;

            MediaAlbumsDialog dialog = new(store, [],
                (_, _) => Task.FromResult<IReadOnlyList<MediaAlbumResolvedMember>>([]),
                CancellationToken.None)
            {
                ReadAlbumsOverride = async _ =>
                {
                    await Task.Yield();
                    if (Interlocked.Increment(ref attempts) == 1) throw new IOException("Transient album read error.");
                    return new MediaAlbumSnapshot(0, [], string.Empty);
                }
            };
            Window owner = new();
            owner.Show();
            try
            {
                _ = DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(dialog, owner);
                dialog.PlatformImpl?.Activated?.Invoke();

                Button reload = Find<Button>(dialog, "MediaAlbumsReload");
                Button create = Find<Button>(dialog, "MediaAlbumsCreate");
                ListBox albums = Find<ListBox>(dialog, "MediaAlbumsList");
                WorkspaceEmptyState empty = Find<WorkspaceEmptyState>(dialog, "MediaAlbumsEmpty");
                TextBlock status = Find<TextBlock>(dialog, "MediaAlbumsStatus");

                await BooruTestSupport.WaitAsync(() => reload.IsEffectivelyVisible && reload.IsEnabled && reload.IsFocused,
                    "focus on Reload after the failed initial read");
                Assert.False(empty.IsVisible);
                Assert.False(create.IsEnabled);

                reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                // The action moves from the list toolbar into the empty state on retry.
                await BooruTestSupport.WaitAsync(() => empty.IsEffectivelyVisible && create.IsEnabled && !reload.IsVisible
                    && create.IsFocused && create.Bounds.Width > 0, "focus on the empty collection's Create button");
                Assert.Same(create, empty.Action);

                Assert.Equal(2, attempts);
                Assert.NotNull(dialog.LoadedAlbums);
                Assert.Empty(dialog.LoadedAlbums);
                Assert.True(empty.IsVisible);
                Assert.False(albums.IsVisible);
                Assert.True(create.IsEnabled);
                Assert.False(reload.IsVisible);
                Assert.False(reload.IsEnabled);
                Assert.False(status.IsVisible);
                Assert.Same(create, dialog.FocusManager?.GetFocusedElement());
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                owner.Close();
            }
        });

    [Fact]
    public void ReloadActionTextIsTranslatedInBuiltInCatalogsAndAllBundledPacks()
    {
        const string key = "media.albums.reload";
        string english = BuiltInCatalog.English[key];
        string german = BuiltInCatalog.German[key];
        Assert.Equal("Reload", english);
        Assert.Equal("Erneut laden", german);
        Assert.NotEqual(key, english);
        Assert.NotEqual(key, german);
        Assert.NotEqual(english, german);

        Texts.SetLanguage("en");
        Assert.Equal(english, Texts.T(key));
        Texts.SetLanguage("de");
        Assert.Equal(german, Texts.T(key));

        IReadOnlyList<string> bundled = Texts.BundledPackCodes();
        Assert.Equal(10, bundled.Count);
        foreach (string code in bundled)
        {
            Texts.SetLanguage(code);
            string? own = Texts.Own(key);
            Assert.False(string.IsNullOrWhiteSpace(own), $"{code} is missing {key}");
            Assert.NotEqual(key, own);
            Assert.NotEqual(english, own);
            Assert.Equal(own, Texts.T(key));
        }
    }

    private static bool ReadFailureIsVisible(MediaAlbumsDialog dialog) => dialog.GetVisualDescendants().OfType<TextBlock>()
        .Any(error => error.Name == "MediaAlbumsError" && error.IsEffectivelyVisible && error.Text == Texts.T("media.albums.failed"));

    private static T Find<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
}
