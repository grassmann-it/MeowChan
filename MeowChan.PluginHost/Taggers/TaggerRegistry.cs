using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Taggers;

/// <summary>Calls one tagger. In-process for tests and the reference double; the worker client supplies it for out-of-process plugins.</summary>
internal delegate Task<TaggerBatchResult> TaggerInvoker(TaggerBatchRequest request, PluginCallContext context,
    IProgress<TaggerBatchProgress>? progress, CancellationToken cancellationToken);

/// <summary>Services the host binds to every call of one plugin's taggers. Network access is not among them: see <see cref="TaggerRegistry"/>.</summary>
internal sealed record TaggerHostBinding(PluginConfiguration Configuration, IPluginResources Resources, IPluginLog Log,
    // Network capability comes from a host-bound transport (manual admission, no automatic redirects).
    IHostHttp? ConsentedHttp = null, string? ExecutionRevision = null, bool RequireVerifiedModelHash = false,
    string? ManifestSha256 = null);

/// <summary>A validated tagger of a registered plugin.</summary>
internal sealed record TaggerRegistration(string PluginId, string PluginVersion, TaggerDescription Tagger,
    TaggerHostBinding Binding, TaggerInvoker Invoke)
{
    // Snapshot the declarations so grants cannot change when a caller retains the original list.
    internal IReadOnlyList<HttpHostDeclaration> NetworkHosts { get; } = Array.AsReadOnly(Tagger.NetworkHosts
        .Select(host => new HttpHostDeclaration(new Uri("https://" + host.Host).IdnHost, HttpHostPurpose.Metadata)).ToArray());

    internal bool NeedsNetwork => NetworkHosts.Count > 0;
    internal bool NeedsHashes => Tagger.RequestedHashes != TaggerHashFields.None;
}

internal sealed class TaggerGrant : IDisposable
{
    private readonly CancellationTokenSource _revoked = new();

    internal TaggerGrant(TaggerRegistration registration, TaggerHashFields hashFields)
    {
        Registration = registration;
        HashFields = hashFields;
        Token = _revoked.Token;
    }

    private TaggerRegistration Registration { get; }

    internal bool Permits(TaggerRegistration registration) =>
        ReferenceEquals(registration, Registration) && !Token.IsCancellationRequested;

    internal TaggerHashFields HashFields { get; }

    // This instance and its token are one grant revision, even across re-granting the same registration.
    internal CancellationToken Token { get; }

    public void Dispose() => _ = RevokeAsync();

    private async Task RevokeAsync()
    {
        using (_revoked)
            await _revoked.CancelAsync().ConfigureAwait(false);
    }
}

internal enum TaggerRegistrationError { None, InvalidDescription, NoTaggers, DuplicatePlugin }

internal sealed class TaggerRegistrationException(TaggerRegistrationError error, IReadOnlyList<ValidationIssue>? issues = null)
    : Exception("The tagger registration was rejected: " + error + ".")
{
    internal TaggerRegistrationError Error { get; } = error;
    internal IReadOnlyList<ValidationIssue> Issues { get; } = issues ?? Array.Empty<ValidationIssue>();
}

