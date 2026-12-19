using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MeowChan.Desktop;

internal enum UrlAction : byte { Add = 1, Open = 2 }

internal enum UrlResult : byte
{
    Added = 1, AlreadyPresent, Opened, Preview, InvalidUrl, UrlTooLong, TooManyUrls, Unsupported,
    ConfirmationRequired, Canceled, Failed, Busy, Starting, SetupRequired, StartupFailed, Unavailable,
    OutcomeUnknown, Ready, NotRunning, ArchiveOncePending, Superseded, BrowserLinksDisabled
}

internal sealed record UrlCommand(UrlAction Action, string Url, bool FromScheme = false, string? Scheme = null)
{
    // Shared across validation and result reporting so the CLI sees the owner's choice.
    public UrlAction Action { get; internal set; } = Action;
}

internal readonly record struct UrlCommandLimits(int Count, int LengthKiB, int TimeoutMilliseconds)
{
    internal int UrlBytes => LengthKiB * 1024;
    internal static UrlCommandLimits Maximum => new(Config.ProfileUrlCountMaximum, Config.ProfileUrlLengthKiBMaximum,
        Config.ProfileUrlTimeoutMillisecondsMaximum);
}

internal static class UrlCommandParser
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    internal const string LegacyScheme = "meowchan";
    internal const string OpenScheme = "meow-open";
    internal const string AddScheme = "meow-add";
    internal static IReadOnlyList<string> Schemes { get; } = [LegacyScheme, OpenScheme, AddScheme];

    internal static bool IsSchemeArgument(string value) => SchemeOf(value) != null;

    private static string? SchemeOf(string value)
    {
        int colon = value.IndexOf(':');
        if (colon < 2 || colon > Config.CustomSchemeLengthMaximum) return null;
        foreach (string scheme in Schemes)
            if (value.AsSpan(0, colon).Equals(scheme, StringComparison.OrdinalIgnoreCase)) return scheme;
        string name = value[..colon];
        return BrowserLinkNames.Error(name, Config.CustomSchemeLengthMaximum) == null ? name.ToLowerInvariant() : null;
    }

    private static ReadOnlySpan<char> Authority(ReadOnlySpan<char> address)
    {
        int end = address.IndexOfAny('/', '?', '#');
        return end < 0 ? address : address[..end];
    }

    private static int HttpPrefixLength(ReadOnlySpan<char> url) =>
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8 :
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7 : 0;

    // Keep the address as a single value through admission. The Downloads text splitter has its own paste syntax.
    internal static UrlResult? Validate(string url, UrlCommandLimits limits)
    {
        if (url.Length > limits.UrlBytes) return UrlResult.UrlTooLong;
        try
        {
            if (Utf8.GetByteCount(url) > limits.UrlBytes) return UrlResult.UrlTooLong;
            foreach (char character in url)
                if (IsControl(character) || char.IsWhiteSpace(character) || character == '\\') return UrlResult.InvalidUrl;
            int authorityStart = HttpPrefixLength(url);
            if (authorityStart == 0 || !TryDecode(url, out _)) return UrlResult.InvalidUrl;
            ReadOnlySpan<char> authority = Authority(url.AsSpan(authorityStart));
            if (authority.IsEmpty || authority.Contains('@') ||
                !Uri.TryCreate(url, UriKind.Absolute, out Uri? address) || address.Host.Length == 0)
                return UrlResult.InvalidUrl;
            return null;
        }
        catch (EncoderFallbackException) { return UrlResult.InvalidUrl; }
    }

    internal static bool TryParseLink(string value, UrlCommandLimits limits, out UrlCommand[] commands, out string? error,
        Config? profile = null)
    {
        if (!TryParseLaunchLink(value, limits, out commands, out error)) return false;
        if (profile == null ? Schemes.Contains(commands[0].Scheme!) : profile.ResolveBrowserLink(commands[0])) return true;
        commands = [];
        error = profile == null ? "invalidLink" : "browserLinksDisabled";
        return false;
    }

    // Before the lease is resolved only validate the envelope. A custom action is provisional.
    internal static bool TryParseLaunchLink(string value, UrlCommandLimits limits, out UrlCommand[] commands, out string? error)
    {
        commands = [];
        error = "invalidLink";
        if (SchemeOf(value) is not { } scheme || HasControl(value)) return false;
        ReadOnlySpan<char> target = value.AsSpan(scheme.Length + 1);
        bool slashes = target.StartsWith("//", StringComparison.Ordinal);
        if (slashes) target = target[2..];

        // A dotted host distinguishes the direct meowchan:// form from the reserved action names.
        if (scheme == LegacyScheme)
        {
            if (!slashes) return false;
            if (!Authority(target).Contains('.'))
                return TryParseEncodedLink(target, limits, out commands, out error);
        }

        int prefix = HttpPrefixLength(target);
        if (!slashes && prefix == 0) return false;
        // An empty port would turn e.g. file:///tmp into an HTTPS address with host "file".
        if (Authority(target[prefix..]).EndsWith(":", StringComparison.Ordinal)) return false;
        if (target.Length > limits.UrlBytes)
        {
            error = "urlTooLong";
            return false;
        }
        // The entire suffix is one URL. Preserve its escapes, query separators and fragment verbatim.
        string address = prefix == 0 ? string.Concat("https://", target) : target.ToString();
        if (Validate(address, limits) is { } problem)
        {
            if (problem == UrlResult.UrlTooLong) error = "urlTooLong";
            return false;
        }
        commands = [new(scheme == AddScheme ? UrlAction.Add : UrlAction.Open, address, FromScheme: true, Scheme: scheme)];
        error = null;
        return true;
    }

    private static bool TryParseEncodedLink(ReadOnlySpan<char> target, UrlCommandLimits limits,
        out UrlCommand[] commands, out string? error)
    {
        commands = [];
        error = "invalidLink";
        if (target.Contains('#')) return false;
        int query = target.IndexOf('?');
        if (query < 0 || !TryAction(target[..query], out UrlAction action)) return false;

        var parsed = new List<UrlCommand>();
        ReadOnlySpan<char> parameters = target[(query + 1)..];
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
            parsed.Add(new(action, url, FromScheme: true, Scheme: LegacyScheme));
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
