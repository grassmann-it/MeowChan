namespace MeowChan.Persistence;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MeowChan.Storage;

// Caches only the deterministic revision derivations, not validation of a work row as a whole.
// Each entry holds immutable provider evidence and an immutable reference set, never a MediaWork.
internal sealed class WorkMediaDerivationCache
{
    internal const int ReferenceLimit = 8_192;
    internal const int TextCharacterLimit = 4 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly HashSet<Identity> _validated = new();
    private readonly Queue<(Identity Identity, int Characters)> _fifo = new();
    private int _references, _characters;
    private long _derivations;
    internal long SuccessfulDerivations => Interlocked.Read(ref _derivations);

    private readonly record struct Identity(MediaProviderMetadata Provider, string? AcquisitionKey,
        MediaAttachmentReferences References)
    {
        // Supplied digests are only lookup hints. Record equality still compares every exact input
        // (including unnormalized evidence) and both kinds of supplied key before accepting a hit.
        public override int GetHashCode() => HashCode.Combine(AcquisitionKey, References.Count,
            References[0].RevisionKey, References[References.Count - 1].RevisionKey);
    }

    internal static void Validate(MediaProviderMetadata provider, string? acquisitionKey,
        IReadOnlyList<AttachmentRevisionReference> references, WorkMediaDerivationCache? cache)
    {
        if (references.Count == 0) return;
        if (cache != null && references is MediaAttachmentReferences { Count: <= ReferenceLimit } immutable)
        {
            Identity identity = new(provider, acquisitionKey, immutable);
            lock (cache._gate)
                if (cache._validated.Contains(identity)) return;

            ValidateKeys(provider, acquisitionKey, references);
            cache.Remember(identity);
        }
        else
        {
            ValidateKeys(provider, acquisitionKey, references);
        }
        if (cache != null) Interlocked.Add(ref cache._derivations, 2L * references.Count);
    }

    private static void ValidateKeys(MediaProviderMetadata provider, string? acquisitionKey,
        IReadOnlyList<AttachmentRevisionReference> references)
    {
        foreach (AttachmentRevisionReference reference in references)
            if (reference == null || reference.RevisionKey != MediaRevisionKeys.CreateAttachmentKey(reference.Resource, reference.PostId, reference.Position, provider)
                || acquisitionKey != MediaRevisionKeys.CreateAcquisitionKey(reference.Resource, provider))
                throw new InvalidDataException("Invalid durable attachment reference.");
    }

    private void Remember(Identity identity)
    {
        // Reference count alone is insufficient when input text can be arbitrarily large.
        int characters = RetainedCharacters(identity);
        if (characters > TextCharacterLimit) return;
        int references = identity.References.Count;
        lock (_gate)
        {
            if (_validated.Contains(identity)) return;
            while (_references + references > ReferenceLimit || _characters + characters > TextCharacterLimit)
            {
                (Identity evicted, int size) = _fifo.Dequeue();
                _validated.Remove(evicted);
                _references -= evicted.References.Count;
                _characters -= size;
            }
            _validated.Add(identity);
            _fifo.Enqueue((identity, characters));
            _references += references;
            _characters += characters;
        }
    }

    private static int RetainedCharacters(Identity identity)
    {
        MediaProviderMetadata provider = identity.Provider;
        long characters = Length(identity.AcquisitionKey) + Length(provider.MediaId) + Length(provider.Variant)
            + Length(provider.Url) + Length(provider.OriginalFileName) + Length(provider.ExpectedMd5)
            + Length(provider.ExpectedSha256) + Length(provider.ExpectedSha1)
            + Length(provider.ProviderSizeHint?.RawValue) + Length(provider.ProviderSizeHint?.UnitLabel);
        foreach (AttachmentRevisionReference reference in identity.References)
        {
            if (characters > TextCharacterLimit) return TextCharacterLimit + 1;
            characters += Length(reference.Resource.Source) + Length(reference.Resource.Board) + Length(reference.Resource.Thread)
                + Length(reference.PostId) + Length(reference.RevisionKey);
        }
        return (int)Math.Min(characters, TextCharacterLimit + 1L);
    }

    private static long Length(string? value) => value?.Length ?? 0;
}
