using System.Text.Json.Serialization;

namespace MeowChan.PluginHost.Contracts;

/// <summary>A full SHA-256 of <paramref name="FullPath"/>, stamped from the hashed handle before its first byte was read.</summary>
internal sealed record VerifiedFileReceipt(string FullPath, string Sha256, MeowChan.PluginHost.Compilation.FileStamp Stamp);

public sealed record PluginArtifactResource(string Name, string RelativePath, string Sha256, string? Rid = null);

/// <summary>An immutable, verified compilation and resource revision. Never activates itself.</summary>
public sealed record PluginArtifact(string CompilationFingerprint, string ExecutionRevision,
    string AssemblyPath, string AssemblySha256, string SdkFingerprint, string CompilerFingerprint,
    IReadOnlyList<PluginArtifactResource> Resources, string? ResourceRootPath = null)
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? MarketplacePackageId { get; init; }

    internal bool VerifyAssemblyOnLoad { get; init; }

    /// <summary>
    /// P-078: files the host hashed itself immediately before this start, each bound to the identity of the handle
    /// that was hashed. A matching resource is not hashed a second time; anything else is hashed as before.
    /// </summary>
    [JsonIgnore]
    internal IReadOnlyList<VerifiedFileReceipt> VerifiedResources { get; init; } = [];
    internal string? StagedMarketplaceRuntime { get; init; }
}
