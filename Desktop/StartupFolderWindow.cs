using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.FolderSources;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

internal sealed class StartupFolderWindow : Window
{
    private readonly StartupFolderSession _session;
    private readonly Func<string, bool, Task> _open;
    private readonly Func<string[], string?> _checkSource;
    private readonly Func<(string[] Protected, string[] Profiles)> _readProfiles;
    private readonly ComboBox _profiles = new() { Name = "StartupFolderProfiles", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _adopt = new() { Name = "StartupFolderAdopt", IsEnabled = false };
    private readonly Button _browse = new() { Name = "StartupFolderBrowse" };
    private readonly Button _recheck = new() { Name = "StartupFolderRecheck", IsVisible = false, IsEnabled = false };
    private readonly Button _temporary = new() { Name = "StartupFolderTemporary" };
    private readonly Button _cancel = new() { Name = "StartupFolderCancel" };
    private readonly TextBlock _error = new() { Name = "StartupFolderError" };
    private string[] _protectedFolders = Array.Empty<string>();
    private bool _busy;
    private bool _applying;
    private bool _handingOff;
    private string? _sourceProblem;

    internal StartupFolderWindow(StartupFolderSession session, Func<string, bool, Task> open)
        : this(session, open, checkSource: null, readProfiles: null) { }

    internal StartupFolderWindow(
        StartupFolderSession session,
        Func<string, bool, Task> open,
        Func<string[], string?>? checkSource = null,
        Func<(string[] Protected, string[] Profiles)>? readProfiles = null)
    {
        _session = session;
        _open = open;
        _checkSource = checkSource ?? (protectedFolders => _session.SourceProblem(protectedFolders));
        _readProfiles = readProfiles ?? ReadProfilesAtStartup;
        Name = "StartupFolderWindow";
        Title = Texts.T("profile.folderSession.title");
        ThemeLogo.Follow(this);
        DialogWindow.Configure(this, DialogSize.M, modal: false, heightToContent: true);
        // This is the process's first window and has no owner to keep it reachable.
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _adopt.Content = Texts.T("profile.folderSession.adopt");
        _adopt.Classes.Add("primary");
        _temporary.Content = Texts.T("profile.folderSession.temporary");
        string recheckText = Texts.T("profile.folderSession.recheck");
        _recheck.Content = recheckText;
        AutomationProperties.SetName(_recheck, recheckText);
        _browse.Content = Texts.T("profile.new.choose");
        _cancel.Content = Texts.T("action.cancel");
        _profiles.PlaceholderText = Texts.T("profile.switch.list");
        AutomationProperties.SetName(_browse, Texts.T("profile.new.chooseFolder"));
        TextBlock label = new() { Text = Texts.T("profile.new.folder") };
        label.Classes.Add("workspace-field-label");
        AutomationProperties.SetLabeledBy(_profiles, label);
        Grid profileRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { _profiles, _browse } };
        Grid.SetColumn(_browse, 1);
        StackPanel body = new()
        {
            Spacing = 8,
            [!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogBody"),
            Children =
            {
                label, profileRow,
                Help("profile.folderSession.adoptHint"),
                Help("profile.folderSession.temporaryHint")
            }
        };
        TextBlock source = new() { Text = session.Source, TextWrapping = TextWrapping.Wrap };
        source.Classes.Add("workspace-meta");
        // The temporary profile is a managing action of its own: it never sits between Cancel and the primary action.
        DialogWindow.Frame(this, DialogFrame.Build(source,
            body, DialogFooter.Build(_adopt, new Control[] { _cancel }, leading: [_recheck, _temporary]), DialogFrame.ErrorStrip(_error)), modal: false);
        DialogEscape.Attach(this, isBusy: () => _applying);
        Closing += (_, e) => e.Cancel = _applying && !_handingOff;
        Opened += async (_, _) =>
        {
            await RunAsync(LoadProfilesAsync);
            if (IsVisible) _cancel.Focus();
        };
        _cancel.Click += (_, _) => Close();
        _profiles.SelectionChanged += (_, _) => RefreshButtons();
        _browse.Click += async (_, _) => await RunAsync(BrowseAsync);
        _recheck.Click += async (_, _) => await RunAsync(RecheckSourceAsync);
        _adopt.Click += async (_, _) => await RunAsync(() => StartAsync((string?)_profiles.SelectedItem), openingProfile: true);
        _temporary.Click += async (_, _) => await RunAsync(() => StartAsync(profile: null));
    }

    private static TextBlock Help(string key)
    {
        TextBlock text = new() { Text = Texts.T(key), TextWrapping = TextWrapping.Wrap };
        text.Classes.Add("workspace-help");
        return text;
    }

    private async Task LoadProfilesAsync()
    {
        (_protectedFolders, string[] profiles) = await Task.Run(_readProfiles);
        if (!IsVisible) return;
        _profiles.ItemsSource = profiles;
        await RecheckSourceAsync();
    }

    private async Task RecheckSourceAsync()
    {
        string? problem = await Task.Run(() => _checkSource(_protectedFolders));
        if (!IsVisible) return;
        _sourceProblem = problem;
        ShowError(_sourceProblem);
    }

    private static (string[] Protected, string[] Profiles) ReadProfilesAtStartup()
    {
        TemporaryProfileDiscard.RetryPending(StartupFolderSession.TempParent());
        return ReadProfiles();
    }

    private static (string[] Protected, string[] Profiles) ReadProfiles()
    {
        string? registryPath = ProfileRegistry.DefaultFilePath();
        IEnumerable<string> known = registryPath == null ? Array.Empty<string>() :
            new ProfileRegistry(registryPath).Read().Entries.OrderByDescending(entry => entry.LastOpenedUtc).Select(entry => entry.Path);
        List<string> profiles = known.ToList();
        try { profiles.Add(Config.GetConfigDirectory()); }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            FolderSourceErrorText.Log(error, "default profile selection");
        }
        string[] protectedFolders = (registryPath == null ? profiles : profiles.Append(Path.GetDirectoryName(registryPath)!)).ToArray();
        return (protectedFolders, profiles.Distinct(ProfilePathComparer()).Where(Directory.Exists).ToArray());
    }