/// <summary>
/// Registers taggers of validated plugin descriptions and holds separate network and fingerprint consents.
/// Each requested capability needs consent for this registration and verified execution revision.
/// Consent is session state. Thread-safe.
/// </summary>
internal sealed class TaggerRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, TaggerRegistration[]> _plugins = new(StringComparer.Ordinal);
    private readonly Dictionary<TaggerRegistration, ConsentState> _consents = new(ReferenceEqualityComparer.Instance);

    // Session consent per verified execution revision, so it outlives one registration (a run registers and unregisters).
    private readonly Dictionary<(string PluginId, string TaggerKey, string Revision), TaggerHashFields> _revisionHashConsents = new();

    private sealed record ConsentState(bool Network, bool Hashes, TaggerGrant? Grant);

    internal IReadOnlyList<TaggerRegistration> Registrations
    {
        get { lock (_sync) return _plugins.Values.SelectMany(value => value).ToArray(); }
    }

    /// <summary>Validates the whole description (SDK rules) and registers each of its taggers with one invoker.</summary>
    internal IReadOnlyList<TaggerRegistration> Register(PluginDescription description, TaggerHostBinding binding, TaggerInvoker invoke)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(invoke);
        IReadOnlyList<ValidationIssue> issues = SdkValidation.ValidateDescription(description);
        if (issues.Count != 0) throw new TaggerRegistrationException(TaggerRegistrationError.InvalidDescription, issues);
        if (description.DeclarationStatus == PluginDeclarationStatus.Blocked || description.TaggersOrEmpty().Count == 0)
            throw new TaggerRegistrationException(TaggerRegistrationError.NoTaggers);
        TaggerRegistration[] registrations = description.TaggersOrEmpty()
            .Select(tagger => new TaggerRegistration(description.PluginId, description.PluginVersion, tagger, binding, invoke)).ToArray();
        lock (_sync)
        {
            if (_plugins.ContainsKey(description.PluginId)) throw new TaggerRegistrationException(TaggerRegistrationError.DuplicatePlugin);
            _plugins.Add(description.PluginId, registrations);
            foreach (TaggerRegistration registration in registrations)
                SetConsent(registration, network: false, hashes: HasRevisionHashConsent(registration));
        }
        return registrations;
    }

    /// <summary>Removes the plugin's taggers and every consent given for them.</summary>
    internal bool Unregister(string pluginId)
    {
        lock (_sync)
        {
            if (!_plugins.Remove(pluginId, out TaggerRegistration[]? registrations)) return false;
            foreach (TaggerRegistration registration in registrations)
                if (_consents.Remove(registration, out ConsentState? consent)) consent.Grant?.Dispose();
            return true;
        }
    }

    internal TaggerRegistration? Find(string pluginId, string taggerKey)
    {
        lock (_sync)
            return _plugins.TryGetValue(pluginId, out TaggerRegistration[]? values)
                ? values.FirstOrDefault(value => value.Tagger.Key == taggerKey) : null;
    }

    /// <summary>Records consent for the active revision and its snapshotted HTTPS origins.</summary>
    internal void GrantNetworkConsent(TaggerRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!registration.NeedsNetwork || string.IsNullOrWhiteSpace(registration.Binding.ExecutionRevision)
            || registration.Binding.ConsentedHttp is null) return;
        lock (_sync)
        {
            if (_consents.TryGetValue(registration, out ConsentState? previous))
                SetConsent(registration, network: true, hashes: previous.Hashes);
        }
    }

    internal void RevokeNetworkConsent(TaggerRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!registration.NeedsNetwork) return;
        lock (_sync)
        {
            if (_consents.TryGetValue(registration, out ConsentState? previous))
                SetConsent(registration, network: false, hashes: previous.Hashes);
        }
    }

    /// <summary>Records explicit consent for the exact fields shown to the user for this active registration.</summary>
    internal void GrantHashConsent(TaggerRegistration registration, TaggerHashFields fields)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!registration.NeedsHashes || fields != registration.Tagger.RequestedHashes
            || string.IsNullOrWhiteSpace(registration.Binding.ExecutionRevision)) return;
        lock (_sync)
        {
            if (_consents.TryGetValue(registration, out ConsentState? previous))
                SetConsent(registration, network: previous.Network, hashes: true);
        }
    }

    /// <summary>
    /// Production entry: records the fields the user saw for one tagger at one verified execution revision. It applies to
    /// every current and later registration of exactly that revision and fields, and never to another revision.
    /// </summary>
    internal bool GrantHashConsent(string pluginId, string taggerKey, string executionRevision, TaggerHashFields fields)
    {
        if (string.IsNullOrWhiteSpace(pluginId) || string.IsNullOrWhiteSpace(taggerKey)
            || string.IsNullOrWhiteSpace(executionRevision) || fields == TaggerHashFields.None) return false;
        lock (_sync)
        {
            _revisionHashConsents[(pluginId, taggerKey, executionRevision)] = fields;
            Refresh(pluginId, taggerKey, executionRevision);
        }
        return true;
    }

    /// <summary>Withdraws the revision's consent; running jobs of that revision lose their grant at once.</summary>
    internal void RevokeHashConsent(string pluginId, string taggerKey, string executionRevision)
    {
        if (string.IsNullOrWhiteSpace(executionRevision)) return;
        lock (_sync)
        {
            if (_revisionHashConsents.Remove((pluginId, taggerKey, executionRevision))) Refresh(pluginId, taggerKey, executionRevision);
        }
    }

    // Under _sync.
    private void Refresh(string pluginId, string taggerKey, string executionRevision)
    {
        if (!_plugins.TryGetValue(pluginId, out TaggerRegistration[]? registrations)) return;
        foreach (TaggerRegistration registration in registrations)
            if (registration.Tagger.Key == taggerKey && registration.Binding.ExecutionRevision == executionRevision
                && _consents.TryGetValue(registration, out ConsentState? previous))
                SetConsent(registration, network: previous.Network, hashes: HasRevisionHashConsent(registration));
    }

    // Under _sync.
    private bool HasRevisionHashConsent(TaggerRegistration registration) =>
        registration.NeedsHashes && !string.IsNullOrWhiteSpace(registration.Binding.ExecutionRevision)
        && _revisionHashConsents.TryGetValue((registration.PluginId, registration.Tagger.Key, registration.Binding.ExecutionRevision), out TaggerHashFields fields)
        && fields == registration.Tagger.RequestedHashes;

    internal void RevokeHashConsent(TaggerRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!registration.NeedsHashes) return;
        lock (_sync)
        {
            if (registration.Binding.ExecutionRevision is { } revision)
                _revisionHashConsents.Remove((registration.PluginId, registration.Tagger.Key, revision));
            if (_consents.TryGetValue(registration, out ConsentState? previous))
                SetConsent(registration, network: previous.Network, hashes: false);
        }
    }

    // Under _sync. Any consent change invalidates the old job and every service bound to it.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The consent dictionary owns a published grant and disposes it on replacement or unregistration.")]
    private void SetConsent(TaggerRegistration registration, bool network, bool hashes)
    {
        _consents.GetValueOrDefault(registration)?.Grant?.Dispose();
        bool allowed = (!registration.NeedsNetwork || network) && (!registration.NeedsHashes || hashes);
        TaggerHashFields fields = hashes ? registration.Tagger.RequestedHashes : TaggerHashFields.None;
        TaggerGrant? grant = allowed ? new TaggerGrant(registration, fields) : null;
        try { _consents[registration] = new ConsentState(network, hashes, grant); }
        catch
        {
            grant?.Dispose();
            throw;
        }
    }

    internal TaggerGrant? GrantFor(TaggerRegistration registration)
    {
        lock (_sync) return _consents.GetValueOrDefault(registration)?.Grant;
    }

    internal bool MayRun(TaggerRegistration registration) => GrantFor(registration) is not null;
}
