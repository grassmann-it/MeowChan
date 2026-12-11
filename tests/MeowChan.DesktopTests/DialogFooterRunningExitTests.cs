using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

// B6: right side of every dialog footer has strictly one way out plus at most one primary action;
// Cancel appears only while work is running and replaces Close during the run, carrying keyboard focus.
[Collection("Avalonia global state")]
public sealed class DialogFooterRunningExitTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SwapRunningExitReplacesCloseWithCancelAndCarriesKeyboardFocus(bool primaryFirst) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable desktop = PlatformManners.OverrideForTests(primaryFirst ? PlatformDesktop.Windows : PlatformDesktop.LinuxGnome);
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button recheck = new() { Name = "Recheck", Content = "Re-check" };
            Button conflicts = new() { Name = "Conflicts", Content = "Conflicts" };
            Button cancel = new() { Name = "Cancel", Content = "Cancel" };
            Button close = new() { Name = "Close", Content = "Close" };
            Button apply = new() { Name = "Apply", Content = "Import", Classes = { "primary" } };
            TextBox body = new() { Name = "Body", Text = "Body" };
            Border footer = DialogFooter.Build(apply, [cancel, close], leading: [recheck, conflicts]);
            DialogFooter.SwapRunningExit(close, cancel, running: false);
            Window window = new()
            {
                Width = 760,
                Height = 300,
                Content = DialogFrame.Build(null, body, footer),
                Classes = { MotionPolicy.OffClass }
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.True(close.IsVisible);
                Assert.False(cancel.IsVisible);
                Assert.False(cancel.IsEnabled);

                // Tab skips the hidden Cancel button so only one way out stands beside Apply.
                body.Focus();
                Dispatcher.UIThread.RunJobs();
                List<string?> visited = [FocusedName(window)];
                for (int step = 0; step < 4; step++)
                {
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Dispatcher.UIThread.RunJobs();
                    visited.Add(FocusedName(window));
                }
                string first = primaryFirst ? "Apply" : "Close";
                string last = primaryFirst ? "Close" : "Apply";
                Assert.Equal(new string?[] { "Body", "Recheck", "Conflicts", first, last }, visited);

                // Focus on Close transfers to Cancel when the run starts, and returns to Close when it ends.
                Assert.True(close.Focus(NavigationMethod.Tab));
                Dispatcher.UIThread.RunJobs();
                Assert.Same(close, window.FocusManager?.GetFocusedElement());

                DialogFooter.SwapRunningExit(close, cancel, running: true);
                window.UpdateLayout();
                Assert.True(cancel.IsVisible);
                Assert.True(cancel.IsEnabled);
                Assert.False(close.IsVisible);
                Assert.Same(cancel, window.FocusManager?.GetFocusedElement());

                DialogFooter.SwapRunningExit(close, cancel, running: false);
                window.UpdateLayout();
                Assert.True(close.IsVisible);
                Assert.False(cancel.IsVisible);
                Assert.False(cancel.IsEnabled);
                Assert.Same(close, window.FocusManager?.GetFocusedElement());

                // Unrelated focus is never stolen across either swap.
                Assert.True(body.Focus(NavigationMethod.Tab));
                Dispatcher.UIThread.RunJobs();
                DialogFooter.SwapRunningExit(close, cancel, running: true);
                Assert.Same(body, window.FocusManager?.GetFocusedElement());
                DialogFooter.SwapRunningExit(close, cancel, running: false);
                Assert.Same(body, window.FocusManager?.GetFocusedElement());
            }
            finally { window.Close(); }
        });

    [Fact]
    public void NativeTransferPreviewDialogReplacesCloseWithCancelDuringRunAndKeepsExitFocus() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory root = new();
            string work = Directory.CreateDirectory(Path.Combine(root.Path, "work")).FullName;
            TaskCompletionSource<string?> picker = new(TaskCreationOptions.RunContinuationsAsynchronously);
            NativeTransferPreviewSession session = new(work);
            NativeTransferPreviewDialog dialog = new(session, () => picker.Task);
            Task? choosing = null;
            try
            {
                dialog.Show();
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                Assert.True(dialog.CloseButton.IsVisible);
                Assert.False(dialog.CancelButton.IsVisible);
                Assert.False(dialog.CancelButton.IsEnabled);

                Assert.True(dialog.CloseButton.Focus(NavigationMethod.Tab));
                Dispatcher.UIThread.RunJobs();
                Assert.Same(dialog.CloseButton, dialog.FocusManager?.GetFocusedElement());

                choosing = dialog.ChooseForTestsAsync();
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Assert.True(dialog.CancelButton.IsVisible);
                Assert.True(dialog.CancelButton.IsEnabled);
                Assert.False(dialog.CloseButton.IsVisible);
                Assert.Same(dialog.CancelButton, dialog.FocusManager?.GetFocusedElement());

                dialog.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Assert.True(dialog.CloseButton.IsVisible);
                Assert.False(dialog.CancelButton.IsVisible);
                Assert.False(dialog.CancelButton.IsEnabled);
                Assert.Same(dialog.CloseButton, dialog.FocusManager?.GetFocusedElement());

                picker.TrySetResult(null);
                await choosing.WaitAsync(TimeSpan.FromSeconds(10));
                Dispatcher.UIThread.RunJobs();

                KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                dialog.RaiseEvent(escape);
                Dispatcher.UIThread.RunJobs();
                Assert.True(escape.Handled);
                Assert.False(dialog.IsVisible);
            }
            finally
            {
                picker.TrySetResult(null);
                if (dialog.IsVisible) dialog.Close();
                await dialog.TerminateAsync().WaitAsync(TimeSpan.FromSeconds(10));
                if (choosing != null) await choosing.WaitAsync(TimeSpan.FromSeconds(10));
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void NativeTransferImportDialogReplacesCloseWithCancelDuringRunAndKeepsExitFocus() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory root = new();
            string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
            string work = Directory.CreateDirectory(Path.Combine(root.Path, "work")).FullName;
            new Config
            {
                AutomaticUpdateChecks = false,
                SaveUrlsOnExit = false,
                DownloadsPaused = true,
                FirstRunSetupPending = true,
                DownloadPath = Path.Combine(root.Path, "media")
            }.SaveConfig(profile);
            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(20));

            TaskCompletionSource<string?> picker = new(TaskCreationOptions.RunContinuationsAsynchronously);
            NativeTransferImportDialog dialog = new(host.CreateNativeTransferImportSession(work), () => picker.Task);
            Task? choosing = null;
            try
            {
                dialog.Show();
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                Assert.True(dialog.CloseButton.IsVisible);
                Assert.False(dialog.CancelButton.IsVisible);
                Assert.False(dialog.CancelButton.IsEnabled);

                Assert.True(dialog.CloseButton.Focus(NavigationMethod.Tab));
                Dispatcher.UIThread.RunJobs();
                Assert.Same(dialog.CloseButton, dialog.FocusManager?.GetFocusedElement());

                choosing = dialog.ChooseForTestsAsync();
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Assert.True(dialog.CancelButton.IsVisible);
                Assert.True(dialog.CancelButton.IsEnabled);
                Assert.False(dialog.CloseButton.IsVisible);
                Assert.Same(dialog.CancelButton, dialog.FocusManager?.GetFocusedElement());

                // Escape cancels the active run first, restoring Close and keeping focus on the way-out slot.
                KeyEventArgs cancelEscape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                dialog.RaiseEvent(cancelEscape);
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Assert.True(cancelEscape.Handled);
                Assert.True(dialog.IsVisible);
                Assert.True(dialog.CloseButton.IsVisible);
                Assert.False(dialog.CancelButton.IsVisible);
                Assert.False(dialog.CancelButton.IsEnabled);
                Assert.Same(dialog.CloseButton, dialog.FocusManager?.GetFocusedElement());

                picker.TrySetResult(null);
                await choosing.WaitAsync(TimeSpan.FromSeconds(10));
                Dispatcher.UIThread.RunJobs();

                // Second Escape closes the idle dialog.
                KeyEventArgs closeEscape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                dialog.RaiseEvent(closeEscape);
                Dispatcher.UIThread.RunJobs();
                Assert.True(closeEscape.Handled);
                Assert.False(dialog.IsVisible);
            }
            finally
            {
                picker.TrySetResult(null);
                if (dialog.IsVisible) dialog.Close();
                await dialog.TerminateAsync().WaitAsync(TimeSpan.FromSeconds(10));
                if (choosing != null) await choosing.WaitAsync(TimeSpan.FromSeconds(10));
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void SavedArchiveSearchesDialogEditorUsesFooterWithoutSecondCloseAndShortensReload() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previousLanguage = Texts.Language;
            Texts.Initialize();
            Texts.SetLanguage("de");
            try
            {
                using TempDirectory root = new();
                string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
                new Config
                {
                    AutomaticUpdateChecks = false,
                    SaveUrlsOnExit = false,
                    DownloadsPaused = true,
                    FirstRunSetupPending = true,
                    DownloadPath = Path.Combine(root.Path, "media")
                }.SaveConfig(profile);
                await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
                await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(20));
                await host.CreateSavedArchiveSearchAsync(Guid.NewGuid(), "Footer test search", new ArchiveSearchSpec("needle"), 0)
                    .WaitAsync(TimeSpan.FromSeconds(10));

                ArchivePage page = new(token => ArchiveReader.OpenAsync(profile, token), (_, _) => Task.CompletedTask, _ => { })
                {
                    IsAvailable = true
                };
                SavedArchiveSearchesDialog? dialog = null;
                try
                {
                    dialog = new SavedArchiveSearchesDialog(host, page);
                    dialog.Show();
                    ListBox list = dialog.FindControl<ListBox>("SavedSearchList")!;
                    Button reload = dialog.FindControl<Button>("SavedSearchReload")!;
                    Button close = dialog.FindControl<Button>("SavedSearchClose")!;
                    Button apply = dialog.FindControl<Button>("SavedSearchApply")!;
                    Button cancelEdit = dialog.FindControl<Button>("SavedSearchCancelEdit")!;
                    Button confirmEdit = dialog.FindControl<Button>("SavedSearchConfirm")!;
                    Border footer = dialog.FindControl<Border>("DialogFrameFooter")!;

                    await WaitOnUiAsync(() => list.ItemCount == 1 && reload.IsEnabled, "saved searches list ready");
                    Assert.Equal("Neu laden", reload.Content);
                    Assert.True(close.IsEffectivelyVisible);
                    Assert.True(apply.IsEffectivelyVisible);
                    Assert.Contains(footer, close.GetVisualAncestors());
                    Assert.Contains(footer, apply.GetVisualAncestors());
                    Assert.False(cancelEdit.IsEffectivelyVisible);
                    Assert.False(confirmEdit.IsEffectivelyVisible);
                    AssertSavedSearchActionGridAtBothWidths(dialog);
                    dialog.Width = dialog.MinWidth;
                    dialog.Height = dialog.MinHeight;
                    ContextGestures.Settle(dialog);
                    Border body = dialog.FindControl<Border>("DialogFrameBody")!;
                    Border selection = dialog.FindControl<Border>("SavedSearchSelectionCard")!;
                    ScrollViewer selectionScroll = dialog.FindControl<ScrollViewer>("SavedSearchSelection")!;
                    double bodyBottom = body.TranslatePoint(new Point(0, body.Bounds.Height), dialog)!.Value.Y;
                    double cardBottom = selection.TranslatePoint(new Point(0, selection.Bounds.Height), dialog)!.Value.Y;
                    Assert.True(selectionScroll.Viewport.Height > 0);
                    Assert.InRange(cardBottom, 0, bodyBottom);
                    Assert.InRange(bodyBottom, 0, footer.TranslatePoint(default, dialog)!.Value.Y + 1);

                    list.SelectedIndex = 0;
                    Dispatcher.UIThread.RunJobs();
                    Button rename = dialog.FindControl<Button>("SavedSearchRename")!;
                    Assert.True(rename.Command?.CanExecute(null) == true);
                    rename.Command!.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    dialog.UpdateLayout();

                    Assert.True(dialog.FindControl<StackPanel>("SavedSearchEditor")!.IsVisible);
                    Assert.True(cancelEdit.IsEffectivelyVisible);
                    Assert.True(confirmEdit.IsEffectivelyVisible);
                    Assert.Contains(footer, cancelEdit.GetVisualAncestors());
                    Assert.Contains(footer, confirmEdit.GetVisualAncestors());
                    Assert.False(close.IsEffectivelyVisible);
                    Assert.False(apply.IsEffectivelyVisible);
                    Assert.False(reload.IsEffectivelyVisible);

                    // Escape returns to the list and restores the list footer.
                    KeyEventArgs leaveEditor = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                    dialog.RaiseEvent(leaveEditor);
                    Dispatcher.UIThread.RunJobs();
                    dialog.UpdateLayout();
                    Assert.True(leaveEditor.Handled);
                    Assert.True(dialog.IsVisible);
                    Assert.False(dialog.FindControl<StackPanel>("SavedSearchEditor")!.IsVisible);
                    Assert.True(close.IsEffectivelyVisible);
                    Assert.True(apply.IsEffectivelyVisible);
                    Assert.False(cancelEdit.IsEffectivelyVisible);
                    Assert.False(confirmEdit.IsEffectivelyVisible);
                }
                finally
                {
                    dialog?.CloseForLifetime();
                    page.EndLifetime();
                    Dispatcher.UIThread.RunJobs();
                }
            }
            finally
            {
                Texts.Initialize();
                Texts.SetLanguage(previousLanguage);
            }
        });

    private static void AssertSavedSearchActionGridAtBothWidths(SavedArchiveSearchesDialog dialog)
    {
        EqualWidthWrapPanel actions = dialog.FindControl<EqualWidthWrapPanel>("SavedSearchListActions")!;
        Button[] buttons = actions.Children.Cast<Button>().ToArray();
        Assert.Equal(4, buttons.Length);
        double originalWidth = dialog.ClientSize.Width;
        try
        {
            foreach ((double width, int columns) in new[] { (dialog.MinWidth, 2), (1440d, 4), (dialog.MinWidth, 2) })
            {
                BooruReviewTestPlatform.Resize(dialog, width);
                Assert.Equal(columns, actions.Columns);
                Assert.All(buttons, button =>
                {
                    Assert.True(button.IsEffectivelyVisible);
                    Assert.InRange(Math.Abs(buttons[0].Bounds.Width - button.Bounds.Width), 0, 1);
                    Assert.InRange(Math.Abs(buttons[0].Bounds.Height - button.Bounds.Height), 0, 1);
                    Assert.Equal(button.Content, Avalonia.Automation.AutomationProperties.GetName(button));
                    if (button.GetVisualDescendants().OfType<IconLabel>().SingleOrDefault() is { } iconLabel)
                        Assert.DoesNotContain(iconLabel.Label.TextLayout.TextLines, line => line.HasCollapsed);
                });
                Assert.InRange(buttons[0].Bounds.Width, 1, actions.Bounds.Width);
                Assert.Equal(actions.Bounds.Width, buttons[columns - 1].Bounds.Right, 0);
                Assert.Equal(actions.Bounds.Width, buttons[^1].Bounds.Right, 0);
                Assert.Equal(buttons[0].Bounds.Y, buttons[columns - 1].Bounds.Y);
                if (columns == 2)
                {
                    Assert.True(buttons[2].Bounds.Top > buttons[0].Bounds.Bottom);
                    Assert.Equal(buttons[0].Bounds.X, buttons[2].Bounds.X);
                    Assert.Equal(buttons[1].Bounds.X, buttons[3].Bounds.X);
                }
            }
        }
        finally { BooruReviewTestPlatform.Resize(dialog, originalWidth); }
    }

    private static string? FocusedName(Window window) => (window.FocusManager?.GetFocusedElement() as Control)?.Name;

    private static async Task WaitOnUiAsync(Func<bool> condition, string what, int milliseconds = 5000)
    {
        DateTime end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            if (DateTime.UtcNow > end) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(5);
        }
    }
}
