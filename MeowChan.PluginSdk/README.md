# MeowChan.PluginSdk

Public .NET 10 source, image-filter and tagger contracts for MeowChan. The SDK is not
stable in 1.x; minor releases may change its public API. The SDK version is
independent of the product and the private worker protocol. The current SDK
version is `1.2.0`. The host accepts SDK `1.0.0`, `1.1.0` and `1.2.0`.
SDK 1.1.0 added Booru post search and declaration status. SDK 1.2.0 adds
declarative endpoint profiles and host-owned account metadata to post-search
sources. Omitting both properties preserves the earlier JSON shape.
Source-build fingerprints include the SDK and reference hashes.

A drop-in assembly has exactly one public, concrete `IPlugin` implementation
with a public parameterless constructor. `Describe()` returns passive data and
does not fetch sites or mutate host state. A plugin may implement independent
interfaces for board sources, Booru sources, image filters and taggers.
`IPluginSettingsValidator` optionally supplies domain errors after the host's
simple schema validation.

`PluginCallContext` supplies immutable active configuration and host-service
interfaces. Host HTTP is bounded metadata GET/HEAD with declared destinations,
redirect validation, allowed headers and shared pacing. The host owns media
acquisition, target paths, capture/merge, watches, retries, storage and grants.
Deferred results carry actual due times and do not mean an empty snapshot.

Research-only source bundles may use `PluginDeclarationStatus.Blocked` when a
source is intentionally shipped as metadata without a verified executable
route. A blocked declaration leaves sources, filters and taggers empty. The host
accepts it for startup and presentation only. This is
not a way to bypass capability validation or to ship a guessed endpoint.

Source IDs, plugin IDs, resource IDs and execution/configuration revisions are
separate values. Routes use exact hosts and `{board}`/`{thread}` path segments;
aliases, trailing slash, board case and optional inert title segments are
explicit. Returned thread URLs must be canonical for the supplied identity.
No provider callback, regex or synchronous IPC is needed for URL ownership.
Literal route text follows `System.Uri` normalization, including percent-encoded
unreserved characters. `AllowTrailingSlash` accepts both slash forms, even when
the template ends in `/`; an optional title goes before that trailing slash.
An identity cannot form a whole `.` or `..` path segment after substitution.
Dot identities remain usable with a literal prefix/suffix that preserves the
segment, and other opaque identity characters are escaped as data.

Posts use explicit field-presence flags: absence preserves previously captured
fields; a present empty/null value is distinguishable. Absent posts and catalog
entries never imply deletion or source end. Attachments carry stable identity,
variant and per-post position, support multiple files, and contain no paths.
A deletion marker without media identity refers to the previously captured
position. `StableOrdinal` sources keep their post order stable across partial
thread snapshots. For board/thread sources, `DecimalPostId` compares decimal
IDs by length and digits without integer conversion. The host distinguishes
plain text from HTML and sanitizes rendered HTML.

Thread results distinguish `Snapshot`, `Unchanged`, `NotFound`, `Deferred` and
`Failure`. An archived snapshot contains the final available posts; absence can
have no snapshot. Unchanged requires an accepted baseline. 403, malformed JSON,
timeout and worker failure are not thread-end signals.

## Booru post search (SDK 1.1.0)

`IBooruSourcePlugin` searches booru posts and reads one post. A source declares
`SourceCapabilities.PostSearch` with SDK `1.1.0` or `1.2.0`, at least one `Metadata` host
and no board/thread routes. It is never combined with `ThreadRead`,
`BoardCatalog` or `PostCapture`; booru posts are their own objects and never
fake boards or threads.

- Identity: `BooruPostId(SourceId, PostId)` is opaque and provider-defined; the
  same `PostId` on two sources stays two posts. A source that declares
  `PostOrderKind.DecimalPostId` promises more (see Cursor).
- Query: `BooruSearchRequest.Query` is the already host-validated provider query
  and never contains private tags. `Page` is 1-based (1..1000), `Limit` 1..100.
  A page echoes source, query and page, holds at most `Limit` posts with unique
  ids of the requested source, and `IsEnd` only says the provider reported no
  further page, not that the site was fully observed. An empty page with
  `IsEnd = false` means the provider listed nothing here without reporting the
  end; it carries no cursor.
