using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using Serilog;

namespace MeowChan.Desktop.Views.Settings;

/// <summary>
/// TS-40: the theme studio. Its tabs are partial files (<c>ThemeColorsDialog.Tab*.cs</c>), so each dimension package grows its own file. The colour tab
/// is the original dialog. Edit the named theme's base or the separate built-in Light and Dark colors. The dialog owns the draft, its contrast gate,
/// and the preview. Apply hands the draft to <c>commit</c>. Escape first dismisses a picker or restores invalid hex text,
/// then follows the same discard behavior as Cancel and the window close button.
/// </summary>
internal sealed partial class ThemeColorsDialog : Window
{
    /// <summary>A single-base theme. Name validation is supplied when creating a new library entry.</summary>
    internal sealed record NamedTheme(string TitleKey, string? Name, Func<string?, string?>? NameError = null,
        ThemeImportOrigin? ImportOrigin = null, bool AdjustedForContrast = false, bool DualVariant = false,
        bool ReaderHint = false, IReadOnlyList<ThemeTokenDiagnostic>? Diagnostics = null,
        ThemePackageMetadata? PackageMetadata = null, bool PackHasReferencedAssets = false,
        ThemeImportReport? ImportReport = null, string? ReaderPaletteName = null);

    private const double PresetTileMinWidth = 72;

