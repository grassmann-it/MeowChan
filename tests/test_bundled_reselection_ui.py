"""Source-contract checks only; not a substitute for native modal interaction QA.

Run: python3 -m unittest discover -s tests -p test_bundled_reselection_ui.py -v
"""
import json
import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
UI = (ROOT / "Desktop/Views/Plugins/PluginsPage.Migration.cs").read_text()
CATALOG = (ROOT / "Desktop/Localization/BuiltInCatalog.cs").read_text()
PLUGIN_CATALOG = (ROOT / "Desktop/Localization/PluginCatalog.cs").read_text()
APPROVAL = (ROOT / "Desktop/Views/Plugins/PluginMultiApproval.cs").read_text()
PAGE = (ROOT / "Desktop/Views/Plugins/PluginsPage.axaml.cs").read_text()
ESCAPE = (ROOT / "Desktop/Controls/DialogEscape.cs").read_text()
NEW_START = UI.index("foreach (BundledCandidateReselection row in reselectionOffers")
NEW = UI[NEW_START:UI.index("\n                }\n", NEW_START)]


def squash(text):
    """Collapse whitespace so wrapped C# conditions compare like their one-line form."""
    return re.sub(r"\s+", " ", text)


NEW_FLAT = squash(NEW)
UI_FLAT = squash(UI)
REASONS = (
    "pinned", "unproven-configuration", "pending-choice", "ambiguous",
    "no-proven-target", "configuration-incompatible", "inherited-grants",
    "source-owner-conflict", "source-identity-changed", "proven-history",
    "selection-available", "unknown",
)


