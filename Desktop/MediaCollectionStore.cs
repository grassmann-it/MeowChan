using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

/// <summary>Culture-independent filter terms, without page state or any materialized matches.</summary>
internal sealed record MediaCollectionTerm(MediaFilterField Field, string Value, bool Exclude, string? Scope, ResourceId? Resource)
{
    internal static MediaCollectionTerm From(MediaFilterTerm term) => new(term.Field, term.Value, term.Exclude, term.Scope, term.Resource);

    internal MediaFilterTerm ToFilterTerm()
    {
        if (!Enum.IsDefined(Field) || !MediaFilterTerm.HasQueryText(Field) || Value is null || Value.Length > 4096
            || Scope is { Length: > 4096 } || (Scope is not null) != (Field is MediaFilterField.Board or MediaFilterField.SourceCategory)
            || (Resource is not null) != (Field == MediaFilterField.Thread)
            || Resource is { } resource && (string.IsNullOrEmpty(resource.Source) || string.IsNullOrEmpty(resource.Board)
                || resource.Thread != Value || string.IsNullOrEmpty(resource.Thread)
                || resource.Source.Length > 4096 || resource.Board.Length > 4096)
            || Field is MediaFilterField.Favorite or MediaFilterField.Missing or MediaFilterField.Untagged && Value.Length != 0)
            throw new InvalidDataException("Invalid media collection filter term.");
        return new(Field, Value, Exclude, Scope, Resource);
    }
}

internal sealed record MediaCollectionDefinition(ArchiveTagMatch TagMatch, MediaCollectionTerm[] Terms)
{
    internal static MediaCollectionDefinition Capture(IEnumerable<MediaFilterTerm> terms, ArchiveTagMatch tagMatch)
    {
        MediaCollectionDefinition definition = new(tagMatch, terms.Select(MediaCollectionTerm.From).ToArray());
        _ = definition.FilterTerms();
        return definition;
    }

    internal MediaFilterTerm[] FilterTerms()
    {
        if (!Enum.IsDefined(TagMatch) || Terms is not { Length: <= 4096 } || Terms.Any(term => term is null))
            throw new InvalidDataException("Invalid media collection definition.");
        MediaFilterTerm[] terms = Terms.Select(term => term.ToFilterTerm()).ToArray();
        if (terms.DistinctBy(MediaFilterTermSet.Identity).Count() != terms.Length
            || terms.Count(term => term.Field == MediaFilterField.Name) > 1 || terms.Count(term => term.Field == MediaFilterField.Rating) > 1
            || terms.Count(term => term.Field == MediaFilterField.In) > 1)
            throw new InvalidDataException("Duplicate media collection filter terms.");
        _ = MediaFilterTerms.ToFilter(terms, TagMatch);
        _ = MediaPageTermFilter.From(terms);
        return terms;
    }
}

internal sealed record SavedMediaCollection(Guid Id, string Name, MediaCollectionDefinition Definition);
internal sealed record MediaCollectionSnapshot(long Revision, IReadOnlyList<SavedMediaCollection> Searches, string Identity);
internal sealed class MediaCollectionRevisionException(MediaCollectionSnapshot snapshot) : IOException("Saved media collections changed.")
{
    internal MediaCollectionSnapshot Snapshot { get; } = snapshot;
}