    private readonly ThemeConfiguratorModel _model;
    private readonly Func<string?, ThemeColorOverrides?, ThemeStudioEdit?, Task> _commit;
    private readonly NamedTheme? _namedTheme;
    private readonly string? _readerPaletteName;
    private readonly TextBlock _nameLabel = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-field-label" } };
    private readonly TextBox _name = new() { Name = "ThemeNameInput" };
    private readonly TwoWayToggle _variant = new() { Name = "ThemeColorsVariant" };
    private readonly TextBlock _intro = new() { Name = "ThemeColorsIntro", TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
    private readonly TextBlock _readerNotice = new() { Name = "ThemeColorsReaderNotice", TextWrapping = TextWrapping.Wrap, IsVisible = false, Classes = { "muted" } };
    private readonly TextBlock _importReportSummary = new() { Name = "ThemeImportReportSummary", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _importReportDetails = new() { Name = "ThemeImportReportDetails", TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
    private readonly Expander _importReportExpander = new() { Name = "ThemeImportReportExpander", IsVisible = false, IsExpanded = false, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _presetsLabel = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-field-label" } };
    private readonly TextBlock _presetsHint = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
    private readonly WrapPanel _presetRow = new() { Name = "ThemeAccentPresets", ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space8 };
    private readonly List<PresetButton> _presets = new();
    private readonly List<ThemeColorRow> _rows = new();
    private readonly ThemeColorPreviewCard _preview = new();
    private readonly ThemeColorPreviewCard? _alternatePreview;
    private readonly TextBlock _status = new() { Name = "ThemeColorsStatus", TextWrapping = TextWrapping.Wrap, IsVisible = false, Classes = { "workspace-meta" } };
    private readonly TextBlock _error = new() { Name = "ThemeColorsError", TextWrapping = TextWrapping.Wrap };
    private readonly Button _apply = new() { Name = "ThemeColorsApply", Classes = { "primary" } };
    private readonly Button _cancel = new() { Name = "ThemeColorsCancel" };
    private readonly Button _resetAll = new() { Name = "ThemeColorsResetAll" };
    // TH5: the help button beside the intro, and "Try in window" (only with a live-apply callback: the owner's palette runtime).
    private readonly HelpButton _help = new() { Name = "ThemeColorsHelp", HelpKey = "help.themeColors", ShowFlyoutChevron = true, VerticalAlignment = VerticalAlignment.Top };
    private readonly CheckBox _try = new() { Name = "ThemeColorsTry" };
    private readonly ThemeTrialSession? _trial;
    private readonly ThemeFontCollection? _fonts;
    private readonly Func<ThemeTokenTheme, TypographyTokens>? _previewTypography;
    private readonly TextBlock? _fontNotices;
    private ThemeTokenTheme _theme;
    private bool _busy, _asking, _closeConfirmed, _closed;

    private sealed record PresetButton(ThemeAccentPreset Preset, ToggleButton Button, Border Light, Border Dark, TextBlock Caption);

    internal ThemeColorsDialog(ThemeConfiguratorModel model, ThemeTokenTheme initialVariant, Func<ThemeColorOverrides, Task> commit,
        Action<ThemeColorOverrides>? applyLive = null, Action<ThemeTokenTheme?>? applyTrialVariant = null, string? readerPaletteName = null)
        : this(model, initialVariant, (_, overrides) => commit(overrides), null, applyLive, applyTrialVariant, readerPaletteName: readerPaletteName)
    {
        ArgumentNullException.ThrowIfNull(commit);
    }

    internal ThemeColorsDialog(ThemeConfiguratorModel model, ThemeTokenTheme initialVariant, Func<string?, ThemeColorOverrides, Task> commit,
        NamedTheme? namedTheme, Action<ThemeColorOverrides>? applyLive, Action<ThemeTokenTheme?>? applyTrialVariant,
        Func<ThemeColorOverrides, bool>? tryApplyDocument = null, string? readerPaletteName = null)
        : this(model, initialVariant, (name, overrides, _) => commit(name, overrides!), namedTheme, applyLive, applyTrialVariant, tryApplyDocument, null, readerPaletteName)
    {
        ArgumentNullException.ThrowIfNull(commit);
    }

    internal ThemeColorsDialog(ThemeConfiguratorModel model, ThemeTokenTheme initialVariant,
        Func<string?, ThemeColorOverrides?, ThemeStudioEdit?, Task> commit,
        NamedTheme? namedTheme, Action<ThemeColorOverrides>? applyLive, Action<ThemeTokenTheme?>? applyTrialVariant,
        Func<ThemeColorOverrides, bool>? tryApplyDocument, ThemeStudioHost? studio, string? readerPaletteName = null,
        ThemeFontCollection? fonts = null, Func<ThemeTokenTheme, TypographyTokens>? previewTypography = null)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _commit = commit ?? throw new ArgumentNullException(nameof(commit));
        _namedTheme = namedTheme;
        _readerPaletteName = namedTheme?.ReaderPaletteName ?? readerPaletteName;
        _fonts = fonts;
        _previewTypography = previewTypography;
        if (applyLive != null) _trial = new ThemeTrialSession(model, applyLive, ScheduleTrialApply, applyTrialVariant, tryApplyDocument);
        _theme = initialVariant;
        InitializeStudioState(studio);
        _trial?.SetVariant(_theme);
        Name = "ThemeColorsDialog";
        DialogWindow.Configure(this, DialogSize.XL, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");

        foreach (ThemeAccentPreset preset in ThemeAccentPresets.All) _presets.Add(BuildPreset(preset));
        foreach (PresetButton preset in _presets) _presetRow.Children.Add(preset.Button);
        foreach (ThemeUserColor role in ThemeUserColors.All)
        {
            ThemeColorRow row = new(role);
            row.ColorChosen += OnColorChosen;
            row.ResetRequested += OnResetRequested;
            _rows.Add(row);
        }

        // The intro and the help button share the first row; the button stays at the top edge when the intro wraps.
        Grid introRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        introRow.Children.Add(_intro);
        Grid.SetColumn(_help, 1); introRow.Children.Add(_help);
        // The variant choice and "Try in window" share a row: what is edited, and whether the window shows it.
        Grid variantRow = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space16 };
        _variant.IsVisible = namedTheme == null;
        variantRow.Children.Add(_variant);
        _try.HorizontalAlignment = HorizontalAlignment.Right; _try.VerticalAlignment = VerticalAlignment.Center; _try.IsVisible = _trial != null;
        variantRow.IsVisible = _variant.IsVisible || _try.IsVisible;
        Grid.SetColumn(_try, 1); variantRow.Children.Add(_try);
        // The presets' label and its hint share one line: every row of the fixed header costs the colour list height.
        Grid presetsHead = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space8 };
        _presetsLabel.VerticalAlignment = _presetsHint.VerticalAlignment = VerticalAlignment.Center;
        presetsHead.Children.Add(_presetsLabel);
        Grid.SetColumn(_presetsHint, 1); presetsHead.Children.Add(_presetsHint);
        _importReportExpander.Header = _importReportSummary;
        _importReportExpander.Content = new ScrollViewer
        {
            Content = _importReportDetails,
            MaxHeight = 140,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        StackPanel header = new()
        {
            Spacing = WorkspaceMetrics.Space8,
            Children =
            {
                introRow,
                _readerNotice,
                _importReportExpander,
                new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { presetsHead, _presetRow } },
                variantRow
            }
        };
        if (namedTheme?.NameError != null)
        {
            _name.Text = namedTheme.Name;
            AutomationProperties.SetLabeledBy(_name, _nameLabel);
            header.Children.Insert(1, new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { _nameLabel, _name } });
            _name.TextChanged += (_, _) => RefreshApplyState();
        }
        StackPanel rows = new() { Name = "ThemeColorRows", Margin = new Thickness(0, 0, WorkspaceMetrics.Space8, 0) };
        foreach (ThemeColorRow row in _rows) rows.Children.Add(row);
        ScrollViewer list = new()
        {
            Name = "ThemeColorRowsScroll", Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid body = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = ThemeColorsMetrics.ColumnGap };
        body.Children.Add(BuildStudioTabs(list));
        Control previewContent = _preview;
        if (namedTheme is { DualVariant: true, PackageMetadata: not null })
        {
            _alternatePreview = new ThemeColorPreviewCard { Name = "ThemePackAlternatePreview" };
            previewContent = new StackPanel { Spacing = WorkspaceMetrics.Space12, Children = { _preview, _alternatePreview } };
        }
        if (fonts != null)
        {
            _fontNotices = new TextBlock { Name = "ThemeFontNotices", Width = ThemeColorsMetrics.PreviewWidth,
                TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
            AutomationProperties.SetLiveSetting(_fontNotices, AutomationLiveSetting.Polite);
            previewContent = new StackPanel { Spacing = WorkspaceMetrics.Space12, Children = { previewContent, _fontNotices } };
        }
        Control preview = _namedTheme == null ? previewContent : new ScrollViewer
        {
            Content = previewContent, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetColumn(preview, 1);
        body.Children.Add(preview);
        // The reason Apply is off is a full-width line above the actions, so a long sentence never squeezes the buttons.
        Border footer = DialogFooter.Build(_apply, [_cancel], _status, statusAbove: true,
            leading: studio == null ? [_resetAll] : [_resetAll, _fixContrast]);
        DialogWindow.Frame(this, DialogFrame.Build(header, DialogFrame.Body(body), footer, DialogFrame.ErrorStrip(_error), fillBody: true), modal: true, captionName: "ThemeColorsChrome");

        _variant.SelectedIndex = initialVariant == ThemeTokenTheme.Light ? 0 : 1;
        _variant.SelectionChanged += (_, _) =>
        {
            if (_namedTheme != null) return;
            _theme = _variant.SelectedIndex == 0 ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark;
            _trial?.SetVariant(_theme);
            RefreshAll();
        };
        _model.Changed += OnModelChanged;
        _apply.Click += async (_, _) => await ApplyAsync();
        _cancel.Click += (_, _) => Close();
        _resetAll.Click += (_, _) => { _model.ResetAll(); ResetStudioDimensions(); };
        _fixContrast.Click += (_, _) => OnFixContrast();
        _try.IsCheckedChanged += (_, _) => { _trial?.SetOn(_try.IsChecked == true); _studioTrial?.SetOn(_try.IsChecked == true); };
        AutomationProperties.SetControlTypeOverride(_presetRow, Avalonia.Automation.Peers.AutomationControlType.Group);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        ToolTip.SetShowOnDisabled(_apply, true);
        DialogEscape.Attach(this, TryCancelLocal, () => _busy);
        Texts.Changed += OnLanguageChanged;
        Closed += (_, _) =>
        {
            _closed = true; Texts.Changed -= OnLanguageChanged; _model.Changed -= OnModelChanged;
            CloseStudio(); // TS-40: the saved dimensions, reader scheme and mascot go back with the colours
            _trial?.Close(); // TH5: Cancel, Escape, × and the owner closing all end up here: the saved colours go back on the window
        };
        Opened += (_, _) =>
        {
            if (_namedTheme?.NameError != null) { _name.Focus(); _name.SelectAll(); }
            else if (_namedTheme != null) _presets[0].Button.Focus();
            else (_variant.SelectedIndex == 0 ? _variant.First : _variant.Second).Focus();
        };
        ApplyTexts();
        RefreshAll();
    }

    internal ThemeConfiguratorModel Model => _model;
    internal ThemeTokenTheme Variant => _theme;
    internal TwoWayToggle VariantToggle => _variant;
    internal IReadOnlyList<ThemeColorRow> Rows => _rows;
    internal ThemeColorPreviewCard Preview => _preview;
    internal Button ApplyButton => _apply;
    internal Button CancelButton => _cancel;
    internal Button ResetAllButton => _resetAll;
    internal HelpButton HelpButton => _help;
    internal CheckBox TryCheckBox => _try;
    /// <summary>The "Try in window" state (tests and smokes); null when the owner gave no live-apply callback.</summary>
    internal ThemeTrialSession? Trial => _trial;
    internal TextBlock IntroText => _intro;
    internal TextBlock ReaderNoticeText => _readerNotice;
    internal Expander ImportReportExpander => _importReportExpander;
    internal TextBlock ImportReportSummaryText => _importReportSummary;
    internal TextBlock ImportReportDetailsText => _importReportDetails;
    internal TextBlock StatusText => _status;
    internal TextBlock ErrorText => _error;
    internal TextBox ThemeNameInput => _name;
    internal IReadOnlyList<ToggleButton> PresetButtons => _presets.Select(preset => preset.Button).ToArray();
    internal bool IsAsking => _asking;

    /// <summary>Opens the dialog over <paramref name="owner"/>; it returns when the dialog is closed.</summary>
    internal static Task ShowAsync(Window owner, ThemeConfiguratorModel model, ThemeTokenTheme initialVariant, Func<ThemeColorOverrides, Task> commit,
        Action<ThemeColorOverrides>? applyLive = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return new ThemeColorsDialog(model, initialVariant, commit, applyLive).ShowDialog(owner);
    }

    /// <summary>Shows the colours of one variant (the Hell | Dunkel choice by code; tests and smokes).</summary>
    internal void ShowVariant(ThemeTokenTheme theme) => _variant.SelectedIndex = theme == ThemeTokenTheme.Light ? 0 : 1;

    /// <summary>Applies the draft like the Apply button; completes when the commit has finished.</summary>
    internal Task ApplyNowAsync() => ApplyAsync();

    internal void CloseWithOwner()
    {
        if (_closed) return;
        _closeConfirmed = true;
        Close();
    }

    private PresetButton BuildPreset(ThemeAccentPreset preset)
    {
        Border light = new() { Name = "ThemeAccentPresetLight_" + preset.Id }, dark = new() { Name = "ThemeAccentPresetDark_" + preset.Id };
        Grid halves = new() { Width = ThemeColorsMetrics.Swatch, Height = ThemeColorsMetrics.PresetSwatchHeight, ClipToBounds = true };
        if (_namedTheme == null)
        {
            halves.ColumnDefinitions = new ColumnDefinitions("*,*");
            halves.Children.Add(light);
            Grid.SetColumn(dark, 1);
            halves.Children.Add(dark);
        }
        else halves.Children.Add(_theme == ThemeTokenTheme.Light ? light : dark);
        Border swatch = new() { Child = halves, ClipToBounds = true, BorderThickness = new Thickness(1) };
        swatch[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
        swatch[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.ControlBorder");
        TextBlock caption = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } };
        ToggleButton button = new()
        {
            Name = "ThemeAccentPreset_" + preset.Id,
            MinWidth = PresetTileMinWidth,
            Padding = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { swatch, caption } },
            Classes = { "accent-preset" }
        };
        button.Click += (_, _) =>
        {
            _model.ApplyPreset(preset);
            // A click on a preset that is already on changes nothing; the button shows what the model says.
            RefreshAll();
        };
        return new PresetButton(preset, button, light, dark, caption);
    }

    private void OnColorChosen(ThemeColorRow row, Color color)
    {
        if (!_closed) _model.SetRole(_theme, row.Role.Id, color);
    }

    private void OnResetRequested(ThemeColorRow row) => _model.ResetRole(_theme, row.Role.Id);

    // M4: one timer per interval of the trial session; it runs on the UI thread and the session cancels it when the switch goes off or the dialog closes.
    private static Action ScheduleTrialApply(Action callback)
    {
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(ThemeTrialSession.CoalesceMilliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); callback(); };
        timer.Start();
        return timer.Stop;
    }

    private void OnModelChanged(object? sender, EventArgs e)
    {
        _trial?.DraftChanged(); // TH5: with "Try in window" on, the window follows the draft (a refused draft is not shown)
        _studioTrial?.Resume();
        RefreshAll();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_closed) return;
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e)); return; }
        ApplyTexts();
        RefreshAll();
    }

    private void ApplyTexts()
    {
        Title = _namedTheme is { } named ? Texts.T(named.TitleKey, named.Name) : Texts.T("theme.colors.title");
        _intro.Text = _namedTheme == null ? Texts.T("theme.colors.intro")
            : Texts.T("settings.userThemes.base", ThemeColorsText.VariantName(_theme));
        string? importNotice = ThemeColorsText.ImportOriginNoticeKey(_namedTheme?.ImportOrigin);
        if (importNotice != null) _intro.Text += " " + Texts.T(importNotice);
        if (_namedTheme?.AdjustedForContrast == true || _namedTheme?.ImportReport?.HasContrastAdjustments == true)
            _intro.Text += " " + Texts.T("settings.userThemes.importAdjustedContrast");
        string? readerNotice = ThemeColorsText.ReaderSeparateNotice(_readerPaletteName);
        _readerNotice.Text = readerNotice ?? string.Empty;
        _readerNotice.IsVisible = readerNotice != null;
        if (_namedTheme?.ImportReport is { } report)
        {
            string summary = ThemeColorsText.ImportReportSummary(report);
            _importReportSummary.Text = summary;
            _importReportDetails.Text = ThemeColorsText.ImportReportDetails(report);
            AutomationProperties.SetName(_importReportExpander, summary);
            _importReportExpander.IsVisible = true;
        }
        else
        {
            _importReportSummary.Text = string.Empty;
            _importReportDetails.Text = string.Empty;
            _importReportExpander.IsVisible = false;
        }
        if (_namedTheme?.DualVariant == true)
            _intro.Text += " " + Texts.T("settings.userThemes.dualVariant");
        if (_namedTheme?.ReaderHint == true)
            _intro.Text += " " + Texts.T("settings.userThemes.readerHint");
        if (_namedTheme is { PackageMetadata: { } package } namedTheme)
        {
            _intro.Text += " " + Texts.T("settings.userThemes.packLicense", package.License);
            if (package.Author is { } author)
                _intro.Text += " " + Texts.T("settings.userThemes.packAuthor", author);
            _intro.Text += " " + Texts.T("settings.userThemes.packPreview");
            if (namedTheme.PackHasReferencedAssets)
                _intro.Text += " " + Texts.T("settings.userThemes.packAssetsStored");
        }
        if (_namedTheme?.Diagnostics is { Count: > 0 } diagnostics)
        {
            string paths = string.Join(", ", diagnostics.Select(issue => issue.TokenPath).Distinct(StringComparer.Ordinal).Take(4));
            _intro.Text += " " + Texts.T("settings.userThemes.importWarnings", diagnostics.Count, paths);
        }
        if (_fonts != null && _previewTypography != null && _fontNotices != null)
        {
            string language = Texts.Language;
            _preview.ShowFonts(_previewTypography(_theme), language);
            _alternatePreview?.ShowFonts(_previewTypography(_theme == ThemeTokenTheme.Dark ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark), language);
            string fontNotices = string.Join("\n", _fonts.Diagnostics(language).Select(issue =>
                Texts.T(ThemeColorsCatalog.FontDiagnosticKey(issue.Code) ?? "settings.userThemes.importSize", issue.TokenPath, issue.Message)));
            _fontNotices.Text = fontNotices;
            _fontNotices.IsVisible = fontNotices.Length != 0;
        }
        _nameLabel.Text = Texts.T("settings.userThemes.name");
        AutomationProperties.SetName(_name, _nameLabel.Text);
        _presetsLabel.Text = Texts.T("theme.colors.presets");
        _presetsHint.Text = Texts.T(_namedTheme == null ? "theme.colors.presetsHint" : "settings.userThemes.presetHint");
        AutomationProperties.SetName(_presetRow, _presetsLabel.Text);
        AutomationProperties.SetName(_variant, Texts.T("theme.colors.variantLabel"));
        _variant.SetItems(ThemeColorsText.VariantName(ThemeTokenTheme.Light), ThemeColorsText.VariantName(ThemeTokenTheme.Dark));
        foreach (PresetButton preset in _presets)
        {
            string name = ThemeColorsText.PresetName(preset.Preset.Id);
            preset.Caption.Text = name;
            string use = Texts.T("theme.accent.use", name);
            AutomationProperties.SetName(preset.Button, use);
            ToolTip.SetTip(preset.Button, use);
        }
        _apply.Content = Texts.T("theme.colors.apply");
        AutomationProperties.SetName(_apply, _apply.Content.ToString());
        _cancel.Content = Texts.T("action.cancel");
        AutomationProperties.SetName(_cancel, _cancel.Content.ToString());
        _try.Content = Texts.T("theme.colors.try");
        AutomationProperties.SetName(_try, _try.Content.ToString());
        ToolTip.SetTip(_try, Texts.T("theme.colors.tryHint"));
        AutomationProperties.SetHelpText(_try, Texts.T("theme.colors.tryHint"));
        ApplyStudioTexts();
        _resetAll.Content = Texts.T("theme.colors.resetAll");
        AutomationProperties.SetName(_resetAll, _resetAll.Content.ToString());
        ToolTip.SetTip(_resetAll, Texts.T("theme.colors.resetAll.hint"));
        AutomationProperties.SetHelpText(_resetAll, Texts.T("theme.colors.resetAll.hint"));
    }

    /// <summary>Shows the model: the rows and the preview of the chosen variant, the presets, and the footer.</summary>
    private void RefreshAll()
    {
        if (_closed) return;
        IReadOnlyList<ThemeRoleView> roles = _model.Roles(_theme);
        for (int index = 0; index < _rows.Count; index++) _rows[index].Refresh(roles[index]);
        _preview.Show(_model.Preview(_theme).Palette, ThemeColorsText.VariantName(_theme));
        if (_alternatePreview != null)
        {
            ThemeTokenTheme alternate = _theme == ThemeTokenTheme.Dark ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark;
            _alternatePreview.Show(_model.Preview(alternate).Palette, ThemeColorsText.VariantName(alternate));
        }
        ThemeAccentPreset? active = _model.ActivePreset;
        foreach (PresetButton preset in _presets)
        {
            preset.Light.Background = new SolidColorBrush(preset.Preset.For(ThemeTokenTheme.Light) ?? _model.BuiltInAccent(ThemeTokenTheme.Light));
            preset.Dark.Background = new SolidColorBrush(preset.Preset.For(ThemeTokenTheme.Dark) ?? _model.BuiltInAccent(ThemeTokenTheme.Dark));
            preset.Button.IsChecked = preset.Preset == active;
        }
        RefreshStudio();
        RefreshApplyState();
        _name.IsEnabled = !_busy;
        _presetRow.IsEnabled = !_busy;
        _variant.IsEnabled = !_busy;
        _try.IsEnabled = !_busy;
        _cancel.IsEnabled = !_busy;
        foreach (ThemeColorRow row in _rows) row.IsEnabled = !_busy;
        _resetAll.IsEnabled = (!_model.Draft.IsEmpty || StudioCanReset) && !_busy;
    }

    private void RefreshApplyState()
    {
        string? nameError = _namedTheme?.NameError?.Invoke(_name.Text);
        string? block = ThemeColorsText.BlockText(_model.Block) ?? (nameError == null ? null : Texts.T(nameError));
        _status.Text = block ?? string.Empty;
        _status.IsVisible = block != null;
        _apply.IsEnabled = !_busy && block == null && (_namedTheme?.NameError != null || _model.IsDirty || StudioDirty);
        ToolTip.SetTip(_apply, _apply.IsEnabled ? null : block);
        AutomationProperties.SetHelpText(_apply, block ?? string.Empty);
    }

    private async Task ApplyAsync()
    {
        if (_closed || _busy) return;
        RefreshApplyState();
        if (!_apply.IsEnabled) return;
        _busy = true;
        _error.Text = string.Empty;
        RefreshAll();
        ThemeColorOverrides? colors = _model.IsDirty || _namedTheme?.NameError != null ? _model.Draft : null;
        ThemeStudioEdit? dimensions = _studioDraft is { IsDirty: true } studio ? new(studio.Saved, studio.Draft) : null;
        try
        {
            await _commit(_name.Text, colors, dimensions);
            if (_closed) return;
            if (colors != null) _model.MarkSaved(colors);
            if (dimensions != null) _studioDraft!.MarkSaved(dimensions.Draft);
            _closeConfirmed = true;
            Close();
        }
        catch (ThemeFileException error) when (error.Diagnostic is { } diagnostic)
        {
            _error.Text = Texts.T(ThemeColorsCatalog.FontDiagnosticKey(diagnostic.Code) ?? "settings.userThemes.invalidToken", diagnostic.TokenPath);
        }
        catch (ThemeFileException error) when (error.Reason == ThemeFileError.TooLarge)
        {
            _error.Text = Texts.T("settings.userThemes.importSize");
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "The theme colors could not be saved.");
            _error.Text = Texts.T("theme.colors.saveFailed");
        }
        finally
        {
            _busy = false;
            if (!_closed) RefreshAll();
        }
    }

    /// <summary>Escape first closes an open picker, then takes back a hex entry that is no colour; false when neither is the case.</summary>
    private bool TryCancelLocal()
    {
        ThemeColorRow? open = _rows.FirstOrDefault(row => row.IsPickerOpen);
        if (open != null) { open.SetPickerOpen(false); return true; }
        ThemeColorRow? pending = _rows.FirstOrDefault(row => row.HasPendingInvalidText);
        if (pending == null) return false;
        pending.RestoreHex();
        return true;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.CloseReason != WindowCloseReason.WindowClosing)
        {
            // The owner closing or the app quitting never waits for this question; the draft is simply dropped.
            return;
        }
        // Apply closes the dialog itself once its commit has finished, while it still counts as busy: that close is confirmed and goes through.
        if (_closeConfirmed) return;
        if (_busy) { e.Cancel = true; return; }
        if (!_model.IsDirty && !StudioDirty && (_namedTheme?.NameError == null || _name.Text == _namedTheme.Name)) return;
        e.Cancel = true;
        if (!_asking) _ = AskBeforeDiscardingAsync();
    }

    private async Task AskBeforeDiscardingAsync()
    {
        _asking = true;
        try
        {
            string question = _namedTheme == null ? "theme.colors.discardQuestion" : "settings.userThemes.discardQuestion";
            bool discard = await DialogPrompt.ConfirmAsync(this, Title ?? string.Empty, Texts.T(question),
                Texts.T("dialog.discardChanges"), Texts.T("dialog.keepEditing"));
            if (discard && !_busy && !_closed) { _closeConfirmed = true; Close(); }
        }
        finally { _asking = false; }
    }
}
