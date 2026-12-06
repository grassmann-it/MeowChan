using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Legal;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.Theming;
using System.Collections.Generic;
using System.Threading.Tasks;
using MeowChan.Desktop.Localization;
using Serilog;
using System;
using System.IO;
using System.Reflection;

namespace MeowChan;

public partial class AboutWindow : Window
{
    private static readonly TimeSpan CopyFeedbackDuration = TimeSpan.FromSeconds(2);
    private readonly UpdateSession? _updates;
    private readonly Func<string, Task> _openBrowser;
    private readonly Func<Task<OfflineLegalCatalog>> _loadLegal;
    private readonly Func<string?> _getLogDirectory;
    private readonly Func<string, Task> _openFolder;
    private bool _updateActionFailed;
    private readonly string _version;
    private readonly string? _releaseNotesVersion;
    private bool _releaseNotesLoaded;
    private bool _releaseNotesAvailable;
    private OfflineLegalCatalog? _legal;
    private bool _loadingLegal;
    private bool _stackLicenses;
    private bool _closed;
    private AboutActionError? _actionError;
    private DispatcherTimer? _copyFeedbackTimer;
    private bool _versionCopied;
    private WindowMaterialPresentation? _windowMaterial;
    // The photographer's and the business name are proper names: never translated.
    internal const string PhotoCreditName = "Alexander Huxel · Webentwicklung Huxel";

    public AboutWindow() : this(null) { }

    internal AboutWindow(UpdateSession? updates, Func<string, Task>? openBrowser = null, string? informationalVersion = null,
        Func<Task<OfflineLegalCatalog>>? loadLegal = null, Func<string?>? getLogDirectory = null, Func<string, Task>? openFolder = null)
    {
        _getLogDirectory = getLogDirectory ?? (() => DesktopLog.Directory);
        _openFolder = openFolder ?? ExternalLauncher.OpenAsync;
        _updates = updates;
        _openBrowser = openBrowser ?? ExternalLauncher.OpenAsync;
        _loadLegal = loadLegal ?? (() => Task.Run(() => OfflineLegalCatalog.Load(AppContext.BaseDirectory)));
        InitializeComponent();
        // The frame owns the dialog inset; only the gap below the tab strip belongs to the tabs.
        AboutTabs.Padding = new Thickness(0, WorkspaceMetrics.Space12, 0, 0);
        WindowChrome.Apply(this);
        IconRuntime.Follow(this, UpdateIconPackCredit);
        // Modals plan MD3: a modal dialog on the L step (size, centring, screen fit, no taskbar entry, no minimize).
        MeowChan.Desktop.Controls.DialogWindow.Configure(this, DialogSize.L, modal: true);
        AppCaption.Kind = MeowChan.Desktop.Controls.DialogWindow.KindFor(modal: true);
        AppCaption.Attach(this);
        ThemeLogo.Follow(this);
        // Documentation/credits pair: both cats side by side in either theme; only the window icon follows the theme.
        ThemeLogo.ShowPair(CatLogo, CatLogoDark);
        Opened += (_, _) =>
        {
            MeowChan.Desktop.Commands.LegacyCommandAdapters.Register(this);
            if (AboutTabs.SelectedItem == WhatsNewTab) WhatsNewText.Focus();
            else CopyVersionButton.Focus();
            ArrangeLicenseLayout(Bounds.Width);
            LoadReleaseNotesIfSelected();
            OpenActions.Start(LoadLicensesIfSelectedAsync, "about.licenses");
        };
        SizeChanged += (_, args) => ArrangeLicenseLayout(args.NewSize.Width);
        // Modals plan MD2: no lone Close button; × in the title bar and Escape (the dialog policy) close it.
        MeowChan.Desktop.Controls.DialogEscape.Attach(this);
        Assembly assembly = typeof(AboutWindow).Assembly;
        informationalVersion ??= assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        string version = informationalVersion?.Split('+', 2)[0] ?? assembly.GetName().Version?.ToString() ?? Texts.T("about.unknownVersion");
        _version = InstallChannelDetector.Current.FormatVersion(version);
        _releaseNotesVersion = version;
        VersionText.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(VersionText, "about.version");
        AutomationProperties.SetAutomationId(CopyVersionButton, "about.copy-version");
        MeowChan.Desktop.Commands.CommandBindings.BindExisting(LicenseList, "about.open-license");
        foreach (Button link in new[] { ProjectLink, AuthorLink, DonationLink })
        {
            CommandBindings.BindExisting(link, "about.open-link", preserveHelp: true);
            CommandBindings.ObservePresentation(link, () => ApplyLinkTooltip(link, "about.open-link"));
        }
        ApplyTexts();
        Texts.Changed += OnTextsChanged;
        if (_updates != null) _updates.Changed += OnUpdatesChanged;
        Closed += (_, _) =>
        {
            _windowMaterial?.Dispose();
            _closed = true;
            if (_copyFeedbackTimer != null)
            {
                _copyFeedbackTimer.Stop();
                _copyFeedbackTimer.Tick -= OnCopyFeedbackTimerTick;
            }
            Texts.Changed -= OnTextsChanged;
            if (_updates != null) _updates.Changed -= OnUpdatesChanged;
        };
    }

