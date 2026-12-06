using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using MeowChan.Persistence;

namespace MeowChan.Tags;

internal enum SavedFilterStoreError
{
    InvalidName,
    InvalidQuery,
    DuplicateName,
    UnknownFilter,
    LimitReached
}

internal sealed class SavedFilterStoreException(SavedFilterStoreError error) : Exception("The saved filter operation was rejected: " + error + ".")
{
    internal SavedFilterStoreError Error { get; } = error;
}

/// <summary>Persistent, profile-local saved media filter queries. Reads are cheap; writes are atomic.</summary>
internal sealed class SavedFilterStore
{
    internal const string FileName = "saved-filters.json";
    internal const int Version = 1;
    internal const int MaximumNameLength = 128;
    internal const int DefaultMaximumSavedFilters = 128;
    internal const int MinimumMaximumSavedFilters = 8;
    internal const int MaximumMaximumSavedFilters = 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly ProfileLease _lease;
    private readonly string _path;

    internal SavedFilterStore(string profileDirectory, ProfileLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lease.EnsureMatches(profileDirectory);
        _lease = lease;
        _path = Path.Combine(lease.ProfileDirectory, FileName);
    }

    private int _maximumSavedFilters = DefaultMaximumSavedFilters;

    /// <summary>Maximum number of saved filters this store will accept.</summary>
    internal int MaximumSavedFilters
    {
        get => Volatile.Read(ref _maximumSavedFilters);
        set
        {
            if (value is < MinimumMaximumSavedFilters or > MaximumMaximumSavedFilters)
                throw new ArgumentOutOfRangeException(nameof(value));
            Volatile.Write(ref _maximumSavedFilters, value);
        }
    }

    /// <summary>Loads the saved filters without writing.</summary>
    internal SavedFilterSnapshot Load()
    {
        return _lease.RunExclusive(() => new SavedFilterSnapshot(Read().Filters));
    }

    /// <summary>Saves a new filter with the given name and query text.</summary>
    internal SavedFilterSnapshot Save(string? name, string? queryText, CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(token);
        return SaveAdmitted(name, queryText, anyTags: false, admission, token);
    }

