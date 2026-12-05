using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace MeowChan.Persistence;

/// <summary>Facts from one token pass, before catalog records are deserialized and validated.</summary>
internal sealed record BooruCatalogJsonInspection(int? Version, bool Malformed = false, bool InvalidMarker = false,
    bool RepeatedProperty = false, bool NullCollection = false, bool UndecodableProperty = false)
{
    internal static readonly BooruCatalogJsonInspection Damaged = new(null, Malformed: true);

    // Sharing a verdict requires an object ID as well as size and change time.
    internal static RegularProfileFileIdentity? FileIdentity(FileStream file) =>
        RegularProfileFile.TryGetIdentity(file) is { } identity && (identity.Inode != 0 || identity.InodeHigh != 0)
            ? identity : null;

    internal static BooruCatalogJsonInspection Read(ReadOnlySpan<byte> bytes)
    {
        bool bom = bytes.StartsWith(Encoding.UTF8.Preamble);
        if (bom) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        Utf8JsonReader reader = new(bytes);
        Scanner scanner = new(checkCollections: true);
        return scanner.Scan(ref reader, bom, CancellationToken.None) ? scanner.Result : Damaged;
    }

    internal sealed class Scanner(bool checkCollections)
    {
        private readonly List<HashSet<string>?> _properties = new();
        private int? _version, _ignoredDepth;
        private bool _marker, _invalidMarker, _repeatedProperty, _checkNull, _nullCollection, _malformedName;

        internal BooruCatalogJsonInspection Result => new(_version, InvalidMarker: _invalidMarker,
            RepeatedProperty: _repeatedProperty, NullCollection: _nullCollection, UndecodableProperty: _malformedName);

        internal bool Scan(ref Utf8JsonReader reader, bool hasUtf8Bom, CancellationToken token)
        {
            try
            {
                while (reader.Read())
                {
                    if (_marker)
                    {
                        if (_version is not null || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out int value))
                            _invalidMarker = true;
                        else
                            _version = value;
                        _marker = false;
                    }
                    string? name = null;
                    if (reader.TokenType == JsonTokenType.PropertyName)
                    {
                        if (reader.CurrentDepth == 1)
                        {
                            token.ThrowIfCancellationRequested();
                            name = ReadName(ref reader, hasUtf8Bom);
                            _marker = string.Equals(name, "version", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(name, "schemaVersion", StringComparison.OrdinalIgnoreCase);
                        }
                        else if (checkCollections)
                        {
                            try { name = reader.GetString(); }
                            catch (InvalidOperationException) { _malformedName = true; }
                        }
                    }
                    if (checkCollections) ReadStructure(ref reader, name);
                }
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or DecoderFallbackException)
            {
                return false;
            }
            return true;
        }

        private static string? ReadName(ref Utf8JsonReader reader, bool hasUtf8Bom)
        {
            try { return reader.GetString(); }
            catch (InvalidOperationException error) when (hasUtf8Bom && error.InnerException is DecoderFallbackException)
            {
                // A BOM document may have a replacement character in a name, which cannot match the marker.
                return null;
            }
        }

        private void ReadStructure(ref Utf8JsonReader reader, string? name)
        {
            if (_checkNull)
            {
                _nullCollection |= reader.TokenType == JsonTokenType.Null;
                _checkNull = false;
            }
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                // Reuse a set at each object depth throughout the scan.
                while (_properties.Count <= reader.CurrentDepth) _properties.Add(null);
                (_properties[reader.CurrentDepth] ??= new(StringComparer.Ordinal)).Clear();
            }
            if (reader.TokenType != JsonTokenType.PropertyName) return;
            if (name is null) _malformedName = true;
            else if (!_properties[reader.CurrentDepth - 1]!.Add(name)) _repeatedProperty = true;

            // Null collection checks descend into catalog records and their claims, while duplicate checks
            // cover every object, including values the catalog does not deserialize.
            if (_ignoredDepth is { } depth && reader.CurrentDepth > depth) return;
            _checkNull = name is "posts" or "watchers" or "findings" or "tags" or "media" or "knownPostIds";
            _ignoredDepth = _checkNull || name == "post" ? null : reader.CurrentDepth;
        }
    }
}
