namespace MeowChan.Storage;

using System;
using System.IO;
using MeowChan.Persistence;

internal sealed record VerifiedMediaReceipt(VerifiedOriginalStamp Stamp, string Volume, DateTimeOffset VerifiedAt);

/// <summary>Evidence for the exact original and manifest file verified by the media writer.</summary>
internal sealed record VerifiedOriginalStamp(string OriginalPath, RegularProfileFileIdentity File, RegularProfileFileIdentity Manifest)
{
    internal static VerifiedOriginalStamp? Create(string path, RegularProfileFileIdentity? file, RegularProfileFileIdentity? manifest)
    {
        if (file is not { } original || manifest is not { } revision) return null;
        VerifiedOriginalStamp verified = new(path, original, revision);
        return verified.Matches() ? verified : null;
    }

    internal bool Matches() => OriginalMatches() && ManifestMatches();

    internal bool OriginalMatches() => RegularProfileFile.TryGetIdentity(OriginalPath) == File;

    internal bool ManifestMatches() =>
        RegularProfileFile.TryGetIdentity(Path.Combine(Path.GetDirectoryName(OriginalPath)!, MediaStore.ManifestFileName)) == Manifest;
}
