# Desktop language packs

The desktop includes English (`en`) and German (`de`) plus bundled **Untested**
translation previews (`es`, `fr`, `ru`, `zh-Hans`, and `ja`, `ko`, `pt-BR`, `cs`,
`it`, `pl` once their pack files exist; see the table in [Packs](Packs/README.md)). English is the
initial language and the fallback for missing translations. Display text is
formatted with the selected language's culture; the download engine's culture is
not changed.

Additional languages are optional, data-only JSON files in the active profile's
`LanguagePacks` directory. Use the same profile as `settings.json` (including when
`MEOWCHAN_PROFILE` selects a custom profile). The desktop reads these files at startup;
it does not create or write language packs. Select an accepted language in Settings.

## Bundled Untested previews

The [bundled packs](Packs/README.md) are validated at build time and embedded as
individual gzip assembly resources, without copying files into a profile; the file
name `Packs/<code>.json` is the language code. Startup reads only a small index of
codes and names for the chooser. A bundled catalog is decompressed (bounded by the
2 MiB pack ceiling) and parsed only when its language is selected; startup does
not parse the other bundled languages. The choices read like `Español (Untested)` or
`简体中文 (Untested)`. CJK text needs an installed CJK system font on Linux
(Noto Sans CJK); see the pack README.
They are AI-authored and not qualified-human-reviewed supported locales. Existing
language selection is preserved; offering a bundle does not select it or write
configuration. Full catalog-key coverage does not cover EN/DE-only helpers or
framework/native controls. See the pack README for remaining QA.

A fully valid profile pack can override its same-code bundle in memory. EN/DE
cannot be replaced. Invalid profile data leaves the bundle available and produces
a warning; a second valid profile file of the same code is rejected. Missing keys
in a custom override fall back to English, not to a merge with bundled values.
Removing that override restores the bundle on the next startup. No pack file is
created, rewritten or deleted by initialization.

## Format, schema version 1

```json
{
  "schemaVersion": 1,
  "code": "fr",
  "nativeName": "Français",
  "strings": {
    "settings.title": "Préférences",
    "action.add": "Ajouter",
    "admission.status.rejected": "{0} refusées"
  }
}
```

The built-in key list and English source strings are assembled in
`Desktop/Localization/BuiltInCatalog.cs` from its own entries and every catalog in
its `Entries.Concat(...)` chain, included in the matching release's source archive.
EN/DE-only helper properties outside that chain are not JSON-pack keys. Use the
source archive for your desktop version when preparing a pack.
Metadata names are case-insensitive; translation keys are case-sensitive. Codes
must identify a .NET culture: an initial two- or three-letter ASCII segment,
optionally followed by hyphen-separated ASCII letter/digit segments of two to
eight characters, at most 35 characters total. `nativeName` must contain 1–64
characters, without control characters. The displayed name is trimmed.

Counted texts have a general (plural) base key and an optional `<key>.one` text for a
count of exactly one, for example `archive.postsCount` and `archive.postsCount.one`.
Languages with further number forms may add `<key>.few` (also `.many`, `.two`,
`.zero`); Russian-style languages keep their "many" form in the base key and add
`.one` and `.few` (Polish too; Czech keeps "other" in the base key). Chinese, Japanese
and Korean have no number forms: their packs contain no variant keys. These variant keys are optional in a custom pack: a missing
variant uses the pack's base text, and a variant must use the same placeholders as
its base key. English, German and the bundled es/fr/ru previews supply the `.one` keys
listed in `Desktop/Localization/CountCatalog.cs`.

Missing keys fall back to English. Unknown translation keys are ignored, allowing
a pack to include text introduced by a newer desktop version. A pack must contain
at least one recognized key. Files are loaded in filename order; duplicate
user language codes and attempts to replace built-in English or German are
rejected; a first valid same-code profile pack may replace a bundled preview. Duplicate metadata or translation keys are also rejected.

Composite placeholders must retain the source indices and numeric formats. They
may be reordered or repeated. For example, `{0}` cannot become `{1}` or `{0:N2}`;
the source's `{2:0.##}` must remain `{2:0.##}`. Literal braces use `{{` and `}}`.
Strings are plain text: no XAML, HTML or executable expressions are interpreted.

A file may be at most 2 MiB and use at most 10,000 characters per translation.
Profile packs allow 13,000 entries by default. Change `LanguagePackEntries` under
Storage and limits (12,000–16,000) and restart to apply the limit. The previous
default left less than 25 % reserve for the largest bundled packs.
The bundled packs are tested against 75 % of the default entry and size limits so a growing catalog
is noticed before the loader would refuse them. Empty values, unsupported schemas, malformed
JSON, invalid placeholders and unknown metadata reject that file. Other valid
packs and built-in languages remain usable. Warnings are exposed through
`Texts.Warnings` for the desktop to display. If a previously selected pack is no
longer available, the desktop uses English and reports the fallback.

## Desktop integration

Call `Texts.Initialize(languagePackDirectory, config.LanguagePackEntries)` and then
`Texts.SetLanguage(config.Language)` during profile initialization. SetLanguage
does not write configuration. Only persist a preference after the desktop's
normal settings commit succeeds.

`Texts.T(key, args)` and the language/catalog getters are safe for concurrent
readers. `Changed` fires on the calling thread; UI consumers must marshal updates
to their dispatcher. Dispose subscribers when their windows or projections are
removed. Changing languages must only refresh presentation, preserving the live
session, row identities, input and selection.
