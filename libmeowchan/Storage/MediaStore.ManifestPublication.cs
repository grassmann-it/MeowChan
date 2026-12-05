using System;
using System.IO;
using System.Security.Cryptography;
using MeowChan.Persistence;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    // While the writer claims the current generation, passive readers can still open it
    // under this name. A crash before publishing the replacement has the same read path.
    private const string ClaimedManifest = ".meowchan-manifest-publishing.json";

    private sealed class ManifestChangedException() : IOException("The media manifest changed during publication.");

    private static void MoveManifestWithoutReplacement(string from, string to)
    {
        if (OperatingSystem.IsWindows()) File.Move(from, to);
        else
        {
            using var directory = ProfileDirectoryIdentity.OpenDirectory(Path.GetDirectoryName(to)!);
            int error = PosixExclusiveRename.Move(directory, Path.GetFileName(from), directory, Path.GetFileName(to));
            if (error != 0) throw new IOException($"Could not reserve the manifest generation (errno {error}).");
        }
    }

    private static void RecoverClaimedManifest(string directory)
    {
        string claimed = Path.Combine(directory, ClaimedManifest);
        try { using var file = RegularProfileFile.OpenRead(claimed); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        RestoreClaim(claimed, Path.Combine(directory, ManifestFileName));
    }

    private static void RestoreClaim(string claimed, string primary)
    {
        try { MoveManifestWithoutReplacement(claimed, primary); }
        catch (IOException) when (File.Exists(primary))
        {
            // A non-cooperating publisher filled the name, or the process stopped
            // after the new publication. Preserve both generations.
            MoveManifestWithoutReplacement(claimed, primary + ".recovered-" + Guid.NewGuid().ToString("N"));
        }
    }

    private void PublishManifest(string temporary, string primary, ManifestRead expected)
    {
        string claimed = Path.Combine(Path.GetDirectoryName(primary)!, ClaimedManifest);
        bool hasClaim = false;
        try
        {
            if (!expected.Missing)
            {
                if (expected.Identity is { } identity && RegularProfileFile.TryGetIdentity(primary) != identity)
                    throw new ManifestChangedException();
                try { MoveManifestWithoutReplacement(primary, claimed); }
                catch (IOException) when (!File.Exists(primary)) { throw new ManifestChangedException(); }
                hasClaim = true;
                using (var previous = RegularProfileFile.OpenRead(claimed))
                {
                    if (expected.Generation == null || previous.Length > MaximumManifestBytes
                        || !Convert.ToHexStringLower(SHA256.HashData(previous)).Equals(expected.Generation, StringComparison.Ordinal))
                        throw new ManifestChangedException();
                }
            }

            try { _moveFile(temporary, primary, false); }
            catch (IOException) when (File.Exists(primary)) { throw new ManifestChangedException(); }
            if (hasClaim)
            {
                if (expected.Corrupt) MoveManifestWithoutReplacement(claimed, primary + ".corrupt-" + Guid.NewGuid().ToString("N"));
                else if (expected.Indented)
                    MoveManifestWithoutReplacement(claimed, primary + ".pre-compact-" + Guid.NewGuid().ToString("N"));
                else File.Delete(claimed);
                hasClaim = false;
            }
        }
        finally
        {
            if (hasClaim) RestoreClaim(claimed, primary);
        }
    }
}
