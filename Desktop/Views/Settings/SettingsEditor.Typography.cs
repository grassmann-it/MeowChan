using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

/// <summary>
/// TS-23b: the UI / Reader / Mono font pickers. Each offers "built-in or theme font" (no personal choice), "System font"
/// (resolved per platform, see <see cref="SystemFontCatalog"/>) and the installed families. The installed families are read when a
/// picker opens for the first time; until then a list holds only the two fixed entries and the stored family. A choice replaces
/// only the primary family; the Inter / Noto Sans / CJK / emoji chain stays behind it. Saving publishes it live like every other
/// personal appearance value.
/// </summary>
public partial class SettingsEditor
{
    private SettingsChoice? _selectedUiFont, _selectedReadingFont, _selectedMonoFont;
    private string _loadedUiFont = string.Empty, _loadedReadingFont = string.Empty, _loadedMonoFont = string.Empty;

    public IReadOnlyList<SettingsChoice> UiFontChoices { get; private set; } = [];
    public IReadOnlyList<SettingsChoice> ReadingFontChoices { get; private set; } = [];
    public IReadOnlyList<SettingsChoice> MonoFontChoices { get; private set; } = [];

    public SettingsChoice? SelectedUiFont
    {
        get => _selectedUiFont;
        set
        {
            SetField(ref _selectedUiFont, value, nameof(SelectedUiFont));
            Raise([nameof(CanResetPersonalFont)]);
        }
    }

    public SettingsChoice? SelectedReadingFont
    {
        get => _selectedReadingFont;
        set
        {
            SetField(ref _selectedReadingFont, value, nameof(SelectedReadingFont));
            Raise([nameof(CanResetPersonalFont)]);
        }
    }

    public SettingsChoice? SelectedMonoFont
    {
        get => _selectedMonoFont;
        set
        {
            SetField(ref _selectedMonoFont, value, nameof(SelectedMonoFont));
            Raise([nameof(CanResetPersonalFont)]);
        }
    }

    public string UiFontLabel => Texts.T("settings.font.ui");
    public string UiFontHint => Texts.T("settings.font.uiHint");
    public string ReadingFontLabel => Texts.T("settings.font.reading");
    public string ReadingFontHint => Texts.T("settings.font.readingHint");
    public string MonoFontLabel => Texts.T("settings.font.mono");
    public string MonoFontHint => Texts.T("settings.font.monoHint");
    public string FontPickerNote => Texts.T("settings.font.note");

    private void LoadFontPickerDraft(Config config)
    {
        PersonalAppearance personal = config.PersonalAppearance;
        _loadedUiFont = personal.UiFontFamily ?? string.Empty;
        _loadedReadingFont = personal.ReadingFontFamily ?? string.Empty;
        _loadedMonoFont = personal.MonoFontFamily ?? string.Empty;
        RebuildFontChoices(_loadedUiFont, _loadedReadingFont, _loadedMonoFont);
    }

    /// <summary>Language change: the two fixed entries are translated, the selection stays.</summary>
    private void RefreshFontPickerTexts()
    {
        RebuildFontChoices(SelectedUiFont?.Value ?? _loadedUiFont, SelectedReadingFont?.Value ?? _loadedReadingFont,
            SelectedMonoFont?.Value ?? _loadedMonoFont);
        Raise([nameof(UiFontLabel), nameof(UiFontHint), nameof(ReadingFontLabel), nameof(ReadingFontHint), nameof(MonoFontLabel),
            nameof(MonoFontHint), nameof(FontPickerNote)]);
    }

    // The catalog is read here, on the first opening of any picker, never at startup or while the settings dialog loads.
    private void OnFontPickerDropDownOpened(object? sender, EventArgs e)
    {
        int limit = _config.SystemFontFamilyLimit;
        if (SystemFontCatalog.IsLoaded(limit)) return;
        _ = SystemFontCatalog.Families(limit);
        RebuildFontChoices(SelectedUiFont?.Value ?? _loadedUiFont, SelectedReadingFont?.Value ?? _loadedReadingFont,
            SelectedMonoFont?.Value ?? _loadedMonoFont);
    }

    private void RebuildFontChoices(string ui, string reading, string mono)
    {
        // Rebuilding the lists re-selects the same values as new items; that is not a user edit and must not mark the draft dirty.
        bool wasRefreshing = _refreshingLanguageLabels;
        _refreshingLanguageLabels = true;
        try
        {
            UiFontChoices = BuildFontChoices(ui);
            ReadingFontChoices = BuildFontChoices(reading);
            MonoFontChoices = BuildFontChoices(mono);
            Raise([nameof(UiFontChoices), nameof(ReadingFontChoices), nameof(MonoFontChoices)]);
            SelectedUiFont = Choice(UiFontChoices, ui);
            SelectedReadingFont = Choice(ReadingFontChoices, reading);
            SelectedMonoFont = Choice(MonoFontChoices, mono);
        }
        finally { _refreshingLanguageLabels = wasRefreshing; }
    }

    private IReadOnlyList<SettingsChoice> BuildFontChoices(string selected)
    {
        List<SettingsChoice> choices =
        [
            new(string.Empty, Texts.T("settings.font.default")),
            new(SystemFontCatalog.SystemChoice, Texts.T("settings.font.system"))
        ];
        bool listed = false;
        int limit = _config.SystemFontFamilyLimit;
        if (SystemFontCatalog.IsLoaded(limit))
        {
            foreach (string family in SystemFontCatalog.Families(limit))
            {
                choices.Add(new(family, family));
                listed |= string.Equals(family, selected, StringComparison.Ordinal);
            }
        }
        // A stored family that this machine no longer lists (profile from another computer) stays visible and selected.
        if (selected.Length > 0 && !SystemFontCatalog.IsSystemChoice(selected) && !listed)
            choices.Insert(2, new(selected, selected));
        return choices;
    }

    private void ResetFontPickerDraft()
    {
        _loadedUiFont = _loadedReadingFont = _loadedMonoFont = string.Empty;
        SelectedUiFont = Choice(UiFontChoices, _loadedUiFont);
        SelectedReadingFont = Choice(ReadingFontChoices, _loadedReadingFont);
        SelectedMonoFont = Choice(MonoFontChoices, _loadedMonoFont);
    }

    private PersonalAppearance WithFontPickerDraft(PersonalAppearance appearance) => appearance with
    {
        UiFontFamily = FontOverride(SelectedUiFont, _loadedUiFont, appearance.UiFontFamily),
        ReadingFontFamily = FontOverride(SelectedReadingFont, _loadedReadingFont, appearance.ReadingFontFamily),
        MonoFontFamily = FontOverride(SelectedMonoFont, _loadedMonoFont, appearance.MonoFontFamily)
    };

    // An untouched picker keeps whatever another surface (import, theme studio) wrote since the dialog opened.
    private static string? FontOverride(SettingsChoice? selected, string loaded, string? saved)
    {
        string value = selected?.Value ?? loaded;
        if (string.Equals(value, loaded, StringComparison.Ordinal)) return saved;
        return value.Length == 0 ? null : value;
    }
}
