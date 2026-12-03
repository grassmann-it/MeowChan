using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Styling;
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

    private UserTheme? SelectedUserTheme => _config.UserThemes.Find(SelectedTheme?.Value ?? _config.Theme);
    public bool HasSelectedUserTheme => SelectedUserTheme != null;
    public string ThemeColorsLabel => Texts.T("settings.themeColors.label");
    public string ThemeColorsHint => Texts.T(HasSelectedUserTheme ? UserThemeText + "editHint" : "settings.themeColors.hint");
    public string ThemeColorsOpenLabel => Texts.T(HasSelectedUserTheme ? UserThemeText + "edit" : "settings.themeColors.open");
    public string UserThemesLabel => Texts.T(UserThemeText + "label");
    public string UserThemesHint => Texts.T(UserThemeText + "hint");
    public string CreateThemeLabel => Texts.T(UserThemeText + (HasSelectedUserTheme ? "saveAs" : "create"));
    public string ImportThemeLabel => Texts.T(UserThemeText + "import");
    public string ExportThemeLabel => Texts.T(UserThemeText + "export");
    public string RemoveThemeLabel => Texts.T(UserThemeText + "remove");

    internal ThemeColorsDialog? ThemeColorsWindow => _themeColorsDialog;

    private void RefreshThemeChoices(string preference)
    {
        List<SettingsChoice> choices =
        [
            new(ThemePreference.Dark, Texts.T("theme.dark")),
            new(ThemePreference.Light, Texts.T("theme.light")),
            new(ThemePreference.System, Texts.T("r08d.settings.systemTheme")),
            new(ThemePreference.Sepia, Texts.T("theme.sepia"))
        ];
        choices.AddRange(_config.UserThemes.Themes.Select(theme => new SettingsChoice(theme.Preference, theme.Name)));
        ThemeChoices = choices.AsReadOnly();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThemeChoices)));
        SelectedTheme = ThemeChoices.FirstOrDefault(choice => choice.Value == preference) ?? ThemeChoices[0];
    }

    private void RaiseSelectedThemeActions() => Raise(new[]
    {
        nameof(HasSelectedUserTheme), nameof(ThemeColorsHint), nameof(ThemeColorsOpenLabel), nameof(CreateThemeLabel)
    });

    private void RaiseThemeEditorTextsChanged()
    {
        Raise(new[] { nameof(ThemeColorsLabel), nameof(UserThemesLabel), nameof(UserThemesHint),
            nameof(ImportThemeLabel), nameof(ExportThemeLabel), nameof(RemoveThemeLabel) });
        RaiseSelectedThemeActions();
    }

    private void EndThemeEditorLifetime()
    {
        Action? cancelPicker = _cancelThemeFilePicker;
        _cancelThemeFilePicker = null;
        cancelPicker?.Invoke();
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
        if (GetThemeDialogOwner() is not { } owner) return;
        if (SelectedUserTheme is { } theme)
        {
            var edit = new ThemeColorsDialog.NamedTheme(UserThemeText + "editTitle", theme.Name);
            await ShowNamedThemeDialogAsync(owner, theme.BaseTheme, theme.Overrides, edit, (_, draft) => SaveEditedThemeAsync(theme, draft));
            return;
        }

        ThemeConfiguratorModel model = new(_config.ThemeOverrides, BuiltInPalette);
        ThemeTokenTheme shown = SelectedBase(owner);
        bool forceTrialVariant = owner.ActualThemeVariant == ThemePreference.SepiaVariant || _config.ActiveUserTheme != null
            || shown != ThemeRuntime.Base(owner.ActualThemeVariant);
        ThemeColorsDialog dialog = new(model, shown, CommitThemeColorsAsync, ApplyTrialOverrides,
            forceTrialVariant ? ApplyTrialVariant : null);
        await ShowThemeDialogAsync(owner, dialog);
    }

    private async void OnCreateThemeClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (GetThemeDialogOwner() is not { } owner) return;
            UserTheme? copy = SelectedUserTheme;
            ThemeTokenTheme baseTheme = copy?.BaseTheme ?? SelectedBase(owner);
            ThemeColorOverrides colors = copy?.Overrides ?? SelectedBuiltInColors(baseTheme);
            string title = copy == null ? "createTitle" : "copyTitle";
            await ShowNewThemeAsync(owner, baseTheme, colors, title);
        }
        catch (Exception error)
        {
            Log.Warning(error, "The new theme dialog could not be opened.");
            ReportThemeError("settings.themeColors.openFailed");
        }
    }

    private async void OnImportThemeClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (GetThemeDialogOwner() is not { } owner) return;
            ThemeFileData? file = await PickThemeFileAsync(cancellation => ThemeFilePicker.ImportAsync(owner.StorageProvider,
                Texts.T(UserThemeText + "importTitle"), Texts.T(UserThemeText + "importFileType"), cancellation));
            if (file != null && !_isClosed && IsEditable)
            {
                if (file.Origin != null)
                    file = ExternalThemeContrast.Fit(file, BuiltInPalette(file.BaseTheme));
                await ShowNewThemeAsync(owner, file.BaseTheme, file.Overrides, "importTitle", file.Name, file.Origin, file.AdjustedForContrast);
            }
        }
        catch (OperationCanceledException) { }
        catch (ThemeFileException error)
        {
            ReportThemeError(UserThemeText + (error.Reason switch
            {
                ThemeFileError.UnsupportedVersion => "importVersion",
                ThemeFileError.TooLarge => "importSize",
                _ => "importFailed"
            }));
        }
        catch (Exception)
        {
            // Picker failures may include the user's file path.
            ReportThemeError(UserThemeText + "importFailed");
        }
    }

    private async void OnExportThemeClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (GetThemeDialogOwner() is not { } owner || SelectedUserTheme is not { } theme) return;
            bool exported = await PickThemeFileAsync(cancellation => ThemeFilePicker.ExportAsync(owner.StorageProvider, theme,
                ExportThemeLabel, Texts.T(UserThemeText + "fileType"), cancellation));
            if (exported && !_isClosed)
            {
                ClearThemeError();
                SetStatusMessage(UserThemeText + "exported");
            }
        }
        catch (OperationCanceledException) { }
        catch (ThemeExportUnsafeTargetException) { ReportThemeError(UserThemeText + "exportNeedsSafeTarget"); }
        catch (Exception) { ReportThemeError(UserThemeText + "exportFailed"); }
    }

    private async void OnRemoveThemeClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (GetThemeDialogOwner() is not { } owner || SelectedUserTheme is not { } theme) return;
            string label = Texts.T(UserThemeText + "removeConfirm");
            bool confirmed = await DialogPrompt.ConfirmAsync(owner, label, Texts.T(UserThemeText + "removeQuestion", theme.Name),
                label, Texts.T("action.cancel"), automationId: "RemoveUserTheme");
            if (!confirmed || _isClosed || !IsEditable) return;
            Config candidate = _config.Clone();
            if (candidate.Theme == theme.Preference)
                candidate.Theme = theme.BaseTheme == ThemeTokenTheme.Dark ? ThemePreference.Dark : ThemePreference.Light;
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

    private Window? GetThemeDialogOwner()
    {
        if (_themeColorsDialog is { } open) { open.Activate(); return null; }
        return IsEditable && !_isClosed ? TopLevel.GetTopLevel(this) as Window : null;
    }

    private ThemeTokenTheme SelectedBase(Window owner) => (SelectedTheme?.Value ?? _config.Theme) switch
    {
        ThemePreference.Dark => ThemeTokenTheme.Dark,
        ThemePreference.Light or ThemePreference.Sepia => ThemeTokenTheme.Light,
        ThemePreference.System when Application.Current?.PlatformSettings is { } system =>
            system.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light,
        _ => ThemeRuntime.Base(owner.ActualThemeVariant)
    };

    private ThemeColorOverrides SelectedBuiltInColors(ThemeTokenTheme baseTheme)
    {
        if ((SelectedTheme?.Value ?? _config.Theme) == ThemePreference.Sepia) return ThemeColorOverrides.Empty;
        ThemeTokenTheme other = baseTheme == ThemeTokenTheme.Dark ? ThemeTokenTheme.Light : ThemeTokenTheme.Dark;
        return _config.ThemeOverrides.ResetTheme(other);
    }

    private static ThemePaletteBase BuiltInPalette(ThemeTokenTheme theme) => ThemeRuntime.BaseOf(ThemeRuntime.Variant(theme))
        ?? throw new InvalidOperationException("The runtime theme palette is unavailable.");

    private Task ShowNewThemeAsync(Window owner, ThemeTokenTheme baseTheme, ThemeColorOverrides colors, string title,
        string? name = null, ThemeImportOrigin? importOrigin = null, bool adjustedForContrast = false)
    {
        var entry = new ThemeColorsDialog.NamedTheme(UserThemeText + title, name, NameError, importOrigin, adjustedForContrast);
        return ShowNamedThemeDialogAsync(owner, baseTheme, colors, entry, (draftName, draft) => SaveNewThemeAsync(draftName, baseTheme, draft));
    }

    private string? NameError(string? name) => _config.UserThemes.ValidateName(name) switch
    {
        UserThemeError.InvalidName => UserThemeText + "invalidName",
        UserThemeError.DuplicateName => UserThemeText + "duplicateName",
        _ => null
    };

    private Task ShowNamedThemeDialogAsync(Window owner, ThemeTokenTheme baseTheme, ThemeColorOverrides colors,
        ThemeColorsDialog.NamedTheme named, Func<string?, ThemeColorOverrides, Task> save)
    {
        ThemeConfiguratorModel model = new(colors, BuiltInPalette, baseTheme);
        ThemeColorsDialog dialog = new(model, baseTheme, save, named, ApplyTrialOverrides, ApplyTrialVariant);
        return ShowThemeDialogAsync(owner, dialog);
    }

    private async Task ShowThemeDialogAsync(Window owner, ThemeColorsDialog dialog)
    {
        _themeColorsDialog = dialog;
        try { await dialog.ShowDialog(owner); }
        finally { _themeColorsDialog = null; }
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
        if (trial == null) ThemeRuntime.ApplyOverrides(_config.EffectiveThemeOverrides);
        if (Application.Current is { } app)
            app.RequestedThemeVariant = trial is { } baseTheme ? ThemeRuntime.Variant(baseTheme) : ThemePreference.Variant(_config);
    });

    private async Task CommitThemeColorsAsync(ThemeColorOverrides draft)
    {
        EnsureThemeCanBeSaved();
        IsBusy = true;
        try
        {
            await ThemeColorsCommit.CommitAsync(_config, draft, _applySettings, _applySettingsPublishesConfig);
            ClearThemeError();
        }
        finally { IsBusy = false; }
    }

    private async Task SaveNewThemeAsync(string? name, ThemeTokenTheme baseTheme, ThemeColorOverrides colors)
    {
        Config candidate = _config.Clone();
        if (candidate.UserThemes.TryAdd(name, baseTheme, colors, out UserThemeLibrary library, out UserTheme? theme) != UserThemeError.None || theme == null)
            throw new InvalidOperationException("The theme name is no longer available.");
        candidate.UserThemes = library;
        candidate.Theme = theme.Preference;
        await CommitUserThemeSettingsAsync(candidate);
        if (!_isClosed) SetStatusMessage(UserThemeText + "saved");
    }

    private async Task SaveEditedThemeAsync(UserTheme theme, ThemeColorOverrides colors)
    {
        Config candidate = _config.Clone();
        candidate.UserThemes = candidate.UserThemes.Update(theme, colors);
        candidate.Theme = theme.Preference;
        await CommitUserThemeSettingsAsync(candidate);
        if (!_isClosed) SetStatusMessage(UserThemeText + "saved");
    }

    private void EnsureThemeCanBeSaved()
    {
        if (!IsEditable || _isClosed) throw new InvalidOperationException("The settings are busy or unavailable.");
    }

    // A theme dialog confirms its own changes. Its candidate is based on the saved profile, so it leaves other settings drafts intact.
    private async Task CommitUserThemeSettingsAsync(Config candidate)
    {
        EnsureThemeCanBeSaved();
        IsBusy = true;
        try
        {
            if (_applySettings == null) candidate.SaveConfig();
            else await _applySettings(candidate);
            if (!_applySettingsPublishesConfig)
            {
                _config.UserThemes = candidate.UserThemes;
                _config.Theme = candidate.Theme;
            }
            if (_isClosed) return;
            if (_applySettings == null) ApplyTrialVariant(null);
            RefreshThemeChoices(_config.Theme);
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
            (key.StartsWith(UserThemeText, StringComparison.Ordinal) || key == "settings.themeColors.openFailed")) SetErrorMessage(null);
    }
}
