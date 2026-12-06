using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruSearchMemoryDialogTests
{
    [Fact]
    public void ALatePinKeepsAChangedDraftAndTheUsersNewFocus() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruSearchMemoryStore store = new(lease);
        BooruSearchMemoryScope scope = new("danbooru", "https://danbooru.donmai.us");
        BooruSearchMemoryDialog dialog = new(store, scope, "Danbooru", pins: true, _ => true, () => false, null);
        Window owner = new();
        owner.Show();
        var shown = dialog.ShowDialog<object?>(owner);
        Window window = Assert.Single(owner.OwnedWindows);
        window.PlatformImpl!.Activated?.Invoke();
        TextBox tag = window.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "BooruPinnedSearchTagsTag");
        Button close = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruPinnedSearchTagsClose");
        Button pin = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruPinnedSearchTagsPin");
        TaskCompletionSource acquired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        Task<int>? blocked = null;
        try
        {
            tag.Text = "red_fox";
            await BooruTestSupport.WaitAsync(() => tag.IsFocused && pin.IsEnabled, "the ready pin editor");
            blocked = Task.Run(() => lease.RunExclusive(() =>
            {
                acquired.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)), "release the delayed pin");
                return 0;
            }));
            await acquired.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            tag.Text = "red_fox";
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            tag.Text = "blue_fox";
            Assert.True(close.Focus(NavigationMethod.Tab));
            release.Set();
            ListBox pins = window.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "BooruPinnedSearchTagsList");
            await BooruTestSupport.WaitAsync(() => Equals(pins.SelectedItem, "red_fox"), "the completed pin");
            Assert.Equal("blue_fox", tag.Text);
            Assert.True(close.IsFocused);
        }
        finally
        {
            release.Set();
            if (blocked is not null) await blocked;
            dialog.Close();
            owner.Close();
            await shown;
        }
    });

    [Fact]
    public void EscapeCancelsTheClearPromptFirstAndKeepsTheHistoryUntilTheSecondPress() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruSearchMemoryStore store = new(lease);
        BooruSearchMemoryScope scope = new("danbooru", "https://danbooru.donmai.us");
        await store.RememberAsync(scope, "red_fox");
        await store.RememberAsync(scope, "blue_fox");
        BooruSearchMemoryDialog dialog = new(store, scope, "Danbooru", pins: false, _ => true, () => false, null);
        Window owner = new();
        owner.Show();
        var shown = dialog.ShowDialog<object?>(owner);
        Window window = Assert.Single(owner.OwnedWindows);
        window.PlatformImpl!.Activated?.Invoke();
        ListBox history = window.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "BooruSearchHistoryList");
        Button clear = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruSearchHistoryClear");
        Button cancel = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruSearchHistoryClearCancel");
        try
        {
            await BooruTestSupport.WaitAsync(() => history.ItemCount == 2 && clear.IsEnabled && history.SelectedItem is not null,
                "the loaded history");
            history.SelectedItem = history.Items[1];
            object selected = history.SelectedItem!;
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(cancel.IsEffectivelyVisible);
            Assert.True(cancel.IsFocused);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.True(window.IsVisible);
            Assert.False(cancel.IsEffectivelyVisible);
            Assert.True(clear.IsFocused);
            Assert.True(clear.IsEnabled);
            Assert.Equal(2, history.ItemCount);
            Assert.Same(selected, history.SelectedItem);
            Assert.Equal(["blue_fox", "red_fox"], await store.ReadAsync(scope, pins: false));
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            await shown;
            Assert.False(window.IsVisible);
        }
        finally
        {
            dialog.Close();
            owner.Close();
            await shown;
        }
    });
}