    private static StringComparer ProfilePathComparer() => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private async Task BrowseAsync()
    {
        LocalFolderPickResult choice = await LocalFolderPicker.PickAsync(StorageProvider, Texts.T("profile.new.chooseFolder"));
        if (!IsVisible) return;
        if (choice is { Status: LocalFolderPickStatus.Selected, Path: { } path })
        {
            IEnumerable<string> profiles = _profiles.ItemsSource as IEnumerable<string> ?? Array.Empty<string>();
            StringComparer comparer = ProfilePathComparer();
            string[] items = profiles.Append(path).Distinct(comparer).ToArray();
            _profiles.ItemsSource = items;
            _profiles.SelectedItem = items.First(item => comparer.Equals(item, path));
        }
        else if (choice.Status != LocalFolderPickStatus.Cancelled) ShowError("profile.error.folderUnusable");
    }

    private async Task StartAsync(string? profile)
    {
        string language = Texts.Language;
        string? sourceProblem = await Task.Run(() => _checkSource(_protectedFolders));
        if (!IsVisible) return;
        _sourceProblem = sourceProblem;
        if (sourceProblem != null)
        {
            ShowError(sourceProblem);
            return;
        }
        ShowError(null);
        if (profile != null)
        {
            string? problem = await Task.Run(() => _session.ProfileProblem(profile, _protectedFolders));
            if (!IsVisible) return;
            if (problem != null)
            {
                if (problem == "profile.error.mediaUnavailable") _sourceProblem = problem;
                ShowError(problem);
                return;
            }
        }
        _applying = true;
        RefreshButtons();
        string target = profile ?? await Task.Run(() => _session.PrepareTemporaryProfile(language, _protectedFolders));
        await _open(target, profile == null);
        _handingOff = true;
        Close();
    }

    private async Task RunAsync(Func<Task> action, bool openingProfile = false)
    {
        if (_busy) return;
        _busy = true;
        ShowError(_sourceProblem);
        RefreshButtons();
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is SettingsRecoveryRequiredException or BoardAdmissionStartupException or ProfileCopySpaceException)
        {
            if (IsVisible) _error.Text = App.StartupFailureMessage(error);
        }
        catch (FolderSourceException error)
        {
            if (IsVisible) ShowError(StartupMediaFolderRegistration.ReasonKey(error.Error));
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException or InvalidOperationException
            or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        {
            FolderSourceErrorText.Log(error, "folder session");
            _session.RemoveTemporaryProfile();
            if (IsVisible) _error.Text = openingProfile ? App.StartupFailureMessage(error) : Texts.T("folderSource.error.io");
        }
        finally
        {
            _busy = false;
            _applying = false;
            if (IsVisible) RefreshButtons();
        }
    }

    private void RefreshButtons()
    {
        _adopt.IsEnabled = !_busy && _profiles.SelectedItem is string;
        _cancel.IsEnabled = !_applying;
        _browse.IsEnabled = _profiles.IsEnabled = !_busy;
        _recheck.IsVisible = _sourceProblem != null;
        _recheck.IsEnabled = !_busy && _sourceProblem != null;
        _temporary.IsEnabled = !_busy && _sourceProblem == null;
    }

    private void ShowError(string? key) => _error.Text = key == null ? string.Empty : Texts.T(key);
}
