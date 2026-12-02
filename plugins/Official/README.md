# Official source plugins

Each plugin is maintained **in this repository** and consumes only .NET framework references plus
`MeowChan.PluginSdk`. The application package delivers the following prebuilt official bundles.

| Source | Plugin ID | Repository entry source | Delivered assembly | Editable source in package |
| --- | --- | --- | --- | --- |
| `4chan` | `meowchan.official.4chan` | `FourChan/FourChan.cs` | `MeowChan.Plugin.FourChan.dll` | No |
| `8kun` | `meowchan.official.8kun` | `EightKun/EightKun.cs` | `MeowChan.Plugin.EightKun.dll` | No |
| `danbooru`, `aibooru` | `meowchan.official.danbooru` | `Danbooru/Danbooru.cs` | `MeowChan.Plugin.Danbooru.dll` | No |
| `e621`, `e926` | `meowchan.official.e621` | `E621/E621.cs` | `MeowChan.Plugin.E621.dll` | No |
| `safebooruorg`, `gelbooru` | `meowchan.official.gelbooru02` | `Gelbooru02/Gelbooru02.cs` | `MeowChan.Plugin.Gelbooru02.dll` | No |
| `konachan`, `yandere` | `meowchan.official.moebooru` | `Moebooru/Moebooru.cs` | `MeowChan.Plugin.Moebooru.dll` | No |
| `derpibooru` | `meowchan.official.philomena` | `Philomena/Philomena.cs` | `MeowChan.Plugin.Philomena.dll` | No |

