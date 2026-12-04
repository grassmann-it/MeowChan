using System.Security.Cryptography;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Secrets;

namespace MeowChan.PluginHost.Secrets;

internal sealed partial class BooruAccountBinding
{
    private BooruAccountBinding ForScope(BooruAccountScope scope) => ForSlot(scope.Slot);

    private BooruAccountBinding ForSlot(string slot)
    {
        lock (_gate)
        {
            if (!_scoped.TryGetValue(slot, out BooruAccountBinding? binding))
            {
                binding = new(_lease, _store, _enabled) { _slot = slot, _active = _active, _root = this };
                _scoped.Add(slot, binding);
            }
            return binding;
        }
    }

    internal void InvalidateOperations(BooruAccountScope scope) => ForScope(scope).InvalidateOperations();

    internal Task<BooruAccountStatus> GetStatusAsync(BooruAccountScope scope, BooruAccountDescriptor descriptor,
        CancellationToken token = default)
    {
        BooruAccountBinding binding = ForScope(scope);
        return Task.Run(() => binding.GetStatus(scope, descriptor, token), token);
    }

    internal Task<BooruAccountChange> SaveAsync(BooruAccountScope scope, BooruAccountDescriptor descriptor,
        IReadOnlyDictionary<string, string> values, CancellationToken token = default)
    {
        BooruAccountBinding binding = ForScope(scope);
        return Task.Run(() =>
        {
            byte[] payload = BooruCredentials.Encode(scope, descriptor, values);
            try { return binding.Mutate((selection, generation) => binding.Save(selection, generation, payload, token), token); }
            finally { CryptographicOperations.ZeroMemory(payload); }
        }, token);
    }

    internal Task<BooruAccountChange> GrantAsync(BooruAccountScope scope, BooruAccountDescriptor descriptor,
        BooruAccountGrant grant, CancellationToken token = default)
    {
        if (grant is not (BooruAccountGrant.Foreground or BooruAccountGrant.Watcher))
            throw new ArgumentOutOfRangeException(nameof(grant));
        BooruAccountBinding binding = ForScope(scope);
        return Task.Run(() => binding.Mutate((selection, generation) =>
            binding.Grant(scope, descriptor, selection, generation, grant, token), token), token);
    }

    internal Task<BooruAccountChange> RevokeAsync(BooruAccountScope scope)
    {
        BooruAccountBinding binding = ForScope(scope);
        lock (binding._gate)
        {
            binding._revocations++;
            binding._revocationPending = true;
            binding.AdvanceGenerationUnderLock();
        }
        binding.NotifySelectionChanged();
        return Task.Run(() =>
        {
            try
            {
                return binding.Mutate((selection, _) => binding.Detach(scope, selection), CancellationToken.None, revoke: true);
            }
            finally
            {
                lock (binding._gate) binding._revocations--;
            }
        });
    }

    /// <summary>
    /// The selection this session last read or wrote. Hops of an operation compare against this published value instead
    /// of rereading the profile file. Every write through this binding republishes it and any failed or foreign write
    /// (the legacy reference changed by a scoped binding) retires it, so the next check reads the file once more.
    /// </summary>
    private bool TryReadReference(out BooruAccountSelection selection)
    {
        long revision = Interlocked.Read(ref _selectionRevision);
        if (Volatile.Read(ref _published) is { } published && published.Revision == revision)
        {
            selection = published.Value;
            return true;
        }

        Interlocked.Increment(ref _selectionReads);
        if (_slot is null)
        {
            bool readable = TryReadLegacyReference(out Guid? id);
            selection = BooruAccountSelection.Empty with { Reference = id };
            if (readable) Volatile.Write(ref _published, new(selection, revision));
            return readable;
        }
        try
        {
            selection = BooruAccountSelection.Read(_lease, _slot);
            Volatile.Write(ref _published, new(selection, revision));
            return true;
        }
        catch (Exception error) when (IsProfileFailure(error))
        {
            selection = BooruAccountSelection.Empty;
            return false;
        }
    }

    private sealed record PublishedSelection(BooruAccountSelection Value, long Revision);
    private PublishedSelection? _published;
    private long _selectionRevision;
    private long _selectionReads;
    private BooruAccountBinding? _root;

    /// <summary>Profile reads of the account selection by this binding and its scopes (tests and diagnostics).</summary>
    internal long SelectionReads
    {
        get
        {
            long reads = Interlocked.Read(ref _selectionReads);
            lock (_gate) foreach (BooruAccountBinding binding in _scoped.Values) reads += binding.SelectionReads;
            return reads;
        }
    }

    /// <summary>A capture that started before this call will not be reused; the next check reads the file.</summary>
    private void ForgetSelection() => Interlocked.Increment(ref _selectionRevision);

