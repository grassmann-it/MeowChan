using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

/// <summary>
/// TS-30: the own mascot in the settings. The mode and the license are draft values that Save persists; choosing a picture
/// normalizes and stores it at once and switches the mode to the own mascot, so the header, every open window and the tray
/// follow without a restart. Removing the own mascot returns to the built-in cats immediately.
/// </summary>
public partial class SettingsEditor
{
    private const string MascotText = "settings.mascot.";
    private SettingsChoice? _selectedMascotMode;
    private string _mascotLicense = string.Empty;
    private string _mascotStatus = string.Empty;
    private Action? _cancelMascotPicker;

    public string MascotHeadingLabel => Texts.T(MascotText + "heading");
    public string MascotModeLabel => Texts.T(MascotText + "mode");
    public string MascotModeHint => Texts.T(MascotText + "modeHint");
    public string MascotExeHint => Texts.T(MascotText + "exeHint");
    public string MascotLicenseLabel => Texts.T(MascotText + "license");
    public string MascotLicenseHint => Texts.T(MascotText + "licenseHint");
    public string MascotPicturesLabel => Texts.T(MascotText + "pictures");
    public string MascotPicturesHint => Texts.T(MascotText + "picturesHint");
    public string MascotChooseLightLabel => Texts.T(MascotText + "chooseLight");
    public string MascotChooseDarkLabel => Texts.T(MascotText + "chooseDark");
    public string MascotChooseSingleLabel => Texts.T(MascotText + "chooseSingle");
    public string MascotChooseSepiaLabel => Texts.T(MascotText + "chooseSepia");
    public string MascotChooseTrayLightLabel => Texts.T(MascotText + "chooseTrayLight");
    public string MascotChooseTrayDarkLabel => Texts.T(MascotText + "chooseTrayDark");
    public string MascotResetLabel => Texts.T(MascotText + "reset");
    public string MascotStatus => _mascotStatus;
    public bool HasOwnMascot => MascotStore.HasOwnMascot;

    public IReadOnlyList<SettingsChoice> MascotModeChoices { get; private set; } = Array.Empty<SettingsChoice>();

    public SettingsChoice? SelectedMascotMode
    {
        get => _selectedMascotMode;
        set
        {
            // Replacing ItemsSource during a language refresh can temporarily clear the selection.
            if (value != null) SetField(ref _selectedMascotMode, value, nameof(SelectedMascotMode));
        }
    }

    public string MascotLicense
    {
        get => _mascotLicense;
        set => SetField(ref _mascotLicense, value ?? string.Empty, nameof(MascotLicense));
    }

    internal static IReadOnlyList<SettingsChoice> BuildMascotModeChoices() =>
    [
        new(Config.MascotModeBuiltin, Texts.T(MascotText + "mode.builtin")),
        new(Config.MascotModeCustom, Texts.T(MascotText + "mode.custom")),
        new(Config.MascotModeHidden, Texts.T(MascotText + "mode.hidden")),
    ];

    private void RefreshMascotModeChoices(string mode)
    {
        string normalized = Config.NormalizeMascotMode(mode);
        MascotModeChoices = BuildMascotModeChoices();
        Raise(new[] { nameof(MascotModeChoices) });
        SettingsChoice selected = MascotModeChoices.FirstOrDefault(item => item.Value == normalized) ?? MascotModeChoices[0];
        if (_refreshingLanguageLabels)
        {
            _selectedMascotMode = selected;
            Raise(new[] { nameof(SelectedMascotMode) });
        }
        else SelectedMascotMode = selected;
    }

    private void LoadMascotDraft(Config config)
    {
        MascotLicense = config.MascotLicense;
        RefreshMascotModeChoices(config.MascotMode);
        SetMascotStatus(MascotStore.Active is { Slots.IsEmpty: false } manifest
            ? Texts.T(MascotText + "status.stored", manifest.Name, manifest.PackageVersion)
            : Texts.T(MascotText + "status.empty"));
    }

