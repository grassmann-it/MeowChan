# Philomena fixtures

Synthetic metadata shaped after the operator's [OpenAPI](https://raw.githubusercontent.com/derpibooru/philomena/master/openapi.yaml)
and [image response renderer](https://github.com/derpibooru/philomena/blob/master/lib/philomena_web/views/api/json/image_view.ex).
All URLs, identifiers, tags and hashes in these tests are inert fixtures. The tests
route metadata to local doubles and never contact the provider or the CDN.
