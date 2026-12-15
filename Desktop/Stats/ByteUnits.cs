using System;
using System.Collections.Generic;
using System.Globalization;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Stats;

/// <summary>
/// Shared byte sizes and rates in binary units (1 KiB = 1024 B), in the selected language's number format.
/// Sizes retain whole bytes/KiB and one decimal from MiB, carrying at 1024 through TiB.
/// Rates use at most three visible digits and carry at a rounded 1000 independently of sizes.
/// </summary>
internal static class ByteUnits
{
    internal static string Size(long bytes, CultureInfo? culture = null, char separator = ' ') =>
        SizeText.FormatScaled(bytes, fixedMebibytes: true, culture, separator);

    private static readonly string[] RateUnits = { "B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB", "ZiB", "YiB" };
    private static readonly string RateOverflow = ">999 " + RateUnits[^1] + "/s";

    /// <summary>
    /// Shared rate text: whole B/s, otherwise at most two decimals below 10, one below 100, none above; no trailing zeros.
    /// A rounded 1000 carries by dividing the unrounded value by 1024 (1000 B/s becomes 0.98 KiB/s).
    /// Negative/non-finite inputs read as zero. Finite overflow beyond the last compact unit reads as ">999 YiB/s".
    /// </summary>
    internal static string Rate(double bytesPerSecond, CultureInfo? culture = null) =>
        FormatRate(bytesPerSecond, culture ?? Texts.Culture, fixedDecimals: false);

    /// <summary>Whole bytes per second and two decimal places for scaled live rates.</summary>
    internal static string LiveRate(double bytesPerSecond, CultureInfo? culture = null) =>
        FormatRate(bytesPerSecond, culture ?? Texts.Culture, fixedDecimals: true);

    private static string FormatRate(double bytesPerSecond, CultureInfo culture, bool fixedDecimals)
    {
        double value = double.IsFinite(bytesPerSecond) && bytesPerSecond > 0 ? bytesPerSecond : 0;
        for (int unit = 0; unit < RateUnits.Length; unit++)
        {
            if (value < 1000)
            {
                int decimals = unit == 0 ? 0 : fixedDecimals || value < 10 ? 2 : value < 100 ? 1 : 0;
                // Decimal rounding keeps display midpoints such as 9.995 from falling just below the carry in binary.
                decimal rounded = Math.Round((decimal)value, decimals, MidpointRounding.AwayFromZero);
                if (rounded < 1000)
                    return rounded.ToString(fixedDecimals && unit > 0 ? "0.00" : "0.##", culture) + " " + RateUnits[unit] + "/s";
            }
            // Carry before formatting: never emit four digits or format an enormous finite double.
            value /= 1024;
        }
        return RateOverflow;
    }

    /// <summary>Maximum-length rate shapes in the selected number format, for measuring tabular columns.</summary>
    internal static IEnumerable<string> RateWidthSamples(bool fixedDecimals, string decimalSeparator, char digit = '9')
    {
        string whole = new(digit, 3);
        string fraction = new(digit, 2);
        yield return whole + " B/s";
        for (int unit = 1; unit < RateUnits.Length; unit++)
        {
            string suffix = " " + RateUnits[unit] + "/s";
            if (fixedDecimals)
                yield return whole + decimalSeparator + fraction + suffix;
            else
            {
                yield return digit + decimalSeparator + fraction + suffix;
                yield return fraction + decimalSeparator + digit + suffix;
                yield return whole + suffix;
            }
        }
        yield return RateOverflow;
    }
}
