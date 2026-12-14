using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaAlbumKeyboardTests
{
    [Fact]
    public void EnterOnAnUnavailableMemberKeepsTheAlbumOpen() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            MediaAlbumStore store = new(lease);
            MediaLibraryEntry available = MediaTagCountsTests.Entry(1);
            MediaAlbumMemberKey availableKey = MediaAlbumMemberKey.Of(available)!.Value;
            MediaAlbumMemberKey missingKey = MediaAlbumMemberKey.Of(MediaTagCountsTests.Entry(2))!.Value;
            await store.CreateAsync(await store.ReadAsync(), "Album", [availableKey, missingKey]);
            MediaAlbumsDialog dialog = new(store, [],
                (album, token) => Task.FromResult(MediaAlbumResolver.Resolve(album, [available], token: token)),
                CancellationToken.None);
            Window owner = new();
            owner.Show();
            try
            {
                var closed = DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(dialog, owner);
                dialog.PlatformImpl!.Activated?.Invoke();
                ListBox members = dialog.GetVisualDescendants().OfType<ListBox>()
                    .Single(control => control.Name == "MediaAlbumsMembers");
                await BooruTestSupport.WaitAsync(() => members.IsEffectivelyEnabled && members.ItemCount == 2,
                    "album members");

                // The focused row, not a still-selected different member, owns Enter.
                PressEnterOnMember(1, select: false);
                Assert.True(dialog.IsVisible);
                Assert.False(closed.IsCompleted);
                Assert.Equal(availableKey, Assert.IsType<MediaAlbumResolvedMember>(members.SelectedItem).Key);

                PressEnterOnMember(0);
                var opened = Assert.IsType<MediaAlbumOpenRequest>(await closed.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Equal(availableKey, opened.StartMember);

                void PressEnterOnMember(int index, bool select = true)
                {
                    if (select) members.SelectedIndex = index;
                    var row = Assert.IsType<ListBoxItem>(members.ContainerFromIndex(index));
                    Assert.True(row.Focus(NavigationMethod.Tab));
                    dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                    (dialog.IsVisible ? dialog : owner).KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                }
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                owner.Close();
            }
        });

    [Fact]
    public void TheMemberGridVirtualizesFiveHundredEntriesAndKeepsMissingMembersSelectable() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            MediaAlbumStore store = new(lease);
            MediaLibraryEntry[] entries = Enumerable.Range(1, 520)
                .Select(index => MediaTagCountsTests.Entry(index) with { Sha256 = $"{index:x64}" }).ToArray();
            MediaAlbumMemberKey[] keys = entries.Select(entry => MediaAlbumMemberKey.Of(entry)!.Value).ToArray();
            Assert.Equal(520, keys.Distinct().Count());
            await store.CreateAsync(await store.ReadAsync(), "Album", keys);
            var dialog = new MediaAlbumsDialog(store, [],
                (album, token) => Task.FromResult(MediaAlbumResolver.Resolve(album, entries[1..], token: token)),
                CancellationToken.None);
            Window owner = new();
            owner.Show();
            try
            {
                _ = DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(dialog, owner);
                ListBox members = dialog.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "MediaAlbumsMembers");
                await BooruTestSupport.WaitAsync(() => members.ItemCount == keys.Length && members.ContainerFromIndex(0) != null,
                    "initial members");
                Assert.IsType<MeowChan.Desktop.MediaTilePanel>(members.ItemsPanelRoot);
                Assert.InRange(members.GetRealizedContainers().Count(), 1, 60);
                Assert.Null(Assert.IsType<MediaAlbumResolvedMember>(members.SelectedItem).Tile);
                members.SelectedIndex = keys.Length - 1;
                members.ScrollIntoView(members.SelectedIndex);
                ContextGestures.Settle(dialog);
                Assert.Equal(keys[^1], Assert.IsType<MediaAlbumResolvedMember>(members.SelectedItem).Key);
                Assert.NotNull(members.ContainerFromIndex(members.SelectedIndex));
                Assert.Null(members.ContainerFromIndex(0));
                Assert.InRange(members.GetRealizedContainers().Count(), 1, 60);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                owner.Close();
            }
        });

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void MovingAMemberKeepsKeyboardFocusOnItsNewRowAndTabReachesTheNextAction(int direction) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            MediaAlbumStore store = new(lease);
            MediaLibraryEntry[] entries = [MediaTagCountsTests.Entry(1), MediaTagCountsTests.Entry(2), MediaTagCountsTests.Entry(3)];
            MediaAlbumMemberKey[] keys = entries.Select(entry => MediaAlbumMemberKey.Of(entry)!.Value).ToArray();
            await store.CreateAsync(await store.ReadAsync(), "Album", keys);
            MediaAlbumsDialog dialog = new(store, [], (album, token) => Task.FromResult(MediaAlbumResolver.Resolve(album, entries, token: token)),
                CancellationToken.None);
            Window owner = new();
            owner.Show();
            try
            {
                var closed = DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(dialog, owner);
                dialog.PlatformImpl!.Activated?.Invoke();
                ListBox list = Find<ListBox>("MediaAlbumsMembers");
                await BooruTestSupport.WaitAsync(() => list.IsEffectivelyEnabled && list.ItemCount == keys.Length, "album members");
                list.SelectedIndex = 1;
                Button up = Find<Button>("MediaAlbumsUp"), down = Find<Button>("MediaAlbumsDown");
                Button move = direction < 0 ? up : down;
                Assert.True(move.Focus(NavigationMethod.Tab));
                Press(PhysicalKey.Space);

                int moved = 1 + direction;
                await BooruTestSupport.WaitAsync(() => list.IsEffectivelyEnabled && list.SelectedIndex == moved, "moved album member");
                Assert.Equal(keys[1], Assert.IsType<MediaAlbumResolvedMember>(list.SelectedItem).Key);
                ListBoxItem focusedRow = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(moved));
                Assert.Same(focusedRow, dialog.FocusManager!.GetFocusedElement());
                Press(PhysicalKey.Tab);
                Assert.Same(direction < 0 ? down : up, dialog.FocusManager.GetFocusedElement());
                Assert.Equal(keys[1], Assert.Single((await store.ReadAsync()).Albums).Members[moved]);
                Assert.True(focusedRow.Focus(NavigationMethod.Tab));
                Press(PhysicalKey.Enter);
                var opened = Assert.IsType<MediaAlbumOpenRequest>(await closed.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Equal(keys[1], opened.StartMember);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                owner.Close();
            }

            T Find<T>(string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

            void Press(PhysicalKey key)
            {
                dialog.KeyPressQwerty(key, RawInputModifiers.None);
                (dialog.IsVisible ? dialog : owner).KeyReleaseQwerty(key, RawInputModifiers.None);
            }
        });
}
