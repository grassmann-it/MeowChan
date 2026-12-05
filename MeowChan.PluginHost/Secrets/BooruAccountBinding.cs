using System.Security.Cryptography;
using System.Text;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Secrets;

namespace MeowChan.PluginHost.Secrets;

internal enum BooruAccountState
{
    Anonymous,
    Ready,
    Saved,
    ConfirmationRequired,
    StoreLocked,
    StoreUnavailable,
    StoreDisabled,
    ProfileUnavailable
}

[Flags]
internal enum BooruAccountGrant { None = 0, Foreground = 1, Watcher = 2 }

internal readonly record struct BooruAccountChange(BooruAccountState State, SecretStoreStatus? Cleanup = null,
    BooruAccountGrant Grants = BooruAccountGrant.None);
internal readonly record struct BooruAccountStatus(BooruAccountState State, BooruAccountGrant Grants, bool DeletionPending);

internal sealed class BooruAccountRequiredException() : InvalidOperationException("The source requires account approval.");

internal sealed class BooruAccountChangedException() : InvalidOperationException("The Booru account operation is no longer current.");

/// <summary>Host-owned account selections for a leased profile. Instantiate once per session.</summary>
internal sealed partial class BooruAccountBinding
{
    internal const int ScopeFingerprintBytes = 32;
    private readonly ProfileLease _lease;
    private readonly IBooruSecretStore _store;

    internal BooruAccountBinding(ProfileLease lease, IBooruSecretStore store, bool enabled = true)
    {
        _lease = lease;
        _store = store;
        _enabled = enabled;
    }
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly object _gate = new();
    private readonly object _mutations = new();
    private long _generation;
    private TaskCompletionSource? _generationEnded;
    private bool _enabled;
    private bool _active = true;
    private bool _changing;
    private bool _revocationPending;
    private bool IsLeaseHeld => _lease.IsHeld;
    private readonly Dictionary<string, BooruAccountBinding> _scoped = new(StringComparer.Ordinal);
    private string? _slot;
    private int _revocations;

    /// <summary>
    /// Raised on the root binding (outside its locks, on any thread) after an account was saved, granted, replaced or
    /// revoked, when a revocation begins and when the store is switched. Consumers drop results of the old access.
    /// </summary>
    internal event Action? SelectionChanged;

    private void NotifySelectionChanged()
    {
        BooruAccountBinding owner = _root ?? this;
        try { owner.SelectionChanged?.Invoke(); }
        catch (Exception) { }
    }

    internal void SetEnabled(bool value)
    {
        lock (_gate)
        {
            if (_enabled == value) return;
            _enabled = value;
            AdvanceGenerationUnderLock();
            foreach (BooruAccountBinding binding in _scoped.Values) binding.SetEnabled(value);
        }
        if (_root is null) NotifySelectionChanged();
    }

    /// <summary>Fences pending operations after an owner or source lifecycle change.</summary>
    internal void InvalidateOperations()
    {
        lock (_gate)
        {
            AdvanceGenerationUnderLock();
            foreach (BooruAccountBinding binding in _scoped.Values) binding.InvalidateOperations();
        }
    }

    internal void Retire()
    {
        lock (_gate)
        {
            _active = false;
            AdvanceGenerationUnderLock();
            foreach (BooruAccountBinding binding in _scoped.Values) binding.Retire();
        }
    }

    private void AdvanceGenerationUnderLock()
    {
        _generation++;
        _generationEnded?.TrySetResult();
        _generationEnded = null;
    }

    internal Task<BooruAccountState> GetStateAsync(BooruAccountScope scope, CancellationToken token = default) =>
        Task.Run(() =>
        {
            long generation;
            Guid? reference;
            lock (_gate)
            {
                if (!_active || !_lease.IsHeld) return BooruAccountState.ProfileUnavailable;
                if (!_enabled) return BooruAccountState.StoreDisabled;
                if (_revocationPending) return BooruAccountState.ProfileUnavailable;
                if (!TryReadLegacyReference(out reference)) return BooruAccountState.ProfileUnavailable;
                generation = _generation;
            }

            using SecretStoreRead read = Read(scope, reference, token, out BooruAccountState state);
            lock (_gate)
            {
                if (generation != _generation || !_lease.IsHeld) return BooruAccountState.ProfileUnavailable;
                return state;
            }
        }, token);

