using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Views.Shortcuts;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

/// <summary>
/// Headless visual and template checks for Ursa 2.3.1 <see cref="KeyGestureInput"/> adoption via
/// <see cref="ShortcutKeyGestureInput"/>: workspace <c>Border.keycap</c> template, macOS Apple order/glyphs
/// (<c>⌃ ⌥ ⇧ ⌘</c>), live modifier accumulation/release, placeholder visibility and clear button wiring.
/// </summary>
[Collection("Avalonia global state")]
public sealed class KeyGestureInputAdoptTests
{
    [Fact]
    public void RendersWorkspaceKeycapsWithAppleOrderAndGlyphsOnMacOS() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ShortcutKeyGestureInput input = new()
        {
            Platform = ShortcutPlatform.MacOS,
            PlaceholderText = "No shortcut recorded yet",
            FocusedPlaceholderText = "Press a key combination…",
            ClearButtonLabel = "Clear recorded shortcut",
            MinHeight = 36
        };
        Window window = new() { Width = 360, Height = 120, Content = input };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            TextBlock placeholder = input.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Placeholder");
            TextBlock focusedPlaceholder = input.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_FocusedPlaceholder");
            ItemsControl keysControl = input.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "PART_Keys");
            Button clearButton = input.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_ClearButton");

            Assert.True(placeholder.IsVisible);
            Assert.False(focusedPlaceholder.IsVisible);
            Assert.False(clearButton.IsVisible);
            Assert.Equal("Clear recorded shortcut", AutomationProperties.GetName(clearButton));
            Assert.Equal("Clear recorded shortcut", ToolTip.GetTip(clearButton));
            Assert.Empty(KeycapTexts(keysControl));

            // Focus switches from the unfocused placeholder to the focused prompt.
            Assert.True(input.Focus());
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.False(placeholder.IsVisible);
            Assert.True(focusedPlaceholder.IsVisible);

            // Live modifier accumulation (Ursa 2.3.1) renders Apple glyphs in Apple order (⌥ ⇧ ⌘) using Border.keycap,
            // never Semi's TagLabel.
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.LWin, KeyModifiers = KeyModifiers.Meta });
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.LeftAlt, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Alt });
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.LeftShift, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Alt | KeyModifiers.Shift });
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.NotNull(input.Gesture);
            Assert.Equal(Key.None, input.Gesture!.Key);
            Assert.Equal(["⌥", "⇧", "⌘"], input.Keys);
            Assert.Equal(["⌥", "⇧", "⌘"], KeycapTexts(keysControl));
            Assert.Empty(keysControl.GetVisualDescendants().OfType<Label>());
            Assert.False(placeholder.IsVisible);
            Assert.False(focusedPlaceholder.IsVisible);

            // Releasing one held modifier updates the live preview cleanly.
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.LeftShift, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Alt });
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(["⌥", "⌘"], input.Keys);
            Assert.Equal(["⌥", "⌘"], KeycapTexts(keysControl));

            // Completing the gesture adds the key keycap and reveals PART_ClearButton.
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.R, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Alt | KeyModifiers.Shift });
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(["⌥", "⇧", "⌘", "R"], input.Keys);
            Assert.Equal(["⌥", "⇧", "⌘", "R"], KeycapTexts(keysControl));
            Assert.True(clearButton.IsVisible);

            // Clicking PART_ClearButton empties Gesture and removes all keycaps.
            clearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Null(input.Gesture);
            Assert.Empty(input.Keys);
            Assert.Empty(KeycapTexts(keysControl));
            Assert.False(clearButton.IsVisible);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void MacOSDisplayPartsCoverAppleModifierOrderSpecialKeysAndLiveModifierPreviews()
    {
        Assert.Equal(["⌃", "⌥", "⇧", "⌘", "K"], ShortcutGesture.DisplayParts(
            new KeyGesture(Key.K, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta),
            ShortcutPlatform.MacOS));
        Assert.Equal(["⌘", "⌫"], ShortcutGesture.DisplayParts(new KeyGesture(Key.Back, KeyModifiers.Meta), ShortcutPlatform.MacOS));
        Assert.Equal(["⌥", "↩"], ShortcutGesture.DisplayParts(new KeyGesture(Key.Enter, KeyModifiers.Alt), ShortcutPlatform.MacOS));
        Assert.Equal(["⌥", "⌘", "←"], ShortcutGesture.DisplayParts(new KeyGesture(Key.Left, KeyModifiers.Meta | KeyModifiers.Alt), ShortcutPlatform.MacOS));
        Assert.Equal(["⇧", "F5 (Fn)"], ShortcutGesture.DisplayParts(new KeyGesture(Key.F5, KeyModifiers.Shift), ShortcutPlatform.MacOS));
        Assert.Equal(["⌘", "3"], ShortcutGesture.DisplayParts(new KeyGesture(Key.D3, KeyModifiers.Meta), ShortcutPlatform.MacOS));
        Assert.Equal(["⌃", "⌥", "⇧", "⌘"], ShortcutGesture.DisplayParts(
            new KeyGesture(Key.None, KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt | KeyModifiers.Shift),
            ShortcutPlatform.MacOS));
        Assert.Equal(["⌥", "⌘"], ShortcutGesture.DisplayParts(new KeyGesture(Key.LWin, KeyModifiers.Alt), ShortcutPlatform.MacOS));
        Assert.Empty(ShortcutGesture.DisplayParts(new KeyGesture(Key.None, KeyModifiers.None), ShortcutPlatform.MacOS));
    }

    private static string[] KeycapTexts(ItemsControl keysControl) => keysControl
        .GetVisualDescendants()
        .OfType<Border>()
        .Where(border => border.Classes.Contains("keycap"))
        .Select(border => Assert.IsType<TextBlock>(border.Child).Text ?? "")
        .ToArray();
}

