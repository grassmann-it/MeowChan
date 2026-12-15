using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;
using Ursa.Controls;

namespace MeowChan.DesktopSmoke;

internal static partial class PluginManagementChecks
{
    private static Task CheckFixedDraftFooterAsync(MainWindow window, PluginsPage page, PluginProfileStore profile, string candidateId) =>
        AtBarebonesMinimumAsync(window, async () =>
        {
            using MediaNativeInput input = new(window);
            // The fixture occupies the shell host without becoming its registered PluginsPage.
            page.ApplyWorkView(WorkViewSetting.Parse(window.SessionHost.Config.WorkspaceMode), viewChanged: true);
            WrapPanel headerActions = page.FindControl<WrapPanel>("PluginsHeaderActions")!;
            Require(headerActions.IsEffectivelyVisible, "The compact plugin list lost its header actions.");
            page.Select(candidateId);
            Require(!headerActions.IsEffectivelyVisible && page.FindControl<Button>("PluginsHelpButton")!.IsEffectivelyVisible,
                "The compact plugin detail did not set aside the list toolbar while keeping Help.");
            ScrollViewer scroll = page.FindControl<ScrollViewer>("PluginDetailsPane")!;
            Border footer = page.FindControl<Border>("PluginDraftFooter")!;
            Button discard = page.FindControl<Button>("PluginDiscard")!;
            Button save = page.FindControl<Button>("PluginSave")!;
            TextBlock status = page.FindControl<TextBlock>("PluginDraftStatus")!;
            SelectableTextBlock reasons = page.FindControl<SelectableTextBlock>("PluginDraftReasons")!;
            TextBlock error = page.FindControl<TextBlock>("PluginPageError")!;

            foreach (string language in new[] { "en", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans", "de" })
            {
                Texts.SetLanguage(language);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                // Without a draft (or with an unchanged one) the footer is not in the card at all: no two disabled actions
                // and no "No changed draft is available." noise.
                Require(Texts.Language == language && !footer.IsEffectivelyVisible,
                    $"The draft footer was shown without a draft in {language}.");
                if (language is "en" or "de")
                    Program.CaptureWindow(window, $"smoke-plugin-draft-footer-idle-{language}.png");
            }

            PluginSettingsEditor editor = await PluginSettingsFormChecks.OpenManagedScopeAsync(page, SettingScope.Plugin);
            TextBox number = (TextBox)editor.FindField("number")!;
            TextBox lastField = (TextBox)editor.FindField("uri")!;
            var presenter = number.FindAncestorOfType<ScrollContentPresenter>()!;
            Require(ReferenceEquals(presenter.FindAncestorOfType<ScrollViewer>(), scroll),
                "The draft fields are not clipped and scrolled by the detail pane.");
            TextBlock fieldError = ((Panel)number.Parent!).Children.OfType<TextBlock>()
                .Single(label => label.Classes.Contains("workspace-error"));
            Control fieldLabel = AutomationProperties.GetLabeledBy(number)!;
            Require(number.Focus(), "Could not focus the integer field before editing.");
            await EnterNumberAsync("1.5");
            scroll.Offset = default;
            window.UpdateLayout();
            Point initialFooter = footer.TranslatePoint(default, page)!.Value;
            Require(VisibleFooter() && !FullyVisibleWithin(lastField, scroll), "The long draft fixture did not begin above its last field.");
            await RevealAsync(window, lastField);
            Require(scroll.Offset.Y > 1 && VisibleFooter() &&
                Math.Abs(footer.TranslatePoint(default, page)!.Value.Y - initialFooter.Y) <= 1,
                "The draft footer moved when scrolling to the last settings field.");
            Program.CaptureWindow(window, "smoke-plugin-draft-footer-last-field-de.png");

            long revision = (await profile.ReadAsync()).Revision;
            Require(lastField.Focus(), "Could not focus the last settings field.");
            await TabToDiscardAsync();
            await input.KeyAsync(MediaNativeInput.Tab);
            Require(save.IsFocused && VisibleFooter(), "Tab did not move from the left Discard action to the right Save action.");
            await input.KeyAsync(MediaNativeInput.Space);
            await Program.WaitUntilAsync(() => number.IsFocused && FullyVisibleWithin(number, scroll)
                && FullyVisibleWithin(number, presenter) && FullyVisibleWithin(fieldLabel, presenter)
                && FullyVisibleWithin(fieldError, presenter), InvalidSaveGeometry);
            Require(VisibleFooter() && FullyVisibleWithin(error, page) && error.Text == Texts.T("plugins.error.fields")
                && fieldError.Text == Texts.T("plugins.integerError") && number.Text == "1.5"
                && (await profile.ReadAsync()).Revision == revision,
                "An invalid save lost its message, footer, focused raw input or unchanged profile.");
            Program.CaptureWindow(window, "smoke-plugin-draft-footer-invalid-de.png");
            Console.WriteLine($"PLUGIN DRAFT INVALID: revision={revision}; {InvalidSaveGeometry()}");
            await NativeFeatureCheckpoint.HoldAsync("plugin-draft-invalid", page, number, number, fieldLabel, fieldError, discard, save);

            await EnterNumberAsync("4");
            await TabToDiscardAsync();
            await input.KeyAsync(MediaNativeInput.Tab);
            Require(save.IsFocused, "The corrected draft could not be saved by keyboard.");
            await input.KeyAsync(MediaNativeInput.Space);
            await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentDraft?.Dirty == false);
            PluginProfileSnapshot saved = await profile.ReadAsync();
            Require(saved.Revision > revision && saved.Plugins.Single().Pending?.Configuration.PluginSettings.Values
                .Single(value => value.Key == "number").Integer == 4, "Keyboard Save did not persist the corrected draft.");
            Console.WriteLine($"PLUGIN DRAFT SAVED: revision={revision}->{saved.Revision}; pending number=4");

            editor = await PluginSettingsFormChecks.OpenManagedScopeAsync(page, SettingScope.Plugin);
            number = (TextBox)editor.FindField("number")!;
            Require(number.Text == "4", $"The editor reopened with '{number.Text}' after saving 4.");
            Require(number.Focus(), "Could not focus the changed setting before discarding.");
            await EnterNumberAsync("5");
            await TabToDiscardAsync();
            await input.KeyAsync(MediaNativeInput.Space);
            PopConfirm confirmation = await WaitForOwnedDiscardPopupAsync(window, page, discard);
            Button cancel = PopupAction(confirmation, PopConfirm.PART_CancelButton);
            Require(cancel.Focus(), "The Discard cancel action could not receive keyboard focus.");
            await input.KeyAsync(MediaNativeInput.Space);
            await Program.WaitUntilAsync(() => !page.IsBusy && !page.IsDiscardConfirmationOpen && discard.IsFocused);
            Require(number.Text == "5" && page.CurrentDraft?.Plugin.Text("number") == "5"
                && (await profile.ReadAsync()).Revision == saved.Revision, "Keyboard Cancel changed the raw draft or saved revision.");
            Console.WriteLine($"PLUGIN DRAFT CANCELLED: revision={saved.Revision}; raw=5; focus={discard.Name}");

            await input.KeyAsync(MediaNativeInput.Space);
            confirmation = await WaitForOwnedDiscardPopupAsync(window, page, discard);
            Button confirm = PopupAction(confirmation, PopConfirm.PART_ConfirmButton);
            Require(confirm.Focus(), "The Discard confirmation could not receive keyboard focus.");
            await input.KeyAsync(MediaNativeInput.Space);
            await Program.WaitUntilAsync(() => !page.IsBusy && !page.IsDiscardConfirmationOpen && !footer.IsEffectivelyVisible
                && window.FocusManager?.GetFocusedElement() is Control focused
                && focused.IsAttachedToVisualTree() && focused.IsEffectivelyVisible && page.IsVisualAncestorOf(focused));
            PluginProfileSnapshot afterDiscard = await profile.ReadAsync();
            string? restored = page.CurrentDraft?.Plugin.Text("number");
            long? pending = afterDiscard.Plugins.Single().Pending?.Configuration.PluginSettings.Values
                .Single(value => value.Key == "number").Integer;
            Control? afterDiscardFocus = window.FocusManager?.GetFocusedElement() as Control;
            bool visible = VisibleFooter();
            Require(!visible && restored == "4" && afterDiscard.Revision == saved.Revision && pending == 4
                && afterDiscardFocus != null && !ReferenceEquals(afterDiscardFocus, discard) && page.IsVisualAncestorOf(afterDiscardFocus),
                $"Keyboard Discard did not restore the saved draft, hide the idle footer and return focus. "
                + $"Restored={restored}; pending={pending}; revision={afterDiscard.Revision}; expected={saved.Revision}; "
                + $"focus={afterDiscardFocus?.Name ?? afterDiscardFocus?.GetType().Name}; footerVisible={visible}; body={InWindow(scroll)}; footer={InWindow(footer)}; "
                + $"discard={InWindow(discard)}; save={InWindow(save)}; error={error.Text}.");
            Console.WriteLine($"PLUGIN DRAFT DISCARDED: revision={afterDiscard.Revision}; restored number=4; focus={afterDiscardFocus?.Name ?? afterDiscardFocus?.GetType().Name}");

            await input.KeyAsync(MediaNativeInput.Escape);
            await Program.WaitUntilAsync(() => page.FindControl<Grid>("PluginListPane")!.IsEffectivelyVisible
                && headerActions.IsEffectivelyVisible && FullyVisibleWithin(page.FindControl<Button>("PluginsAdd")!, page));
            Console.WriteLine($"PLUGIN DRAFT FOOTER PASS: {window.ClientSize} DIP, scale {window.RenderScaling}, 12 languages, last field, invalid save focus, corrected save, cancel and confirm discard, list toolbar restored.");

            string InvalidSaveGeometry() =>
                $"client={window.ClientSize}; header={InWindow(page.FindControl<Control>("PluginsPageHeader")!)}; "
                + $"summary={InWindow(error)}; scroll={InWindow(scroll)}; offset={scroll.Offset}; extent={scroll.Extent}; "
                + $"viewport={scroll.Viewport}; presenter={InWindow(presenter)}; clip={presenter.ClipToBounds}; "
                + $"number={InWindow(number)}; focused={number.IsFocused}; raw={number.Text}; label={InWindow(fieldLabel)}; "
                + $"fieldError={InWindow(fieldError)}; message={fieldError.Text}; "
                + $"footer={InWindow(footer)}; discard={InWindow(discard)}; save={InWindow(save)}";

            Rect InWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

            static Button PopupAction(PopConfirm confirmation, string name) =>
                confirmation.GetVisualDescendants().OfType<Popup>().Single(popup => popup.Name == PopConfirm.PART_Popup)
                    .Child!.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

            async Task EnterNumberAsync(string value)
            {
                if (OperatingSystem.IsLinux())
                {
                    await input.ChordAsync('a', MediaNativeInput.ControlLeft);
                    foreach (char character in value) await input.KeyAsync(character);
                }
                else number.Text = value;
                Require(number.Text == value, $"The integer field did not retain the raw edit {value}.");
            }

            bool VisibleFooter()
            {
                Point? bodyTop = scroll.TranslatePoint(default, page);
                Point? footerTop = footer.TranslatePoint(default, page);
                Point? discardPosition = discard.TranslatePoint(default, footer);
                Point? savePosition = save.TranslatePoint(default, footer);
                return FullyVisibleWithin(footer, page) && FullyVisibleWithin(discard, footer) && FullyVisibleWithin(save, footer)
                    && bodyTop is { } body && footerTop is { } bottom && body.Y + scroll.Bounds.Height <= bottom.Y + 1
                    && discardPosition is { } left && savePosition is { } right && left.X + discard.Bounds.Width <= right.X + 1;
            }

            async Task TabToDiscardAsync()
            {
                for (int step = 0; step < 32 && !discard.IsFocused; step++)
                    await input.KeyAsync(MediaNativeInput.Tab);
                Require(discard.IsFocused && VisibleFooter(), "The fixed Discard action was not reachable in the detail tab order.");
            }
        });

    private static bool FullyVisibleWithin(Control control, Control container) =>
        control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0
        && control.TranslatePoint(default, container) is { } point
        && point.X >= -1 && point.Y >= -1
        && point.X + control.Bounds.Width <= container.Bounds.Width + 1
        && point.Y + control.Bounds.Height <= container.Bounds.Height + 1;
}
