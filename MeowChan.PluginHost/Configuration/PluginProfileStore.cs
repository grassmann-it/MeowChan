using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Configuration;

/// <summary>
/// Profile-owned atomic store. A separate stable lock file serializes readers and writers across processes;
/// the revision is rechecked under that lock. Corrupt state is never replaced with defaults.
/// </summary>
public sealed partial class PluginProfileStore : IPluginProfileStore
{
    private const int FormatVersion = 1;
    private const int DeliveredFormatVersion = 2;
    private const int MaximumStoreBytes = 24 * 1024 * 1024;
    private readonly string directory;
    private readonly string path;
    private readonly string lockPath;
    private readonly Func<string, bool> initiallyEnabled;
    private readonly Func<IReadOnlyList<string>>? repairRestrictedSources;
    private readonly SemaphoreSlim? repairPermissionGate;

    public PluginProfileStore(string profileDirectory) : this(profileDirectory, static _ => true) { }

    /// <summary>
    /// Uses the host's default only when a plugin identity is first recorded. Saved enable choices
    /// remain authoritative; resolving a provisional owner cannot bypass a disabled default.
    /// </summary>
    public PluginProfileStore(string profileDirectory, Func<string, bool> initiallyEnabled,
        Func<IReadOnlyList<string>>? repairRestrictedSources = null)
        : this(profileDirectory, initiallyEnabled, repairRestrictedSources, null) { }

    /// <summary>The gate must be the same gate used by every writer of the supplied live permission authority.
    /// The store borrows it and does not dispose it. The original three-argument constructor remains ABI-compatible.</summary>
    public PluginProfileStore(string profileDirectory, Func<string, bool> initiallyEnabled,
        Func<IReadOnlyList<string>>? repairRestrictedSources, SemaphoreSlim? repairPermissionGate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        ArgumentNullException.ThrowIfNull(initiallyEnabled);
        this.initiallyEnabled = initiallyEnabled;
        this.repairRestrictedSources = repairRestrictedSources;
        this.repairPermissionGate = repairPermissionGate;
        directory = Path.Combine(Path.GetFullPath(profileDirectory), "plugin-state");
        path = Path.Combine(directory, "state.json");
        lockPath = Path.Combine(directory, "state.lock");
    }

