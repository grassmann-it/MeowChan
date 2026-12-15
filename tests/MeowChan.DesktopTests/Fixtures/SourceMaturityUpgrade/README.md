# Source Maturity Upgrade Fixtures (Package 6)

Deterministic, checked-in test payloads exclusively for
`tests/MeowChan.DesktopTests/SourceMaturityUpgradeTests.cs`.

## Files

- `settings-existing-profile.json` — Settled existing profile `settings.json`
  (`PreferenceDefaultsRevision: 3`, `FirstRunSetupPending: false`,
  `DownloadsPaused: true`, `AutomaticUpdateChecks: false`) with `"__DOWNLOAD_PATH__"`.
- `booru-content-ready.json` — Ready `booru-content.json` (`maximumRating: "sensitive"`,
  empty blacklists) so local Booru originals, favorites, ratings, and watchers remain
  visible during offline restarts.
- `booru-catalog-same-id-and-gelbooru.json` — Schema 2 `booru-catalog.json` storing
  post ID `"42"` independently under `danbooru`, `aibooru`, and `konachan` (each with
  distinct local paths, asset IDs, tags, and findings), plus stored paused watchers on
  `danbooru` and `gelbooru`.
- `booru-search-tabs-same-id.json` — Version 3 `booru-search-tabs.json` with separate
  post tabs for post `"42"` on `danbooru` and `aibooru`, a search tab on `konachan`,
  and a post tab on `gelbooru`.
- `chan-switches-family-matrix.json` — Explicit per-site choices in `chan-sources.json`
  (`BundledDefaults: false`) combining enabled and disabled sites across Chan and Booru
  families.
- `chan-switches-unreadable.json.txt` — Corrupt `chan-sources.json` payload used to
  verify fail-closed startup without overwriting the damaged file.
- `local-fork-plugin.cs.txt` — Minimal standalone C# `ISourcePlugin` (`fixture.local.maturityfork`)
  for local-candidate isolation and in-place local edit (`InstalledBuildChanged`) checks.
- `sample-danbooru-42.png`, `sample-aibooru-42.png`, `sample-konachan-42.png`,
  `sample-chan-original.png` — Four deterministic PNG originals with distinct sizes,
  dimensions, SHA-256, and MD5 digests.
