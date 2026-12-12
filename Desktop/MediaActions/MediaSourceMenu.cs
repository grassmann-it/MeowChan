using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.Desktop.MediaActions;

/// <summary>The original link and the tags of the same frozen media target.</summary>
internal sealed record MediaSourceMenuData(string? Url, IEnumerable<string>? Tags, string? Md5 = null)
{
    internal static MediaSourceMenuData ForProvider(string postId, BooruPostClaim? post, string? savedOriginal = null) =>
        ForProvider(BooruPostKey.FromLegacy(BooruMediaIdentity.Source, postId), post, savedOriginal);

    internal static MediaSourceMenuData ForProvider(BooruPostKey identity, BooruPostClaim? post, string? savedOriginal = null)
    {
        // Null means the catalog refused the post (blocked, pending fence, unreadable or not loaded).
        // Never fall back to a saved CDN/source URL or synthesize a provider post address for it.
        if (post is null) return new(null, null);
        bool withdrawn = post.IsDeleted || post.IsBanned;
        string? original = withdrawn ? null : post.Media.FirstOrDefault(media => media.Role == BooruPostClaimMediaRole.Original)?.Url;
        return new(MediaSourceMenu.PublicUrl(original) ?? MediaSourceMenu.PublicUrl(withdrawn ? null : savedOriginal)
            ?? MediaSourceMenu.PublicUrl(BooruMediaIdentity.PostUrl(identity, post.PostUrl)?.AbsoluteUri),
            post.Fields.HasFlag(BooruPostClaimPresence.Tags) == true ? post.Tags.Select(tag => tag.Name) : null);
    }
}

internal static class MediaSourceMenu
{
    internal const string SearchId = "media.menu.reverseSearch";
    internal const string CopyId = "media.copy-booru-tags";
    internal const string Md5Id = "media.menu.md5";
    internal const string CopyMd5Id = "media.copy-md5";

    // Service names are trademarks. These are browser URLs and are only passed to the launcher on invocation.
    private static readonly (string Id, string Name, string Address)[] Providers =
    [
        (SearchId + ".saucenao", "SauceNAO", "https://saucenao.com/search.php?url="),
        (SearchId + ".iqdb", "IQDB", "https://iqdb.org/?url="),
        (SearchId + ".lens", "Google Lens", "https://lens.google.com/uploadbyurl?url="),
    ];