    private void ApplyMascotDraft(Config candidate)
    {
        candidate.MascotMode = Config.NormalizeMascotMode(SelectedMascotMode?.Value);
        candidate.MascotLicense = MascotLicense;
    }

    private void ResetMascotInterfaceDraft(Config defaults)
    {
        SelectedMascotMode = Choice(MascotModeChoices, defaults.MascotMode) ?? MascotModeChoices.FirstOrDefault();
        MascotLicense = defaults.MascotLicense;
    }

    private void RaiseMascotTextsChanged() => Raise(
    [
        nameof(MascotHeadingLabel), nameof(MascotModeLabel), nameof(MascotModeHint), nameof(MascotExeHint),
        nameof(MascotLicenseLabel), nameof(MascotLicenseHint), nameof(MascotPicturesLabel), nameof(MascotPicturesHint),
        nameof(MascotChooseLightLabel), nameof(MascotChooseDarkLabel), nameof(MascotChooseSingleLabel),
        nameof(MascotChooseSepiaLabel), nameof(MascotChooseTrayLightLabel), nameof(MascotChooseTrayDarkLabel),
        nameof(MascotResetLabel), nameof(MascotStatus), nameof(HasOwnMascot),
    ]);

    private void SetMascotStatus(string text)
    {
        _mascotStatus = text;
        Raise(new[] { nameof(MascotStatus), nameof(HasOwnMascot) });
    }

    private void OnMascotLightClick(object? sender, RoutedEventArgs e) => OpenActions.Start(() => ImportMascotAsync(MascotSlot.Light), "settings.mascot.import");
    private void OnMascotDarkClick(object? sender, RoutedEventArgs e) => OpenActions.Start(() => ImportMascotAsync(MascotSlot.Dark), "settings.mascot.import");
    private void OnMascotSepiaClick(object? sender, RoutedEventArgs e) => OpenActions.Start(() => ImportMascotAsync(MascotSlot.Sepia), "settings.mascot.import");
    private void OnMascotTrayLightClick(object? sender, RoutedEventArgs e) => OpenActions.Start(() => ImportMascotAsync(MascotSlot.TrayLight), "settings.mascot.import");
    private void OnMascotTrayDarkClick(object? sender, RoutedEventArgs e) => OpenActions.Start(() => ImportMascotAsync(MascotSlot.TrayDark), "settings.mascot.import");

    private void OnMascotSingleClick(object? sender, RoutedEventArgs e) => OpenActions.Start(() => ImportMascotAsync(slot: null), "settings.mascot.import");

    private async Task ImportMascotAsync(MascotSlot? slot)
    {
        using MascotStore.MascotPick? pick = await PickMascotAsync().ConfigureAwait(true);
        if (pick != null) await StoreMascotAsync(slot, pick).ConfigureAwait(true);
    }

