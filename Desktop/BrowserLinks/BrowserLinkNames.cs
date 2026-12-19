using System;
using System.Collections.Generic;
using System.Linq;

namespace MeowChan.Desktop;

internal static class BrowserLinkNames
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https", "file", "ftp", "ftps", "sftp", "ws", "wss", "ssh", "telnet", "smb", "nfs", "dav", "davs",
        "ldap", "ldaps", "gopher", "git", "svn", "rtsp", "rtmp", "news", "nntp", "feed", "webcal", "webcals",
        "mailto", "imap", "pop", "smtp", "tel", "sms", "smsto", "mms", "sip", "sips", "irc", "ircs", "xmpp", "geo",
        "data", "javascript", "vbscript", "about", "blob", "filesystem", "view-source", "resource", "jar", "cid",
        "chrome", "edge", "opera", "brave", "firefox", "safari", "devtools", "moz-extension", "intent", "market",
        "shell", "search", "search-ms", "settings", "windows", "microsoft-edge", "calculator", "maps", "facetime",
        "itms", "itms-apps", "magnet", "bitcoin", "ethereum", "steam", "zoommtg", "zoomus", "skype", "slack",
        "discord", "spotify", "tg", "whatsapp", "vscode", "vscode-insiders", "teams", "urn", "uuid"
    };

    internal static string? Error(string? name, int maximum)
    {
        // A single letter also denotes a Windows drive.
        if (name == null || name.Length < 2 || !char.IsAsciiLetter(name[0])) return "syntax";
        if (name.Length > Math.Min(maximum, Config.CustomSchemeLengthMaximum)) return "length";
        if (name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))) return "syntax";
        if (UrlCommandParser.Schemes.Contains(name, StringComparer.OrdinalIgnoreCase) || Reserved.Contains(name) ||
            name.StartsWith("ms-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("x-", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("chrome-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("edge-", StringComparison.OrdinalIgnoreCase))
            return "reserved";
        return null;
    }
}