    /// <summary>Host-owned table of replaced bundled plugin identities (old ID → successor ID); see <see cref="SupersededBundledPlugins"/>.
    /// Empty by default: no identity is ever treated as replaced unless the host says so.</summary>
    public IReadOnlyDictionary<string, string> SupersededBundledPlugins { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Optional diagnostics sink. Startup writes one Information line per automatic in-place bundled
    /// update that carried existing rights or accepted a narrowing-only declaration change without review, and one per
    /// pinned release that was moved to its rebuilt build of the same version (#130).</summary>
    public Serilog.ILogger? Logger { get; init; }

    internal Func<PluginArtifact, string?, string?, CancellationToken, Task<string?>>? CheckArtifactAsync { get; init; }
    internal Func<string?, string?>? MarketplacePackageIdForCandidatePath { get; init; }

    public string StorePath => path;
    /// <summary>Immutable original v1 envelope, not an automatic recovery source. Restore only
    /// with the application closed and the matching full profile snapshot; older readers reject v2.</summary>
    public string PreV2BackupPath => Path.Combine(directory, "state.pre-v2.json");
    public string PreV2BackupSha256Path => PreV2BackupPath + ".sha256";
    public event Action<PluginLifecycleChange>? LifecycleChanged;
    public event Action<PluginGrantChange>? GrantChanged;

    public async Task<PluginProfileSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        // ReplaceFile can briefly hide the destination name on Windows. Read under the
        // same stable lease so a replacement cannot be mistaken for a new empty profile.
        await using FileStream lease = await AcquireLockAsync(cancellationToken, FileAccess.Read).ConfigureAwait(false);
        return await ReadCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<PluginProfileSnapshot> ObserveCandidateAsync(PluginCandidateObservation candidate, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        candidate = Clone(candidate);
        ValidateObservation(candidate);
        return MutateDocumentAsync(expectedRevision, document =>
        {
            PluginProfileSnapshot state = ReleaseProvisionalOwners(document.Profile, [candidate]);
            PluginActivationSnapshot plugin = FindOrCreate(state, candidate.PluginId);
            List<PluginCandidateSnapshot> candidates = plugin.Candidates.Where(item => item.CandidateId != candidate.CandidateId).ToList();
            if (CandidateOwners(state, document.Provenance).TryGetValue(candidate.CandidateId, out string? owner) && owner != candidate.PluginId)
                throw new ArgumentException("A candidate identity cannot move to another plugin implicitly.");
            candidates.Add(ToSnapshot(candidate));
            return Task.FromResult(document with { Profile = Replace(state, plugin with { Candidates = candidates }) });
        }, cancellationToken);
    }

    public Task<PluginProfileSnapshot> ApplyStartupAsync(IReadOnlyList<PluginCandidateObservation> candidates, long expectedRevision,
        CancellationToken cancellationToken = default) => ApplyStartupCoreAsync(candidates, null, null, expectedRevision, cancellationToken);

    public Task<PluginProfileSnapshot> ApplyBundledStartupAsync(IReadOnlyList<PluginCandidateObservation> candidates,
        IReadOnlyList<DeliveredCandidateProvenance> delivered, IReadOnlyList<string> restrictedSourceIds,
        long expectedRevision, CancellationToken cancellationToken = default) =>
        ApplyStartupCoreAsync(candidates, delivered, restrictedSourceIds, expectedRevision, cancellationToken);

    internal Task<PluginProfileSnapshot> ApplyBundledStartupAsync(IReadOnlyList<PluginCandidateObservation> candidates,
        IReadOnlyList<DeliveredCandidateProvenance> delivered, IReadOnlyList<string> restrictedSourceIds,
        long expectedRevision, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? localMoves) =>
        ApplyStartupCoreAsync(candidates, delivered, restrictedSourceIds, expectedRevision, cancellationToken, localMoves);

    private Task<PluginProfileSnapshot> ApplyStartupCoreAsync(IReadOnlyList<PluginCandidateObservation> candidates,
        IReadOnlyList<DeliveredCandidateProvenance>? delivered, IReadOnlyList<string>? restrictedSourceIds,
        long expectedRevision, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? localMoves = null)
    {
        PluginCandidateObservation[] observations = Clone(candidates.ToArray());
        DeliveredCandidateProvenance[]? proofs = delivered is null ? null : Clone(delivered.ToArray());
        string[]? restricted = restrictedSourceIds?.ToArray();
        foreach (PluginCandidateObservation candidate in observations) ValidateObservation(candidate);
        if (observations.Select(item => item.CandidateId).Distinct(StringComparer.Ordinal).Count() != observations.Length)
            throw new ArgumentException("Startup inventory contains duplicate candidate identities.");
        // Logged only after the profile write succeeded, so no line claims an update that was not saved.
        List<(string PluginId, string From, string To, string Path, string Carried, string? PinnedVersion)> carryOvers = new();
        return LogCarryOversAfter(carryOvers, MutateStartupDocumentAsync(expectedRevision, async (document, startupOriginal) =>
        {
            // The binding in the envelope that this startup update is replacing.
            string? boundReselectionBackup = document.ReselectionBackupSha256;
            var priorProvenance = document.Provenance;
            bool prunedInventory = false;
            Task<string?>? reselectionBackupCheck = null;
            if (proofs is not null)
            {
                if (proofs.Select(p => p.CandidateId).Distinct(StringComparer.Ordinal).Count() != proofs.Length ||
                    proofs.Any(proof => !observations.Any(c => c.Problem is null && BundledCandidateMigration.Matches(proof, ToSnapshot(c)))))
                    throw new ArgumentException("Delivered evidence does not match the successful startup inventory.");
                List<DeliveredCandidateProvenance> evidence = document.Provenance.ToList();
                foreach (DeliveredCandidateProvenance proof in proofs)
                {
                    DeliveredCandidateProvenance? known = evidence.FirstOrDefault(p => p.CandidateId == proof.CandidateId && p.ExecutionRevision == proof.ExecutionRevision);
                    if (known is not null && known != proof) throw new InvalidDataException("Delivered provenance changed for a retained identity.");
                    if (known is null) evidence.Add(proof);
                }
                document = document with { Provenance = evidence, RestrictedSourceIds = restricted ?? [] };
                if (evidence.Count > BundledCandidateMigration.MaximumEvidence)
                {
                    document = document with { Provenance = RetainProvenance(document, observations) };
                    prunedInventory = document.Provenance.Count < evidence.Count;
                }
                BundledCandidateMigration.Validate(document);
            }
            // Capture the live authority itself, not only its union with persisted/startup
            // restrictions: a removal during verification is a change too.
            string[]? initialLiveRestrictions = repairRestrictedSources?.Invoke()
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (initialLiveRestrictions is not null)
                document = document with { RestrictedSourceIds = document.RestrictedSourceIds.Concat(initialLiveRestrictions)
                    .Distinct(StringComparer.Ordinal).ToArray() };
            PluginProfileSnapshot state = document.Profile;
            state = ReleaseProvisionalOwners(state, observations);
            // A source file changing its declared plugin identity is an unavailable update of
            // that existing candidate, not permission to transfer its configuration or rights.
            var candidateOwners = CandidateOwners(state, priorProvenance);
            var history = document.Provenance.ToLookup(proof => proof.CandidateId, StringComparer.Ordinal);
            PluginCandidateObservation[] startup = observations.Select(candidate =>
            {
                if (!candidateOwners.TryGetValue(candidate.CandidateId, out string? owner) || owner == candidate.PluginId) return candidate;
                // A failed probe at a retired path did not declare a new identity. Keep its failure under the known owner.
                if (candidate.Description is null && candidate.Problem is not null && candidate.PluginId == "unavailable-" + candidate.CandidateId)
                    return candidate with { PluginId = owner };
                return new PluginCandidateObservation(candidate.CandidateId, owner, null, null,
                    $"Candidate plugin identity changed from '{owner}' to '{candidate.PluginId}'. Install it as a separate candidate to select the new identity explicitly.", candidate.CandidatePath);
            }).ToArray();
            // A bundled identity replaced by its delivered successor keeps its record but no longer claims sources.
            HashSet<string> superseded = Configuration.SupersededBundledPlugins.AtStartup(state, startup, proofs, SupersededBundledPlugins);
            // Preserve the old ownership of active source IDs before any new candidates are considered.
            Dictionary<string, string> sourceOwners = new(StringComparer.Ordinal);
            foreach (PluginActivationSnapshot old in state.Plugins.Where(plugin => plugin.Active is not null && !superseded.Contains(plugin.PluginId)))
                foreach (SourceDescription source in old.Active!.Description.Sources) sourceOwners.TryAdd(source.SourceId, old.PluginId);
            foreach ((string sourceId, string owner) in state.SelectedSourceOwners)
                if (!superseded.Contains(owner)) sourceOwners[sourceId] = owner;
            List<PluginActivationSnapshot> plugins = new();
            IEnumerable<string> pluginIds = state.Plugins.Select(plugin => plugin.PluginId)
                .Concat(startup.Select(candidate => candidate.PluginId)).Distinct(StringComparer.Ordinal);
            foreach (string pluginId in pluginIds)
            {
                PluginActivationSnapshot old = FindOrCreate(state, pluginId);
                PluginCandidateObservation[] present = startup.Where(candidate => candidate.PluginId == pluginId).ToArray();
                List<PluginCandidateSnapshot> inventory = old.Candidates
                    .Where(candidate => !present.Any(item => item.CandidateId == candidate.CandidateId))
                    .Select(candidate => candidate with { IsPresent = false, Problem = "Candidate is missing from the startup inventory." }).ToList();
                inventory.AddRange(present.Select(ToSnapshot));
                string? selected = old.SelectedCandidateId;
                if (selected is null && present.Length == 1) selected = present[0].CandidateId;
                // A transition marker is evidence about the exact active executable.  Do not
                // carry it through an activation attempt: a blocked/failed start must not
                // present the old automatic approval as if the new build were still active.
                PluginActivationSnapshot next = old with { Candidates = inventory, SelectedCandidateId = selected, Active = null,
                    LastGood = old.Active ?? old.LastGood, AutomaticSdkTransition = null,
                    LifecycleRevision = checked(old.LifecycleRevision + 1), Problem = null };
                PluginReleaseSnapshot? release = null;
                PluginReleaseSnapshot? movedLocalBasis = null;
                BundledRepairBinding? automaticBinding = null;
                BundledBooruStartup.Update? booruUpdate = null;
                (string From, string Path, string Carried)? carryOver = null;
                bool sdkUpgrade = false, pinnedUpdate = false, movedBundle = false, installedBuildChanged = false;
                if (superseded.Contains(pluginId))
                    next = next with { Problem = "Replaced by the bundled plugin '" + SupersededBundledPlugins[pluginId] + "', which serves the same sources." };
                // The 1.2 marketplace inventory retired these route-less declarations. An absent
                // placeholder has no runtime to restore, but its saved record can stay for older releases.
                else if (present.Length == 0 && (pluginId is "meowchan.source.anonimageboards" or "meowchan.source.gurocx")
                    && (old.Active ?? old.Pinned ?? old.LastGood)?.Description.DeclarationStatus == PluginDeclarationStatus.Blocked)
                {
                    release = null;
                }
                else if (old.Pinned is not null)
                {
                    release = BundledCandidateMigration.PinnedRelease(old)!;
                    // #130: a pin means "stay on this release". The same file rebuilt with the same version and
                    // declaration moves the pin to the new build; anything else keeps the pinned build as it is.
                    PluginCandidateSnapshot? rebuilt = inventory.FirstOrDefault(item => item.CandidateId == old.Pinned.CandidateId);
                    PreReplacementBasis pinnedBasis = BundledCandidateMigration.TrustedPreReplacementBasis(document, old);
                    bool canSerializePinnedPermissions = repairRestrictedSources is null || repairPermissionGate is not null;
                    if (canSerializePinnedPermissions && rebuilt?.Artifact is not null &&
                        BundledCandidateMigration.CanAutomaticallyUpdatePinnedRelease(document, old, rebuilt, pinnedBasis, proofs, present.Length))
                    {
                        // The exact existing rights this update carries over, frozen before async IO (as on the unpinned path).
                        string frozenPermissions = BundledRepairPermissionReview.Json(document, old, rebuilt);
                        bool accepted;
                        try
                        {
                            DeliveredCandidateProvenance proof = proofs!.Single(value => BundledCandidateMigration.Matches(value, rebuilt));
                            await PluginInstallationInventory.VerifyRepairTargetAsync(proof, rebuilt.Artifact, rebuilt.Description!, cancellationToken)
                                .ConfigureAwait(false);
                            string[]? currentLiveRestrictions = repairRestrictedSources?.Invoke()
                                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                            if (currentLiveRestrictions is not null)
                                document = document with { RestrictedSourceIds = document.RestrictedSourceIds.Concat(currentLiveRestrictions)
                                    .Distinct(StringComparer.Ordinal).ToArray() };
                            // Never carry over a right that appeared or changed during the verification IO.
                            accepted = BundledCandidateMigration.CanAutomaticallyUpdatePinnedRelease(document, old, rebuilt, pinnedBasis, proofs, present.Length)
                                && frozenPermissions == BundledRepairPermissionReview.Json(document, old, rebuilt);
                        }
                        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException)
                        { accepted = false; }
                        // A failed verification keeps today's behavior: the pinned build stays and the review route remains.
                        if (accepted)
                        {
                            carryOver = (pinnedBasis.ExecutionRevision!, rebuilt.CandidatePath ?? "",
                                BundledCandidateMigration.DescribeInPlaceCarryOver(document, old, rebuilt, pinnedBasis, pinnedRelease: true) ?? "no special rights");
                            release = new(rebuilt.CandidateId, rebuilt.Artifact, rebuilt.Description!, release.Configuration);
                            pinnedUpdate = true;
                        }
                    }
                }
                else if (selected is null)
                    next = next with { Problem = present.Length > 1 ? "Multiple candidates require an explicit selection." : "Plugin is missing." };
                else
                {
                    BundledRepairBinding? binding = document.Bindings.FirstOrDefault(b => b.PluginId == pluginId && b.SelectedCandidateId == selected);
                    string effectiveCandidate = binding?.TargetCandidateId ?? selected;
                    PluginCandidateSnapshot? candidate = inventory.FirstOrDefault(item => item.CandidateId == effectiveCandidate);
                    PreReplacementBasis previous = BundledCandidateMigration.TrustedPreReplacementBasis(document, old);
                    bool localMoveNeedsReview = false;
                    // The snapshot proves the path move. Only an established identical build can keep its consent.
                    if (binding is null && candidate?.IsPresent != true && old.Enabled &&
                        (old.Active ?? old.LastGood) is { } established && established.CandidateId == selected &&
                        established.Artifact.MarketplacePackageId is null && !history.Contains(selected) &&
                        localMoves?.TryGetValue(selected, out string? localId) == true &&
                        inventory.FirstOrDefault(item => item.CandidateId == localId) is
                            { IsPresent: true, Problem: null, Artifact: { MarketplacePackageId: null }, Description: not null } local &&
                        IsProfileLocal(local) && !history.Contains(local.CandidateId))
                    {
                        movedLocalBasis = BundledCandidateMigration.IdenticalEstablishedLocalAlias(document, old, local, profileLocal: true);
                        if (movedLocalBasis is null) localMoveNeedsReview = true;
                        else candidate = local;
                    }
                    bool canSerializePermissions = repairRestrictedSources is null || repairPermissionGate is not null;
                    bool booruFamily = BundledBooruStartup.IsFamily(pluginId);
                    PluginReleaseSnapshot? relocatedRepair = null;
                    if (movedLocalBasis is null && !localMoveNeedsReview && canSerializePermissions && present.Length == 1)
                    {
                        PluginCandidateSnapshot replacement = ToSnapshot(present[0]);
                        if (booruFamily)
                            booruUpdate = BundledBooruStartup.Plan(document, old, replacement, previous, binding, proofs, startup);
                        if (booruUpdate is not null || !booruFamily && binding is null && candidate?.IsPresent != true &&
                            BundledCandidateMigration.CanAutomaticallyFollowMovedBundle(document, old, replacement, previous, proofs))
                        {
                            candidate = replacement;
                            movedBundle = replacement.CandidateId != selected;
                        }
                        else if (binding is not null && candidate?.IsPresent != true && proofs is not null &&
                            BundledCandidateMigration.RelocatedRepairTarget(document, old, binding, replacement, proofs) is { } relocated)
                        {
                            // Keep the original selection and consent. Publish the new physical target
                            // only after verification, permission checks and successful activation.
                            candidate = replacement;
                            relocatedRepair = relocated;
                            binding = binding with { TargetCandidateId = replacement.CandidateId };
                            automaticBinding = binding;
                        }
                    }
                    bool buildChanged = candidate?.Artifact is not null && previous.HasHistory &&
                        (previous.Missing || previous.ExecutionRevision != candidate.Artifact.ExecutionRevision);
                    bool deliveredCandidate = candidate is not null && document.Provenance.Any(p => BundledCandidateMigration.Matches(p, candidate));
                    bool deliveredIdentity = candidate is not null && (binding is not null || previous.Provenance is not null ||
                        document.Provenance.Any(p => p.CandidateId == candidate.CandidateId));
                    if (!deliveredIdentity && candidate is { Artifact: { } observed, Description: not null, Problem: null, IsPresent: true })
                    {
                        PluginArtifact? retained = RetainedInstalledArtifact(old, candidate, previous);
                        installedBuildChanged = InstalledBuildChanged(candidate, retained, buildChanged);
                        if (old.Active is null && old.LastGood is null)
                            next = next with { UnconfiguredInstalledBuild = retained ?? observed };
                    }
                    // An explicitly selected same-code local Pending may relocate established code,
                    // but may not attest a first activation, claim delivered provenance or mask material changes.
                    bool selectedLocalAlias = candidate is not null && old.SelectedCandidateId == candidate.CandidateId &&
                        old.Pending is { } pendingAlias && pendingAlias.CandidateId == candidate.CandidateId &&
                        BundledCandidateMigration.SameExecutableAndDescription(pendingAlias, candidate) &&
                        BundledCandidateMigration.IdenticalEstablishedLocalAlias(document, old, candidate, IsProfileLocal(candidate)) is not null;
                    bool bindingMatches = binding is not null && !previous.Missing && previous.Provenance?.SlotId == binding.SlotId &&
                        candidate?.Artifact?.ExecutionRevision == binding.TargetExecutionRevision &&
                        (binding.ReviewedDescriptionFingerprint is null || candidate.Description is not null &&
                            BundledCandidateMigration.DescriptionHash(candidate.Description) == binding.ReviewedDescriptionFingerprint) &&
                        document.Provenance.Any(p => p.SlotId == binding.SlotId && BundledCandidateMigration.Matches(p, candidate));
                    if (bindingMatches && binding?.AddedSourceId is { } added)
                    {
                        // This consent names an exact, currently delivered expansion. A different
                        // candidate, ambiguous inventory or newly discovered right cannot use it.
                        // An older consent also cannot bypass the current delivery contract.
                        var currentSlot = proofs?.Where(p => p.SlotId == binding.SlotId).ToArray();
                        bindingMatches = old.BundledSourceOptIn == BundledFamilyExpansion.RequiredSiteOptIn(pluginId, added) && present.Length == 1 &&
                            currentSlot is { Length: 1 } && BundledCandidateMigration.Matches(currentSlot[0], candidate!) &&
                            binding.OriginalRelease is { } original && candidate!.Description is { } targetDescription &&
                            BundledFamilyExpansion.AddedSource(binding.SlotId, original.Description, targetDescription) == added;
                        if (bindingMatches && buildChanged)
                        {
                            // Do not fall back to generic settings migration if the reviewed Pending
                            // release was replaced or lost before the first successful activation.
                            bindingMatches = canSerializePermissions && (relocatedRepair ?? MatchingBasis(old, candidate!.CandidateId)) is { } reviewed &&
                                reviewed.ExecutionRevision == binding.TargetExecutionRevision &&
                                BundledCandidateMigration.DescriptionHash(reviewed.Description) == binding.ReviewedDescriptionFingerprint;
                        }
                    }
                    if (bindingMatches && binding is not null && (relocatedRepair is not null || binding.AddedSourceId is not null && buildChanged))
                    {
                        try
                        {
                            var current = proofs!.Single(p => p.SlotId == binding.SlotId);
                            await PluginInstallationInventory.VerifyRepairTargetAsync(current, candidate!.Artifact!,
                                candidate.Description!, cancellationToken).ConfigureAwait(false);
                            document = WithCurrentRepairRestrictions(document);
                            if (binding.AddedSourceId is { } source && buildChanged)
                                bindingMatches = !BundledFamilyExpansion.HasPriorAuthority(document, source) &&
                                    !BundledCandidateMigration.HasOwnerConflict(state, pluginId, candidate.Description!);
                        }
                        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException)
                        { bindingMatches = false; }
                    }
                    bool considerInPlaceUpdate = relocatedRepair is null && !booruFamily && !movedBundle && buildChanged && canSerializePermissions;
                    sdkUpgrade = considerInPlaceUpdate && candidate?.Description is { } sdkDescription &&
                        !startup.Any(other => other.PluginId != pluginId && other.Description is { } otherDescription &&
                            sdkDescription.Sources.Any(source => otherDescription.Sources.Any(item => item.SourceId == source.SourceId))) &&
                        BundledCandidateMigration.CanAutomaticallyUpgradeSdk(document, old, candidate, previous, proofs, present.Length);
                    bool automaticBundleUpdate = booruUpdate is not null || movedBundle || sdkUpgrade || considerInPlaceUpdate &&
                        BundledCandidateMigration.CanAutomaticallyUpdateKnownBundle(document, old, candidate, previous, proofs, present.Length);
                    string? sdkPermissions = sdkUpgrade
                        ? BundledRepairPermissionReview.Json(document, old, candidate!) : null;
                    // #130: the exact existing rights an in-place update carries over, frozen before async IO.
                    string? inPlacePermissions = automaticBundleUpdate && !sdkUpgrade
                        ? BundledRepairPermissionReview.Json(document, old, candidate!) : null;
                    string? automaticUpdateProblem = null;
                    if (automaticBundleUpdate)
                    {
                        try
                        {
                            DeliveredCandidateProvenance proof = proofs!.Single(value => BundledCandidateMigration.Matches(value, candidate!));
                            // Revalidate shipped bytes AND imported cache under the writer lease.
                            await PluginInstallationInventory.VerifyRepairTargetAsync(proof, candidate!.Artifact!, candidate.Description!, cancellationToken)
                                .ConfigureAwait(false);
                            string[]? currentLiveRestrictions = repairRestrictedSources?.Invoke()
                                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                            if (currentLiveRestrictions is not null)
                                document = document with { RestrictedSourceIds = document.RestrictedSourceIds.Concat(currentLiveRestrictions)
                                    .Distinct(StringComparer.Ordinal).ToArray() };
                            bool authorityUnchanged = booruUpdate is not null
                                ? (initialLiveRestrictions is null || currentLiveRestrictions is not null &&
                                    initialLiveRestrictions.SequenceEqual(currentLiveRestrictions, StringComparer.Ordinal)) &&
                                    BundledBooruStartup.Plan(document, old, candidate, previous, binding, proofs, startup) is not null &&
                                    inPlacePermissions == BundledRepairPermissionReview.Json(document, old, candidate)
                                : sdkUpgrade
                                ? (initialLiveRestrictions is null || currentLiveRestrictions is not null &&
                                    initialLiveRestrictions.SequenceEqual(currentLiveRestrictions, StringComparer.Ordinal)) &&
                                    BundledCandidateMigration.CanAutomaticallyUpgradeSdk(document, old, candidate, previous, proofs, present.Length) &&
                                    sdkPermissions == BundledRepairPermissionReview.Json(document, old, candidate!)
                                : (movedBundle
                                    ? BundledCandidateMigration.CanAutomaticallyFollowMovedBundle(document, old, candidate, previous, proofs)
                                    : BundledCandidateMigration.CanAutomaticallyUpdateKnownBundle(document, old, candidate, previous, proofs, present.Length)) &&
                                  // Never carry over a right that appeared or changed during the verification IO.
                                  inPlacePermissions == BundledRepairPermissionReview.Json(document, old, candidate);
                            if (!authorityUnchanged)
                            {
                                automaticBundleUpdate = false;
                                sdkUpgrade = false;
                                automaticUpdateProblem = "Bundled update authority changed during integrity verification.";
                            }
                            // Check the retained backup before choosing the release. A damaged backup
                            // blocks this family and leaves the rest of the profile free to start.
                            else if (booruUpdate is not null && await (reselectionBackupCheck ??= AutomaticUpdateReselectionBackupProblemAsync(
                                startupOriginal, boundReselectionBackup, cancellationToken)).ConfigureAwait(false) is { } backupProblem)
                            {
                                automaticBundleUpdate = false;
                                automaticUpdateProblem = backupProblem;
                            }
                            else
                            {
                                if (booruUpdate is not null) bindingMatches = true;
                                else if (binding is not null)
                                {
                                    // Explicit permission consent is scoped to the old executable.
                                    // Keep an existing declaration review in sync with the verified target
                                    // so the binding still matches at the next start.
                                    automaticBinding = binding with { TargetExecutionRevision = candidate.Artifact!.ExecutionRevision,
                                        AddedSourceId = null, // A later #130 update has its own independently verified authority.
                                        ReauthorizedPermissionFingerprint = null,
                                        ReviewedDescriptionFingerprint = binding.ReviewedDescriptionFingerprint is null
                                            ? null
                                            : BundledCandidateMigration.DescriptionHash(candidate.Description!) };
                                    bindingMatches = true;
                                }
                                if (booruUpdate is null && !movedBundle && !sdkUpgrade && previous.ExecutionRevision is { } fromExecution &&
                                    BundledCandidateMigration.DescribeInPlaceCarryOver(document, old, candidate!, previous) is { } carried)
                                    carryOver = (fromExecution, candidate!.CandidatePath ?? "", carried);
                            }
                        }
                        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException)
                        {
                            automaticBundleUpdate = false;
                            automaticUpdateProblem = "Bundled update integrity validation failed: " + error.Message;
                        }
                    }
                    if (automaticUpdateProblem is not null)
                        next = next with { Problem = automaticUpdateProblem };
                    else if (localMoveNeedsReview)
                        next = next with { Problem = PluginActivationProblems.InstalledBuildChanged };
                    else if (candidate is null || !candidate.IsPresent || candidate.Problem is not null || candidate.Artifact is null || candidate.Description is null)
                        next = next with { Problem = candidate?.Problem ?? "Selected candidate is unavailable." };
                    else if (binding is not null && !bindingMatches)
                        next = next with { Problem = PluginActivationProblems.ConfirmedTargetChanged };
                    else if (deliveredIdentity && !deliveredCandidate && !selectedLocalAlias)
                        next = next with { Problem = PluginActivationProblems.NoDeliveredProvenance };
                    else if (deliveredIdentity && previous.Missing)
                        next = next with { Problem = PluginActivationProblems.NoTrustedBasis };
                    else if (deliveredCandidate && buildChanged && !bindingMatches && !automaticBundleUpdate)
                        next = next with { Problem = PluginActivationProblems.ExecutableChanged };
                    else if (installedBuildChanged && !HasExplicitBuildSelection(old, candidate))
                    {
                        next = next with { Problem = PluginActivationProblems.InstalledBuildChanged };
                        // Older profiles used Pending for both saving settings and selecting a build.
                        // Keep those settings, but ask for a fresh selection of the changed executable.
                        if (MatchingBuildDraft(old.Pending, candidate) is { } legacy)
                            next = next with { Pending = null, InstalledBuildDraft = MatchingBuildDraft(old.InstalledBuildDraft, candidate) ?? legacy };
                    }
                    // Persisted consent cannot replace serialization of a live permission authority.
                    // Legacy callers without its shared gate retain the raw inheritance guard.
                    // An accepted automatic update (SDK bridge or #130 in-place carry-over) rechecked its rights above.
                    else if (deliveredCandidate && !automaticBundleUpdate && (repairRestrictedSources is not null && repairPermissionGate is null
                        ? BundledCandidateMigration.HasInheritedRights(document, old, candidate, buildChanged)
                        : BundledCandidateMigration.HasUnreviewedInheritedRights(document, old, candidate, binding, buildChanged)))
                        next = next with { Problem = PluginActivationProblems.InheritedGrantsBlocked };
                    else
                    {
                        PluginReleaseSnapshot? basis = MatchingBasis(old, candidate.CandidateId);
                        if (relocatedRepair is not null)
                            release = relocatedRepair;
                        else if (movedLocalBasis is not null)
                            release = new(candidate.CandidateId, candidate.Artifact, candidate.Description, movedLocalBasis.Configuration);
                        else if (automaticBundleUpdate)
                            release = new(candidate.CandidateId, candidate.Artifact, candidate.Description,
                                booruUpdate?.Configuration ?? old.Pending?.Configuration ?? previous.Release!.Configuration);
                        else if (basis?.ExecutionRevision == candidate.Artifact.ExecutionRevision &&
                            SdkJson.Serialize(basis.Description).AsSpan().SequenceEqual(SdkJson.Serialize(candidate.Description)))
                            release = candidate.Artifact.MarketplacePackageId is not null
                                ? basis with { Artifact = candidate.Artifact } : basis;
                        else
                        {
                            ConfigurationMigrationResult migration = PluginSettingsMigration.Migrate(basis, candidate.Description);
                            if (migration.Configuration is null)
                                next = next with { Problem = "Settings correction required: " + string.Join("; ", migration.Issues.Select(issue => issue.Path + ": " + issue.Message)) };
                            else release = new(candidate.CandidateId, candidate.Artifact, candidate.Description, migration.Configuration);
                        }
                    }
                }
                if (release is not null && CheckArtifactAsync is { } checkArtifact)
                {
                    PluginCandidateSnapshot? candidate = inventory.FirstOrDefault(item => item.CandidateId == release.CandidateId);
                    if (await checkArtifact(release.Artifact, release.Description.PluginId, candidate?.CandidatePath,
                        cancellationToken).ConfigureAwait(false) is { } problem)
                    {
                        next = next with { Problem = problem };
                        release = null;
                    }
                }
                if (release is not null)
                {
                    string[] conflicts = release.Description.Sources.Where(source => sourceOwners.TryGetValue(source.SourceId, out string? owner)
                        && owner != pluginId).Select(source => source.SourceId).ToArray();
                    // With no prior owner, two new descriptions are ambiguous: neither wins by enumeration order.
                    string[] newConflicts = release.Description.Sources.Where(source => !sourceOwners.ContainsKey(source.SourceId)
                        && startup.Any(other => other.PluginId != pluginId && other.Description?.Sources.Any(item => item.SourceId == source.SourceId) == true))
                        .Select(source => source.SourceId).ToArray();
                    if (conflicts.Length + newConflicts.Length != 0)
                        next = next with { Problem = "Source identity conflict requires explicit selection: " + string.Join(", ", conflicts.Concat(newConflicts)) };
                    else
                    {
                        if (booruUpdate is not null)
                        {
                            byte[] backupSource = startupOriginal ?? throw new InvalidOperationException("Missing established plugin profile.");
                            string backupHash = document.ReselectionBackupSha256
                                ?? Convert.ToHexStringLower(SHA256.HashData(backupSource));
                            try
                            {
                                await PreserveReselectionBackupAsync(backupSource, backupHash, cancellationToken).ConfigureAwait(false);
                            }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                            {
                                next = next with { Problem = "Automatic bundled update deferred: " + error.Message };
                                plugins.Add(SameExceptRevision(old, next) ? old : next);
                                continue;
                            }
                            document = document with { ReselectionBackupSha256 = backupHash };
                        }
                        PluginReleaseSnapshot? lastGood = old.LastGood;
                        if (movedLocalBasis is not null)
                        {
                            if (lastGood is not null && lastGood.CandidateId == movedLocalBasis.CandidateId &&
                                lastGood.ExecutionRevision == release.ExecutionRevision)
                                lastGood = lastGood with { CandidateId = release.CandidateId, Artifact = release.Artifact };
                        }
                        else if (old.Active is not null && !SameBuild(old.Active, release)) lastGood = old.Active;
                        PluginSdkTransitionSnapshot? sdkTransition = sdkUpgrade
                            ? new((old.Active ?? old.LastGood)!.Description.SdkVersion, release.Description.SdkVersion, release.ExecutionRevision)
                            : old.AutomaticSdkTransition is { } existingTransition &&
                                old.Active?.ExecutionRevision == existingTransition.ExecutionRevision &&
                                release.ExecutionRevision == existingTransition.ExecutionRevision &&
                                release.Description.SdkVersion == existingTransition.ToSdkVersion
                                    ? existingTransition : null;
                        next = next with { Active = release, Pending = null, LastGood = lastGood ?? release,
                            ExplicitlySelectedBuild = null, UnconfiguredInstalledBuild = null,
                            SelectedCandidateId = movedBundle || movedLocalBasis is not null ? release.CandidateId : next.SelectedCandidateId,
                            BundledSourceOptIn = booruUpdate?.AddedSource ?? old.BundledSourceOptIn,
                            Pinned = old.Pinned is null ? null : release, AutomaticSdkTransition = sdkTransition,
                            LifecycleRevision = checked(old.LifecycleRevision + 1),
                            Problem = present.Length > 1 ? "Multiple candidates exist; the selected candidate is retained."
                                // Shown once on the plugin's card; the next start clears it (#130).
                                : pinnedUpdate ? PluginActivationProblems.PinnedReleaseUpdatedInPlace : null };
                        if (installedBuildChanged)
                        {
                            // Existing grants belong to the prior local executable. Retain the old grants
                            // while it can still run, and revoke them atomically with a successful switch.
                            state = state with { Grants = state.Grants.Select(grant =>
                                grant.PluginId == pluginId && grant.Access != FilterDataAccess.None
                                    ? grant with { Access = FilterDataAccess.None, Revision = checked(grant.Revision + 1) }
                                    : grant).ToArray() };
                        }
                        // Advance an established binding only with the accepted activation,
                        // never while a later ownership/conflict check can still reject it.
                        if (booruUpdate is not null)
                        {
                            // The verified delivery is now selected directly. Any prior binding
                            // remains in the immutable backup and no longer supplies startup authority.
                            document = document with { Bindings = document.Bindings.Where(value => value.PluginId != pluginId).ToArray() };
                        }
                        else if (automaticBinding is { } acceptedBinding)
                            document = document with { Bindings = document.Bindings
                                .Select(value => value.PluginId == pluginId ? acceptedBinding : value).ToArray() };
                        if (carryOver is { } accepted && accepted.From != release.ExecutionRevision)
                            carryOvers.Add((pluginId, accepted.From, release.ExecutionRevision, accepted.Path, accepted.Carried,
                                pinnedUpdate ? release.Description.PluginVersion : null));
                        // Any accepted delivered build consumes the bridge to its SDK version.
                        if (release.Description.SdkVersion is "1.1.0" or "1.2.0" && document.Provenance.Any(p => p.PluginId == pluginId) &&
                            !BundledCandidateMigration.HasAcceptedSdk(document, pluginId, release.Description.SdkVersion))
                            document = document with { AcceptedSdkUpgrades = document.AcceptedSdkUpgrades
                                .Where(upgrade => upgrade.PluginId != pluginId)
                                .Append(new AcceptedSdkUpgrade(pluginId, release.ExecutionRevision)
                                { SdkVersion = release.Description.SdkVersion }).ToArray() };
                    }
                }
                // The activation attempt above clears Active and advances the lifecycle fence so that a
                // blocked or failed start never keeps presenting a stale active build. When the attempt
                // ends exactly where it began, nothing changed: keep the persisted entry (and its fence)
                // so a clean start on an unchanged profile writes nothing.
                int candidatesBeforeCleanup = next.Candidates.Count;
                next = RetireMissingCandidates(next, document.Bindings.FirstOrDefault(b => b.PluginId == pluginId), history, proofs);
                prunedInventory |= candidatesBeforeCleanup != next.Candidates.Count;
                plugins.Add(SameExceptRevision(old, next) ? old : next);
            }
            document = document with { Profile = state with { Plugins = plugins } };
            if (proofs is null) return document;
            var retainedProofs = RetainProvenance(document, observations);
            prunedInventory |= retainedProofs.Count < document.Provenance.Count;
            if (prunedInventory && document.InventoryBackupSha256 is null && startupOriginal is not null)
            {
                string hash = Convert.ToHexStringLower(SHA256.HashData(startupOriginal));
                await PreserveExactFileAsync(Path.Combine(directory, $"state.pre-inventory-{hash}.json"),
                    startupOriginal, MaximumStoreBytes, cancellationToken, "Plugin inventory backup").ConfigureAwait(false);
                document = document with { InventoryBackupSha256 = hash };
            }
            return document with { Provenance = retainedProofs };
        }, cancellationToken));
    }

    private async Task<PluginProfileSnapshot> LogCarryOversAfter(
        List<(string PluginId, string From, string To, string Path, string Carried, string? PinnedVersion)> carryOvers, Task<PluginProfileSnapshot> write)
    {
        PluginProfileSnapshot result = await write.ConfigureAwait(false);
        if (Logger is { } logger)
            foreach ((string pluginId, string from, string to, string candidatePath, string carried, string? pinnedVersion) in carryOvers)
                if (pinnedVersion is not null)
                    logger.Information("Plugin {PluginId}: automatic pinned in-place bundled update {FromExecution} -> {ToExecution} kept the pin on release {PluginVersion}, now on the new build (the previous build stays the last good build for rollback), and carried over {Carried} without a repair review, because it is the same manifest {CandidatePath} in this app's own plugins folder with verified current delivery proof, the same plugin version and a declaration identical apart from the operational post order.",
                        pluginId, from, to, pinnedVersion, carried, candidatePath);
                else logger.Information("Plugin {PluginId}: automatic in-place bundled update {FromExecution} -> {ToExecution} carried over {Carried} without a repair review, because it is the same manifest {CandidatePath} in this app's own plugins folder with verified current delivery proof and its declaration adds no host, route, capability, filter, data access or source.",
                    pluginId, from, to, carried, candidatePath);
        return result;
    }

    private static bool SameExceptRevision(PluginActivationSnapshot old, PluginActivationSnapshot next) =>
        SdkJson.Serialize(old).AsSpan().SequenceEqual(SdkJson.Serialize(next with { LifecycleRevision = old.LifecycleRevision }));

    private async Task<PluginProfileSnapshot> MutateStartupDocumentAsync(long expectedRevision,
        Func<BundledProfileDocument, byte[]?, Task<BundledProfileDocument>> update,
        CancellationToken cancellationToken)
    {
        // Same lock order as explicit reselection: live source permissions, then
        // profile writer lease. Never inherit a permission added during async IO.
        if (repairPermissionGate is not null) await repairPermissionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await MutateDocumentAsync(expectedRevision, update, cancellationToken, skipWriteWhenUnchanged: true).ConfigureAwait(false);
        }
        finally { repairPermissionGate?.Release(); }
    }

    public async Task<BundledCandidateRepairPreview> PreviewBundledRepairsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory)) return new(0, []);
        await using FileStream lease = await AcquireLockAsync(cancellationToken, FileAccess.Read).ConfigureAwait(false);
        BundledProfileDocument document = await ReadDocumentCoreAsync(cancellationToken).ConfigureAwait(false);
        BundledCandidateRepairPreview preview = BundledCandidateMigration.Preview(WithCurrentRepairRestrictions(document));
        // A replaced bundled identity has nothing to repair: its successor serves its sources.
        IReadOnlySet<string> superseded = Configuration.SupersededBundledPlugins.InProfile(document.Profile, SupersededBundledPlugins);
        return superseded.Count == 0 ? preview : preview with { Rows = preview.Rows.Where(row => !superseded.Contains(row.PluginId)).ToArray() };
    }

    public async Task<PluginProfileSnapshot> ConfirmBundledRepairAsync(BundledCandidateRepair repair, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repair);
        const string blocked = "Bundled repair is blocked or the preview changed. Review it again.";
        // A live authority without its writer gate can change even after the last rights check.
        if (repairRestrictedSources is not null && repairPermissionGate is null)
            throw new InvalidOperationException(blocked);
        if (repairPermissionGate is not null) await repairPermissionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await MutateDocumentAsync(expectedRevision, async document =>
            {
                document = WithCurrentRepairRestrictions(document);
                BundledCandidateRepair? current = BundledCandidateMigration.Preview(document).Rows
                    .SingleOrDefault(row => row.PluginId == repair.PluginId && row.OldCandidateId == repair.OldCandidateId);
                if (current is null || current != repair || !current.CanConfirm)
                    throw new InvalidOperationException(blocked);
                PluginActivationSnapshot plugin = Find(document.Profile, current.PluginId);
                PluginCandidateSnapshot candidate = AvailableCandidate(plugin, current.NewCandidateId!);
                DeliveredCandidateProvenance proof = document.Provenance.Single(p => p.SlotId == current.SlotId &&
                    BundledCandidateMigration.Matches(p, candidate));
                // Revalidate both delivered bytes and immutable cache before committing the exact reviewed build.
                await PluginInstallationInventory.VerifyRepairTargetAsync(proof, candidate.Artifact!, candidate.Description!, cancellationToken).ConfigureAwait(false);
                document = WithCurrentRepairRestrictions(document);
                if (BundledCandidateMigration.HasInheritedRights(document, plugin, candidate, current.BuildChanged))
                    throw new InvalidOperationException("Bundled replacement would inherit permissions; repair is blocked.");
                PreReplacementBasis previous = BundledCandidateMigration.TrustedPreReplacementBasis(document, plugin);
                PluginReleaseSnapshot basis = previous.Release ?? throw new InvalidOperationException("No trusted pre-replacement configuration is retained.");
                PluginReleaseSnapshot pending = new(candidate.CandidateId, candidate.Artifact!, candidate.Description!, basis.Configuration);
                BundledRepairBinding binding = new(plugin.PluginId, plugin.SelectedCandidateId!, basis.ExecutionRevision,
                    candidate.CandidateId, candidate.Artifact!.ExecutionRevision, proof.SlotId)
                    { OriginalRelease = Clone(basis) };
                // Keep the user's original selection as the anchor. Only this explicit, versioned binding
                // selects a different execution at next startup. No owner/grant/pin/config rewrite.
                return document with
                {
                    Profile = Replace(document.Profile, plugin with { Pending = pending, AutomaticSdkTransition = null,
                        Problem = PluginActivationProblems.RepairConfirmed }),
                    Bindings = document.Bindings.Where(b => b.PluginId != plugin.PluginId).Append(binding).ToArray()
                };
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { repairPermissionGate?.Release(); }
    }

    private BundledProfileDocument WithCurrentRepairRestrictions(BundledProfileDocument document) => repairRestrictedSources is null
        ? document : document with { RestrictedSourceIds = document.RestrictedSourceIds.Concat(repairRestrictedSources())
            .Distinct(StringComparer.Ordinal).ToArray() };

    private bool IsProfileLocal(PluginCandidateSnapshot candidate)
    {
        if (candidate.CandidatePath is not { } path || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            string local = Path.Combine(Path.GetDirectoryName(directory)!, "plugins");
            return string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), local,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private void RequireOrdinaryCandidateSelection(BundledProfileDocument document,
        PluginActivationSnapshot plugin, PluginCandidateSnapshot candidate)
    {
        PreReplacementBasis basis = BundledCandidateMigration.TrustedPreReplacementBasis(document, plugin);
        bool selectedDelivered = document.Provenance.Any(p => p.CandidateId == plugin.SelectedCandidateId);
        if (basis.Provenance is null && !selectedDelivered && !document.Bindings.Any(b => b.PluginId == plugin.PluginId) &&
            !document.Provenance.Any(p => p.CandidateId == candidate.CandidateId)) return;
        if (BundledCandidateMigration.IdenticalEstablishedLocalAlias(document, plugin, candidate, IsProfileLocal(candidate)) is not null) return;
        if (!basis.HasHistory) return;
        if (basis.Missing || basis.CandidateId != candidate.CandidateId || basis.ExecutionRevision != candidate.Artifact!.ExecutionRevision)
            throw new InvalidOperationException("Use bundled repair preview and confirmation; ordinary candidate selection cannot bypass provenance or grants.");
    }

    /// <summary>
    /// Records the optional, explicit review of the exact build that was already
    /// accepted through the one-time SDK bridge. This is deliberately not a repair,
    /// activation or grant operation: cancelling the UI leaves the automatically
    /// compatible active plugin untouched.
    /// </summary>
    public Task<PluginProfileSnapshot> ExplicitlyApproveSdkTransitionAsync(string pluginId,
        string executionRevision, long expectedRevision, CancellationToken cancellationToken = default) =>
        MutateAsync(expectedRevision, state =>
        {
            RequireIdentity(pluginId);
            RequireIdentity(executionRevision);
            PluginActivationSnapshot plugin = Find(state, pluginId);
            PluginSdkTransitionSnapshot transition = plugin.AutomaticSdkTransition
                ?? throw new InvalidOperationException("No automatic SDK transition is awaiting explicit review.");
            if (transition.ExplicitlyApproved || transition.ExecutionRevision != executionRevision ||
                !BundledCandidateMigration.IsSupportedSdkUpgrade(transition.FromSdkVersion, transition.ToSdkVersion) ||
                plugin.Active is not { } active || active.ExecutionRevision != executionRevision ||
                active.Description.SdkVersion != transition.ToSdkVersion)
                throw new InvalidOperationException("The automatic SDK transition changed or is no longer active. Review it again.");
            return Replace(state, plugin with
            {
                AutomaticSdkTransition = transition with { ExplicitlyApproved = true }
            });
        }, cancellationToken);

    public Task<PluginProfileSnapshot> SelectCandidateAsync(string pluginId, string candidateId, long expectedRevision,
        CancellationToken cancellationToken = default) => MutateDocumentAsync(expectedRevision, async document =>
    {
        PluginProfileSnapshot state = document.Profile;
        PluginActivationSnapshot plugin = Find(state, pluginId);
        PluginCandidateSnapshot candidate = AvailableCandidate(plugin, candidateId);
        RequireOrdinaryCandidateSelection(document, plugin, candidate);
        await RequireAllowedArtifactAsync(candidate.Artifact!, pluginId, candidate.CandidatePath, cancellationToken).ConfigureAwait(false);
        PluginReleaseSnapshot? sameCodeAlias = BundledCandidateMigration.IdenticalEstablishedLocalAlias(document, plugin, candidate, IsProfileLocal(candidate));
        PluginReleaseSnapshot? savedDraft = MatchingBuildDraft(plugin.InstalledBuildDraft, candidate);
        ConfigurationMigrationResult migration = PluginSettingsMigration.Migrate(savedDraft ?? MatchingBasis(plugin, candidateId) ?? sameCodeAlias, candidate.Description!);
        // Selecting a candidate with incompatible settings records the choice, retaining the old values for explicit correction.
        PluginReleaseSnapshot? pending = migration.Configuration is null ? null : new(candidateId, candidate.Artifact!, candidate.Description!, migration.Configuration);
        Dictionary<string, string> selectedSources = new(state.SelectedSourceOwners, StringComparer.Ordinal);
        foreach (SourceDescription source in candidate.Description!.Sources) selectedSources[source.SourceId] = pluginId;
        PluginProfileSnapshot next = Replace(state, plugin with { SelectedCandidateId = candidateId, Pinned = null, Pending = pending,
            ExplicitlySelectedBuild = candidate, InstalledBuildDraft = savedDraft is null ? plugin.InstalledBuildDraft : null,
            AutomaticSdkTransition = null,
            Problem = migration.Configuration is null ? "Selected candidate needs settings correction: " + string.Join("; ", migration.Issues.Select(issue => issue.Message)) : null })
            with { SelectedSourceOwners = selectedSources };
        return document with { Profile = next, Bindings = document.Bindings.Where(b => b.PluginId != pluginId).ToArray() };
    }, cancellationToken);

    public Task<PluginProfileSnapshot> SaveConfigurationAsync(string pluginId, string candidateId, PluginConfiguration configuration,
        long expectedRevision, CancellationToken cancellationToken = default)
    {
        configuration = Clone(configuration);
        return MutateDocumentAsync(expectedRevision, async document =>
        {
            PluginProfileSnapshot state = document.Profile;
            PluginActivationSnapshot plugin = Find(state, pluginId);
            PluginReleaseSnapshot? pinned = plugin.Pinned?.CandidateId == candidateId ? plugin.Pinned : null;
            PluginCandidateSnapshot? candidate = pinned is null ? AvailableCandidate(plugin, candidateId) : null;
            if (candidate is not null) RequireOrdinaryCandidateSelection(document, plugin, candidate);
            PluginDescription description = pinned?.Description ?? candidate!.Description!;
            PluginArtifact artifact = pinned?.Artifact ?? candidate!.Artifact!;
            string? path = candidate?.CandidatePath ?? plugin.Candidates.FirstOrDefault(item => item.CandidateId == candidateId)?.CandidatePath;
            await RequireAllowedArtifactAsync(artifact, pluginId, path, cancellationToken).ConfigureAwait(false);
            ThrowValidation(SdkValidation.ValidateConfiguration(description, configuration));
            Dictionary<string, SettingsSnapshot> sources = description.Sources.ToDictionary(source => source.SourceId,
                source => PluginSettingsMigration.WithDefaults(source.Settings, configuration.SourceSettings[source.SourceId]), StringComparer.Ordinal);
            PluginConfiguration saved = new(Guid.NewGuid().ToString("N"),
                PluginSettingsMigration.WithDefaults(description.Settings, configuration.PluginSettings), sources);
            PluginReleaseSnapshot pending = new(candidateId, artifact, description, saved);
            if (candidate is not null && !HasExplicitBuildSelection(plugin, candidate))
            {
                PreReplacementBasis previous = BundledCandidateMigration.TrustedPreReplacementBasis(document, plugin);
                PluginArtifact? retained = RetainedInstalledArtifact(plugin, candidate, previous);
                bool buildChanged = previous.HasHistory && (previous.Missing || previous.ExecutionRevision != pending.ExecutionRevision);
                if (InstalledBuildChanged(candidate, retained, buildChanged))
                {
                    bool samePending = MatchingBuildDraft(plugin.Pending, candidate) is not null;
                    return document with { Profile = Replace(state, plugin with
                    {
                        InstalledBuildDraft = pending,
                        Pending = samePending ? null : plugin.Pending
                    }) };
                }
            }
            bool bound = document.Bindings.Any(b => b.PluginId == pluginId && b.SelectedCandidateId == plugin.SelectedCandidateId &&
                b.TargetCandidateId == candidateId && b.TargetExecutionRevision == pending.ExecutionRevision);
            return document with { Profile = Replace(state, plugin with
                { SelectedCandidateId = bound ? plugin.SelectedCandidateId : candidateId, Pending = pending,
                    AutomaticSdkTransition = null, Problem = null }) };
        }, cancellationToken);
    }

    public Task<PluginProfileSnapshot> SelectRollbackAsync(string pluginId, long expectedRevision,
        CancellationToken cancellationToken = default) => MutateDocumentAsync(expectedRevision, async document =>
    {
        PluginProfileSnapshot state = document.Profile;
        PluginActivationSnapshot plugin = Find(state, pluginId);
        PluginReleaseSnapshot release = plugin.LastGood ?? throw new InvalidOperationException("No retained good release is available for rollback.");
        string? path = plugin.Candidates.FirstOrDefault(candidate => candidate.CandidateId == release.CandidateId)?.CandidatePath;
        await RequireAllowedArtifactAsync(release.Artifact, pluginId, path, cancellationToken).ConfigureAwait(false);
        Dictionary<string, string> selectedSources = new(state.SelectedSourceOwners, StringComparer.Ordinal);
        foreach (SourceDescription source in release.Description.Sources) selectedSources[source.SourceId] = pluginId;
        return document with { Profile = Replace(state, plugin with { SelectedCandidateId = release.CandidateId, Pending = release, Pinned = release,
            ExplicitlySelectedBuild = null, AutomaticSdkTransition = null, Problem = null })
            with { SelectedSourceOwners = selectedSources } };
    }, cancellationToken);

    private async Task RequireAllowedArtifactAsync(PluginArtifact artifact, string pluginId, string? path, CancellationToken token)
    {
        if (CheckArtifactAsync is { } checkArtifact && await checkArtifact(artifact, pluginId, path, token).ConfigureAwait(false) is { } problem)
            throw new InvalidOperationException(problem);
    }

    public Task<PluginProfileSnapshot> SetEnabledAsync(string pluginId, bool enabled, long expectedRevision,
        CancellationToken cancellationToken = default) =>
        SetEnabledCoreAsync(pluginId, enabled, expectedRevision, cancellationToken);

    // The desktop family site switch is prepared under the same revision check as the master switch.
    internal Task<PluginProfileSnapshot> SetEnabledWithPreparationAsync(string pluginId, bool enabled, long expectedRevision,
        Func<Action> prepareCommit, CancellationToken cancellationToken) =>
        SetEnabledCoreAsync(pluginId, enabled, expectedRevision, cancellationToken, prepareCommit);

    private async Task<PluginProfileSnapshot> SetEnabledCoreAsync(string pluginId, bool enabled, long expectedRevision,
        CancellationToken cancellationToken, Func<Action>? prepareCommit = null)
    {
        PluginLifecycleChange? change = null;
        PluginProfileSnapshot result = await MutateDocumentAsync(expectedRevision, document =>
        {
            PluginActivationSnapshot plugin = Find(document.Profile, pluginId);
            if (plugin.Enabled == enabled) return Task.FromResult(document);
            PluginActivationSnapshot updated = plugin with { Enabled = enabled, LifecycleRevision = checked(plugin.LifecycleRevision + 1) };
            change = new(pluginId, enabled, updated.LifecycleRevision);
            return Task.FromResult(document with { Profile = Replace(document.Profile, updated) });
        }, cancellationToken, prepareCommit: prepareCommit).ConfigureAwait(false);
        if (change is not null) LifecycleChanged?.Invoke(change);
        return result;
    }

    public async Task<PluginProfileSnapshot> SetGrantAsync(string pluginId, string filterKey, PluginGrantScope scope,
        FilterDataAccess access, long expectedRevision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        RequireIdentity(scope.SourceId);
        if (scope.BoardId is not null) RequireIdentity(scope.BoardId);
        if (scope.RuleId is not null) RequireIdentity(scope.RuleId);
        const FilterDataAccess allowed = FilterDataAccess.CandidateMetadata | FilterDataAccess.OriginalImage;
        if ((access & ~allowed) != 0) throw new ArgumentOutOfRangeException(nameof(access));
        PluginGrantSnapshot? changed = null;
        PluginProfileSnapshot result = await MutateAsync(expectedRevision, state =>
        {
            PluginActivationSnapshot plugin = Find(state, pluginId);
            if (access != FilterDataAccess.None && !KnownDescriptions(plugin).Any(description => description.Filters.Any(filter => filter.Key == filterKey)))
                throw new ArgumentException("The filter capability is not declared by this plugin.");
            PluginGrantSnapshot? previous = state.Grants.FirstOrDefault(grant => grant.PluginId == pluginId && grant.FilterKey == filterKey && grant.Scope == scope);
            changed = new(pluginId, filterKey, scope, access, checked((previous?.Revision ?? 0) + 1));
            List<PluginGrantSnapshot> grants = state.Grants.Where(grant => grant != previous).ToList();
            grants.Add(changed);
            return state with { Grants = grants };
        }, cancellationToken).ConfigureAwait(false);
        GrantChanged?.Invoke(new(changed!));
        return result;
    }

    public Task<PluginProfileSnapshot> ReportActivationFailureAsync(string pluginId, string executionRevision, string problem,
        long expectedRevision, CancellationToken cancellationToken = default) => MutateAsync(expectedRevision, state =>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(problem);
        PluginActivationSnapshot plugin = Find(state, pluginId);
        if (plugin.Active?.ExecutionRevision != executionRevision) throw new InvalidOperationException("Failure belongs to a stale activation.");
        return Replace(state, plugin with { Active = null, AutomaticSdkTransition = null, Problem = problem,
            LifecycleRevision = checked(plugin.LifecycleRevision + 1) });
    }, cancellationToken);

    private Task<PluginProfileSnapshot> MutateAsync(long expectedRevision, Func<PluginProfileSnapshot, PluginProfileSnapshot> update,
        CancellationToken cancellationToken) => MutateDocumentAsync(expectedRevision,
            document => Task.FromResult(document with { Profile = update(document.Profile) }), cancellationToken);

    private Task<PluginProfileSnapshot> MutateDocumentAsync(long expectedRevision,
        Func<BundledProfileDocument, Task<BundledProfileDocument>> update, CancellationToken cancellationToken,
        bool preserveReselectionBackup = false, bool skipWriteWhenUnchanged = false,
        Func<byte[], CancellationToken, Task>? preserveOriginal = null,
        Func<Action>? prepareCommit = null) => MutateDocumentAsync(expectedRevision, (document, _) => update(document),
            cancellationToken, preserveReselectionBackup, skipWriteWhenUnchanged, preserveOriginal, prepareCommit);

    private async Task<PluginProfileSnapshot> MutateDocumentAsync(long expectedRevision,
        Func<BundledProfileDocument, byte[]?, Task<BundledProfileDocument>> update, CancellationToken cancellationToken,
        bool preserveReselectionBackup = false, bool skipWriteWhenUnchanged = false,
        Func<byte[], CancellationToken, Task>? preserveOriginal = null, Func<Action>? prepareCommit = null)
    {
        // Opt-in startup evidence: boundary markers only (inert without an active diagnostic run).
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("plugin.profile.write", "begin");
        Directory.CreateDirectory(directory);
        await using FileStream lease = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("plugin.profile.write", "locked");
        byte[]? original = null;
        int originalVersion = FormatVersion;
        BundledProfileDocument document = await ReadDocumentCoreAsync(cancellationToken,
            (bytes, version) => { original = bytes; originalVersion = version; }).ConfigureAwait(false);
        PluginProfileSnapshot state = document.Profile;
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("plugin.profile.write", "read");
        if (state.Revision != expectedRevision) throw new PluginProfileConflictException(expectedRevision, state.Revision);
        BundledProfileDocument updated = await update(document, original).ConfigureAwait(false);
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("plugin.profile.write", "decided");
        // A startup observation that changes nothing must not advance the profile revision or
        // rewrite the file; an existing profile stays byte-identical across clean starts.
        // A v1 document is never skipped: every startup still carries it through the writer
        // (pre-v2 backup policy and migration), exactly as before.
        if (skipWriteWhenUnchanged && original is not null && originalVersion != FormatVersion && !preserveReselectionBackup &&
            SdkJson.Serialize(document).AsSpan().SequenceEqual(SdkJson.Serialize(updated))) return WithRepairTargets(Clone(state), document.Bindings);
        if (preserveReselectionBackup && original is not null)
            updated = updated with { ReselectionBackupSha256 = document.ReselectionBackupSha256
                ?? Convert.ToHexStringLower(SHA256.HashData(original)) };
        PluginProfileSnapshot next = updated.Profile with { Revision = checked(state.Revision + 1) };
        updated = updated with { Profile = next };
        ValidateState(next);
        BundledCandidateMigration.Validate(updated);
        bool deliveredFormat = originalVersion == DeliveredFormatVersion || updated.Provenance.Count != 0 || updated.Bindings.Count != 0 || updated.RestrictedSourceIds.Count != 0;
        byte[] payload = deliveredFormat ? JsonSerializer.SerializeToUtf8Bytes(updated, PayloadJsonOptions)
            : JsonSerializer.SerializeToUtf8Bytes(next, PayloadJsonOptions);
        if (payload.Length > SdkLimits.MaximumMetadataBytes * 2) throw new IOException("Plugin profile payload exceeds its bounded store size.");
        Envelope envelope = new(deliveredFormat ? DeliveredFormatVersion : FormatVersion, Convert.ToHexString(SHA256.HashData(payload)), payload);
        byte[] bytes = SdkJson.Serialize(envelope);
        if (bytes.Length > MaximumStoreBytes) throw new IOException("Plugin profile state exceeds its bounded store size.");
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("plugin.profile.write", "serialized", value: bytes.Length);
        // Preserve the first observed v1 envelope before even a v1 startup observation
        // can replace it. Later mutations verify, but never refresh, that original.
        // A conflicting/oversized/unreadable backup aborts rather than replacing evidence.
        if (originalVersion == FormatVersion && original is not null)
            await PreservePreV2Async(original, cancellationToken).ConfigureAwait(false);
        if (preserveReselectionBackup && original is not null)
            await PreserveReselectionBackupAsync(original, updated.ReselectionBackupSha256!, cancellationToken).ConfigureAwait(false);
        // A caller-owned immutable copy of the exact replaced envelope (for example before a retirement); it aborts the write on failure.
        if (preserveOriginal is not null && original is not null)
            await preserveOriginal(original, cancellationToken).ConfigureAwait(false);
        string temporary = Path.Combine(directory, ".state-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool preserveTemporary = false;
        Action? undoPreparation = null;
        try
        {
            await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("plugin.profile.write", "flushed");
            cancellationToken.ThrowIfCancellationRequested();
            undoPreparation = prepareCommit?.Invoke();
            // Windows MoveFileEx can deny overwrite while a share-delete reader holds
            // the old revision open. ReplaceFile supports that reader and keeps its
            // complete snapshot alive while publishing the new revision atomically.
            // The stable writer lease prevents competing initial creates/replacements.
            if (File.Exists(path))
            {
                try
                {
                    if (!OperatingSystem.IsWindows() || !WindowsProfileCopyAccess.TryReplaceWithEquivalentAcl(temporary, path,
                        backupPath: null, inheritedFromProfile: Path.GetDirectoryName(directory)))
                        File.Replace(temporary, path, destinationBackupFileName: null);
                }
                catch (IOException exception) when (OperatingSystem.IsWindows()
                    && (exception.HResult == unchecked((int)0x80070498)
                        || exception.HResult == unchecked((int)0x80070499)))
                {
                    // ReplaceFile errors 1176/1177 can already have moved the old
                    // destination. Retain the complete new file for recovery and
                    // report the original error; never fall back to another write.
                    preserveTemporary = true;
                    throw;
                }
            }
            else File.Move(temporary, path);
        }
        catch (Exception writeError) when (undoPreparation != null)
        {
            try { undoPreparation(); }
            catch (Exception rollbackError)
            {
                throw new IOException(rollbackError.Message, new AggregateException(writeError, rollbackError));
            }
            throw;
        }
        finally { if (!preserveTemporary && File.Exists(temporary)) File.Delete(temporary); }
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("plugin.profile.write", "replaced");
        return WithRepairTargets(Clone(next), updated.Bindings);
    }

    private static async Task<byte[]> ReadBoundedStateBytesAsync(string file, CancellationToken token, int limit = MaximumStoreBytes)
    {
        await using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > limit) throw new IOException("Plugin state backup size limit exceeded.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        try { await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false); }
        finally { RegularProfileFile.CountLocalDiskRead(stream.Position); }
        return bytes;
    }

    private async Task PreservePreV2Async(byte[] original, CancellationToken token)
    {
        if (File.Exists(PreV2BackupPath) && File.Exists(PreV2BackupSha256Path))
        {
            RejectLinkedBackup(PreV2BackupPath);
            RejectLinkedBackup(PreV2BackupSha256Path);
            byte[] saved = await ReadBoundedStateBytesAsync(PreV2BackupPath, token).ConfigureAwait(false);
            // Existing evidence may precede the current v1 revision. Accept only an intact
            // v1 envelope and its exact digest, never v2 bytes mislabeled as pre-v2.
            try
            {
                Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved, SdkJson.CreateOptions())
                    ?? throw new JsonException("Null backup envelope.");
                if (envelope.Version != FormatVersion || envelope.Payload is null ||
                    envelope.Sha256 != Convert.ToHexString(SHA256.HashData(envelope.Payload)))
                    throw new JsonException("Invalid pre-v2 backup envelope.");
                ValidateState(ReadPayload<PluginProfileSnapshot>(envelope.Payload));
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException or OverflowException or NullReferenceException)
            { throw new IOException("Pre-v2 backup is invalid; state was not published.", exception); }
            byte[] savedDigest = await ReadBoundedStateBytesAsync(PreV2BackupSha256Path, token, 65).ConfigureAwait(false);
            byte[] expectedDigest = System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(saved)) + "\n");
            if (!savedDigest.AsSpan().SequenceEqual(expectedDigest))
                throw new IOException("Pre-v2 backup digest differs; state was not published.");
            return;
        }
        await PreserveExactFileAsync(PreV2BackupPath, original, MaximumStoreBytes, token).ConfigureAwait(false);
        byte[] digest = System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(original)) + "\n");
        await PreserveExactFileAsync(PreV2BackupSha256Path, digest, 65, token).ConfigureAwait(false);
    }

    private static void RejectLinkedBackup(string file)
    {
        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Pre-v2 backup must be a regular file, not a symbolic link or reparse point.");
    }

    private async Task PreserveExactFileAsync(string destination, byte[] original, int limit, CancellationToken token,
        string label = "Pre-v2 backup")
    {
        string temporary = Path.Combine(directory, ".pre-v2-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (!File.Exists(destination))
            {
                await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 8192, FileOptions.WriteThrough))
                {
                    await stream.WriteAsync(original, token).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                }
                token.ThrowIfCancellationRequested();
                File.Move(temporary, destination, overwrite: false);
            }
            RejectLinkedBackup(destination);
            byte[] saved = await ReadBoundedStateBytesAsync(destination, token, limit).ConfigureAwait(false);
            if (!saved.AsSpan().SequenceEqual(original) ||
                !SHA256.HashData(saved).AsSpan().SequenceEqual(SHA256.HashData(original)))
                throw new IOException(label + " differs from the original state. Preserve both files; the change was not published.");
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private async Task<PluginProfileSnapshot> ReadCoreAsync(CancellationToken cancellationToken)
    {
        var document = await ReadDocumentCoreAsync(cancellationToken).ConfigureAwait(false);
        return WithRepairTargets(document.Profile, document.Bindings);
    }

    private static PluginProfileSnapshot WithRepairTargets(PluginProfileSnapshot profile, IReadOnlyList<BundledRepairBinding> bindings)
    {
        if (bindings.Count == 0) return profile;
        var targets = bindings.ToDictionary(binding => (binding.PluginId, binding.SelectedCandidateId), binding => binding.TargetCandidateId);
        return profile with { Plugins = profile.Plugins.Select(plugin => plugin.SelectedCandidateId is { } anchor &&
            targets.TryGetValue((plugin.PluginId, anchor), out string? target)
            ? plugin with { RepairTargetCandidateId = target } : plugin).ToArray() };
    }

    private async Task<BundledProfileDocument> ReadDocumentCoreAsync(CancellationToken cancellationToken,
        Action<byte[], int>? validatedEnvelope = null)
    {
        try
        {
            byte[] bytes;
            try
            {
                await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > MaximumStoreBytes) throw new JsonException("Store size limit exceeded.");
                bytes = new byte[checked((int)stream.Length)];
                try { await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false); }
                finally { RegularProfileFile.CountLocalDiskRead(stream.Position); }
            }
            catch (FileNotFoundException) { return new(Empty(), [], [], []); }
            catch (DirectoryNotFoundException) { return new(Empty(), [], [], []); }
            Envelope envelope = JsonSerializer.Deserialize<Envelope>(bytes, SdkJson.CreateOptions()) ?? throw new JsonException("Null envelope.");
            if (envelope.Version is not (FormatVersion or DeliveredFormatVersion) || envelope.Payload is null ||
                !string.Equals(envelope.Sha256, Convert.ToHexString(SHA256.HashData(envelope.Payload)), StringComparison.Ordinal))
                throw new JsonException("Store version or integrity check failed.");
            BundledProfileDocument document = envelope.Version == FormatVersion
                ? new(ReadPayload<PluginProfileSnapshot>(envelope.Payload), [], [], [])
                : ReadPayload<BundledProfileDocument>(envelope.Payload);
            ValidateState(document.Profile);
            BundledCandidateMigration.Validate(document);
            validatedEnvelope?.Invoke(bytes, envelope.Version);
            return MarketplacePackageIdForCandidatePath is { } packageIdForPath
                ? document with { Profile = document.Profile with
                    { Plugins = document.Profile.Plugins.Select(plugin => BindMarketplaceArtifacts(plugin, packageIdForPath)).ToArray() } }
                : document;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException or OverflowException or NullReferenceException or EndOfStreamException)
        { throw new PluginProfileCorruptException(path, exception); }
    }

    private static PluginActivationSnapshot BindMarketplaceArtifacts(PluginActivationSnapshot plugin, Func<string?, string?> packageIdForPath)
    {
        // The candidate path records the origin even when the package or its receipt is missing.
        Dictionary<string, string> packages = new(StringComparer.Ordinal);
        foreach (PluginCandidateSnapshot candidate in plugin.Candidates)
            if (packageIdForPath(candidate.CandidatePath) is { } packageId) packages.Add(candidate.CandidateId, packageId);
        if (packages.Count == 0) return plugin;

        PluginArtifact? Bind(PluginArtifact? artifact, string? candidateId) =>
            artifact is { MarketplacePackageId: null } && candidateId is not null && packages.TryGetValue(candidateId, out string? id)
                ? artifact with { MarketplacePackageId = id } : artifact;
        PluginReleaseSnapshot? Release(PluginReleaseSnapshot? release) => release is null ? null
            : release with { Artifact = Bind(release.Artifact, release.CandidateId)! };
        PluginCandidateSnapshot Candidate(PluginCandidateSnapshot candidate) =>
            candidate with { Artifact = Bind(candidate.Artifact, candidate.CandidateId) };

        return plugin with
        {
            Active = Release(plugin.Active), Pending = Release(plugin.Pending), LastGood = Release(plugin.LastGood),
            Pinned = Release(plugin.Pinned), InstalledBuildDraft = Release(plugin.InstalledBuildDraft),
            Candidates = plugin.Candidates.Select(Candidate).ToArray(),
            ExplicitlySelectedBuild = plugin.ExplicitlySelectedBuild is { } selected ? Candidate(selected) : null,
            UnconfiguredInstalledBuild = Bind(plugin.UnconfiguredInstalledBuild, plugin.SelectedCandidateId)
        };
    }

    private async Task<FileStream> AcquireLockAsync(CancellationToken cancellationToken, FileAccess access = FileAccess.ReadWrite)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new(lockPath, FileMode.OpenOrCreate, access, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < deadline) { await Task.Delay(20, cancellationToken).ConfigureAwait(false); }
        }
    }

    private static PluginProfileSnapshot Empty() => new(0, Array.Empty<PluginActivationSnapshot>(), Array.Empty<PluginGrantSnapshot>());
    private static T Clone<T>(T value) => SdkJson.Deserialize<T>(SdkJson.Serialize(value));
    private static PluginActivationSnapshot Find(PluginProfileSnapshot state, string pluginId) => state.Plugins.SingleOrDefault(plugin => plugin.PluginId == pluginId)
        ?? throw new KeyNotFoundException("Unknown plugin: " + pluginId);
    private PluginActivationSnapshot FindOrCreate(PluginProfileSnapshot state, string pluginId) => state.Plugins.SingleOrDefault(plugin => plugin.PluginId == pluginId)
        ?? new(pluginId, initiallyEnabled(pluginId), 0, null, null, null, null, null, Array.Empty<PluginCandidateSnapshot>(), null);
    private static PluginProfileSnapshot Replace(PluginProfileSnapshot state, PluginActivationSnapshot plugin) => state with
    { Plugins = state.Plugins.Where(item => item.PluginId != plugin.PluginId).Append(plugin).ToArray() };
    private static PluginCandidateSnapshot ToSnapshot(PluginCandidateObservation candidate) => new(candidate.CandidateId, candidate.PluginId,
        candidate.Artifact, candidate.Description, true, candidate.Problem, candidate.CandidatePath);
    private PluginProfileSnapshot ReleaseProvisionalOwners(PluginProfileSnapshot state, IReadOnlyList<PluginCandidateObservation> observations)
    {
        List<PluginActivationSnapshot> plugins = new();
        Dictionary<string, PluginActivationSnapshot> discovered = new(StringComparer.Ordinal);
        foreach (PluginActivationSnapshot plugin in state.Plugins)
        {
            bool provisional = plugin.Active is null && plugin.Pending is null && plugin.LastGood is null && plugin.Pinned is null
                && plugin.Candidates.All(candidate => candidate.Description is null)
                && !state.Grants.Any(grant => grant.PluginId == plugin.PluginId)
                && !state.SelectedSourceOwners.Values.Contains(plugin.PluginId);
            if (!provisional) { plugins.Add(plugin); continue; }
            foreach (PluginCandidateObservation observation in observations.Where(observation => observation.Description is not null
                && observation.PluginId != plugin.PluginId && plugin.Candidates.Any(candidate => candidate.CandidateId == observation.CandidateId)))
                if (!state.Plugins.Any(existing => existing.PluginId == observation.PluginId) && !discovered.ContainsKey(observation.PluginId))
                {
                    // A loader placeholder's enabled state is not consent for the newly described identity.
                    // Retain an explicit disable while applying that identity's first-recording default.
                    PluginActivationSnapshot resolved = FindOrCreate(state, observation.PluginId);
                    discovered.Add(observation.PluginId, resolved with
                    { Enabled = plugin.Enabled && resolved.Enabled, LifecycleRevision = plugin.LifecycleRevision });
                }
            PluginCandidateSnapshot[] retained = plugin.Candidates.Where(candidate => !observations.Any(observation =>
                observation.CandidateId == candidate.CandidateId && observation.PluginId != plugin.PluginId && observation.Description is not null)).ToArray();
            if (retained.Length != 0) plugins.Add(plugin with { Candidates = retained });
        }
        plugins.AddRange(discovered.Values);
        return state with { Plugins = plugins };
    }
    private static bool SameBuild(PluginReleaseSnapshot a, PluginReleaseSnapshot b) => a.CandidateId == b.CandidateId && a.ExecutionRevision == b.ExecutionRevision;
    private static PluginArtifact? RetainedInstalledArtifact(PluginActivationSnapshot plugin, PluginCandidateSnapshot candidate,
        PreReplacementBasis previous) => plugin.UnconfiguredInstalledBuild ?? previous.Release?.Artifact ??
            plugin.Candidates.FirstOrDefault(item => item.CandidateId == candidate.CandidateId)?.Artifact;

    private static bool InstalledBuildChanged(PluginCandidateSnapshot candidate, PluginArtifact? retained, bool buildChanged) =>
        retained is not null && retained.AssemblySha256 != candidate.Artifact!.AssemblySha256 ||
        candidate.CandidatePath?.EndsWith(".plugin.json", StringComparison.OrdinalIgnoreCase) == true &&
            (buildChanged || retained is not null && retained.ExecutionRevision != candidate.Artifact!.ExecutionRevision);

    private static bool HasExplicitBuildSelection(PluginActivationSnapshot plugin, PluginCandidateSnapshot candidate) =>
        plugin.SelectedCandidateId == candidate.CandidateId && plugin.ExplicitlySelectedBuild is
            { Artifact: { } artifact, Description: { } description } selected && selected.CandidateId == candidate.CandidateId &&
            BundledCandidateMigration.SameExecutableAndDescription(artifact, description, candidate);

    internal static PluginReleaseSnapshot? MatchingBuildDraft(PluginReleaseSnapshot? draft, PluginCandidateSnapshot? candidate) =>
        draft is not null && candidate is not null && draft.CandidateId == candidate.CandidateId &&
            BundledCandidateMigration.SameExecutableAndDescription(draft, candidate) ? draft : null;

    private static PluginReleaseSnapshot? MatchingBasis(PluginActivationSnapshot plugin, string candidateId) =>
        new[] { plugin.Pending, plugin.Active, plugin.LastGood }.FirstOrDefault(release => release?.CandidateId == candidateId);
    private static PluginCandidateSnapshot AvailableCandidate(PluginActivationSnapshot plugin, string candidateId) => plugin.Candidates.SingleOrDefault(candidate =>
        candidate.CandidateId == candidateId && candidate.IsPresent && candidate.Problem is null && candidate.Artifact is not null && candidate.Description is not null)
        ?? throw new InvalidOperationException("Selected candidate has no validated build and description.");
    private static IEnumerable<PluginDescription> KnownDescriptions(PluginActivationSnapshot plugin) => plugin.Candidates.Select(candidate => candidate.Description)
        .Concat(new[] { plugin.Active?.Description, plugin.Pending?.Description, plugin.LastGood?.Description, plugin.Pinned?.Description }).OfType<PluginDescription>();
    private static void ThrowValidation(IReadOnlyList<ValidationIssue> issues)
    { if (issues.Count != 0) throw new PluginConfigurationValidationException(issues); }
    private static void RequireIdentity(string value)
    { if (string.IsNullOrWhiteSpace(value) || value.Length > 512) throw new ArgumentException("A bounded stable identity is required."); }
    private static void ValidateObservation(PluginCandidateObservation candidate)
    {
        RequireIdentity(candidate.CandidateId); RequireIdentity(candidate.PluginId);
        if (candidate.Description is not null)
        {
            if (candidate.Description.PluginId != candidate.PluginId) throw new ArgumentException("Candidate and description plugin identities differ.");
            ThrowValidation(SdkValidation.ValidateDescription(candidate.Description));
        }
        if (candidate.Problem is null && (candidate.Artifact is null || candidate.Description is null))
            throw new ArgumentException("A successful candidate requires both artifact and description.");
        if (candidate.Artifact is not null)
        { RequireIdentity(candidate.Artifact.ExecutionRevision); RequireIdentity(candidate.Artifact.CompilationFingerprint); }
    }

    private static void ValidateState(PluginProfileSnapshot state)
    {
        if (state.Revision < 0 || state.Plugins is null || state.Grants is null || state.SelectedSourceOwners is null)
            throw new ArgumentException("Invalid profile collections or revision.");
        if (state.Plugins.Select(plugin => plugin.PluginId).Distinct(StringComparer.Ordinal).Count() != state.Plugins.Count)
            throw new ArgumentException("Duplicate plugin state.");
        foreach ((string sourceId, string pluginId) in state.SelectedSourceOwners)
        {
            RequireIdentity(sourceId);
            if (!state.Plugins.Any(plugin => plugin.PluginId == pluginId)) throw new ArgumentException("Unknown selected source owner.");
        }
        HashSet<string> candidateOwners = new(StringComparer.Ordinal);
        foreach (PluginActivationSnapshot plugin in state.Plugins)
        {
            RequireIdentity(plugin.PluginId);
            if (plugin.LifecycleRevision < 0 || plugin.Candidates is null) throw new ArgumentException("Invalid lifecycle state.");
            if (plugin.BundledSourceOptIn is { } optIn && !BundledFamilyExpansion.IsKnownAddition(plugin.PluginId, optIn))
                throw new ArgumentException("Invalid bundled source opt-in identity.");
            foreach (PluginCandidateSnapshot candidate in plugin.Candidates)
            {
                if (!candidateOwners.Add(candidate.CandidateId) || candidate.PluginId != plugin.PluginId) throw new ArgumentException("Conflicting candidate ownership.");
                ValidateObservation(new(candidate.CandidateId, candidate.PluginId, candidate.Artifact, candidate.Description, candidate.Problem));
            }
            if (plugin.ExplicitlySelectedBuild is { } selection)
                ValidateObservation(new(selection.CandidateId, plugin.PluginId, selection.Artifact, selection.Description));
            foreach (PluginReleaseSnapshot release in new[] { plugin.Active, plugin.Pending, plugin.LastGood, plugin.Pinned, plugin.InstalledBuildDraft }.OfType<PluginReleaseSnapshot>())
            {
                if (release.Description.PluginId != plugin.PluginId) throw new ArgumentException("Release belongs to a different plugin.");
                ValidateObservation(new(release.CandidateId, plugin.PluginId, release.Artifact, release.Description));
                ThrowValidation(SdkValidation.ValidateConfiguration(release.Description, release.Configuration));
            }
            if (plugin.AutomaticSdkTransition is { } transition &&
                (!BundledCandidateMigration.IsSupportedSdkUpgrade(transition.FromSdkVersion, transition.ToSdkVersion) ||
                 string.IsNullOrWhiteSpace(transition.ExecutionRevision) || transition.ExecutionRevision.Length > 512 ||
                 plugin.Active is not { } active || active.ExecutionRevision != transition.ExecutionRevision ||
                 active.Description.SdkVersion != transition.ToSdkVersion))
                throw new ArgumentException("Invalid automatic SDK transition marker.");
        }
        if (state.Grants.Any(grant => grant.Revision <= 0 || !state.Plugins.Any(plugin => plugin.PluginId == grant.PluginId))
            || state.Grants.GroupBy(grant => (grant.PluginId, grant.FilterKey, grant.Scope)).Any(group => group.Count() != 1))
            throw new ArgumentException("Invalid or duplicate grant state.");
        foreach (PluginGrantSnapshot grant in state.Grants)
        {
            RequireIdentity(grant.FilterKey); RequireIdentity(grant.Scope.SourceId);
            if (grant.Scope.BoardId is not null) RequireIdentity(grant.Scope.BoardId);
            if (grant.Scope.RuleId is not null) RequireIdentity(grant.Scope.RuleId);
            if ((grant.Access & ~(FilterDataAccess.CandidateMetadata | FilterDataAccess.OriginalImage)) != 0)
                throw new ArgumentException("Unknown grant rights.");
        }
    }

    private sealed record Envelope(int Version, string Sha256, byte[] Payload);
}
