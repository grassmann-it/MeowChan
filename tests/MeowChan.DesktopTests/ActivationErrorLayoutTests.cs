using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ActivationErrorLayoutTests
{
    [Fact]
    public void LongFailureKeepsBothActionsReachableAtMinimumSize() => BooruComponentDispatcher.Run(() =>
    {
        using var platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string language = Texts.Language;
        Texts.SetLanguage("de");
        var target = new ExperimentalSourceActivationTarget(Guid.NewGuid(), "test", "owner", "source",
            "Source", "https://example.invalid/", "candidate", "execution", "fingerprint", "hash", 1, 1, 1, false, false);
        int attempts = 0;
        var dialog = new ExperimentalActivationDialog(target, _ =>
        {
            attempts++;
            return Task.FromResult(new ExperimentalSourceActivationResult(ExperimentalSourceActivationStatus.GrantFailed,
                new(true, true, false, false, 1, 1, 1), target, new string('x', 800)));
        });
        try
        {
            Assert.Equal(WorkspaceMetrics.DialogContentMinimumHeight, dialog.MinHeight);
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(dialog);
            Button retry = dialog.FindControl<Button>("ActivationConfirm")!;
            Button close = dialog.FindControl<Button>("ActivationCancel")!;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            ContextGestures.Click(retry);
            Size minimum = WorkspaceMetrics.DialogMinimumSize(DialogSize.M);
            Assert.Equal(minimum.Height, dialog.MinHeight);
            dialog.SizeToContent = SizeToContent.Manual;
            dialog.PlatformImpl.Resize(minimum, WindowResizeReason.User);
            ContextGestures.Settle(dialog);
            Assert.Equal(minimum, dialog.ClientSize);
            var errors = dialog.FindControl<ScrollViewer>("ActivationStatusViewport")!;
            Assert.True(errors.Extent.Height > errors.Viewport.Height);
            foreach (Button button in new[] { close, retry })
            {
                Rect bounds = new(button.TranslatePoint(default, dialog)!.Value, button.Bounds.Size);
                Assert.True(new Rect(minimum).Contains(bounds));
                for (int i = 0; i < 10 && !button.IsFocused; i++)
                {
                    dialog.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
                    dialog.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
                }
                Assert.True(button.IsFocused);
            }
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            ContextGestures.Click(retry);
            Assert.Equal(2, attempts);
        }
        finally { dialog.Close(); Texts.SetLanguage(language); }
    });
}
