using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Views.Shortcuts;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ShortcutPlatformHintsF1F2Tests : IDisposable
{
    private readonly string _language = Texts.Language;

    public ShortcutPlatformHintsF1F2Tests()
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
    public void BackspaceClearsSelectedBindingInShortcutEditor() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string actionId = "navigation.archive";
        var session = new ShortcutDraftSession(new ShortcutBindingsSection());
        Assert.NotEmpty(session.Requested(actionId));

        using var editor = new ShortcutBindingsEditor(session);
        Window window = new() { Width = 800, Height = 600, Content = editor };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            editor.SearchInput.Text = actionId;
            window.UpdateLayout();

            ListBoxItem row = editor.ActionList.Items.OfType<ListBoxItem>()
                .Single(item => item.Tag as string == actionId);
            editor.ActionList.SelectedItem = row;
            window.UpdateLayout();
            Assert.True(row.Focus());

            // Modifiers keep Backspace from clearing the binding accidentally.
            var modifiedBackspace = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Back,
                KeyModifiers = KeyModifiers.Shift
            };
            row.RaiseEvent(modifiedBackspace);
            Assert.False(modifiedBackspace.Handled);
            Assert.NotEmpty(session.Requested(actionId));

            var backspace = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Back,
                KeyModifiers = KeyModifiers.None
            };
            row.RaiseEvent(backspace);

            Assert.True(backspace.Handled);
            Assert.Empty(session.Requested(actionId));
            Assert.Empty(session.Snapshot().For(actionId));
            Assert.Equal("Unbound", session.Draft.Overrides
                .Single(entry => entry.Name == actionId)
                .Value.GetProperty("Mode").GetString());
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void WindowAndCardHintsReflectPlatformAndCustomHelpGesture()
    {
        Texts.SetLanguage("en");
        string macKeysHelp = PlatformKeyNames.ShortcutsWindowKeysHelp(ShortcutPlatform.MacOS);
        string macCardHint = PlatformKeyNames.ShortcutsCardHint(ShortcutPlatform.MacOS);
        Assert.Contains("↩", macKeysHelp, StringComparison.Ordinal);
        Assert.Contains("⌫ / ⌦", macKeysHelp, StringComparison.Ordinal);
        Assert.Contains("⌘?", macKeysHelp, StringComparison.Ordinal);
        Assert.DoesNotContain("Delete", macKeysHelp, StringComparison.Ordinal);
        Assert.Contains("⌘?", macCardHint, StringComparison.Ordinal);
        Assert.DoesNotContain("F1", macCardHint, StringComparison.Ordinal);

        string linuxKeysHelpEn = PlatformKeyNames.ShortcutsWindowKeysHelp(ShortcutPlatform.Linux);
        string linuxCardHintEn = PlatformKeyNames.ShortcutsCardHint(ShortcutPlatform.Linux);
        Assert.Contains("Enter", linuxKeysHelpEn, StringComparison.Ordinal);
        Assert.Contains("Delete / Backspace", linuxKeysHelpEn, StringComparison.Ordinal);
        Assert.Contains("F1", linuxKeysHelpEn, StringComparison.Ordinal);
        Assert.DoesNotContain("⌫", linuxKeysHelpEn, StringComparison.Ordinal);
        Assert.Contains("F1", linuxCardHintEn, StringComparison.Ordinal);
        Assert.DoesNotContain("⌘", linuxCardHintEn, StringComparison.Ordinal);

        Texts.SetLanguage("de");
        string linuxKeysHelpDe = PlatformKeyNames.ShortcutsWindowKeysHelp(ShortcutPlatform.Linux);
        string linuxCardHintDe = PlatformKeyNames.ShortcutsCardHint(ShortcutPlatform.Linux);
        Assert.Contains("Entf", linuxKeysHelpDe, StringComparison.Ordinal);
        Assert.Contains("Rücktaste", linuxKeysHelpDe, StringComparison.Ordinal);
        Assert.Contains("F1", linuxKeysHelpDe, StringComparison.Ordinal);
        Assert.Contains("F1", linuxCardHintDe, StringComparison.Ordinal);

        Texts.SetLanguage("en");
        var customSection = new ShortcutBindingsSection().Set("viewer.shortcut-help", [ShortcutGesture.Parse("F2")]);
        var customMac = EffectiveShortcutBindings.Build(customSection, ShortcutPlatform.MacOS);
        var customLinux = EffectiveShortcutBindings.Build(customSection, ShortcutPlatform.Linux);

        string customMacKeysHelp = PlatformKeyNames.ShortcutsWindowKeysHelp(ShortcutPlatform.MacOS, customMac);
        string customMacCardHint = PlatformKeyNames.ShortcutsCardHint(ShortcutPlatform.MacOS, customMac);
        Assert.Contains("F2 (Fn)", customMacKeysHelp, StringComparison.Ordinal);
        Assert.DoesNotContain("⌘?", customMacKeysHelp, StringComparison.Ordinal);
        Assert.Contains("F2 (Fn)", customMacCardHint, StringComparison.Ordinal);
        Assert.DoesNotContain("⌘?", customMacCardHint, StringComparison.Ordinal);

        string customLinuxKeysHelp = PlatformKeyNames.ShortcutsWindowKeysHelp(ShortcutPlatform.Linux, customLinux);
        string customLinuxCardHint = PlatformKeyNames.ShortcutsCardHint(ShortcutPlatform.Linux, customLinux);
        Assert.Contains("F2", customLinuxKeysHelp, StringComparison.Ordinal);
        Assert.DoesNotContain("F1", customLinuxKeysHelp, StringComparison.Ordinal);
        Assert.Contains("F2", customLinuxCardHint, StringComparison.Ordinal);
        Assert.DoesNotContain("F1", customLinuxCardHint, StringComparison.Ordinal);

        var unboundSection = new ShortcutBindingsSection().Set("viewer.shortcut-help", []);
        var unboundMac = EffectiveShortcutBindings.Build(unboundSection, ShortcutPlatform.MacOS);
        var unboundLinux = EffectiveShortcutBindings.Build(unboundSection, ShortcutPlatform.Linux);
        Assert.Contains("⎋", PlatformKeyNames.ShortcutsWindowKeysHelp(ShortcutPlatform.MacOS, unboundMac), StringComparison.Ordinal);
        Assert.Contains("Escape", PlatformKeyNames.ShortcutsWindowKeysHelp(ShortcutPlatform.Linux, unboundLinux), StringComparison.Ordinal);
        Assert.Contains(CommandCatalog.Label("navigation.app-menu"),
            PlatformKeyNames.ShortcutsCardHint(ShortcutPlatform.MacOS, unboundMac), StringComparison.Ordinal);
        Assert.Contains(CommandCatalog.Label("navigation.app-menu"),
            PlatformKeyNames.ShortcutsCardHint(ShortcutPlatform.Linux, unboundLinux), StringComparison.Ordinal);

        // Live editor and settings card refresh their help text when viewer.shortcut-help changes in the session.
        var card = new ShortcutEditor();
        card.Load(customSection);
        using var editor = new ShortcutBindingsEditor(card.Session);
        string expectedListHelp = PlatformKeyNames.ShortcutsWindowKeysHelp(EffectiveShortcutBindings.CurrentPlatform, card.Session.Snapshot());
        string expectedCardHint = PlatformKeyNames.ShortcutsCardHint(bindings: card.Session.Snapshot());
        Assert.Equal(expectedListHelp, AutomationProperties.GetHelpText(editor.ActionList));
        Assert.Contains("F2", expectedListHelp, StringComparison.Ordinal);
        Button open = card.DescendantsOfType<Button>().Single(button => button.Name == "SettingsShortcutsOpen");
        Assert.Equal(expectedCardHint, AutomationProperties.GetHelpText(open));
        Assert.Contains(card.DescendantsOfType<TextBlock>(), block => block.Text == expectedCardHint);
    }

    [Fact]
    public void AllEightKeysFormatCleanlyInAllTwelveLanguagesWithoutLiteralCtrlCmd()
    {
        string[] rawKeys =
        [
            "shortcuts.window.keysHelp",
            "shortcuts.card.hint",
            "tags.merge.selectHint",
            "admission.details.open",
            "media.selection.howTo",
            "archive.media.selection.help",
            "settings.footer.shortcutsHelp",
            "shortcuts.issue.booruTextInput"
        ];
        var booruInvalid = new ShortcutBindingsSection().Set("booru.search.alternate", [ShortcutGesture.Parse("A")]);
        var macBooruIssue = Assert.Single(EffectiveShortcutBindings.Build(booruInvalid, ShortcutPlatform.MacOS).Issues
            .Where(i => i.Reason?.Code == "booruTextInput"));
        var linuxBooruIssue = Assert.Single(EffectiveShortcutBindings.Build(booruInvalid, ShortcutPlatform.Linux).Issues
            .Where(i => i.Reason?.Code == "booruTextInput"));

        string[] languages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).ToArray();
        Assert.Equal(12, languages.Length);

        foreach (string code in languages)
        {
            Texts.SetLanguage(code);
            Assert.Empty(Texts.Warnings);

            foreach (string key in rawKeys)
            {
                string template = Texts.T(key);
                Assert.False(string.IsNullOrWhiteSpace(template), $"{code}/{key} is empty");
                Assert.DoesNotContain("Ctrl/Cmd", template, StringComparison.Ordinal);
                Assert.DoesNotContain("Strg/Cmd", template, StringComparison.Ordinal);
                Assert.DoesNotContain("Ctrl+", template, StringComparison.Ordinal);
                Assert.DoesNotContain("Strg+", template, StringComparison.Ordinal);
                Assert.DoesNotContain("F1", template, StringComparison.Ordinal);
                Assert.DoesNotContain("F6", template, StringComparison.Ordinal);
            }

            string macKeysHelp = PlatformKeyNames.ShortcutsWindowKeysHelp(ShortcutPlatform.MacOS);
            string macCardHint = PlatformKeyNames.ShortcutsCardHint(ShortcutPlatform.MacOS);
            string macTagMerge = Texts.T("tags.merge.selectHint", PlatformKeyNames.Primary(ShortcutPlatform.MacOS));
            string macAdmission = PlatformKeyNames.AdmissionDetailsOpen("1 added", ShortcutPlatform.MacOS);
            string macMediaHowTo = PlatformKeyNames.MediaSelectionHowTo(ShortcutPlatform.MacOS);
            string macArchiveHelp = PlatformKeyNames.ArchiveMediaSelectionHelp(ShortcutPlatform.MacOS);
            string macFooterHelp = PlatformKeyNames.FooterShortcutsHelp(ShortcutPlatform.MacOS);
            string macBooru = ShortcutIssueCatalog.Render(macBooruIssue);

            string[] macAll = [macKeysHelp, macCardHint, macTagMerge, macAdmission, macMediaHowTo, macArchiveHelp, macFooterHelp, macBooru];
            foreach (string formatted in macAll)
            {
                Assert.False(string.IsNullOrWhiteSpace(formatted), code);
                Assert.DoesNotContain("Ctrl/Cmd", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("Strg/Cmd", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2}", formatted, StringComparison.Ordinal);
            }
            Assert.Contains("⌫ / ⌦", macKeysHelp, StringComparison.Ordinal);
            Assert.Contains("⌥↓", macAdmission, StringComparison.Ordinal);
            Assert.Contains(Texts.T("archive.media.selection.quickView", "␣"), macArchiveHelp, StringComparison.Ordinal);
            Assert.DoesNotContain("F6", macAdmission, StringComparison.Ordinal);
            foreach (string cmdText in new[] { macKeysHelp, macCardHint, macTagMerge, macMediaHowTo, macArchiveHelp, macFooterHelp, macBooru })
                Assert.Contains("⌘", cmdText, StringComparison.Ordinal);

            string linuxKeysHelp = PlatformKeyNames.ShortcutsWindowKeysHelp(ShortcutPlatform.Linux);
            string linuxCardHint = PlatformKeyNames.ShortcutsCardHint(ShortcutPlatform.Linux);
            string linuxTagMerge = Texts.T("tags.merge.selectHint", PlatformKeyNames.Primary(ShortcutPlatform.Linux));
            string linuxAdmission = PlatformKeyNames.AdmissionDetailsOpen("1 added", ShortcutPlatform.Linux);
            string linuxMediaHowTo = PlatformKeyNames.MediaSelectionHowTo(ShortcutPlatform.Linux);
            string linuxArchiveHelp = PlatformKeyNames.ArchiveMediaSelectionHelp(ShortcutPlatform.Linux);
            string linuxFooterHelp = PlatformKeyNames.FooterShortcutsHelp(ShortcutPlatform.Linux);
            string linuxBooru = ShortcutIssueCatalog.Render(linuxBooruIssue);

            string[] linuxAll = [linuxKeysHelp, linuxCardHint, linuxTagMerge, linuxAdmission, linuxMediaHowTo, linuxArchiveHelp, linuxFooterHelp, linuxBooru];
            foreach (string formatted in linuxAll)
            {
                Assert.False(string.IsNullOrWhiteSpace(formatted), code);
                Assert.DoesNotContain("Ctrl/Cmd", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("Strg/Cmd", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("⌘", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("⌥", formatted, StringComparison.Ordinal);
            }
            Assert.Contains("F1", linuxKeysHelp, StringComparison.Ordinal);
            Assert.Contains("F1", linuxCardHint, StringComparison.Ordinal);
            Assert.Contains("F6", linuxAdmission, StringComparison.Ordinal);

            if (code == "de")
            {
                Assert.Contains("Entf", linuxKeysHelp, StringComparison.Ordinal);
                Assert.Contains("Rücktaste", linuxKeysHelp, StringComparison.Ordinal);
                foreach (string strgText in new[] { linuxTagMerge, linuxMediaHowTo, linuxArchiveHelp, linuxFooterHelp, linuxBooru })
                    Assert.Contains("Strg", strgText, StringComparison.Ordinal);
            }
            else if (code == "en")
            {
                Assert.Contains("Delete", linuxKeysHelp, StringComparison.Ordinal);
                Assert.Contains("Backspace", linuxKeysHelp, StringComparison.Ordinal);
                foreach (string ctrlText in new[] { linuxTagMerge, linuxMediaHowTo, linuxArchiveHelp, linuxFooterHelp, linuxBooru })
                    Assert.Contains("Ctrl", ctrlText, StringComparison.Ordinal);
            }
        }
    }
}
