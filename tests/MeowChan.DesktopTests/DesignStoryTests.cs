using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class DesignStoryTests
{
    [Theory]
    [InlineData(420, true)]
    [InlineData(760, false)]
    public void DialogActionsKeepTheirOrderSpacingAndReadableStatus(int width, bool stacked) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button reload = new() { Content = "Reload", Width = 104 };
            Button edit = new() { Content = "Edit", Width = 104 };
            Button cancel = new() { Content = "Cancel", Width = 104 };
            Button save = new() { Content = "Save", Width = 104 };
            TextBlock status = new() { Text = "Three selected entries are ready.", Width = 200, TextWrapping = TextWrapping.Wrap };
            Border footer = DialogFooter.Build(save, [reload, edit, cancel], status);
            Grid frame = DialogFrame.Build(null, new TextBlock { Text = "Review the selected entries." }, footer);
            Window window = new() { Width = width, Height = 260, Content = frame, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();

                DialogFooterRow row = Assert.IsType<DialogFooterRow>(footer.Child);
                WrapPanel actions = Assert.IsType<WrapPanel>(row.Children[0]);
                Assert.Equal(new Control[] { reload, edit, cancel, save }, actions.Children.ToArray());
                Assert.Equal(8, edit.Bounds.X - reload.Bounds.Right, 6);
                Assert.Equal(stacked, row.Stacked);
                if (stacked)
                {
                    Assert.Equal(8, actions.Bounds.Y - status.Bounds.Bottom, 6);
                    Assert.Equal(8, save.Bounds.Y - reload.Bounds.Bottom, 6);
                }
                else
                {
                    Assert.Equal(reload.Bounds.Y, save.Bounds.Y, 6);
                    Assert.True(status.Bounds.Right <= actions.Bounds.X);
                }
                Assert.InRange(status.TextLayout.Height, 1d, status.Bounds.Height + 1);
                Assert.True(save.Bounds.Bottom <= actions.Bounds.Height);
                Assert.True(actions.Bounds.Bottom <= row.Bounds.Height);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void DestructivePromptStartsOnCancelAndEscapeKeepsTheItem() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Window owner = new() { Width = 760, Height = 460, Classes = { MotionPolicy.OffClass } };
            var prompt = DialogPrompt.Build("Delete entry", "Remove this entry?", "Delete", "Cancel", danger: true);
            prompt.Window.Classes.Add(MotionPolicy.OffClass);
            try
            {
                owner.Show();
                Task<bool> result = prompt.Window.ShowDialog<bool>(owner);
                await BooruTestSupport.WaitAsync(() => prompt.Cancel.IsFocused, "Cancel focused in the open confirmation");
                Assert.False(prompt.Accept.IsFocused);
                prompt.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Assert.False(await result);
                Assert.True(owner.IsEnabled);
            }
            finally
            {
                if (prompt.Window.IsVisible) prompt.Window.Close();
                owner.Close();
            }
        });

    [Fact]
    public void ReducedMotionKeepsOverlayVisibilityAndLayoutImmediate() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button action = new() { Content = "Apply" };
            Border overlay = new() { Child = action, IsVisible = false };
            OverlayReveal.Follow(overlay);
            Window window = new() { Width = 420, Height = 260, Content = overlay, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                Assert.False(action.IsEffectivelyVisible);

                overlay.IsVisible = true;
                window.UpdateLayout();
                Assert.True(action.IsEffectivelyVisible);
                Assert.True(action.Bounds.Width > 0 && action.Bounds.Height > 0);
                Assert.Equal(1d, overlay.Opacity);
                Assert.True(overlay.Transitions is null or { Count: 0 });
                Assert.True(action.Focus());

                overlay.IsVisible = false;
                Assert.False(action.IsEffectivelyVisible);
            }
            finally { window.Close(); }
        });
}
