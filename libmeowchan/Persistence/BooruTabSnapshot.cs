using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MeowChan.Persistence;

internal static class BooruTabSnapshot
{
    // Interrupted writes and quarantined tab files are local recovery material.
    internal static bool IsLocalResidue(string name)
    {
        const string stagePrefix = "." + BooruTabDocument.FileName + ".";
        const string stageSuffix = ".tmp";
        if (Path.GetFileName(name).Length != name.Length) return false;
        return name.Equals("." + BooruTabDocument.FileName + stageSuffix, StringComparison.OrdinalIgnoreCase)
            || name.Equals(BooruTabDocument.FileName + ".bak", StringComparison.OrdinalIgnoreCase)
            || name.Equals(BooruTabDocument.FileName + ".bad", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(BooruTabDocument.FileName + ".bad-", StringComparison.OrdinalIgnoreCase)
            || name.Length == stagePrefix.Length + 32 + stageSuffix.Length
                && name.StartsWith(stagePrefix, StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(stageSuffix, StringComparison.OrdinalIgnoreCase)
                && Guid.TryParseExact(name.AsSpan(stagePrefix.Length, 32), "N", out _);
    }

    internal sealed record SnapshotReplacement(long SourceLength, string SourceHash, byte[] Bytes);

    internal static Dictionary<string, SnapshotReplacement> PrepareSnapshotFiles(string root, IEnumerable<string> names,
        ProfileCopyOperation operation)
    {
        Dictionary<string, SnapshotReplacement> replacements = new(StringComparer.Ordinal);
        Dictionary<string, string> digestChanges = new(StringComparer.Ordinal);
        foreach (string name in names.Where(name => name.Equals(BooruTabDocument.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            SnapshotDocument tabs = Read(root, name, BooruTabDocument.MaximumFileBytes, operation);
            JsonObject document;
            try { document = BooruTabDocument.Parse(tabs.Text); }
            catch (JsonException) { throw new InvalidDataException("The Booru tab document could not be converted for the snapshot."); }
            if (!BooruTabDocument.Normalize(document)) continue;
            SnapshotReplacement clean = tabs.Replace(document, BooruTabDocument.MaximumFileBytes);
            replacements.Add(name, clean);
            digestChanges[Digest(Encoding.UTF8.GetBytes(tabs.Text))] = Digest(clean.Bytes);
        }
        if (digestChanges.Count == 0) return replacements;

        // Sidecar titles are bound to the exact primary text, including after interrupted writes.
        foreach (string name in names.Where(name => name.Equals(BooruTabDocument.TitlesFileName, StringComparison.OrdinalIgnoreCase)))
        {
            SnapshotDocument titles = Read(root, name, BooruTabDocument.MaximumTitlesBytes, operation);
            if (ReadTitles(titles.Text) is not { } metadata) continue;
            bool changed = Rebind(metadata, digestChanges);
            changed |= Rebind(metadata["previous"] as JsonObject, digestChanges);
            if (changed) replacements.Add(name, titles.Replace(metadata, BooruTabDocument.MaximumTitlesBytes));
        }
        return replacements;
    }

    private static JsonObject? ReadTitles(string text)
    {
        try { return JsonNode.Parse(text, documentOptions: BooruTabDocument.DocumentOptions) as JsonObject; }
        catch (JsonException) { return null; } // A damaged sidecar cannot be bound to any tab state.
    }

    private static bool Rebind(JsonObject? titles, Dictionary<string, string> digestChanges)
    {
        if (titles?["stateSha256"] is not JsonValue digest || !digest.TryGetValue<string>(out string? value)
            || value is null || !digestChanges.TryGetValue(value, out string? replacement))
            return false;
        titles["stateSha256"] = replacement;
        return true;
    }

    private static SnapshotDocument Read(string root, string name, int maximumBytes, ProfileCopyOperation operation)
    {
        string path = ProfileSnapshot.Child(root, name);
        operation.Report(path);
        using FileStream file = RegularProfileFile.OpenRead(path);
        long length = file.Length;
        if (length > maximumBytes) throw new ProfileDocumentTooLargeException();
        byte[] bytes = new byte[checked((int)length)];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("The Booru document changed during the snapshot.");
        using MemoryStream input = new(bytes, writable: false);
        using StreamReader reader = new(input, Encoding.UTF8);
        return new(bytes, reader.ReadToEnd());
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private sealed record SnapshotDocument(byte[] Original, string Text)
    {
        internal SnapshotReplacement Replace(JsonObject document, int maximumBytes)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, BooruTabDocument.Json);
            if (bytes.Length > maximumBytes) throw new ProfileDocumentTooLargeException();
            return new(Original.Length, Digest(Original), bytes);
        }
    }
}
