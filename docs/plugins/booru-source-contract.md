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
| `TagCategories` | categories the provider reports (empty = none, e.g. Gelbooru lists) | informational for the UI; mapping stays in the plugin |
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
