using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Views.Shortcuts;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ShortcutBindingsEditorUxTests : IDisposable
{
    private const string ActionId = "navigation.archive";
    private readonly string _language = Texts.Language;

    public ShortcutBindingsEditorUxTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Fact]
    public void ShortcutRowsSeparateAlternativesAndKeepEachCombinationTogether()
    {
        ShortcutGesture enter = ShortcutGesture.Parse("Enter");
        ShortcutGesture shiftEnter = ShortcutGesture.Parse("Shift+Enter");
        using var editor = new ShortcutBindingsEditor();
        editor.Load(editor.Draft.Set(ActionId, [enter, shiftEnter]));
        Select(editor, ActionId);

        var row = Assert.IsType<ListBoxItem>(editor.ActionList.SelectedItem);
        var gestures = Assert.Single(Assert.IsType<Grid>(row.Content).Children.OfType<WrapPanel>());
        var first = Assert.IsType<KeyCapText>(gestures.Children[0]);
        var alternative = Assert.IsType<StackPanel>(gestures.Children[1]);
        Assert.Equal("/", Assert.IsType<TextBlock>(alternative.Children[0]).Text);
        var second = Assert.IsType<KeyCapText>(alternative.Children[1]);
        Assert.IsType<Border>(Assert.Single(first.Children));
        Assert.Equal("+", Assert.IsType<TextBlock>(second.Children[1]).Text);
        var shift = Assert.IsType<TextBlock>(Assert.IsType<Border>(second.Children[0]).Child);

        Texts.SetLanguage("de");
        typeof(ShortcutBindingsEditor).GetMethod("OnLanguageChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, [null, EventArgs.Empty]);
        Assert.Same(row, editor.ActionList.SelectedItem);
        Assert.Same(shift, Assert.IsType<Border>(second.Children[0]).Child);
        Assert.Equal(shiftEnter.DisplayParts(second.Platform)[0], shift.Text);
        Assert.Contains(enter.Display(first.Platform) + " / " + shiftEnter.Display(second.Platform), AutomationProperties.GetName(row));
    }

    [Fact]
    public void RecorderCommitButtonsFollowCaptureAndPendingStateAndHighlightApply()
    {
        using var editor = new ShortcutBindingsEditor();
        Select(editor, ActionId);

        Button apply = ButtonByKey(editor, "settings.shortcutsEditor.applyRecording");
        Button takeOver = ButtonByKey(editor, "settings.shortcutsEditor.takeOver");
        Button cancel = ButtonByKey(editor, "settings.shortcutsEditor.cancelRecording");

        Assert.Contains("primary", apply.Classes);
        Assert.False(apply.IsEnabled);
        Assert.False(takeOver.IsEnabled);
        Assert.False(cancel.IsEnabled);

        ClickKey(editor, "shortcuts.window.recordReplace");
        Assert.True(editor.IsRecording);
        Assert.False(apply.IsEnabled);
        Assert.False(takeOver.IsEnabled);
        Assert.True(cancel.IsEnabled);

        KeyGestureInput capture = Field<KeyGestureInput>(editor, "_capture");
        capture.Gesture = new KeyGesture(Key.F9, KeyModifiers.Shift);
        Assert.True(apply.IsEnabled);
        Assert.True(takeOver.IsEnabled);
        Assert.True(cancel.IsEnabled);
        Assert.Null(ToolTip.GetTip(apply));
        Assert.Null(ToolTip.GetTip(takeOver));

        // Invalid gesture (Alt+F4): both Apply and Take over are disabled with the localized reason,
        // the draft stays untouched, and live language changes refresh both disabled tooltips.
        string draftBefore = editor.Draft.Raw.GetRawText();
        capture.Gesture = new KeyGesture(Key.F4, KeyModifiers.Alt);
        string reservedEn = Texts.T("shortcuts.issue.reservedSystem");
        Assert.False(apply.IsEnabled);
        Assert.True(ToolTip.GetShowOnDisabled(apply));
        Assert.Equal(reservedEn, ToolTip.GetTip(apply));
        Assert.False(takeOver.IsEnabled);
        Assert.True(ToolTip.GetShowOnDisabled(takeOver));
        Assert.Equal(reservedEn, ToolTip.GetTip(takeOver));
        Assert.True(cancel.IsEnabled);
        Assert.Equal(draftBefore, editor.Draft.Raw.GetRawText());
        Assert.False(editor.IsDirty);

        Texts.SetLanguage("de");
        typeof(ShortcutBindingsEditor).GetMethod("OnLanguageChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, [null, EventArgs.Empty]);
        string reservedDe = Texts.T("shortcuts.issue.reservedSystem");
        Assert.NotEqual(reservedEn, reservedDe);
        Assert.False(apply.IsEnabled);
        Assert.Equal(reservedDe, ToolTip.GetTip(apply));
        Assert.False(takeOver.IsEnabled);
        Assert.Equal(reservedDe, ToolTip.GetTip(takeOver));
        Assert.True(cancel.IsEnabled);
        Assert.Equal(draftBefore, editor.Draft.Raw.GetRawText());

        // Replacing the invalid gesture with a valid one re-enables both commit buttons and clears tooltips.
        capture.Gesture = new KeyGesture(Key.F9, KeyModifiers.Shift);
        Assert.True(apply.IsEnabled);
        Assert.True(takeOver.IsEnabled);
        Assert.Null(ToolTip.GetTip(apply));
        Assert.Null(ToolTip.GetTip(takeOver));

        ClickKey(editor, "settings.shortcutsEditor.cancelRecording");
        Assert.False(editor.IsRecording);
        Assert.False(apply.IsEnabled);
        Assert.False(takeOver.IsEnabled);
        Assert.False(cancel.IsEnabled);
        Assert.Null(ToolTip.GetTip(apply));
        Assert.Null(ToolTip.GetTip(takeOver));
        Assert.Equal(draftBefore, editor.Draft.Raw.GetRawText());
    }

    [Fact]
    public void RecordAdditionalAndClearBindingMatchRowMenuAndResetResolvedConflictTooltips()
    {
        using var editor = new ShortcutBindingsEditor();
        editor.Load(editor.Draft.Set(ActionId, Enumerable.Range(1, ShortcutDraftSession.GestureLimit)
            .Select(number => ShortcutGesture.Parse("Shift+F" + number)).ToArray()));
        Select(editor, ActionId);

        Button recordAdditional = ButtonByKey(editor, "settings.shortcutsEditor.recordAdditional");
        Button clearBinding = ButtonByKey(editor, "settings.shortcutsEditor.clearBinding");

        Assert.False(recordAdditional.IsEnabled);
        Assert.True(ToolTip.GetShowOnDisabled(recordAdditional));
        Assert.Equal(Texts.T("settings.shortcutsEditor.gestureLimit"), ToolTip.GetTip(recordAdditional));
        Assert.True(clearBinding.IsEnabled);
        Assert.Null(ToolTip.GetTip(clearBinding));

        editor.Session.Clear(ActionId);
        recordAdditional = ButtonByKey(editor, "settings.shortcutsEditor.recordAdditional");
        clearBinding = ButtonByKey(editor, "settings.shortcutsEditor.clearBinding");

        Assert.True(recordAdditional.IsEnabled);
        Assert.Null(ToolTip.GetTip(recordAdditional));
        Assert.False(clearBinding.IsEnabled);
        Assert.True(ToolTip.GetShowOnDisabled(clearBinding));
        Assert.Equal(Texts.T("settings.shortcutsEditor.unbound"), ToolTip.GetTip(clearBinding));

        // Conflict tooltip appears while colliding and clears back to null once resolved.
        editor.Session.Set(ActionId, [ShortcutGesture.Parse("Shift+F9")]);
        editor.Session.Set("navigation.rules", [ShortcutGesture.Parse("Shift+F9")]);
        ListBoxItem conflictingRow = editor.ActionList.Items.OfType<ListBoxItem>().Single(item => item.Tag as string == ActionId);
        Assert.Contains(CommandCatalog.Label("navigation.rules"), Assert.IsType<string>(ToolTip.GetTip(conflictingRow)));

        editor.Session.Clear("navigation.rules");
        ListBoxItem resolvedRow = editor.ActionList.Items.OfType<ListBoxItem>().Single(item => item.Tag as string == ActionId);
        Assert.Null(ToolTip.GetTip(resolvedRow));
        ToolTip.SetTip(resolvedRow, "stale");
        typeof(ShortcutBindingsEditor).GetMethod("OnLanguageChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, [null, EventArgs.Empty]);
        Assert.Null(ToolTip.GetTip(resolvedRow));
    }

    [Fact]
    public void SaveButtonExplainsNoChangesWhenDisabledAndNamesPrimarySWhenActive()
    {
        var session = new ShortcutDraftSession(new ShortcutBindingsSection());
        using var editor = new ShortcutBindingsEditor(session)
        {
            SaveHandler = _ => Task.CompletedTask
        };

        Assert.False(editor.SaveButton.IsEnabled);
        Assert.True(ToolTip.GetShowOnDisabled(editor.SaveButton));
        Assert.Equal(Texts.T("shortcuts.window.noChanges"), ToolTip.GetTip(editor.SaveButton));

        session.Clear(ActionId);
        Assert.True(editor.SaveButton.IsEnabled);
        string expectedEn = Texts.T("shortcuts.window.save") + " · "
            + ShortcutGesture.Parse("Primary+S").Display(EffectiveShortcutBindings.CurrentPlatform);
        Assert.Equal(expectedEn, ToolTip.GetTip(editor.SaveButton));

        Texts.SetLanguage("de");
        typeof(ShortcutBindingsEditor).GetMethod("OnLanguageChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, [null, EventArgs.Empty]);
        string expectedDe = Texts.T("shortcuts.window.save") + " · "
            + ShortcutGesture.Parse("Primary+S").Display(EffectiveShortcutBindings.CurrentPlatform);
        Assert.Equal(expectedDe, ToolTip.GetTip(editor.SaveButton));

        session.Discard();
        Assert.False(editor.SaveButton.IsEnabled);
        Assert.Equal(Texts.T("shortcuts.window.noChanges"), ToolTip.GetTip(editor.SaveButton));
    }

    [Fact]
    public void PrimaryFFocusesSearchPrimarySSavesAndActiveRecordingStillCapturesBoth() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var session = new ShortcutDraftSession(new ShortcutBindingsSection());
        List<ShortcutBindingsSection> commits = new();
        using var editor = new ShortcutBindingsEditor(session)
        {
            SaveHandler = draft => { commits.Add(draft); return Task.CompletedTask; }
        };
        Window window = new() { Width = 800, Height = 600, Content = editor };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            editor.SearchInput.Text = ActionId;
            Select(editor, ActionId);
            window.UpdateLayout();

            Button other = ButtonByKey(editor, "settings.shortcutsEditor.restoreDefault");
            Assert.True(other.Focus());
            Assert.False(editor.SearchInput.IsFocused);

            KeyModifiers primary = EffectiveShortcutBindings.CurrentPlatform == ShortcutPlatform.MacOS
                ? KeyModifiers.Meta
                : KeyModifiers.Control;

            var focusSearch = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.F,
                KeyModifiers = primary
            };
            other.RaiseEvent(focusSearch);
            Assert.True(focusSearch.Handled);
            Assert.True(editor.SearchInput.IsFocused);
            Assert.Equal(0, Math.Min(editor.SearchInput.SelectionStart, editor.SearchInput.SelectionEnd));
            Assert.Equal(ActionId.Length, Math.Max(editor.SearchInput.SelectionStart, editor.SearchInput.SelectionEnd));

            session.Clear(ActionId);
            Assert.True(editor.SaveButton.IsEnabled);
            var saveShortcut = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.S,
                KeyModifiers = primary
            };
            editor.SearchInput.RaiseEvent(saveShortcut);
            Assert.True(saveShortcut.Handled);
            Assert.Single(commits);
            Assert.False(session.IsDirty);

            // While recording, Primary+S and Primary+F are captured as shortcuts instead of saving or focusing search.
            session.RestoreDefault(ActionId);
            window.UpdateLayout();
            Assert.True(editor.SaveButton.IsEnabled);

            ClickKey(editor, "shortcuts.window.recordReplace");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(editor.IsRecording);
            Assert.True(ShortcutService.IsCapturing);

            KeyGestureInput capture = Field<KeyGestureInput>(editor, "_capture");
            Assert.True(capture.IsKeyboardFocusWithin);
            Control captureTarget = window.FocusManager?.GetFocusedElement() as Control ?? capture;

            Assert.False(editor.TryHandleKey(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.S,
                KeyModifiers = primary
            }));
            Assert.False(editor.TryHandleKey(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.F,
                KeyModifiers = primary
            }));

            captureTarget.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.S,
                KeyModifiers = primary
            });
            Assert.Single(commits);
            Assert.True(session.IsDirty);
            Assert.Equal(Key.S, capture.Gesture?.Key);
            Assert.Equal(primary, capture.Gesture?.KeyModifiers);

            captureTarget.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.F,
                KeyModifiers = primary
            });
            Assert.False(editor.SearchInput.IsFocused);
            Assert.Equal(Key.F, capture.Gesture?.Key);
            Assert.Equal(primary, capture.Gesture?.KeyModifiers);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    public void SaveRefreshesTheListOnceAfterCompletion(bool succeeds, bool newerEdit, bool detached) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var session = new ShortcutDraftSession();
        using var editor = new ShortcutBindingsEditor(session);
        Window window = new() { Width = 800, Height = 600, Content = editor };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            session.Clear(ActionId);
            editor.SearchInput.Text = ActionId;
            Select(editor, ActionId);
            Assert.True(editor.SearchInput.Focus());

            var completion = new TaskCompletionSource();
            editor.SaveHandler = _ => completion.Task;
            var save = (Task)typeof(ShortcutBindingsEditor).GetMethod("SaveAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(editor, null)!;
            Assert.False(save.IsCompleted);
            if (newerEdit) session.Clear("navigation.rules");
            if (detached) editor.Detach();

            int refreshes = 0;
            editor.ActionList.PropertyChanged += (_, change) =>
            {
                if (change.Property == ItemsControl.ItemsSourceProperty) refreshes++;
            };
            if (succeeds) completion.SetResult();
            else completion.SetException(new IOException("test save failure"));
            BooruComponentDispatcher.Wait(save);
            Assert.Equal(1, refreshes);
            Assert.Equal(ActionId, Assert.IsType<ListBoxItem>(editor.ActionList.SelectedItem).Tag);
            Assert.True(editor.SearchInput.IsFocused);
            Assert.Equal(!succeeds || newerEdit, editor.SaveButton.IsEnabled);
            string status = Field<TextBlock>(editor, "_status").Text!;
            if (succeeds)
                Assert.Equal(Texts.T(newerEdit ? "shortcuts.window.savedPending" : "shortcuts.window.saved"), status);
            else
                Assert.Equal(Texts.T("shortcuts.window.saveFailed", Texts.T("error.cause.io")), status);
            Assert.Equal(succeeds, session.Baseline.HasOverride(ActionId));
            Assert.Equal(newerEdit, session.Draft.HasOverride("navigation.rules"));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ShortcutsWindowForwardsUnhandledWindowKeysToEditor()
    {
        string source = Source("Desktop/Views/Shortcuts/ShortcutsWindow.cs");
        int onKeyDown = source.IndexOf("private void OnKeyDown(", StringComparison.Ordinal);
        Assert.True(onKeyDown > 0);
        string handler = source[onKeyDown..source.IndexOf("private void OnClosing(", onKeyDown, StringComparison.Ordinal)];
        Assert.Contains("if (e.Handled || ShortcutService.IsCapturing) return;", handler);
        Assert.Contains("if (CommandBindings.Matches(e, \"viewer.shortcut-help\"))", handler);
        Assert.Contains("Editor.TryHandleKey(e);", handler);
    }

    private static void Select(ShortcutBindingsEditor editor, string id)
    {
        ListBox list = editor.ActionList;
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => item.Tag as string == id);
    }

    private static Button ButtonByKey(ShortcutBindingsEditor editor, string key) =>
        editor.DescendantsOfType<Button>().Single(button => button.Content as string == Texts.T(key));

    private static void ClickKey(ShortcutBindingsEditor editor, string key) =>
        ButtonByKey(editor, key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static string Source(string relative, [CallerFilePath] string caller = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(caller)!, "../..", relative)));
}
