# Dobrochan Refuge

The experimental source `dobrochan` ships in the `meowchan.source.vichan` family
in MeowChan 1.2. Its single declared network host is `rf.dobrochan.net` for JSON
metadata and original media. The per-site switch is available in **Plugins →
Sources** and is preselected in new-profile source selection. Existing profiles use their
saved choice or their profile's bundled-default policy. Approving a replacement
vichan bundle can require the normal bundled-build review because this adds a
source and host. Dobrochan uses strict provider size and MD5 checks.

## Public evidence on 2026-12-02

- The operator FAQ credits **Tinyboard + vichan 5.1.4** in its footer, links the
  read-only vichan JSON API and explains that thread retention depends on
  space. The FAQ also publishes board rules. The site's robots response was
  HTTP 200 and permits `/` for the wildcard group while listing disallowed
  crawler agents. No operator request quota or retention guarantee was found
  in those documents. [Operator FAQ](https://rf.dobrochan.net/vichan/d/res/1307.html) ·
  [Upstream API](https://github.com/vichan-devel/vichan-API) ·
  [Robots](https://rf.dobrochan.net/robots.txt)
- The board route `/vichan/d/` and thread route `/vichan/d/res/1307.html`
  returned HTTP 200. The corresponding `.json` returned a `posts` object and
  HTTP 200 with ETag and Last-Modified. An exact conditional request with its
  ETag returned 304. A nonexistent ID at the same JSON route returned 404.
  [Board](https://rf.dobrochan.net/vichan/d/) ·
  [FAQ thread JSON](https://rf.dobrochan.net/vichan/d/res/1307.json)
- `/vichan/d/catalog.json` returned HTTP 200 and six zero-based pages containing
  57 thread entries. The API publishes numeric IDs and counts. One other thread
  confirmed an OP with primary `tim`/`ext` and two ordered `extra_files`.
  The HTML original hrefs matched `/vichan/d/src/{tim}{ext}`, including the
  `-0`, `-1` and `-2` token suffixes. Header-only requests to those three
  originals and the FAQ attachment returned HTTP 200 and lengths matching
  `fsize`. Observed digests decoded to 16 bytes. No original body or live hash
  was checked in these compatibility requests.
  [Catalog JSON](https://rf.dobrochan.net/vichan/d/catalog.json) ·
  [Multi-file thread JSON](https://rf.dobrochan.net/vichan/d/res/2609.json)
- The sampled JSON contained no deleted-file slots. The vichan 5.1.5 source
  marks a removed filename as `deleted` and splits it at the last dot when
  emitting the API fields. This produces `tim: ""` and `ext: "deleted"`.
  Dobrochan accepts that upstream marker in its original slot without a media
  URL. The deletion check uses a synthetic fixture. Live deletion behavior of
  the deployed fork remains unverified.
  [Upstream deletion](https://github.com/vichan-devel/vichan/blob/f926d6c3995d97cbfa32c6dc7b36d36aa2b7c591/inc/functions.php#L1157-L1159) ·
  [Upstream API translation](https://github.com/vichan-devel/vichan/blob/f926d6c3995d97cbfa32c6dc7b36d36aa2b7c591/inc/api.php#L90-L95)

## Routes and limits

In **Downloads → Add**, enter a board URL such as `https://rf.dobrochan.net/vichan/d/`
or a single thread URL such as `https://rf.dobrochan.net/vichan/d/res/1307.html`.
For manually entered thread URLs, MeowChan removes leading zeroes from the
decimal ID before contacting the canonical JSON endpoint. Provider IDs in
metadata are not rewritten.
The catalog is a partial observation. Thread state comes from the requested
thread JSON endpoint. Board discovery, historical archives, previews, posting
and login are outside the adapter's scope.

Tests use the synthetic
[thread](../../../../../tests/MeowChan.ExamplePlugins.Tests/Fixtures/dobrochan-thread.json)
and [catalog](../../../../../tests/MeowChan.ExamplePlugins.Tests/Fixtures/dobrochan-catalog.json)
fixtures. They contain invented identities, text and metadata.