    internal SavedFilterSnapshot SaveAdmitted(string? name, string? queryText, bool anyTags, ProfileAdmissionToken admission,
        CancellationToken token)
    {
        string parsed = RequireName(name);
        if (string.IsNullOrWhiteSpace(queryText)) throw new SavedFilterStoreException(SavedFilterStoreError.InvalidQuery);
        return Mutate(admission, model =>
        {
            if (model.Filters.Any(filter => string.Equals(filter.Name, parsed, StringComparison.OrdinalIgnoreCase)))
                throw new SavedFilterStoreException(SavedFilterStoreError.DuplicateName);
            if (model.Filters.Count >= MaximumSavedFilters)
                throw new SavedFilterStoreException(SavedFilterStoreError.LimitReached);
            SavedFilter filter = new(Guid.NewGuid(), parsed, queryText, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), anyTags, UsesSourceKinds: true);
            model.Filters.Add(filter);
        }, token);
    }

    /// <summary>Renames an existing saved filter.</summary>
    internal SavedFilterSnapshot Rename(Guid id, string? name, CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(token);
        string parsed = RequireName(name);
        return Mutate(admission, model =>
        {
            int index = model.Filters.FindIndex(filter => filter.Id == id);
            if (index < 0) throw new SavedFilterStoreException(SavedFilterStoreError.UnknownFilter);
            if (model.Filters.Any(filter => filter.Id != id
                && string.Equals(filter.Name, parsed, StringComparison.OrdinalIgnoreCase)))
                throw new SavedFilterStoreException(SavedFilterStoreError.DuplicateName);
            model.Filters[index] = model.Filters[index] with { Name = parsed };
        }, token);
    }

    /// <summary>Deletes a saved filter.</summary>
    internal SavedFilterSnapshot Delete(Guid id, CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(token);
        return DeleteAdmitted(id, admission, token);
    }

    internal SavedFilterSnapshot DeleteAdmitted(Guid id, ProfileAdmissionToken admission, CancellationToken token) =>
        Mutate(admission, model =>
        {
            int index = model.Filters.FindIndex(filter => filter.Id == id);
            if (index < 0) throw new SavedFilterStoreException(SavedFilterStoreError.UnknownFilter);
            model.Filters.RemoveAt(index);
        }, token);

    private static string RequireName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name!.Length > MaximumNameLength)
            throw new SavedFilterStoreException(SavedFilterStoreError.InvalidName);
        string trimmed = name.Trim();
        if (trimmed.Any(char.IsControl)) throw new SavedFilterStoreException(SavedFilterStoreError.InvalidName);
        return trimmed;
    }

    private SavedFilterSnapshot Mutate(ProfileAdmissionToken admission, Action<Model> change, CancellationToken token)
    {
        return _lease.RunStoreWrite(admission, () =>
        {
            token.ThrowIfCancellationRequested();
            Model model = Read();
            change(model);
            byte[] next = Serialize(model);
            if (next.Length > MaximumBytes)
                throw new SavedFilterStoreException(SavedFilterStoreError.LimitReached);
            AtomicJsonFile.WriteAllUtf8(_path, next, backupCurrentFile: true, token, allowEquivalentWindowsAcl: true, checkAuthority: _lease.EnsureDirectoryIdentity);
            return new SavedFilterSnapshot(model.Filters);
        });
    }

    private Model Read()
    {
        _lease.EnsureDirectoryIdentity();
        try
        {
            byte[] bytes = ReadDocumentBytes(_path);
            return Parse(bytes);
        }
        catch (FileNotFoundException)
        {
            return new Model();
        }
    }

    private static byte[] ReadDocumentBytes(string path)
    {
        using FileStream stream = RegularProfileFile.OpenRead(path);
        long length = stream.Length;
        if (length > MaximumBytes) throw new InvalidDataException("The saved filter index is too large.");
        byte[] bytes = new byte[checked((int)length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static Model Parse(ReadOnlySpan<byte> bytes)
    {
        try
        {
            string json = StrictUtf8.GetString(bytes);
            if (json.Length > 0 && json[0] == '﻿') json = json[1..];
            using JsonDocument parsed = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement root = parsed.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid saved filter document.");
            int version = root.GetProperty("Version").GetInt32();
            if (version != Version) throw new InvalidDataException("Invalid saved filter document.");
            Model model = new();
            JsonElement filters = root.GetProperty("Filters");
            if (filters.GetArrayLength() > MaximumMaximumSavedFilters) throw new InvalidDataException("Invalid saved filter document.");
            HashSet<Guid> ids = [];
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement item in filters.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid saved filter document.");
                Guid id = Guid.ParseExact(item.GetProperty("Id").GetString()!, "D");
                string name = item.GetProperty("Name").GetString()!;
                string queryText = item.GetProperty("QueryText").GetString()!;
                long createdAt = item.GetProperty("CreatedAt").GetInt64();
                bool anyTags = item.TryGetProperty("AnyTags", out JsonElement any) && any.GetBoolean();
                bool usesSourceKinds = item.TryGetProperty("UsesSourceKinds", out JsonElement origins) && origins.GetBoolean();
                if (id == Guid.Empty || !ids.Add(id) || string.IsNullOrWhiteSpace(name) || name.Length > MaximumNameLength
                    || name != name.Trim() || name.Any(char.IsControl) || !names.Add(name) || string.IsNullOrWhiteSpace(queryText))
                    throw new InvalidDataException("Invalid saved filter document.");
                model.Filters.Add(new SavedFilter(id, name, queryText, createdAt, anyTags, usesSourceKinds));
            }
            return model;
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException or ArgumentException
            or InvalidOperationException or FormatException or OverflowException or KeyNotFoundException)
        {
            throw new InvalidDataException("Invalid saved filter document.");
        }
    }

    private static byte[] Serialize(Model model)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("Version", Version);
            writer.WriteStartArray("Filters");
            foreach (SavedFilter filter in model.Filters)
            {
                writer.WriteStartObject();
                writer.WriteString("Id", filter.Id.ToString("D"));
                writer.WriteString("Name", filter.Name);
                writer.WriteString("QueryText", filter.QueryText);
                writer.WriteNumber("CreatedAt", filter.CreatedAt);
                if (filter.AnyTags) writer.WriteBoolean("AnyTags", true);
                if (filter.UsesSourceKinds) writer.WriteBoolean("UsesSourceKinds", true);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private const int MaximumBytes = 16 * 1024 * 1024;

    private sealed class Model
    {
        internal readonly List<SavedFilter> Filters = new();

    }
}

/// <summary>Immutable snapshot of the saved filter store.</summary>
internal sealed class SavedFilterSnapshot
{
    private readonly IReadOnlyList<SavedFilter> _filters;

    internal SavedFilterSnapshot(IEnumerable<SavedFilter> filters)
    {
        _filters = Array.AsReadOnly(filters.ToArray());
    }

    internal IReadOnlyList<SavedFilter> Filters => _filters;

    internal SavedFilter? Find(Guid id) => _filters.FirstOrDefault(filter => filter.Id == id);
}
