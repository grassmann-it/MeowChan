using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private string _ytDlpExecutablePath = string.Empty;
    private decimal? _ytDlpSocketTimeoutSeconds = Config.YtDlpSocketTimeoutSecondsDefault;

    public string YtDlpExecutablePath
    {
        get => _ytDlpExecutablePath;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_ytDlpExecutablePath, next, StringComparison.Ordinal)) return;
            SetField(ref _ytDlpExecutablePath, next, nameof(YtDlpExecutablePath));
            ClearYtDlpPathError();
        }
    }

    public decimal? YtDlpSocketTimeoutSeconds
    {
        get => _ytDlpSocketTimeoutSeconds;
        set => SetField(ref _ytDlpSocketTimeoutSeconds, value, nameof(YtDlpSocketTimeoutSeconds));
    }

    public decimal YtDlpSocketTimeoutSecondsMinimum => Config.YtDlpSocketTimeoutSecondsMinimum;
    public decimal YtDlpSocketTimeoutSecondsMaximum => Config.YtDlpSocketTimeoutSecondsMaximum;

    public string YtDlpExecutablePathLabel => Texts.T("ytdlp.settings.path");
    public string YtDlpExecutablePathHint => Texts.T("ytdlp.settings.path.hint");
    public string YtDlpExecutablePathPlaceholder => Texts.T("ytdlp.settings.path.placeholder");
    public string YtDlpExecutablePathHelp => FieldHelp(nameof(YtDlpExecutablePathInput), YtDlpExecutablePathHint);
    public string YtDlpChooseToolLabel => Texts.T("ytdlp.chooseTool");

    public string YtDlpSocketTimeoutSecondsLabel => Texts.T("ytdlp.settings.socketTimeout");
    public string YtDlpSocketTimeoutSecondsHint => Texts.T("ytdlp.settings.socketTimeout.hint",
        Config.YtDlpSocketTimeoutSecondsDefault, Config.YtDlpSocketTimeoutSecondsMinimum, Config.YtDlpSocketTimeoutSecondsMaximum);
    public string YtDlpSocketTimeoutSecondsHelp => FieldHelp(nameof(YtDlpSocketTimeoutSecondsInput),
        Texts.T("settings.unitSeconds") + ". " + YtDlpSocketTimeoutSecondsHint);

    private void LoadYtDlpDraft(Config config)
    {
        YtDlpExecutablePath = config.YtDlpExecutablePath ?? string.Empty;
        ClearYtDlpPathError();
        YtDlpSocketTimeoutSeconds = config.YtDlpSocketTimeoutSeconds;
        ResetNumber(YtDlpSocketTimeoutSecondsInput, config.YtDlpSocketTimeoutSeconds);
    }

    private void ApplyYtDlpDraft(Config candidate)
    {
        candidate.YtDlpExecutablePath = Config.NormalizeYtDlpExecutablePath(YtDlpExecutablePath);
        candidate.YtDlpSocketTimeoutSeconds = GetInteger(YtDlpSocketTimeoutSeconds, YtDlpSocketTimeoutSecondsLabel,
            Config.YtDlpSocketTimeoutSecondsMinimum, Config.YtDlpSocketTimeoutSecondsMaximum);
    }

    private bool ValidateYtDlpPath(bool focusError = true)
    {
        string? normalized = Config.NormalizeYtDlpExecutablePath(YtDlpExecutablePath);
        if (Config.IsValidYtDlpExecutablePathSetting(normalized))
        {
            ClearYtDlpPathError();
            return true;
        }
        static string Message() => Texts.T("ytdlp.settings.path.invalid");
        YtDlpExecutablePathInputError.Text = Message();
        YtDlpExecutablePathInputError.IsVisible = true;
        SetFieldErrorHelp(YtDlpExecutablePathInput, Message);
        _firstInvalidInput ??= YtDlpExecutablePathInput;
        return FinishFieldValidation(focusError);
    }

    private void ClearYtDlpPathError()
    {
        if (YtDlpExecutablePathInputError == null) return;
        bool hadError = YtDlpExecutablePathInputError.IsVisible || !string.IsNullOrEmpty(YtDlpExecutablePathInputError.Text);
        YtDlpExecutablePathInputError.IsVisible = false;
        YtDlpExecutablePathInputError.Text = null;
        bool removedHelp = _fieldHelpErrors.Remove(nameof(YtDlpExecutablePathInput));
        if (removedHelp) NotifyYtDlpHelpChanged();
        if (_firstInvalidInput == YtDlpExecutablePathInput) _firstInvalidInput = null;
        if ((hadError || removedHelp) && _errorMessageState?.Key == "settings.notSaved"
            && _fieldHelpErrors.Count == 0 && !GallerySlideshowSecondsInputError.IsVisible)
            SetErrorMessage(null);
    }

    private void ResetYtDlpDraft(Config defaults)
    {
        YtDlpExecutablePath = defaults.YtDlpExecutablePath ?? string.Empty;
        ClearYtDlpPathError();
        YtDlpSocketTimeoutSeconds = defaults.YtDlpSocketTimeoutSeconds;
        ResetGroupNumber(YtDlpSocketTimeoutSecondsInput, defaults.YtDlpSocketTimeoutSeconds);
    }

    internal void RefreshConfirmedYtDlpExecutablePath()
    {
        if (_isClosed) return;
        YtDlpExecutablePath = _config.YtDlpExecutablePath ?? string.Empty;
        ClearYtDlpPathError();
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> YtDlpNumericFields()
    {
        yield return (YtDlpSocketTimeoutSecondsInput, YtDlpSocketTimeoutSeconds, YtDlpSocketTimeoutSecondsLabel,
            Texts.T("settings.unitSeconds"), Config.YtDlpSocketTimeoutSecondsMinimum, Config.YtDlpSocketTimeoutSecondsMaximum, true);
    }

    private void NotifyYtDlpHelpChanged() => Raise([nameof(YtDlpExecutablePathHelp), nameof(YtDlpSocketTimeoutSecondsHelp)]);

    private void RefreshYtDlpLabels()
    {
        Raise([
            nameof(YtDlpExecutablePathLabel),
            nameof(YtDlpExecutablePathHint),
            nameof(YtDlpExecutablePathPlaceholder),
            nameof(YtDlpChooseToolLabel),
            nameof(YtDlpSocketTimeoutSecondsLabel),
            nameof(YtDlpSocketTimeoutSecondsHint),
        ]);
        NotifyYtDlpHelpChanged();
    }

    private async void OnBrowseYtDlpExecutableClick(object? sender, RoutedEventArgs e)
    {
        if (IsBusy || !CanEditDraft || _isClosed) return;
        long pickerRevision = _draftRevision;
        bool restorePickerFocus = false;
        IsBusy = true;
        SetErrorMessage(null);
        SetStatusMessage(null);
        try
        {
            IStorageProvider? provider = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (provider == null || !provider.CanOpen)
            {
                SetErrorMessage("settings.pickerUnavailable");
                return;
            }
            IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Texts.T("ytdlp.chooseTool.title"),
                AllowMultiple = false
            });
            string? picked;
            bool cancelled;
            try
            {
                cancelled = files.Count == 0;
                picked = cancelled ? null : files[0].TryGetLocalPath();
            }
            finally
            {
                foreach (IStorageFile file in files) file.Dispose();
            }
            if (_isClosed || !CanEditDraft || pickerRevision != _draftRevision) return;
            restorePickerFocus = true;
            if (cancelled) return;
            if (string.IsNullOrWhiteSpace(picked))
            {
                SetErrorMessage("settings.pickerLocalOnly");
                return;
            }
            YtDlpExecutablePath = Path.GetFullPath(picked.Trim());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_isClosed && CanEditDraft && pickerRevision == _draftRevision)
            {
                restorePickerFocus = true;
                SetErrorMessage("settings.pickerFailed", error.Message);
            }
        }
        finally
        {
            IsBusy = false;
            if (restorePickerFocus && !_isClosed && IsEffectivelyVisible && CanEditDraft)
                YtDlpExecutablePathBrowseButton.Focus();
        }
    }
}