class BundledReselectionUiContractTests(unittest.TestCase):
    def test_untouched_exact_configuration_is_fully_reviewable(self):
        self.assertIn('Text = row.ConfigurationJson ??', NEW)
        self.assertIn('IsReadOnly = true, AcceptsReturn = true', NEW)
        for forbidden in ('JsonSerializer', 'Substring', '.Trim(', 'MaxLength', 'PasswordChar'):
            self.assertNotIn(forbidden, NEW)
        for field in ('OldCandidateId', 'NewCandidateId', 'SlotId', 'OldPath',
                      'NewPath', 'OldExecutionRevision', 'NewExecutionRevision'):
            self.assertIn('row.' + field, NEW)

    def test_explicit_unchecked_acknowledgement_gates_single_confirmation(self):
        self.assertIn('if (row.CanConfirm) { bool offered = coherent && approval.MayOffer(row.PluginId);', NEW_FLAT)
        self.assertIn('IsChecked = false, IsEnabled = offered', NEW_FLAT)
        # The wrapping TextBlock is presentation only; the button still has an accessible name and starts disabled.
        self.assertIn('Content = RepairText(Texts.T("plugins.reselection.confirm")), IsEnabled = false', NEW_FLAT)
        self.assertIn('AutomationProperties.SetName(confirm, Texts.T("plugins.reselection.confirmNamed", row.PluginId))', NEW_FLAT)
        self.assertIn('selection.IsEnabled = confirm.IsEnabled = offered && acknowledgement.IsChecked == true;', NEW_FLAT)
        self.assertIn('confirm.Click += async (_, _) => { if (offered && acknowledgement.IsChecked == true) '
                      'await SaveAsync(new[] { choice }); }', NEW_FLAT)

    def test_batch_confirmation_requires_current_acknowledgement_and_selection(self):
        self.assertIn('selection.IsEnabled = false; '
                      'RegisterChoice(selection, () => acknowledgement.IsChecked == true ? choice : null);', NEW_FLAT)
        self.assertIn('acknowledgement.IsCheckedChanged += (_, _) => { '
                      'selection.IsEnabled = confirm.IsEnabled = offered && acknowledgement.IsChecked == true; '
                      'if (!selection.IsEnabled) selection.IsChecked = false; UpdateSubmit(); }', NEW_FLAT)
        self.assertIn('int count = choices.Count(item => item.Selection.IsEnabled && item.Selection.IsChecked == true);', UI_FLAT)
        self.assertIn('submit.IsEnabled = !saving && coherent && count > 0;', UI_FLAT)
        self.assertIn('submit.Click += async (_, _) => { if (saving || !coherent || !Admit()) return; '
                      'List<PluginApprovalChoice> frozen = new(); '
                      'foreach (var item in choices.Where(item => item.Selection.IsEnabled && item.Selection.IsChecked == true)) '
                      '{ if (item.Prepare() is not { } choice) return; frozen.Add(choice); } '
                      'if (frozen.Count != 0) await SaveAsync(frozen); }', UI_FLAT)

    def test_each_path_submits_its_own_frozen_row_and_revision(self):
        # The UI freezes the exact backend row together with the revision of the preview that produced it.
        self.assertIn('new PluginApprovalChoice(PluginApprovalKind.Reselection, selections.ProfileRevision, '
                      'Selection: row, AcknowledgeReselection: true)', NEW_FLAT)
        self.assertIn('new PluginApprovalChoice(PluginApprovalKind.Repair, preview.ProfileRevision, Repair: row)', UI_FLAT)
        self.assertIn('new PluginApprovalChoice(PluginApprovalKind.Reauthorization, preview.ProfileRevision, Repair: row)', UI_FLAT)
        # Mixed previews never become actionable.
        self.assertIn('coherent = preview.ProfileRevision == selections.ProfileRevision', UI_FLAT)
        # Dispatch uses the frozen row and the expected revision, and re-checks the row by value first.
        approval = squash(APPROVAL)
        self.assertIn('PluginApprovalChoice[] frozen = selected.Select(CloneChoice).ToArray();', approval)
        self.assertIn('long expected = frozen[0].Revision; '
                      'if (frozen.Any(choice => choice.Revision != expected || !MayOffer(choice.PluginId) || !Eligible(choice)) || '
                      'frozen.Select(choice => choice.PluginId).Distinct(StringComparer.Ordinal).Count() != frozen.Length) '
                      '{ IssueKey = "plugins.approval.needsReview"; return; }', approval)
        self.assertIn('PluginApprovalKind.Reselection => choice.Repair is null && choice.ChangeConfiguration is null && '
                      'choice.Selection?.CanConfirm == true && choice.AcknowledgeReselection,', approval)
        self.assertIn('same = preview.ProfileRevision == expected && matches.Length == 1 && '
                      'matches[0] == choice.Selection && matches[0].CanConfirm;', approval)
        self.assertIn('same = preview.ProfileRevision == expected && matches.Length == 1 && matches[0] == choice.Repair &&', approval)
        self.assertIn('if (!same) { _receipts[start + i] = new(choice, PluginApprovalState.NeedsReview); '
                      'IssueKey = "plugins.approval.needsReview"; return;', approval)
        self.assertLess(approval.index('if (!same)'), approval.index('var result = await (choice.Kind switch'))
        self.assertIn('store.ReauthorizeBundledRepairAsync(choice.Repair!, expected, token)', approval)
        self.assertIn('store.ConfirmBundledRepairAsync(choice.Repair!, expected, token)', approval)
        self.assertIn('store.ConfirmBundledReselectionAsync(choice.Selection!, expected, token)', approval)
        self.assertIn('if (result.Revision <= expected) { IssueKey = "plugins.approval.needsReview"; return; } '
                      'expected = result.Revision;', approval)
        self.assertNotIn('expected = preview.ProfileRevision', approval)
        self.assertIn('window.ShowDialog<object?>(owner)', UI)

    def test_cancel_focus_staleness_visibility_language_and_deactivation_guards(self):
        # Opening: owner must be visible, routing context active, language and catalog epoch unchanged across both reads.
        self.assertIn('!CommandRouter.IsRoutingContextActive(this, this) || TopLevel.GetTopLevel(this) is not Window owner', UI_FLAT)
        opening = UI_FLAT[UI_FLAT.index('BundledCandidateRepairPreview preview = await'):UI_FLAT.index('Window window =')]
        guard = ('if (!Current(generation) || !IsEffectivelyVisible || Texts.Language != language || '
                 'Interlocked.Read(ref _migrationCatalogEpoch) != catalogEpoch) return false;')
        self.assertRegex(opening, re.escape('PreviewBundledRepairsAsync(token); ' + guard) + r'.*' +
                         re.escape('PreviewBundledReselectionsAsync(token); ' + guard))
        # Session and admission guards used before every write.
        self.assertIn('bool SessionCurrent() => Current(generation) && ReferenceEquals(_services, services) && '
                      'ReferenceEquals(_migrationWindow, window) && IsEffectivelyVisible && '
                      'ReferenceEquals(TopLevel.GetTopLevel(this), owner) && owner.IsVisible && '
                      'Texts.Language == language && Interlocked.Read(ref _migrationCatalogEpoch) == catalogEpoch;', UI_FLAT)
        self.assertIn('bool Admit() => SessionCurrent() && !closeRequested && window.IsVisible && '
                      'ReferenceEquals(window.Owner, owner) && CommandRouter.IsRoutingContextActive(window, window);', UI_FLAT)
        # Cancel, Escape and initial focus; closing stops the approval and is held back while a save runs.
        self.assertIn('cancel.Click += (_, _) => window.Close()', UI)
        self.assertIn('DialogEscape.Attach(window);', UI)
        self.assertIn('window.Opened += (_, _) => cancel.Focus()', UI)
        self.assertIn('closeRequested = true; approval.Stop(); if (saving) { args.Cancel = true;', UI_FLAT)
        # Language change invalidates the epoch and stops the approval synchronously, then closes the dialog.
        start = PAGE.index('private void OnLanguageChanged')
        handler = PAGE[start:PAGE.index('\n    }\n', start)]
        for part in ('Interlocked.Increment(ref _migrationCatalogEpoch)', '_migrationApproval?.Stop()', 'CloseBundledRepairPreview()'):
            self.assertIn(part, handler)
        start = PAGE.index('internal void Deactivate()')
        deactivate = PAGE[start:PAGE.index('\n    }\n', start)]
        self.assertIn('CloseBundledRepairPreview();', deactivate)
        dispose = squash(PAGE[PAGE.index('protected virtual void Dispose(bool disposing)'):])
        self.assertIn('if (!disposing || _ended) return; CloseBundledRepairPreview();', dispose)
        self.assertRegex(dispose, r'_ended = true;.*Texts\.Changed -= OnLanguageChanged;')

    def test_shared_escape_closes_through_the_save_aware_closing_guard(self):
        # The helper, not a page-local KeyDown lambda, owns Escape. Plain unhandled Escape reaches Window.Close,
        # including while saving: the page's Closing guard must stop further writes and defer the actual close.
        escape = squash(ESCAPE)
        self.assertIn('if (handled || key != Key.Escape || modifiers != KeyModifiers.None) return DialogEscapeOutcome.Ignored;', escape)
        self.assertIn('return isBusy?.Invoke() == true ? DialogEscapeOutcome.Busy : DialogEscapeOutcome.Close;', escape)
        self.assertIn('isBusy = null, Action? close = null)', escape)
        self.assertIn('window.KeyDown += (_, e) =>', escape)
        self.assertIn('DialogEscapeOutcome outcome = Decide(e.Key, e.KeyModifiers, e.Handled, tryCancelLocal, isBusy);', escape)
        self.assertIn('if (outcome == DialogEscapeOutcome.Ignored) return; e.Handled = true; '
                      'if (outcome != DialogEscapeOutcome.Close) return; if (close != null) close(); else window.Close();', escape)
        self.assertIn('DialogEscape.Attach(window);', UI)  # no busy callback swallowing the stop request
        self.assertIn('window.Closing += (_, args) => { closeRequested = true; approval.Stop(); '
                      'if (saving) { args.Cancel = true; SetStatus("plugins.approval.stopping"); } };', UI_FLAT)
        save = UI_FLAT[UI_FLAT.index('async Task SaveAsync('):UI_FLAT.index('void RenderRows()')]
        self.assertIn('if (saving || !coherent || !Admit()) return;', save)
        self.assertIn('await approval.SubmitAsync(selected, Admit, token);', save)
        self.assertIn('if (!SessionCurrent() || closeRequested) return;', save)
        self.assertIn('finally { saving = false; if (closeRequested || !SessionCurrent()) window.Close();', save)

    def test_every_reason_has_both_translations_and_safe_fallback(self):
        entries = {}
        # The built-in catalog intentionally keeps each EN/DE pair on one line.
        for line in (CATALOG + '\n' + PLUGIN_CATALOG).splitlines():
            if '("plugins.reselection.' in line or '("plugins.repair.status.reselection"' in line:
                values = re.findall(r'"(?:[^"\\]|\\.)*"', line)
                key, en, de = map(json.loads, values)
                self.assertNotIn(key, entries)
                self.assertTrue(en and de)
                entries[key] = (en, de)
        for reason in REASONS:
            self.assertIn('plugins.reselection.blocked.' + reason, entries)
        self.assertIn('plugins.reselection.ready', entries)
        self.assertIn('plugins.repair.status.reselection', entries)
        self.assertIn('_ => Texts.T("plugins.reselection.blocked.unknown")', UI)
        for key in re.findall(r'Texts.T\("(plugins.reselection.[^\"]+)"', UI):
            if not key.endswith('.'):
                self.assertIn(key, entries)

    def test_new_choice_explains_policy_backup_and_has_no_other_mutation(self):
        for key in ('configuration', 'acknowledge'):
            self.assertIn('Texts.T("plugins.reselection.' + key + '")', NEW)
        self.assertIn('RepairStatusBadge(BundledRepairPresentation.Status(row), "BundledReselectionStatus:" + row.PluginId)', NEW)
        self.assertIn('content.Children.Add(RepairText(ReselectionReason(row)));', NEW)
        self.assertIn('null => Texts.T(row.CanConfirm ? "plugins.reselection.ready" : "plugins.reselection.blocked.unknown")', UI)
        self.assertRegex(UI_FLAT, r'foreach \(string key in new\[\] \{ [^}]*"plugins\.reselection\.policy", '
                         r'"plugins\.reselection\.backup"[^}]* \}\) helpText.Children.Add\(RepairText\(Texts.T\(key\)\)\);')
        self.assertIn('Content = new ScrollViewer { Content = helpText, MaxHeight = 168 }', UI_FLAT)
        self.assertIn('state.pre-v2.json', CATALOG)
        self.assertIn('enabled/disabled choice is preserved', CATALOG)
        for forbidden in ('SetEnabledAsync', 'SelectCandidateAsync', 'SetGrantAsync', 'SaveConfigurationAsync'):
            self.assertNotIn(forbidden, UI)


if __name__ == '__main__':
    unittest.main()
