using System;
using MeowChan.Desktop;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Views.Settings;
using Serilog;

namespace MeowChan;

public partial class SettingsEditor
{
    private const string UserThemeText = "settings.userThemes.";
    private ThemeColorsDialog? _themeColorsDialog;
    private Action? _cancelThemeFilePicker;
    private Flyout? _accentFlyout;
    private ThemeColorPicker? _accentPicker;
    private TextBlock? _accentFlyoutStatus;
    private Button? _accentFlyoutCancel;
    private Button? _accentFlyoutApply;
    private Color _accentSavedColor;
    private Color _accentDraftColor;
    private Color _accentBuiltInColor;
    private bool _accentIsCustom;
    private string _accentHex = string.Empty;
    private string _accentState = string.Empty;
    private string _accentContrast = string.Empty;

    private UserTheme? SelectedUserTheme => _config.UserThemes.Find(SelectedTheme?.Value ?? _config.Theme);
    private string ThemeSelection => SelectedTheme?.Value ?? _config.Theme;
    private bool IsSelectedThemeFixed => ThemePreference.IsFixedPalette(ThemeSelection);
    public bool HasSelectedUserTheme => SelectedUserTheme != null;
    public string AccentColorLabel => Texts.T("settings.accentColor.label");
    public string AccentColorHint => ThemeSelection == ThemePreference.Sepia
        ? Texts.T("settings.accentColor.fixedHint")
        : Texts.T("settings.accentColor.hint", AccentTargetName());
    public string AccentColorHex => _accentHex;
    public string AccentColorState => _accentState;
    public string AccentColorContrast => _accentContrast;
    public bool HasAccentColorContrast => _accentContrast.Length > 0;
    public string AccentColorButtonName => Texts.T("settings.accentColor.choose", AccentTargetName(), _accentHex);
    public bool CanEditAccentColor => CanCommit && ThemePreference.SupportsAccent(ThemeSelection);
    public bool CanUseSystemAccent => IsEditable && ThemePreference.SupportsAccent(ThemeSelection);
    public bool CanResetAccentColor => CanEditAccentColor && _accentIsCustom;
    public string ThemeColorsLabel => Texts.T("settings.themeColors.label");
    public string ThemeColorsHint => Texts.T(IsSelectedThemeFixed ? "settings.accentColor.fixedHint"
        : HasSelectedUserTheme ? UserThemeText + "editHint" : "settings.themeColors.hint");
    public bool CanOpenThemeColors => IsEditable && !IsSelectedThemeFixed;
    public string ThemeHint => Texts.T("settings.theme.hint");
    public string ThemeColorsOpenLabel => Texts.T(HasSelectedUserTheme ? UserThemeText + "edit" : "settings.themeColors.open");
    public string UserThemesLabel => Texts.T(UserThemeText + "label");
    public string UserThemesHint => Texts.T(UserThemeText + "hint");
    public string CreateThemeLabel => Texts.T(UserThemeText + (HasSelectedUserTheme ? "saveAs" : "create"));
    public string ImportThemeLabel => Texts.T(UserThemeText + "import");
    public bool CanImportDesktopTheme => DesktopThemeDiscovery.IsAvailable;
    public string ImportDesktopThemeLabel => Texts.T(UserThemeText + "importDesktop");
    public string ExportThemeLabel => SelectedUserTheme?.PackageId == null ? Texts.T(UserThemeText + "export") : ExportThemePackLabel;
    public string ExportThemePackLabel => Texts.T(UserThemeText + "exportPack");
    public bool CanPackageStandaloneTheme => SelectedUserTheme is { PackageId: null };
    public string RemoveThemeLabel => Texts.T(UserThemeText + "remove");

    private SettingsChoice? _selectedIconPack;
    public string IconPackLabel => Texts.T("settings.icons.label");
    public IReadOnlyList<SettingsChoice> IconPackChoices { get; private set; } = [];
    public SettingsChoice? SelectedIconPack
    {
        get => _selectedIconPack;
        set
        {
            if (value != null) SetField(ref _selectedIconPack, value, nameof(SelectedIconPack));
        }
    }

    internal static IReadOnlyList<SettingsChoice> BuildIconPackChoices(Config config)
    {
        List<SettingsChoice> choices =
        [
            new(IconRuntime.UseTheme, Texts.T("settings.icons.theme")),
            new(IconRuntime.Feather, Texts.T("settings.icons.feather"))
        ];
        choices.AddRange(config.UserThemes.Themes.Where(IconRuntime.HasPack)
            .DistinctBy(theme => theme.PackageId).Select(theme => new SettingsChoice(theme.PackageId!.Value.ToString("N"), theme.Name)));
        return choices.AsReadOnly();
    }

    private void RefreshIconPackChoices(string preference)
    {
        IconPackChoices = BuildIconPackChoices(_config);
        Raise([nameof(IconPackChoices), nameof(IconPackLabel)]);
        SelectedIconPack = IconPackChoices.FirstOrDefault(choice => choice.Value == preference) ?? IconPackChoices[0];
    }

    internal ThemeColorsDialog? ThemeColorsWindow => _themeColorsDialog;
    internal Flyout? AccentColorFlyout { get { EnsureAccentColorPicker(); return _accentFlyout; } }
    internal ThemeColorPicker? AccentColorPicker { get { EnsureAccentColorPicker(); return _accentPicker; } }
    internal Button? AccentColorApplyButton { get { EnsureAccentColorPicker(); return _accentFlyoutApply; } }
    internal TextBlock? AccentColorStatusText { get { EnsureAccentColorPicker(); return _accentFlyoutStatus; } }


    internal static IReadOnlyList<SettingsChoice> BuildThemeChoices(UserThemeLibrary library)
    {
        List<SettingsChoice> choices =
        [
            new(ThemePreference.Dark, Texts.T("theme.dark")),
            new(ThemePreference.DarkSoft, Texts.T("theme.darkSoft")),
            new(ThemePreference.Light, Texts.T("theme.light")),
            new(ThemePreference.Sepia, Texts.T("theme.sepia")),
            new(ThemePreference.System, Texts.T("r08d.settings.systemTheme"))
        ];
        if (!library.Themes.IsEmpty)
        {
            choices.Add(new(string.Empty, Texts.T(UserThemeText + "groupHeader"), IsHeader: true));
            choices.AddRange(library.Themes.Select(theme => new SettingsChoice(theme.Preference, theme.Name)));
        }
        return choices.AsReadOnly();
    }

