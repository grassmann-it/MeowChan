# Booru source contract for MeowChan 1.2

An `IBooruSourcePlugin` declares each post-search source in `Describe()`.
Use `SourceDescription.BooruProfile` for its endpoint and query rules. The
optional init-only property is omitted from JSON when absent, preserving the
declaration of existing plugins. MeowChan 1.1.x shipped typed Booru search
and post reads for Danbooru. MeowChan 1.2 also accepts profiles for other
enabled sources.

| Field | Meaning | Host rule |
| --- | --- | --- |
| Source id | the existing `SourceDescription.SourceId` | binds each operation to its source and instance |
| `Endpoints` | exactly one `Search` and one `Post` endpoint: exact absolute path (a post endpoint may name `{post}` once) and its declared query parameters | a request must match one endpoint; undeclared, duplicate or missing required parameters are refused |
| Parameter kinds | `Fixed` (exact value), `TagQuery`, `PageNumber` (1-based), `PageIndex` (0-based), `PageOrBeforeCursor` (`n` or `b<id>`), `Limit`, `PostId`, `PostIdTag` (e.g. `id:42`), `RecordOffset` (zero-based offset) | every value is checked against its kind before the request is sent |
| `Query` (tag syntax) | `MaximumTagTerms` (1–8), the source's `rating:` values, whether `-tag` exclusions are allowed, optional cursor term prefix (for example `id:<`) | literal tags only (letters, digits, marks, `_ - .`), at most one rating term, no other meta terms, no boolean or grouped expressions; the cursor term is accepted only in the outgoing request, never from the user |
| `TagCategories` | categories the provider may report (informational profile metadata; emitted `BooruTag.Category` values follow the actual response and use `Unknown` when uncategorized) | informational only; mapping stays in the plugin and changing it alters the serialized declaration |
| `Ratings` | provider ratings the source uses | informational for filters |
| `MaximumPage`, `MaximumLimit` | provider paging limits | the host allows page numbers up to 1000 and at most 20 posts per page; a profile can lower either limit |
| `Authentication` | `None` only | plugin requests are anonymous; the host handles any account under the separate descriptor below |
| `MinimumRequestSpacingMilliseconds` | provider's requested spacing between request starts | never below the host floor of 1 s; subject to the host’s source and provider pacing rules |

`SdkValidation.ValidateBooruProfile(source)` checks a profile on its own;
description validation checks every declared profile. A decimal-ordered source
must declare how a before-id cursor is sent (`PageOrBeforeCursor` or a cursor
prefix), and not both. For that post order, IDs and before-ID cursors use
1–18 ASCII decimal digits with no leading zero. A `StableOrdinal` source may return
opaque IDs in search results. The host’s typed HTTP single-post routes
currently accept canonical decimal IDs of 1–18 digits.

In MeowChan 1.1.x, the Desktop composed only Danbooru, and its Booru metadata
transport accepted only Danbooru requests. A caller using the host service
directly could still invoke a third-party worker that answered offline. In
1.2 a third-party source needs a valid endpoint profile before the host service
invokes that worker.

### Security properties

- The profile never widens access: the metadata host must still be one of the
  source's declared and consented `HttpHosts`; the profile only narrows paths and
  parameters on those hosts. Scheme, port, user info, fragments, redirects,
  `Authorization`/`Cookie` headers and the 20-send/120-second job budget are
  unchanged.
- Apart from the host-defined Danbooru profile, the host requires a valid
  profile before it will send a metadata request.
- A changed profile changes the source's serialized declaration, so bundled
  candidate migration treats it like any other declaration change (no silent
  narrowing shortcut); consent review is unchanged.
- **Danbooru keeps its host-owned profile.** For the source id `danbooru` the host
  always enforces its built-in profile (`BooruEndpointPolicy.Danbooru`) and its
  own `DanbooruTagQuery` syntax. The official adapter already submits the full
  search shape, so its declaration and existing consent continue to apply.
- The worker's HTTP service is bound to its active typed search or post call.
  The host reconstructs the URI from the source, endpoint, query, page or
  cursor, limit and post ID. The canonical origin is the metadata host of
  `BaseUri`, or the sole declared metadata host when it serves a separate API.
  A worker must submit the corresponding GET and cannot use a sibling or
  ordinary metadata route during the call. Same-scope continuation uses the
  last validated cursor for that source and normalized query. The host may
  supply the initial cursor when a watcher resumes from persisted state.
- Search profiles declare a limit. Requests carry the declared mode and
  target parameters, and numeric values use canonical ASCII decimal. The
  lower-level Danbooru transport retains its legacy allowlist for host callers.
- The host supplies HTTP authority from the checked URI and applies conditional
  ETags through the typed header collection. Supply an ETag through one input.
  When an `If-Modified-Since` header and `SourceValidators.LastModified` carry the
  same canonical HTTP date, the host sends that date once. Conflicting dates
  and malformed inputs are rejected before transport.

## Tag categories

The published `BooruTagCategory` enum values are fixed (`Unknown = 0`, `General = 1`, `Artist = 2`, `Copyright = 3`, `Character = 4`, `Meta = 5`) and never change. Official Booru adapters separate four tag-category states instead of inventing a synthetic `General` fallback:

