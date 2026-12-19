using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop;

namespace MeowChan;

public sealed record BrowserLinkScheme(string Name, string Action);

public partial class Config
{
    public bool EnableMeowChan { get; set; } = true;
    public bool EnableMeowOpen { get; set; } = true;
    public bool EnableMeowAdd { get; set; } = true;
    public BrowserLinkScheme[] CustomBrowserSchemes { get; set; } = [];
    public int CustomSchemeCount { get; set; } = CustomSchemeCountDefault;
    public int CustomSchemeLength { get; set; } = CustomSchemeLengthDefault;

    internal const int CustomSchemeCountDefault = 8, CustomSchemeCountMinimum = 0, CustomSchemeCountMaximum = 32;
    internal const int CustomSchemeLengthDefault = 32, CustomSchemeLengthMinimum = 2, CustomSchemeLengthMaximum = 64;

    private IEnumerable<BrowserLinkScheme> ValidCustomSchemes()
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var item in CustomBrowserSchemes ?? [])
        {
            if (names.Count >= Math.Min(CustomSchemeCount, CustomSchemeCountMaximum)) yield break;
            if (item is not { Action: "open" or "add" } ||
                BrowserLinkNames.Error(item.Name, CustomSchemeLength) != null || !names.Add(item.Name)) continue;
            yield return item with { Name = item.Name.ToLowerInvariant() };
        }
    }

    private void NormalizeBrowserLinks()
    {
        CustomSchemeCount = Math.Clamp(CustomSchemeCount, CustomSchemeCountMinimum, CustomSchemeCountMaximum);
        CustomSchemeLength = Math.Clamp(CustomSchemeLength, CustomSchemeLengthMinimum, CustomSchemeLengthMaximum);
        CustomBrowserSchemes = ValidCustomSchemes().ToArray();
    }

    private void ValidateBrowserLinks()
    {
        if (CustomSchemeCount is < CustomSchemeCountMinimum or > CustomSchemeCountMaximum)
            throw new ArgumentOutOfRangeException(nameof(CustomSchemeCount));
        if (CustomSchemeLength is < CustomSchemeLengthMinimum or > CustomSchemeLengthMaximum)
            throw new ArgumentOutOfRangeException(nameof(CustomSchemeLength));
        if (CustomBrowserSchemes == null || CustomBrowserSchemes.Length != ValidCustomSchemes().Count())
            throw new ArgumentException("Invalid browser link schemes.", nameof(CustomBrowserSchemes));
    }

    internal string[] ActiveBrowserSchemes(bool includeCustom = true)
    {
        List<string> active = [];
        if (EnableMeowChan) active.Add(UrlCommandParser.LegacyScheme);
        if (EnableMeowOpen) active.Add(UrlCommandParser.OpenScheme);
        if (EnableMeowAdd) active.Add(UrlCommandParser.AddScheme);
        if (includeCustom) active.AddRange(ValidCustomSchemes().Select(item => item.Name));
        return active.ToArray();
    }

    // Only the lease owner knows the current action. An old sender omitted the scheme entirely.
    internal bool ResolveBrowserLink(UrlCommand command)
    {
        if (!command.FromScheme) return true;
        if (!AcceptBrowserLinks) return false;
        switch (command.Scheme)
        {
            case null: return EnableMeowChan && EnableMeowOpen && EnableMeowAdd;
            case UrlCommandParser.LegacyScheme: return EnableMeowChan;
            case UrlCommandParser.OpenScheme: return EnableMeowOpen && command.Action == UrlAction.Open;
            case UrlCommandParser.AddScheme: return EnableMeowAdd && command.Action == UrlAction.Add;
            default:
                if (OperatingSystem.IsMacOS() ||
                    ValidCustomSchemes().FirstOrDefault(item => item.Name == command.Scheme) is not { } match) return false;
                command.Action = match.Action == "add" ? UrlAction.Add : UrlAction.Open;
                return true;
        }
    }
}