    private async Task<MascotStore.MascotPick?> PickMascotAsync()
    {
        if (!CanCommit || _isClosed) return null;
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;
        using AsyncCancellationLink cancellation = new();
        _cancelMascotPicker = cancellation.RequestCancellation;
        try
        {
            IsBusy = true;
            return await MascotStore.PickAsync(owner.StorageProvider, Texts.T(MascotText + "pickerTitle"),
                Texts.T(MascotText + "pickerFileType"), cancellation.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception error)
        {
            // Picker failures may include the person's file path.
            Log.Warning(error, "The own mascot picture picker failed.");
            SetMascotStatus(Texts.T(MascotText + "error.failed"));
            return null;
        }
        finally
        {
            _cancelMascotPicker = null;
            IsBusy = false;
        }
    }

    private async Task StoreMascotAsync(MascotSlot? slot, MascotStore.MascotPick pick)
    {
        if (_isClosed || !CanCommit) return;
        string license = MascotLicense.Trim();
        try
        {
            IsBusy = true;
            int fileLimit = _config.MascotFileLimitKiB;
            int sourceEdge = _config.MascotSourceEdgePx;
            Task<MascotManifest> import = slot is { } singleSlot
                ? MascotStore.ImportAsync(singleSlot, pick.OpenAsync, pick.Length, fileLimit, sourceEdge, license, CancellationToken.None)
                : MascotStore.ImportForBothVariantsAsync(pick.OpenAsync, pick.Length, fileLimit, sourceEdge, license, CancellationToken.None);
            await import.ConfigureAwait(true);
        }
        catch (MascotException error)
        {
            SetMascotStatus(Texts.T(MascotText + "error." + (error.Reason switch
            {
                MascotError.Animated => "animated",
                MascotError.TooLarge => "tooLarge",
                MascotError.TooManyPixels => "tooManyPixels",
                MascotError.Unlicensed => "unlicensed",
                MascotError.Unavailable => "unavailable",
                _ => "unreadable"
            })));
            return;
        }
        catch (Exception error)
        {
            Log.Warning(error, "An own mascot picture could not be stored.");
            SetMascotStatus(Texts.T(MascotText + "error.failed"));
            return;
        }
        finally { IsBusy = false; }

        Config candidate = _config.Clone();
        candidate.MascotMode = Config.MascotModeCustom;
        candidate.MascotLicense = license;
        try
        {
            await CommitMascotSettingsAsync(candidate).ConfigureAwait(true);
        }
        catch (ArgumentOutOfRangeException)
        {
            // Only the license can leave its range here; the pictures are normalized to the fixed edges.
            SetMascotStatus(Texts.T(MascotText + "error.unlicensed"));
            return;
        }
        catch (Exception error)
        {
            Log.Warning(error, "The own mascot settings could not be saved.");
            SetMascotStatus(Texts.T(MascotText + "error.failed"));
            return;
        }
        SelectedMascotMode = Choice(MascotModeChoices, Config.MascotModeCustom) ?? SelectedMascotMode;
        SetMascotStatus(Texts.T(MascotText + "status.imported"));
    }

    private async void OnMascotResetClick(object? sender, RoutedEventArgs e)
    {
        if (!CanCommit || _isClosed) return;
        try
        {
            MascotStore.Reset();
        }
        catch (Exception error)
        {
            Log.Warning("The own mascot could not be reset ({Reason}).", error.GetType().Name);
            SetMascotStatus(Texts.T(MascotText + "error.resetFailed"));
            return;
        }
        try
        {
            Config candidate = _config.Clone();
            candidate.MascotMode = Config.MascotModeBuiltin;
            await CommitMascotSettingsAsync(candidate).ConfigureAwait(true);
            SelectedMascotMode = Choice(MascotModeChoices, Config.MascotModeBuiltin) ?? SelectedMascotMode;
            SetMascotStatus(Texts.T(MascotText + "status.reset"));
        }
        catch (Exception error)
        {
            Log.Warning("The own mascot settings could not be saved ({Reason}).", error.GetType().Name);
            SetMascotStatus(Texts.T("settings.saveProblem"));
        }
    }

    /// <summary>A closing or discarded settings page cancels an open picture picker.</summary>
    private void EndMascotLifetime()
    {
        Action? cancelPicker = _cancelMascotPicker;
        _cancelMascotPicker = null;
        cancelPicker?.Invoke();
    }

    /// <summary>An import or a reset persists at once, like the theme dialog: its candidate leaves every other draft untouched.</summary>
    private async Task CommitMascotSettingsAsync(Config candidate)
    {
        if (!CanCommit || _isClosed) throw new InvalidOperationException("The settings are busy or unavailable.");
        IsBusy = true;
        try
        {
            if (_applySettings == null) candidate.SaveConfig();
            else await _applySettings(candidate).ConfigureAwait(true);
            if (!_applySettingsPublishesConfig)
            {
                _config.MascotMode = candidate.MascotMode;
                _config.MascotLicense = candidate.MascotLicense;
            }
        }
        finally { IsBusy = false; }
    }
}
