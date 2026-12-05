# UI terminology and wording guide (1.2.0)

This guide defines the binding vocabulary, tone and formatting rules for user-facing desktop strings in MeowChan 1.2.0 — especially empty states, error messages, tooltips and settings hints across English (`en`), German (`de`) and the ten bundled preview language packs.

The built-in catalogs live under `Desktop/Localization/` (plus `Desktop/Booru/BooruUiCatalog.cs` and `Desktop/Booru/BooruCodes.cs`); the bundled packs and their per-language glossaries live under [Desktop/Localization/Packs/README.md](../../Desktop/Localization/Packs/README.md).

## 1. Core 1.2.0 terms

Use one term per concept. Do not mix synonyms within a page, dialog or catalog.

| Concept | English (`en`) | German (`de`) | Usage boundary | Avoid |
| --- | --- | --- | --- | --- |
| **Verification receipt** | `verification receipt`, `receipt` | `Prüfquittung`, `Quittung` | Local file-check proof storing a file stamp (size, modification time, volume/file ID) so unchanged files can skip a full background recheck. Use `verification receipt` / `Prüfquittung` on first mention; `receipt` / `Quittung` may follow in the same hint. | `Verifikationsquittung`, `Prüfbeleg` (reserve `Beleg` / `Importbeleg` / `Aktualisierungsbeleg` / `Speicherbeleg` for export, import and approval records). |
| **Check / Recheck / Review** | `check`, `recheck`, `review`, `verify` | `Prüfung`, `Nachprüfung`, `prüfen`, `Prüfverlauf` | `check` / `Prüfung` for explicit or scheduled verification (files, drives, links, watchers, models); `recheck` / `Nachprüfung` for repeated or background file/thread checks; `review` / `Prüfung` for user confirmation before a plugin repair or approval. | German `Verifikation`, `Verifizierung`, `verifizieren`, `Check` (except `Checkliste`), `Verifikationshistorie` (use `Prüfverlauf`). English single-L `canceled` (use `cancelled`). |
| **Booru search watcher** | `watcher`, `watchers` (`search watcher` on Sources) | `Suchbeobachtung`, `Suchbeobachtungen` (fem.) | Saved Booru tag search that periodically checks for new matching posts. On the Sources page, `search watchers` disambiguates from thread/board watches. Always keep tab labels plural (`Watchers (1)` / `Suchbeobachtungen (1)`). | German `Watcher` (especially broken feminine forms like *die/diese/dieser Watcher* or mixed *Watcher* / *Suchbeobachtung* in the same dialog). |
| **Imageboard watch** | `watch`, `watched thread`, `watched board` | `Beobachtung`, `beobachteter Thread`, `beobachtetes Board` | Ongoing polling of an imageboard thread or board catalog in Downloads. Kept distinct from Booru search watchers. | Calling an imageboard thread watch a `Suchbeobachtung`. |
| **Source / Provider / Site** | `source`, `provider`, `site`, `source plugin` | `Quelle`, `Anbieter`, `Website`, `Quell-Plugin` | `source` / `Quelle` for a configurable content source in MeowChan (4chan, Danbooru, Gelbooru, folder source). `provider` / `Anbieter` for the external operator or server (HTTP errors, rate limits, cooldowns, API accounts, provider ratings/metadata). `site` / `Website` for one site inside a multi-site family plugin. `source plugin` / `Quell-Plugin` for a plugin supplying sources. | Unlocalized German `Site` / `Sites`; mixed `Quellen-Plugin` alongside `Quell-Plugin` in new 1.2.0 texts. |
| **Plugin** | `plugin`, `Plugins`, `Plugins page`, `bundled plugin`, `build`, `worker process` | `Plugin`, `Plugins`, `Pluginseite`, `Pluginordner`, `mitgeliefertes Plugin`, `Build`, `Worker-Prozess` | `Plugin` (never hyphenated `Plug-in`). Closed German compounds: `Pluginseite`, `Pluginordner`, `Pluginprofil`, `Pluginliste`, `Pluginverwaltung`. Prefer `mitgeliefert` over `gebündelt` in new German texts (keep `gebündelt` where existing approval/test contracts require it, e.g. `Gebündelte Reparaturen prüfen`). | `Plug-in`, `Plugin-Seite` (hyphenated), `Add-on`, `Erweiterung`. |

## 2. Related 1.2.0 UI terms