/// <summary>
/// Localization and <see cref="ShortcutBindingsEditor"/> recorder-state tests for Ursa 2.3.1
/// <see cref="KeyGestureInput"/> adoption across all built-in and bundled language packs.
/// </summary>
[Collection("Localization")]
public sealed class KeyGestureInputLocalizationTests : IDisposable
{
    private const string ActionId = "navigation.archive";
    private static readonly string[] NewKeys =
    [
        "settings.shortcutsEditor.capturePlaceholder",
        "settings.shortcutsEditor.captureFocusedPlaceholder",
        "settings.shortcutsEditor.clearRecording",
    ];
    private readonly string _language = Texts.Language;

    public KeyGestureInputLocalizationTests()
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
    public void WindowsAndLinuxKeycapsFollowLiveInterfaceLanguage()
    {
        ShortcutKeyGestureInput input = new() { Platform = ShortcutPlatform.Linux };
        input.Gesture = new KeyGesture(Key.Delete, KeyModifiers.Control | KeyModifiers.Shift);
        Assert.Equal(["Ctrl", "Shift", "Delete"], input.Keys);

        Texts.SetLanguage("de");
        input.RefreshKeys();
        Assert.Equal(["Strg", "Umschalt", "Entf"], input.Keys);

        input.Gesture = new KeyGesture(Key.None, KeyModifiers.Control | KeyModifiers.Shift);
        Assert.Equal(["Strg", "Umschalt"], input.Keys);

        Texts.SetLanguage("it");
        input.RefreshKeys();
        Assert.Equal([Texts.T("key.ctrl"), Texts.T("key.shift")], input.Keys);

        input.Platform = ShortcutPlatform.MacOS;
        Assert.Equal(["⌃", "⇧"], input.Keys);
    }

