namespace MeowChan.Storage;

using System.IO;
using MeowChan.Persistence;

/// <summary>In-memory evidence for the exact original and manifest file verified by the media writer.</summary>
internal sealed record VerifiedOriginalStamp(string OriginalPath, RegularProfileFileIdentity File, RegularProfileFileIdentity Manifest)
{
    internal static VerifiedOriginalStamp? Create(string path, RegularProfileFileIdentity? file, RegularProfileFileIdentity? manifest)
    {
        if (file is not { } original || manifest is not { } revision) return null;
        VerifiedOriginalStamp verified = new(path, original, revision);
        return verified.Matches() ? verified : null;
    }

    internal bool Matches() => RegularProfileFile.TryGetIdentity(OriginalPath) == File
        && RegularProfileFile.TryGetIdentity(Path.Combine(Path.GetDirectoryName(OriginalPath)!, MediaStore.ManifestFileName)) == Manifest;
}
