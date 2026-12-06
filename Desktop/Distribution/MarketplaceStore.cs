using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Gallery;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Distribution;

internal sealed record MarketplaceReceipt(int SchemaVersion, string Repository, string Id, string Publisher, string Version,
    string ManifestSha256, string PackageSha256, string? ManifestName = null, string? RuntimeIdentifier = null, string? ExecutionRevision = null, string? DescriptionSha256 = null,
    string? AssemblySha256 = null)
{
    internal static MarketplaceReceipt Create(MarketplaceEntry entry, string manifestSha256) =>
        new(1, entry.Repository.AbsoluteUri, entry.Id, entry.Publisher, entry.Version.ToString(), manifestSha256, PackageHash(entry));

    internal static string PackageHash(MarketplaceEntry entry) => MarketplaceStore.Hash(
        JsonSerializer.SerializeToUtf8Bytes(entry.Files.OrderBy(file => file.Path, StringComparer.Ordinal)
            .Select(file => new { file.Role, file.Path, file.Bytes, file.Sha256 })));

    internal bool Matches(MarketplaceEntry entry) =>
        Repository == entry.Repository.AbsoluteUri && Id == entry.Id && Publisher == entry.Publisher;

    internal bool Matches(PluginDescription description) => Id == description.PluginId && Version == description.PluginVersion &&
        DescriptionSha256 == BundledCandidateMigration.DescriptionHash(description);
}

internal sealed record MarketplaceApprovedPlugin(string PackageId, string ManifestPath, MarketplaceReceipt Receipt);