/// <summary>An independent part of the private profile, with the saved-search envelope, names and limits.</summary>
internal sealed class MediaCollectionStore(ProfileLease lease)
{
    private const int Version = 1;
    private readonly string _path = Path.Combine(lease.ProfileDirectory, SavedArchiveSearchStore.MediaCollectionsFileName);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters =
        {
            new JsonStringEnumConverter<ArchiveTagMatch>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<MediaFilterField>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
        }
    };
    private sealed record Document(int SchemaVersion, long Revision, SavedMediaCollection[] Searches);

    internal Task<MediaCollectionSnapshot> ReadAsync(CancellationToken token = default) =>
        Task.Run(() => lease.RunExclusive(Read), token);

    internal Task<MediaCollectionSnapshot> CreateAsync(MediaCollectionSnapshot expected, string name, MediaCollectionDefinition definition,
        CancellationToken token) => ChangeAsync(expected, searches => searches.Add(new(Guid.NewGuid(), Name(name), definition)), token);

    internal Task<MediaCollectionSnapshot> RenameAsync(MediaCollectionSnapshot expected, Guid id, string name, CancellationToken token) =>
        ChangeAsync(expected, searches =>
        {
            int index = Find(searches, id);
            searches[index] = searches[index] with { Name = Name(name) };
        }, token);

    internal Task<MediaCollectionSnapshot> ReplaceDefinitionAsync(MediaCollectionSnapshot expected, Guid id,
        MediaCollectionDefinition definition, CancellationToken token) =>
        ChangeAsync(expected, searches =>
        {
            int index = Find(searches, id);
            searches[index] = searches[index] with { Definition = definition };
        }, token);

    internal Task<MediaCollectionSnapshot> DeleteAsync(MediaCollectionSnapshot expected, Guid id, CancellationToken token) =>
        ChangeAsync(expected, searches => searches.RemoveAt(Find(searches, id)), token);

    private static string Name(string name) => SavedArchiveSearchStore.ValidateName(name);

    private static int Find(List<SavedMediaCollection> searches, Guid id)
    {
        int index = searches.FindIndex(search => search.Id == id);
        return index >= 0 ? index : throw new InvalidOperationException("The selected collection no longer exists.");
    }

    private Task<MediaCollectionSnapshot> ChangeAsync(MediaCollectionSnapshot expected, Action<List<SavedMediaCollection>> change,
        CancellationToken token)
    {
        ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter(token);
        return Task.Run(() =>
        {
            using (admission)
            {
                return lease.RunStoreWrite(admission, () =>
                {
                    token.ThrowIfCancellationRequested();
                    MediaCollectionSnapshot current = Read();
                    if (current.Revision != expected.Revision || current.Identity != expected.Identity)
                        throw new MediaCollectionRevisionException(current);
                    List<SavedMediaCollection> searches = current.Searches.ToList();
                    change(searches);
                    if (searches.Count > current.Searches.Count && searches.Count > lease.StoreLimits.SavedSearches)
                        throw PrivateStoreLimit.Refusal(PrivateStoreLimitKind.SavedSearches, lease.StoreLimits.SavedSearches,
                            "The saved search limit is reached.");
                    Document next = new(Version, checked(current.Revision + 1), searches.ToArray());
                    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(next, Json);
                    if (bytes.Length > SavedArchiveSearchStore.MaximumFileBytes) throw new InvalidDataException("Saved media collections are too large.");
                    MediaCollectionSnapshot committed = Validate(next, bytes);
                    AtomicJsonFile.ReplaceUnderLease(_path, bytes, lease.EnsureDirectoryIdentity, token);
                    return committed;
                });
            }
        });
    }

    private MediaCollectionSnapshot Read()
    {
        lease.EnsureDirectoryIdentity();
        string? text = GalleryDiskReadStream.ReadBoundedText(_path, SavedArchiveSearchStore.MaximumFileBytes);
        if (text is null) return new(0, [], string.Empty);
        return Validate(JsonSerializer.Deserialize<Document>(text, Json), Encoding.UTF8.GetBytes(text));
    }

    private static MediaCollectionSnapshot Validate(Document? document, byte[] bytes)
    {
        if (document is not { SchemaVersion: Version, Revision: >= 0, Searches: { Length: <= ProfileStoreLimits.SavedSearchCeiling } })
            throw new InvalidDataException("Unsupported saved media collections.");
        HashSet<Guid> ids = [];
        foreach (SavedMediaCollection search in document.Searches)
        {
            if (search is null || search.Id == Guid.Empty || !ids.Add(search.Id) || Name(search.Name) != search.Name || search.Definition is null)
                throw new InvalidDataException("Invalid saved media collection.");
            _ = search.Definition.FilterTerms();
        }
        return new(document.Revision, Array.AsReadOnly(document.Searches), Convert.ToHexString(SHA256.HashData(bytes)));
    }
}
