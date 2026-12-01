using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MeowChan.Booru;

namespace MeowChan.Persistence;

internal static class BooruTabDraftPrivacy
{
    internal const string FileName = "booru-search-tabs.json";
    internal const string TitlesFileName = "booru-tab-titles.json";
    internal const int MaximumFileBytes = 16 * 1024 * 1024;
    internal const int MaximumTitlesBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonDocumentOptions Document = new() { MaxDepth = 16, AllowDuplicateProperties = false };

    // Match assignments in a complete or partial paste, regardless of the currently selected source.
    private static readonly Regex AccountAssignment = new(@"(?:^|[^a-z0-9_])(?:api_key|user_id)\s*=",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // Restrict Philomena's "key" parameter to a query field on the official host.
    // A pasted absolute URL can start immediately after a tag. Bare hosts still need a delimiter.
    // Match escaped letters without decoding query values into new fields.
    private static readonly Regex DerpibooruKeyAssignment = new(
        $@"(?:https?://|(?:^|[\s""'(<])(?://)?){Regex.Escape(DerpibooruRules.Host)}\.?(?::[0-9]+)?"
        + @"(?:/[^?#\s""'<>]*)?\?(?:[^&#\s""'<>]*&)*(?:k|%[46]b)(?:e|%[46]5)(?:y|%[57]9)=",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool HasAccountFields(string? input) => input is not null && (AccountAssignment.IsMatch(input)
        || DerpibooruKeyAssignment.IsMatch(input)
        || input.Contains('%') && AccountAssignment.IsMatch(Uri.UnescapeDataString(input)));

    // Interrupted writes and quarantined tab files are local recovery material.
    internal static bool IsLocalResidue(string name)
    {
        const string stagePrefix = "." + FileName + ".";
        const string stageSuffix = ".tmp";
        if (Path.GetFileName(name).Length != name.Length) return false;
        return name.Equals("." + FileName + stageSuffix, StringComparison.OrdinalIgnoreCase)
            || name.Equals(FileName + ".bak", StringComparison.OrdinalIgnoreCase)
            || name.Equals(FileName + ".bad", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(FileName + ".bad-", StringComparison.OrdinalIgnoreCase)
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
        foreach (string name in names.Where(name => name.Equals(FileName, StringComparison.OrdinalIgnoreCase)))
        {
            SnapshotDocument tabs = Read(root, name, MaximumFileBytes, operation);
            if (tabs.Parse() is not JsonObject document || !DiscardInputs(document)) continue;
            SnapshotReplacement clean = tabs.Replace(document, MaximumFileBytes);
            replacements.Add(name, clean);
            digestChanges[Digest(Encoding.UTF8.GetBytes(tabs.Text))] = Digest(clean.Bytes);
        }
        if (digestChanges.Count == 0) return replacements;

        // Sidecar titles are bound to the exact primary text, including after interrupted writes.
        foreach (string name in names.Where(name => name.Equals(TitlesFileName, StringComparison.OrdinalIgnoreCase)))
        {
            SnapshotDocument titles = Read(root, name, MaximumTitlesBytes, operation);
            if (titles.Parse() is not JsonObject metadata) continue;
            bool changed = Rebind(metadata, digestChanges);
            changed |= Rebind(metadata["previous"] as JsonObject, digestChanges);
            if (changed) replacements.Add(name, titles.Replace(metadata, MaximumTitlesBytes));
        }
        return replacements;
    }

    private static bool DiscardInputs(JsonObject document)
    {
        // V2 nests the targets under state. Unscoped V1 stores tabs and the start draft at the root.
        JsonObject state = document["state"] as JsonObject ?? document;
        bool changed = DiscardInput(state["startDraft"] as JsonObject) | DiscardInput(state["draft"] as JsonObject);
        if (state["tabs"] is JsonArray tabs)
            foreach (JsonNode? tab in tabs) changed |= DiscardInput(tab as JsonObject);
        return changed;
    }

    private static bool DiscardInput(JsonObject? target)
    {
        if (target?["input"] is not JsonValue value || !value.TryGetValue<string>(out string? input) || !HasAccountFields(input))
            return false;
        target["input"] = null;
        return true;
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
        internal JsonNode? Parse()
        {
            try { return JsonNode.Parse(Text, documentOptions: Document); }
            catch (JsonException) when (!HasAccountFields(Text)) { return null; }
            catch (JsonException) { throw new InvalidDataException("The Booru document could not be sanitized for the snapshot."); }
        }

        internal SnapshotReplacement Replace(JsonObject document, int maximumBytes)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, Json);
            if (bytes.Length > maximumBytes) throw new ProfileDocumentTooLargeException();
            return new(Original.Length, Digest(Original), bytes);
        }
    }
}