    private void RefreshThemeChoices(string preference)
    {
        UserThemeLibrary library = _importedSettings is { ImportedSettings: { } fields } imported && fields.Contains(nameof(Config.UserThemes))
            ? imported.UserThemes : _config.UserThemes;
        ThemeChoices = BuildThemeChoices(library);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThemeChoices)));
        SelectedTheme = ThemeChoices.FirstOrDefault(choice => choice.Value == preference) ?? ThemeChoices[0];
        RefreshIconPackChoices(SelectedIconPack?.Value ?? _config.IconPreference);
        RefreshAccentColorDisplay();
    }

    private void RaiseSelectedThemeActions()
    {
        Raise(new[]
        {
            nameof(HasSelectedUserTheme), nameof(ThemeColorsHint), nameof(ThemeColorsOpenLabel), nameof(CreateThemeLabel),
            nameof(ExportThemeLabel), nameof(CanPackageStandaloneTheme), nameof(CanOpenThemeColors)
        });
        RefreshAccentColorDisplay();
    }

    private void RaiseThemeEditorTextsChanged()
    {
        Raise(new[] { nameof(AccentColorLabel), nameof(ThemeColorsLabel), nameof(UserThemesLabel), nameof(UserThemesHint),
            nameof(ImportThemeLabel), nameof(ImportDesktopThemeLabel), nameof(ExportThemeLabel), nameof(ExportThemePackLabel), nameof(RemoveThemeLabel) });
        RaiseSelectedThemeActions();
    }

    private void RaiseAccentColorEditability()
    {
        Raise(new[] { nameof(CanEditAccentColor), nameof(CanResetAccentColor), nameof(CanUseSystemAccent), nameof(CanOpenThemeColors) });
        if (_accentFlyoutApply != null && _accentFlyout?.IsOpen == true)
            OnAccentDraftChanged(_accentDraftColor);
    }

    private void InitializeAccentColorPicker()
    {
        AccentColorPickerButton.Click += OnAccentColorPickerButtonClick;
        ThemeRuntime.FollowApplied(this, () =>
        {
            if (!_isClosed) RefreshAccentColorDisplay();
        });
        RefreshAccentColorDisplay();
    }

    private void OnAccentColorPickerButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_isClosed || !CanEditAccentColor) return;
        EnsureAccentColorPicker();
    }

    private void EnsureAccentColorPicker()
    {
        if (_accentFlyout != null || _isClosed) return;
        _accentPicker = new ThemeColorPicker { ShowDoneButton = false };
        _accentFlyoutStatus = new TextBlock
        {
            Name = "AccentColorPickerStatus",
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            IsVisible = false,
            Classes = { "workspace-error" }
        };
        AutomationProperties.SetLiveSetting(_accentFlyoutStatus, AutomationLiveSetting.Assertive);
        ViewportToolTip.OpenAbove(_accentFlyoutStatus);
        Border statusSlot = new() { Child = _accentFlyoutStatus, HorizontalAlignment = HorizontalAlignment.Left };
        _accentFlyoutCancel = new Button { Name = "AccentColorPickerCancel" };
        _accentFlyoutApply = new Button { Name = "AccentColorPickerApply", Classes = { "primary" } };
        ToolTip.SetShowOnDisabled(_accentFlyoutApply, true);

        Grid footer = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        IReadOnlyList<Control> orderedFooter = DialogFooter.Order(_accentFlyoutApply, [_accentFlyoutCancel]);
        Grid.SetColumn(orderedFooter[0], 1);
        footer.Children.Add(orderedFooter[0]);
        Grid.SetColumn(orderedFooter[1], 2);
        footer.Children.Add(orderedFooter[1]);

        ScrollViewer scroll = new()
        {
            Content = _accentPicker,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid body = new() { RowDefinitions = new RowDefinitions("*,Auto,Auto"), RowSpacing = 8 };
        Grid.SetRow(statusSlot, 1);
        Grid.SetRow(footer, 2);
        body.Children.Add(scroll);
        body.Children.Add(statusSlot);
        body.Children.Add(footer);

        Rect popupArea = default;
        Point popupAnchor = default;
        Flyout flyout = new()
        {
            Placement = PlacementMode.Custom,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.None,
            Content = body,
            FlyoutPresenterClasses = { "theme-color-picker" },
            CustomPopupPlacementCallback = placement =>
            {
                // The in-window host uses top-level coordinates. The anchor stays at its opening
                // position, and the popup supplies the size of the styled, measured content.
                Size size = new Rect(placement.PopupSize).Deflate(placement.Deflate).Size;
                Point origin = new(
                    Math.Clamp(popupAnchor.X, popupArea.Left, Math.Max(popupArea.Left, popupArea.Right - size.Width)),
                    Math.Clamp(popupAnchor.Y, popupArea.Top, Math.Max(popupArea.Top, popupArea.Bottom - size.Height)));
                placement.AnchorRectangle = new Rect(origin, default(Size));
                placement.Anchor = PopupAnchor.TopLeft;
                placement.Gravity = PopupGravity.BottomRight;
                placement.Offset = new Point(placement.Deflate.Left, placement.Deflate.Top);
            }
        };
        flyout.Popup.ShouldUseOverlayLayer = true;
        _accentFlyout = flyout;

        _accentPicker.ColorChanged += (_, _) => OnAccentDraftChanged(_accentPicker.Color);
        _accentPicker.ResetRequested += (_, _) =>
        {
            _accentPicker.Color = _accentBuiltInColor;
            OnAccentDraftChanged(_accentBuiltInColor);
        };
        _accentFlyoutCancel.Click += (_, _) => _accentFlyout.Hide();
        _accentFlyoutApply.Click += OnApplyAccentColorClick;
        flyout.Opening += (_, e) =>
        {
            if (!CanEditAccentColor || flyout.Target is not { } target ||
                TopLevel.GetTopLevel(target) is not { } window ||
                target.TranslatePoint(new Point(0, target.Bounds.Height), window) is not { } anchor)
            {
                if (e is CancelEventArgs opening) opening.Cancel = true;
                return;
            }

            PrepareAccentFlyout();
            scroll.Offset = default;
            popupArea = new Rect(window.ClientSize).Deflate(new Thickness(WorkspaceMetrics.Space8));
            popupAnchor = anchor;
            SizeAccentFlyout((FlyoutPresenter)flyout.Popup.Child!, statusSlot, popupArea, anchor);
        };
        _accentFlyout.Opened += (_, _) => _accentPicker.FocusInitialControl();
        _accentFlyout.Closed += (_, _) =>
        {
            if (!_isClosed && AccentColorPickerButton.IsEffectivelyVisible) AccentColorPickerButton.Focus();
        };
        AccentColorPickerButton.Flyout = _accentFlyout;
        RefreshAccentColorDisplay();
    }

    private void SizeAccentFlyout(FlyoutPresenter presenter, Border statusSlot, Rect area, Point anchor)
    {
        const double preferredWidth = 360;
        const double minimumUsefulHeight = 384;
        double width = Math.Min(preferredWidth, area.Width);
        double lineHeight = this.TryFindResource("Workspace.LineHeight.Body", out object? resource) && resource is double height
            ? height : 18;
        _accentFlyoutStatus!.LineHeight = lineHeight;
        statusSlot.Height = lineHeight * _accentFlyoutStatus.MaxLines;
        // Leave room for the presenter's border, padding and shadow margin.
        double contentWidth = Math.Max(0, width - (preferredWidth - ThemeColorsMetrics.PickerWidth));
        _accentPicker!.Width = contentWidth;
        statusSlot.Width = contentWidth;

        ScrollViewer.SetVerticalScrollBarVisibility(presenter, ScrollBarVisibility.Disabled);
        presenter.Width = width;
        // The inner scroll viewer measures the picker at its full content height once the popup
        // is styled. The outer limit leaves the status and buttons outside the scrolling region.
        presenter.MaxHeight = Math.Min(area.Height, Math.Max(minimumUsefulHeight, area.Bottom - anchor.Y));
    }

    private string AccentTargetName() =>
        SelectedUserTheme is { } theme ? theme.Name : ThemeColorsText.VariantName(SelectedBase(TopLevel.GetTopLevel(this) as Window));

    private ThemeTokenTheme CurrentAccentTarget(out ThemeColorOverrides overrides)
    {
        if (SelectedUserTheme is { } theme)
        {
            overrides = theme.Overrides;
            return UserThemeBase(theme);
        }
        overrides = _config.ThemeOverrides;
        return SelectedBase(TopLevel.GetTopLevel(this) as Window);
    }

    private ThemeTokenTheme UserThemeBase(UserTheme theme)
    {
        if (!theme.FollowsSystem) return theme.BaseTheme;
        if (Application.Current?.PlatformSettings is { } system)
            return system.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
        return SelectedBase(TopLevel.GetTopLevel(this) as Window);
    }

    private static ThemePaletteBase? TryBuiltInPalette(ThemeTokenTheme theme)
    {
        if (ThemeRuntime.BaseOf(ThemeRuntime.Variant(theme)) is { } installed) return installed;
        if (Application.Current is { } app)
        {
            try { return ThemeRuntime.ReadBase(app.Styles, theme); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { }
        }
        return null;
    }

    private void RefreshAccentColorDisplay()
    {
        if (_isClosed) return;
        ThemeTokenTheme baseTheme = CurrentAccentTarget(out ThemeColorOverrides overrides);
        Color swatch = default;
        bool hasSwatch = false;
        if (IsSelectedThemeFixed)
        {
            string fixedTheme = ThemePreference.Normalize(SelectedTheme?.Value ?? _config.Theme);
            if (TryBuiltInPalette(baseTheme) is { } basis)
            {
                ThemePalette preset = WorkspaceThemePresets.BuildFixed(basis, fixedTheme);
                _accentBuiltInColor = preset.Colors["Workspace.Accent"];
                ThemePalette applied = fixedTheme == ThemePreference.DarkSoft
                    ? WorkspaceThemePresets.WithAccent(preset, overrides, null) : preset;
                swatch = applied.Colors["Workspace.Accent"];
                Color panel = applied.Colors["Workspace.OnAccent"];
                double ratio = ContrastRules.Contrast(ThemeColorMath.Format(swatch), ThemeColorMath.Format(panel));
                _accentSavedColor = swatch;
                _accentIsCustom = fixedTheme == ThemePreference.DarkSoft && overrides.For(baseTheme).ContainsKey("Workspace.Accent");
                _accentHex = ThemeColorMath.Format(swatch);
                _accentState = Texts.T(_accentIsCustom ? "theme.colors.state.custom" : "theme.colors.state.default");
                _accentContrast = ThemeColorsText.PickerContrast(ratio, ContrastGate.TextMinimum, isTextPair: true);
                hasSwatch = true;
            }
            else
            {
                _accentIsCustom = false;
                _accentHex = string.Empty;
                _accentState = string.Empty;
                _accentContrast = string.Empty;
            }
        }
        else if (TryBuiltInPalette(baseTheme) is { } basePalette)
        {
            ThemeConfiguratorModel model = new(overrides, variant => TryBuiltInPalette(variant) ?? basePalette, baseTheme);
            ThemeRoleView view = model.Role(baseTheme, ThemeUserColors.Accent);
            swatch = view.Color;
            _accentSavedColor = view.Color;
            _accentBuiltInColor = model.BuiltInAccent(baseTheme);
            _accentIsCustom = view.IsCustom;
            _accentHex = view.Hex;
            _accentState = ThemeColorsText.State(view);
            _accentContrast = ThemeColorsText.PickerContrast(view);
            hasSwatch = true;
        }
        else
        {
            _accentIsCustom = false;
            _accentHex = string.Empty;
            _accentState = string.Empty;
            _accentContrast = string.Empty;
        }

        if (AccentColorSwatch != null)
            AccentColorSwatch.Background = hasSwatch ? new SolidColorBrush(swatch) : null;
        if (AccentColorResetButton != null)
            IconButtons.Apply(AccentColorResetButton, "rotate-ccw", Texts.T("theme.colors.reset", ThemeColorsText.RoleName(ThemeUserColors.Accent)));
        if (AccentColorPickerButton != null)
            ToolTip.SetTip(AccentColorPickerButton, AccentColorButtonName);
        if (_accentPicker != null)
        {
            AutomationProperties.SetName(_accentPicker, Texts.T("theme.colors.picker.name", ThemeColorsText.RoleName(ThemeUserColors.Accent)));
            _accentPicker.ApplyTexts();
        }
        if (_accentFlyoutCancel != null)
        {
            string cancel = Texts.T("action.cancel");
            _accentFlyoutCancel.Content = cancel;
            AutomationProperties.SetName(_accentFlyoutCancel, cancel);
        }
        if (_accentFlyoutApply != null)
        {
            string apply = Texts.T("theme.colors.apply");
            _accentFlyoutApply.Content = apply;
            AutomationProperties.SetName(_accentFlyoutApply, apply);
        }
        if (_accentFlyout?.IsOpen == true)
            OnAccentDraftChanged(_accentDraftColor);
        Raise(new[]
        {
            nameof(AccentColorHint), nameof(AccentColorHex), nameof(AccentColorState),
            nameof(AccentColorContrast), nameof(HasAccentColorContrast), nameof(AccentColorButtonName),
            nameof(CanEditAccentColor), nameof(CanResetAccentColor), nameof(CanUseSystemAccent)
        });
    }

    private void PrepareAccentFlyout()
    {
        if (_accentPicker == null) return;
        RefreshAccentColorDisplay();
        ThemeTokenTheme baseTheme = CurrentAccentTarget(out _);
        _accentDraftColor = _accentSavedColor;
        _accentPicker.SetPalette(baseTheme);
        _accentPicker.Color = _accentSavedColor;
        OnAccentDraftChanged(_accentSavedColor);
    }

    private void OnAccentDraftChanged(Color color)
    {
        if (_accentPicker == null || _accentFlyoutStatus == null || _accentFlyoutApply == null) return;
        _accentDraftColor = Color.FromRgb(color.R, color.G, color.B);
        ThemeTokenTheme baseTheme = CurrentAccentTarget(out ThemeColorOverrides overrides);
        if (TryBuiltInPalette(baseTheme) is not { } basePalette)
        {
            _accentFlyoutApply.IsEnabled = false;
            return;
        }
        ThemeConfiguratorModel model = new(overrides, variant => TryBuiltInPalette(variant) ?? basePalette, baseTheme);
        model.SetRole(baseTheme, ThemeUserColors.Accent, _accentDraftColor);
        ThemeRoleView view = model.Role(baseTheme, ThemeUserColors.Accent);
        _accentPicker.SetPalette(baseTheme);
        _accentPicker.CanReset = view.IsCustom;
        _accentPicker.SetContrast(view);
        string? block = ThemeColorsText.BlockText(model.Block);
        _accentFlyoutStatus.Text = block ?? string.Empty;
        _accentFlyoutStatus.IsVisible = block != null;
        ToolTip.SetTip(_accentFlyoutStatus, block);
        _accentFlyoutApply.IsEnabled = CanEditAccentColor && block == null && _accentDraftColor != _accentSavedColor;
        ToolTip.SetTip(_accentFlyoutApply, _accentFlyoutApply.IsEnabled ? null : block);
        AutomationProperties.SetHelpText(_accentFlyoutApply, block ?? string.Empty);
    }

    private async void OnApplyAccentColorClick(object? sender, RoutedEventArgs e)
    {
        try { await ApplyAccentColorAsync(); }
        catch (Exception error)
        {
            Log.Warning(error, "The accent color could not be saved.");
            ReportThemeError("theme.colors.saveFailed");
        }
    }

    internal async Task ApplyAccentColorAsync()
    {
        if (_isClosed || !CanEditAccentColor) return;
        ThemeTokenTheme baseTheme = CurrentAccentTarget(out ThemeColorOverrides overrides);
        if (TryBuiltInPalette(baseTheme) is not { } basePalette) return;
        ThemeConfiguratorModel model = new(overrides, variant => TryBuiltInPalette(variant) ?? basePalette, baseTheme);
        model.SetRole(baseTheme, ThemeUserColors.Accent, _accentDraftColor);
        if (model.Block != null || !model.IsDirty) return;
        if (SelectedUserTheme is { } theme)
            await SaveEditedThemeAsync(theme, baseTheme, model.Draft);
        else
            await CommitThemeColorsAsync(model.Draft);
        if (!_isClosed)
        {
            _accentFlyout?.Hide();
            RefreshAccentColorDisplay();
        }
    }

    private async void OnResetAccentColorClick(object? sender, RoutedEventArgs e)
    {
        try { await ResetAccentColorAsync(); }
        catch (Exception error)
        {
            Log.Warning(error, "The accent color could not be reset.");
            ReportThemeError("theme.colors.saveFailed");
        }
    }

    internal async Task ResetAccentColorAsync()
    {
        if (_isClosed || !CanResetAccentColor) return;
        ThemeTokenTheme baseTheme = CurrentAccentTarget(out ThemeColorOverrides overrides);
        if (TryBuiltInPalette(baseTheme) is not { } basePalette) return;
        ThemeConfiguratorModel model = new(overrides, variant => TryBuiltInPalette(variant) ?? basePalette, baseTheme);
        if (!model.ResetRole(baseTheme, ThemeUserColors.Accent)) return;
        if (model.Block != null) return;
        if (SelectedUserTheme is { } theme)
            await SaveEditedThemeAsync(theme, baseTheme, model.Draft);
        else
            await CommitThemeColorsAsync(model.Draft);
        if (!_isClosed) RefreshAccentColorDisplay();
    }

    private void EndThemeEditorLifetime()
    {
        Action? cancelPicker = _cancelThemeFilePicker;
        _cancelThemeFilePicker = null;
        cancelPicker?.Invoke();
        EndMascotLifetime();
        _accentFlyout?.Hide();
        _themeColorsDialog?.CloseWithOwner();
    }

    private async void OnThemeColorsClick(object? sender, RoutedEventArgs e)
    {
        try { await OpenThemeColorsAsync(); }
        catch (Exception error)
        {
            Log.Warning(error, "The colour dialog could not be opened.");
            ReportThemeError("settings.themeColors.openFailed");
        }
    }

    private async Task OpenThemeColorsAsync()
    {
        if (!CanOpenThemeColors || GetThemeDialogOwner() is not { } owner) return;
        if (SelectedUserTheme is { } theme)
        {
            var edit = new ThemeColorsDialog.NamedTheme(UserThemeText + "editTitle", theme.Name, DualVariant: theme.FollowsSystem,
                ReaderHint: theme.Document?.Variants.Values.Any(layer => layer.Reader != null) == true, ReaderPaletteName: ActiveReaderPresetName());
            ThemeTokenTheme variant = UserThemeBase(theme);
            await ShowNamedThemeDialogAsync(owner, variant, theme.Overrides, edit,
                (_, draft, dimensions) => draft != null
                    ? SaveEditedThemeAsync(theme, variant, draft, dimensions)
                    : CommitThemeColorsAsync(null, dimensions), theme.Document, packageId: theme.PackageId);
            return;
        }

        ThemeConfiguratorModel model = new(_config.ThemeOverrides, BuiltInPalette, appearance: _config.PersonalAppearance);
        ThemeColorsDialog dialog = new(model, SelectedBase(owner), (_, draft, dimensions) => CommitThemeColorsAsync(draft, dimensions),
            null, ApplyTrialOverrides, ApplyTrialVariant, null, CreateStudioHost(), ActiveReaderPresetName());
        await ShowThemeDialogAsync(owner, dialog);
    }

    private async void OnCreateThemeClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (GetThemeDialogOwner() is not { } owner) return;
            UserTheme? copy = SelectedUserTheme;
            ThemeTokenTheme baseTheme = copy != null ? UserThemeBase(copy) : SelectedBase(owner);
            ThemeColorOverrides colors = copy?.Overrides ?? SelectedBuiltInColors(baseTheme);
            string title = copy == null ? "createTitle" : "copyTitle";
            await ShowNewThemeAsync(owner, baseTheme, colors, title, document: copy?.Document, packageId: copy?.PackageId);
        }
        catch (Exception error)
        {
            Log.Warning(error, "The new theme dialog could not be opened.");
            ReportThemeError("settings.themeColors.openFailed");
        }
    }

    private async void OnImportThemeClick(object? sender, RoutedEventArgs e)
    {
        if (GetThemeDialogOwner() is not { } owner) return;
        try
        {
            int limit = _config.GtkCssImportLimitKiB;
            // A file with several color schemes asks on the UI thread; the file itself is read off it.
            ThemeSchemeSelector chooseScheme = (names, _) => Dispatcher.UIThread.InvokeAsync(() => ThemeSchemeChoiceDialog.ChooseAsync(owner, names));
            ThemeFileData? file = await PickThemeFileAsync(cancellation => ThemeFilePicker.ImportAsync(owner.StorageProvider,
                Texts.T(UserThemeText + "importTitle"), Texts.T(UserThemeText + "importFileType"), cancellation, _config.ForeignThemeFileKiB, chooseScheme, limit, _config.ThemeLimits));
            if (file != null) await ReviewImportedThemeAsync(owner, file);
        }
        catch (OperationCanceledException) { }
        catch (ThemeFileException error)
        {
            if (error is { Reason: ThemeFileError.Invalid, Diagnostic: { } diagnostic })
            {
                ReportThemeDiagnostic(diagnostic);
                return;
            }
            await ShowThemeImportErrorAsync(owner, error.Reason);
        }
        catch (Exception)
        {
            // Picker failures may include the user's file path.
            ReportThemeError(UserThemeText + "importFailed");
        }
    }

    private async void OnImportDesktopThemeClick(object? sender, RoutedEventArgs e)
    {
        if (!CanImportDesktopTheme || GetThemeDialogOwner() is not { } owner) return;
        try
        {
            bool dark = Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark;
            var entries = await PickThemeFileAsync(cancellation => Task.Run(() =>
                DesktopThemeDiscovery.DiscoverCurrentAsync(dark, cancellation), cancellation));
            if (_isClosed || !CanCommit) return;
            if (entries.Count == 0)
            {
                await ShowThemeImportNoticeAsync(owner, "importDesktopEmpty", "NoDesktopThemes");
                return;
            }

            var entry = await ChooseDesktopThemeAsync(owner, entries);
            if (entry == null || _isClosed || !CanCommit) return;
            int limit = _config.GtkCssImportLimitKiB;
            ThemeFileData file = await PickThemeFileAsync(cancellation => Task.Run(() =>
                DesktopThemeDiscovery.ReadAsync(entry, limit, cancellation), cancellation));
            await ReviewImportedThemeAsync(owner, file);
        }
        catch (OperationCanceledException) { }
        catch (ThemeFileException error) { await ShowThemeImportErrorAsync(owner, error.Reason); }
        catch (Exception)
        {
            // Desktop discovery failures may contain local paths.
            ReportThemeError(UserThemeText + "importFailed");
        }
    }

    private static Task<DesktopThemeDiscovery.Entry?> ChooseDesktopThemeAsync(Window owner, IReadOnlyList<DesktopThemeDiscovery.Entry> entries)
    {
        string title = Texts.T(UserThemeText + "importDesktopTitle");
        Window dialog = DialogWindow.Create(title, DialogSize.S, modal: true, heightToContent: true);
        ComboBox list = new() { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        list.ItemsSource = entries.Select(entry =>
        {
            string label = $"{entry.Name} · {entry.Format.ToString().ToUpperInvariant()}";
            return entry.Active ? Texts.T(UserThemeText + "importDesktopActive", label) : label;
        }).ToArray();
        list.SelectedIndex = 0;
        AutomationProperties.SetName(list, title);
        AutomationProperties.SetAutomationId(list, "DesktopThemeChoices");
        Button cancel = new() { Content = Texts.T("action.cancel") };
        Button preview = new() { Content = Texts.T(UserThemeText + "importDesktopPreview"), Classes = { "primary" }, IsDefault = true };
        StackPanel body = new()
        {
            [!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogBody"),
            Children = { list }
        };
        DialogWindow.Frame(dialog, DialogFrame.Build(header: null, body, DialogFooter.Build(preview, [cancel])), modal: true);
        preview.Click += (_, _) =>
        {
            if (list.SelectedIndex >= 0) dialog.Close(entries[list.SelectedIndex]);
        };
        cancel.Click += (_, _) => dialog.Close(null);
        dialog.Opened += (_, _) => list.Focus();
        DialogEscape.Attach(dialog);
        return dialog.ShowDialog<DesktopThemeDiscovery.Entry?>(owner);
    }

    private Task ShowThemeImportErrorAsync(Window owner, ThemeFileError error)
    {
        if (_isClosed) return Task.CompletedTask;
        if (error == ThemeFileError.GtkResources)
            return ShowThemeImportNoticeAsync(owner, "importGtkResources", "GtkThemeResources");
        ReportThemeError(UserThemeText + (error switch
        {
            ThemeFileError.UnsupportedVersion => "importVersion",
            ThemeFileError.TooLarge => "importSize",
            _ => "importFailed"
        }));
        return Task.CompletedTask;
    }

    private static Task ShowThemeImportNoticeAsync(Window owner, string key, string automationId) =>
        DialogPrompt.BuildNotice(Texts.T(UserThemeText + "importTitle"), Texts.T(UserThemeText + key),
            Texts.T("action.close"), automationId).ShowDialog(owner);

    internal async Task ReviewImportedThemeAsync(Window owner, ThemeFileData file)
    {
        if (_isClosed || !CanCommit) return;
        if (file.Origin != null)
            file = ExternalThemeContrast.Fit(file, BuiltInPalette(file.BaseTheme));
        IReadOnlyList<ThemeTokenDiagnostic> notices = file.Diagnostics;
        if (file.Document is { } document)
        {
            if (file.Pack == null && ThemeFontValidator.Slots(document).Any())
            {
                ReportThemeError(UserThemeText + "fontRequiresPack");
                return;
            }
            ThemeResolution resolution = ThemeResolver.Resolve(document, BuiltInPalette);
            if (!resolution.Accepted)
            {
                ReportThemeDiagnostic(resolution.Diagnostics.First(issue => issue.Severity == ThemeTokenDiagnosticSeverity.Error));
                return;
            }
            notices = notices.Concat(resolution.Diagnostics).ToArray();
        }
        await ShowNewThemeAsync(owner, file.BaseTheme, file.Overrides, "importTitle", file.Name, file.Origin,
            file.AdjustedForContrast, file.Document, notices, pack: file.Pack, importReport: file.ImportReport);
    }

    private void OnExportThemeClick(object? sender, RoutedEventArgs e) => ExportSelectedTheme(asPack: SelectedUserTheme?.PackageId != null);

    private void OnExportThemePackClick(object? sender, RoutedEventArgs e) => ExportSelectedTheme(asPack: true);

    private async void ExportSelectedTheme(bool asPack)
    {
        try
        {
            if (GetThemeDialogOwner(requiresCommit: false) is not { } owner || SelectedUserTheme is not { } theme) return;
            bool exported;
            if (asPack)
            {
                string? license = theme.Document?.Meta.License;
                if (!UserThemeLibrary.IsPackLicense(license)) license = await AskForThemePackLicenseAsync(owner);
                if (license == null || _isClosed || !IsEditable) return;
                exported = await PickThemeFileAsync(cancellation => ThemeFilePicker.ExportPackAsync(owner.StorageProvider, theme,
                    _config.ProfileDirectory ?? Config.GetConfigDirectory(), ExportThemePackLabel, license, _config.ThemeLimits, cancellation));
            }
            else
            {
                exported = await PickThemeFileAsync(cancellation => ThemeFilePicker.ExportAsync(owner.StorageProvider, theme,
                    ExportThemeLabel, Texts.T(UserThemeText + "fileType"), cancellation));
            }
            if (exported && !_isClosed)
            {
                ClearThemeError();
                SetStatusMessage(UserThemeText + "exported");
            }
        }
        catch (OperationCanceledException) { }
        catch (UnsafeFilePickerExportTargetException) { ReportThemeError(UserThemeText + "exportNeedsSafeTarget"); }
        catch (ThemeFileException error) when (error.Reason == ThemeFileError.TooLarge) { ReportThemeError(UserThemeText + "exportPackSize"); }
        catch (ThemeFileException error) when (error.Diagnostic is { } diagnostic) { ReportThemeDiagnostic(diagnostic); }
        catch (Exception) { ReportThemeError(UserThemeText + "exportFailed"); }
    }

    private Task<string?> AskForThemePackLicenseAsync(Window owner)
    {
        Window dialog = DialogWindow.Create(ExportThemePackLabel, DialogSize.S, modal: true, heightToContent: true);
        TextBlock label = new() { Text = Texts.T(UserThemeText + "packLicensePrompt"), TextWrapping = TextWrapping.Wrap };
        TextBox input = new() { Name = "ThemePackLicense", MaxLength = DesignTokenBounds.MaxMetadataLength };
        AutomationProperties.SetLabeledBy(input, label);
        Button accept = new() { Content = ExportThemePackLabel, IsEnabled = false, Classes = { "primary" } };
        Button cancel = new() { Content = Texts.T("action.cancel") };
        StackPanel body = new()
        {
            [!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogBody"),
            Spacing = 8,
            Children = { label, input }
        };
        DialogWindow.Frame(dialog, DialogFrame.Build(header: null, body, DialogFooter.Build(accept, [cancel])), modal: true);
        input.TextChanged += (_, _) => accept.IsEnabled = UserThemeLibrary.IsPackLicense(input.Text?.Trim());
        accept.Click += (_, _) => dialog.Close(input.Text?.Trim());
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => input.Focus();
        DialogEscape.Attach(dialog);
        return dialog.ShowDialog<string?>(owner);
    }

    private async void OnRemoveThemeClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (GetThemeDialogOwner() is not { } owner || SelectedUserTheme is not { } theme) return;
            string label = Texts.T(UserThemeText + "removeConfirm");
            bool confirmed = await DialogPrompt.ConfirmAsync(owner, label, Texts.T(UserThemeText + "removeQuestion", theme.Name),
                label, Texts.T("action.cancel"), automationId: "RemoveUserTheme");
            if (!confirmed || _isClosed || !CanCommit) return;
            Config candidate = _config.Clone();
            if (candidate.Theme == theme.Preference)
                candidate.Theme = UserThemeBase(theme) == ThemeTokenTheme.Dark ? ThemePreference.Dark : ThemePreference.Light;
            candidate.UserThemes = candidate.UserThemes.Remove(theme);
            await CommitUserThemeSettingsAsync(candidate);
            if (!_isClosed && ThemeInput.IsEffectivelyVisible) ThemeInput.Focus();
        }
        catch (Exception error)
        {
            Log.Warning(error, "The user theme could not be removed.");
            ReportThemeError(UserThemeText + "removeFailed");
        }
    }

    private Window? GetThemeDialogOwner(bool requiresCommit = true)
    {
        if (_themeColorsDialog is { } open) { open.Activate(); return null; }
        bool allowed = requiresCommit ? CanCommit : IsEditable;
        return allowed && !_isClosed ? TopLevel.GetTopLevel(this) as Window : null;
    }

    private ThemeTokenTheme SelectedBase(Window? owner) => (SelectedTheme?.Value ?? _config.Theme) switch
    {
        ThemePreference.Dark or ThemePreference.DarkSoft => ThemeTokenTheme.Dark,
        ThemePreference.Light or ThemePreference.Sepia => ThemeTokenTheme.Light,
        ThemePreference.System when Application.Current?.PlatformSettings is { } system =>
            system.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light,
        _ => owner != null && owner.ActualThemeVariant != ThemeVariant.Default
            ? ThemeRuntime.Base(owner.ActualThemeVariant)
            : ActualThemeVariant == ThemeVariant.Dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light
    };

    private ThemeColorOverrides SelectedBuiltInColors(ThemeTokenTheme baseTheme)
    {
        if (ThemePreference.IsFixedPalette(SelectedTheme?.Value ?? _config.Theme)) return ThemeColorOverrides.Empty;
        ThemeTokenTheme other = baseTheme == ThemeTokenTheme.Dark ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark;
        return _config.ThemeOverrides.ResetTheme(other);
    }

    private static ThemePaletteBase BuiltInPalette(ThemeTokenTheme theme) => ThemeRuntime.BaseOf(ThemeRuntime.Variant(theme))
        ?? throw new InvalidOperationException("The runtime theme palette is unavailable.");

    private string? ActiveReaderPresetName()
    {
        string current = ReaderPalette.Normalize(SelectedReaderColorScheme?.Value ?? _config.ReaderColorScheme);
        return current == ReaderPalette.AppTheme ? null : current;
    }

    private Task ShowNewThemeAsync(Window owner, ThemeTokenTheme baseTheme, ThemeColorOverrides colors, string title,
        string? name = null, ThemeImportOrigin? importOrigin = null, bool adjustedForContrast = false,
        ThemeTokenDocument? document = null, IReadOnlyList<ThemeTokenDiagnostic>? diagnostics = null,
        ThemePack? pack = null, Guid? packageId = null, ThemeImportReport? importReport = null)
    {
        var entry = new ThemeColorsDialog.NamedTheme(UserThemeText + title, name, NameError, importOrigin, adjustedForContrast,
            document?.Variants.Count == 2, document?.Variants.Values.Any(layer => layer.Reader != null) == true, diagnostics,
            pack?.Theme.Document?.Meta, pack?.HasReferencedAssets == true, importReport, ActiveReaderPresetName());
        return ShowNamedThemeDialogAsync(owner, baseTheme, colors, entry,
            (draftName, draft, dimensions) => SaveNewThemeAsync(draftName, baseTheme, draft!, document, dimensions, pack, packageId), document, pack, packageId);
    }

    private string? NameError(string? name) => _config.UserThemes.ValidateName(name) switch
    {
        UserThemeError.InvalidName => UserThemeText + "invalidName",
        UserThemeError.DuplicateName => UserThemeText + "duplicateName",
        _ => null
    };

    private async Task ShowNamedThemeDialogAsync(Window owner, ThemeTokenTheme baseTheme, ThemeColorOverrides colors,
        ThemeColorsDialog.NamedTheme named, Func<string?, ThemeColorOverrides?, ThemeStudioEdit?, Task> save, ThemeTokenDocument? document = null,
        ThemePack? pack = null, Guid? packageId = null)
    {
        ThemeConfiguratorModel model = new(colors, BuiltInPalette, baseTheme, _config.PersonalAppearance);
        ThemeFontCollection? fonts = null;
        if (document != null && ThemeFontValidator.Slots(document).Any())
        {
            if (pack != null)
                fonts = ThemeFontCollection.Open(document, _config.ThemeLimits, (name, _) => pack.Files.GetValueOrDefault(name), preview: true);
            else if (packageId is { } id && _config.ProfileDirectory is { } profile)
                fonts = ThemeFontCollection.Open(document, _config.ThemeLimits,
                    (name, ceiling) => ThemePackStore.ReadOptionalAsset(profile, id, name, ceiling), preview: true, fromStore: true);
        }
        bool PreviewDocument(ThemeColorOverrides draft)
        {
            bool accepted = false;
            MotionPolicy.WhileThemeChanges(() => accepted = ThemeRuntime.TryApplyConfiguration(
                document!.WithColors(baseTheme, draft), draft, _config, out _, _trialPersonal, previewFonts: fonts));
            return accepted;
        }
        bool packagePreview = named.PackageMetadata != null;
        TypographyTokens Typography(ThemeTokenTheme variant) =>
            ThemeTokenResolver.Resolve(document, variant, _config.PersonalDesignTokens, fonts: fonts).Tokens?.Typography
            ?? DesignTokenCatalog.BuiltIn(variant).Typography;
        try
        {
            ThemeColorsDialog dialog = new(model, baseTheme, save, named, packagePreview ? null : ApplyTrialOverrides,
                packagePreview ? null : ApplyTrialVariant, document == null || packagePreview ? null : PreviewDocument,
                CreateStudioHost(), fonts: fonts, previewTypography: fonts == null ? null : Typography);
            await ShowThemeDialogAsync(owner, dialog);
        }
        finally { fonts?.Close(); }
    }

    private async Task ShowThemeDialogAsync(Window owner, ThemeColorsDialog dialog)
    {
        _themeColorsDialog = dialog;
        try { await dialog.ShowDialog(owner); }
        finally
        {
            _themeColorsDialog = null;
            _trialPersonal = null;
        }
    }

    private async Task<T> PickThemeFileAsync<T>(Func<CancellationToken, Task<T>> picker)
    {
        using AsyncCancellationLink cancellation = new();
        _cancelThemeFilePicker = cancellation.RequestCancellation;
        try
        {
            IsBusy = true;
            return await picker(cancellation.Token);
        }
        finally
        {
            _cancelThemeFilePicker = null;
            IsBusy = false;
        }
    }

    private static void ApplyTrialOverrides(ThemeColorOverrides overrides) =>
        MotionPolicy.WhileThemeChanges(() => ThemeRuntime.ApplyOverrides(overrides));

    private void ApplyTrialVariant(ThemeTokenTheme? trial) => MotionPolicy.WhileThemeChanges(() =>
    {
        if (trial == null && !ThemeRuntime.TryApplyConfiguration(_config, out _)) return;
        if (Application.Current is { } app)
            app.RequestedThemeVariant = trial is { } baseTheme ? ThemeRuntime.Variant(baseTheme) : ThemePreference.Variant(_config);
    });

    private async Task CommitThemeColorsAsync(ThemeColorOverrides? draft, ThemeStudioEdit? dimensions = null)
    {
        EnsureThemeCanBeSaved();
        IsBusy = true;
        try
        {
            ThemeStudioDimensions before = ThemeStudioDimensions.From(_config);
            await ThemeColorsCommit.CommitAsync(_config, draft, _applySettings, _applySettingsPublishesConfig, dimensions);
            if (_isClosed) return;
            if (draft != null) RefreshAccentColorDisplay();
            if (dimensions != null) SyncStudioDraftsFromConfig(before);
            ClearThemeError();
        }
        finally { IsBusy = false; }
    }

    private async Task SaveNewThemeAsync(string? name, ThemeTokenTheme baseTheme, ThemeColorOverrides colors,
        ThemeTokenDocument? document, ThemeStudioEdit? dimensions, ThemePack? pack, Guid? packageId)
    {
        Config candidate = _config.Clone();
        if (pack != null)
        {
            candidate.PendingThemePack = new PendingThemePack(Guid.NewGuid(), pack);
            packageId = candidate.PendingThemePack.Id;
        }
        if (candidate.UserThemes.TryAdd(name, baseTheme, colors, out UserThemeLibrary library, out UserTheme? theme, document, packageId)
            != UserThemeError.None || theme == null)
            throw new InvalidOperationException("The theme name is no longer available.");
        ValidateDocument(theme.Document);
        candidate.UserThemes = library;
        candidate.Theme = theme.Preference;
        await CommitNamedThemeAsync(candidate, dimensions);
        if (!_isClosed) SetStatusMessage(UserThemeText + "saved");
    }

    private async Task SaveEditedThemeAsync(UserTheme theme, ThemeTokenTheme baseTheme, ThemeColorOverrides colors,
        ThemeStudioEdit? dimensions = null)
    {
        Config candidate = _config.Clone();
        candidate.UserThemes = candidate.UserThemes.Update(theme, colors, baseTheme);
        ValidateDocument(candidate.UserThemes.Find(theme.Preference)?.Document);
        candidate.Theme = theme.Preference;
        await CommitNamedThemeAsync(candidate, dimensions);
        if (!_isClosed) SetStatusMessage(UserThemeText + "saved");
    }

    private static void ValidateDocument(ThemeTokenDocument? document)
    {
        if (document == null) return;
        ThemeResolution resolution = ThemeResolver.Resolve(document, BuiltInPalette);
        if (!resolution.Accepted)
            throw new ThemeFileException(ThemeFileError.Invalid, resolution.Diagnostics.First(issue => issue.Severity == ThemeTokenDiagnosticSeverity.Error));
    }

    private void ReportThemeDiagnostic(ThemeTokenDiagnostic issue)
    {
        if (_isClosed) return;
        ErrorDetails = null;
        if (issue.Range is { } range)
            SetErrorMessage(UserThemeText + "tokenRange", issue.TokenPath, range.Value, range.Minimum, range.Maximum);
        else SetErrorMessage(ThemeColorsCatalog.FontDiagnosticKey(issue.Code) ?? UserThemeText + "invalidToken", issue.TokenPath);
    }

    private void EnsureThemeCanBeSaved()
    {
        if (!CanCommit || _isClosed) throw new InvalidOperationException("The settings are busy or unavailable.");
    }

    private Task CommitUserThemeSettingsAsync(Config candidate) => CommitNamedThemeAsync(candidate, null);

    // Theme changes start from the saved profile so unrelated settings drafts remain intact.
    private async Task CommitNamedThemeAsync(Config candidate, ThemeStudioEdit? dimensions)
    {
        EnsureThemeCanBeSaved();
        IsBusy = true;
        try
        {
            ThemeStudioDimensions before = ThemeStudioDimensions.From(_config);
            await ThemeColorsCommit.CommitCandidateAsync(_config, candidate, _applySettings, _applySettingsPublishesConfig,
                dimensions, userThemeChanged: true);
            if (_isClosed) return;
            if (_applySettings == null) ApplyTrialVariant(null);
            RefreshThemeChoices(_config.Theme);
            if (dimensions != null) SyncStudioDraftsFromConfig(before);
            ClearThemeError();
        }
        finally { IsBusy = false; }
    }

    private void ReportThemeError(string key)
    {
        if (_isClosed) return;
        ErrorDetails = null;
        SetErrorMessage(key);
    }

    private void ClearThemeError()
    {
        if (!_isClosed && _errorMessageState?.Key is { } key &&
            (key.StartsWith(UserThemeText, StringComparison.Ordinal) || key is "settings.themeColors.openFailed" or "theme.colors.saveFailed")) SetErrorMessage(null);
    }
}
