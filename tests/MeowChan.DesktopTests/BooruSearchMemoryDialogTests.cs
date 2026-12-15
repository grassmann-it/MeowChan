using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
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
        await store.PinAsync(scope, "old_fox");
        BooruSearchMemoryDialog dialog = new(store, scope, "Danbooru", pins: true, _ => true, () => false, null);
        Window owner = new();
        owner.Show();
        var shown = dialog.ShowDialog<object?>(owner);
        Window window = Assert.Single(owner.OwnedWindows);
        window.PlatformImpl!.Activated?.Invoke();
        TextBox tag = window.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "BooruPinnedSearchTagsTag");
        Button close = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruPinnedSearchTagsClose");
        Button pin = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruPinnedSearchTagsPin");
        Button remove = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruPinnedSearchTagsRemove");
        ListBox pins = window.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "BooruPinnedSearchTagsList");
        TextBlock working = window.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == DialogFooter.StatusName);
        TaskCompletionSource acquired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        Task<int>? blocked = null;
        try
        {
            tag.Text = "red_fox";
            await BooruTestSupport.WaitAsync(() => tag.IsFocused && pin.IsEnabled && Equals(pins.SelectedItem, "old_fox"), "the ready pin editor");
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
            Assert.Equal(Texts.T("savedSearch.working"), working.Text);
            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() => LabelMatches(pin, "booru.searchMemory.pin"), "localized Pin action");
            Assert.True(LabelMatches(remove, "booru.searchMemory.unpin"));
            Assert.True(LabelMatches(close, "action.close"));
            Assert.Equal(Texts.T("savedSearch.working"), working.Text);
            Assert.Equal("old_fox", pins.SelectedItem);
            Assert.False(pin.IsEnabled);
            Assert.True(close.IsFocused);

            release.Set();
            await BooruTestSupport.WaitAsync(() => Equals(pins.SelectedItem, "red_fox"), "the completed pin");
            Assert.Equal("blue_fox", tag.Text);
            Assert.True(close.IsFocused);
            Assert.True(pin.IsEnabled && remove.IsEnabled);
            Assert.Empty(working.Text!);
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
        BooruSearchMemoryDialog dialog = new(store, scope, "Danbooru", pins: false, _ => true, () => true, null);
        Window owner = new();
        owner.Show();
        var shown = dialog.ShowDialog<object?>(owner);
        Window window = Assert.Single(owner.OwnedWindows);
        window.PlatformImpl!.Activated?.Invoke();
        ListBox history = window.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "BooruSearchHistoryList");
        Button clear = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruSearchHistoryClear");
        Button cancel = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruSearchHistoryClearCancel");
        Button confirm = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruSearchHistoryClearConfirm");
        Button use = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruSearchHistoryUse");
        Button remove = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "BooruSearchHistoryRemove");
        try
        {
            await BooruTestSupport.WaitAsync(() => history.ItemCount == 2 && clear.IsEnabled && history.SelectedItem is not null,
                "the loaded history");
            history.SelectedItem = history.Items[1];
            object selected = history.SelectedItem!;
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(cancel.IsEffectivelyVisible);
            Assert.True(cancel.IsFocused);
            TextBlock question = window.GetVisualDescendants().OfType<TextBlock>()
                .Single(control => control.Text == Texts.T("booru.searchMemory.clearPrompt"));
            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() => LabelMatches(cancel, "action.cancel"), "localized clear confirmation");
            Assert.True(LabelMatches(confirm, "booru.searchMemory.clear"));
            Assert.True(LabelMatches(clear, "booru.searchMemory.clear"));
            Assert.True(LabelMatches(use, "booru.searchMemory.useQuery"));
            Assert.True(LabelMatches(remove, "booru.searchMemory.remove"));
            Assert.Equal(Texts.T("booru.searchMemory.clearPrompt"), question.Text);
            Assert.True(cancel.IsFocused);
            Assert.Same(selected, history.SelectedItem);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.True(window.IsVisible);
            Assert.False(cancel.IsEffectivelyVisible);
            Assert.True(clear.IsFocused);
            Assert.True(clear.IsEnabled);
            Assert.True(use.IsEnabled && remove.IsEnabled);
            Assert.Equal(2, history.ItemCount);
            Assert.Same(selected, history.SelectedItem);
            Assert.Equal(["blue_fox", "red_fox"], await store.ReadAsync(scope, pins: false));
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            await shown;
            Assert.False(window.IsVisible);
            // Closing on key down transfers the physical key release to the live owner.
            owner.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.True(owner.IsVisible);
            Assert.Equal(["blue_fox", "red_fox"], await store.ReadAsync(scope, pins: false));
        }
        finally
        {
            dialog.Close();
            owner.Close();
            await shown;
        }
    });

    private static bool LabelMatches(Button button, string key) =>
        Equals(button.Content, Texts.T(key)) && AutomationProperties.GetName(button) == Texts.T(key);
}
