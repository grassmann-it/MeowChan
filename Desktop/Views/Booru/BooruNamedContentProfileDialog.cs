using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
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
        ComboBox picker = new();
        ComboBox maximum = new() { ItemsSource = ratingLabels };
        ComboBox preview = new()
        {
            ItemsSource = new[] { Texts.T("booru.content.profiles.show"), Texts.T("booru.content.profiles.blur"), Texts.T("booru.content.profiles.hide") }
        };
        TextBox name = new() { MaxLength = BooruContentProfileStore.MaximumProfileNameLength };
        TextBox blacklist = new() { AcceptsReturn = true, MinHeight = 80, TextWrapping = TextWrapping.Wrap };
        SetIdentity(picker, "BooruContentProfilesPicker", "booru.content.profiles.title");
        SetIdentity(name, "BooruContentProfilesName", "booru.content.profiles.name");
        SetIdentity(maximum, "BooruContentProfilesMaximum", "booru.content.prompt");
        SetIdentity(blacklist, "BooruContentProfilesBlacklist", "booru.content.blacklist");
        SetIdentity(preview, "BooruContentProfilesPreview", "booru.content.profiles.preview");
        Button clone = new() { Content = Texts.T("booru.content.profiles.copy") };
        Button remove = new() { Content = Texts.T("action.remove") };
        Button yes = new() { Content = Texts.T("action.remove") };
        Button keep = new() { Content = Texts.T("booru.ui.cancel") };
        Button cancel = new() { Content = Texts.T("booru.ui.cancel"), IsCancel = true };
        Button confirm = new() { Content = Texts.T("booru.content.profiles.save"), Classes = { "primary" } };
        AutomationProperties.SetAutomationId(clone, "BooruContentProfilesDuplicate");
        AutomationProperties.SetAutomationId(remove, "BooruContentProfilesRemove");
        AutomationProperties.SetAutomationId(yes, "BooruContentProfilesConfirmRemove");
        AutomationProperties.SetAutomationId(confirm, "BooruContentProfilesSave");
        TextBlock removeQuestion = new() { TextWrapping = TextWrapping.Wrap };
        StackPanel removePrompt = new()
        {
            Spacing = 4, IsVisible = false,
            Children = { removeQuestion, new WrapPanel { ItemSpacing = 8, Children = { yes, keep } } }
        };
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
            Margin = new Thickness(16, 0, 16, 16), Spacing = 8,
            Children =
            {
                picker, Label("booru.content.profiles.name"), name, Label("booru.content.prompt"), maximum,
                Label("booru.content.blacklist"), blacklist, Label("booru.content.profiles.preview"), preview,
                new WrapPanel { ItemSpacing = 8, Children = { clone, remove } }, removePrompt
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
        DialogWindow.Frame(this, DialogFrame.Build(Label("booru.content.profiles.title"), body,
            DialogFooter.Build(confirm, [cancel]), DialogFrame.ErrorStrip(status)), modal: true);
    }

    private static TextBlock Label(string key) => new() { Text = Texts.T(key), TextWrapping = TextWrapping.Wrap };

    private static void SetIdentity(Control control, string id, string label)
    {
        AutomationProperties.SetAutomationId(control, id);
        AutomationProperties.SetName(control, Texts.T(label));
    }
}
