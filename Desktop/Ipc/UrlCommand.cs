using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MeowChan.Desktop;

internal enum UrlAction : byte { Add = 1, Open = 2 }

internal enum UrlResult : byte
{
    Added = 1, AlreadyPresent, Opened, Preview, InvalidUrl, UrlTooLong, TooManyUrls, Unsupported,
    ConfirmationRequired, Canceled, Failed, Busy, Starting, SetupRequired, StartupFailed, Unavailable,
    OutcomeUnknown, Ready, NotRunning, ArchiveOncePending, Superseded, BrowserLinksDisabled
}

internal readonly record struct UrlCommand(UrlAction Action, string Url, bool FromScheme = false);

internal readonly record struct UrlCommandLimits(int Count, int LengthKiB, int TimeoutMilliseconds)
{
    internal int UrlBytes => LengthKiB * 1024;
    internal static UrlCommandLimits Maximum => new(Config.ProfileUrlCountMaximum, Config.ProfileUrlLengthKiBMaximum,
        Config.ProfileUrlTimeoutMillisecondsMaximum);
}

internal static class UrlCommandParser
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    internal static bool IsSchemeArgument(string value) => value.StartsWith("meowchan:", StringComparison.OrdinalIgnoreCase);

    // Keep the address as a single value through admission. The Downloads text splitter has its own paste syntax.
    internal static UrlResult? Validate(string url, UrlCommandLimits limits)
    {
        if (url.Length > limits.UrlBytes) return UrlResult.UrlTooLong;
        try
        {
            if (Utf8.GetByteCount(url) > limits.UrlBytes) return UrlResult.UrlTooLong;
            foreach (char character in url)
                if (IsControl(character) || char.IsWhiteSpace(character) || character == '\\') return UrlResult.InvalidUrl;
            int authorityStart = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8 :
                url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7 : 0;
            if (authorityStart == 0 || !TryDecode(url, out _)) return UrlResult.InvalidUrl;
            ReadOnlySpan<char> authority = url.AsSpan(authorityStart);
            int authorityEnd = authority.IndexOfAny('/', '?', '#');
            if (authorityEnd >= 0) authority = authority[..authorityEnd];
            if (authority.IsEmpty || authority.Contains('@') ||
                !Uri.TryCreate(url, UriKind.Absolute, out Uri? address) || address.Host.Length == 0)
                return UrlResult.InvalidUrl;
            return null;
        }
        catch (EncoderFallbackException) { return UrlResult.InvalidUrl; }
    }

    internal static bool TryParseLink(string value, UrlCommandLimits limits, out UrlCommand[] commands, out string? error)
    {
        commands = [];
        error = "invalidLink";
        if (!value.StartsWith("meowchan://", StringComparison.OrdinalIgnoreCase) ||
            value.AsSpan().Contains('#') || HasControl(value)) return false;
        int query = value.IndexOf('?');
        if (query < 0 || !TryAction(value.AsSpan(11, query - 11), out UrlAction action)) return false;

        var parsed = new List<UrlCommand>();
        ReadOnlySpan<char> parameters = value.AsSpan(query + 1);
        foreach (Range range in parameters.Split('&'))
        {
            ReadOnlySpan<char> parameter = parameters[range];
            if (!parameter.StartsWith("url=", StringComparison.Ordinal)) return false;
            if (parsed.Count == limits.Count)
            {
                error = "tooManyUrls";
                return false;
            }
            ReadOnlySpan<char> encoded = parameter[4..];
            if (encoded.Length > limits.UrlBytes * 3)
            {
                error = "urlTooLong";
                return false;
            }
            if (!TryDecode(encoded, out string url)) return false;
            parsed.Add(new(action, url, FromScheme: true));
        }
        if (parsed.Count == 0) return false;
        commands = parsed.ToArray();
        error = null;
        return true;
    }

    internal static bool TryAction(ReadOnlySpan<char> value, out UrlAction action)
    {
        action = value.SequenceEqual("add") ? UrlAction.Add : value.SequenceEqual("open") ? UrlAction.Open : default;
        return action != default;
    }

    // Decode percent escapes as strict UTF-8. A literal plus remains a plus in both URI layers.
    private static bool TryDecode(ReadOnlySpan<char> value, out string decoded)
    {
        decoded = string.Empty;
        if (value.IndexOf('%') < 0)
        {
            decoded = value.ToString();
            return !HasControl(decoded);
        }

        var output = new StringBuilder(value.Length);
        byte[] escaped = new byte[value.Length / 3];
        try
        {
            while (!value.IsEmpty)
            {
                int next = value.IndexOf('%');
                if (next < 0)
                {
                    output.Append(value);
                    break;
                }
                output.Append(value[..next]);
                value = value[next..];
                int count = 0;
                while (!value.IsEmpty && value[0] == '%')
                {
                    if (value.Length < 3 || !Uri.IsHexDigit(value[1]) || !Uri.IsHexDigit(value[2])) return false;
                    escaped[count++] = (byte)(Uri.FromHex(value[1]) * 16 + Uri.FromHex(value[2]));
                    value = value[3..];
                }
                output.Append(Utf8.GetString(escaped, 0, count));
            }
        }
        catch (DecoderFallbackException) { return false; }
        decoded = output.ToString();
        return !HasControl(decoded);
    }

    private static bool HasControl(string value)
    {
        foreach (char character in value)
            if (IsControl(character)) return true;
        return false;
    }

    private static bool IsControl(char character) =>
        char.IsControl(character) || char.GetUnicodeCategory(character) is
            UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
