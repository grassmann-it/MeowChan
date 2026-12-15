using System;

namespace MeowChan.Http;

internal static class OriginalMediaUri
{
    internal static bool IsAllowed(Uri uri, string? sourceId = null) => uri.IsAbsoluteUri && uri.Scheme is ("http" or "https")
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
        && (uri.IsDefaultPort || IsMagratheaOriginal(uri, sourceId));

    private static bool IsMagratheaOriginal(Uri uri, string? sourceId)
    {
        const string prefix = "/.media/";
        string path = uri.AbsolutePath;
        if (sourceId != "magrathea" || uri.Scheme != "https" || uri.IdnHost != "magrathea.endchan.net" || uri.Port != 8443
            || uri.Query.Length != 0 || !path.StartsWith(prefix, StringComparison.Ordinal) || path.Length <= prefix.Length)
            return false;
        foreach (char character in path.AsSpan(prefix.Length))
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_'))
                return false;
        return true;
    }
}
