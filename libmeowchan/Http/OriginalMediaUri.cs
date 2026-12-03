using System;

namespace MeowChan.Http;

internal static class OriginalMediaUri
{
    internal static bool IsAllowed(Uri uri) => uri.IsAbsoluteUri && uri.Scheme is ("http" or "https")
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.IsDefaultPort;
}
