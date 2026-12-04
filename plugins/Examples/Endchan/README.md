# Endchan source plugin

`Endchan.cs` is the complete editable SDK-only plugin. The separately built
`MeowChan.Plugin.Endchan.dll` uses the same plugin ID `meowchan.source.endchan`
and source ID `endchan`. Use the existing plugin candidate-selection workflow
when both forms are present. No resources or private parser assembly are needed.
The project references only `MeowChan.PluginSdk`; it does not extend SDK or Core.

The example exposes thread reading, known-board catalogs, post capture and
original-media metadata. Canonical URLs use `https://endchan.net/{board}/` and
`https://endchan.net/{board}/res/{thread}.html`. Matching `.org` URLs are aliases
that normalize to `.net`; metadata and media declarations admit only `.net`.
`https://magrathea.endchan.net/{board}/`, `.../{board}/catalog.html` and
`.../{board}/thread/{thread}.html` are aliases too and normalize to the same
`.net` board and thread URLs (see "magrathea.endchan.net" below).
Board IDs preserve case and accept ASCII letters, digits and underscores;
thread IDs are decimal strings without numeric conversion. Merged `+` boards,
`.gg`, `eu.*`, `www`, preview loading and global board discovery are unsupported.

Metadata uses one host-managed GET to `/{board}/catalog.json` or
`/{board}/res/{thread}.json`. The host owns pacing, retries and cancellation.
Catalogs are conservatively incomplete, accept no pagination, expose `postCount`
as replies and do not mislabel reply-only `fileCount` as total attachments.
The OP uses `threadId`, replies use `postId`; poster `id` is ignored. Ordered
`files` produce stable `<postId>-<position>` identities independently of paths
or original names. Only flat same-origin `/.media/` original paths are accepted.
Hash-looking filenames are not treated as checksums. Thumbnails are not loaded.

Missing fields remain absent; explicit null text does not fall back to another
field, and explicit empty `files` differs from omitted `files`. Partial responses
do not claim post/media deletion. Only the exact requested thread JSON endpoint's
404 yields NotFound; 410, lock flags, catalog omissions, malformed payloads and
other errors do not imply thread end. All snapshots remain Active: no verified
Endchan archive signal exists, including any unexpected `archived` property.
304 requires an accepted snapshot plus HTTP validator and retains that baseline.
Payload validators are accepted only after SDK validation of a valid snapshot.

Evidence collected on 2026-10-24 comprises eight bounded public metadata or
documentation GETs, 262335 received bytes, no retries, authentication, redirect
following or original/thumbnail download. The adapter uses `.net` as its
canonical host: `.org` served identical thread bytes
directly, not a canonical redirect. The operator-linked fork documentation does
not establish the deployed server revision. No upstream implementation code was
copied; this file adapts this repository's Kohlchan example.

`EndchanPluginTests` and `Fixtures/endchan-*.json` contain invented fixtures,
including documented multifile shape, duplicate filenames, partial observations,
nonterminal flags and failure/validator boundaries. Their invented `size` fields
are metadata parser inputs, not real image sizes or live media evidence. Runtime
parser, SDK-free compilation and production download/archive acceptance are
separate checks; bounded live metadata alone does not establish those outcomes.

## magrathea.endchan.net

magrathea.endchan.net is a lynxphp frontend (backend `https://magrathea.endchan.net:8443/`)
over the same Endchan data, so its links are aliases of the `.net` resources and
not a separate source, archive or deduplication key. Evidence from 2026-12-04,
about 25 bounded public GETs with a browser User-Agent, no retries or authentication:

- The catalogs of `b`, `bb`, `cumg`, `nido`, `polru` and `rapport` list exactly
  the same thread numbers on both hosts (`b`: also identical reply counts).
- Threads `kanojo/177285`, `rus/136699` and `b/81959` use the same post numbers
  and the same `/.media/<md5>-<mime>.<ext>` original names; magrathea's backend
  lagged at most one new reply behind endchan.net.
- One original fetched from `endchan.net/.media/` and `magrathea.endchan.net:8443/.media/`
  had identical bytes (MD5 equal to the file name). Port 443 of magrathea does not serve `/.media/`.
- Link forms: board `/{board}/`, catalog `/{board}/catalog.html`, thread
  `/{board}/thread/{thread}.html#{post}`, page `/{board}/page/{n}` (not accepted).
  magrathea has no LynxChan `/{board}/res/{thread}.json`; its backend offers
  lynxphp JSON (`/opt/boards.json`, `/opt/{board}/catalog.json`,
  `/opt/{board}/thread/{thread}.json`). The plugin does not use it: metadata and
  originals stay on endchan.net, and the host accepts original media only on
  default ports.

If magrathea ever serves threads or files that endchan.net does not, an alias
thread read reports the endchan.net result (for example NotFound); a separate
magrathea source would then be required.

## Experimental maturity and source permission

This source declares `SourceMaturity.Experimental`. This marks limited confidence
in provider observations; it grants no access and disables no integrity checks.
Accepting provider size or MD5 discrepancies requires an explicit one-time opt-in
for this source in each profile; missing permission means false. Files matching
provider expectations work without this mismatch permission. Manage the permission
on Sources, separately from plugin installation/activation and this maturity label.
Plugin settings do not grant permission. Provider SHA256, transport completeness,
stage/local SHA256, actual byte limits and filter limits remain strict.

Provider size and any supplied checksum remain unchanged as Expected metadata.
The host owns actual downloaded length/hashes, transport limits, local verification
and any separately approved mismatch policy. Experimental does not mean an
HTTP200 body matched provider size/hash, nor that a previous failed live case is
now successful.

LIVE03 original33534 bytes vs API33552 bytes; no independent identity/no-auto-decompression diagnostic in that historical observation.

Operator-linked fork copies input size/hash into file metadata. A stripping/reencode cause is NOT established in these inspected fork modules; do not transfer general LynxChan findings.
The provider's deployed historical version/settings are not bound to this review;
the API values are not universally reclassified as upload metadata. No
per-format size adjustment, checksum removal, or hash inferred
from an original basename is applied.
