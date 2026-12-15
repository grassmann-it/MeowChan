# e621 / e926 fixtures

Most files are synthetic, hand-written examples of the legacy format. Their
ids, tags, hashes and addresses are invented (md5 values are
simple patterns, "sources" use the reserved `.invalid` domain, media addresses use the
real CDN host name only because the plugin accepts nothing else). No test or fixture
contacts a booru site.

They mirror only the public field names of e621's `posts.json` / `posts/<id>.json`
answers (`{"posts":[...]}` and `{"post":{...}}`): `id`, `created_at`, `rating`,
`score.total`, `fav_count`, `tags.{general,artist,copyright,character,species,meta,lore,invalid}`,
`sources`, `flags.deleted`, `file.{url,ext,size,md5,width,height}`, `sample.{has,url}`
and `preview.url`.

The three captures from 2026-11-29 contain only rating `s` posts. They cover bare
search arrays, a direct post object, flat tags, `stats` and the nested `files`
sections. The e926 capture also uses its own CDN hostname.

| File | Purpose |
| --- | --- |
| `search-wolf-rating-s-limit3.json` | e621 capture with three safe results |
| `e926-search-wolf-limit2.json` | e926 capture with two results |
| `post-6892798.json` | e621 capture of a direct post response |
| `search-normal.json` | three posts, highest id first; one without a sample |
| `search-empty.json` | empty page |
| `search-cursor.json` | two posts below a `page=b1000` cursor |
| `search-unordered.json` | ascending ids, breaking the declared descending order |
| `search-e926.json` | two posts for the e926 source |
| `post-normal.json` | complete single post (all seven tag lists) |
| `post-restricted.json` | `file.url`, `sample.url`, `preview.url` null (login/blacklist restricted) |
| `post-deleted.json` | `flags.deleted` true |
| `post-non-cdn-url.json` | original address outside the declared media host |
| `post-bad-md5.json` | malformed md5 |
| `post-unknown-fields.json` | unknown post fields are ignored; unknown tag category arrays map to `Unknown` while `invalid` stays omitted |
| `post-wrong-shape.json` | single post answered as an array |
| `error-envelope.json` | `{"success":false}` error body |
| `malformed-json.json` / `html-challenge.html` | truncated JSON / HTML challenge page |
| `search-tag-categories.json` | three posts separating grouped + unknown category arrays (`contributor`), flat tag array (`Unknown`), and null-only missing tags |
