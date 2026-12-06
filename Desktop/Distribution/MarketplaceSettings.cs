using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Tags;

namespace MeowChan.Desktop.Distribution;

internal sealed record MarketplaceSettings(int SchemaVersion, string[] Sources, int IndexKiB, int Entries, int DownloadMiB,
    int SourceLimit = MarketplaceSettings.DefaultSourceLimit)
{
    internal const string DefaultSource = "https://github.com/grassmann-it/meowplugins";
    internal const int MaximumSourceLength = 240;
    internal const int DefaultSourceLimit = 8;
    internal static readonly TagSuggestionSettingRange SourceRange = new(DefaultSourceLimit, 1, 32);
    internal static readonly TagSuggestionSettingRange IndexRange = new(1024, 16, 4096);
    internal static readonly TagSuggestionSettingRange EntryRange = new(256, 1, 2048);
    internal static readonly TagSuggestionSettingRange DownloadRange = new(1024, 1, 4096);

    internal static MarketplaceSettings Default => new(1, [DefaultSource], IndexRange.Default, EntryRange.Default, DownloadRange.Default);
    internal int IndexBytes => IndexKiB * 1024;
    internal long DownloadBytes => DownloadMiB * 1024L * 1024;

    internal static Uri Repository(string? value)
    {
        if (value is null || value.Length > MaximumSourceLength || !Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ||
            !value.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) || uri.Host != "github.com" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw InvalidSource();

        string path = value["https://github.com/".Length..].TrimEnd('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        string[] parts = path.Split('/');
        if (parts.Length != 2 || parts.Any(part => part.Length is 0 or > 100 || part is "." or ".." ||
            !part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
            throw InvalidSource();
        return new Uri("https://github.com/" + path.ToLowerInvariant());
    }

    internal static Uri IndexUri(Uri repository) => new("https://raw.githubusercontent.com" + repository.AbsolutePath + "/main/index.json");

    internal MarketplaceSettings Normalize()
    {
        if (SchemaVersion != 1 || Sources is null || !SourceRange.Contains(SourceLimit) || Sources.Length > SourceLimit ||
            !IndexRange.Contains(IndexKiB) || !EntryRange.Contains(Entries) || !DownloadRange.Contains(DownloadMiB))
            throw new ArgumentException("Marketplace settings exceed their supported ranges.");
        string[] sources = Sources.Select(value => Repository(value).AbsoluteUri).Distinct(StringComparer.Ordinal).ToArray();
        return this with { Sources = sources };
    }

    private static ArgumentException InvalidSource() => new("Expected a public GitHub repository URL.");
}