- **Grouped:** The provider sends explicit category fields or a tag-type lookup table. Mapped tags keep their reported category (`Artist`, `Copyright`, `Character`, `General`, `Meta`).
- **Flat:** The provider sends uncategorized tag strings (flat arrays, flat DAPI tag strings, or an ungrouped fallback list). Adapters emit `BooruTagCategory.Unknown` rather than `General`, and do not guess categories from prefixes unless the provider defines an explicit namespace rule.
- **Missing:** The tag field is absent, `null`, has no observed tag lists (for example an empty grouped object `{}` or null-only category fields), or carries duplicate conflicting `tags` fields. `BooruFieldPresence.Tags` stays unset and `Tags` stays `null`, distinct from an observed empty tag list (`Fields` includes `Tags` and `Tags` is empty).
- **Unknown category:** Unrecognized category buckets or unmapped/conflicting type-table entries are preserved as `BooruTagCategory.Unknown` rather than silently dropped or relabeled as `General`.

| Adapter | Grouped | Flat | Missing vs. empty | Unknown categories & special rules |
| --- | --- | --- | --- | --- |
| Danbooru / AIBooru (`danbooru`, `aibooru`) | `tag_string_{artist,copyright,character,general,meta}` read first | Extra names from `tag_string` emit `Unknown` | Missing all six fields leaves `Tags` unset; observed empty fields emit `[]` | Unmapped fallback names stay `Unknown` |
| e621 / e926 (`e621`, `e926`) | `tags` object maps `artist`, `copyright`, `character`, `general`/`species`/`lore` (`General`), `meta`; omits retired `invalid` | Flat `tags` array emits `Unknown` | Absent, `null`, `{}`, null-only grouped fields, or duplicate `tags` fields leave `Tags` unset; `[]`, `{"general":[]}`, or `{"invalid":[...]}` emit `[]` | Unrecognized array buckets (for example `contributor`) emit `Unknown`; non-array keys are ignored. Outgoing requests keep the standard verified endpoint shape; an extended response mode is only enabled after explicit upstream contract verification and profile/consent review |
| Moebooru (`yandere`, `konachan`) | Envelope `tags` type table maps `general`, `artist`/`circle` (`Artist`), `copyright`, `character`, `faults` (`Meta`) | Without a type table, flat `tags` emit `Unknown` | Missing, `null`, or duplicate post `tags` leaves `Tags` unset; empty `tags` emits `[]` | Unmapped values (such as `style`), conflicting duplicate type-table keys, or duplicate envelope `tags` tables fall back to `Unknown` |
| Gelbooru 0.2 (`safebooruorg`, `gelbooru`) | None on DAPI post responses | Flat DAPI `tags` emit `Unknown` without prefix guessing | Missing `tags` leaves `Tags` unset; empty `tags` emits `[]` | Never issues per-tag `s=tag` requests. Shipped `BooruProfile.TagCategories` stays unchanged for bundled declaration compatibility |
| Philomena (`derpibooru`) | Non-empty `artist:` namespace (requiring non-whitespace characters after the prefix) maps to `Artist` and retains `artist:` in `BooruTag.Name` | Flat tags and other namespaces (`oc:`, `character:`, `species:`, …) emit `Unknown` | Missing or `null` `tags` on visible images fails closed as `malformed` (rating depends on tags); empty `tags` emits `[]` | Whitespace-only `artist:` values (for example `"artist:   "`) map to `Unknown` |
| Szurubooru (editable template) | None | Flat tags emit `Unknown` | Missing `tags` leaves `Tags` unset; empty `tags` emits `[]` | Instance-specific mapping stays outside the shipped bundles |

### Tag-category operational invariants

- **No per-tag requests:** Every search page and single-post read issues at most one HTTP GET through the host-bound `IHostHttp`; adapters never resolve tag categories via additional per-tag endpoints.
- **No retroactive reclassification:** Already persisted catalog records retain their stored tag categories unchanged on read (including historical Gelbooru, Safebooru, or e621 `General` entries). Opening a profile never rewrites catalog files, starts background jobs, makes network requests, or reads media files.
- **Existing bounds and performance:** SDK validation caps remain unchanged (at most 4,096 tags per post, 256 UTF-8 bytes per tag name without whitespace or control characters, `SdkLimits.MaximumMetadataBytes` = 8 MiB, 1–8 query terms, page/limit ceilings, and >= 1 s request spacing).
- **Language-neutral contracts:** Stored source IDs, provider tag names, and `BooruTagCategory` enum values remain language-neutral; the Desktop localizes all six category labels (`booru.tagCategory.*` / `booru.ui.tagCategory.*`) across all 12 supported languages (EN, DE, ES, FR, RU, zh-Hans, JA, KO, pt-BR, CS, IT, PL).

## Desktop and media

The workbench uses the source and instance selected in the tab. Watchers retain
their own source binding. The host checks returned metadata and media URLs
before using them. Originals must use an `OriginalMedia` host. Samples and previews
must use a `PreviewMedia` host. The catalog, original queue and local file paths belong to the
host. [Source and instance identity](../development/booru-source-identity-1.2.0.md)

## Accounts

SDK 1.2 sources can set `SourceDescription.Account` to declare account fields,
the authentication scheme and the supported operations. The host obtains the
user’s consent for interactive use or separately for a watcher. It applies
the credential to the verified canonical HTTPS metadata request for that
source and instance. Plugins receive the field declarations and submit the
ordinary credential-free URL. Media requests use their own host grants.

Danbooru and e621/e926 declare optional Basic authentication. Gelbooru.com
requires query credentials, and Derpibooru declares an optional query key.
The host supplies these values after checking the typed route. Store account
data through the host’s account UI. [Official source and account details](../../plugins/Official/README.md)
