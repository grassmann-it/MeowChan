> **Not part of 1.2.0.** The marketplace is hidden in 1.2.0 and arrives with 1.4.0. This page describes the planned design; saved marketplace settings in profiles are preserved.

# Marketplace-lite (planned for MeowChan 1.4.0)

In the planned design, **Load catalog** under **Plugins → Marketplace** fetches the enabled repositories. MeowChan would start with `https://github.com/grassmann-it/meowplugins`. In the planned **Marketplace settings**, enter public GitHub repository URLs, one per line. The source limit defaults to 8 and can be set from 1 to 32. Remove a URL to hide its catalog. An empty list disables catalog sources. The resolver strips a trailing slash and optional `.git` suffix and fetches `https://raw.githubusercontent.com/<owner>/<repo>/main/index.json`.

Opening the catalog reads the last successfully parsed index for each configured source from disk. A failed refresh keeps the previous valid index available. Installation downloads only the selected package after explicit confirmation. The source repository, publisher, license identifiers, download hosts, and size are displayed before confirmation. The Official label is reserved for entries marked official by the built-in project source. It is a catalog classification. All v1 indices are unsigned.

## Index schema version 1

Use a UTF-8 JSON object with integer `schemaVersion: 1` and array `entries`. Unknown properties are accepted. Duplicate JSON property names, malformed or missing required values, and overlapping targets for the same `kind` and `id` reject the index. Keep only the current offer per target. The same package ID may have separate entries for disjoint RIDs. The catalog prefers the device's matching entry.

| Entry field | Value |
| --- | --- |
| `kind` | `plugin` or `model-pack`. |
| `id` | Stable lowercase ASCII identifier, up to 100 characters. Use alphanumeric groups separated by dots or hyphens. This must match the plugin or model manifest identity. |
| `name`, `publisher` | Display strings, each up to 120 characters. For a model pack, the publisher also matches its local model manifest. |
| `official` | Boolean. The app applies the Official label only to entries from the built-in project repository. |
| `description` | Display text, up to 2,000 characters. Line feeds are allowed. |
| `version`, `minAppVersion`, `minSdkVersion` | SemVer 2 strings, up to 100 characters, without a `v` prefix. The plugin's `Describe()` must report the exact package version. Model release versions can be independent of upstream model revisions. |
| `rids` | One to sixteen lowercase .NET runtime identifiers such as `linux-x64`, `win-x64`, or `osx-arm64`. Use `["any"]` for platform-independent packages. |
| `licenses` | Object with separate SPDX identifiers. Plugins require `code` and also require `runtime` when they include runtime files. Model packs require `weights`. Omit inapplicable fields. Use listed, non-deprecated identifiers with exact spelling. |
| `files` | One to 128 file records. The app derives the package size by summing their byte counts. |

| File field | Value |
| --- | --- |
| `role` | `bundle`, `assembly`, `runtime`, `resource`, `license`, `model-manifest`, or `weights`. |
| `path` | Portable relative path in the staging directory. Use ASCII letters, digits, underscores, hyphens, dots and slash-separated segments. Paths are compared case-insensitively for collisions. Dot-prefixed segments, device names and file/directory conflicts are rejected. |
| `url` | A portable path relative to the repository's `main` directory, or an absolute public HTTPS URL on port 443. For a GitHub release asset the transport allows one redirect to GitHub's asset host. |
| `bytes` | Exact positive byte length of the downloaded file. |
| `sha256` | Required SHA-256 of the downloadable bytes, as exactly 64 lowercase hexadecimal characters. |

A plugin uses one root-level `*.plugin.json` with role `bundle` and one DLL with role `assembly`. Use the existing version-1 bundle manifest, including the delivered SDK and compiler fingerprints. Every bundle resource must have a matching index path and hash and be listed as `runtime` or `resource`. A RID declared by the bundle must match the device. An optional `license` file can carry attribution or notices. The bundle importer enforces its existing limits of 1 MiB for the manifest, 32 MiB per assembly or resource and 64 MiB total resources. Native code must also meet the existing worker's load rules.

A model pack uses `manifest.json` with role `model-manifest` and `model.onnx` with role `weights`. See the [local model format](../development/local-tagger-model-1.2.0.md) for preprocessing, ordered tag labels and model provenance. The local model manifest's ID, publisher, weight license, size and hash must agree with the index. Model installation uses the existing single active slot and its configured size and tensor limits. Model packs and plugin bundles are installed independently.

The license IDs come from the [SPDX License List 3.27.0](https://github.com/spdx/license-list-data/blob/v3.27.0/json/licenses.json), embedded for offline validation.

## Settings limits

| Setting | Default | Minimum | Maximum |
| --- | ---: | ---: | ---: |
| Maximum repositories | 8 | 1 | 32 |
| Index size per repository (KiB) | 1,024 | 16 | 4,096 |
| Entries per index | 256 | 1 | 2,048 |
| Download per package (MiB, sum of file bytes) | 1,024 | 1 | 4,096 |

An index over any configured bound is rejected as a whole. HTTP requests have time limits, and responses are bounded while being read. The client uses public HTTPS endpoints without credentials, cookies or proxies.

## Installation and profile compatibility

Package bytes are verified in a private directory under `<profile>/distribution/staging`. After confirmation and successful verification, the existing bundle importer validates the exact assembly, resources and toolchain, and the existing worker reads the plugin declaration. A confirmed plugin is published with its approval receipt under `distribution/packages`. The startup probe admits this candidate only for its confirmed RID and validates the manifest hash, execution revision and declaration again. Declined or failed downloads leave no candidate for startup and nothing in `<profile>/plugins`.

An update installs a separate build. Select it in the existing Plugins page and restart to apply the choice. The previous build remains available for rollback through the existing profile store. Marketplace settings, index caches and receipts use separate files under `distribution/`. The regular plugin and model stores retain their existing formats. The 1.1.3 plugin-directory scan does not discover Marketplace packages in `distribution/`.

SHA-256 binds consent to the expected bytes from the selected index. It cannot establish the publisher's identity if a repository operator can change the package and its hashes together. Install only from sources you trust. The plugin worker provides process separation and runs with the local account's OS privileges.

[`index.json`](index.json) illustrates a JoyTag plugin and its model pack. The URLs, sizes, hashes and license metadata are illustrative. Replace them with verified values from the actual release before publishing a catalog.
