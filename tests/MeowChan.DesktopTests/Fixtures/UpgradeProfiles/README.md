# Upgrade Profile Fixtures (v1.1.3 and Early 1.2.0)

Deterministic, checked-in profile payloads representing released `v1.1.3` and
early `1.2.0` on-disk formats, materialized by `UpgradeProfileFixtureSupport`
and exercised through real offline `DesktopSessionHost` startups in
`UpgradeProfileStartupTests`.

## Files

- `v113-settings.json` — Released `v1.1.3` `settings.json` (`SchemaVersion: 1`,
  `PreferenceDefaultsRevision: 2`) without any `1.2.0` fields (verification
  windows, worker/cache budgets, per-source limits, download root binding).
- `early12-settings.json` — Early `1.2.0` `settings.json`
  (`PreferenceDefaultsRevision: 2`, `CompletedMediaVerificationHours: 24`)
  without later `1.2.0` limits/budgets.
- `v113-sample-original.png` & `v113-media-manifest-v4.json` — Deterministic
  4x4 PNG (112 bytes) and its indented `v1.1.3` schema-4 `.meowchan-manifest.json`
  (raw newlines, `AttachmentBindings: {}`, exact SHA-256 / MD5 / SHA-1 / AssetId).
- `v113-work-state-schema1.sql` — Released `v1.1.3` `work-state.sqlite` schema 1
  with a completed media row lacking `verificationReceipt`, `targetVolume` and
  `legacyTarget`.
- `v113-saved-urls.json` — Released `v1.1.3` `saved_urls.json` thread session.
- `v113-booru-original.png` & `v113-booru-catalog-schema1.json` — Deterministic
  6x4 PNG (123 bytes) and indented `v1.1.3` schema-1 `booru-catalog.json` with a
  linked Danbooru post + watcher finding, a cancelled Danbooru post, and an
  established paused Danbooru watcher (no schema-2 scoped fields).
- `early12-booru-content-v1.json` — Early `1.2.0` single-profile `booru-content.json`
  (`schemaVersion: 1`).
- `early12-booru-content-pending.json` — Early `1.2.0` (`a2e4c7958`) pending
  fence using PascalCase keys and bit 29 (`LegacyUnknownMedia` + `Rating`).
- `early12-relocation-paused-no-volume.json` — Compact `d92abd94b` relocation
  journal in `Paused` state without `profileVolume`, `targetVolume`, or
  `selection.directories`.
- `early12-relocation-copying-stage-no-volume.json` — Compact early `1.2.0`
  pre-volume relocation journal in `Copying` state with an unswitched staged
  part directory and `selection.directories`, without `profileVolume` or
  `targetVolume`.
- `v113-private-tags-v1.json` — Released `v1.1.3` schema-1 `private-tags.json`.

Placeholders (`"__DOWNLOAD_PATH__"`, `"__TARGET_ROOT__"`, `"__PROFILE_IDENTITY__"`,
etc.) are replaced with canonical platform-native JSON-escaped values during
materialization.