    [Fact]
    public void ShortcutBindingsEditorHandlesLiveModifierPreviewClearAndLanguageRefresh()
    {
        using var editor = new ShortcutBindingsEditor();
        Select(editor, ActionId);

        ShortcutKeyGestureInput capture = Assert.IsType<ShortcutKeyGestureInput>(Field<KeyGestureInput>(editor, "_capture"));
        Button apply = ButtonByKey(editor, "settings.shortcutsEditor.applyRecording");
        Button takeOver = ButtonByKey(editor, "settings.shortcutsEditor.takeOver");
        TextBlock pendingLabel = Field<TextBlock>(editor, "_pendingLabel");

        Assert.Equal(Texts.T("settings.shortcutsEditor.capturePlaceholder"), capture.PlaceholderText);
        Assert.Equal(Texts.T("settings.shortcutsEditor.captureFocusedPlaceholder"), capture.FocusedPlaceholderText);
        Assert.Equal(Texts.T("settings.shortcutsEditor.clearRecording"), capture.ClearButtonLabel);

        ClickKey(editor, "shortcuts.window.recordReplace");
        Assert.True(editor.IsRecording);

        // Holding a modifier key shows a live keycap preview without creating an invalid pending gesture.
        capture.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.LeftShift,
            KeyModifiers = KeyModifiers.Shift
        });
        Assert.NotNull(capture.Gesture);
        Assert.Equal(Key.None, capture.Gesture!.Key);
        string expectedModifier = EffectiveShortcutBindings.CurrentPlatform == ShortcutPlatform.MacOS
            ? "⇧"
            : Texts.T("key.shift");
        Assert.Equal([expectedModifier], capture.Keys);
        Assert.Null(Field<ShortcutGesture?>(editor, "_pending"));
        Assert.Equal("", pendingLabel.Text);
        Assert.False(apply.IsEnabled);
        Assert.False(takeOver.IsEnabled);
        Assert.True(editor.IsRecording);

        // Completing the gesture populates _pending and enables Apply / Take over.
        capture.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.F9,
            KeyModifiers = KeyModifiers.Shift
        });
        Assert.NotNull(Field<ShortcutGesture?>(editor, "_pending"));
        Assert.True(apply.IsEnabled);
        Assert.True(takeOver.IsEnabled);

        // Clearing via Ursa's Clear() resets _pending and disables commit buttons while keeping recording active.
        capture.Clear();
        Assert.Null(capture.Gesture);
        Assert.Empty(capture.Keys);
        Assert.Null(Field<ShortcutGesture?>(editor, "_pending"));
        Assert.Equal("", pendingLabel.Text);
        Assert.False(apply.IsEnabled);
        Assert.False(takeOver.IsEnabled);
        Assert.True(editor.IsRecording);

        // Switching interface language updates recorder placeholders, clear-button label and keycaps live.
        capture.Gesture = new KeyGesture(Key.Delete, KeyModifiers.Control | KeyModifiers.Shift);
        Texts.SetLanguage("de");
        typeof(ShortcutBindingsEditor).GetMethod("OnLanguageChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, [null, EventArgs.Empty]);
        Assert.Equal(Texts.T("settings.shortcutsEditor.capturePlaceholder"), capture.PlaceholderText);
        Assert.Equal(Texts.T("settings.shortcutsEditor.captureFocusedPlaceholder"), capture.FocusedPlaceholderText);
        Assert.Equal(Texts.T("settings.shortcutsEditor.clearRecording"), capture.ClearButtonLabel);
        if (EffectiveShortcutBindings.CurrentPlatform != ShortcutPlatform.MacOS)
            Assert.Equal(["Strg", "Umschalt", "Entf"], capture.Keys);
    }

    [Fact]
    public void AllBuiltInAndBundledLanguagePacksTranslateNewKeyGestureInputTexts()
    {
        foreach (string key in NewKeys)
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? english) && !string.IsNullOrWhiteSpace(english), key);
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? german) && !string.IsNullOrWhiteSpace(german), key);
            Assert.NotEqual(english, german);
        }

        IReadOnlyList<string> bundled = Texts.BundledPackCodes();
        Assert.Equal(10, bundled.Count);
        foreach (string code in bundled)
        {
            Texts.SetLanguage(code);
            foreach (string key in NewKeys)
            {
                string value = Texts.T(key);
                Assert.False(string.IsNullOrWhiteSpace(value), $"{code}/{key} is empty");
                Assert.NotEqual(key, value);
                Assert.NotEqual(BuiltInCatalog.English[key], value);
            }
        }
    }

    private static T Field<T>(ShortcutBindingsEditor editor, string name) =>
        (T)typeof(ShortcutBindingsEditor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;

    private static void Select(ShortcutBindingsEditor editor, string id)
    {
        ListBox list = Field<ListBox>(editor, "_actions");
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => item.Tag as string == id);
    }

    private static Button ButtonByKey(ShortcutBindingsEditor editor, string key) => Controls(editor).OfType<Button>()
        .Single(button => button.Content as string == Texts.T(key));

    private static void ClickKey(ShortcutBindingsEditor editor, string key) =>
        ButtonByKey(editor, key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static IEnumerable<Control> Controls(Control control)
    {
        yield return control;
        IEnumerable<Control> children = control switch
        {
            Panel panel => panel.Children,
            Decorator { Child: { } child } => [child],
            ContentControl { Content: Control content } => [content],
            _ => []
        };
        foreach (Control child in children)
            foreach (Control descendant in Controls(child))
                yield return descendant;
    }
}
