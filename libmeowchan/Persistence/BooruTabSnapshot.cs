using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Http;

namespace MeowChan.Persistence;

internal sealed class BooruTabCacheBlockedException(Exception error)
    : IOException("The saved Booru tabs could not be sanitized.", error);

internal static class BooruTabSnapshot
{
    internal static bool IsOptionalTabFile(string name) =>
        Path.GetFileName(name).Length == name.Length
        && (name.Equals(BooruTabDocument.FileName, StringComparison.OrdinalIgnoreCase)
            || name.Equals(BooruTabDocument.TitlesFileName, StringComparison.OrdinalIgnoreCase));

    // Interrupted writes and quarantined tab files are local recovery material.
    internal static bool IsLocalResidue(string name)
    {
        const string stagePrefix = "." + BooruTabDocument.FileName + ".";
        const string stageSuffix = ".tmp";
        if (Path.GetFileName(name).Length != name.Length) return false;
        return name.Equals("." + BooruTabDocument.FileName + stageSuffix, StringComparison.OrdinalIgnoreCase)
            || name.Equals("." + BooruTabDocument.TitlesFileName + stageSuffix, StringComparison.OrdinalIgnoreCase)
            || name.Equals(BooruTabDocument.FileName + ".bak", StringComparison.OrdinalIgnoreCase)
            || name.Equals(BooruTabDocument.FileName + ".bad", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(BooruTabDocument.FileName + ".bad-", StringComparison.OrdinalIgnoreCase)
            || name.Length == stagePrefix.Length + 32 + stageSuffix.Length
                && name.StartsWith(stagePrefix, StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(stageSuffix, StringComparison.OrdinalIgnoreCase)
                && Guid.TryParseExact(name.AsSpan(stagePrefix.Length, 32), "N", out _);
    }

    internal sealed record SnapshotReplacement(long SourceLength, string SourceHash, byte[] Bytes);

    /// <summary>Redacts cached rows in the published tab file under an already-held profile write lease.</summary>
    internal static void RedactPublished(ProfileLease lease, BooruContentFilter filter, CancellationToken token, bool live = false)
    {
        token.ThrowIfCancellationRequested();
        lease.EnsureDirectoryIdentity();
        string path = Path.Combine(lease.ProfileDirectory, BooruTabDocument.FileName);
        string? text;
        try
        {
            text = ReadMeteredText(path, BooruTabDocument.MaximumFileBytes);
        }
        catch (ProfileDocumentTooLargeException)
        {
            return; // Leave oversized state to the tab store's quarantine path.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException && error is not ProfileLinkedEntryException)
        {
            token.ThrowIfCancellationRequested();
            lease.EnsureDirectoryIdentity();
            throw new BooruTabCacheBlockedException(error);
        }
        if (text is null) return;

        JsonObject document;
        string originalDigest;
        try
        {
            document = BooruTabDocument.Parse(text);
            if (BooruTabDocument.IsUnsupported(document)) return;
            BooruTabDocument.Normalize(document);
            bool catalogLoaded = false;
            BooruCatalogSnapshot? catalog = null;
            bool AllowsPublishedClaim(BooruPostClaim claim)
            {
                if (!filter.Evaluate(claim).IsAllowed) return false;
                if (!catalogLoaded)
                {
                    catalogLoaded = true;
                    catalog = live ? ReadLiveCatalog(lease) : ReadCatalogForSnapshot(lease.ProfileDirectory);
                }
                return catalog?.AllowsCachedClaim(claim, filter) == true;
            }
            if (!BooruTabDocument.RedactCachedRows(document, AllowsPublishedClaim)) return;
            originalDigest = Digest(Encoding.UTF8.GetBytes(text));
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ProfileDocumentTooLargeException)
        {
            return; // Leave unrecognized or damaged state to the tab store's recovery path.
        }

        byte[] bytes = Serialize(document, BooruTabDocument.MaximumFileBytes);
        string titlePath = Path.Combine(lease.ProfileDirectory, BooruTabDocument.TitlesFileName);
        if (ReadPublishedTitles(titlePath, originalDigest) is { } oldTitles)
        {
            JsonObject titles = new()
            {
                ["version"] = 2,
                ["stateSha256"] = Digest(bytes),
                ["tabs"] = oldTitles["tabs"]!.DeepClone(),
                ["previous"] = new JsonObject
                {
                    ["stateSha256"] = originalDigest,
                    ["tabs"] = oldTitles["tabs"]!.DeepClone()
                }
            };
            byte[] metadata = Serialize(titles, BooruTabDocument.MaximumTitlesBytes);
            ReplaceCacheFile(lease, titlePath, metadata, token);
        }
        ReplaceCacheFile(lease, path, bytes, token);
    }

    private static void ReplaceCacheFile(ProfileLease lease, string destination, byte[] contents, CancellationToken token)
    {
        bool staged = false;
        try
        {
            AtomicJsonFile.ReplaceUnderLease(destination, contents, () =>
            {
                lease.EnsureDirectoryIdentity();
                staged = true; // This directory accepted and flushed the new file before the final rename.
            }, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            lease.EnsureDirectoryIdentity();
            // Only a demonstrably obstructed cache entry can be isolated from archive startup.
            string stage = Path.Combine(lease.ProfileDirectory, "." + Path.GetFileName(destination) + ".tmp");
            bool sharingViolation = OperatingSystem.IsWindows() &&
                (error.HResult == unchecked((int)0x80070020) || error.HResult == unchecked((int)0x80070021));
            if (Directory.Exists(stage) || staged && error is UnauthorizedAccessException || sharingViolation)
                throw new BooruTabCacheBlockedException(error);
            throw;
        }
    }

    private static JsonObject? ReadPublishedTitles(string path, string digest)
    {
        try
        {
            string? text = ReadMeteredText(path, BooruTabDocument.MaximumTitlesBytes);
            if (text is null || ReadTitles(text) is not { } titles
                || titles["version"] is not JsonValue version || !version.TryGetValue<int>(out int value)
                || value is not (1 or 2))
                return null;
            return Matches(titles) ? titles
                : value == 2 && titles["previous"] is JsonObject previous && Matches(previous) ? previous : null;
        }
        // This read has no authority over the primary. Keep an inaccessible sidecar in place
        // and commit the redacted rows. Readers only apply titles bound to the exact primary.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { return null; }

        bool Matches(JsonObject set) => set["tabs"] is JsonArray && set["stateSha256"] is JsonValue hash
            && hash.TryGetValue<string>(out string? saved) && saved == digest;
    }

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
            bool changed = BooruTabDocument.Normalize(document);
            BooruContentProfileSnapshot content = BooruContentProfileStore.ReadForSnapshot(root);
            if (BooruTabDocument.RedactsCachedRows(content.State))
                changed |= BooruTabDocument.RedactCachedRows(document, content.Filter, ReadCatalogForSnapshot(root));
            if (!changed) continue;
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

    // The live store shares the lease's held observations and knows which request markers have a live owner.
    private static BooruCatalogSnapshot? ReadLiveCatalog(ProfileLease lease)
    {
        try { return new BooruCatalogStore(lease.ProfileDirectory, lease).Read(sweepTemporaries: false); }
        catch (Exception error) when ((error is IOException or UnauthorizedAccessException or InvalidDataException)
            && error is not ProfileLinkedEntryException)
        { return null; }
    }

    // Saved rows may predate a rating upgrade or an unconfirmed observation of the profile's catalog. A damaged
    // catalog or fence cannot vouch for any row: the copy then keeps only the row identities.
    private static BooruCatalogSnapshot? ReadCatalogForSnapshot(string root)
    {
        try
        {
            return BooruCatalogStore.ReadForSnapshot(root) with
            {
                ContentUnconfirmed = BooruPendingContentStore.ReadForSnapshot(root)
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException && error is not ProfileLinkedEntryException)
        {
            // Includes damage (InvalidDataException) and oversize. The copy itself still decides about linked entries.
            return null;
        }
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
        if (bytes.Length > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes.Length);
        if (file.ReadByte() != -1) throw new InvalidDataException("The Booru document changed during the snapshot.");
        using MemoryStream input = new(bytes, writable: false);
        using StreamReader reader = new(input, Encoding.UTF8);
        return new(bytes, reader.ReadToEnd());
    }

    private static string? ReadMeteredText(string path, int maximumBytes)
    {
        byte[]? bytes = RegularProfileFile.ReadBoundedBytes(path, maximumBytes);
        if (bytes is null) return null;
        if (bytes.Length > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes.Length);
        using MemoryStream input = new(bytes, writable: false);
        using StreamReader reader = new(input, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static byte[] Serialize(JsonObject document, int maximumBytes)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, BooruTabDocument.Json);
        if (bytes.Length > maximumBytes) throw new ProfileDocumentTooLargeException();
        return bytes;
    }

    private sealed record SnapshotDocument(byte[] Original, string Text)
    {
        internal SnapshotReplacement Replace(JsonObject document, int maximumBytes) =>
            new(Original.Length, Digest(Original), Serialize(document, maximumBytes));
    }
}
