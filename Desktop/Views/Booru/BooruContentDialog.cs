using System;
using System.Collections.Generic;
using System.Threading.Tasks;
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

internal sealed class BooruContentDialog : Window
{
    private bool _busy;

    /// <summary>Edits the shown document. <paramref name="save"/> receives only the changed fields; the store merges them.</summary>
    internal BooruContentDialog(BooruContentProfileSnapshot snapshot, Func<BooruContentEdit, Task> save,
        Func<Window, Task<bool>>? manageProfiles = null)
    {
        Title = Texts.T("booru.content.title");
        DialogWindow.Configure(this, DialogSize.M, modal: true, heightToContent: true);
        bool readOnly = snapshot.State is BooruContentProfileState.Unreadable or BooruContentProfileState.Unsupported;
        TextBlock? header = readOnly
            ? DialogSections.Subtitle(Texts.T("booru.content.readError", BooruContentProfileStore.FileName))
            : null;
        BooruPostClaimRating[] ratings =
            [BooruPostClaimRating.General, BooruPostClaimRating.Sensitive, BooruPostClaimRating.Questionable, BooruPostClaimRating.Explicit];
        string[] ratingLabels = [Texts.T("booru.content.general"), Texts.T("booru.content.sensitive"),
            Texts.T("booru.content.questionable"), Texts.T("booru.content.explicit")];
        int MaximumIndex(BooruContentProfileSnapshot rules) =>
            Array.IndexOf(ratings, rules.Settings.MaximumRating ?? BooruPostClaimRating.Sensitive);
        ComboBox maximum = new()
        {
            ItemsSource = ratingLabels,
            SelectedIndex = MaximumIndex(snapshot),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetAutomationId(maximum, "BooruContentMaximum");
        TextBlock maximumLabel = FieldLabel("booru.content.prompt", maximum);
        TextBox blacklist = new()
        {
            Text = snapshot.Settings.GlobalBlacklist,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 80
        };
        AutomationProperties.SetAutomationId(blacklist, "BooruContentBlacklist");
        TextBlock blacklistLabel = FieldLabel("booru.content.blacklist", blacklist);
        // Escape is the dialog policy; IsCancel would close the window behind its back.
        Button cancel = new() { Content = Texts.T("booru.ui.cancel") };
        // No IsDefault: Enter in the multi-line blacklist or on the pre-selected rating must not confirm unnoticed.
        Button confirm = new() { Content = Texts.T("booru.content.save") };
        confirm.Classes.Add("primary");
        AutomationProperties.SetAutomationId(cancel, "BooruContentCancel");
        AutomationProperties.SetAutomationId(confirm, "BooruContentConfirm");
        TextBlock status = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        status.Classes.Add("workspace-error");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Assertive);
        void SetStatus(string text) { status.Text = text; status.IsVisible = !string.IsNullOrEmpty(text); }
        if (readOnly)
        {
            maximum.IsEnabled = blacklist.IsEnabled = false;
            confirm.IsVisible = false;
            cancel.Classes.Add("primary");
        }
        else cancel.Classes.Add("subtle");
        cancel.Click += (_, _) => Close(false);
        confirm.Click += async (_, _) =>
        {
            if (readOnly || _busy || maximum.SelectedIndex < 0) return;
            _busy = true;
            maximum.IsEnabled = blacklist.IsEnabled = confirm.IsEnabled = cancel.IsEnabled = false;
            bool saved = false;
            try
            {
                BooruPostClaimRating rating = ratings[maximum.SelectedIndex];
                string text = blacklist.Text ?? "";
                // A first choice always writes the rating; every untouched field keeps the value of the document at save time.
                await save(new BooruContentEdit(snapshot,
                    rating == snapshot.Settings.MaximumRating ? null : rating,
                    string.Equals(text, snapshot.Settings.GlobalBlacklist, StringComparison.Ordinal) ? null : text));
                saved = true;
            }
            catch (BooruContentRuleException error)
            {
                SetStatus(Texts.T("booru.content.invalidRule", error.Rule.Line));
            }
            catch (BooruContentRevisionException error) when (error.Current.State is BooruContentProfileState.Unreadable or BooruContentProfileState.Unsupported)
            {
                SetStatus(Texts.T("booru.content.readError", BooruContentProfileStore.FileName));
            }
            catch (BooruContentRevisionException error)
            {
                // Keep local edits and refresh the untouched inputs before retrying against the current revision.
                if (maximum.SelectedIndex == MaximumIndex(snapshot))
                    maximum.SelectedIndex = MaximumIndex(error.Current);
                if (string.Equals(blacklist.Text ?? "", snapshot.Settings.GlobalBlacklist, StringComparison.Ordinal))
                    blacklist.Text = error.Current.Settings.GlobalBlacklist;
                snapshot = error.Current;
                SetStatus(snapshot.State == BooruContentProfileState.Ready
                    ? Texts.T("booru.content.conflict", ratingLabels[MaximumIndex(snapshot)], snapshot.Settings.GlobalBlacklist)
                    : Texts.T("booru.content.saveError"));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Serilog.Log.Warning(error, "Could not save the Booru content rules");
                SetStatus(Texts.T("booru.content.saveError"));
            }
            finally
            {
                _busy = false;
                maximum.IsEnabled = blacklist.IsEnabled = confirm.IsEnabled = cancel.IsEnabled = true;
            }
            if (saved) Close(true);
        };
        Closing += (_, e) => e.Cancel = _busy;
        DialogEscape.Attach(this, isBusy: () => _busy, close: () => Close(false));
        Opened += (_, _) => { if (readOnly) cancel.Focus(); else maximum.Focus(); };
        StackPanel body = new()
        {
            Classes = { "workspace-dialog-content" },
            Children =
            {
                new StackPanel { Classes = { "workspace-field" }, Children = { maximumLabel, maximum } },
                new StackPanel { Classes = { "workspace-field" }, Children = { blacklistLabel, blacklist } }
            }
        };
        Border bodyHost = DialogFrame.Body(body);
        bodyHost.IsVisible = !readOnly;
        List<Action> textUpdates = new()
        {
            () =>
            {
                Title = Texts.T("booru.content.title");
                if (header is not null)
                    header.Text = Texts.T("booru.content.readError", BooruContentProfileStore.FileName);
                maximumLabel.Text = Texts.T("booru.content.prompt");
                blacklistLabel.Text = Texts.T("booru.content.blacklist");
                cancel.Content = Texts.T("booru.ui.cancel");
                confirm.Content = Texts.T("booru.content.save");
                int index = maximum.SelectedIndex;
                ratingLabels = [Texts.T("booru.content.general"), Texts.T("booru.content.sensitive"),
                    Texts.T("booru.content.questionable"), Texts.T("booru.content.explicit")];
                maximum.ItemsSource = ratingLabels;
                maximum.SelectedIndex = index;
            }
        };
        _textUpdates.AddRange(textUpdates);
        Button? profiles = null;
        if (snapshot.State == BooruContentProfileState.Ready && manageProfiles is not null)
        {
            Button manage = new() { Content = Texts.T("booru.content.profiles.title") };
            profiles = manage;
            AutomationProperties.SetAutomationId(manage, "BooruContentProfilesManage");
            void RefreshProfileButton()
            {
                manage.IsEnabled = !_busy && maximum.SelectedIndex == MaximumIndex(snapshot)
                    && string.Equals(blacklist.Text ?? "", snapshot.Settings.GlobalBlacklist, StringComparison.Ordinal);
                ToolTip.SetTip(manage, manage.IsEnabled ? null : Texts.T("booru.content.profiles.editHint"));
            }
            maximum.SelectionChanged += (_, _) => RefreshProfileButton();
            blacklist.TextChanged += (_, _) => RefreshProfileButton();
            ToolTip.SetShowOnDisabled(manage, true);
            RefreshProfileButton();
            manage.Click += (_, _) => OpenActions.Start(async () =>
            {
                if (!manage.IsEnabled) return;
                bool selected;
                _busy = true;
                RefreshProfileButton();
                try { selected = await manageProfiles(this); }
                finally { _busy = false; RefreshProfileButton(); }
                if (selected && IsVisible) Close(true);
            }, "booru.content.profiles.manage");
            _textUpdates.Add(() => manage.Content = Texts.T("booru.content.profiles.title"));
        }
        // Managing the profiles is a leading action; only Cancel and the primary action stand on the right.
        DialogWindow.Frame(this, DialogFrame.Build(header,
            bodyHost, DialogFooter.Build(confirm, new Control[] { cancel }, leading: profiles == null ? null : new Control[] { profiles }),
            DialogFrame.ErrorStrip(status)), modal: true);
        Texts.Changed += OnLanguageChanged;
        Closed += (_, _) => Texts.Changed -= OnLanguageChanged;
    }

    private readonly List<Action> _textUpdates = new();

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!IsVisible) return;
        foreach (Action update in _textUpdates) update();
    });

    private static TextBlock FieldLabel(string key, Control input)
    {
        TextBlock label = new() { Text = Texts.T(key), TextWrapping = TextWrapping.Wrap };
        label.Classes.Add("workspace-field-label");
        AutomationProperties.SetLabeledBy(input, label);
        return label;
    }
}