    internal void ApplyWindowMaterial(WindowMaterialPreferences settings)
    {
        if (!settings.WantsBackdrop)
        {
            _windowMaterial?.Dispose();
            _windowMaterial = null;
            return;
        }
        _windowMaterial ??= new(this, AboutRoot, () => { },
            new(WindowMaterialZones.TitleBar, AppCaption.MaterialFrame), new(WindowMaterialZones.SettingsAndAbout, AboutBody));
        var visible = WindowMaterialZones.SettingsAndAbout | (AppCaption.IsVisible ? WindowMaterialZones.TitleBar : WindowMaterialZones.None);
        _windowMaterial.Update(settings, visible);
    }

    private void ApplyTexts()
    {
        Title = Texts.T("about.title");
        AboutTab.Header = Texts.T("about.tab.about");
        CreditsTab.Header = Texts.T("about.tab.credits");
        LicensesTab.Header = Texts.T("about.tab.licenses");
        WhatsNewTab.Header = Texts.T("about.tab.whatsNew");
        if (_releaseNotesLoaded && !_releaseNotesAvailable)
        {
            WhatsNewText.Inlines?.Clear();
            WhatsNewText.Text = Texts.T("about.whatsNewUnavailable");
        }
        UpdateWhatsNewLanguageNote();
        AutomationProperties.SetName(CatLogoPair, Texts.T("about.logoDescription"));
        // Each cat is named by tooltip (and a name for tools); the images stay out of the accessibility tree.
        AutomationProperties.SetName(CatLogo, Texts.T("about.logoSimba"));
        ToolTip.SetTip(CatLogo, Texts.T("about.logoSimba"));
        AutomationProperties.SetName(CatLogoDark, Texts.T("about.logoMila"));
        ToolTip.SetTip(CatLogoDark, Texts.T("about.logoMila"));
        VersionText.Text = Texts.T("shell.version", _version);
        UpdateCopyVersionPresentation();
        string logLabel = Texts.T("diagnostics.openLogFolder");
        bool logAvailable = !string.IsNullOrWhiteSpace(_getLogDirectory());
        OpenLogFolderButton.Content = logLabel;
        CommandBindings.EnsureIconBeforeText(OpenLogFolderButton, "folder");
        AutomationProperties.SetName(OpenLogFolderButton, logLabel);
        OpenLogFolderButton.IsEnabled = logAvailable;
        ToolTip.SetShowOnDisabled(OpenLogFolderButton, true);
        if (logAvailable) OpenLogFolderButton.ClearValue(ToolTip.TipProperty);
        else ToolTip.SetTip(OpenLogFolderButton, Texts.T("diagnostics.openLogFolder.unavailable"));
        DescriptionText.Text = Texts.T("about.description");
        ToolTip.SetTip(DescriptionText, Texts.T("shell.subtitle"));
        AutomationProperties.SetHelpText(DescriptionText, Texts.T("shell.subtitle"));
        ProjectLink.Content = Texts.T("about.project");
        UserGuideLink.Content = Texts.T("help.userGuide");
        UserGuideLink.Tag = HelpGuide.Address;
        AutomationProperties.SetName(UserGuideLink, Texts.T("help.userGuide"));
        AuthorLink.Content = Texts.T("about.authorLink");
        ToolTip.SetTip(AuthorLink, Texts.T("about.author"));
        AutomationProperties.SetHelpText(AuthorLink, Texts.T("about.author"));
        SupportTitle.Text = Texts.T("about.supportTitle");
        DonationLink.Content = Texts.T("about.donate");
        CommunityTitle.Text = Texts.T("about.communityTitle");
        ContributeLink.Content = Texts.T("about.contribute");
        ReportIssueLink.Content = Texts.T("about.reportIssue");
        TranslationLink.Content = Texts.T("about.translation");
        AutomationProperties.SetName(ContributeLink, Texts.T("about.contribute"));
        AutomationProperties.SetName(ReportIssueLink, Texts.T("about.reportIssue"));
        AutomationProperties.SetName(TranslationLink, Texts.T("about.translation"));
        HistoryText.Text = Texts.T("about.history");
        VideoCreditsText.Text = Texts.T("about.videoCredits");
        UICreditsText.Text = Texts.T("about.uiCredits");
        IconsText.Text = Texts.T("about.featherCredits");
        UpdateIconPackCredit();
        PhotoCreditText.Text = Texts.T("about.photoCredit", PhotoCreditName);
        PhotoCreditLink.Content = PhotoCreditName;
        AutomationProperties.SetName(PhotoCreditFlickrLink, Texts.T("about.photoCreditFlickr", PhotoCreditName));
        ApplyMascotCredit();
        ApplyLinkTooltips();
        LicenseText.Text = Texts.T("about.license");
        LicenseSearchBox.PlaceholderText = Texts.T("about.licenseSearch");
        // The placeholder vanishes while typing and the list and text box have no label of their own.
        AutomationProperties.SetName(LicenseSearchBox, Texts.T("about.licenseSearch"));
        AutomationProperties.SetName(LicenseList, Texts.T("about.licenseList"));
        AutomationProperties.SetName(LicenseFullText, Texts.T("about.licenseText"));
        LicenseRetryButton.Content = Texts.T("action.retry");
        CommandBindings.EnsureIconBeforeText(LicenseRetryButton, "refresh-cw");
        AutomationProperties.SetName(LicenseRetryButton, Texts.T("action.retry"));
        LicenseMetadataExpander.Header = Texts.T("about.sources");
        UpdateLicenseHint();
        LinkErrorText.Text = _actionError?.Render() ?? string.Empty;
        UpdateSelection();
        RefreshUpdates();
    }

