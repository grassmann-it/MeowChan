using System;
using System.Text.Json.Serialization;
using MeowChan.Desktop;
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

    private int _iconMaskMaxDimensionPx = ThemePackageLimits.IconMaskDefault;
    public int IconMaskMaxDimensionPx
    {
        get => _iconMaskMaxDimensionPx;
        set => _iconMaskMaxDimensionPx = Math.Clamp(value, ThemePackageLimits.IconMaskMinimum, ThemePackageLimits.IconMaskMaximum);
    }

    private int _iconCacheBudgetMiB = ThemePackageLimits.IconCacheDefault;
    public int IconCacheBudgetMiB
    {
        get => _iconCacheBudgetMiB;
        set => _iconCacheBudgetMiB = Math.Clamp(value, ThemePackageLimits.IconCacheMinimum, ThemePackageLimits.IconCacheMaximum);
    }

    private int _systemFontFamilyLimit = SystemFontCatalog.FamilyLimitDefault;
    public int SystemFontFamilyLimit
    {
        get => _systemFontFamilyLimit;
        set => _systemFontFamilyLimit = Math.Clamp(value, SystemFontCatalog.FamilyLimitMinimum, SystemFontCatalog.FamilyLimitMaximum);
    }

    private int _systemFontConfigKiB = SystemFontCatalog.ConfigKiBDefault;
    public int SystemFontConfigKiB
    {
        get => _systemFontConfigKiB;
        set => _systemFontConfigKiB = Math.Clamp(value, SystemFontCatalog.ConfigKiBMinimum, SystemFontCatalog.ConfigKiBMaximum);
    }

    private string _iconPreference = IconRuntime.UseTheme;
    public string IconPreference
    {
        get => _iconPreference;
        set => _iconPreference = value == IconRuntime.Feather ? IconRuntime.Feather
            : Guid.TryParseExact(value, "N", out Guid id) && id != Guid.Empty ? id.ToString("N") : IconRuntime.UseTheme;
    }

    [JsonIgnore]
    internal ThemePackageLimits ThemeLimits => new(ThemeManifestKiB, ThemeTokenEntries, ThemePackMiB,
        ThemeFontsMiB, ThemeFontFileKiB, ThemeFontFiles, IconMaskMaxDimensionPx, IconCacheBudgetMiB);
}