    internal static void AddTo(ContextMenuBuilder menu, MediaSourceMenuData data, Func<bool> current,
        Func<string, Task> copy, Func<string, Task>? open = null, Func<Task<string?>>? readOriginal = null, string? blocked = null,
        BooruMd5Lookup? lookup = null, Func<Task<string?>>? readMd5 = null, bool includeTagCopy = true)
    {
        string? source = blocked == null ? PublicUrl(data.Url) : null;
        string? digest = blocked == null ? BooruMd5Lookup.Query(data.Md5) : null;
        bool pendingUrl = source == null && blocked == null && readOriginal != null;
        bool pendingDigest = digest == null && blocked == null && readMd5 != null;
        string tip = Texts.T("media.menu.reverseSearch.hint");
        string noUrl = Texts.T("media.menu.reverseSearch.noUrl");
        string loading = Texts.T("reader.sidebar.loading");
        Lazy<Task<string?>>? original = pendingUrl ? new(readOriginal!) : null;
        Lazy<Task<string?>>? hash = pendingDigest ? new(readMd5!) : null;

        menu.Section().GroupHeading(SearchId, Texts.T(SearchId));
        foreach (var provider in Providers)
        {
            menu.Item(provider.Id, provider.Name, () =>
            {
                if (current() && source != null)
                    OpenActions.Start(() => (open ?? ExternalLauncher.OpenAsync)(provider.Address + Uri.EscapeDataString(source)), "media.sourceMenu");
            }, availableWhen: () => current() && source != null, reason: blocked ?? (pendingUrl ? loading : noUrl),
                icon: "external-link", tooltip: tip);
            if (original != null)
                menu.ConfigureRow(provider.Id, item => OnOpen(item, async token =>
                {
                    source = PublicUrl(await original.Value.WaitAsync(token));
                    if (!current() || token.IsCancellationRequested) return;
                    item.IsEnabled = source != null;
                    string detail = source != null ? tip : noUrl;
                    ToolTip.SetTip(item, detail);
                    AutomationProperties.SetHelpText(item, detail);
                }));
        }

        if (digest != null || hash != null)
        {
            menu.Item(CopyMd5Id, Texts.T(CopyMd5Id), () =>
            {
                if (current() && digest != null)
                    OpenActions.Start(() => copy(digest[4..]), "media.copy-md5");
            }, availableWhen: () => current() && digest != null, icon: "copy");
            RevealWhenResolved(CopyMd5Id);

            if (lookup != null)
            {
                // A zero digest has the same provider syntax as any resolved digest.
                var sources = lookup.Sources(digest ?? "md5:" + new string('0', 32)).ToArray();
                if (sources.Length > 0)
                {
                    menu.Section().GroupHeading(Md5Id, Texts.T(Md5Id));
                    RevealWhenResolved(Md5Id, heading: true);
                    foreach (BooruWorkbenchServices provider in sources)
                    {
                        string id = $"{Md5Id}.{provider.Search.ProviderId}.{provider.Search.InstanceId}";
                        menu.Item(id, Texts.T(Md5Id + ".source", provider.Search.ProviderName), () =>
                        {
                            if (current() && digest != null) OpenActions.Start(() => lookup.SearchAsync(provider, digest), "media.md5.lookup");
                        }, availableWhen: () => current() && digest != null, icon: "search");
                        RevealWhenResolved(id);
                    }
                }
            }
        }

        if (includeTagCopy)
        {
            string tags = TagText(data.Tags);
            menu.Command(CopyId, () =>
            {
                if (current()) OpenActions.Start(() => copy(tags), "media.sourceMenu");
            }, available: blocked == null && tags.Length > 0, reason: blocked ?? Texts.T("media.menu.copyBooruTags.empty"),
                showShortcut: false, availableWhen: () => blocked == null && tags.Length > 0 && current());
        }

        void RevealWhenResolved(string id, bool heading = false)
        {
            if (hash == null) return;
            menu.ConfigureRow(id, item =>
            {
                item.IsVisible = false;
                OnOpen(item, async token =>
                {
                    digest = BooruMd5Lookup.Query(await hash.Value.WaitAsync(token));
                    if (!current() || token.IsCancellationRequested || digest == null) return;
                    item.IsEnabled = !heading;
                    item.IsVisible = true;
                });
            });
        }
    }

    internal static IReadOnlyList<Control> Build(MediaSourceMenuData data, Func<bool> current, Control owner,
        Action<string>? copyFailed = null, Func<Task<string?>>? readOriginal = null, string? blocked = null,
        Func<Task<string?>>? readMd5 = null)
    {
        ContextMenuBuilder menu = new();
        AddTo(menu, data, current, text => MenuClipboard.CopyAsync(owner, text, copyFailed), readOriginal: readOriginal,
            blocked: blocked, lookup: MainWindow.Md5LookupFor(owner), readMd5: readMd5);
        return menu.ComposeItems();
    }

    private static readonly ConditionalWeakTable<MenuItem, Func<CancellationToken, Task>> Resolvers = new();

    private static void OnOpen(MenuItem row, Func<CancellationToken, Task> resolve) => Resolvers.Add(row, resolve);

    internal static bool HasResolver(MenuItem item) => Resolvers.TryGetValue(item, out _);

    internal static void ResolveOnOpen(ContextMenu menu)
    {
        var pending = MediaMenuBuilder.MenuItems(menu)
            .Select(row => Resolvers.TryGetValue(row, out var resolve) ? resolve : null).OfType<Func<CancellationToken, Task>>().ToArray();
        if (pending.Length == 0) return;
        menu.Opened += Opened;

        void Opened(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            menu.Opened -= Opened;
            OpenActions.Start(async () =>
            {
                using CancellationTokenSource lifetime = new();
                void Closed(object? _, Avalonia.Interactivity.RoutedEventArgs __) => lifetime.Cancel();
                menu.Closed += Closed;
                try { await Task.WhenAll(pending.Select(resolve => resolve(lifetime.Token))); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                finally { menu.Closed -= Closed; }
            }, "media.sourceMenu.resolve");
        }
    }

    internal static string TagText(IEnumerable<string>? tags) => tags == null ? string.Empty : string.Join(" ",
        tags.Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => string.Concat(tag.Trim().Select(character => char.IsWhiteSpace(character) ? '_' : character))));