internal sealed class MarketplaceStore(ProfileLease lease)
{
    internal const int MaximumInstalledPlugins = 256;
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, MaxDepth = 24
    };

    private const string ReceiptName = ".receipt.json";
    private const int ReceiptBytes = 16 * 1024;
    private readonly string _root = Path.Combine(lease.ProfileDirectory, "distribution");
    private readonly string _packages = Path.Combine(lease.ProfileDirectory, "distribution", "packages");

    internal async Task<MarketplaceSettings> ReadSettingsAsync(CancellationToken token)
    {
        string path = Path.Combine(_root, "marketplace-settings.json");
        if (!File.Exists(path)) return MarketplaceSettings.Default;
        RequireRealDirectory(_root);
        return (await ReadJsonAsync<MarketplaceSettings>(path, ReceiptBytes, token).ConfigureAwait(false)).Normalize();
    }

    internal void SaveSettings(MarketplaceSettings settings, CancellationToken token) =>
        Write(Path.Combine(_root, "marketplace-settings.json"), JsonSerializer.SerializeToUtf8Bytes(settings.Normalize(), JsonOptions), token);

    internal async Task<MarketplaceEntry[]?> ReadCatalogAsync(Uri source, MarketplaceSettings settings, CancellationToken token)
    {
        string path = CachePath(source);
        if (!File.Exists(path)) return null;
        RequireRealDirectory(_root);
        RequireRealDirectory(Path.GetDirectoryName(path)!);
        byte[] bytes = await CompilerWire.ReadBoundedAsync(path, settings.IndexBytes, token).ConfigureAwait(false);
        return MarketplaceIndex.Parse(bytes, source, settings);
    }

    internal void SaveCatalog(Uri source, byte[] bytes, CancellationToken token) => Write(CachePath(source), bytes, token);

    private string CachePath(Uri source) => Path.Combine(_root, "catalogs", Hash(Encoding.UTF8.GetBytes(source.AbsoluteUri)) + ".json");

    internal static string CreateDownloadStage()
    {
        if (!OperatingSystem.IsWindows()) return Directory.CreateTempSubdirectory("meowchan-marketplace-").FullName;

        string path = Path.Combine(Path.GetTempPath(), "meowchan-marketplace-" + Guid.NewGuid().ToString("N"));
        CreatePrivateStage(path);
        return path;
    }

    private static void CreatePrivateStage(string path)
    {
        if (OperatingSystem.IsWindows()) CreateWindowsStage(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        RequireRealDirectory(path);
    }

    [SupportedOSPlatform("windows")]
    private static void CreateWindowsStage(string path)
    {
        try { WindowsProfileCopyAccess.Instance.CreateProtectedDirectory(path); }
        catch (UnauthorizedAccessException)
        {
            // An upgraded profile can grant the owner Modify without permission to set a new DACL.
            // Check inherited access on the empty directory before placing package bytes there.
            DirectoryInfo stage = Directory.CreateDirectory(path);
            bool isPrivate = false;
            try
            {
                RequireRealDirectory(path);
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                SecurityIdentifier user = identity.User ?? throw new UnauthorizedAccessException("Marketplace staging owner is unknown.");
                DirectorySecurity security = stage.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
                FileSystemAccessRule[] grants = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                    .OfType<FileSystemAccessRule>().Where(rule => rule.AccessControlType == AccessControlType.Allow).ToArray();
                isPrivate = user.Equals(security.GetOwner(typeof(SecurityIdentifier))) &&
                    grants.Any(rule => user.Equals(rule.IdentityReference)) &&
                    grants.All(rule => rule.IdentityReference is SecurityIdentifier sid && (user.Equals(sid) ||
                        sid.IsWellKnown(WellKnownSidType.WinCreatorOwnerRightsSid) || sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                        sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)));
                if (!isPrivate) throw new UnauthorizedAccessException("Marketplace staging must be private to the current Windows user.");
            }
            finally
            {
                try { if (!isPrivate && IsRealDirectory(path)) stage.Delete(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    internal ProfileAdmissionToken EnterPluginPublication(CancellationToken token)
    {
        ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter(token);
        try
        {
            lease.RunStoreWrite(admission, () => { lease.EnsureDirectoryIdentity(); return true; });
            return admission;
        }
        catch
        {
            admission.Dispose();
            throw;
        }
    }

    internal string PublishPlugin(string stage, IReadOnlyList<MarketplaceFile> files, MarketplaceReceipt receipt,
        ProfileAdmissionToken admission, CancellationToken token)
    {
        string id = Guid.NewGuid().ToString("N");
        string destination = Path.Combine(_packages, id);
        string pending = Path.Combine(_packages, ".pending-" + id);
        lease.RunStoreWrite(admission, () =>
        {
            lease.EnsureDirectoryIdentity();
            token.ThrowIfCancellationRequested();
            EnsureDirectory(_packages);
            CreatePrivateStage(pending);
            bool published = false;
            try
            {
                // System temp and profile storage may be on different filesystems.
                // Finish the copy in a private sibling before making the package discoverable.
                foreach (MarketplaceFile file in files)
                {
                    token.ThrowIfCancellationRequested();
                    lease.EnsureDirectoryIdentity();
                    string target = Path.Combine(pending, file.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using FileStream source = RegularProfileFile.OpenRead(Path.Combine(stage, file.Path));
                    using GalleryDiskReadStream metered = new(source, leaveOpen: true);
                    using FileStream output = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    metered.CopyTo(output);
                }
                lease.EnsureDirectoryIdentity();
                AtomicJsonFile.ReplaceAllText(Path.Combine(pending, ReceiptName), JsonSerializer.Serialize(receipt, JsonOptions), token);
                lease.EnsureDirectoryIdentity();
                token.ThrowIfCancellationRequested();
                Directory.Move(pending, destination);
                published = true;
            }
            finally
            {
                if (!published)
                {
                    try
                    {
                        lease.EnsureDirectoryIdentity();
                        Directory.Delete(pending, recursive: true);
                    }
                    catch (Exception error) when (IsDataError(error)) { }
                }
            }
            return true;
        });
        return Path.Combine(destination, receipt.ManifestName!);
    }

    internal void SaveModelReceipt(MarketplaceReceipt receipt, CancellationToken token) =>
        Write(ModelReceiptPath(receipt.ManifestSha256), JsonSerializer.SerializeToUtf8Bytes(receipt, JsonOptions), token);

    internal async Task<MarketplaceReceipt?> ReadModelReceiptAsync(string hash, CancellationToken token)
    {
        string path = ModelReceiptPath(hash);
        if (!File.Exists(path)) return null;
        RequireRealDirectory(_root);
        RequireRealDirectory(Path.GetDirectoryName(path)!);
        MarketplaceReceipt? receipt = await ReadReceiptAsync(path, token).ConfigureAwait(false);
        return receipt?.ManifestSha256 == hash ? receipt : null;
    }

    private string ModelReceiptPath(string hash) => Path.Combine(_root, "models", hash + ".json");

    internal async Task<MarketplaceApprovedPlugin[]> ReadPluginsAsync(CancellationToken token)
    {
        if (!Directory.Exists(_packages)) return [];
        RequireRealDirectory(_root);
        RequireRealDirectory(_packages);
        List<MarketplaceApprovedPlugin> packages = [];
        foreach (string package in Directory.EnumerateDirectories(_packages)
            .Where(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _)).Take(MaximumInstalledPlugins))
        {
            token.ThrowIfCancellationRequested();
            if (await ReadPackageAsync(package, token).ConfigureAwait(false) is { } approved) packages.Add(approved);
        }
        return packages.ToArray();
    }

    internal Task<MarketplaceApprovedPlugin?> ReadPluginByIdAsync(string packageId, CancellationToken token)
    {
        if (!Guid.TryParseExact(packageId, "N", out _) || !Directory.Exists(_packages))
            return Task.FromResult<MarketplaceApprovedPlugin?>(null);
        RequireRealDirectory(_root);
        RequireRealDirectory(_packages);
        return ReadPackageAsync(Path.Combine(_packages, packageId), token);
    }

    internal static string? PackageIdForCandidatePath(string? manifestPath)
    {
        if (manifestPath is null || !Path.IsPathFullyQualified(manifestPath) ||
            !manifestPath.EndsWith(".plugin.json", StringComparison.Ordinal) ||
            Path.GetDirectoryName(manifestPath) is not { } package ||
            Path.GetDirectoryName(package) is not { } packages) return null;

        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string id = Path.GetFileName(package);
        // Copied profiles can retain the absolute candidate path from the source profile.
        return Guid.TryParseExact(id, "N", out _) && string.Equals(Path.GetFileName(packages), "packages", comparison) &&
            string.Equals(Path.GetFileName(Path.GetDirectoryName(packages)), "distribution", comparison) ? id : null;
    }

    private static async Task<MarketplaceApprovedPlugin?> ReadPackageAsync(string package, CancellationToken token)
    {
        if (!Guid.TryParseExact(Path.GetFileName(package), "N", out _) || !IsRealDirectory(package)) return null;
        MarketplaceReceipt? receipt = await ReadReceiptAsync(Path.Combine(package, ReceiptName), token).ConfigureAwait(false);
        if (receipt?.ManifestName is not { } name || !MarketplaceIndex.SafePath(name) || name.Contains('/') ||
            !name.EndsWith(".plugin.json", StringComparison.Ordinal) || !MarketplaceIndex.IsHash(receipt.ExecutionRevision) ||
            !MarketplaceIndex.IsHash(receipt.DescriptionSha256) ||
            receipt.AssemblySha256 is { } sha256 && !MarketplaceIndex.IsHash(sha256)) return null;
        return new(Path.GetFileName(package), Path.Combine(package, name), receipt);
    }

    private static async Task<MarketplaceReceipt?> ReadReceiptAsync(string path, CancellationToken token)
    {
        try
        {
            MarketplaceReceipt receipt = await ReadJsonAsync<MarketplaceReceipt>(path, ReceiptBytes, token).ConfigureAwait(false);
            return receipt.SchemaVersion == 1 && MarketplaceSettings.Repository(receipt.Repository).AbsoluteUri == receipt.Repository &&
                !string.IsNullOrWhiteSpace(receipt.Id) && !string.IsNullOrWhiteSpace(receipt.Publisher) &&
                SemanticVersion.TryParse(receipt.Version, out _) && MarketplaceIndex.IsHash(receipt.ManifestSha256) &&
                MarketplaceIndex.IsHash(receipt.PackageSha256) ? receipt : null;
        }
        catch (Exception error) when (IsDataError(error)) { return null; }
    }

    internal static bool IsDataError(Exception error) => error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException;

    private static async Task<T> ReadJsonAsync<T>(string path, int max, CancellationToken token) =>
        JsonSerializer.Deserialize<T>(await CompilerWire.ReadBoundedAsync(path, max, token).ConfigureAwait(false), JsonOptions)
            ?? throw new InvalidDataException("Missing Marketplace document.");

    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private void Write(string path, byte[] bytes, CancellationToken token) => WithWriter(() =>
    {
        EnsureDirectory(Path.GetDirectoryName(path)!);
        AtomicJsonFile.ReplaceUnderLease(path, bytes, null, token);
    }, token);

    private void WithWriter(Action action, CancellationToken token)
    {
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter(token);
        lease.RunStoreWrite(admission, () =>
        {
            token.ThrowIfCancellationRequested();
            lease.EnsureDirectoryIdentity();
            action();
            return true;
        });
    }

    private void EnsureDirectory(string directory)
    {
        CreatePrivateDirectory(_root);
        if (directory != _root)
        {
            string parent = Path.GetDirectoryName(directory)!;
            if (parent != _root) CreatePrivateDirectory(parent);
            CreatePrivateDirectory(directory);
        }
    }

    private static void CreatePrivateDirectory(string directory)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        RequireRealDirectory(directory);
    }

    private static bool IsRealDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static void RequireRealDirectory(string directory)
    {
        if (!IsRealDirectory(directory)) throw new InvalidDataException("Marketplace storage requires a real directory.");
    }
}