[`PluginDelivery.targets`](../../packaging/PluginDelivery.targets) allowlists
these projects for prebuilt delivery: each has a `.plugin.json` manifest under
`plugins/` and its assembly under `plugins/assemblies/`. Its separate editable
source allowlist copies the example/filter files and the
[Szurubooru instance template](Szurubooru/README.md) to `plugins/sources/`. The [complete inventory](../../docs/plugins/README.md#packaged-inventory)
is checked against [`package-plugins.py`](../../scripts/package-plugins.py).

4chan and 8kun are board/thread sources. The other official sources implement
`IBooruSourcePlugin` with the `PostSearch` capability.
They declare no URL routes and use the desktop Booru workbench. The Danbooru
bundle serves two fixed sources. Danbooru and AIBooru each use their own
metadata origin, media allowlist and optional Basic account. AIBooru uses
`aibooru.online` for searches and single-post reads and
`cdn.aibooru.download` over HTTPS for previews, gallery samples and originals.
The host shares pacing and HTTP 429 cooldowns across those AIBooru requests,
with at least one second between request starts. Basic account credentials
are sent only to `aibooru.online`. The source supports the before-ID cursor
and distinguishes General (`g`), Sensitive (`s`), Questionable (`q`) and
Explicit (`e`). With the General-only ceiling, the API search, watcher and
browser search link use `rating:g`. Cached media and watcher downloads
also require a matching `g` claim.

e621 and e926
each declare their own public metadata endpoint profile and share an original
media host. The host manages request pacing and original downloads; each Booru
original requires matching provider length and MD5.

Safebooru.org, Konachan and yande.re are anonymous sources that can be enabled
individually in Sources. Safebooru.org offers numbered DAPI pages and previews.
Its DAPI omits file length. Konachan and yande.re support numbered pages and
before-ID continuation for watchers. The host treats a Moebooru HTTP 421 like
HTTP 429 and observes the provider cooldown. Under Safe Only, Safebooru.org
requires `safe`, `general` or `g`, and Moebooru requires `s`.

Gelbooru.com starts disabled. Enable it under Sources and enter the API key and
numeric user ID in Settings → Sources / Accounts. Saving the account makes no
request. With neither grant, searches, single-post lookups and watcher checks
return an account approval message and send zero requests. The one-time account
test reports reachability. Foreground use and watcher use each need their own
approval. Remove access invalidates both immediately, including pending retries.

The host sends the two query fields only to the HTTPS Gelbooru.com post DAPI,
for an approved operation. Media requests use the product User-Agent and the
same provider pacing and cooldown as metadata. Safe Only accepts `g/general`.
`s/sensitive` is Sensitive. The DAPI omits file size, so originals lack the
integrity information required for queue admission.

Gelbooru watchers check saved searches while the app runs. The first page
establishes a baseline. Later checks use the default hourly schedule and read
up to five result pages per check, following descending IDs below the last ID
with `id:<N` and `pid=0`. After five pages an automatic catch-up resumes on
the next regular check. The watcher records new matches locally within the
content policy. The provider documents DAPI credentials and throttling. Its
terms specify personal use, restrict automated retrieval and indexing, and
prohibit ads and paywalls when using its API data or serving its media directly.
The terms do not explicitly address this bounded scheduled watcher mode.
[DAPI documentation](https://gelbooru.com/index.php?page=wiki&s=view&id=18780)
· [Terms of Service](https://gelbooru.com/tos.php)

Derpibooru ships enabled in new setups. Guest requests honor the site's default
filter. Approving an optional API key under Sources / Accounts enables the account
filter for searches and single images. MeowChan applies its own rating and tag
rules to either result. Safe Only requires an unambiguous `safe` tag.

Enter simple space-separated search terms such as `rainbow_dash -comic rating:safe`.
Underscores let MeowChan keep multiword tags together in its search and blacklist.
Derpibooru uses numbered pages, with at most 50 results per API page and a local
cap of 200 pages. The result views show artist credits and the provided original
source link alongside previews. The API reports file size and SHA-512. MeowChan
requires a provider MD5 as well as file size to queue an original.

The host paces requests one second apart across metadata and media, honors
freshness headers, and respects HTTP 429 and Retry-After. Saved Derpibooru tabs
keep their source and search input. Refresh a restored tab to fetch its results.
A 501 HTML challenge
pauses requests for at least five seconds. The documented empty 500 response
pauses them for at least fifteen minutes. [Philomena OpenAPI](https://raw.githubusercontent.com/derpibooru/philomena/master/openapi.yaml)

The 4chan/8kun board routes declare ASCII word identifiers and their thread
routes declare decimal identifiers, matching the legacy URL grammar without worker IPC.

Both have a public parameterless entry point (`FourChanPlugin` / `EightKunPlugin`
in `MeowChan.OfficialSources.FourChan` / `.EightKun`). Descriptions are static,
have an empty version-1 settings schema, and declare catalog, thread, post and
original-media metadata capabilities. Describe performs no network access.

Plugins make metadata requests only through `IHostHttp`, never retry, and do
not fetch media, choose paths, write captures or change watch generations.

## Authoring and local builds

For a single-file source candidate, obtain the desired entry file from a matching
repository checkout; it is not shipped beside the official assembly. Copy that
complete `.cs` file directly to the active profile's plugin directory (opened
with **Open plugin folder**), edit the copy and use **Build and test** under
**Developer details**. The delivered compiler needs no installed developer SDK,
`#load`, NuGet restore, project evaluation, generated sources or auxiliary files.
See [install, test and select a source candidate](../../docs/plugins/using-plugins.md#install-a-source-file).

Philomena uses its project to compile the adapter, image parser and shared Derpibooru rules together.

For a project/assembly build, use the SDK pinned by the repository's
`global.json`. From the repository root, for example, with `NUGET_PACKAGES`
pointing to a populated local package cache:

```sh
dotnet restore plugins/Official/FourChan/MeowChan.Plugin.FourChan.csproj --locked-mode --source "$NUGET_PACKAGES" -p:NuGetAudit=false -m:1 -p:UseSharedCompilation=false
dotnet build plugins/Official/FourChan/MeowChan.Plugin.FourChan.csproj -c Release --no-restore -m:1 -p:UseSharedCompilation=false
```

Substitute another official plugin project path to build that entry. This
builds an assembly, not an installed bundle: a loose DLL alone is not installable.
Repository desktop delivery generates the matching manifests; separately
packaged candidates must follow the [verified bundle contract](../../docs/plugins/hosting-and-resources.md#prebuilt-bundles).
Do not overwrite a delivered assembly without regenerating its manifest hashes.

A modified official source retains its identity. Selecting it against the
bundled candidate follows the host's explicit conflict-selection and next-start
activation workflow. Merely copying, editing, building or testing does not
activate it; explicitly select **Use this build next start** and restart.

## Shared parser and library integration

The framework-only parser is inside the same file as its SDK adapter.
`LibraryParsing.targets` is imported by `libmeowchan.csproj`. It links the
4chan/8kun files with `MEOWCHAN_CORE`: the SDK adapters are excluded and direct
library providers call the identical parser. No SDK/runtime/compiler reference is added
to libmeowchan. There is no copied or separately generated library parser.
The 0.9 library classes retain metadata name lookup, request policy, downloads,
paths, legacy media paths, watch state and archival lifecycle ownership.

The Desktop project excludes `plugins/**/*.cs` from recursive compile items.
Delivery builds the allowlisted projects and ships their verified prebuilt
bundles, not the official editable sources. The worker supplies the SDK assembly.
Source filenames/assembly filenames do not become source IDs or archive/export
identities.

## Preserved 4chan/8kun semantics

- `4chan` retains `boards.4chan.org` and `boards.4channel.org`, catalog aliases,
  lowercased board IDs and optional thread title segments. Metadata is fetched
  from `a.4cdn.org`, original URLs point at `i.4cdn.org`.
- `8kun` retains `8kun.top`, `catalog`, `catalog.html`, `index.html`,
  `/res/{thread}.html`, and `nerv.8kun.top/file_store/` media URLs.
- Thread HTTP404 is terminal without fabricated posts. HTTP304 requires an
  accepted snapshot and known validator; it never returns an empty snapshot.
  HTTP206/403/410/429/5xx do not become thread-end signals. Host deferred and
  failure responses pass through unchanged; the plugin adds no retry policy.
- A 4chan archived flag includes the final posts. 8kun locked/archived flags
  remain active, matching the established library end-signal policy.
- Subject/name HTML entities are decoded; comment content stays inert HTML.
  Missing, null and empty fields remain distinguishable. Decimal post identity
  orders partial snapshots. 8kun extra files retain positions starting at 1,
  original media IDs and deleted attachment markers.
- Malformed media timestamps or replies without a post ID reject the whole
  response; no attachment is silently dropped from an otherwise successful
  final snapshot. Leading UTF-8 BOMs are accepted like the library reader.
- Catalog omission does not signal the end of a thread. Catalogs are complete
  multi-page API observations; explicit cursors/pages are unsupported.

## Verification

`tests/MeowChan.OfficialPlugins.Tests` supplies synthetic fixture HTTP responses
and compares plugin DTOs with actual libmeowchan archive captures and catalog
results. It checks shared parser parity, response states, 304 validators,
4chan archive versus 8kun lock, extra attachments, empty/missing fields,
cancellation, malformed/oversized bodies and SDK-only entry assemblies.
Fixture provenance is documented alongside the JSON files. No live board crawl
is needed or performed.
