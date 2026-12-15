using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal static partial class BooruTabTitles
{
    internal const string SafeSource = DanbooruPostReference.SafebooruHost;

    internal static bool IsSingleLine(string? text, int maximum) =>
        text is not null && text.Length <= maximum
        && !text.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029');

    internal static string SourceKey(string sourceId, string instanceId) =>
        Uri.EscapeDataString(sourceId) + "/" + Uri.EscapeDataString(instanceId);

    internal static string Prefix(string sourceId, string instanceId, string name, IReadOnlyDictionary<string, string>? overrides)
    {
        if (overrides?.TryGetValue(SourceKey(sourceId, instanceId), out string? prefix) == true
            && !string.IsNullOrWhiteSpace(prefix))
            return prefix;
        return sourceId switch
        {
            DanbooruPostReference.ProviderId => "Danb",
            SafeSource => "Safe",
            AIBooruSource.Id => "AIB",
            "safebooruorg" => "SB",
            "gelbooru" => "GB",
            "konachan" => "KO",
            "yandere" => "YR",
            "e621" => "e621",
            "e926" => "e926",
            DerpibooruRules.SourceId => "DP",
            _ => FirstFour(string.IsNullOrWhiteSpace(name) ? sourceId : name)
        };
    }

    private static string FirstFour(string name)
    {
        StringInfo text = new(name);
        return text.SubstringByTextElements(0, Math.Min(4, text.LengthInTextElements));
    }

    internal static string Format(string? format, string prefix, string query, int count, bool markUnknown = false)
    {
        string template = string.IsNullOrWhiteSpace(format) ? Config.BooruTabTitleFormatDefault : format;
        string title = Tokens().Replace(template, match => match.Value switch
        {
            "{source}" => prefix,
            "{query}" => query,
            "{count}" => count.ToString("N0", Texts.Culture),
            _ => markUnknown ? "⚠ " + match.Value : match.Value
        });
        return string.IsNullOrWhiteSpace(title) ? query : title;
    }

    [GeneratedRegex("\\{[^{}]+\\}", RegexOptions.CultureInvariant)]
    private static partial Regex Tokens();
}
