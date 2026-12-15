using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using Serilog;

namespace MeowChan
{
    // PR1 (profiles): the profile folder row of "Storage and limits". The folder is shown, never edited here: another
    // profile opens in a window of its own (⋯ › Profile), so this window's profile never changes underneath it.
    public partial class SettingsEditor
    {
        private Expander? _profileBackups;
        private Button _profileBackupRequest = null!;
        private TextBlock _profileBackupMediaHint = null!;
        private ComboBox _profileBackupRetention = null!;
        private TextBlock _profileBackupRetentionLabel = null!;
        private TextBlock _profileBackupRetentionHint = null!;
        private TextBlock _profileBackupMessage = null!;
        private StackPanel _profileBackupList = null!;
        private ProfileSnapshotStatus? _profileBackupStatus;
        private bool _profileBackupBusy;
        private string? _profileBackupError;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (_profileBackups is null && TopLevel.GetTopLevel(this) is MainWindow { TemporaryFolderSession: false } window)
                AttachProfileBackups(window.SessionHost);
        }

        private void AttachProfileBackups(DesktopSessionHost host)
        {
            _profileBackupRequest = new Button { HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetAutomationId(_profileBackupRequest, "ProfileBackupRequest");
            _profileBackupMediaHint = new TextBlock { Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap };
            _profileBackupRetention = new ComboBox
            {
                ItemsSource = Enumerable.Range(ProfileSnapshotRequest.MinimumRetention,
                    ProfileSnapshotRequest.MaximumRetention - ProfileSnapshotRequest.MinimumRetention + 1).ToArray(),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            AutomationProperties.SetAutomationId(_profileBackupRetention, "ProfileBackupRetention");
            _profileBackupRetentionLabel = new TextBlock { Classes = { "workspace-field-label" }, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetLabeledBy(_profileBackupRetention, _profileBackupRetentionLabel);
            _profileBackupRetentionHint = new TextBlock { Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap };
            _profileBackupMessage = new TextBlock { Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetAutomationId(_profileBackupMessage, "ProfileBackupStatus");
            AutomationProperties.SetLiveSetting(_profileBackupMessage, AutomationLiveSetting.Polite);
            _profileBackupList = new StackPanel { Spacing = 8 };

            _profileBackups = new Expander
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children = { _profileBackupRequest, _profileBackupMediaHint, _profileBackupRetentionLabel, _profileBackupRetention,
                        _profileBackupRetentionHint, _profileBackupMessage, _profileBackupList }
                }
            };
            AutomationProperties.SetAutomationId(_profileBackups, "ProfileBackups");
            _profileBackups.Expanded += async (_, _) => await UpdateProfileBackupsAsync(host);
            _profileBackupRequest.Click += async (_, _) => await UpdateProfileBackupsAsync(host, host.ScheduleProfileBackupAsync);
            _profileBackupRetention.SelectionChanged += async (_, _) =>
            {
                if (_profileBackupRetention.SelectedItem is int retention && retention != _profileBackupStatus?.Retention)
                    await UpdateProfileBackupsAsync(host, () => host.SetProfileBackupRetentionAsync(retention));
            };
            ProfileFolderRow.Children.Add(_profileBackups);
            RefreshProfileBackupText();
        }

        private async Task UpdateProfileBackupsAsync(DesktopSessionHost host, Func<Task>? change = null)
        {
            if (_profileBackupBusy || _isClosed) return;
            _profileBackupBusy = true;
            _profileBackupError = null;
            _profileBackupRequest.IsEnabled = false;
            _profileBackupRetention.IsEnabled = false;
            try
            {
                if (change != null) await change();
                _profileBackupStatus = await host.ReadProfileBackupsAsync();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                Log.Warning(error, "The profile backup settings could not be updated.");
                _profileBackupError = "profile.backup.settingsFailed";
            }
            finally
            {
                _profileBackupBusy = false;
                if (!_isClosed) RefreshProfileBackupText();
            }
        }

        private void RefreshProfileBackupText()
        {
            if (_profileBackups is null) return;
            _profileBackups.Header = Texts.T("profile.backup.title");
            _profileBackupRequest.Content = Texts.T(_profileBackupStatus is { Pending: true }
                ? "profile.backup.replaceRequest" : "profile.backup.request");
            _profileBackupMediaHint.Text = Texts.T("profile.backup.mediaHint");
            AutomationProperties.SetHelpText(_profileBackupRequest, _profileBackupMediaHint.Text);
            _profileBackupRetentionLabel.Text = Texts.T("profile.backup.retention");
            _profileBackupRetentionHint.Text = Texts.T("profile.backup.retentionHint", ProfileSnapshotRequest.DefaultRetention,
                ProfileSnapshotRequest.MinimumRetention, ProfileSnapshotRequest.MaximumRetention);
            AutomationProperties.SetHelpText(_profileBackupRetention, _profileBackupRetentionHint.Text);
            _profileBackupRequest.IsEnabled = !_profileBackupBusy && _profileBackupStatus is not null;
            _profileBackupRetention.IsEnabled = !_profileBackupBusy && _profileBackupStatus is not null;
            _profileBackupRetention.SelectedItem = _profileBackupStatus?.Retention;
            RefreshProfileBackupMessage();
            _profileBackupList.Children.Clear();
            if (_profileBackupStatus is not { } status) return;

            foreach (ProfileSnapshotEntry entry in status.Entries)
            {
                string date = TimestampText.Detail(entry.CreatedUtc);
                string size = FormatProfileBackupSize(entry.Bytes);
                string description = entry.BeforeUpgrade
                    ? Texts.T("profile.backup.beforeUpgrade", date, size)
                    : date + " · " + size;
                Button open = new() { Content = Texts.T("settings.profileFolderOpen"), Classes = { "settings-action-text" } };
                CommandBindings.ShowIconBeforeText(open, CommandCatalog.Get("profile.open-folder").Icon, wrapLabel: true);
                AutomationProperties.SetAutomationId(open, "ProfileBackupOpen-" + Path.GetFileName(entry.Path));
                AutomationProperties.SetHelpText(open, description);
                open.Click += async (_, _) => await OpenProfileBackupAsync(entry.Path);
                Grid row = new() { ColumnDefinitions = new("*,*"), ColumnSpacing = 8 };
                row.ColumnDefinitions[1].MaxWidth = 340;
                Grid actions;
                if (entry.BeforeUpgrade && TopLevel.GetTopLevel(this) is MainWindow main)
                {
                    Button restore = new() { Content = ProfileUpgradeCatalog.ReturnShort, Classes = { "settings-action-text" } };
                    CommandBindings.ShowIconBeforeText(restore, CommandCatalog.Get("plugins.rollback").Icon, wrapLabel: true);
                    AutomationProperties.SetAutomationId(restore, "ProfileBackupRestore-" + Path.GetFileName(entry.Path));
                    restore.Click += async (_, _) =>
                    {
                        restore.IsEnabled = false;
                        try { await App.OfferProfileReturnAsync(main, entry.Path); }
                        finally { restore.IsEnabled = true; }
                    };
                    actions = SettingsRowFactory.Actions(open, restore);
                }
                else actions = SettingsRowFactory.Actions(open);
                actions.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(actions, 1);
                row.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(actions);
                _profileBackupList.Children.Add(row);
            }
        }

        private static string FormatProfileBackupSize(long bytes)
        {
            const double mebibyte = 1 << 20;
            const double gibibyte = 1 << 30;
            return bytes >= gibibyte
                ? (bytes / gibibyte).ToString("0.##", Texts.Culture) + " GiB"
                : (bytes / mebibyte).ToString("0.######", Texts.Culture) + " MiB";
        }

        private void RefreshProfileBackupMessage()
        {
            string? key = _profileBackupError ?? (_profileBackupStatus switch
            {
                { Pending: true } => "profile.backup.pending",
                { Entries.Count: 0 } => "profile.backup.empty",
                _ => null
            });
            _profileBackupMessage.Text = key is null ? null : Texts.T(key);
            _profileBackupMessage.IsVisible = key is not null;
            _profileBackupMessage.Classes.Set("workspace-error", _profileBackupError != null);
        }

        private async Task OpenProfileBackupAsync(string folder)
        {
            _profileBackupError = null;
            try { await ExternalLauncher.OpenAsync(folder); }
            catch (Exception error)
            {
                Log.Warning(error, "The profile backup folder could not be opened.");
                _profileBackupError = "location.openFailed";
            }
            if (!_isClosed) RefreshProfileBackupMessage();
        }

        private async void OnOpenProfileFolderClick(object? sender, RoutedEventArgs e)
        {
            TextBlock? error = this.FindControl<TextBlock>("ProfileFolderOpenError");
            if (error != null) { error.Text = string.Empty; error.IsVisible = false; }
            string folder = ProfileFolderPath;
            if (string.IsNullOrWhiteSpace(folder)) return;
            try { await MeowChan.Desktop.ExternalLauncher.OpenAsync(folder); }
            catch (Exception exception)
            {
                // The exception text may name the path: it goes to the log, the row shows a sentence.
                Log.Warning(exception, "The profile folder could not be opened.");
                if (error != null) { error.Text = Texts.T("location.openFailed"); error.IsVisible = true; }
            }
        }
    }
}