    private void UpdateIconPackCredit()
    {
        IconPack? pack = IconRuntime.ActivePack;
        IconPackCreditText.IsVisible = pack != null;
        IconPackCreditText.Text = pack != null ? Texts.T("about.iconPackCredit", pack.Name, pack.Author, pack.License) : string.Empty;
    }

    private void OnTextsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed)
            ApplyTexts();
    });

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (MeowChan.Desktop.Commands.CommandBindings.Matches(e, "input.focus-search"))
        {
            AboutTabs.SelectedIndex = 2;
            LicenseSearchBox.Focus();
            e.Handled = true;
            return;
        }
        if (!e.Handled && MeowChan.Desktop.Commands.CommandBindings.Matches(e, "about.open-license"))
        {
            e.Handled = true;
            if (LicenseList.SelectedItem is OfflineLegalCatalog.Entry)
            { AboutTabs.SelectedIndex = 2; UpdateSelection(); LicenseFullText.Focus(); }
            return;
        }
        MeowChan.Desktop.Commands.CommandBindings.RouteVisibleActions(this, e);
        base.OnKeyDown(e);
    }

    private void OnLicenseSearchChanged(object? sender, TextChangedEventArgs e)
        => UpdateLicenseSearch();

    private void OnAboutTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, AboutTabs)) return;
        LoadReleaseNotesIfSelected();
        OpenActions.Start(LoadLicensesIfSelectedAsync, "about.licenses");
    }

    internal void SelectWhatsNewTab()
    {
        AboutTabs.SelectedItem = WhatsNewTab;
        LoadReleaseNotesIfSelected();
    }

    private void UpdateWhatsNewLanguageNote()
    {
        WhatsNewLanguageNote.Text = Texts.T("about.whatsNewEnglishOnly");
        WhatsNewLanguageNote.IsVisible = _releaseNotesLoaded && _releaseNotesAvailable
            && !Texts.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    }

    private void LoadReleaseNotesIfSelected()
    {
        if (_closed || _releaseNotesLoaded || _releaseNotesVersion == null || AboutTabs.SelectedItem != WhatsNewTab) return;
        _releaseNotesLoaded = true;
        IReadOnlyList<AboutReleaseNoteSpan>? spans = null;
        try { spans = AboutReleaseNotes.ParseBundled(_releaseNotesVersion); }
        catch (IOException error) { Log.Warning(error, "Could not read the bundled changelog."); }
        _releaseNotesAvailable = spans != null;
        if (spans != null)
        {
            WhatsNewText.Text = null;
            InlineCollection inlines = WhatsNewText.Inlines ??= new InlineCollection();
            inlines.Clear();
            foreach (AboutReleaseNoteSpan span in spans)
            {
                Run run = span.Style switch
                {
                    AboutReleaseNoteStyle.Bold => new Run(span.Text) { FontWeight = FontWeight.SemiBold },
                    AboutReleaseNoteStyle.Code => new Run(span.Text) { [!TextElement.FontFamilyProperty] = new DynamicResourceExtension(ReaderFonts.MonoFamilyResource) },
                    _ => new Run(span.Text)
                };
                inlines.Add(run);
            }
        }
        else
        {
            WhatsNewText.Inlines?.Clear();
            WhatsNewText.Text = Texts.T("about.whatsNewUnavailable");
        }
        UpdateWhatsNewLanguageNote();
    }

    private void OnRetryLicensesClick(object? sender, RoutedEventArgs e)
    {
        if (_closed || _loadingLegal || _legal?.Error == null) return;
        OpenActions.Start(LoadLicensesIfSelectedAsync, "about.licenses.retry");
    }

    private async Task LoadLicensesIfSelectedAsync()
    {
        if (_closed || !IsVisible || _loadingLegal || _legal is { Error: null } || AboutTabs.SelectedItem != LicensesTab) return;
        _loadingLegal = true;
        UpdateLicenseHint();
        OfflineLegalCatalog? loaded = null;
        try
        {
            OfflineLegalCatalog catalog = await _loadLegal();
            if (_closed) return;
            loaded = catalog;
        }
        finally
        {
            _loadingLegal = false;
            if (!_closed)
            {
                if (loaded != null)
                {
                    _legal = loaded;
                    UpdateLicenseSearch();
                }
                else
                {
                    UpdateLicenseHint();
                }
            }
        }
    }

    private void ArrangeLicenseLayout(double width)
    {
        bool stack = width < 620;
        if (_stackLicenses == stack) return;
        _stackLicenses = stack;
        LicenseLayout.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "*,2*");
        // Stacked content sizes to its readable minima and scrolls as a whole; the wide layout keeps sharing the available height.
        LicenseLayout.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto" : "*");
        Grid.SetColumn(LicenseDetail, stack ? 0 : 1);
        Grid.SetRow(LicenseDetail, stack ? 1 : 0);
        LicenseList.MaxHeight = stack ? 144 : double.PositiveInfinity;
        LicenseFullText.MaxHeight = stack ? 240 : double.PositiveInfinity;
    }

    private void UpdateLicenseSearch()
    {
        if (_loadingLegal || _legal == null)
            return;
        LicenseList.ItemsSource = _legal.Search(LicenseSearchBox.Text);
        LicenseList.SelectedIndex = LicenseList.ItemCount > 0 ? 0 : -1;
        UpdateSelection();
        UpdateLicenseHint();
    }

    private void UpdateLicenseHint()
    {
        bool failed = !_loadingLegal && _legal?.Error != null;
        string hint = Texts.T("about.licenseHint");
        ToolTip.SetTip(LicenseList, hint);
        AutomationProperties.SetHelpText(LicenseList, hint);
        LicenseHintText.Text = _loadingLegal ? Texts.T("about.licenseLoading")
            : _legal?.Error is { } error ? Texts.T("about.licenseReadFailed",
                error.Key is { } key ? Texts.T(key) : error.Detail)
            : _legal != null && LicenseList.ItemCount == 0 ? Texts.T("about.licenseEmpty") : null;
        LicenseFeedback.IsVisible = !string.IsNullOrEmpty(LicenseHintText.Text);
        LicenseHintText.Classes.Set("workspace-error", failed);
        LicenseHintText.Classes.Set("workspace-help", !failed);
        LicenseRetryButton.IsVisible = failed;
        LicenseRetryButton.IsEnabled = failed;
    }

    private void OnLicenseSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateSelection();

    private void UpdateSelection()
    {
        if (LicenseList.SelectedItem is not OfflineLegalCatalog.Entry entry)
        {
            LicenseMetadataText.Text = "";
            LicenseFullText.Text = "";
            return;
        }
        LicenseMetadataText.Text = $"{entry.Name} · {entry.Version}\n{entry.License}\n{entry.Copyright}\n{Texts.T("about.sources")}: {entry.Source}";
        LicenseFullText.Text = entry.FullText;
        LicenseFullText.CaretIndex = 0;
    }

    private async void OnCopyVersionClick(object? sender, RoutedEventArgs e)
    {
        if (_closed || Clipboard is not { } clipboard) return;
        try
        {
            await clipboard.SetTextAsync(_version);
            if (_closed) return;
            _actionError = null;
            LinkErrorText.Text = string.Empty;
            ShowCopyVersionFeedback();
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not copy application version.");
            if (_closed) return;
            ClearCopyVersionFeedback();
            _actionError = new(null, exception.Message);
            LinkErrorText.Text = _actionError.Render();
        }
    }

    private async void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        if (_closed) return;
        string? directory = null;
        try
        {
            directory = _getLogDirectory();
            if (string.IsNullOrWhiteSpace(directory)) return;
            await _openFolder(directory);
            if (_closed) return;
            _actionError = null;
            LinkErrorText.Text = string.Empty;
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not open the log folder.");
            if (_closed) return;
            _actionError = new(directory, UserFacingError.Describe(exception));
            LinkErrorText.Text = _actionError.Render();
        }
    }

    private void UpdateCopyVersionPresentation()
    {
        string icon = _versionCopied ? "check" : CommandCatalog.Get("about.copy-version").Icon;
        if (MeowChan.Desktop.Controls.IconButtons.KeyOf(CopyVersionButton) != icon)
            CommandBindings.ShowIconBeforeText(CopyVersionButton, icon);
        CopyVersionButton.Content = _versionCopied ? Texts.T("archive.columns.workDone") : Texts.T("about.copyVersion");
    }

    private void ShowCopyVersionFeedback()
    {
        _versionCopied = true;
        UpdateCopyVersionPresentation();
        if (_copyFeedbackTimer == null)
        {
            _copyFeedbackTimer = new DispatcherTimer { Interval = CopyFeedbackDuration };
            _copyFeedbackTimer.Tick += OnCopyFeedbackTimerTick;
        }
        _copyFeedbackTimer.Stop();
        _copyFeedbackTimer.Start();
    }

    private void ClearCopyVersionFeedback()
    {
        _copyFeedbackTimer?.Stop();
        if (!_versionCopied) return;
        _versionCopied = false;
        UpdateCopyVersionPresentation();
    }

    private void OnCopyFeedbackTimerTick(object? sender, EventArgs e)
    {
        _copyFeedbackTimer?.Stop();
        if (_closed) return;
        _versionCopied = false;
        UpdateCopyVersionPresentation();
    }

    /// <summary>
    /// TS-30: the active own mascot package, named apart from the two cats and the photographer's credit above it. The pair
    /// and the photo credit stay exactly as they are; this section only appears while an own mascot is shown.
    /// </summary>
    private void ApplyMascotCredit()
    {
        MascotManifest? manifest = MascotStore.Active;
        bool shown = MascotStore.IsCustom && manifest is { Slots.IsEmpty: false };
        MascotCreditSection.IsVisible = shown;
        if (!shown || manifest == null) return;
        MascotCreditTitle.Text = Texts.T("about.mascotCreditTitle");
        MascotCreditText.Text = Texts.T("about.mascotCredit", manifest.Name, manifest.PackageVersion, manifest.License);
        MascotCreditAuthor.IsVisible = manifest.Author.Length > 0;
        if (manifest.Author.Length > 0) MascotCreditAuthor.Text = Texts.T("about.mascotCreditAuthor", manifest.Author);
        MascotCreditHint.Text = Texts.T("about.mascotExeHint");
    }

    private void ApplyLinkTooltips()
    {
        ApplyLinkTooltip(ProjectLink, "about.open-link");
        ApplyLinkTooltip(UserGuideLink);
        ApplyLinkTooltip(AuthorLink, "about.open-link");
        ApplyLinkTooltip(DonationLink, "about.open-link");
        ApplyLinkTooltip(ContributeLink);
        ApplyLinkTooltip(ReportIssueLink);
        ApplyLinkTooltip(TranslationLink);
        ApplyLinkTooltip(YChanLink);
        ApplyLinkTooltip(GChanLink);
        ApplyLinkTooltip(PhotoCreditLink);
        ApplyLinkTooltip(PhotoCreditFlickrLink);
    }

    private static void ApplyLinkTooltip(Button button, string? commandId = null)
    {
        string? uri = button.Tag as string;
        if (string.IsNullOrWhiteSpace(uri))
        {
            ToolTip.SetTip(button, null);
            AutomationProperties.SetHelpText(button, string.Empty);
            return;
        }
        string tip = commandId != null && CommandCatalog.ShortcutTooltipDisplay(commandId) is string shortcut
            ? uri + " · " + shortcut : uri;
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetHelpText(button, tip);
    }

    private async void OnLinkClick(object? sender, RoutedEventArgs e)
    {
        if (_closed || sender is not Button button || button.Tag is not string uri)
            return;
        try
        {
            await ExternalLauncher.OpenAsync(uri);
            if (_closed) return;
            _actionError = null;
            LinkErrorText.Text = "";
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not open About link {Uri}.", uri);
            if (_closed) return;
            _actionError = new(uri, exception.Message);
            LinkErrorText.Text = _actionError.Render();
        }
    }

    private void OnUpdatesChanged() => Dispatcher.UIThread.Post(() => { if (!_closed) RefreshUpdates(); });

    private void RefreshUpdates()
    {
        UpdateSection.IsVisible = _updates != null;
        if (_updates == null) return;
        UpdateView view = _updates.View;
        UpdatesTitle.Text = Texts.T("updates.title");
        CommandBindings.ApplyLabeled(CheckUpdatesButton, "updates.check",
            Texts.T(view.IsChecking ? "updates.checking" : "updates.check"),
            describe: label => (view.EnvironmentDisabled ? UpdatePresentation.Status(view) : label)
                + Environment.NewLine + Texts.T("updates.privacy"));
        ToolTip.SetShowOnDisabled(CheckUpdatesButton, true);
        CheckUpdatesButton.IsEnabled = !view.IsChecking && !view.EnvironmentDisabled;
        UpdateStatusText.Text = UpdatePresentation.Status(view);
        UpdateStatusText.IsVisible = !string.IsNullOrEmpty(UpdateStatusText.Text);
        UpdateStatusText.Classes.Set("workspace-error", view.ManualResult?.Status == UpdateCheckStatus.Failed);
        LastUpdateCheckText.Text = view.LastCheckedUtc is { } checkedAt
            ? Texts.T("updates.lastChecked", TimestampText.Detail(checkedAt)) : string.Empty;
        LastUpdateCheckText.IsVisible = view.LastCheckedUtc != null;
        UpdateActions.IsVisible = view.Update != null && !view.EnvironmentDisabled;
        AvailableUpdateText.IsVisible = UpdateActions.IsVisible;
        AvailableUpdateText.Text = view.Update is { } available ? Texts.T("updates.available", available.Version) : string.Empty;
        UpdateActions.IsEnabled = !view.IsChecking;
        string? releaseUri = view.Update?.ReleaseUri.AbsoluteUri;
        string? downloadUri = view.Update?.DownloadUri.AbsoluteUri;
        UpdateReleaseButton.Content = Texts.T("updates.releaseNotes");
        CommandBindings.EnsureIconBeforeText(UpdateReleaseButton, "file-text");
        ToolTip.SetTip(UpdateReleaseButton, releaseUri);
        AutomationProperties.SetHelpText(UpdateReleaseButton, releaseUri ?? string.Empty);
        UpdateDownloadButton.Content = Texts.T("updates.download");
        CommandBindings.EnsureIconBeforeText(UpdateDownloadButton, "download");
        string browserHint = Texts.T("updates.browserOnly");
        string downloadHelp = downloadUri != null ? browserHint + Environment.NewLine + downloadUri : browserHint;
        ToolTip.SetTip(UpdateDownloadButton, downloadHelp);
        AutomationProperties.SetHelpText(UpdateDownloadButton, downloadHelp);
        SkipUpdateButton.Content = Texts.T("updates.skip");
        CommandBindings.EnsureIconBeforeText(SkipUpdateButton, "skip-forward");
        UpdateActionErrorText.Text = _updateActionFailed ? Texts.T("updates.error.skip") : string.Empty;
    }

    internal async Task CheckUpdatesAsync()
    {
        if (_closed || _updates == null || _updates.View.EnvironmentDisabled || _updates.View.IsChecking) return;
        _updateActionFailed = false;
        try { await _updates.CheckAsync(); }
        catch (OperationCanceledException) { }
        if (!_closed) RefreshUpdates();
    }

    private async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e) => await CheckUpdatesAsync();
    private async void OnUpdateReleaseClick(object? sender, RoutedEventArgs e) => await OpenUpdateAsync(download: false);
    private async void OnUpdateDownloadClick(object? sender, RoutedEventArgs e) => await OpenUpdateAsync(download: true);

    private async Task OpenUpdateAsync(bool download)
    {
        if (_closed || _updates?.View.Update is not { } update) return;
        string uri = (download ? update.DownloadUri : update.ReleaseUri).AbsoluteUri;
        try
        {
            await _openBrowser(uri);
            if (_closed) return;
            _actionError = null;
            LinkErrorText.Text = string.Empty;
        }
        catch (Exception error)
        {
            Log.Warning(error, "Could not open update page.");
            if (_closed) return;
            _actionError = new(uri, error.Message);
            LinkErrorText.Text = _actionError.Render();
        }
    }

    private async void OnSkipUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_closed || _updates == null) return;
        try { await _updates.SkipAsync(); _updateActionFailed = false; }
        catch (OperationCanceledException) { }
        catch (Exception error) { Log.Warning(error, "Could not skip update."); _updateActionFailed = true; }
        if (!_closed) RefreshUpdates();
    }
}