| Concept | English (`en`) | German (`de`) | Notes |
| --- | --- | --- | --- |
| **System tray** | `tray`, `tray icon` | `Infobereich`, `Symbol im Infobereich` | Matches existing settings (`Beim Schließen in den Infobereich`, `In den Infobereich minimieren`, `Aktualisierungstakt im Infobereich`). Avoid mixing `Tray` and `Infobereich` in German UI text. |
| **Download folder** | `download folder` | `Downloadordner` | Closed compound in German (`Downloadordner`, not `Download-Ordner`) in new 1.2.0 texts. |
| **Storage settings section** | `Settings → Storage and limits` | `Einstellungen → Speicher und Grenzen` | Always cite the exact section name (`settings.storageLimits`), never `Speicher und Limits`. |
| **Plugin & model catalog** | `Marketplace` | `Marktplatz`, `Marktplatz-Pakete` | Use `Marktplatz` consistently in German (never unlocalized `Marketplace-Pakete`). |
| **Trash / Recycle bin** | `Trash` (managed images) · `recycle bin` / `media trash` (downloads & imports) | `Papierkorb` · `Papierkorb für Downloads und Importe` / `Medienpapierkorb` | Keep the two scopes distinct: profile-internal managed images use `Trash` (`Papierkorb`); parked originals from downloads/imports use `recycle bin` / `media trash` (`Papierkorb für Downloads und Importe` / `Medienpapierkorb`). Avoid Title Case `Media Trash`. |
| **Color labels** | `color label`, `color labels` | `Farblabel`, `Farblabels` | German plural is `Farblabels` (not `Farblabel`). |
| **Tag / person aliases** | `alias`, `aliases` | `Alias`, `Aliase` | Use `Aliase` consistently in German (not `Aliasse`). |
| **File stamp** | `file stamp` | `Dateistempel` | Closed compound in German (not `Datei-Stempel`). |

## 3. Tone and surface patterns

MeowChan speaks calmly, concretely and without alarmism. Messages explain what happened, make clear when existing data remained untouched, and offer one concrete next step where the user can act.

### Address and voice

- **English:** Direct `you` / imperative (`Choose…`, `Check…`, `Enter…`). Sentence case everywhere (`Add to tagging queue`, `Check local files`), except product and page proper names (`MeowChan`, `Downloads`, `Archive`, `Booru`, `Media`, `Tagging`, `Plugins`, `Settings`, `Reader`).
- **German:** Informal **`du`** (`Wähle…`, `Prüfe…`, `Gib… ein`, `Versuche es erneut.`) in all sentences, hints, empty states and error texts. Never use formal `Sie`. Short menu commands and button labels use the infinitive (`Jetzt prüfen`, `Konto speichern`, `Papierkorb leeren…`). Do not mix infinitive and `du` within the same message.

### Empty states (`Leerzustände`)

- State calmly in one short sentence what belongs here or why nothing is shown, plus at most one next step when the user can populate the view.
- Distinguish **truly empty** (*No watchers yet.* / *Noch keine Suchbeobachtungen.*) from **filtered empty** (*No watchers match this status.* / *Keine Suchbeobachtung hat diesen Status.*) and **not yet loaded / error** (never display `(0)` or an empty state while loading or after a read failure).
- Full-sentence empty states end with a period (`.`). Short inline placeholders or chips (`None`, `No label`) omit the period.

### Error and warning texts (`Fehlertexte`)

- Describe the observed fact without panic words or guesswork (never claim a ban, corruption or data loss unless proven).
- State clearly when nothing was changed, deleted or sent (`Nothing was changed.`, `Existing files stay where they are.`, `Es wurde nichts geladen.`).
- Give one concrete next action using the exact UI path and label (`Open Sources / Accounts and choose “Allow for watchers”.`).
- Do not surface raw exception messages or stack traces; map stable error codes to localized catalog strings. Technical codes appear only when needed for recovery or support (`HTTP {0}`, `sdk-mismatch`).
- All error sentences end with a period (`.`).

### Tooltips and settings hints (`Tooltips und Hilfetexte`)

- **Icon-only / action tooltips:** Concise phrase describing the action, without a trailing period (`Show only findings since your last visit`). When an action has a shortcut, format it via the platform shortcut helper (never hardcode `· Esc` or `Ctrl`).
- **Disabled controls:** Show why the control is unavailable (`No results yet in this session.` / `In dieser Sitzung gibt es noch keine Ergebnisse.`).
- **Settings hints:** Explain (1) what the setting controls in plain user terms, (2) when it takes effect if not immediate (`Applies after restart.` / `Wirkt nach Neustart.`), and (3) the default and allowed range using the shared pattern `Default: {0}. Range: {1}–{2}.` / `Standard: {0}. Bereich: {1}–{2}.` (with unit where applicable).

