# Philomena fixtures

Synthetic metadata shaped after the operator's [OpenAPI](https://raw.githubusercontent.com/derpibooru/philomena/master/openapi.yaml)
and [image response renderer](https://github.com/derpibooru/philomena/blob/master/lib/philomena_web/views/api/json/image_view.ex).
All URLs, identifiers, tags and hashes in these tests are inert fixtures. The tests
route metadata to local doubles and never contact the provider or the CDN.

| File | Purpose |
| --- | --- |
| `image.json` | single image with `artist:` prefix, flat tags, served size and SHA-512 |
| `search.json` | two search results in provider response order |
| `search-tag-categories.json` | two images separating non-empty `artist:` tags, empty/whitespace-only `artist:`, unknown colon namespaces, flat tags, and empty `tags` |
