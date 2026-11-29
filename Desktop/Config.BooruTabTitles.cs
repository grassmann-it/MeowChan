using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Booru;

namespace MeowChan;

public partial class Config
{
    internal const string BooruTabTitleFormatDefault = "{source}: {query}";
    internal const int BooruTabTitleFormatMaximum = 128;
    internal const int BooruTabNameMaximum = 128;
    internal const int BooruTabSourcePrefixMaximum = 16;

    public string BooruTabTitleFormat { get; set; } = BooruTabTitleFormatDefault;
    public Dictionary<string, string> BooruTabSourcePrefixes { get; set; } = new(StringComparer.Ordinal);

    private void ValidateBooruTabTitles()
    {
        if (!BooruTabTitles.IsSingleLine(BooruTabTitleFormat, BooruTabTitleFormatMaximum))
            throw new ArgumentOutOfRangeException(nameof(BooruTabTitleFormat));
        if (BooruTabSourcePrefixes is null || BooruTabSourcePrefixes.Values.Any(prefix =>
            !BooruTabTitles.IsSingleLine(prefix, BooruTabSourcePrefixMaximum)))
            throw new ArgumentOutOfRangeException(nameof(BooruTabSourcePrefixes));
    }

    private void CopyBooruTabTitlesFrom(Config source)
    {
        BooruTabTitleFormat = source.BooruTabTitleFormat;
        BooruTabSourcePrefixes = new(source.BooruTabSourcePrefixes, StringComparer.Ordinal);
    }
}
