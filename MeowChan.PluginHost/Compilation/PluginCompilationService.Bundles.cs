using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using MeowChan.Diagnostics;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginProtocol;

namespace MeowChan.PluginHost.Compilation;

public sealed partial class PluginCompilationService : IPluginBundleInstaller
{
    public async Task<PluginBuildResult> ImportBundleAsync(string manifestPath, CancellationToken cancellationToken = default)
    {
        // A single import is a pass of its own: it always verifies the toolchain manifest and SDK, and ending it ends that verification.
        using ImportBatch single = new(this, eager: false);
        return await single.ImportBundleAsync(manifestPath, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Starts verifying the delivered toolchain at once, off the build gate, while the caller still prepares the pass.</summary>
    public IPluginBundleImportBatch BeginImportBatch() => new ImportBatch(this, eager: true);

    /// <summary>Carries the one toolchain verification of a pass. An import never starts the compiler, so the pass hashes
    /// toolchain.json and the SDK file only (P-078); the compiler and reference files are hashed before the first compile.
    /// It lives and dies with the batch: a later pass, restart or service always verifies again, and a failed verification
    /// is never kept. The hashing runs outside the build gate; every import re-checks inside the gate, right before it uses
    /// the result, that no verified file changed since it was hashed, and verifies again (fail closed) if anything did.</summary>
    private sealed class ImportBatch : IPluginBundleImportBatch
    {
        private readonly PluginCompilationService _owner;
        private readonly CancellationTokenSource _cancel = new();
        private readonly object _sync = new();
        private Task<ToolchainVerification>? _verification;
        private bool _disposed;

        internal ImportBatch(PluginCompilationService owner, bool eager)
        {
            _owner = owner;
            if (eager) _verification = owner.StartToolchainVerification(_cancel.Token);
        }

        internal bool Cancelled => Volatile.Read(ref _disposed);

        public Task<PluginBuildResult> ImportBundleAsync(string manifestPath, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
            return _owner.ScheduleOperation(token => _owner.ImportBundleCoreAsync(manifestPath, this, token), manifestPath, cancellationToken);
        }

        /// <summary>The pass's verification, started now if there is none (first use, or the last one failed or went stale).</summary>
        internal async Task<(Task<ToolchainVerification> Source, ToolchainVerification Result)> AcquireAsync(CancellationToken cancellationToken)
        {
            Task<ToolchainVerification> source;
            lock (_sync)
            {
                if (_disposed) throw new OperationCanceledException();
                source = _verification ??= _owner.StartToolchainVerification(_cancel.Token);
            }
            try { return (source, await source.WaitAsync(cancellationToken).ConfigureAwait(false)); }
            catch when (source.IsCompleted && !source.IsCompletedSuccessfully) { Forget(source); throw; }
        }

        /// <summary>A failed or stale result is dropped, so the next import verifies again.</summary>
        internal void Forget(Task<ToolchainVerification> source)
        {
            lock (_sync) if (ReferenceEquals(_verification, source)) _verification = null;
        }

        internal void Offer(ToolchainVerification fresh)
        {
            lock (_sync) if (!_disposed) _verification ??= Task.FromResult(fresh);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                Volatile.Write(ref _disposed, true);
                _verification = null;
            }
            try { _cancel.Cancel(); }
            finally { _cancel.Dispose(); }
        }
    }

    // Tracked like an operation, so DisposeAsync cancels it and waits until no file is open any more.
    private Task<ToolchainVerification> StartToolchainVerification(CancellationToken pass)
    {
        lock (_operationsGate)
        {
            if (_disposeTask is not null) return Task.FromCanceled<ToolchainVerification>(new CancellationToken(true));
            Task<ToolchainVerification> task = RunAsync();
            // The tracked continuation never faults (DisposeAsync awaits it) and observes the verification's failure.
            Task tracked = task.ContinueWith(completed => { _ = completed.Exception; }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            _operations.Add(tracked);
            _ = tracked.ContinueWith(completed => { lock (_operationsGate) _operations.Remove(completed); },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;

            async Task<ToolchainVerification> RunAsync()
            {
                using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(pass, _lifetime.Token);
                using (PerformanceDiagnostics.Measure("plugin.import.toolchain"))
                    return await ToolchainVerification.VerifyAsync(_options.ToolchainDirectory, linked.Token, scope: ToolchainScope.Sdk).ConfigureAwait(false);
            }
        }
    }

    private async Task<PluginBuildResult> ImportBundleCoreAsync(string manifestPath, ImportBatch batch, CancellationToken cancellationToken)
    {
        string? stage = null;
        bool acquired = false;
        // Opt-in startup evidence: sub-phase spans on the report clock, no allocation without an active run.
        string? trace = PerformanceDiagnostics.Enabled ? Path.GetFileName(manifestPath) : null;
        PerformanceDiagnostics.Measurement span = default;
        try
        {
            // Reading the shipped manifest and waiting for the toolchain need no gate: the gate guards the cache only.
            string fullPath = Path.GetFullPath(manifestPath);
            string root = Path.GetDirectoryName(fullPath)!;
            span = PerformanceDiagnostics.Measure("plugin.import.manifest", asset: trace);
            PluginBundleManifest bundle = await ReadJsonAsync<PluginBundleManifest>(fullPath, cancellationToken).ConfigureAwait(false);
            span.Dispose();
            if (bundle.SchemaVersion != 1 || !CompilerWire.IsHash(bundle.AssemblySha256) || !CompilerWire.IsHash(bundle.SdkFingerprint) ||
                !CompilerWire.IsHash(bundle.CompilerFingerprint) || bundle.Resources is null || bundle.Resources.Count > 128 ||
                bundle.Resources.Any(r => r is null || !CompilerWire.IsHash(r.Sha256) || string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.RelativePath)))
                throw new InvalidDataException("Unsupported or incomplete plugin bundle manifest.");
            (Task<ToolchainVerification> source, ToolchainVerification toolchain) verified;
            using (PerformanceDiagnostics.Measure("plugin.import.toolchain-wait", asset: trace))
                verified = await batch.AcquireAsync(cancellationToken).ConfigureAwait(false);
            using (PerformanceDiagnostics.Measure("plugin.import.gate-wait", asset: trace))
                await BuildGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;
            // The use: the verified result must still describe the files on disk now. Any changed, replaced or
            // unreadable file means a full verification again, under the gate, whose failure fails this import.
            ToolchainVerification toolchain = verified.toolchain;
            using (PerformanceDiagnostics.Measure("plugin.import.toolchain-recheck", asset: trace))
                if (!toolchain.Unchanged())
                {
                    PerformanceDiagnostics.Record("plugin.import.toolchain-changed", asset: trace);
                    batch.Forget(verified.source);
                    toolchain = await ToolchainVerification.VerifyAsync(_options.ToolchainDirectory, cancellationToken, scope: ToolchainScope.Sdk).ConfigureAwait(false);
                    batch.Offer(toolchain);
                }
            string fingerprint = CompilerWire.HashParts("prebuilt-v1", bundle.AssemblySha256, bundle.SdkFingerprint, bundle.CompilerFingerprint);
            string revision = ExecutionRevision(fingerprint, bundle.Resources);
            Directory.CreateDirectory(_cache);
            string artifactRoot = CompilerWire.ResolvePath(_cache, "artifacts");
            string stagingRoot = CompilerWire.ResolvePath(_cache, "staging");
            Directory.CreateDirectory(artifactRoot);
            Directory.CreateDirectory(stagingRoot);
            string destination = CompilerWire.ResolvePath(artifactRoot, revision);
            string assemblySourcePath = CompilerWire.ResolvePath(root, bundle.AssemblyRelativePath);

            // Warm cache hit with matching SDK fingerprint: stream-hash delivered files in place without buffering
            // whole DLL/resource byte arrays and seed verified FileStamps so RecordDeliveredAsync does not re-hash them.
            if (Directory.Exists(destination) && bundle.SdkFingerprint == toolchain.Manifest.SdkFingerprint)
            {
                span = PerformanceDiagnostics.Measure("plugin.import.delivered", asset: trace);
                (_, string deliveredSha256, FileStamp deliveredStamp) = await CompilerWire.HashBoundedWithStampAsync(
                    assemblySourcePath, 32 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
                if (deliveredSha256 != bundle.AssemblySha256)
                    throw new InvalidDataException("The prebuilt assembly hash does not match its manifest.");
                List<(string Path, string Sha256, FileStamp Stamp)> verifiedResources = await VerifyBundleResourcesStreamingAsync(
                    root, bundle.Resources, cancellationToken).ConfigureAwait(false);
                ArtifactVerifier.RecordVerifiedStamp(assemblySourcePath, deliveredSha256, deliveredStamp);
                foreach (var verifiedResource in verifiedResources)
                    ArtifactVerifier.RecordVerifiedStamp(verifiedResource.Path, verifiedResource.Sha256, verifiedResource.Stamp);
                span.Dispose();
                PluginArtifact? cached;
                using (PerformanceDiagnostics.Measure("plugin.import.cache-validate", asset: trace))
                    cached = await FindArtifactAsync(revision, cancellationToken).ConfigureAwait(false);
                PerformanceDiagnostics.Record("plugin.import.result", cached is null ? "cache-rejected" : "cache-hit", asset: trace);
                return cached is null ? Failure(PluginBuildStatus.IntegrityError, "MCCACHE", "The cached prebuilt artifact failed verification.", fullPath) :
                    new(PluginBuildStatus.Success, cached, true, bundle.AssemblySha256, fingerprint, []);
            }

            span = PerformanceDiagnostics.Measure("plugin.import.delivered", asset: trace);
            (byte[] assembly, FileStamp assemblyStamp) = await CompilerWire.ReadBoundedWithStampAsync(
                assemblySourcePath, 32 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
            if (CompilerWire.Hash(assembly) != bundle.AssemblySha256) throw new InvalidDataException("The prebuilt assembly hash does not match its manifest.");
            if (bundle.SdkFingerprint != toolchain.Manifest.SdkFingerprint && !MatchesLegacySdk(bundle.SdkFingerprint, assembly))
                throw new InvalidDataException("The prebuilt bundle does not match the delivered or a supported legacy SDK fingerprint.");
            List<ResourceSnapshot> snapshots = await ReadResourcesAsync(bundle.Resources.Select(r => new PluginResourceInput(r.Name,
                CompilerWire.ResolvePath(root, r.RelativePath), r.RelativePath, r.Rid)).ToArray(), cancellationToken).ConfigureAwait(false);
            foreach (ResourceSnapshot snapshot in snapshots)
            {
                PluginArtifactResource expected = bundle.Resources.Single(r => r.Name == snapshot.Resource.Name && r.Rid == snapshot.Resource.Rid);
                if (expected.Sha256 != snapshot.Resource.Sha256) throw new InvalidDataException($"The prebuilt resource hash does not match: {expected.RelativePath}");
            }
            ArtifactVerifier.RecordVerifiedStamp(assemblySourcePath, bundle.AssemblySha256, assemblyStamp);
            foreach (ResourceSnapshot snapshot in snapshots)
                ArtifactVerifier.RecordVerifiedStamp(snapshot.SourcePath, snapshot.Resource.Sha256, snapshot.SourceStamp);
            span.Dispose();
            PluginArtifactResource[] resources = snapshots.Select(s => s.Resource).ToArray();
            if (Directory.Exists(destination))
            {
                PluginArtifact? cached;
                using (PerformanceDiagnostics.Measure("plugin.import.cache-validate", asset: trace))
                    cached = await FindArtifactAsync(revision, cancellationToken).ConfigureAwait(false);
                PerformanceDiagnostics.Record("plugin.import.result", cached is null ? "cache-rejected" : "cache-hit", asset: trace);
                return cached is null ? Failure(PluginBuildStatus.IntegrityError, "MCCACHE", "The cached prebuilt artifact failed verification.", fullPath) :
                    new(PluginBuildStatus.Success, cached, true, bundle.AssemblySha256, fingerprint, []);
            }
            stage = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
            span = PerformanceDiagnostics.Measure("plugin.import.stage-write", asset: trace);
            Directory.CreateDirectory(stage);
            await WriteBytesAsync(Path.Combine(stage, "plugin.dll"), assembly, cancellationToken).ConfigureAwait(false);
            foreach (ResourceSnapshot snapshot in snapshots)
            {
                string target = CompilerWire.ResolvePath(stage, snapshot.Resource.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await WriteBytesAsync(target, snapshot.Bytes, cancellationToken).ConfigureAwait(false);
            }
            CompilationEntry compilation = new(1, fingerprint, bundle.AssemblySha256, bundle.AssemblySha256, bundle.SdkFingerprint, bundle.CompilerFingerprint, []);
            await WriteJsonAsync(Path.Combine(stage, "artifact.json"), new ArtifactEntry(1, revision, compilation, resources), cancellationToken).ConfigureAwait(false);
            span.Dispose();
            using (PerformanceDiagnostics.Measure("plugin.import.stage-validate", asset: trace))
                if (await ValidateArtifactAsync(stage, revision, cancellationToken).ConfigureAwait(false) is null)
                    throw new InvalidDataException("The prepared prebuilt artifact failed verification.");
            cancellationToken.ThrowIfCancellationRequested();
            using (PerformanceDiagnostics.Measure("plugin.import.move", asset: trace))
                Directory.Move(stage, destination);
            stage = null;
            PluginArtifact? artifact;
            using (PerformanceDiagnostics.Measure("plugin.import.publish-validate", asset: trace))
                artifact = await FindArtifactAsync(revision, cancellationToken).ConfigureAwait(false);
            PerformanceDiagnostics.Record("plugin.import.result", artifact is null ? "publish-rejected" : "imported", asset: trace);
            return artifact is null ? Failure(PluginBuildStatus.IntegrityError, "MCCACHE", "The imported bundle failed verification.", fullPath) :
                new(PluginBuildStatus.Success, artifact, false, bundle.AssemblySha256, fingerprint, []);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || batch.Cancelled)
        { return Failure(PluginBuildStatus.Cancelled, "MCCANCEL", "Bundle import was cancelled.", manifestPath); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or BadImageFormatException
            or UnauthorizedAccessException or JsonException or ArgumentException)
        { return Failure(exception is InvalidDataException or BadImageFormatException ? PluginBuildStatus.IntegrityError : PluginBuildStatus.IoError, "MCBUNDLE", exception.Message, manifestPath); }
        finally
        {
            if (stage is not null) TryDelete(stage);
            if (acquired) BuildGate.Release();
        }
    }

    private async Task<List<(string Path, string Sha256, FileStamp Stamp)>> VerifyBundleResourcesStreamingAsync(
        string root, IReadOnlyList<PluginArtifactResource> resources, CancellationToken cancellationToken)
    {
        List<(string Path, string Sha256, FileStamp Stamp)> verified = new(resources.Count);
        if (resources.Count == 0) return verified;
        if (resources.Count > 128 || resources.Any(r => r is null))
            throw new InvalidDataException("A bundle may contain at most 128 resources.");
        HashSet<string> identities = new(StringComparer.Ordinal);
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase) { "plugin.dll", "artifact.json" };
        long total = 0;
        foreach (PluginArtifactResource resource in resources.OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Rid, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(resource.Name) || resource.Name.Length > 128 || (resource.Rid?.Length ?? 0) > 64 ||
                !identities.Add(resource.Name + "\n" + resource.Rid) || !paths.Add(resource.RelativePath))
                throw new InvalidDataException("Resource names/RIDs and paths must be unique and bounded.");
            _ = CompilerWire.ResolvePath(_cache, resource.RelativePath);
            string sourcePath = CompilerWire.ResolvePath(root, resource.RelativePath);
            (long length, string actualSha256, FileStamp stamp) = await CompilerWire.HashBoundedWithStampAsync(
                sourcePath, _options.MaximumResourceBytes, cancellationToken).ConfigureAwait(false);
            total += length;
            if (total > _options.MaximumTotalResourceBytes)
                throw new InvalidDataException("The bundle exceeds the total resource size limit.");
            if (resource.Sha256 != actualSha256)
                throw new InvalidDataException($"The prebuilt resource hash does not match: {resource.RelativePath}");
            verified.Add((sourcePath, actualSha256, stamp));
        }
        return verified;
    }

    // A legacy fingerprint identifies the SDK independently of the adapter, compiler and resources.
    // Match it to the adapter's CLR reference before the worker performs its normal SDK member binding.
    private static bool MatchesLegacySdk(string fingerprint, byte[] assembly)
    {
        Version? expected = fingerprint switch
        {
            // Shipped toolchain SDKs and published SDK packages for the SDK 1.0.0 / 1.1.0 contracts.
            "a9c0c53d53230927cb11402aa8f2d2920ee0af241b6ae3c9e80425ca4c1744da" or
            "2b5906fb1cba4cc56fe4c91a54d31811f9f5546473ca8c447052865165ff0c7e" => new(1, 0, 0, 0),
            "e04cb7e3732c968e9b92b788ed04faee6cb15fbb4de7d56a5350aea1cee06344" or
            "789f4f699fcb2993cd0f0e4135dc549a9511c6aeafe8af467d2e5f2ffe0ae293" => new(1, 0, 1, 0),
            "382a578782effa5914e049379da68f2fa1ea539b191cd077d5b20cadd2d529d3" or
            "38bc99634ef3798ce1c8edcb98f7540ff523e823670db82e910ada478c58ea4f" => new(1, 0, 2, 0),
            "8544a4b0925623ef49ecf1cb3421763f4e28c53921548641124ee7f975427f40" => new(1, 1, 0, 0),
            "783e858495866aebf3bd6d2297858a9973ff22a6155da66cd9cf4e9e2a3e9816" => new(1, 1, 1, 0),
            "a52333c1e3a012837f53eca82fe4da8f2e02417034faf6fb16f29d62e3e1c909" => new(1, 1, 2, 0),
            "76943dfea75ff8dfaf87aa8e9d371003d2e7e5bdccb050f462c892df1ec6a4ec" => new(1, 1, 3, 0),
            // Pre-account SDK 1.1.0 deliveries on the 1.2 branch use product assembly version 1.2.0.
            "ff39d4edc2de22c99dbd796481e1693acb16d55995350d9c21f45030a02af496" or
            "dee9e32032cc668b11220b6836a7f78a5853d0a903ffa7929c9b210d4d91a695" or
            "336f9db0bcea67029360412be1297f5710fd213b0bcabfa364f84a3201f384c2" => new(1, 2, 0, 0),
            _ => null
        };
        if (expected is null) return false;
        using MemoryStream image = new(assembly, writable: false);
        using PEReader pe = new(image, PEStreamOptions.LeaveOpen);
        if (!pe.HasMetadata) return false;
        MetadataReader metadata = pe.GetMetadataReader();
        var references = metadata.AssemblyReferences.Select(metadata.GetAssemblyReference)
            .Where(reference => metadata.StringComparer.Equals(reference.Name, PluginSdkBinding.SdkAssemblyName));
        return references.Select(reference => reference.Version).SequenceEqual([expected]);
    }
}