    internal static IEnumerable<string>? OwnTags(PrivateTagStoreSnapshot? snapshot, MediaTagSubject? target) =>
        target == null ? null : snapshot?.TagsOf(target).Select(tag => tag.Name.Display);

    internal static string? Original(MediaAssetReference? asset) => asset?.Variant == "original" ? asset.SourceUrl : null;

    internal static string? Original(CapturedAttachment? attachment) => attachment?.Variant == "original" ? attachment.Url : null;

    internal static string? Md5(MediaAssetReference? asset, CapturedAttachment? attachment = null) =>
        asset is { Variant: "original", Md5.Length: > 0 } ? asset.Md5
            : attachment is { Variant: "original" } ? attachment.ExpectedMd5 : null;

    internal static BooruPostClaim? ReadProvider(BooruPostKey identity, Func<BooruCatalogSnapshot?>? read)
    {
        try { return read?.Invoke()?.VisiblePost(identity)?.Post; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return null;
        }
    }

    internal static async Task<string?> ReadOriginalAsync(MediaLibraryEntry entry,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest, CancellationToken cancellationToken) =>
        Original(await ReadAssetAsync(entry, openManifest, cancellationToken).ConfigureAwait(false));

    internal static async Task<MediaAssetReference?> ReadAssetAsync(MediaLibraryEntry entry,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest, CancellationToken cancellationToken)
    {
        if (entry is not { Directory: { } directory, AssetId: not null, Variant: "original" } || entry.FolderItemId != null) return null;
        try
        {
            MediaAssetSnapshot manifest = await openManifest(directory, cancellationToken).ConfigureAwait(false);
            return MediaTileThumbnails.Matching(manifest, entry);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Accept source metadata without resolving DNS and refuse local addresses and URL credentials.</summary>
    internal static string? PublicUrl(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? url) || url.Scheme is not ("http" or "https")
            || url.UserInfo.Length != 0 || url.IsLoopback || !Uri.IsWellFormedUriString(value, UriKind.Absolute)) return null;
        string host = url.IdnHost.TrimEnd('.');
        if (IPAddress.TryParse(host, out IPAddress? address)) return IsPublicAddress(address) ? url.AbsoluteUri : null;
        if (url.HostNameType != UriHostNameType.Dns || !host.Contains('.')) return null;
        string suffix = host[(host.LastIndexOf('.') + 1)..].ToLowerInvariant();
        return suffix is "localhost" or "local" or "internal" or "lan" or "home" or "corp" or "test" or "invalid" or "example" or "onion"
            || host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase) || host.Equals("home.arpa", StringComparison.OrdinalIgnoreCase)
            ? null : url.AbsoluteUri;
    }

    internal static bool IsPublicAddress(IPAddress address)
    {
        byte[] bytes = (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).GetAddressBytes();
        if (bytes.Length == 4)
        {
            return bytes[0] is > 0 and < 224 and not (10 or 127)
                && !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
                && !(bytes[0] == 169 && bytes[1] == 254)
                && !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                && !(bytes[0] == 192 && (bytes[1] == 168 || bytes[1] == 0 && bytes[2] is 0 or 2))
                && !(bytes[0] == 198 && (bytes[1] is 18 or 19 || bytes[1] == 51 && bytes[2] == 100))
                && !(bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113);
        }
        return (bytes[0] & 0xe0) == 0x20 && address.ScopeId == 0
            && !(bytes[0] == 0x20 && (bytes[1] == 2 || bytes[1] == 1 && (bytes[2] < 2 || bytes[2] == 0x0d && bytes[3] == 0xb8)))
            && !(bytes[0] == 0x3f && bytes[1] == 0xff);
    }
}