- Order and cursor: `SourceDescription.PostOrder` is the switch. With
  `StableOrdinal` (the default) post-search ids stay opaque, pages promise no
  order and the host never sends a cursor. With `DecimalPostId`, IDs have
  1–18 ASCII digits and start with 1–9. Larger IDs were assigned later.
  Pages are strictly descending and the source serves before-ID cursors.
  A source with decimal IDs that cannot serve cursors keeps `StableOrdinal`.
  `BooruSearchRequest.BeforePostId` asks for the posts
  of the query with a lower id, newest first. A cursor request uses `Page = 1`
  (the cursor alone selects the position); the cursor is a post id the host
  received from the same source, and a cursor page lists only ids below it.
  `BooruSearchPage.NextBeforePostId` is the lowest id of the page: a
  decimal-ordered page names it whenever it is nonempty and not final, and a
  final or empty page has none. A source without decimal order neither
  receives nor offers a cursor. Validation codes: `cursor_unsupported`,
  `invalid_cursor`, `ambiguous_page`, `cursor_not_advanced`, `missing_cursor`,
  `end_with_cursor`, `invalid_order`. A cursor never appears in an issue text.
  `DecimalPostId` does not promise dense ids, creation-time order or that an
  older post never starts matching a query later. SDK 1.2 validation applies
  the 18-digit Booru limit to decimal-ordered IDs and their cursors, including
  declarations that specify SDK 1.1.0.
- Claims: ratings, scores, counts, tags, sizes, dimensions and MD5 (base64 of 16
  bytes) are provider claims. `Rating` is the provider's, never the user's.
  `SourceClaim` is the provider's free-text "source" and stays inert text.
  Tags keep the exact provider spelling (at most 4096 per post).
- Media roles: `Original`, `Sample` and `Preview` are never interchangeable and
  each appears at most once. A null `Url` means not offered or restricted. URLs
  are absolute https on a declared host: `OriginalMedia` for `Original`,
  `PreviewMedia` for `Sample` and `Preview`.
- Presence: `BooruFieldPresence` separates an absent field from a null or empty
  value; a supplied value without its flag is invalid.
- Results: `Snapshot`, `Deferred` and `Failure` (plus `NotFound` for a single
  post) are explicit; none implies an empty page. `NotFound` means a verified
  absence; its optional `HttpStatusCode` is 404 or 410 when given, and a plugin
  reports any status it cannot verify as absence as a `Failure`.
- Limits: metadata goes through `IHostHttp` only. Plugins add no retry loops and
  download no media; the host owns pacing, retries and the media queue.
- MeowChan 1.2 binds each enabled source to its own instance, endpoint profile
  and metadata origin. Danbooru retains its host-defined endpoint profile,
  including for older plugins. See the [Booru source contract](../docs/plugins/booru-source-contract.md).
- Evolution: a further positional record parameter or a new interface member
  is a binary or implementer break and needs a new SDK version with its own
  review; additive fields in 1.x come as init properties. `BooruFieldPresence.All`
  is not extended; set presence flags explicitly.

Filters receive the staged original's actual size/SHA-256, media/candidate
identity, revisions and an invocation-bound asset token. `IImageAssetReader`
returns at most 64 KiB per call. Match, NoMatch and technical omissions are
different outcomes; only the host can verify current revisions/grants and
commit those exact bytes. These contracts provide no filesystem or network
sandbox for trusted local C# code.

Use `SdkJson` for explicit result discriminators, bounded documents, required
constructor fields and optional future fields. Use `SdkValidation` against the
expected request/description before accepting any result. JSON parsing alone
does not validate identity, URL relationships, grants or resource limits.
Conflict validation reports duplicate source/plugin identities and overlapping
URL ownership; the host must resolve candidates explicitly.

The package has no Core, Avalonia, Roslyn or process-transport dependency. The
package-only example is in `samples/MeowChan.PluginSdk.Consumer`.

The [plugin author guide](../docs/plugins/README.md) covers installation, source and
filter implementation, settings/grants, optional hosting and validation. It links
the maintained Lainchan, Kohlchan and ImageDimensionsFilter source files rather
than duplicate documentation examples.

## Booru accounts (SDK 1.2.0)

Set the init-only `SourceDescription.Account` to declare an optional or required
account. Declare a separate source ID for each provider instance and put its
exact API host in the source's metadata hosts. The host selects the canonical
HTTPS metadata origin from the source description and checks each request
against the typed operation and its endpoint profile.

