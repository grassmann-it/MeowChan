using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Taggers;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Distribution;

internal enum MarketplaceAvailability { Install, Update, Installed, Incompatible, Conflict }
internal sealed record MarketplaceItem(MarketplaceEntry Entry, MarketplaceAvailability Availability, string? InstalledVersion);
internal sealed record MarketplaceCatalog(MarketplaceItem[] Items, int FailedSources);
internal enum MarketplaceInstallResult { Declined, PluginInstalled, PluginRegistered, ModelInstalled }

internal sealed class MarketplaceSession(ProfileLease lease, IPluginProfileStore profile, IPluginBundleInstaller installer,
    LocalTaggerModelStore models, Func<PluginArtifact, CancellationToken, Task<PluginDescription>> describe,
    Func<HttpClient>? transportFactory = null, string? runtimeIdentifier = null, SemanticVersion? appVersion = null)
{
    private const int ManifestLimit = 1024 * 1024;
    private const int PluginFileLimit = 32 * 1024 * 1024;
    private const int PluginResourcesLimit = 64 * 1024 * 1024;
    private readonly MarketplaceStore _store = new(lease);
    private readonly Func<HttpClient> _createTransport = transportFactory ?? MarketplaceHttp.CreateClient;
    private readonly string _rid = runtimeIdentifier ?? RuntimeInformation.RuntimeIdentifier;
    private readonly SemanticVersion _app = appVersion ?? SemanticVersion.Parse(typeof(MarketplaceSession).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0");
    private readonly SemanticVersion _sdk = SemanticVersion.Parse(SdkContract.Version);
    private int _mutating;

    internal Task<MarketplaceSettings> ReadSettingsAsync(CancellationToken token) => _store.ReadSettingsAsync(token);

    internal void SaveSettings(MarketplaceSettings settings, CancellationToken token)
    {
        BeginMutation();
        try { _store.SaveSettings(settings, token); }
        finally { EndMutation(); }
    }

    internal Task<MarketplaceCatalog> ReadCatalogAsync(CancellationToken token) => CatalogAsync(null, token);

    internal async Task<MarketplaceCatalog> LoadCatalogAsync(CancellationToken token)
    {
        BeginMutation();
        try
        {
            using HttpClient client = _createTransport();
            return await CatalogAsync(new MarketplaceHttp(client), token).ConfigureAwait(false);
        }
        finally { EndMutation(); }
    }

    private async Task<MarketplaceCatalog> CatalogAsync(MarketplaceHttp? http, CancellationToken token)
    {
        MarketplaceSettings settings = await ReadSettingsAsync(token).ConfigureAwait(false);
        List<MarketplaceEntry> entries = [];
        int failures = 0;
        foreach (string url in settings.Sources)
        {
            Uri source = MarketplaceSettings.Repository(url);
            if (http is not null)
            {
                try
                {
                    byte[] bytes = await http.IndexAsync(MarketplaceSettings.IndexUri(source), settings.IndexBytes, token).ConfigureAwait(false);
                    MarketplaceEntry[] loaded = MarketplaceIndex.Parse(bytes, source, settings);
                    _store.SaveCatalog(source, bytes, token);
                    entries.AddRange(loaded);
                    continue;
                }
                catch (Exception error) when (IsFetchError(error, token)) { failures++; }
            }
            try
            {
                if (await _store.ReadCatalogAsync(source, settings, token).ConfigureAwait(false) is { } cached)
                    entries.AddRange(cached);
            }
            catch (Exception error) when (MarketplaceStore.IsDataError(error))
            {
                if (http is null) failures++;
            }
        }

        // A repository may list disjoint RID variants. Prefer this device's variant in the list.
        MarketplaceEntry[] visible = entries.GroupBy(entry => (entry.Repository, entry.Kind, entry.Id))
            .Select(group => group.FirstOrDefault(entry => entry.Rids.Contains("any") || entry.Rids.Contains(_rid)) ?? group.First())
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        InstalledState installed = await ReadInstalledAsync(token).ConfigureAwait(false);
        return new(visible.Select(entry => Assess(entry, installed)).ToArray(), failures);
    }

    internal async Task<MarketplaceInstallResult> InstallAsync(MarketplaceEntry entry,
        Func<MarketplaceItem, CancellationToken, Task<bool>> consent, CancellationToken token)
    {
        BeginMutation();
        string? stage = null;
        try
        {
            MarketplaceSettings settings = await ReadSettingsAsync(token).ConfigureAwait(false);
            if (!settings.Sources.Contains(entry.Repository.AbsoluteUri) || entry.Bytes > settings.DownloadBytes)
                throw new InvalidDataException("Marketplace package exceeds the current settings or its source was removed.");

            MarketplaceItem item = Assess(entry, await ReadInstalledAsync(token).ConfigureAwait(false));
            if (item.Availability is not (MarketplaceAvailability.Install or MarketplaceAvailability.Update))
                throw new InvalidDataException("Marketplace package is unavailable for installation.");
            if (!await consent(item, token).ConfigureAwait(false)) return MarketplaceInstallResult.Declined;
            token.ThrowIfCancellationRequested();

            stage = MarketplaceStore.CreateDownloadStage();
            using HttpClient client = _createTransport();
            using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromMinutes(30));
            MarketplaceHttp http = new(client);
            foreach (MarketplaceFile file in entry.Files)
            {
                string path = Path.Combine(stage, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await http.DownloadAsync(file, path, budget.Token).ConfigureAwait(false);
            }
            if (entry.Kind == MarketplaceKind.ModelPack)
            {
                await InstallModelAsync(entry, stage, token).ConfigureAwait(false);
                return MarketplaceInstallResult.ModelInstalled;
            }
            return await InstallPluginAsync(entry, stage, token).ConfigureAwait(false);
        }
        finally
        {
            try { if (stage is not null) Directory.Delete(stage, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            finally { EndMutation(); }
        }
    }

    private bool FitsImportLimits(MarketplaceEntry entry) => entry.Kind == MarketplaceKind.ModelPack
        ? File(entry, MarketplaceFileRole.ModelManifest).Bytes <= models.Settings.MaximumManifestBytes &&
          File(entry, MarketplaceFileRole.Weights).Bytes <= models.Settings.MaximumWeightsBytes
        : File(entry, MarketplaceFileRole.Bundle).Bytes <= ManifestLimit &&
          File(entry, MarketplaceFileRole.Assembly).Bytes <= PluginFileLimit &&
          entry.Files.Where(IsResource).All(file => file.Bytes <= PluginFileLimit) &&
          entry.Files.Where(IsResource).Sum(file => file.Bytes) <= PluginResourcesLimit;

    private async Task<MarketplaceInstallResult> InstallPluginAsync(MarketplaceEntry entry, string stage, CancellationToken token)
    {
        MarketplaceFile manifest = File(entry, MarketplaceFileRole.Bundle);
        string path = Path.Combine(stage, manifest.Path);
        byte[] bytes = await CompilerWire.ReadBoundedAsync(path, ManifestLimit, token).ConfigureAwait(false);
        if (MarketplaceStore.Hash(bytes) != manifest.Sha256) throw new InvalidDataException("Marketplace bundle manifest changed.");
        PluginBundleManifest bundle = JsonSerializer.Deserialize<PluginBundleManifest>(bytes, BundleJsonOptions)
            ?? throw new InvalidDataException("Missing marketplace bundle manifest.");
        ValidateBundle(entry, bundle);

        using ProfileAdmissionToken admission = _store.EnterPluginPublication(token);
        PluginBuildResult build = await installer.ImportBundleAsync(path, token).ConfigureAwait(false);
        if (!build.Succeeded || build.Artifact is not { } artifact)
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException("Plugin bundle import failed. " + build.Diagnostics.FirstOrDefault()?.Message);
        }
        if (artifact.AssemblySha256 != bundle.AssemblySha256 || artifact.SdkFingerprint != bundle.SdkFingerprint ||
            artifact.CompilerFingerprint != bundle.CompilerFingerprint || !artifact.Resources.ToHashSet().SetEquals(bundle.Resources))
            throw new InvalidDataException("The imported plugin does not match the approved bundle.");
        token.ThrowIfCancellationRequested();
        lease.EnsureDirectoryIdentity();
        PluginDescription description = await describe(artifact with { VerifyAssemblyOnLoad = true, StagedMarketplaceRuntime = _rid }, token).ConfigureAwait(false);
        if (description.PluginId != entry.Id || description.PluginVersion != entry.Version.ToString() ||
            SdkValidation.ValidateDescription(description).Count != 0)
            throw new InvalidDataException("The plugin declaration does not match the marketplace entry.");

        lease.EnsureDirectoryIdentity();
        PluginProfileSnapshot current = await profile.ReadAsync(token).ConfigureAwait(false);
        if (current.Plugins.Any(plugin => plugin.PluginId != entry.Id &&
            ExistingDescription(plugin) is { } other && other.Sources.Any(source => description.Sources.Any(item => item.SourceId == source.SourceId))))
            throw new InvalidDataException("The marketplace plugin declares a source owned by another plugin.");

        string published = _store.PublishPlugin(stage, entry.Files, MarketplaceReceipt.Create(entry, manifest.Sha256) with
        {
            ManifestName = manifest.Path, RuntimeIdentifier = _rid,
            ExecutionRevision = artifact.ExecutionRevision, DescriptionSha256 = BundledCandidateMigration.DescriptionHash(description),
            AssemblySha256 = bundle.AssemblySha256
        }, admission, token);
        try
        {
            PluginInstallationCandidate candidate = await PluginInstallationInventory.InspectAsync(published, cancellationToken: token).ConfigureAwait(false);
            if (candidate.Diagnostics.Count != 0) return MarketplaceInstallResult.PluginInstalled;
            PluginArtifact approvedArtifact = artifact with { MarketplacePackageId = MarketplaceStore.PackageIdForCandidatePath(published) };
            lease.EnsureDirectoryIdentity();
            await profile.ObserveCandidateAsync(new(candidate.CandidateId, entry.Id, approvedArtifact, description, CandidatePath: published),
                current.Revision, token).ConfigureAwait(false);
            return MarketplaceInstallResult.PluginRegistered;
        }
        catch (Exception error) when (MarketplaceStore.IsDataError(error) || error is InvalidOperationException or OperationCanceledException)
        {
            // A concurrent profile write or shutdown can delay registration. Startup can recover the approved package.
            return MarketplaceInstallResult.PluginInstalled;
        }
    }

    private static readonly JsonSerializerOptions BundleJsonOptions = new(CompilerWire.JsonOptions)
    {
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, MaxDepth = 16
    };

    private void ValidateBundle(MarketplaceEntry entry, PluginBundleManifest bundle)
    {
        MarketplaceFile assembly = File(entry, MarketplaceFileRole.Assembly);
        if (bundle.SchemaVersion != 1 || bundle.AssemblyRelativePath != assembly.Path || bundle.AssemblySha256 != assembly.Sha256 ||
            bundle.Resources is null || !MarketplaceIndex.IsHash(bundle.SdkFingerprint) || !MarketplaceIndex.IsHash(bundle.CompilerFingerprint))
            throw new InvalidDataException("Marketplace index and plugin bundle manifest disagree.");

        Dictionary<string, string> resources = entry.Files.Where(IsResource).ToDictionary(file => file.Path, file => file.Sha256, StringComparer.Ordinal);
        foreach (PluginArtifactResource resource in bundle.Resources)
        {
            if (resource?.RelativePath is null || !resources.Remove(resource.RelativePath, out string? expected) ||
                resource.Sha256 != expected || (resource.Rid != null && resource.Rid != _rid))
                throw new InvalidDataException("Marketplace bundle resource is unlisted, changed, or requires a different RID.");
        }
        if (resources.Count != 0) throw new InvalidDataException("Marketplace index contains undeclared plugin resources.");
    }

    private async Task InstallModelAsync(MarketplaceEntry entry, string stage, CancellationToken token)
    {
        MarketplaceFile manifest = File(entry, MarketplaceFileRole.ModelManifest);
        MarketplaceFile weights = File(entry, MarketplaceFileRole.Weights);
        LocalTaggerModelPreview preview = await models.PreviewAsync(Path.Combine(stage, manifest.Path), token).ConfigureAwait(false);
        LocalTaggerModelManifest model = preview.Package.Manifest;
        if (preview.Package.ManifestSha256 != manifest.Sha256 || model.Sha256 != weights.Sha256 || model.SizeBytes != weights.Bytes ||
            model.ModelId != entry.Id || model.Publisher != entry.Publisher || model.License != entry.Licenses.Weights)
            throw new InvalidDataException("Marketplace index and model manifest disagree.");

        // Receipt is keyed by manifest hash. It becomes visible only when the existing store commits the active pointer.
        _store.SaveModelReceipt(MarketplaceReceipt.Create(entry, manifest.Sha256), token);
        await models.ImportAsync(preview, token).ConfigureAwait(false);
    }

    internal async Task<MarketplaceApprovedPlugin[]> ReadStartupPluginsAsync(CancellationToken token) =>
        (await _store.ReadPluginsAsync(token).ConfigureAwait(false)).Where(IsCurrentRuntime).ToArray();

    private bool IsCurrentRuntime(MarketplaceApprovedPlugin package) => package.Receipt.RuntimeIdentifier == _rid;

    private const string MissingReceipt = "Marketplace plugin has no matching installation receipt.";
    private const string DifferentRuntime = "Marketplace plugin was installed for a different runtime identifier.";

    internal async Task<string?> CheckArtifactAsync(PluginArtifact artifact, string? pluginId, string? candidatePath,
        CancellationToken token)
    {
        try
        {
            _ = await VerifyLaunchReceiptAsync(artifact, pluginId, candidatePath, token).ConfigureAwait(false);
            return null;
        }
        catch (PluginWorkerException error) { return error.Message; }
    }

    private async Task<bool> VerifyLaunchReceiptAsync(PluginArtifact artifact, string? pluginId, string? candidatePath,
        CancellationToken token)
    {
        if (artifact.StagedMarketplaceRuntime is { } staged)
        {
            if (staged != _rid) throw new PluginWorkerException("source_unavailable", DifferentRuntime);
            return true; // InstallPluginAsync checked the staged bundle and its assembly hash before Describe.
        }

        try
        {
            MarketplaceApprovedPlugin? package;
            if ((artifact.MarketplacePackageId ?? MarketplaceStore.PackageIdForCandidatePath(candidatePath)) is { } packageId)
            {
                package = await _store.ReadPluginByIdAsync(packageId, token).ConfigureAwait(false);
                if (package is null) throw new PluginWorkerException("source_unavailable", MissingReceipt);
            }
            else
            {
                // Older profiles have the original receipt without an ID on the artifact.
                MarketplaceApprovedPlugin[] matching = (await _store.ReadPluginsAsync(token).ConfigureAwait(false))
                    .Where(item => MatchesArtifact(item, artifact, pluginId)).ToArray();
                package = Array.Find(matching, IsCurrentRuntime) ?? matching.FirstOrDefault();
                if (package is null) return false;
            }

            if (!MatchesArtifact(package, artifact, pluginId))
                throw new PluginWorkerException("source_unavailable", MissingReceipt);
            if (!IsCurrentRuntime(package))
                throw new PluginWorkerException("source_unavailable", DifferentRuntime);

            string expected = package.Receipt.AssemblySha256
                ?? (await ReadApprovedBundleAsync(package, token).ConfigureAwait(false)).AssemblySha256;
            if (!string.Equals(artifact.AssemblySha256, expected, StringComparison.OrdinalIgnoreCase))
                throw new PluginWorkerException("source_unavailable", "Marketplace plugin does not match its approved assembly SHA-256.");
            return true;
        }
        catch (Exception error) when (MarketplaceStore.IsDataError(error))
        {
            throw new PluginWorkerException("source_unavailable", MissingReceipt, error);
        }
    }

    private static bool MatchesArtifact(MarketplaceApprovedPlugin package, PluginArtifact artifact, string? pluginId) =>
        package.Receipt.ExecutionRevision == artifact.ExecutionRevision && (pluginId is null || package.Receipt.Id == pluginId);

    internal async Task<PluginArtifact> PrepareArtifactForStartAsync(PluginArtifact artifact, CancellationToken token) =>
        await VerifyLaunchReceiptAsync(artifact, null, null, token).ConfigureAwait(false)
            ? artifact with { VerifyAssemblyOnLoad = true } : artifact;

    private static async Task<PluginBundleManifest> ReadApprovedBundleAsync(MarketplaceApprovedPlugin package, CancellationToken token)
    {
        byte[] manifest = await CompilerWire.ReadBoundedAsync(package.ManifestPath, ManifestLimit, token).ConfigureAwait(false);
        if (MarketplaceStore.Hash(manifest) != package.Receipt.ManifestSha256)
            throw new InvalidDataException("The approved marketplace manifest changed.");
        return JsonSerializer.Deserialize<PluginBundleManifest>(manifest, BundleJsonOptions)
            ?? throw new InvalidDataException("Missing marketplace bundle manifest.");
    }

    internal static async Task<PluginBuildResult> ImportApprovedAsync(MarketplaceApprovedPlugin package,
        IPluginBundleImportBatch imports, CancellationToken token)
    {
        PluginBundleManifest bundle = await ReadApprovedBundleAsync(package, token).ConfigureAwait(false);
        PluginBuildResult result = await imports.ImportBundleAsync(package.ManifestPath, token).ConfigureAwait(false);
        if (!result.Succeeded) return result;
        if (result.Artifact is not { } artifact || artifact.ExecutionRevision != package.Receipt.ExecutionRevision ||
            artifact.AssemblySha256 != bundle.AssemblySha256 ||
            package.Receipt.AssemblySha256 is { } approvedHash && approvedHash != artifact.AssemblySha256)
            throw new InvalidDataException("The approved marketplace executable changed.");
        return result with { Artifact = artifact with { MarketplacePackageId = package.PackageId } };
    }

    private sealed record InstalledState(MarketplaceApprovedPlugin[] Plugins, PluginProfileSnapshot Profile,
        LocalTaggerModelPackage? Model, MarketplaceReceipt? ModelReceipt);

    private async Task<InstalledState> ReadInstalledAsync(CancellationToken token)
    {
        MarketplaceApprovedPlugin[] packages = await ReadStartupPluginsAsync(token).ConfigureAwait(false);
        PluginProfileSnapshot snapshot = await profile.ReadAsync(token).ConfigureAwait(false);
        LocalTaggerModelPackage? model = null;
        try { model = await models.ReadInstalledManifestAsync(token).ConfigureAwait(false); }
        catch (Exception error) when (MarketplaceStore.IsDataError(error)) { }
        MarketplaceReceipt? receipt = model is null ? null : await _store.ReadModelReceiptAsync(model.ManifestSha256, token).ConfigureAwait(false);
        return new(packages, snapshot, model, receipt);
    }

    private MarketplaceItem Assess(MarketplaceEntry entry, InstalledState state)
    {
        bool compatible = entry.Supports(_rid, _app, _sdk) && FitsImportLimits(entry);
        if (entry.Kind == MarketplaceKind.ModelPack)
        {
            string? localVersion = state.Model?.Manifest.ModelId == entry.Id ? state.Model.Manifest.Revision : null;
            if (localVersion != null && state.ModelReceipt == null && compatible &&
                state.Model!.ManifestSha256 == File(entry, MarketplaceFileRole.ModelManifest).Sha256)
                return new(entry, MarketplaceAvailability.Installed, localVersion);
            return Compare(entry, state.ModelReceipt, localVersion, compatible, limitReached: false);
        }

        MarketplaceReceipt[] sameId = state.Plugins.Select(plugin => plugin.Receipt).Where(receipt => receipt.Id == entry.Id).ToArray();
        MarketplaceReceipt? latest = sameId.Where(receipt => receipt.Matches(entry))
            .MaxBy(receipt => SemanticVersion.Parse(receipt.Version));
        PluginActivationSnapshot? plugin = state.Profile.Plugins.FirstOrDefault(plugin => plugin.PluginId == entry.Id);
        string? version = ExistingDescription(plugin)?.PluginVersion;
        bool foreign = sameId.Any(receipt => !receipt.Matches(entry)) ||
            plugin?.Candidates.Any(candidate => candidate.IsPresent && !state.Plugins.Any(package => package.ManifestPath == candidate.CandidatePath)) == true;
        if (foreign) return new(entry, compatible ? MarketplaceAvailability.Conflict : MarketplaceAvailability.Incompatible, version);
        return Compare(entry, latest, version, compatible, state.Plugins.Length >= MarketplaceStore.MaximumInstalledPlugins);
    }

    private MarketplaceItem Compare(MarketplaceEntry entry, MarketplaceReceipt? receipt, string? localVersion,
        bool compatible, bool limitReached)
    {
        string? installed = receipt?.Id == entry.Id ? receipt.Version : localVersion;
        if (!compatible) return new(entry, MarketplaceAvailability.Incompatible, installed);
        if (receipt?.Id == entry.Id)
        {
            if (!receipt.Matches(entry)) return new(entry, MarketplaceAvailability.Conflict, installed);
            int comparison = entry.Version.CompareTo(SemanticVersion.Parse(receipt.Version));
            if (comparison <= 0)
                return new(entry, comparison == 0 && MarketplaceReceipt.PackageHash(entry) != receipt.PackageSha256
                    ? MarketplaceAvailability.Conflict : MarketplaceAvailability.Installed, installed);
        }
        if (limitReached) return new(entry, MarketplaceAvailability.Conflict, installed);
        return new(entry, installed is null ? MarketplaceAvailability.Install : MarketplaceAvailability.Update, installed);
    }

    private static PluginDescription? ExistingDescription(PluginActivationSnapshot? plugin) => plugin?.Active?.Description
        ?? plugin?.LastGood?.Description ?? plugin?.Candidates.FirstOrDefault(candidate => candidate.Description != null)?.Description;
    private static bool IsResource(MarketplaceFile file) => file.Role is MarketplaceFileRole.Runtime or MarketplaceFileRole.Resource;
    private static MarketplaceFile File(MarketplaceEntry entry, MarketplaceFileRole role) => entry.Files.Single(file => file.Role == role);

    private void BeginMutation()
    {
        if (Interlocked.Exchange(ref _mutating, 1) != 0)
            throw new InvalidOperationException("Another marketplace operation is in progress.");
    }

    private void EndMutation() => Volatile.Write(ref _mutating, 0);

    private static bool IsFetchError(Exception error, CancellationToken token) =>
        MarketplaceStore.IsDataError(error) || error is HttpRequestException || (error is OperationCanceledException && !token.IsCancellationRequested);
}
