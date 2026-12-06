# Moebooru fixtures

These files are synthetic and hand-written for the offline Moebooru plugin tests.
They contain no copied real post data: ids, tags, hashes and addresses are invented
(the md5 values are simple patterns, the "source" values use the reserved
`.invalid` top-level domain). No test or fixture contacts a booru site.

They mirror only the public field names of Moebooru's JSON post representation
that the plugin reads (from the public API help page and the Moebooru source
`Post#api_attributes`): `id`, `tags` (flat, space separated), `created_at` (Unix
seconds), `score`, `rating` (`s`, `q`, `e`), `status`, `source`, `md5`, `file_size`,
`file_ext`, `width`, `height`, `file_url`, `sample_url`, `preview_url`. The
enveloped form is the `api_version=2&include_tags=1` answer: `posts` plus a `tags`
table of tag name to tag type name. The bare-array form is the version 1 answer.
Other field names (`jpeg_url`, `frames`, `new_object`, `pools`, ...) exist to prove
that unknown fields are ignored. The media host names in the fixtures are the ones the
plugin declares; they are reconstructed from public knowledge, not recorded.

| File | Purpose |
| --- | --- |
| `search-yandere.json` | enveloped page of three yande.re posts, newest first: full post with sample, sample equal to original, post with tags missing from the type table |
| `search-konachan-v1.json` | bare array with accepted konachan.com and rejected konachan.net URLs, no tag types |
| `search-cursor.json` | a full page of two posts below an `id:<1000` cursor, descending ids |
| `search-empty.json` | empty enveloped page |
| `search-unordered.json` | ascending ids, which break the declared descending order |
| `post-normal.json` | single post (`status` flagged) as `id:<N>` answers it |
| `post-deleted.json` | `status` deleted: no file address, size and hash kept |
| `post-null-fields.json` | every field null, empty tag string, no tag table |
| `post-unknown-fields.json` | extra scalar, object and array fields, empty `pools`/`votes` |
| `post-non-cdn-url.json` | media addresses off the declared hosts (plain http, look-alike host, foreign host) |
| `post-bad-md5.json` | invalid md5 hex |
| `post-missing-id.json` | one post without an id inside the list |
| `html-challenge.html` | an HTML page instead of JSON |
| `malformed-json.json` | truncated JSON |
| `wrong-shape.json` | an envelope whose `posts` field is an object |
| `duplicate-ids.json` | a repeated post ID in one page |
| `error-envelope.json` | a provider error carrying an empty list |
| `too-many-posts.json` | four posts (descending ids) for a request limit of three |
| `search-tag-categories.json` | three posts separating grouped type-table categories (`artist`, `circle`, `copyright`, `character`, `general`, `faults`, unknown `style`, unlisted), empty `tags`, and missing/null `tags` |
