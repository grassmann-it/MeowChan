using System;

namespace MeowChan.Boards.Base;

// These official sources fetch the whole, numbered live catalog in one response.
internal static class CatalogEndgameSource
{
    private static (string BoardHost, string MetadataHost)? Route(string source) => source switch
    {
        "4chan" => ("boards.4chan.org", "a.4cdn.org"),
        "8kun" => ("8kun.top", "8kun.top"),
        _ => null
    };

    internal static bool Supports(string source) => Route(source) != null;

    internal static Uri? CatalogEndpoint(string source, string board, Uri canonicalBoard)
    {
        if (Route(source) is not { } route || board.Length == 0 || !canonicalBoard.IsAbsoluteUri) return null;
        foreach (char character in board)
            if (!char.IsAsciiLetterOrDigit(character) && character != '_') return null;
        return canonicalBoard.AbsoluteUri == $"https://{route.BoardHost}/{board}/"
            ? new Uri($"https://{route.MetadataHost}/{board}/catalog.json") : null;
    }
}