    private void PublishSelection(BooruAccountSelection value)
    {
        // Mirror BooruAccountSelection.Write, which deletes an empty file that reads back as Empty.
        if (value.Reference is null && value.PendingDeletion.Length == 0) value = BooruAccountSelection.Empty;
        long revision = Interlocked.Increment(ref _selectionRevision);
        Volatile.Write(ref _published, new(value, revision));
    }

    private void WriteSelection(BooruAccountSelection value)
    {
        try { BooruAccountSelection.Write(_lease, _slot!, value); }
        catch
        {
            ForgetSelection();
            throw;
        }
        PublishSelection(value);
    }

    /// <summary>Changes the profile-wide legacy reference and retires the root's published copy.</summary>
    private void ChangeLegacyReference(Guid? previous, Guid? next)
    {
        BooruAccountBinding owner = _root ?? this;
        try { BooruSecretReference.Change(_lease, previous, next); }
        catch
        {
            owner.ForgetSelection();
            throw;
        }
        if (ReferenceEquals(owner, this)) PublishSelection(BooruAccountSelection.Empty with { Reference = next });
        else owner.ForgetSelection();
    }

    private BooruAccountStatus GetStatus(BooruAccountScope scope, BooruAccountDescriptor descriptor, CancellationToken token)
    {
        BooruAccountSelection selection;
        long generation;
        lock (_gate)
        {
            if (!_active || !_lease.IsHeld || _changing || _revocationPending || !TryReadReference(out selection))
                return new(BooruAccountState.ProfileUnavailable, BooruAccountGrant.None, _revocationPending);
            if (!_enabled) return new(BooruAccountState.StoreDisabled, BooruAccountGrant.None, selection.PendingDeletion.Length != 0);
            generation = _generation;
        }

        using SecretStoreRead read = Read(scope, selection.Reference, token, out BooruAccountState state, descriptor);
        if (selection.Reference is null && scope.IsLegacyDanbooru)
            state = LegacyStatus(token);
        var grants = (BooruAccountGrant)selection.Grants;
        if (state == BooruAccountState.Ready && grants == BooruAccountGrant.None) state = BooruAccountState.Saved;
        lock (_gate)
        {
            if (generation != _generation || !_lease.IsHeld) return new(BooruAccountState.ProfileUnavailable, BooruAccountGrant.None, false);
            return new(state, grants, selection.PendingDeletion.Length != 0);
        }
    }

    private BooruAccountState LegacyStatus(CancellationToken token)
    {
        if (!TryReadLegacyReference(out Guid? reference) || reference is not Guid id) return BooruAccountState.Anonymous;
        try
        {
            using SecretStoreRead read = ReadFromStore(id, token);
            return read.Status == SecretStoreStatus.Missing ? BooruAccountState.Anonymous
                : read.Status == SecretStoreStatus.Available ? BooruAccountState.ConfirmationRequired : StateOf(read.Status);
        }
        catch (Exception error) when (IsProfileFailure(error)) { return BooruAccountState.ProfileUnavailable; }
    }

    private BooruAccountChange Mutate(Func<BooruAccountSelection, long, BooruAccountChange> change,
        CancellationToken token, bool revoke = false)
    {
        lock (_mutations)
        {
            token.ThrowIfCancellationRequested();
            long generation;
            BooruAccountSelection selection;
            lock (_gate)
            {
                if (!_active || !_lease.IsHeld || !TryReadReference(out selection) || !revoke && _revocations != 0)
                    return new(BooruAccountState.ProfileUnavailable);
                if (!revoke && !_enabled) return new(BooruAccountState.StoreDisabled);
                _changing = true;
                AdvanceGenerationUnderLock();
                generation = _generation;
            }

            try { return change(selection, generation); }
            catch (Exception error) when (IsProfileFailure(error)) { return new(BooruAccountState.ProfileUnavailable); }
            finally
            {
                lock (_gate)
                {
                    _changing = false;
                    AdvanceGenerationUnderLock();
                }
                NotifySelectionChanged();
            }
        }
    }

