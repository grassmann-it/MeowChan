using System.Security.Cryptography;

namespace MeowChan.Tests;

/// <summary>
/// The digest of a profile database as its owner sees it. While the owner keeps the database open in WAL mode, commits
/// land in the -wal file first; comparing only the main file would miss them. Reads share the file with its owner.
/// </summary>
internal static class SqliteFileDigest
{
    internal static byte[] Of(string databasePath)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, databasePath, required: true);
        Append(hash, databasePath + "-wal", required: false);
        return hash.GetHashAndReset();
    }

    private static void Append(IncrementalHash hash, string path, bool required)
    {
        if (!required && !File.Exists(path)) return;
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) hash.AppendData(buffer, 0, read);
        hash.AppendData([0xFF]); // separates the main file from its log
    }
}
