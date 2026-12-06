# Gelbooru 0.2 family fixtures

These files are synthetic and hand-written for the offline Gelbooru 0.2 plugin
tests. They contain no copied real post data: ids, tags, hashes and addresses are
invented (the md5 values are simple patterns, the "source" values use the
reserved `.invalid` top-level domain). The only real host name is the family
member's own, because the plugin accepts media addresses only there. No test or
fixture contacts a booru site.

They mirror only public field names of the dapi JSON post representation that
the plugin reads, from the public dapi help page and from client libraries:
`id`, `rating`, `score`, `tags`, `width`, `height`, `hash` (older sites) or
`md5` (0.2.5), `directory` and `image` (older sites), `file_url`, `sample_url`,
`preview_url`, `created_at`, `source`, `status`; and the wrapper
`@attributes.count` plus `post` of the newer generation. Other field names
(`change`, `owner`, `parent_id`, `sample`, ...) exist to prove that unknown fields
are ignored. The shapes are reconstructions from documentation, not recordings;
a first live comparison needs separate approval in the chat.

| File | Purpose |
| --- | --- |
| `search-array-old.json` | older generation: bare array, no `file_url`; quoted numbers, numeric `directory`, null and zero dimensions, empty tags, HTML character references in tags |
| `search-wrapped-new.json` | newer generation: `@attributes` + `post`, `md5`, double slash and cache-buster in addresses, protocol-relative preview, sample equal to original, ctime dates, deleted status |
| `search-wrapped-single.json` | `post` as a single object instead of an array |
| `search-empty-attributes.json` | wrapper with `count` 0 and no `post` |
| `search-empty-array.json` | empty array |
| `search-weak-data.json` | missing, malformed and null hash; an unsafe directory/image that yields no address |
| `search-foreign-hosts.json` | media addresses on another host, over http and on a non-default port |
| `error-search-down.json`, `error-authentication.json`, `error-too-deep.json` | the documented `success: false` answer with three kinds of message |
| `malformed-json.json`, `html-page.html`, `xml-error.xml`, `wrong-shape.json` | truncated JSON, an HTML page, an XML authentication error, an object without posts |
| `too-many-posts.json`, `duplicate-ids.json` | four posts for a limit of three; one id twice |
| `post-single.json` | a one-element array as the single-post read returns it |
| `search-tag-categories.json` | three posts separating flat DAPI tags (`Unknown`, including colon-prefixed names and HTML entities), empty `tags`, and missing/null `tags` |
