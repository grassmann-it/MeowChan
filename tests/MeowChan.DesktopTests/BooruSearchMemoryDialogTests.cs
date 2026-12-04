using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruSearchMemoryDialogTests
{
    [Fact]
    public void A latePinKeepsAChangedDraftAndTheUsersNewFocus() => BooruComponentDispatcher.Run(async () =>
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
}
