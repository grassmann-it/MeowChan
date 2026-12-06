using System;
using System.Text.Json.Serialization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class Config
{
    private int _themeManifestKiB = DesignTokenBounds.ThemeFileLimitKiBDefault;
    public int ThemeManifestKiB
    {
        get => _themeManifestKiB;
        set => _themeManifestKiB = Math.Clamp(value, DesignTokenBounds.ThemeFileLimitKiBMinimum, DesignTokenBounds.ThemeFileLimitKiBMaximum);
    }

    private int _themeTokenEntries = DesignTokenBounds.ThemeTokenMaxEntriesDefault;
    public int ThemeTokenEntries
    {
        get => _themeTokenEntries;
        set => _themeTokenEntries = Math.Clamp(value, DesignTokenBounds.ThemeTokenMaxEntriesMinimum, DesignTokenBounds.ThemeTokenMaxEntriesMaximum);
    }

    private int _themePackMiB = ThemePackageLimits.PackDefault;
    public int ThemePackMiB
    {
        get => _themePackMiB;
        set => _themePackMiB = Math.Clamp(value, ThemePackageLimits.PackMinimum, ThemePackageLimits.PackMaximum);
    }

    private int _themeFontsMiB = ThemePackageLimits.FontsDefault;
    public int ThemeFontsMiB
    {
        get => _themeFontsMiB;
        set => _themeFontsMiB = Math.Clamp(value, ThemePackageLimits.FontsMinimum, ThemePackageLimits.FontsMaximum);
    }

    private int _themeFontFileKiB = ThemePackageLimits.FontFileDefault;
    public int ThemeFontFileKiB
    {
        get => _themeFontFileKiB;
        set => _themeFontFileKiB = Math.Clamp(value, ThemePackageLimits.FontFileMinimum, ThemePackageLimits.FontFileMaximum);
    }

    private int _themeFontFiles = ThemePackageLimits.FontFilesDefault;
    public int ThemeFontFiles
    {
        get => _themeFontFiles;
        set => _themeFontFiles = Math.Clamp(value, ThemePackageLimits.FontFilesMinimum, ThemePackageLimits.FontFilesMaximum);
    }

    [JsonIgnore]
    internal ThemePackageLimits ThemeLimits => new(ThemeManifestKiB, ThemeTokenEntries, ThemePackMiB,
        ThemeFontsMiB, ThemeFontFileKiB, ThemeFontFiles);
}
