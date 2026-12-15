using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace MeowChan.Desktop;

internal static partial class YtDlpVideoUrl
{
    internal const int MaximumInputLength = 2048;

    // Rebuild the input from the video identifier. Tracking parameters and arbitrary extractor options never enter argv.
    internal static Uri? Parse(string? input)
    {
        if (input is not { Length: > 0 and <= MaximumInputLength } || input.Any(char.IsControl)) return null;
        input = input.Trim();
        if (input.Any(char.IsWhiteSpace) || !Uri.TryCreate(input, UriKind.Absolute, out Uri? uri)
            || !uri.IsWellFormedOriginalString() || uri.Scheme is not ("https" or "http")
            || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0
            || uri.GetComponents(UriComponents.StrongAuthority, UriFormat.UriEscaped).Contains('@')) return null;

        string host = uri.IdnHost;
        string path = uri.AbsolutePath;
        string[] parameters = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        if (host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be")
        {
            string? id = null;
            bool watch = host != "youtu.be" && path == "/watch";
            foreach (string parameter in parameters)
            {
                string[] pair = parameter.Split('=', 2);
                switch (pair[0])
                {
                    case "v" when watch && id == null && pair.Length == 2: id = pair[1]; break;
                    case "si" or "t" or "start" or "feature" or "pp" or "ab_channel": break;
                    default: return null;
                }
            }
            if (!watch)
            {
                string prefix = host == "youtu.be" ? "/" : "/shorts/";
                if (!path.StartsWith(prefix, StringComparison.Ordinal)) return null;
                id = path[prefix.Length..];
            }
            return id != null && YouTubeId().IsMatch(id) ? new Uri("https://www.youtube.com/watch?v=" + id) : null;
        }

        if (host is not ("x.com" or "www.x.com" or "twitter.com" or "www.twitter.com")
            || parameters.Any(parameter => parameter.Split('=', 2)[0] is not ("s" or "t" or "ref_src"))) return null;
        Match status = TwitterStatus().Match(path);
        return status.Success ? new Uri("https://x.com" + status.Value.TrimEnd('/')) : null;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{11}\z", RegexOptions.CultureInvariant)]
    private static partial Regex YouTubeId();

    [GeneratedRegex(@"\A/(?:[A-Za-z0-9_]{1,15}|i/web)/status/[0-9]{1,20}(?:/video/[1-9][0-9]?)?/?\z", RegexOptions.CultureInvariant)]
    private static partial Regex TwitterStatus();
}