## 4. Typography, units and placeholder rules

- **Quotation marks:**
  - English: typographic double quotes `“…”` (U+201C / U+201D). Do not use single quotes `‘…’` around UI labels or file names.
  - German: typographic quotes `„…“` (U+201E / U+201C). Do not use straight ASCII `"` except in literal query-syntax examples (`tag:"x"`).
- **Ellipsis:** Always use the single character `…` (U+2026), never three dots `...`. Append `…` to commands only when user input or selection follows before the action runs.
- **Navigation paths:** Use `→` with spaces (`Settings → Downloads`, `Einstellungen → Quellen / Konten`) in all new strings. (Some pre-1.2.0 strings still use `›`; keep those where tests assert them explicitly.)
- **Units:** Always binary IEC units **`KiB`**, **`MiB`**, **`GiB`** (never `KB`, `MB`, `GB`). Rates use `MiB/s` or `KiB/s`. Time units in range hints use `ms`, `s`, `min` / `Min.`, `h` / `Std.`.
- **Placeholders:** Every translation must preserve the exact placeholder indices and format specifiers of the English catalog entry (`{0}`, `{0:N0}`, `{1:g}`). Literal braces are escaped as `{{` and `}}`.

## 5. Core terms across the ten bundled preview packs

When updating `Desktop/Localization/Packs/*.json`, keep the five core concepts aligned with each pack’s established glossary in [Desktop/Localization/Packs/README.md](../../Desktop/Localization/Packs/README.md):

| Pack | Verification receipt (`Quittung`) | Check (`Prüfung`) | Booru watcher (`Suchbeobachtung`) | Source (`Quelle`) | Plugin (`Plugin`) | Marketplace (`Marktplatz`) |
| --- | --- | --- | --- | --- | --- | --- |
| `cs` | `záznam o ověření` | `kontrola` / `ověření` | `sledování` | `zdroj` | `plugin` | `Tržiště` |
| `es` | `comprobante de verificación` | `comprobación` / `verificación` | `vigilancia` | `fuente` | `complemento` | `Mercado` |
| `fr` | `justificatif de vérification` | `vérification` | `veille` | `source` | `extension` | `Catalogue d’extensions` |
| `it` | `ricevuta di verifica` | `controllo` / `verifica` | `monitoraggio` | `fonte` | `plugin` | `Catalogo` |
| `ja` | `検証記録` | `確認` / `検証` | `監視` (never `ウォッチ`) | `ソース` | `プラグイン` | `マーケットプレイス` |
| `ko` | `검증 기록` | `확인` / `검사` / `검증` | `감시` / `감시자` | `소스` | `플러그인` | `마켓플레이스` |
| `pl` | `potwierdzenie weryfikacji` | `kontrola` / `sprawdzenie` | `obserwacja` | `źródło` | `wtyczka` | `Sklep z dodatkami` |
| `pt-BR` | `comprovante de verificação` | `verificação` | `monitoramento` / `monitor` | `fonte` | `plugin` | `Catálogo de extensões` |
| `ru` | `запись о проверке` | `проверка` / `перепроверка` | `наблюдение` / `наблюдатель` | `источник` | `плагин` | `Каталог расширений` |
| `zh-Hans` | `验证凭据` | `检查` / `复查` / `验证` | `监视` | `来源` | `插件` | `扩展市场` |

## 6. Verification checklist for string changes

1. Update English and German entries together in the owning catalog under `Desktop/Localization/` (or `Desktop/Booru/`).
2. Update all ten bundled packs under `Desktop/Localization/Packs/*.json` (respecting plural rules: no `.one` keys in `ja`, `ko`, `zh-Hans`; `.one`/`.few` in `cs`, `pl`, `ru`).
3. Verify exact placeholder sets, non-empty values, no duplicate JSON keys, and the exact-English allowlist (`tests/MeowChan.DesktopTests/LocalizationAudit/*.json` and `IdenticalLocalizationStringsAuditTests.cs`).
4. Check `git --no-pager diff --check` and run the localization test filter when builds are permitted:
   ```sh
   xvfb-run -a dotnet test tests/MeowChan.DesktopTests/MeowChan.DesktopTests.csproj \
     --filter 'FullyQualifiedName~IdenticalLocalization|FullyQualifiedName~BundledLanguagePack|FullyQualifiedName~LanguagePackAudit'
   ```