- `BooruAccountAccess` is `None`, `Optional` or `Required`. An omitted
  descriptor preserves anonymous behavior. A required source needs a matching
  grant before its host HTTP operations can start.
- `BooruAccountField` declares an ID, a field kind (`ApiKey`, `UserId` or
  `LoginName`), an English label or other default label, optional language-tagged
  translations, and whether the field is required when using an account.
- `Basic` takes a required `LoginName` plus a required `ApiKey`. `Query` takes
  a required `ApiKey` and any additional declared field kinds. Set each field's
  `QueryParameter` to the provider's exact name, for example `api_key` and
  `user_id`. Keep these names out of `BooruEndpoint.Parameters` and all URLs
  submitted by the plugin. The host binds and checks the ordinary endpoint
  before adding these query fields.
- Choose `Search`, `ReadPost` and/or `Watcher` in
  `BooruAccountOperations`. Search and single-post use share a consent action.
  Watchers require separate consent. The host runs a separate one-time test
  after explicit consent. Supply an HTTPS `HelpUri` for provider instructions.

Plugins receive neither account values nor account grants. Keep the account
declaration in `Describe()` and account values out of configuration, request
construction and provider diagnostics.

## Taggers (tagger contract 1.1.0, preview)

`ITaggerPlugin` proposes tags for a batch of media; it never writes tags. The
tagger contract has its own version (`TaggerContract.Version`, currently
`1.1.0`); contracts `1.0.0` and `1.1.0` are supported. A plugin with taggers
declares SDK `1.1.0` or `1.2.0`. Taggers are declared in
the init-only `PluginDescription.Taggers` (omitted from JSON when null), with
media kinds, MIME types, required models and settings of scope `Tagger`. Models
are installed data packs: a tagger never bundles or downloads one. A tagger is
offline unless it declares exact `Metadata` network hosts, and the host runs
such a tagger only after the user consented to that version and host list.
Bytes are read only through `context.Images` with the batch's asset tokens.
Results return raw confidences (between the requested floor and 1), optional
time ranges for video/animation and the model provenance; the host validates
them with `SdkValidation.ValidateTaggerResult` and keeps them as suggestions in
a review state. The local CPU image tagger runs in a plugin worker with a
verified adapter and installed model. Its HTTP service is disabled, and only
the current batch can read the supplied asset tokens.

### Host-computed fingerprints (tagger contract 1.1.0)

Opt in per tagger in `Describe()` by setting `TaggerDescription.RequestedHashes`,
for example `TaggerHashFields.Md5 | TaggerHashFields.OsHash`. Leave it unset for
the old wire shape and no extra reads. `OsHash` requires video support.

- `TaggerMediaInput.ContentMd5` (`contentMd5`): MD5 of the entire original file,
  as 32 lowercase hex digits. It is a lookup key (e.g. for Danbooru or e621),
  not an integrity check and not the Booru source DTO's base64 `ExpectedMd5`.
- `TaggerMediaInput.OsHash` (`osHash`): Stash-compatible OSHASH, exactly 16
  lowercase hex digits with leading zeroes (`%016x`). It is available only for
  video files larger than 8 bytes. The host adds the file length and the
  little-endian 64-bit words in the first and last 64 KiB, modulo 2^64. For a
  smaller video the window size is rounded down to a multiple of 8; the second
  window still ends at EOF. Overlaps count in both windows.

The host requires explicit session consent for the requested fields on the
active, verified execution revision. Fingerprint consent does not grant
network access; any network lookup also needs separate consent for the exact
declared metadata origins. Without a required grant the tagger is not invoked.
Unrequested or inapplicable fields are null and omitted from JSON. Hash reads
use the same verified reader, per-batch byte/read/concurrency limits and
deadline as token reads. If a requested, applicable hash cannot be read
within those limits, the batch fails before invocation. The host does not
persist the fingerprints or add them to Booru source requests; declarations
combining Booru post search with tagger fingerprints are rejected. TG-1 does
not add a lookup plugin, a network route or a Desktop consent prompt.

## Security

Credentials belong to the host. A plugin must not declare API keys, tokens,
passwords, cookies or session values as settings: setting values are stored as
plain text in the profile and are visible to the plugin, so they are not a
place for secrets. The official plugins are checked for this by
`tests/MeowChan.OfficialPlugins.Tests/NoSecretLikeSettingsTests.cs`.
