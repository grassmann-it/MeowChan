using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Transfer;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InterruptedTransfersDialogTests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public InterruptedTransfersDialogTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    [Fact]
    public void DoubleClickOnDiscardDisablesOriginalButtonAndNeverConfirms() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        InterruptedTransfersDialog dialog = new(SampleOperations(1536, 1536));
        try
        {
            ShowActivated(dialog);
            Button discard = Find<Button>(dialog, "InterruptedTransfersDiscard");
            Border confirmPanel = Find<Border>(dialog, "InterruptedTransfersConfirmPanel");
            Button confirmDiscard = Find<Button>(dialog, "InterruptedTransfersConfirmDiscard");

            Assert.True(discard.IsEnabled);
            Assert.False(confirmPanel.IsVisible);
            Assert.False(confirmDiscard.IsEffectivelyVisible);
            Assert.False(confirmDiscard.IsEnabled);
            Assert.False(dialog.Decision.IsCompleted);
            Rect discardRect = new(discard.TranslatePoint(default, dialog)!.Value, discard.Bounds.Size);

            // First click arms the separate confirmation and removes the original Discard from the footer.
            Click(discard);
            Layout(dialog);
            Assert.False(discard.IsEnabled);
            Assert.False(discard.IsEffectivelyVisible);
            Assert.Equal(Texts.T("transfer.interrupted.discard"), discard.Content);
            Assert.True(confirmPanel.IsVisible);
            Assert.True(confirmDiscard.IsEffectivelyVisible);
            Assert.True(confirmDiscard.IsEnabled);
            Assert.Contains("danger", confirmDiscard.Classes);
            Assert.False(dialog.Decision.IsCompleted);
            Assert.True(dialog.IsVisible);

            // The separate confirmation button must not overlap the original Discard button's hit area.
            Rect confirmRect = new(confirmDiscard.TranslatePoint(default, dialog)!.Value, confirmDiscard.Bounds.Size);
            Assert.True(discardRect.Width > 0 && discardRect.Height > 0);
            Assert.True(confirmRect.Width > 0 && confirmRect.Height > 0);
            Assert.False(discardRect.Intersects(confirmRect));

            // A second click / double-click on the original Discard button must confirm nothing.
            Click(discard);
            Layout(dialog);
            Assert.False(dialog.Decision.IsCompleted);
            Assert.True(dialog.IsVisible);
            Assert.True(confirmPanel.IsVisible);
            Assert.False(discard.IsEnabled);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    });

    [Theory]
    [InlineData(1536L, "3 KiB")]
    [InlineData(1572864L, "3 MiB")]
    [InlineData(1610612736L, "3 GiB")]
    public void EnteringConfirmationShowsCountAndBinarySizeAndFocusesSafeCancelChoice(long eachBytes, string expectedTotal) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            InterruptedTransfersDialog dialog = new(SampleOperations(eachBytes, eachBytes));
            try
            {
                ShowActivated(dialog);
                Button discard = Find<Button>(dialog, "InterruptedTransfersDiscard");
                TextBlock confirmText = Find<TextBlock>(dialog, "InterruptedTransfersConfirmText");
                Button cancelConfirm = Find<Button>(dialog, "InterruptedTransfersCancelConfirm");
                Button confirmDiscard = Find<Button>(dialog, "InterruptedTransfersConfirmDiscard");

                Click(discard);
                Layout(dialog);

                string expected = Texts.T("transfer.interrupted.confirmWithSize", 2, expectedTotal);
                Assert.Contains("(2)", expected, StringComparison.Ordinal);
                Assert.Contains(expectedTotal, expected, StringComparison.Ordinal);
                Assert.Equal(expected, confirmText.Text);
                Assert.True(confirmDiscard.IsEffectivelyVisible);
                Assert.Equal("Discard", confirmDiscard.Content);
                Assert.Equal("Discard", AutomationProperties.GetName(confirmDiscard));
                Assert.Equal(Texts.T("action.cancel"), cancelConfirm.Content);
                Assert.Equal(Texts.T("action.cancel"), AutomationProperties.GetName(cancelConfirm));

                // Focus must move to the safe Cancel action, never to the destructive confirm button.
                Assert.Same(cancelConfirm, dialog.FocusManager!.GetFocusedElement());
                Assert.True(cancelConfirm.IsFocused);
                Assert.False(confirmDiscard.IsFocused);
                Assert.False(dialog.Decision.IsCompleted);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        });

    [Theory]
    [InlineData(Key.Enter, PhysicalKey.Enter, "\r")]
    [InlineData(Key.Space, PhysicalKey.Space, " ")]
    public void AccidentalEnterOrSpaceAfterDiscardWithdrawsConfirmationWithoutDiscarding(Key key, PhysicalKey physicalKey, string symbol) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            InterruptedTransfersDialog dialog = new(SampleOperations());
            try
            {
                ShowActivated(dialog);
                Button discard = Find<Button>(dialog, "InterruptedTransfersDiscard");
                Button keep = Find<Button>(dialog, "InterruptedTransfersKeep");
                Border confirmPanel = Find<Border>(dialog, "InterruptedTransfersConfirmPanel");
                Button cancelConfirm = Find<Button>(dialog, "InterruptedTransfersCancelConfirm");

                Assert.True(discard.Focus(NavigationMethod.Tab));
                Layout(dialog);

                // First key press opens the confirmation and moves focus to Cancel.
                PressKey(dialog, key, physicalKey, symbol);
                Assert.True(confirmPanel.IsVisible);
                Assert.False(discard.IsEnabled);
                Assert.Same(cancelConfirm, dialog.FocusManager!.GetFocusedElement());
                Assert.False(dialog.Decision.IsCompleted);

                // An immediate accidental second Enter/Space activates Cancel instead of discarding.
                PressKey(dialog, key, physicalKey, symbol);
                Assert.False(dialog.Decision.IsCompleted);
                Assert.True(dialog.IsVisible);
                Assert.False(confirmPanel.IsVisible);
                Assert.True(discard.IsEnabled);
                Assert.Same(keep, dialog.FocusManager.GetFocusedElement());
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        });

    [Fact]
    public void OnlyExplicitConfirmDiscardAfterArmingReturnsTrueAndCloses() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        InterruptedTransfersDialog dialog = new(SampleOperations());
        try
        {
            ShowActivated(dialog);
            Button discard = Find<Button>(dialog, "InterruptedTransfersDiscard");
            Border confirmPanel = Find<Border>(dialog, "InterruptedTransfersConfirmPanel");
            Button confirmDiscard = Find<Button>(dialog, "InterruptedTransfersConfirmDiscard");

            // Clicking ConfirmDiscard before Discard was armed must do nothing, even if forced visible/enabled.
            Click(confirmDiscard);
            Layout(dialog);
            Assert.False(dialog.Decision.IsCompleted);
            Assert.True(dialog.IsVisible);

            confirmPanel.IsVisible = true;
            confirmDiscard.IsEnabled = true;
            Click(confirmDiscard);
            Layout(dialog);
            Assert.False(dialog.Decision.IsCompleted);
            Assert.True(dialog.IsVisible);

            // Arm legitimately, then confirm via the separate button.
            Click(discard);
            Layout(dialog);
            Assert.False(dialog.Decision.IsCompleted);
            Assert.True(confirmDiscard.IsEffectivelyVisible);
            Assert.True(confirmDiscard.IsEnabled);

            Click(confirmDiscard);
            Layout(dialog);
            Assert.True(dialog.Decision.IsCompleted);
            Assert.True(BooruComponentDispatcher.Wait(dialog.Decision));
            Assert.False(dialog.IsVisible);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    });

    [Fact]
    public void CancelConfirmAndEscapeOrderWithdrawConfirmationBeforeClosingWithFalse() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        InterruptedTransfersDialog dialog = new(SampleOperations());
        try
        {
            ShowActivated(dialog);
            Button discard = Find<Button>(dialog, "InterruptedTransfersDiscard");
            Button keep = Find<Button>(dialog, "InterruptedTransfersKeep");
            Border confirmPanel = Find<Border>(dialog, "InterruptedTransfersConfirmPanel");
            Button cancelConfirm = Find<Button>(dialog, "InterruptedTransfersCancelConfirm");
            Button confirmDiscard = Find<Button>(dialog, "InterruptedTransfersConfirmDiscard");

            // Cancel inside the confirmation panel withdraws confirmation and keeps the dialog open.
            Click(discard);
            Layout(dialog);
            Click(cancelConfirm);
            Layout(dialog);
            Assert.True(dialog.IsVisible);
            Assert.False(dialog.Decision.IsCompleted);
            Assert.False(confirmPanel.IsVisible);
            Assert.False(confirmDiscard.IsEnabled);
            Assert.True(discard.IsEnabled);
            Assert.Same(keep, dialog.FocusManager!.GetFocusedElement());

            // Arm again: first Escape only withdraws confirmation; second Escape closes with Decision == false.
            Click(discard);
            Layout(dialog);
            Assert.True(confirmPanel.IsVisible);
            Assert.False(discard.IsEnabled);
            Assert.Same(cancelConfirm, dialog.FocusManager.GetFocusedElement());

            PressKey(dialog, Key.Escape, PhysicalKey.Escape, null);
            Assert.True(dialog.IsVisible);
            Assert.False(dialog.Decision.IsCompleted);
            Assert.False(confirmPanel.IsVisible);
            Assert.True(discard.IsEnabled);
            Assert.Same(keep, dialog.FocusManager.GetFocusedElement());

            PressKey(dialog, Key.Escape, PhysicalKey.Escape, null);
            Assert.False(dialog.IsVisible);
            Assert.True(dialog.Decision.IsCompleted);
            Assert.False(BooruComponentDispatcher.Wait(dialog.Decision));
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    });

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void KeepAndWindowCloseReturnFalseBeforeAndDuringConfirmation(bool confirming, bool viaKeep) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            InterruptedTransfersDialog dialog = new(SampleOperations());
            try
            {
                ShowActivated(dialog);
                Button discard = Find<Button>(dialog, "InterruptedTransfersDiscard");
                Button keep = Find<Button>(dialog, "InterruptedTransfersKeep");
                Border confirmPanel = Find<Border>(dialog, "InterruptedTransfersConfirmPanel");

                if (confirming)
                {
                    Click(discard);
                    Layout(dialog);
                    Assert.True(confirmPanel.IsVisible);
                    Assert.False(dialog.Decision.IsCompleted);
                }

                if (viaKeep) Click(keep);
                else dialog.Close();
                Layout(dialog);

                Assert.False(dialog.IsVisible);
                Assert.True(dialog.Decision.IsCompleted);
                Assert.False(BooruComponentDispatcher.Wait(dialog.Decision));
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        });

    [Fact]
    public void LanguageChangeDuringConfirmationUpdatesSizeFormattingAndAllAccessibleNames() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        DateTimeOffset importedUtc = new(2026, 11, 12, 11, 30, 0, TimeSpan.Zero);
        InterruptedNativeMediaOperation single = new(false, Guid.NewGuid(), new string('a', 64),
            new ResourceId("4chan", "b", "7001"), NativeMediaImportOperationState.Prepared, importedUtc, 1536);
        InterruptedTransfersDialog dialog = new([single]);
        try
        {
            ShowActivated(dialog);
            Button discard = Find<Button>(dialog, "InterruptedTransfersDiscard");
            Button keep = Find<Button>(dialog, "InterruptedTransfersKeep");
            Border confirmPanel = Find<Border>(dialog, "InterruptedTransfersConfirmPanel");
            TextBlock confirmText = Find<TextBlock>(dialog, "InterruptedTransfersConfirmText");
            Button cancelConfirm = Find<Button>(dialog, "InterruptedTransfersCancelConfirm");
            Button confirmDiscard = Find<Button>(dialog, "InterruptedTransfersConfirmDiscard");
            StackPanel rows = Find<StackPanel>(dialog, "InterruptedTransfersRows");

            Click(discard);
            Layout(dialog);

            string englishConfirm = Texts.T("transfer.interrupted.confirmWithSize", 1, "1.5 KiB");
            Assert.True(confirmPanel.IsVisible);
            Assert.False(discard.IsEnabled);
            Assert.Equal(englishConfirm, confirmText.Text);
            Assert.Equal("Discard", confirmDiscard.Content);
            Assert.Equal("Discard", AutomationProperties.GetName(confirmDiscard));
            Assert.Equal("Cancel", cancelConfirm.Content);
            Assert.Equal("Cancel", AutomationProperties.GetName(cancelConfirm));

            Texts.SetLanguage("de");
            Layout(dialog);

            string germanConfirm = "Unterbrochene Operationen (1) verwerfen und 1,5 KiB löschen?";
            Assert.True(confirmPanel.IsVisible);
            Assert.False(discard.IsEnabled);
            Assert.False(dialog.Decision.IsCompleted);
            Assert.Equal(germanConfirm, confirmText.Text);
            Assert.Equal("Verwerfen", confirmDiscard.Content);
            Assert.Equal("Verwerfen", AutomationProperties.GetName(confirmDiscard));
            Assert.Equal("Abbrechen", cancelConfirm.Content);
            Assert.Equal("Abbrechen", AutomationProperties.GetName(cancelConfirm));
            Assert.Equal("Unterbrochenen Import verwerfen…", discard.Content);
            Assert.Equal("Unterbrochenen Import verwerfen…", AutomationProperties.GetName(discard));
            Assert.Equal("Behalten und beenden", keep.Content);
            Assert.Equal("Behalten und beenden", AutomationProperties.GetName(keep));
            Assert.Equal("Unterbrochene Operationen", AutomationProperties.GetName(rows));

            Control section = Assert.Single(rows.Children);
            TextBlock row = Assert.Single(section.GetVisualDescendants().OfType<TextBlock>());
            Assert.StartsWith("Import von 4chan/b/7001,", row.Text);
            Assert.EndsWith("unfertige Kopien: 1,5 KiB", row.Text);
            Assert.Equal(row.Text, AutomationProperties.GetName(row));
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfirmationFitsWithEqualButtonsAndOneQuestionEvenForManyTransfers(bool minimum) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.SetLanguage("de");
            InterruptedNativeMediaOperation[] operations = Enumerable.Range(0, 6)
                .SelectMany(_ => SampleOperations(2048, 2048)).ToArray();
            InterruptedTransfersDialog dialog = new(operations);
            if (minimum)
            {
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
            }
            try
            {
                ShowActivated(dialog);
                Button discard = Find<Button>(dialog, "InterruptedTransfersDiscard");
                Click(discard);
                Layout(dialog);

                TextBlock question = Find<TextBlock>(dialog, "InterruptedTransfersConfirmText");
                Button cancel = Find<Button>(dialog, "InterruptedTransfersCancelConfirm");
                Button confirm = Find<Button>(dialog, "InterruptedTransfersConfirmDiscard");
                ScrollViewer body = Find<ScrollViewer>(dialog, "DialogFrameBody");
                Assert.Equal(Texts.T("transfer.interrupted.confirmWithSize", 12, "24 KiB"), question.Text);
                Assert.False(Find<StackPanel>(dialog, "InterruptedTransfersRows").IsEffectivelyVisible);
                Assert.False(discard.IsEffectivelyVisible);
                Assert.True(Find<Button>(dialog, "InterruptedTransfersKeep").IsEffectivelyVisible);
                Assert.True(body.Extent.Height <= body.Viewport.Height + 0.5);
                Assert.True(cancel.Bounds.Width > 0 && cancel.Bounds.Height > 0);
                Assert.Equal(cancel.Bounds.Width, confirm.Bounds.Width, 1);
                Assert.Equal(cancel.Bounds.Height, confirm.Bounds.Height, 1);
                Assert.Equal(cancel.Bounds.Top, confirm.Bounds.Top, 1);
                Assert.True(cancel.Bounds.Right < confirm.Bounds.Left);
                Assert.True(question.TranslatePoint(default, dialog)!.Value.Y + question.Bounds.Height
                    < cancel.TranslatePoint(default, dialog)!.Value.Y);
                Assert.Same(cancel, dialog.FocusManager!.GetFocusedElement());
                PressKey(dialog, Key.Tab, PhysicalKey.Tab, null);
                Assert.Same(confirm, dialog.FocusManager.GetFocusedElement());
                PressKey(dialog, Key.Escape, PhysicalKey.Escape, null);
                Assert.True(Find<StackPanel>(dialog, "InterruptedTransfersRows").IsEffectivelyVisible);
                Assert.True(discard.IsEffectivelyVisible);
                Assert.False(dialog.Decision.IsCompleted);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        });

    private static InterruptedNativeMediaOperation[] SampleOperations(long firstBytes = 1536, long secondBytes = 1536)
    {
        DateTimeOffset importedUtc = new(2026, 11, 12, 11, 30, 0, TimeSpan.Zero);
        return
        [
            new(false, Guid.NewGuid(), new string('a', 64), new ResourceId("4chan", "b", "7001"),
                NativeMediaImportOperationState.Prepared, importedUtc, firstBytes),
            new(true, Guid.NewGuid(), new string('b', 64), new ResourceId("4chan", "g", "7002"),
                NativeMediaImportOperationState.Prepared, importedUtc, secondBytes)
        ];
    }

    private static void ShowActivated(InterruptedTransfersDialog dialog)
    {
        dialog.Show();
        dialog.PlatformImpl!.Activated?.Invoke();
        Layout(dialog);
    }

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        if (window.IsVisible) window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static T Find<T>(Window root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PressKey(Window dialog, Key key, PhysicalKey physicalKey, string? symbol)
    {
        dialog.KeyPress(key, RawInputModifiers.None, physicalKey, symbol);
        if (dialog.IsVisible) dialog.KeyRelease(key, RawInputModifiers.None, physicalKey, symbol);
        Layout(dialog);
    }
}