    /// <summary>Publishes a fresh selection only after the OS store has accepted the new key.</summary>
    internal Task<BooruAccountChange> ConfirmAsync(BooruAccountScope scope, string account, byte[] apiKey,
        CancellationToken token = default) =>
        Task.Run(() =>
        {
            byte[] secret = Encode(scope, account, apiKey);
            try { return ChangeAccount(revoke: false, secret, token); }
            finally { CryptographicOperations.ZeroMemory(secret); }
        }, token);

    /// <summary>Detaches the selection even when a locked OS store prevents immediate cleanup.</summary>
    internal Task<BooruAccountChange> RevokeAsync(CancellationToken token = default) =>
        Task.Run(() => ChangeAccount(revoke: true, null, token), token);

    private BooruAccountChange ChangeAccount(bool revoke, byte[]? secret, CancellationToken token)
    {
        lock (_mutations)
        {
            token.ThrowIfCancellationRequested();
            long generation;
            Guid? previous;
            lock (_gate)
            {
                if (!_active || !_lease.IsHeld || !TryReadLegacyReference(out previous))
                    return new(BooruAccountState.ProfileUnavailable);
                if (!revoke && !_enabled) return new(BooruAccountState.StoreDisabled);
                _changing = true;
                AdvanceGenerationUnderLock();
                generation = _generation;
            }

            try
            {
                if (revoke) return Revoke(previous);
                return Confirm(previous, secret!, generation, token);
            }
            catch (Exception error) when (IsProfileFailure(error))
            {
                return new(BooruAccountState.ProfileUnavailable);
            }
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

    private BooruAccountChange Revoke(Guid? previous)
    {
        bool detached = false;
        try
        {
            ChangeLegacyReference(previous, null);
            detached = true;
        }
        catch (Exception error) when (IsProfileFailure(error)) { }

        SecretStoreStatus? cleanup = previous is Guid id ? Delete(id) : null;
        bool revoked = detached || cleanup is SecretStoreStatus.Available or SecretStoreStatus.Missing;
        lock (_gate) _revocationPending = !revoked;
        return new(revoked ? BooruAccountState.Anonymous : BooruAccountState.ProfileUnavailable, cleanup);
    }

    private BooruAccountChange Confirm(Guid? previous, byte[] secret, long generation, CancellationToken token)
    {
        ProfileInstanceIdentity.ReadOrCreate(_lease);
        Guid next = BooruSecretReference.CreateReference();
        string target = BooruSecretReference.Address(_lease, next);
        bool committed = false;
        try
        {
            SecretStoreStatus written = _store.Write(target, secret, token);
            token.ThrowIfCancellationRequested();
            if (written != SecretStoreStatus.Available) return new(StateOf(written));

            lock (_gate)
            {
                if (!_active || !_enabled || generation != _generation)
                    return new(BooruAccountState.ProfileUnavailable);
                ChangeLegacyReference(previous, next);
                _revocationPending = false;
                committed = true;
            }
        }
        finally
        {
            if (!committed) _store.Delete(target, CancellationToken.None);
        }

        SecretStoreStatus? cleanup = previous is Guid id ? Delete(id) : null;
        return new(BooruAccountState.Ready, cleanup);
    }

    /// <summary>Captures the account generation before dispatching the host's typed operation to a worker.</summary>
    internal Operation? CaptureOperation(BooruAccountScope scope, SourceDescription source, PluginOperationContext context)
    {
        if (source.Account is { Access: not BooruAccountAccess.None } && _slot is null)
            return ForScope(scope).CaptureOperation(scope, source, context);
        if (context.BooruCall is not BooruCallBinding call || scope.SourceId != source.SourceId
            || BooruEndpointPolicy.SourceOf(call.Request) != scope.SourceId)
            return null;

        lock (_gate)
        {
            if (!_active || !_lease.IsHeld || _changing || _revocations != 0 || call.Lifetime.IsCancellationRequested) return null;
            bool referenceReadable = TryReadReference(out BooruAccountSelection selection);
            Task generationEnded = (_generationEnded ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            bool probe = call.Request is BooruAccountProbe;
            bool approved = _slot is null ? !call.IsWatcher
                : probe || CanUse(source.Account!, call, (BooruAccountGrant)selection.Grants);
            return new Operation(this, scope, source, call, _generation, generationEnded, selection.Reference,
                approved && referenceReadable && _enabled && !_revocationPending);
        }
    }

    private bool TryReadLegacyReference(out Guid? reference)
    {
        try
        {
            reference = BooruSecretReference.Read(_lease);
            return true;
        }
        catch (Exception error) when (IsProfileFailure(error))
        {
            reference = null;
            return false;
        }
    }

    private SecretStoreRead Read(BooruAccountScope scope, Guid? reference, CancellationToken token,
        out BooruAccountState state, BooruAccountDescriptor? descriptor = null)
    {
        if (reference is not Guid id)
        {
            state = BooruAccountState.Anonymous;
            return new(SecretStoreStatus.Missing);
        }

        SecretStoreRead? read = null;
        try
        {
            try { read = ReadFromStore(id, token); }
            catch (Exception error) when (IsProfileFailure(error))
            {
                state = BooruAccountState.ProfileUnavailable;
                return new(SecretStoreStatus.Unavailable);
            }

            state = StateOf(read.Status);
            if (read.Status == SecretStoreStatus.Available)
            {
                if (!CredentialsMatch(scope, descriptor, read.Bytes))
                {
                    state = BooruAccountState.ConfirmationRequired;
                    return new(SecretStoreStatus.Missing);
                }
                state = BooruAccountState.Ready;
            }

            SecretStoreRead result = read;
            read = null;
            return result;
        }
        finally { read?.Dispose(); }
    }

    private static bool CredentialsMatch(BooruAccountScope scope, BooruAccountDescriptor? descriptor, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is <= ScopeFingerprintBytes or > SecretStoreRead.MaximumBytes
            || !bytes[..ScopeFingerprintBytes].SequenceEqual(scope.Fingerprint(descriptor))) return false;
        using BooruCredentials? fields = BooruCredentials.Open(descriptor, bytes[ScopeFingerprintBytes..]);
        return fields != null;
    }

    private SecretStoreRead ReadFromStore(Guid reference, CancellationToken token)
    {
        foreach (string target in BooruSecretReference.Addresses(_lease, reference))
        {
            SecretStoreRead read = _store.Read(target, token);
            if (read.Status != SecretStoreStatus.Missing) return read;
            read.Dispose();
        }
        return new(SecretStoreStatus.Missing);
    }

    private static BooruAccountState StateOf(SecretStoreStatus status) => status switch
    {
        SecretStoreStatus.Available => BooruAccountState.Ready,
        SecretStoreStatus.Missing => BooruAccountState.ConfirmationRequired,
        SecretStoreStatus.Locked => BooruAccountState.StoreLocked,
        SecretStoreStatus.Disabled => BooruAccountState.StoreDisabled,
        _ => BooruAccountState.StoreUnavailable
    };

    private static bool IsProfileFailure(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException;

    private static byte[] Encode(BooruAccountScope scope, string account, byte[] key)
    {
        if (string.IsNullOrWhiteSpace(account) || account.Length > SecretStoreRead.MaximumBytes
            || account.Contains(':') || account.Any(char.IsControl) || !ValidKey(key))
            throw new ArgumentException("The Booru account or API key is invalid.");

        int accountBytes;
        try { accountBytes = StrictUtf8.GetByteCount(account); }
        catch (EncoderFallbackException) { throw new ArgumentException("The Booru account name is invalid."); }

        int size = ScopeFingerprintBytes + accountBytes + 1 + key.Length;
        if (size > SecretStoreRead.MaximumBytes) throw new ArgumentException("The Booru credential is too large.");
        byte[] output = new byte[size];
        scope.Fingerprint().CopyTo(output, 0);
        StrictUtf8.GetBytes(account.AsSpan(), output.AsSpan(ScopeFingerprintBytes, accountBytes));
        output[ScopeFingerprintBytes + accountBytes] = (byte)':';
        key.CopyTo(output, ScopeFingerprintBytes + accountBytes + 1);
        return output;
    }

    private static bool ValidKey(ReadOnlySpan<byte> key) =>
        key.Length is > 0 and <= SecretStoreRead.MaximumBytes && key.IndexOfAnyExceptInRange((byte)'!', (byte)'~') < 0;

    internal sealed class Operation
    {
        private readonly BooruAccountBinding _owner;
        private readonly BooruAccountScope _scope;
        private readonly SourceDescription _source;
        private readonly BooruCallBinding _call;
        private readonly long _generation;
        private readonly Guid? _reference;
        private readonly bool _mayReadStore;
        internal Task GenerationEnded { get; }

        internal Operation(BooruAccountBinding owner, BooruAccountScope scope, SourceDescription source,
            BooruCallBinding call, long generation, Task generationEnded, Guid? reference, bool mayReadStore)
        {
            _owner = owner;
            _scope = scope;
            _source = source;
            _call = call;
            _generation = generation;
            GenerationEnded = generationEnded;
            _reference = reference;
            _mayReadStore = mayReadStore;
        }

        /// <summary>Atomically admits a final in-process publication against revocation.</summary>
        internal bool TryPublish(Action publish)
        {
            lock (_owner._gate)
            {
                if (!IsCurrentUnderLock()) return false;
                publish();
                return true;
            }
        }

        internal bool IsCurrent()
        {
            lock (_owner._gate) return IsCurrentUnderLock();
        }

        private bool IsCurrentUnderLock()
        {
            if (!_owner._active || !_owner.IsLeaseHeld || _owner._changing || _owner._generation != _generation
                || _call.Lifetime.IsCancellationRequested) return false;
            return !_owner.TryReadReference(out BooruAccountSelection current)
                ? _reference is null : current.Reference == _reference;
        }

        private void EnsureCurrent()
        {
            if (!IsCurrentUnderLock()) throw new BooruAccountChangedException();
        }

        internal BooruAccountProbe? Probe => _call.Request as BooruAccountProbe;
        internal bool CanAttempt => _mayReadStore && _reference is not null;

        internal Task<BooruAccountAttempt> SendAttemptAsync(HostHttpRequest request, HttpHostPurpose purpose,
            HttpRequestMessage message, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
            CancellationToken token) => SendAttemptAsync(request, purpose, message,
                (outgoing, credential, cancellation) => BooruCredentialTransport.SendAsync(outgoing, credential, send, cancellation),
                static start => start(), token);

        /// <summary>The delegate starts a single host-owned HTTPS request.</summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
            Justification = "The finally block disposes credentials unless ownership passed to the response attempt.")]
        internal async Task<BooruAccountAttempt> SendAttemptAsync(HostHttpRequest request, HttpHostPurpose purpose,
            HttpRequestMessage message, Func<HttpRequestMessage, BooruCredentials?, CancellationToken, Task<HttpResponseMessage>> send,
            Func<Func<Task<HttpResponseMessage>>, Task<HttpResponseMessage>> startCurrent, CancellationToken token)
        {
            if (purpose != HttpHostPurpose.Metadata
                || BooruEndpointPolicy.Bind(request, _source, _call.Request) is not HostHttpRequest canonical
                || !_scope.MatchesOrigin(canonical.Url)
                || message.Method != HttpMethod.Get
                || message.RequestUri is not { IsAbsoluteUri: true } uri || uri.AbsoluteUri != canonical.Url.AbsoluteUri
                || (message.Headers.Host is string host
                    && !host.Equals(PluginRequestHeaders.CanonicalHost(canonical.Url), StringComparison.OrdinalIgnoreCase))
                || message.Headers.Contains("Authorization")
                || message.Headers.Contains("Proxy-Authorization") || message.Headers.Contains("Cookie")
                || message.Content is not null)
                throw new BooruAccountChangedException();

            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, _call.Lifetime);
            lock (_owner._gate) EnsureCurrent();
            SecretStoreRead? read = null;
            HttpResponseMessage? response = null;
            BooruCredentials? credentials = null;
            try
            {
                if (_mayReadStore && _reference is not null)
                    read = await Task.Run(() => _owner.Read(_scope, _reference, linked.Token, out _, _source.Account), linked.Token)
                        .ConfigureAwait(false);

                if (read is { Status: SecretStoreStatus.Available, Bytes: { } bytes })
                    credentials = BooruCredentials.Open(_source.Account, bytes.AsSpan(ScopeFingerprintBytes));

                if (credentials is null && (Probe is not null || _source.Account?.Access == BooruAccountAccess.Required))
                    throw new BooruAccountRequiredException();

                response = await startCurrent(() =>
                {
                    lock (_owner._gate)
                    {
                        EnsureCurrent();
                        linked.Token.ThrowIfCancellationRequested();
                        return send(message, credentials, linked.Token);
                    }
                }).ConfigureAwait(false);
                if (!IsCurrent()) throw new BooruAccountChangedException();
                linked.Token.ThrowIfCancellationRequested();
                BooruAccountAttempt attempt = new(response, credentials);
                response = null;
                credentials = null;
                return attempt;
            }
            catch (OperationCanceledException) when (credentials is not null)
            {
                token.ThrowIfCancellationRequested();
                throw new OperationCanceledException(linked.Token);
            }
            catch (Exception error) when (credentials is not null && error is not (BooruAccountChangedException or BooruCredentialRedirectException))
            {
                throw new HttpRequestException("Authenticated Booru metadata transport failed.");
            }
            finally
            {
                try { response?.Dispose(); }
                finally
                {
                    credentials?.Dispose();
                    read?.Dispose();
                }
            }
        }
    }
}
