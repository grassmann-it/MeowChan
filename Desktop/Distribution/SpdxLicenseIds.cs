using System;
using System.Collections.Generic;
using System.IO;

namespace MeowChan.Desktop.Distribution;

internal static class SpdxLicenseIds
{
    private static readonly Lazy<HashSet<string>> Ids = new(Read);

    internal static bool Contains(string id) => Ids.Value.Contains(id);

    private static HashSet<string> Read()
    {
        using Stream stream = typeof(SpdxLicenseIds).Assembly.GetManifestResourceStream("MeowChan.Marketplace.SpdxLicenseIds.txt")
            ?? throw new InvalidOperationException("Missing bundled SPDX identifiers.");
        using var reader = new StreamReader(stream);
        HashSet<string> ids = new(StringComparer.Ordinal);
        while (reader.ReadLine() is { } id) ids.Add(id);
        return ids;
    }
}
