using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using MeowChan.Persistence;

namespace MeowChan.Secrets;

/// <summary>The profile holds one opaque selection. Its OS address depends on the live local directory.</summary>
internal static class BooruSecretReference
{
    internal const string FileName = "booru-account-ref";
    internal const string DanbooruUserAgentFileName = "booru-danbooru-user-agent.json";
    private const string Namespace = "MeowChan.Booru.ApiKey.v1";

    internal static bool IsLocalProfileFile(string relativeName)
    {
        ReadOnlySpan<char> name = relativeName;
        const string pendingSuffix = ".pending-";
        // The backup must not publish consent even when a volume accepts an alternate spelling.
        if (name.Equals(DanbooruUserAgentFileName, StringComparison.OrdinalIgnoreCase)) return true;
        if (name.StartsWith(DanbooruUserAgentFileName + pendingSuffix, StringComparison.OrdinalIgnoreCase)
            && IsHexId(name[(DanbooruUserAgentFileName.Length + pendingSuffix.Length)..], ignoreCase: true))
            return true;

        bool ignoreCase = OperatingSystem.IsWindows();
        StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        int pending = name.IndexOf(pendingSuffix, comparison);
        if (pending >= 0)
        {
            if (!IsHexId(name[(pending + pendingSuffix.Length)..], ignoreCase)) return false;
            name = name[..pending];
        }
        if (name.Equals(FileName, comparison)) return true;
        return IsSelectionFile(name);
    }

    private static bool IsHexId(ReadOnlySpan<char> id, bool ignoreCase)
    {
        if (id.Length != 32) return false;
        foreach (char character in id)
            if (!char.IsAsciiHexDigitLower(character) && !(ignoreCase && char.IsAsciiHexDigitUpper(character)))
                return false;
        return true;
    }

    internal static bool IsSelectionFile(ReadOnlySpan<char> name)
    {
        bool ignoreCase = OperatingSystem.IsWindows();
        StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!name.StartsWith(FileName + "-", comparison)) return false;
        ReadOnlySpan<char> slot = name[(FileName.Length + 1)..];
        if (slot.Length != 64) return false;
        foreach (char character in slot)
            if (!char.IsAsciiHexDigitUpper(character) && !(ignoreCase && char.IsAsciiHexDigitLower(character)))
                return false;
        return true;
    }

    internal static Guid? Read(ProfileLease lease) => lease.RunExclusive(() =>
    {
        lease.EnsureDirectoryIdentity();
        return ReadFile(lease);
    });

    internal static string Address(ProfileLease lease, Guid reference) => lease.RunExclusive(() =>
    {
        lease.EnsureDirectoryIdentity();
        if (reference == Guid.Empty || !ProfileDirectoryIdentity.IsOwnedByCurrentUser(lease.ProfileDirectory))
            throw new InvalidDataException("The profile account is not locally bound.");

        ProfileInstanceIdentity identity = ProfileInstanceIdentity.TryRead(lease.ProfileDirectory)
            ?? throw new InvalidDataException("The profile account has no profile identity.");
        string directoryToken = ProfileDirectoryIdentity.Capture(lease.ProfileDirectory).DiscardToken;
        lease.EnsureDirectoryIdentity();
        string path = ProfileInstanceIdentity.PathFingerprint(lease.ProfileDirectory);
        string fingerprint = FormattableString.Invariant($"{identity.Id:N}:{path}:{directoryToken}:{reference:N}");
        return Namespace + "." + Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(fingerprint)));
    });

    internal static void Change(ProfileLease lease, Guid? expected, Guid? next)
    {
        if (next == Guid.Empty) throw new ArgumentException("A profile account reference must be nonempty.", nameof(next));

        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        lease.RunStoreWrite(admission, () =>
        {
            lease.EnsureDirectoryIdentity();
            if (ReadFile(lease) != expected)
                throw new InvalidDataException("The profile account reference changed.");

            string path = Path.Combine(lease.ProfileDirectory, FileName);
            if (next is null)
            {
                File.Delete(path);
                return true;
            }

            string pending = path + ".pending-" + Guid.NewGuid().ToString("N");
            try
            {
                using (FileStream file = new(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(Encoding.ASCII.GetBytes(next.Value.ToString("N")));
                    file.Flush(flushToDisk: true);
                }
                lease.EnsureDirectoryIdentity();
                File.Move(pending, path, overwrite: true);
            }
            finally
            {
                try { File.Delete(pending); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return true;
        });
    }

    private static Guid? ReadFile(ProfileLease lease)
    {
        Span<byte> bytes = stackalloc byte[32];
        try
        {
            using FileStream file = RegularProfileFile.OpenRead(Path.Combine(lease.ProfileDirectory, FileName));
            if (file.Length != bytes.Length)
                throw new InvalidDataException("The profile account reference is invalid.");
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1 || !Guid.TryParseExact(Encoding.ASCII.GetString(bytes), "N", out Guid id)
                || id == Guid.Empty)
                throw new InvalidDataException("The profile account reference is invalid.");
            return id;
        }
        catch (FileNotFoundException) { return null; }
    }
}
