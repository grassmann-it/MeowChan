using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Booru;

internal enum BooruContentProfileState { Missing, Ready, Unsupported, Unreadable }

internal sealed record BooruContentProfileSnapshot(
    BooruContentProfileState State,
    BooruContentSettings Settings,
    BooruContentFilter Filter)
{
    internal long Revision => Filter.Revision;
    internal Guid ActiveProfileId { get; init; }
    internal IReadOnlyList<BooruNamedContentProfile> Profiles { get; init; } = [];
    internal bool UsesNamedProfiles { get; init; }
}

// A null name is the single localized default name carried forward from version 1.
internal sealed record BooruNamedContentProfile(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string? Name,
    [property: JsonRequired] BooruContentSettings Settings);

internal sealed record BooruContentProfilesEdit(BooruContentProfileSnapshot Base, Guid ActiveProfileId,
    IReadOnlyList<BooruNamedContentProfile> Profiles);

internal sealed class BooruContentRevisionException(long expectedRevision, BooruContentProfileSnapshot current)
    : InvalidOperationException("The Booru content rules changed since they were read.")
{
    internal long ExpectedRevision { get; } = expectedRevision;
    internal long CurrentRevision => Current.Revision;
    internal BooruContentProfileSnapshot Current { get; } = current;
}

/// <summary>
/// The fields an editor changed against the document it showed (<paramref name="Base"/>). A null field is unchanged and is
/// taken from the document read at save time, like every field the editor does not show.
/// </summary>
internal sealed record BooruContentEdit(BooruContentProfileSnapshot Base, BooruPostClaimRating? MaximumRating, string? GlobalBlacklist)
{
    internal long Revision => Base.Revision;
}

internal sealed class BooruContentRuleException(BooruContentRuleLocation rule, Guid? profileId = null)
    : ArgumentException("The Booru blacklist contains a rule this version cannot interpret.")
{
    internal BooruContentRuleLocation Rule { get; } = rule;
    internal Guid? ProfileId { get; } = profileId;
}