    private BooruAccountChange Save(BooruAccountSelection selection, long generation, byte[] payload, CancellationToken token)
    {
        MeowChan.Persistence.ProfileInstanceIdentity.ReadOrCreate(_lease);
        if (selection.PendingDeletion.Length >= BooruAccountSelection.MaximumPending - 1)
        {
            Clean(selection);
            ForgetSelection();
            if (!TryReadReference(out selection)) return new(BooruAccountState.ProfileUnavailable);
            if (selection.PendingDeletion.Length >= BooruAccountSelection.MaximumPending - 1)
                return new(BooruAccountState.StoreUnavailable, SecretStoreStatus.Unavailable);
        }
        Guid next = BooruSecretReference.CreateReference();
        string target = BooruSecretReference.Address(_lease, next);
        var staged = selection with { PendingDeletion = [.. selection.PendingDeletion, next] };
        lock (_gate)
        {
            if (generation != _generation || !_active || !_enabled) return new(BooruAccountState.ProfileUnavailable);
            // Keep an opaque cleanup entry if the process exits after the keyring write.
            WriteSelection(staged);
        }

        bool written = false;
        bool committed = false;
        try
        {
            SecretStoreStatus status = _store.Write(target, payload, token);
            if (status != SecretStoreStatus.Available)
            {
                WriteSelection(selection);
                return new(StateOf(status));
            }
            written = true;
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (generation != _generation || !_active || !_enabled) return new(BooruAccountState.ProfileUnavailable);
                selection = DetachReference(selection) with { Reference = next };
                WriteSelection(selection);
                _revocationPending = false;
                committed = true;
            }
        }
        finally
        {
            if (written && !committed) Clean(staged);
        }
        return new(BooruAccountState.Saved, Clean(selection));
    }

    private BooruAccountChange Grant(BooruAccountScope scope, BooruAccountDescriptor descriptor,
        BooruAccountSelection selection, long generation, BooruAccountGrant grant, CancellationToken token)
    {
        var allowed = grant == BooruAccountGrant.Watcher ? BooruAccountOperations.Watcher
            : BooruAccountOperations.Search | BooruAccountOperations.ReadPost;
        if ((descriptor.Operations & allowed) == 0) return new(BooruAccountState.ConfirmationRequired);
        using SecretStoreRead read = Read(scope, selection.Reference, token, out BooruAccountState state, descriptor);
        lock (_gate)
        {
            if (generation != _generation || !_active || !_enabled || _revocationPending)
                return new(BooruAccountState.ProfileUnavailable);
            if (state != BooruAccountState.Ready) return new(state);
            var grants = (BooruAccountGrant)selection.Grants | grant;
            WriteSelection(selection with { Grants = (int)grants });
            return new(BooruAccountState.Ready, Grants: grants);
        }
    }

    private BooruAccountChange Detach(BooruAccountScope scope, BooruAccountSelection selection)
    {
        Guid? active = selection.Reference;
        selection = DetachReference(selection);
        try
        {
            if (scope.IsLegacyDanbooru && TryReadLegacyReference(out Guid? legacy) && legacy is Guid id
                && (selection.PendingDeletion.Contains(id) || selection.PendingDeletion.Length < BooruAccountSelection.MaximumPending))
            {
                if (!selection.PendingDeletion.Contains(id))
                    selection = selection with { PendingDeletion = [.. selection.PendingDeletion, id] };
                WriteSelection(selection);
                ChangeLegacyReference(legacy, null);
            }
            else WriteSelection(selection);
        }
        catch (Exception error) when (IsProfileFailure(error))
        {
            // A failed profile write still fences this process. Delete the selected native item if possible.
            SecretStoreStatus? cleanup = active is Guid reference ? Delete(reference) : null;
            return new(BooruAccountState.ProfileUnavailable, cleanup);
        }

        lock (_gate) _revocationPending = false;
        return new(BooruAccountState.Anonymous, Clean(selection));
    }

    private SecretStoreStatus Delete(Guid id)
    {
        try
        {
            bool exactAddress = BooruSecretReference.UsesDirectoryAddress(id);
            foreach (string target in BooruSecretReference.Addresses(_lease, id))
            {
                SecretStoreStatus status = _store.Delete(target, CancellationToken.None);
                // macOS may report Unavailable for a miss in the current keychain.
                if (exactAddress || status is not (SecretStoreStatus.Missing or SecretStoreStatus.Unavailable))
                    return status;
            }
            // v1 did not record the path used at save time. Missing at the known
            // spellings is not proof of deletion; keep the reference for a retry.
            return SecretStoreStatus.Unavailable;
        }
        catch (Exception error) when (IsProfileFailure(error)) { return SecretStoreStatus.Unavailable; }
    }

    private SecretStoreStatus? Clean(BooruAccountSelection selection)
    {
        SecretStoreStatus? result = null;
        List<Guid> pending = [];
        foreach (Guid id in selection.PendingDeletion)
        {
            SecretStoreStatus status = Delete(id);
            if (status is SecretStoreStatus.Available or SecretStoreStatus.Missing) continue;
            pending.Add(id);
            result ??= status;
        }
        if (pending.Count != selection.PendingDeletion.Length)
            WriteSelection(selection with { PendingDeletion = [.. pending] });
        return result;
    }

    private static BooruAccountSelection DetachReference(BooruAccountSelection selection) => selection.Reference is Guid id
        ? new(null, 0, [.. selection.PendingDeletion, id]) : selection;

    private static bool CanUse(BooruAccountDescriptor descriptor, BooruCallBinding call, BooruAccountGrant grants)
    {
        BooruAccountOperations operation = call.IsWatcher ? BooruAccountOperations.Watcher
            : call.Request is BooruSearchRequest ? BooruAccountOperations.Search : BooruAccountOperations.ReadPost;
        BooruAccountGrant consent = call.IsWatcher ? BooruAccountGrant.Watcher : BooruAccountGrant.Foreground;
        return descriptor.Operations.HasFlag(operation) && grants.HasFlag(consent);
    }
}
