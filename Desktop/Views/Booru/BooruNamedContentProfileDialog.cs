using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruNamedContentProfileDialog : Window
{
    internal sealed record Choice(Guid Id, string Label)
    {
        public override string ToString() => Label;
    }

    internal static string DisplayName(BooruNamedContentProfile profile) =>
        profile.Name ?? Texts.T("booru.content.profiles.default");

    internal static bool IsGlobalRule(BooruContentRuleLocation rule) =>
        rule.SourceId is null && rule.InstanceId is null;

    internal static (int Start, int Length)? LineSpan(string? text, int lineNumber)
    {
        if (string.IsNullOrEmpty(text) || lineNumber < 1)
            return null;

        int currentLine = 1;
        int index = 0;
        while (index < text.Length)
        {
            int start = index;
            while (index < text.Length && text[index] is not '\r' and not '\n')
                index++;
            if (currentLine == lineNumber)
                return (start, index - start);
            if (index < text.Length)
            {
                if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                    index += 2;
                else
                    index++;
            }
            currentLine++;
        }
        return null;
    }

    internal BooruNamedContentProfileDialog(BooruContentProfileSnapshot snapshot, Func<BooruContentProfilesEdit, Task> save)
    {
        Title = Texts.T("booru.content.profiles.title");
        DialogWindow.Configure(this, DialogSize.M, modal: true, heightToContent: true);
        List<BooruNamedContentProfile> profiles = snapshot.Profiles.ToList();
        Guid editing = snapshot.ActiveProfileId;
        bool restoring = false, busy = false;
        BooruPostClaimRating[] ratings =
            [BooruPostClaimRating.General, BooruPostClaimRating.Sensitive, BooruPostClaimRating.Questionable, BooruPostClaimRating.Explicit];
        string[] ratingLabels =
            [Texts.T("booru.content.general"), Texts.T("booru.content.sensitive"), Texts.T("booru.content.questionable"), Texts.T("booru.content.explicit")];
        ComboBox picker = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        ComboBox maximum = new() { ItemsSource = ratingLabels, HorizontalAlignment = HorizontalAlignment.Stretch };
        ComboBox preview = new()
        {
            ItemsSource = new[] { Texts.T("booru.content.profiles.show"), Texts.T("booru.content.profiles.blur"), Texts.T("booru.content.profiles.hide") },
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        TextBox name = new() { MaxLength = BooruContentProfileStore.MaximumProfileNameLength };
        TextBox blacklist = new() { AcceptsReturn = true, MinHeight = 80, TextWrapping = TextWrapping.Wrap };
        SetIdentity(picker, "BooruContentProfilesPicker", "booru.content.profiles.title");
        SetIdentity(name, "BooruContentProfilesName", "booru.content.profiles.name");
        SetIdentity(maximum, "BooruContentProfilesMaximum", "booru.content.prompt");
        SetIdentity(blacklist, "BooruContentProfilesBlacklist", "booru.content.blacklist");
        SetIdentity(preview, "BooruContentProfilesPreview", "booru.content.profiles.preview");
        TextBlock nameLabel = Label("booru.content.profiles.name", name);
        TextBlock maximumLabel = Label("booru.content.prompt", maximum);
        TextBlock blacklistLabel = Label("booru.content.blacklist", blacklist);
        TextBlock previewLabel = Label("booru.content.profiles.preview", preview);
        Button clone = new() { Content = Texts.T("booru.content.profiles.copy") };
        IconButtons.WithText(clone, "copy");
        Button remove = new() { Content = Texts.T("action.remove") };
        IconButtons.WithText(remove, "minus");
        remove.Classes.Add("danger");
        Button yes = new() { Content = Texts.T("action.remove") };
        yes.Classes.Add("danger");
        Button keep = new() { Content = Texts.T("booru.ui.cancel") };
        // Escape is the dialog policy; IsCancel would close the window behind its back.
        Button cancel = new() { Content = Texts.T("booru.ui.cancel") };
        cancel.Classes.Add("subtle");
        Button confirm = new() { Content = Texts.T("booru.content.profiles.save"), Classes = { "primary" } };
        AutomationProperties.SetAutomationId(clone, "BooruContentProfilesDuplicate");
        AutomationProperties.SetAutomationId(remove, "BooruContentProfilesRemove");
        AutomationProperties.SetAutomationId(yes, "BooruContentProfilesConfirmRemove");
        AutomationProperties.SetAutomationId(confirm, "BooruContentProfilesSave");
        TextBlock removeQuestion = new() { TextWrapping = TextWrapping.Wrap };
        // The inline warning uses the platform's order for its actions.
        WrapPanel removeActions = new() { ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space8 };
        foreach (Control control in DialogFooter.Order(yes, [keep])) removeActions.Children.Add(control);
        Border removePrompt = DialogSections.WarningCard(new StackPanel
        {
            Spacing = WorkspaceMetrics.Space8,
            Children = { removeQuestion, removeActions }
        });
        removePrompt.IsVisible = false;
        TextBlock status = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false, Classes = { "workspace-error" } };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Assertive);

        void SetStatus(string? text) { status.Text = text; status.IsVisible = text is not null; }
        void CaptureDraft()
        {
            int index = profiles.FindIndex(profile => profile.Id == editing);
            BooruNamedContentProfile current = profiles[index];
            string value = (name.Text ?? "").Trim();
            profiles[index] = current with
            {
                Name = value.Length == 0 && current.Id == BooruContentProfileStore.DefaultProfileId ? null : value,
                Settings = current.Settings with
                {
                    MaximumRating = ratings[maximum.SelectedIndex],
                    GlobalBlacklist = blacklist.Text ?? "",
                    SensitivePreviewTreatment = (BooruPreviewTreatment)preview.SelectedIndex
                }
            };
        }

        void ShowDraft()
        {
            restoring = true;
            try
            {
                BooruNamedContentProfile current = profiles.Single(profile => profile.Id == editing);
                Choice[] choices = profiles.Select(profile => new Choice(profile.Id,
                    string.IsNullOrEmpty(profile.Name) && profile.Id != BooruContentProfileStore.DefaultProfileId
                        ? Texts.T("booru.content.profiles.name") : DisplayName(profile))).ToArray();
                picker.ItemsSource = choices;
                picker.SelectedItem = choices.Single(choice => choice.Id == editing);
                name.Watermark = editing == BooruContentProfileStore.DefaultProfileId ? DisplayName(current with { Name = null }) : null;
                name.Text = current.Name;
                maximum.SelectedIndex = Array.IndexOf(ratings, current.Settings.MaximumRating ?? BooruPostClaimRating.Sensitive);
                preview.SelectedIndex = (int)current.Settings.SensitivePreviewTreatment;
                blacklist.Text = current.Settings.GlobalBlacklist;
                clone.IsEnabled = profiles.Count < BooruContentProfileStore.MaximumProfiles;
                remove.IsEnabled = profiles.Count > 1;
                removePrompt.IsVisible = false;
                confirm.IsEnabled = true;
            }
            finally { restoring = false; }
        }

        picker.SelectionChanged += (_, _) =>
        {
            if (restoring || busy || picker.SelectedItem is not Choice target || target.Id == editing) return;
            CaptureDraft();
            editing = target.Id;
            SetStatus(null);
            ShowDraft();
        };
        clone.Click += (_, _) =>
        {
            CaptureDraft();
            BooruNamedContentProfile original = profiles.Single(profile => profile.Id == editing);
            editing = Guid.NewGuid();
            profiles.Add(original with { Id = editing, Name = "" });
            SetStatus(null);
            ShowDraft();
            name.Focus();
        };
        remove.Click += (_, _) =>
        {
            CaptureDraft();
            removeQuestion.Text = Texts.T("booru.content.profiles.removeAsk", picker.SelectedItem?.ToString() ?? "");
            removePrompt.IsVisible = true;
            confirm.IsEnabled = false;
            keep.Focus();
        };
        keep.Click += (_, _) => { removePrompt.IsVisible = false; confirm.IsEnabled = true; remove.Focus(); };
        yes.Click += (_, _) =>
        {
            profiles.RemoveAll(profile => profile.Id == editing);
            editing = profiles.FirstOrDefault(profile => profile.Id == snapshot.ActiveProfileId)?.Id ?? profiles[0].Id;
            SetStatus(null);
            ShowDraft();
            picker.Focus();
        };
        StackPanel body = new()
        {
            Classes = { "workspace-dialog-content" },
            Children =
            {
                picker,
                new StackPanel { Classes = { "workspace-field" }, Children = { nameLabel, name } },
                new StackPanel { Classes = { "workspace-field" }, Children = { maximumLabel, maximum } },
                new StackPanel { Classes = { "workspace-field" }, Children = { blacklistLabel, blacklist } },
                new StackPanel { Classes = { "workspace-field" }, Children = { previewLabel, preview } },
                new WrapPanel
                {
                    ItemSpacing = WorkspaceMetrics.Space8,
                    LineSpacing = WorkspaceMetrics.Space4,
                    Children = { clone, remove }
                },
                removePrompt
            }
        };
        confirm.Click += async (_, _) =>
        {
            if (busy || removePrompt.IsVisible) return;
            CaptureDraft();
            HashSet<string> displayedNames = new(StringComparer.OrdinalIgnoreCase);
            BooruNamedContentProfile? invalidName = profiles.FirstOrDefault(profile =>
                !BooruContentProfileStore.IsValidName(DisplayName(profile)) || !displayedNames.Add(DisplayName(profile).Normalize()));
            if (invalidName is not null)
            {
                editing = invalidName.Id;
                ShowDraft();
                name.Focus();
                SetStatus(Texts.T("booru.content.profiles.invalidName"));
                return;
            }
            busy = true;
            body.IsEnabled = confirm.IsEnabled = cancel.IsEnabled = false;
            bool saved = false;
            int? invalidGlobalLine = null;
            try { await save(new(snapshot, editing, profiles.ToArray())); saved = true; }
            catch (BooruContentRuleException error)
            {
                if (error.ProfileId is { } id && editing != id && profiles.Any(profile => profile.Id == id))
                {
                    editing = id;
                    ShowDraft();
                }
                if (IsGlobalRule(error.Rule) && (error.ProfileId is null || error.ProfileId == editing))
                    invalidGlobalLine = error.Rule.Line;
                SetStatus(Texts.T("booru.content.invalidRule", error.Rule.Line));
            }
            catch (BooruContentRevisionException) { SetStatus(Texts.T("booru.content.profiles.changed")); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Serilog.Log.Warning(error, "Could not save the Booru content profiles");
                SetStatus(Texts.T("booru.content.saveError"));
            }
            finally { busy = false; body.IsEnabled = confirm.IsEnabled = cancel.IsEnabled = true; }
            if (saved) Close(true);
            else if (invalidGlobalLine is { } line)
            {
                blacklist.Focus();
                if (LineSpan(blacklist.Text, line) is { } span)
                {
                    blacklist.CaretIndex = span.Start + span.Length;
                    blacklist.SelectionStart = span.Start;
                    blacklist.SelectionEnd = span.Start + span.Length;
                }
            }
        };
        cancel.Click += (_, _) => Close(false);
        Closing += (_, args) => args.Cancel = busy;
        DialogEscape.Attach(this, isBusy: () => busy, close: () => Close(false));
        Opened += (_, _) => picker.Focus();
        ShowDraft();
        List<Action> textUpdates = new()
        {
            () =>
            {
                Title = Texts.T("booru.content.profiles.title");
                nameLabel.Text = Texts.T("booru.content.profiles.name");
                maximumLabel.Text = Texts.T("booru.content.prompt");
                blacklistLabel.Text = Texts.T("booru.content.blacklist");
                previewLabel.Text = Texts.T("booru.content.profiles.preview");
                clone.Content = Texts.T("booru.content.profiles.copy");
                remove.Content = Texts.T("action.remove");
                yes.Content = Texts.T("action.remove");
                keep.Content = Texts.T("booru.ui.cancel");
                cancel.Content = Texts.T("booru.ui.cancel");
                confirm.Content = Texts.T("booru.content.profiles.save");
                int maximumIndex = maximum.SelectedIndex, previewIndex = preview.SelectedIndex;
                ratingLabels = [Texts.T("booru.content.general"), Texts.T("booru.content.sensitive"),
                    Texts.T("booru.content.questionable"), Texts.T("booru.content.explicit")];
                maximum.ItemsSource = ratingLabels;
                maximum.SelectedIndex = maximumIndex;
                preview.ItemsSource = new[] { Texts.T("booru.content.profiles.show"), Texts.T("booru.content.profiles.blur"), Texts.T("booru.content.profiles.hide") };
                preview.SelectedIndex = previewIndex;
                if (removePrompt.IsVisible) removeQuestion.Text = Texts.T("booru.content.profiles.removeAsk", picker.SelectedItem?.ToString() ?? "");
                RefreshPickerChoices();
            }
        };
        _textUpdates.AddRange(textUpdates);
        // E1: the window title stands in the title bar only, so the frame gets no header of its own.
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(body),
            DialogFooter.Build(confirm, [cancel]), DialogFrame.ErrorStrip(status)), modal: true);
        Texts.Changed += OnLanguageChanged;
        Closed += (_, _) => Texts.Changed -= OnLanguageChanged;

        void RefreshPickerChoices()
        {
            BooruNamedContentProfile current = profiles.Single(profile => profile.Id == editing);
            Choice[] choices = profiles.Select(profile => new Choice(profile.Id,
                string.IsNullOrEmpty(profile.Name) && profile.Id != BooruContentProfileStore.DefaultProfileId
                    ? Texts.T("booru.content.profiles.name") : DisplayName(profile))).ToArray();
            picker.ItemsSource = choices;
            picker.SelectedItem = choices.Single(choice => choice.Id == editing);
            name.Watermark = editing == BooruContentProfileStore.DefaultProfileId ? DisplayName(current with { Name = null }) : null;
        }
    }

    private readonly List<Action> _textUpdates = new();

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!IsVisible) return;
        foreach (Action update in _textUpdates) update();
    });

    private static TextBlock Label(string key, Control input)
    {
        TextBlock label = new() { Text = Texts.T(key), TextWrapping = TextWrapping.Wrap };
        label.Classes.Add("workspace-field-label");
        AutomationProperties.SetLabeledBy(input, label);
        return label;
    }

    private static void SetIdentity(Control control, string id, string label)
    {
        AutomationProperties.SetAutomationId(control, id);
        AutomationProperties.SetName(control, Texts.T(label));
    }
}