/// <summary>Reads the profile's Booru content rules and saves a confirmed choice under writer admission.</summary>
internal sealed class BooruContentProfileStore
{
    internal const string FileName = "booru-content.json";
    internal const int SchemaVersion = 2;
    private const int LegacySchemaVersion = 1;
    internal const int MaximumProfiles = 24;
    internal const int MaximumProfileNameLength = 48;
    internal static readonly Guid DefaultProfileId = new("6878a071-90bf-46fb-b93d-683464d75727");
    // Bounds file parsing even if the profile has been modified outside MeowChan.
    private const int MaximumFileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters =
        {
            new JsonStringEnumConverter<BooruPostClaimRating>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<BooruPreviewTreatment>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
        }
    };

    private static readonly BooruContentSettings EmptySettings = new(null, "", Array.Empty<BooruContentSourceBlacklist>());

    private sealed record LegacyDocument(
        [property: JsonRequired] int SchemaVersion,
        [property: JsonRequired] long Revision,
        [property: JsonRequired] BooruContentSettings Settings);

    private sealed record Document(
        [property: JsonRequired] int SchemaVersion,
        [property: JsonRequired] long Revision,
        [property: JsonRequired] Guid ActiveProfileId,
        [property: JsonRequired] IReadOnlyList<BooruNamedContentProfile> Profiles);

    private readonly ProfileLease _lease;
    private readonly string _path;
    private sealed class ProfileCache
    {
        internal RegularProfileFileIdentity? Identity;
        internal BooruContentProfileSnapshot? Snapshot;
        internal long FullReads;
        internal long CachedReads;
        internal long WriteGeneration;
    }

    // Every tab reader and rule editor for this lease must finish the same cleanup before
    // using the cache or relaxing its rules. Accessed under the profile write lease.
    private static readonly ConditionalWeakTable<ProfileLease, BooruContentFilter> PendingTabRedactions = new();
    private static readonly ConditionalWeakTable<ProfileLease, ProfileCache> DocumentCache = new();

    internal BooruContentProfileStore(ProfileLease lease)
    {
        _lease = lease;
        _path = Path.Combine(lease.ProfileDirectory, FileName);
    }

    internal static (long FullReads, long CachedReads) ReadCountersForTests(ProfileLease lease)
    {
        ProfileCache cache = DocumentCache.GetOrCreateValue(lease);
        return (Interlocked.Read(ref cache.FullReads), Interlocked.Read(ref cache.CachedReads));
    }

    internal static long WriteGeneration(ProfileLease lease) =>
        Volatile.Read(ref DocumentCache.GetOrCreateValue(lease).WriteGeneration);

    internal BooruContentProfileSnapshot Load() => _lease.RunExclusive(LoadCached);

    private BooruContentProfileSnapshot LoadCached()
    {
        ProfileCache cache = DocumentCache.GetOrCreateValue(_lease);
        RegularProfileFileIdentity? before = RegularProfileFile.TryGetIdentity(_path);
        if (before is { } current && cache.Identity == current && cache.Snapshot is { } hit)
        {
            Interlocked.Increment(ref cache.CachedReads);
            return hit;
        }
        cache.Identity = null;
        cache.Snapshot = null;
        Interlocked.Increment(ref cache.FullReads);
        BooruContentProfileSnapshot loaded = LoadCore(_path);
        if (loaded.State == BooruContentProfileState.Ready && before is { } stable
            && RegularProfileFile.TryGetIdentity(_path) == stable)
        {
            cache.Identity = stable;
            cache.Snapshot = loaded;
        }
        return loaded;
    }

    // The snapshot operation already owns its source or reads an immutable backup.
    internal static BooruContentProfileSnapshot ReadForSnapshot(string profile) =>
        LoadCore(Path.Combine(profile, FileName));

    internal bool TryRedactSavedTabsAdmitted(ProfileAdmissionToken admission, CancellationToken token) =>
        _lease.RunStoreWrite(admission, () =>
        {
            token.ThrowIfCancellationRequested();
            BooruContentProfileSnapshot current = LoadCore();
            if (current.State != BooruContentProfileState.Ready) return true;
            try { BooruTabSnapshot.RedactPublished(_lease, current.Filter, token); }
            catch (Exception error) when (error is BooruTabCacheBlockedException or ProfileDocumentTooLargeException)
            {
                PendingTabRedactions.AddOrUpdate(_lease, current.Filter);
                return false;
            }
            PendingTabRedactions.Remove(_lease);
            return true;
        });

    internal void CompletePendingTabRedaction(CancellationToken token = default)
    {
        if (!PendingTabRedactions.TryGetValue(_lease, out BooruContentFilter? filter)) return;
        BooruTabSnapshot.RedactPublished(_lease, filter, token, live: true);
        PendingTabRedactions.Remove(_lease);
    }

    /// <summary>Replaces the whole document at <paramref name="expectedRevision"/>. Editors use <see cref="SaveEditAdmitted"/>.</summary>
    internal BooruContentProfileSnapshot SaveAdmitted(BooruContentSettings settings, long expectedRevision,
        ProfileAdmissionToken admission, CancellationToken cancellationToken = default) => _lease.RunStoreWrite(admission, () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        BooruContentProfileSnapshot current = LoadCore();
        if (current.State is not (BooruContentProfileState.Missing or BooruContentProfileState.Ready))
            throw new InvalidOperationException("The current Booru content document is read-only.");
        if (current.Revision != expectedRevision)
            throw new BooruContentRevisionException(expectedRevision, current);
        return WriteNext(current, settings, cancellationToken);
    });

    /// <summary>
    /// Saves an editor's changes as a field-wise merge onto the document read under the write lease. Fields the edit leaves
    /// unchanged, and all fields the editor does not show (source blacklists, later fields), always come from that document,
    /// even when its revision equals the edit's base. Conflicts are checked on edited fields, or on both displayed
    /// fields when the user confirms the existing values without editing them.
    /// </summary>
    internal BooruContentProfileSnapshot SaveEditAdmitted(BooruContentEdit edit, ProfileAdmissionToken admission,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return _lease.RunStoreWrite(admission, () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            BooruContentProfileSnapshot current = LoadCore();
            if (current.State is BooruContentProfileState.Unreadable or BooruContentProfileState.Unsupported
                || HasEditConflict(current, edit))
                throw new BooruContentRevisionException(edit.Revision, current);
            BooruContentSettings merged = current.Settings with
            {
                MaximumRating = edit.MaximumRating ?? current.Settings.MaximumRating,
                GlobalBlacklist = edit.GlobalBlacklist ?? current.Settings.GlobalBlacklist
            };
            return WriteNext(current, merged, cancellationToken);
        });
    }

    private static bool HasEditConflict(BooruContentProfileSnapshot current, BooruContentEdit edit)
    {
        BooruContentProfileSnapshot shown = edit.Base;
        bool confirmingShownValues = edit.MaximumRating is null && edit.GlobalBlacklist is null;
        return current.State != shown.State || current.ActiveProfileId != shown.ActiveProfileId
            || (confirmingShownValues || edit.MaximumRating is not null) && current.Settings.MaximumRating != shown.Settings.MaximumRating
            || (confirmingShownValues || edit.GlobalBlacklist is not null)
                && !string.Equals(current.Settings.GlobalBlacklist, shown.Settings.GlobalBlacklist, StringComparison.Ordinal);
    }

    internal BooruContentProfileSnapshot SaveProfilesAdmitted(BooruContentProfilesEdit edit, ProfileAdmissionToken admission,
        CancellationToken token = default) => _lease.RunStoreWrite(admission, () =>
    {
        token.ThrowIfCancellationRequested();
        BooruContentProfileSnapshot current = ReadNamedEditBase(edit.Base.Revision);
        return WriteNext(current, edit.ActiveProfileId, edit.Profiles, useNamedProfiles: true, token);
    });

    internal BooruContentProfileSnapshot SwitchProfileAdmitted(Guid id, long revision, ProfileAdmissionToken admission,
        CancellationToken token = default) => _lease.RunStoreWrite(admission, () =>
    {
        token.ThrowIfCancellationRequested();
        BooruContentProfileSnapshot current = ReadNamedEditBase(revision);
        return current.ActiveProfileId == id ? current
            : WriteNext(current, id, current.Profiles, useNamedProfiles: true, token);
    });

    private BooruContentProfileSnapshot ReadNamedEditBase(long revision)
    {
        BooruContentProfileSnapshot current = LoadCore();
        if (current.State != BooruContentProfileState.Ready || current.Revision != revision)
            throw new BooruContentRevisionException(revision, current);
        return current;
    }

    private BooruContentProfileSnapshot WriteNext(BooruContentProfileSnapshot current, BooruContentSettings settings,
        CancellationToken token)
    {
        Guid active = current.ActiveProfileId == Guid.Empty ? DefaultProfileId : current.ActiveProfileId;
        IReadOnlyList<BooruNamedContentProfile> profiles = current.Profiles.Count == 0
            ? [new(active, null, settings)]
            : current.Profiles.Select(profile => profile.Id == active ? profile with { Settings = settings } : profile).ToArray();
        return WriteNext(current, active, profiles,
            current.UsesNamedProfiles || settings.SensitivePreviewTreatment != BooruPreviewTreatment.Show, token);
    }

    private BooruContentProfileSnapshot WriteNext(BooruContentProfileSnapshot current, Guid active,
        IReadOnlyList<BooruNamedContentProfile> profiles, bool useNamedProfiles, CancellationToken cancellationToken)
    {
        long revision = checked(current.Revision + 1);
        IReadOnlyList<BooruNamedContentProfile> confirmed = CopyProfiles(profiles, active);
        foreach (BooruNamedContentProfile profile in confirmed)
        {
            BooruContentFilter filter = new(revision, profile.Settings);
            if (filter.FirstInvalidRule is BooruContentRuleLocation invalidRule)
                throw new BooruContentRuleException(invalidRule, profile.Id);
        }
        BooruContentProfileSnapshot next = NamedSnapshot(revision, active, confirmed, useNamedProfiles);
        byte[] data = useNamedProfiles
            ? JsonSerializer.SerializeToUtf8Bytes(new Document(SchemaVersion, revision, active, confirmed), JsonOptions)
            : JsonSerializer.SerializeToUtf8Bytes(new LegacyDocument(LegacySchemaVersion, revision, next.Settings), JsonOptions);
        if (data.Length > MaximumFileBytes)
            throw new InvalidDataException("The Booru content document is too large.");

        CompletePendingTabRedaction(cancellationToken);
        _lease.EnsureDirectoryIdentity();
        // Commit the content rules first so a failed rule replace never strips tabs prematurely.
        ProfileCache cache = DocumentCache.GetOrCreateValue(_lease);
        Interlocked.Increment(ref cache.WriteGeneration);
        AtomicJsonFile.ReplaceUnderLease(_path, data, _lease.EnsureDirectoryIdentity, cancellationToken);
        if (RegularProfileFile.TryGetIdentity(_path) is { } writtenIdentity)
        {
            cache.Identity = writtenIdentity;
            cache.Snapshot = next;
        }
        else
        {
            cache.Identity = null;
            cache.Snapshot = null;
        }
        try
        {
            // The new rules are durable. Finish the cache step or defer it so the caller can publish this revision.
            BooruTabSnapshot.RedactPublished(_lease, next.Filter, CancellationToken.None, live: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            PendingTabRedactions.AddOrUpdate(_lease, next.Filter);
        }
        return next;
    }

    private BooruContentProfileSnapshot LoadCore() => LoadCore(_path);

    private static BooruContentProfileSnapshot LoadCore(string path)
    {
        try
        {
            using FileStream stream = RegularProfileFile.OpenRead(path);
            long length = stream.Length;
            if (length is <= 0 or > MaximumFileBytes) return Snapshot(BooruContentProfileState.Unreadable);
            byte[] data = new byte[(int)length];
            stream.ReadExactly(data);
            Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, data.Length);
            if (stream.ReadByte() != -1 || stream.Length != length || JsonDuplicateProperties.Any(data))
                return Snapshot(BooruContentProfileState.Unreadable);

            using JsonDocument json = JsonDocument.Parse(data);
            if (json.RootElement.ValueKind != JsonValueKind.Object
                || !json.RootElement.TryGetProperty("schemaVersion", out JsonElement schema)
                || schema.ValueKind != JsonValueKind.Number)
                return Snapshot(BooruContentProfileState.Unreadable);
            if (!schema.TryGetInt32(out int version) || version is not (LegacySchemaVersion or SchemaVersion))
                return Snapshot(BooruContentProfileState.Unsupported);
            if (version == LegacySchemaVersion)
            {
                LegacyDocument? legacy = json.Deserialize<LegacyDocument>(JsonOptions);
                if (legacy is null || legacy.Revision <= 0 || legacy.Settings?.SensitivePreviewTreatment != BooruPreviewTreatment.Show)
                    return Snapshot(BooruContentProfileState.Unreadable);
                return NamedSnapshot(legacy.Revision, DefaultProfileId,
                    Array.AsReadOnly(new BooruNamedContentProfile[] { new(DefaultProfileId, null, CopyAndValidate(legacy.Settings)) }), false);
            }
            Document? document = json.Deserialize<Document>(JsonOptions);
            if (document is null || document.Revision <= 0) return Snapshot(BooruContentProfileState.Unreadable);
            IReadOnlyList<BooruNamedContentProfile> profiles = CopyProfiles(document.Profiles, document.ActiveProfileId);
            foreach (BooruNamedContentProfile profile in profiles)
                if (new BooruContentFilter(document.Revision, profile.Settings).FirstInvalidRule is not null)
                    return Snapshot(BooruContentProfileState.Unreadable);
            return NamedSnapshot(document.Revision, document.ActiveProfileId, profiles, true);
        }
        catch (FileNotFoundException)
        {
            return Snapshot(BooruContentProfileState.Missing);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return Snapshot(BooruContentProfileState.Unreadable);
        }
    }

    private static BooruContentProfileSnapshot NamedSnapshot(long revision, Guid active,
        IReadOnlyList<BooruNamedContentProfile> profiles, bool useNamedProfiles)
    {
        BooruContentSettings settings = profiles.Single(profile => profile.Id == active).Settings;
        return Snapshot(BooruContentProfileState.Ready, revision, settings) with
        { ActiveProfileId = active, Profiles = profiles, UsesNamedProfiles = useNamedProfiles };
    }

    internal static bool IsValidName(string? name) => name is { Length: > 0 and <= MaximumProfileNameLength }
        && name == name.Trim() && !name.Any(char.IsControl) && !name.EnumerateRunes().Any(rune => rune == Rune.ReplacementChar);

    private static IReadOnlyList<BooruNamedContentProfile> CopyProfiles(IReadOnlyList<BooruNamedContentProfile> profiles, Guid active)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (active == Guid.Empty || profiles.Count is 0 or > MaximumProfiles)
            throw new ArgumentException("The Booru document needs an active profile and a bounded profile list.", nameof(profiles));
        HashSet<Guid> identities = new();
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        BooruNamedContentProfile[] copies = new BooruNamedContentProfile[profiles.Count];
        for (int i = 0; i < profiles.Count; i++)
        {
            BooruNamedContentProfile profile = profiles[i];
            if (profile is null || profile.Id == Guid.Empty || !identities.Add(profile.Id)
                || (profile.Name is null ? profile.Id != DefaultProfileId
                    : !IsValidName(profile.Name) || !names.Add(profile.Name.Normalize())))
                throw new ArgumentException("The Booru document contains an invalid or duplicate profile.", nameof(profiles));
            copies[i] = profile with { Settings = CopyAndValidate(profile.Settings) };
        }
        if (!identities.Contains(active)) throw new ArgumentException("The active Booru profile is missing.", nameof(active));
        return Array.AsReadOnly(copies);
    }

    private static BooruContentProfileSnapshot Snapshot(BooruContentProfileState state, long revision = 0,
        BooruContentSettings? settings = null)
    {
        BooruContentSettings rules = settings ?? EmptySettings;
        return new(state, rules, new(revision, rules, state is BooruContentProfileState.Missing or BooruContentProfileState.Ready));
    }

    private static BooruContentSettings CopyAndValidate(BooruContentSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.MaximumRating is not BooruPostClaimRating maximum || !BooruContentFilter.IsKnownRating(maximum)
            || settings.GlobalBlacklist is null || settings.SourceBlacklists is null
            || !Enum.IsDefined(settings.SensitivePreviewTreatment))
            throw new ArgumentException("The Booru content settings need an explicit rating choice and blacklist collections.",
                nameof(settings));

        BooruContentSourceBlacklist[] sources = settings.SourceBlacklists.ToArray();
        HashSet<(string SourceId, string InstanceId)> scopes = new();
        foreach (BooruContentSourceBlacklist source in sources)
        {
            if (source is null || source.Blacklist is null || !BooruPostKey.IsValidScope(source.SourceId, source.InstanceId)
                || !scopes.Add((source.SourceId, source.InstanceId)))
                throw new ArgumentException("The Booru content settings contain an invalid or duplicate source scope.",
                    nameof(settings));
        }
        return settings with { SourceBlacklists = Array.AsReadOnly(sources) };
    }
}
