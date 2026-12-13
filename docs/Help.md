# Using MeowChan

MeowChan watches imageboard boards or threads, saves selected original media,
and optionally captures posts for local reading and search. This guide covers
**MeowChan 1.2.0**. See the [1.2.0 release page](https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.0)
for published builds and release information. For 1.1.3, see the
[1.1.3 guide](https://github.com/grassmann-it/MeowChan/blob/v1.1.3/docs/Help.md)
and [release notes](releases/v1.1.3.md).

For the separate collection-workflow and transfer preview, see
[English](user-guide/collection-workflow-preview.en.md) /
[Deutsch](user-guide/collection-workflow-preview.md). Inspecting a transfer package
is not the same as [importing your own files](#importing-your-own-files).

[Moving from GChan](#moving-from-gchan) · [Deutsche Anleitung](user-guide/gchan-umstieg.md)

Moving from MeowChan 1.1.3? See [First steps in 1.2.0](#first-steps-in-120) for
upgrading your profile and setting up Booru. · [Erste Schritte auf Deutsch](#erste-schritte-mit-120)

**There is no downgrade from 1.2.0 to 1.1.3:** back up your profile and media
folders before you first start 1.2.0. · **Kein Downgrade von 1.2.0 auf 1.1.3:**
Sichere Profil und Medienordner, bevor du 1.2.0 zum ersten Mal startest.

For local images and downloaded originals, see
[Managed images and the trash](#managed-images-and-the-trash).

The supplied payload contains **22 plugins**, including **17 source-plugin entries**
and **5 image filters**. It includes
**15 editable example/filter source files** and the
[Szurubooru instance template](../plugins/Official/Szurubooru/README.md).
See the [packaged inventory](plugins/README.md#packaged-inventory) for the split;
the entry count is not a count of usable or enabled sources. Open **Plugins**
from the footer or its **More** menu. Choose **Any type**
and select a plugin to see its purpose, status and actions. See
[the shared page](#sources-and-plugins). The [plugin guide](plugins/README.md)
and [first-session recipe](plugins/using-plugins.md#first-session) explain the
supplied examples and how to add a trusted source file.

1.0 includes [search filters and saved searches](#archive-filters-and-saved-searches),
[reader groups](#reader-groups), [post bookmarks and notes](#post-bookmarks-and-notes),
[media ratings](#media-ratings), [rule templates](#rule-templates),
[shortcut customization](#customizing-shortcuts) and
[archive cleanup](#clean-up-small-archive-threads).

## Downloads

| Platform · Plattform | Download 1.2.0 |
| --- | --- |
| Windows x64 | [MeowChan-1.2.0-win-x64.zip](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-win-x64.zip) |
| macOS — Apple Silicon | [MeowChan-1.2.0-osx-arm64.dmg](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-arm64.dmg) |
| macOS — Intel | [MeowChan-1.2.0-osx-x64.dmg](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-x64.dmg) |
| Linux x64 | [MeowChan-1.2.0-linux-x64.AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-x64.AppImage) |
| Linux ARM64 | [MeowChan-1.2.0-linux-arm64.AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-arm64.AppImage) |

[All 1.2.0 packages & Linux tarballs](https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.0) · [SHA256SUMS](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/SHA256SUMS) · [1.2.0 release notes (EN/DE)](releases/v1.2.0.md)

## Repository location and update checks

MeowChan is now hosted at [grassmann-it/MeowChan](https://github.com/grassmann-it/MeowChan).
If an older build's update check fails after the repository move, open the
[release page](https://github.com/grassmann-it/MeowChan/releases) directly. Builds
that still use the previous API address cannot follow its repository-transfer
redirect; updating the source does not change already installed applications.

When MeowChan finds a new version, a quiet notice **MeowChan … is available** appears
once per start with **Release notes**, **Later** and **Skip this version**. The same
version is not announced again during the same start, so **Later** holds until the
next start; a skipped version is not announced automatically again. The notice
stays away when you have turned information popups off. When automatic update checks are off, it
appears only after your own **Check for updates**.

Independently of the notice, the footer shows **Version … available** for as long as
a newer version is known, and the tray has the same entry. MeowChan downloads and
installs nothing: the release notes open in your browser. **Check for updates** in
the menu asks at any time and also reveals a version you skipped earlier.

In the header menu **⋯**, choose **About MeowChan → What's new** to read the
installed version's changes offline. The tab shows the matching entry from the
bundled English changelog. If there is no entry, the tab says so.

Öffne im Kopfmenü **⋯** den Eintrag **Über MeowChan** und wähle den Reiter
**Neu in dieser Version**. Dort kannst du die Änderungen der installierten
Version offline auf Englisch lesen. Fehlt im mitgelieferten Änderungsprotokoll
der passende Eintrag, zeigt der Reiter einen Hinweis.

For testing, `MEOWCHAN_UPDATE_SIMULATE=<version>` makes
every check answer as if that version were the latest release: nothing is requested
and nothing is written to `update-state.json`; the next start without the variable
behaves as if it never happened. `MEOWCHAN_DISABLE_UPDATE_CHECK=1` still wins.

## First steps in 1.2.0

### Upgrade a 1.1.3 profile

1. Close 1.1.3 and any other application writing to the profile. Keep a separate
   backup of the profile and its media folders, especially media stored outside
   the profile. 1.2.0 has no downgrade path: 1.1.3 cannot continue with a profile
   that 1.2.0 has used, so keep this backup for as long as you might need 1.1.3.
   Start 1.2.0 with the existing profile.
2. The **Migrating to MeowChan 1.2.0…** window stays open while MeowChan copies
   profile files such as settings, databases, catalogs and tags. For an old
   folder named `MyProfile`, the verified snapshot is in
   `MyProfile.1.2.0/before-upgrade` and the working copy is in
   `MyProfile.1.2.0/profile`. The `MyProfile.1.2.0` folder sits next to
   `MyProfile`. Downloaded media stays at its original location, including media
   in download folders inside the old profile. **Do not delete the old 1.1.3
   profile folder.** The working copy still uses any media stored there, and
   the upgrade snapshot does not contain copies of those downloads.
3. When the migration finishes, the upgrade notice reminds you to keep the old
   folder and points to the 1.1.3 backup in **Settings → Profile backups**.

### Set up Booru

In a new profile, **Bundled sources** preselects Dobrochan Refuge and the other
listed sites except Gelbooru.com. You can change individual choices, open the content settings,
or choose **Skip sources** to keep the defaults.
Bundled sources may contain explicit content. You can change which sources are
active later under **Plugins → Sources**.

**Source maturity tiers (1.2.0):** **Danbooru**, **AIBooru**, **e621** and
**e926** are classified as **Stable** (while **4chan**, **8kun** and **Lainchan**
continue without a maturity badge). **Konachan**, **yande.re**, **Safebooru.org**,
**Gelbooru.com** and **Derpibooru** carry a **Beta** badge with a short boundary
note: Safebooru.org and Gelbooru.com DAPI omit verifiable original file sizes,
Gelbooru.com also requires an API key and numeric user ID and withholds
watchers in 1.2.0, and Derpibooru originals additionally require an MD5
checksum. The separate **Szurubooru** template stays **Experimental**. Display
tier updates never rewrite existing profiles, keep your saved switches active,
and leave all size/MD5 checks strict.

1. Open **Booru** from the footer or **More**, or press Ctrl+Shift+B
   (Command+Shift+B on macOS). On first opening, choose the profile's content
   ceiling and click **Save content rules**. **General and sensitive (g/s)** is
   preselected. The ceiling applies across Booru sources, including to watcher
   downloads and to the display of saved Booru media in Media and the gallery.
   Reopen **Content rules** on the Booru page to change it or edit the tag blacklist.
2. Select **AIBooru**, enter a tag and choose **Search**. A disabled source in
   the picker is marked **Disabled**. Select it and choose **Enable** in the
   tab. **Post link or ID → Look up post** shows metadata and available previews.
   Choose **Download original** to queue an available original. Manage credentials and permissions under
   [**Settings → Sources / Accounts**](#booru-accounts).

For your own Szurubooru site, set `InstanceOrigin` to its HTTPS origin (for example
`https://booru.example/`) in a copy of `plugins/sources/Szurubooru.cs`. Install the copy with **Plugins → Add plugin…**,
restart and select **Szurubooru (hostname)** in Booru. The instance must allow
anonymous reads at its HTTPS root and serve media on the same origin. You can
search tags and look up a post by ID or instance link. [Szurubooru setup](../plugins/Official/Szurubooru/README.md)

With **Restore Booru searches on startup**, valid tag queries and post links
reopen as drafts for the same source and instance. A field you cleared stays
empty. Incomplete links and text mixed with links stay in the current session.
The last executed search is saved separately.

Older Derpibooru tabs saved in format V2 can contain a pasted image link
reduced to its number. On import, a bare number follows the stored mode:
Tags searches for that number and Post opens the image with that ID.

AIBooru has its own source switch. If it is off, select **AIBooru · Disabled**
in the **Booru** source picker and click **Enable** in the tab.
With **General only (g)**, MeowChan limits AIBooru tag searches and watcher
queries to `rating:g` and checks each returned post before displaying it
or fetching media. **Open search in browser** keeps that restriction for a
saved search after restart, even if you have since relaxed the setting.

The blacklist hides matching results and shows a count. Watchers skip filtered
posts, and changing the rules preserves originals already on disk. As you type
a tag, **From your catalog** suggests tags from locally known posts for the
selected source and instance. To reuse a completed tag search, open **Search
in another source** on its tab. MeowChan opens a new tab for that source and
lists any source-specific terms it removed. Disabled sources open with the
same **Enable** action. The Reader's **Open in Booru** link action works the
same way.

From a saved file's media menu, **Search by MD5** can look for its checksum on
an active source that supports MD5. In Media, the Danbooru batch lookup requires
permission to send local file checksums. A media tile's **All occurrences…**
action lists the source, instance and post for each Booru occurrence. When
byte-identical local originals share a tile, they keep separate occurrences.
The dialog can show source tags for a verified matching Booru original, subject
to the current content rules.

<!-- RELEASE-GALLERY-1.2.0:START:help-booru-en -->
<!--
<table>
  <tr><th>Booru Gallery (English)</th><th>Booru Watchers (English)</th></tr>
  <tr>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/booru-gallery-en-dark.png"><img src="../Assets/screenshots/1.2.0/booru-gallery-en-light.png" alt="MeowChan 1.2.0 — Booru search and inline gallery (English)"></picture></td>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/booru-watchers-en-dark.png"><img src="../Assets/screenshots/1.2.0/booru-watchers-en-light.png" alt="MeowChan 1.2.0 — Booru watchers overview (English)"></picture></td>
  </tr>
</table>
-->
<!-- RELEASE-GALLERY-1.2.0:END -->

### Return to 1.1.3

**No downgrade.** MeowChan 1.2.0 cannot convert its profile back for 1.1.3, and
1.1.3 cannot open a profile that 1.2.0 has used. The only way back is the state
before the upgrade: your own backup, or the snapshot restored as described below.
Everything you changed in 1.2.0 stays behind.

1. In **Settings → Profile backups**, find **Before upgrade** and choose
   **Return to 1.1.3…**. You can also use **Profile → Return to MeowChan 1.1.3…**
   in the app menu. Choose **Restore a copy…** and select a parent folder outside
   the old profile and the 1.2.0 folder. MeowChan creates a fresh folder and shows
   its path. Backups created by the profile-only migration restore profile files
   from the displayed date and preserve the stored media paths. Relative download
   paths are resolved from the directory you launch MeowChan in. Earlier upgrade
   snapshots restore the media files they contain. A relocation marker or a separate
   media inventory allows MeowChan to update paths to the restored copies. Very early
   snapshots with media only in `data/` and neither of these records restore those
   files but keep the stored paths, which can still point to the old profile.
2. Close 1.2.0. Launch your 1.1.3 executable with `--profile "<restored-folder>"`,
   replacing the placeholder with the displayed path. Your later 1.2.0 changes
   stay in the separate `MyProfile.1.2.0/profile` working copy.

Restored Booru tabs use the 1.2.0 tab format so pasted search-field text stays
out of backups. To reopen your original Booru tabs in 1.1.3, use the original
profile or a separate backup made with 1.1.3.

A manual 1.2.0 backup can contain posts from several Booru sources. Its
schema-2 catalog requires 1.2.0. Open that restored copy with 1.2.0 and use
the **Before upgrade** backup when returning to 1.1.3.

**Command line.** Start MeowChan with `--accept-bundled-plugins` to accept
eligible repairs and replacements for verified bundled plugins and activate them
in the same start. For an eligible replacement of a pinned build, this
permanently clears the rollback pin. For an eligible repair, it can
re-authorize existing special permissions (such as saved media-integrity
exceptions or filter data grants) for the new build. The switch itself applies
only to that launch and is not stored as a setting, but the accepted plugin
decisions are saved in the profile and continue to take effect on later starts.
You can combine it with `--profile "<folder>"` or use it with a positional
folder.

An ordinary start, including `dotnet run` without a flag, keeps previously
enabled official Booru sources available when MeowChan can verify both the
previously selected build and its compatible bundled replacement. This also
applies when switching between Release and Debug. Your saved source choices
and settings carry over. If the Danbooru update adds AIBooru or the Gelbooru
0.2 update adds Gelbooru.com to your profile, the added site starts off.

To use the added site, open **Booru**, select **AIBooru · Disabled** or
**Gelbooru (gelbooru.com) · Disabled**, and click **Enable** in the tab.
Account permissions stay with the original source. After its code changes,
review account access for the new build under **Settings → Sources / Accounts**.
In 1.2.0, account approval cannot enable Gelbooru.com watchers.

If a startup warning offers **Review bundled repairs**, open it on the affected
source or plugin card. Compare the endpoints, parameters and account declarations,
confirm the change and any listed existing rights, then restart MeowChan.

### Open a local folder and set up a local image tagger

Run `MeowChan "<folder>"` with the path to an existing directory (use
`MeowChan.exe` on Windows). The startup window lets you decide whether to open
it in a temporary session or in a profile. Choose a profile if you want to
keep using the folder source after this session.

With `MEOWCHAN_ENABLE_LOCAL_TAGGER=1`, **Local image tagger** appears on the
**Plugins** page for managing local models. Select a model manifest and review
it before importing the model. The model and its
manifest must fit the configured limits in Settings. A model import installs
files in the active profile. Changes to the model limits take effect at the
next profile start. Generating tag suggestions for real images requires a
separately approved model and CPU inference adapter.

## Erste Schritte mit 1.2.0

Zum Importieren, Verschieben und Sichern von Dateien siehe
[Verwaltete Bilder und Papierkörbe](#verwaltete-bilder-und-papierkörbe).

### Profil aus 1.1.3 übernehmen

1. Beende 1.1.3 und alle anderen Programme, die in das Profil schreiben.
   Sichere Profil und Medienordner separat, besonders extern gespeicherte
   Medien. Einen Downgrade-Pfad gibt es nicht: 1.1.3 kann ein Profil, das 1.2.0
   verwendet hat, nicht weiterverwenden. Bewahre die Sicherung deshalb auf,
   solange du 1.1.3 eventuell noch brauchst. Starte dann 1.2.0 mit dem
   bestehenden Profil.
2. Während MeowChan Profildateien wie Einstellungen, Datenbanken, Kataloge und
   Tags kopiert, siehst du das Fenster **Migration auf MeowChan 1.2.0…**. Heißt der bisherige Ordner
   `MyProfile`, liegt die geprüfte Sicherung daneben unter
   `MyProfile.1.2.0/before-upgrade` und die Arbeitskopie unter
   `MyProfile.1.2.0/profile`. Heruntergeladene Medien bleiben am ursprünglichen
   Speicherort, auch in Downloadordnern innerhalb des alten Profils.
   **Lösche den alten 1.1.3-Profilordner nicht.** Die Arbeitskopie verwendet
   weiterhin die dort gespeicherten Medien. Die Upgrade-Sicherung enthält
   keine Kopien dieser Downloads.
3. Nach der Migration erinnert dich der Upgrade-Hinweis daran, den alten
   Ordner zu behalten. Die Sicherung für 1.1.3 findest du unter
   **Einstellungen → Profilsicherungen**.

### Booru einrichten

Im neuen Profil sind unter **Quellen** die aufgeführten Websites einschließlich
Dobrochan Refuge vorausgewählt. Gelbooru.com ist ausgeschaltet. Du kannst einzelne Quellen umschalten,
die Inhaltseinstellungen öffnen oder mit **Quellen überspringen** die Vorgaben
übernehmen. Die Quellen können explizite Inhalte enthalten. Später kannst du
aktive Quellen unter **Plugins → Quellen** ändern.

**Reifegrade der Quellen (1.2.0):** **Danbooru**, **AIBooru**, **e621** und
**e926** gelten als **Stabil** (**4chan**, **8kun** und **Lainchan** laufen
weiter ohne Stufen-Label). **Konachan**, **yande.re**, **Safebooru.org**,
**Gelbooru.com** und **Derpibooru** tragen **Beta** samt Kurzhinweis zur
jeweiligen Grenze: Safebooru.org und Gelbooru.com liefern über DAPI keine
prüfbare Originalgröße, Gelbooru.com braucht zudem API-Schlüssel und numerische
Nutzer-ID und sperrt Suchbeobachtungen in 1.2.0, und Derpibooru-Originale
erfordern zusätzlich eine MD5. Die separate **Szurubooru**-Vorlage bleibt
**Experimentell**. Eine Anzeige-Hochstufung schreibt bestehende Profile nicht
um, lässt deine gespeicherten Schalter unverändert und lockert keine
Größen-/MD5-Prüfung.

1. Öffne **Booru** über die Fußleiste oder **Mehr** oder mit Strg+Umschalt+B
   (⌘⇧B auf macOS). Beim ersten Öffnen
   wählst du eine Inhaltsgrenze und speicherst die **Inhaltsregeln**.
   **Allgemein und sensibel (g/s)** ist vorausgewählt. Die Grenze gilt für
   Booru-Suchergebnisse, Beobachtungen und lokal gespeicherte Booru-Medien.
2. Wähle zum Beispiel **AIBooru**, gib einen Tag ein und wähle **Suchen**. Wähle
   bei einer als **Deaktiviert** gekennzeichneten Quelle im Tab **Aktivieren**.
   **Post-Link oder ID → Post abrufen** zeigt Metadaten und verfügbare Vorschauen.
   Mit **Original herunterladen** (kurz **Laden**) reihst du ein verfügbares Original ein.
   Unter **Downloads → Hinzufügen** fordert ein unterstützter Postlink das Original
   bei Verfügbarkeit direkt mit an. Ein Suchlink öffnet die vorausgefüllte Suche.
   Zugangsdaten und Freigaben verwaltest du unter
   [**Einstellungen → Quellen / Konten**](#booru-accounts).
3. Unter **Inhaltsregeln** kannst du die Grenze und die Tag-Sperrliste
   ändern. Ausgefilterte Treffer werden gezählt. Bereits gespeicherte
   Originale bleiben auf der Festplatte. Die Vorschläge im Suchfeld stammen
   aus dem lokalen Katalog der ausgewählten Quelle. Eine abgeschlossene Suche
   lässt sich in einem neuen Tab für eine andere Quelle wiederverwenden. Ist
   die Zielquelle deaktiviert, zeigt der Tab **Aktivieren** an. Das gilt auch
   für **In Booru öffnen** bei Links im Reader.

Der Ladefilter zeigt auf der aktuellen Ergebnisseite **Alle Treffer**, **Noch zu laden**
oder **Gespeichert**. **Noch zu laden** zeigt verfügbare Originale, für die keine
lokale Kopie und kein laufender Auftrag vorliegen. Fehlgeschlagene Aufträge und
Treffer mit unbekanntem Status findest du unter **Alle Treffer**. Beim Umschalten
bleibst du auf derselben Seite. **Alles laden** gilt für die gesamte Suche innerhalb
ihres Seitenlimits. Unterstützt die Quelle Suchbeobachtungen, speichert **Tag folgen**
im Kontextmenü eines Treffer-Tags eine Beobachtung für diesen Tag auf derselben Instanz.
Die erste erfolgreiche Prüfung erfasst den Ausgangsbestand, ohne dessen Originale zu
laden. Spätere Prüfungen reihen neue passende Originale gemäß Inhaltsregeln und
Watcher-Freigabe der Quelle ein.

Für eine eigene Szurubooru-Instanz setzt du `InstanceOrigin` in einer Kopie von
`plugins/sources/Szurubooru.cs` auf die HTTPS-Adresse der Website, etwa
`https://booru.example/`. Die Instanz muss im Stammverzeichnis liegen und
anonyme Lesezugriffe auf Posts und Medien desselben Ursprungs erlauben. Installiere
die Kopie über **Plugins → Plugin hinzufügen…**, starte neu und wähle in Booru
**Szurubooru (Hostname)** für die Tag-Suche oder einen Postabruf per ID oder Instanzlink.
Die Vorlage unterstützt weder Konten noch Suchbeobachtungen.

Für Dobrochan Refuge fügst du unter **Downloads → Hinzufügen** die Boardadresse
`https://rf.dobrochan.net/vichan/d/` oder einen Thread wie
`https://rf.dobrochan.net/vichan/d/res/1307.html` ein. Ist die Website deaktiviert,
kannst du sie unter **Plugins → Quellen** einschalten. Dateigröße und MD5 werden strikt geprüft.

Mit **Booru-Suchen beim Start wiederherstellen** öffnen sich gültige
Tag-Abfragen und Postlinks als Entwürfe für dieselbe Quelle und Instanz.
Ein bewusst geleertes Feld bleibt leer. Unvollständige Links und Text mit
eingefügten Links bleiben in der laufenden Sitzung. Die zuletzt ausgeführte
Suche wird separat gespeichert.

AIBooru ist im Setup standardmäßig aktiviert und hat einen eigenen
Quellenschalter. Ist die Quelle aus, wähle in der Quellenauswahl von **Booru**
**AIBooru · Deaktiviert** und klicke im Tab auf **Aktivieren**. Bei
**Nur allgemein (g)** beschränkt MeowChan Tag-Suchen
und Suchbeobachtungen auf AIBooru auf `rating:g` und prüft jeden Treffer
vor der Anzeige oder dem Medienabruf. Ein optionales Konto für AIBooru
kannst du unter **Einstellungen → Quellen / Konten** hinterlegen. Die
Freigaben für Suche und Einzelposts sowie für Suchbeobachtungen gelten
getrennt und nur für `aibooru.online`.

Über das Menü einer gespeicherten Datei kannst du deren MD5-Prüfsumme bei
einer aktiven Quelle mit MD5-Unterstützung suchen. Die Danbooru-Stapelprüfung
erfordert die Freigabe zum Senden der Prüfsummen. **Alle Fundstellen…** zeigt
Quelle, Instanz und Post. Identische Dateien können mehrere Fundstellen haben.
Bei verifizierten Booru-Originalen gelten für sichtbare Quell-Tags die
aktuellen Inhaltsregeln.

<!-- RELEASE-GALLERY-1.2.0:START:help-booru-de -->
<!--
<table>
  <tr><th>Booru-Galerie (Deutsch)</th><th>Booru-Watcher (Deutsch)</th></tr>
  <tr>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/booru-gallery-de-dark.png"><img src="../Assets/screenshots/1.2.0/booru-gallery-de-light.png" alt="MeowChan 1.2.0 — Booru-Suche und Galerie (Deutsch)"></picture></td>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/booru-watchers-de-dark.png"><img src="../Assets/screenshots/1.2.0/booru-watchers-de-light.png" alt="MeowChan 1.2.0 — Booru-Watcher-Übersicht (Deutsch)"></picture></td>
  </tr>
</table>
-->
<!-- RELEASE-GALLERY-1.2.0:END -->

### Zu 1.1.3 zurückkehren

**Kein Downgrade.** MeowChan 1.2.0 kann sein Profil nicht für 1.1.3
zurückwandeln, und 1.1.3 kann ein Profil, das 1.2.0 verwendet hat, nicht öffnen.
Zurück geht es nur zum Stand vor dem Upgrade: mit deiner eigenen Sicherung oder
mit der unten beschriebenen Wiederherstellung der Upgrade-Sicherung. Alles, was du
in 1.2.0 geändert hast, bleibt dabei zurück.

1. Öffne **Einstellungen → Profilsicherungen** und wähle beim Eintrag
   **Vor dem Upgrade** die Aktion **Zu 1.1.3 zurückkehren…**. Dieselbe Funktion
   findest du im App-Menü unter **Profil → Zu MeowChan 1.1.3 zurückkehren…**.
   Wähle **Kopie wiederherstellen…** und als Ziel einen übergeordneten Ordner
   außerhalb des alten Profils und des 1.2.0-Ordners. MeowChan zeigt danach den
   neuen Profilpfad. Die neue Migrationssicherung stellt die Profildateien zum
   angezeigten Sicherungszeitpunkt wieder her und behält die gespeicherten
   Medienpfade bei. Relative Downloadpfade werden vom Arbeitsverzeichnis beim
   Start aus aufgelöst. Ältere Upgrade-Sicherungen stellen enthaltene Mediendateien
   wieder her. Ein Relokationsmarker oder ein separates Medieninventar ermöglicht
   es MeowChan, Pfade auf die wiederhergestellten Kopien umzubinden. Sehr frühe
   Sicherungen mit Medien nur unter `data/` und ohne diese Angaben stellen die
   Dateien wieder her, behalten aber die gespeicherten Pfade bei. Diese können
   weiterhin auf das alte Profil zeigen.
2. Beende 1.2.0 und starte das Programm der Version 1.1.3 mit
   `--profile "<wiederhergestellter Ordner>"`. Spätere Profiländerungen bleiben
   in der 1.2.0-Arbeitskopie.

Wiederhergestellte Booru-Tabs verwenden das Tabformat von 1.2.0. Es hält
eingefügten Rohtext aus dem Suchfeld aus Sicherungen heraus. Für die
ursprünglichen Booru-Tabs in 1.1.3 verwende das bisherige Profil oder
eine separate Sicherung aus 1.1.3.

**Kommandozeile.** Starte MeowChan mit `--accept-bundled-plugins`, um verfügbare
Reparaturen und Ersatzversionen für verifizierte mitgelieferte Plugins zu
übernehmen und sie beim selben Start zu aktivieren. Bei einer bestätigbaren
Ersatzversion für einen angehefteten Build löst die Option den Rollback-Pin
dauerhaft. Bei einer Reparatur kann sie vorhandene Sonderrechte (wie
gespeicherte Medienintegritäts-Ausnahmen oder Filter-Datenfreigaben) für den
neuen Build erneut freigeben. Der Schalter selbst gilt nur für diesen Start und
wird nicht als Einstellung gespeichert, die gespeicherten Entscheidungen wirken
aber beim nächsten Start weiter. Du kannst sie mit `--profile "<Ordner>"` oder
einem direkt angegebenen Ordner kombinieren.

Beim normalen Start, auch mit `dotnet run` ohne Flag, bleiben zuvor aktivierte
offizielle Booru-Quellen verfügbar, wenn MeowChan den bisher gewählten Build und
seinen kompatiblen mitgelieferten Nachfolger verifizieren kann. Das gilt auch
beim Wechsel zwischen Release und Debug. Deine Quellenauswahl und Einstellungen
bleiben erhalten. Kommt beim Danbooru-Update AIBooru oder beim Gelbooru-0.2-Update
Gelbooru.com zum Profil hinzu, ist die neue Quelle zunächst ausgeschaltet.

Um sie einzuschalten, öffne **Booru**, wähle **AIBooru · Deaktiviert** oder
**Gelbooru (gelbooru.com) · Deaktiviert** und klicke im Tab auf **Aktivieren**.
Kontofreigaben gehören weiterhin zur bisherigen Quelle. Ändert sich ihr Code,
prüfe den Kontozugriff für den neuen Build unter **Einstellungen → Quellen / Konten**.
In 1.2.0 kann keine Kontofreigabe Watcher für Gelbooru.com aktivieren.

Bietet die Startwarnung **Gebündelte Reparaturen prüfen** an, öffne die Prüfung
auf der betroffenen Quellen- oder Pluginkarte. Vergleiche Endpunkte, Parameter
und Kontodeklarationen, bestätige die Änderung und gegebenenfalls die angezeigten
vorhandenen Rechte und starte MeowChan neu.

### Ordnerstart und lokaler Bildtagger

Starte `MeowChan "<Ordner>"` mit einem vorhandenen Verzeichnis. Unter
Windows heißt das Programm `MeowChan.exe`. Im Startfenster entscheidest du,
ob der Ordner vorübergehend oder in einem Profil geöffnet wird. Wähle ein
Profil, wenn du den Ordner nach dieser Sitzung als Quelle weiterverwenden willst.

Mit `MEOWCHAN_ENABLE_LOCAL_TAGGER=1` erscheint **Lokaler Bildtagger** auf der
Seite **Plugins**. Dort kannst du ein Modellmanifest auswählen, prüfen und das
Modell in das aktive Profil importieren. Die Grenzwerte für
Manifest, Modellgewichte und Eingabetensor stehen in den Einstellungen.
Geänderte Grenzwerte gelten ab dem nächsten Profilstart. Für Tag-Vorschläge zu
echten Bildern braucht es ein separat freigegebenes Modell und einen CPU-Inferenzadapter.

## From a package to an offline picture

1. For 1.2.0, choose the package for your OS and CPU on the [1.2.0 release page](https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.0). Extract the **whole** archive, including native libraries and notices. Start `MeowChan.exe` on Windows, `MeowChan` from a Linux archive, or the executable Linux AppImage. On macOS, open the DMG, drag `MeowChan.app` to Applications, and launch it there. Desktop packages include .NET; source builds require the pinned .NET 10 SDK. Linux requires glibc and X11/XWayland with native graphics/font dependencies. The macOS apps are ad-hoc signed and not notarized; see [macOS first-launch guidance](macos-signing.md) for manual approval in Privacy & Security. See [platform requirements](platform-support.md).
2. Open Settings, choose your download folder and media rules, and Save. New downloads from running thread and board watches use the saved folder. Accepted downloads and retries keep their destination across restarts.
3. Paste a thread or board URL into Downloads and choose Add. Commas and newlines separate multiple URLs. Enter imports; Shift+Enter inserts a newline. Each URL receives its own result. Plugins lists the registered adapters and their capabilities; registration does not prove the site is currently reachable.
4. Let media download. Progress means **saved / selected media**, with rule exclusions separate. A living thread remains watched even at 100%. New watches capture posts by default; older restored watches can be media-only until capture is explicitly enabled. **Pause all downloads and checks** in the title bar pauses source checks and active transfers across the session. The Pausing state remains until cancellation has quiesced; Resume retries unfinished work.
5. Open Archive. Select the thread to inspect it, double-click its card or row
   to open the Reader, or right-click for **Read posts**, **Open in gallery** and
   **Export as HTML**. Downloads thread rows also open the reader on double-click;
   use Shift+Enter or the context menu for the gallery. Board rows open their
   details instead. Open **Posts** in Downloads Details to preview a captured
   post and its media. Double-click a post or press Enter to open it in the
   Reader. Saved media remain usable offline. [Downloads mini reader](#downloads-mini-reader)

The header uses words beside the rates: **Down / Up** for network traffic and
**Read / Write** for disk traffic (German: **Download / Upload**, **Lesen / Schreiben**),
without Network/Disk headings, arrows or single-letter direction labels. (The
optional header icons described under [Statistics and disk traffic](#statistics-and-disk-traffic)
replace the words with symbols and arrows.) It can
show two graphs, each with two separate series: Down and Read are solid with a
filled area; Up and Write are dashed. The categories are not summed. **Auto**
keeps both categories available in every work view where the header layout fits; click the header rates or graphs to open
**Status → Statistics**. These are MeowChan application-payload and media-I/O measurements,
not system-wide traffic, and are separate from saved/selected media progress.

### Desktop view defaults

A new profile (an absent or empty profile folder) starts in **Simple**, so
Archive and Media are footer buttons from the first start. An existing profile
whose settings have no view mode, or whose view preference is invalid, falls
back to **Barebones**. A valid saved **Barebones**, **Simple** or **Advanced**
choice, including one recovered from a valid settings backup, remains unchanged.
Use the footer view selector to switch.

The footer groups destinations as **Work** (Downloads, Archive, Media, Tagging, Booru), **Set up**
(Rules, Plugins) and **Observe** (Status), followed by
**More** (German: **Mehr**) and **Settings**. The current work view and available
width decide which destinations stay directly in the footer. **More** contains
only destinations moved out of the footer. When the current page is in **More**, the
button's tooltip and accessible name identify it and the menu marks its entry.
Booru has a footer button by default in Simple and Advanced when there
is room. Barebones and narrow windows can move it under **More**. The ⋯ app menu
includes **Booru search and watchers…** while Booru is available. You can also
open it from **Media → More → Open Booru** or with its shortcut. **Tagging** (German: **Taggen**) is a numbered footer page right
after Media; it is under More in Barebones. How the Ctrl/Cmd+digit keys number these
pages is described once under [Page shortcuts and footer numbering](#page-shortcuts-and-footer-numbering).
In German the destination order is
**Downloads, Archiv, Medien, Taggen, Booru | Regeln, Plugins | Status**, followed by
**Mehr** and **Einstellungen**. The display switch is described under
[Booru page and display switch](#booru-page-and-display-switch).

**Continue reading** (German: **Weiterlesen**) is the book button beside the
history arrow in the header. The pair appears when the feature is enabled and a
saved reading position or history entry is known. It remains visible while the
reader or gallery is open. The book opens the newest saved place. The arrow opens
the history list, which you can also open with right-click or the Menu key. Tab
to either button and press Enter to use it. The app menu's **Continue reading**
entry and its shortcut open the history when a thread is open and resume the
newest saved place elsewhere.

### Toolbar layout

Primary actions stay at the left of the toolbar; presentation controls sit at the
right when there is room. In Archive these are **Columns** and the compact
**List/Table** pair. Downloads has **View** and **Details**. Tagging has **View**,
**List/Grid** and **Help**.

**View** (**Alt+V**) is a flyout, not a menu. Its sections depend on the page:
**Show** switches panes and bars, **Arrange** places and locks them, and pages add
**Tiles**, **Posts** or **Playback**. Changes apply immediately and the flyout stays
open. **Tab** and the arrow keys move between controls, **Space** toggles, **Esc**
closes the flyout and returns focus to the button. **Reset view** and the link to
all settings are at the bottom.

**Deutsch:** **Ansicht** (**Alt+V**) ist ein Flyout, kein Menü. Die Abschnitte
hängen von der Seite ab: **Anzeigen** schaltet Leisten ein und aus, **Anordnen**
platziert und sperrt sie, dazu kommen je nach Seite **Kacheln**, **Posts** oder
**Wiedergabe**. Änderungen wirken sofort, das Flyout bleibt offen. **Tab** und die
Pfeiltasten wechseln die Bedienelemente, die **Leertaste** schaltet um, **Esc**
schließt das Flyout und setzt den Fokus zurück auf den Knopf. Unten stehen
**Ansicht zurücksetzen** und der Weg zu allen Einstellungen.

Actions stay directly on the toolbar as long as they fit, so a wide window shows
more of them than a narrow one. Only when the width runs out do actions move
into the **More** menu (the **…** button at the end of the bar), in a fixed order
for each toolbar: the same width and the same state always give the same bar,
and an action that fits again returns to the bar. The **More** button appears
only when the menu holds at least one available action; it never opens empty.
Rare or secondary actions stay in a menu even in a wide window. Where this guide
says that a toolbar action is under **More**, it can sit directly on the bar when
there is room.

**Customize toolbar…** (EN): Right-click a toolbar (or press the menu key,
Shift+F10, or Control-click on macOS) and choose **Customize toolbar…** on the
toolbars of the reader, the archive results and header, Downloads, the media
library header and the gallery. In the dialog, tick **On the bar** for the
actions that stay on the bar (the others always sit under **More**), tick
**Pinned** so that an action leaves the bar last when the window is narrow,
reorder with the handle or **Alt+↑/↓** (**⌥↑/↓** on macOS), and choose **Icons and
text** or **Icons only**. **Restore defaults** resets the shown actions, and
**Restore toolbar defaults** in the context menu clears the customization of that
bar. The layout is saved per profile and is part of the settings export. Where
you customize a bar, your order replaces the fixed order described above; actions
that the current state requires stay visible.

**Leiste anpassen…** (DE): Klicke mit der rechten Maustaste auf eine Leiste (oder
nutze die Menütaste, Umschalt+F10 bzw. unter macOS Strg-Klick) und wähle **Leiste
anpassen…** bei den Leisten von Reader, Archiv-Ergebnissen und -Kopf, Downloads,
Kopf der Medienbibliothek und Galerie. Im Dialog markierst du unter **Auf der
Leiste** die Aktionen, die auf der Leiste bleiben (alle anderen stehen immer unter
**Mehr**), unter **Angeheftet** die Aktionen, die bei schmalem Fenster als letzte
die Leiste verlassen, sortierst mit dem Griff oder **Alt+↑/↓** (unter macOS
**⌥↑/↓**) und wählst **Icons und Text** oder **Nur Icons**. **Standard
wiederherstellen** setzt die gezeigten Aktionen zurück, **Leisten-Standard
wiederherstellen** im Kontextmenü löscht die Anpassung dieser Leiste. Das Layout
wird je Profil gespeichert und ist Teil des Einstellungsexports. Wo du eine Leiste
anpasst, ersetzt deine Reihenfolge die oben beschriebene feste Reihenfolge;
Aktionen, die der aktuelle Zustand verlangt, bleiben sichtbar.

### Integrated work-view behavior

The integrated work-view behavior covers **Downloads**, **Archive**, **Reader**,
**Gallery**, **Media**, **Booru**, **Rules**, **Plugins**,
**Diagnostics and Statistics** within **Status**, **Settings**, and **dialogs and
menus**. Barebones (German: **Minimal**), Simple (**Einfach**) and
Advanced (**Erweitert**) change how much is shown directly, not whether the data
can be reached. The work view decides which settings groups and buttons are shown
directly; the rest is under **More** (**Mehr**), **More filters** (**Weitere Filter**),
**More settings** (**Weitere Einstellungen**) or **More options** (**Weitere Optionen**),
as appropriate. Shortcuts continue to work in every work view. Data, applied
filters, validation or integrity warnings, and other safety state stay reachable
on the page.

- **Downloads:** the URL intake, thread identity and progress remain available;
  list tools such as search, columns, copied URLs and details can move into **More**.
- **Archive:** search, applied filters and result state remain visible. Reduced
  filter fields use **More filters**; result actions such as layout, favorites,
  columns, HTML export, reader groups, saved searches and bookmarks remain
  reachable from the page.
- **Reader:** the way back, state messages, tabs and saved-media data stay
  available. Reader tools and media-tab actions can move into the same **More**
  menu without hiding capture, live-follow, errors or active state.
- **Gallery:** rating, media tags and slideshow controls are under More in
  Barebones and on the toolbar from Simple on; shortcut help joins them in
  Advanced. The playback mode and the slideshow's seconds per image stay under
  More in every view; the slideshow button stays on the bar. A chosen or running slideshow keeps its toggle on the
  toolbar even in Barebones. Back, favorite state, position, video transport,
  errors and integrity warnings are never reduced; the post-panel toggle stays
  directly available. Shortcuts work in every view.
- **Media:** search, filter state and the **Order** bar stay available. Refresh,
  shuffling, export and less common filters move to **More** or **More filters**;
  active filters and selections remain visible.
- **Booru:** search input, search mode, Search/Cancel, results, the watcher list
  on sources that support watchers, and safety notices stay available in every work view. **Download original** and
  watcher check/pause/remove stay direct; result browser/copy actions move to
  More in Barebones. **Restart from now** and catalog usage are under More in
  Barebones and Simple and directly available in Advanced. Hiding Booru with its
  separate display switch is not a work-view reduction or a watcher pause.
- **Rules, Plugins:** the edited scope, fields and Save/Discard
  remain available in Rules. The shared Plugins page keeps source
  identity, integrity consent, observed watches and errors available in its source
  details; plugin repair, activation and draft safety stay available in its plugin
  details. Less common actions have a labelled **More** route. **Plugin details**
  (German: **Plugin-Details**) opens the second level; **Back to source**
  (**Zurück zur Quelle**) returns to the source without changing pages.
  **Plugin details** (German: **Plugin-Details**) and **Show in Plugins** (German:
  **In Plugins zeigen**) routes refer to this same shared page, not two footer destinations.
- **Status (Diagnostics and Statistics):** Diagnostics starts with its filters
  collapsed in Barebones; a non-default filter opens the group. **Check now**,
  retrying the selection and showing it in Downloads stay directly available.
  Copy moves under More in Barebones; retrying all filtered entries stays under
  More in Barebones and Simple. Statistics keeps current values, history and
  source rows visible in every view; **Reset statistics** is under More in
  Barebones and Simple, directly available in Advanced, and always asks first.
- **Settings:** Barebones keeps the core settings direct and the six extra
  groups collapsed. Simple opens interface extras, download extras, reading/media
  and behavior; storage limits and the keyboard-shortcuts group remain collapsed.
  Advanced
  opens all six groups. A changed or invalid field opens its group; the settings
  search covers every group and opens the setting it jumps to. Save/Discard,
  errors and the free-space reserve are never hidden inside those groups.
- **Dialogs and menus:** board-admission text rules start collapsed only in
  Barebones; export update/backup options start collapsed in Barebones and Simple.
  Active rules or an update in progress open the relevant section. Previews,
  confirmations, integrity consent and explicit manager dialogs are not reduced.
  The tray menu and macOS menu bar remain complete in every view.

Use **Switch work view** (German: **Arbeitsansicht wechseln**) in the app menu to
cycle Barebones → Simple → Advanced → Barebones; it has no default shortcut, but
can be rebound. Existing profiles affected by the reduction can show a one-time
notice with **Switch to Advanced** (**Zu Erweitert wechseln**) and **Got it**
(**Verstanden**). This does not silently change the saved view.

In the gallery, **Tags** and **Tag…** open the quick tag panel in the
slot of the post panel instead of a dialog; it follows the post panel's work-view
row, placement and controls hold. See [Gallery tag panel](#gallery-tag-panel).
Media, reader attachments and Archive media tiles use a small tag popover;
the gallery panel can change tags on explicitly marked media together.

For a read-only comparison of the defaults, open Settings → **Work views**;
see [Work-view overview and switch notice](#work-view-overview-and-switch-notice).

### Language packs

In Settings, choose **Language** and Save. Alongside English and German, the app
bundles **Español, Français, Русский, 简体中文, 日本語, 한국어, Português (Brasil),
Čeština, Italiano and Polski**; every one is marked **Untested**. No separate pack
download is needed: from 1.2.0 these languages are stored compressed inside the app
and loaded only when you choose one and save, without a restart. Optional custom
JSON packs in the profile's `LanguagePacks` folder continue to work. These are
AI-authored preview translations with text, plural and
terminology reviews, but without qualified native-speaker or native-UI acceptance; missing
translations fall back to English.
Catalog coverage is not complete-UI localization: some legacy and vendor controls
still use English. Linux users need suitable installed CJK fonts for the CJK packs.
See the [bundled-pack limitations](../Desktop/Localization/Packs/README.md#known-english-surfaces).

### Add results and rejected URLs

To review several addresses before adding them, open **Downloads → ⋯ → Collect
links…**. The window starts with the URL field’s contents. Paste or type more
addresses, choose **Review clipboard links**, or drop links on the list. Review
targets and duplicates locally, optionally **Group by target**, then choose
**Add selected links** to submit the checked entries. Entries from disabled
sources and addresses with existing download work stay visible in the review.

Um mehrere Adressen vor dem Hinzufügen zu prüfen, öffne **Downloads → ⋯ →
Links sammeln…**. Der Inhalt des URL-Felds wird übernommen. Füge weitere
Adressen ein, wähle **Links aus Zwischenablage prüfen** oder ziehe Links auf
die Liste. Prüfe Ziele und Duplikate lokal. Du kannst **Nach Ziel gruppieren**
und mit **Ausgewählte Links hinzufügen** die markierten Einträge übergeben.
Die Liste zeigt auch Adressen aus deaktivierten Quellen und Adressen mit
bestehenden Downloadaufträgen.

After adding a batch in Downloads, each URL has its own result. If accepted or
already-present entries are mixed with rejected ones, **Problems only (n)**
(German: **Nur Probleme (n)**) hides the non-problem rows in the report; it changes
neither the watches nor the download queue. If every row is a problem, there is
nothing to filter and this checkbox is not shown.

After a successful Add the first new watch is selected and scrolled into view in its
list; the keyboard focus stays in the Add field, so the next address can be pasted at
once. A URL that was already watched gets a **Show in list** button right below the
result line (German: **In Liste zeigen**), also while the report is collapsed. The red
rejection banner and the result line each have a close button, and **Esc** closes them
while the focus is inside; the next Add clears them as before.

Removing watches (Delete, the menu or **Remove** in the details) always offers one
**Undo** button for everything removed at once, even when information notifications are
off in Settings. The files stay; the restored watches are new watches, so their position
and priority are not restored.

Whenever any URLs were rejected, **Put rejected back into the field** (German:
**Abgelehnte zurück ins Feld**) returns those URLs to the Add input, once each, so you can
correct them and choose Add again. Invalid, unsupported, failed and skipped
entries count as rejected; **Already present** does not. If you have edited the
input since submission, that text is kept and only missing rejected URLs are
appended. This action itself adds nothing.

The interface calls ongoing observation **watch** (German: **beobachten**).
**Show details** (**Details anzeigen**) opens details in Downloads, Archive and
Plugins; it is not a command to start watching or downloading.

The details bar of the selected watch shows a label beside each action icon
while the row has room. **Check** (German: **Prüfen**) starts the next check of
the watch; boards check differently, and that full wording stays in the tooltip
and the screen-reader name. When space runs out, optional actions such as
**Export** and **Retry missing media** (German: **Exportieren** and
**Fehlende Medien laden**) move into **More** first; after that the labels give
way from right to left. The action icons themselves always stay on the row.
Drag the edge to resize the details column from 288 to 1200 px, with at least
480 px reserved for the Downloads list. Double-click the edge to cycle through
320, 560 and 880 px as space permits. MeowChan remembers the width.

Die Detailleiste der ausgewählten Beobachtung zeigt neben jedem Aktionssymbol
eine Beschriftung, solange die Zeile Platz hat. **Prüfen** startet die nächste
Prüfung der Beobachtung; Boards prüfen anders, und diese vollständige
Bezeichnung bleibt im Tooltip und im Screenreader-Namen. Wird der Platz knapp,
wandern optionale Aktionen wie **Exportieren** und **Fehlende Medien laden**
zuerst in **Mehr**; danach weichen die Beschriftungen von rechts nach links.
Die Symbole selbst bleiben immer in der Zeile. Ziehe am Rand, um die Detailspalte
zwischen 288 und 1200 px zu verbreitern oder zu verschmälern. Für die Downloads-Liste
bleiben mindestens 480 px frei. Ein Doppelklick auf den Rand wechselt je nach Platz
durch 320, 560 und 880 px. MeowChan merkt sich die Breite.

With **Auto** placement, the details appear below the list in narrow windows.
Drag the horizontal grip to resize them. Hold Shift to drag between the snap
points. Double-click the grip, or press Enter while it has focus, to cycle
through **Compact**, **Half**, and **Large** as room permits. Up and Down on the
grip adjust the height in 16-DIP steps. Home selects Large and End selects Compact.

The header buttons collapse the details to a bar or show them at **Full height**.
Full height hides the list and keeps the URL field visible. The previous and
next buttons follow the current list order and filters. Press Esc in the
details to show the list again. Alt+Up and Alt+Down change the size,
and Alt+Shift+Enter toggles Full height. In the details settings, choose the
height below the list and how many list rows to keep. MeowChan remembers the
height below the list across restarts. Full height lasts for the current visit.

Bei Position **Automatisch** stehen die Details in schmalen Fenstern unter der
Liste. Ziehe am waagerechten Griff und halte für freies Ziehen zwischen den
Rastpunkten Umschalt gedrückt. Doppelklick oder Eingabe am Griff wechselt je nach
Platz zwischen **Kompakt**, **Halb** und **Groß**. Pfeil auf und ab ändern die Höhe
am Griff in 16-DIP-Schritten. Pos1 wählt Groß, Ende wählt Kompakt.

Die Knöpfe im Kopf klappen die Details zur **Leiste** ein oder zeigen sie in
**Voller Höhe**. Dann bleibt das URL-Feld sichtbar, und die Pfeile im Kopf
blättern in der aktuellen Listenreihenfolge und Filterung. Esc in den Details
stellt die Liste wieder her. Alt+Pfeil auf und ab wechselt die Größe,
Alt+Umschalt+Eingabe schaltet Volle Höhe um. In den Detail-Einstellungen lässt
sich einstellen, welche Höhe das Dock haben soll und wie viele Zeilen die
Liste mindestens behält. MeowChan merkt sich die Höhe unter der Liste über
Neustarts hinweg. Volle Höhe gilt bis zum Schließen oder Platzierungswechsel.

To save a single thread as it stands, enter its address in **Downloads**, open
**⋯** beside the URL field and choose **Archive thread once**. If the field is
empty, MeowChan uses the address on the clipboard. Downloads shows the progress
of the snapshot and its media. A thread you already watch keeps its regular
schedule. You can start a regular watch after the one-time archive completes
or you stop the request.

A profile used by 1.2.0, including its one-time archive requests, cannot be
downgraded to 1.1.3. To run 1.1.3 again, use a backup made before the upgrade.
[Upgrading and backups](#upgrading-and-backups)

Um den aktuellen Stand eines einzelnen Threads zu archivieren, gib seine
Adresse unter **Downloads** ein. Öffne **⋯** neben dem URL-Feld und wähle
**Thread einmal archivieren**. Ist das Feld leer, verwendet MeowChan die
Adresse aus der Zwischenablage. Unter Downloads siehst du den Fortschritt der
Erfassung und der Medien. Ein bereits beobachteter Thread behält seinen
regulären Prüftakt. Nach Abschluss oder Abbruch des einmaligen Auftrags kannst
du den Thread zur Beobachtung hinzufügen.

Ein von 1.2.0 verwendetes Profil, samt Einmalaufträgen, lässt sich nicht auf
1.1.3 zurückstufen. Um 1.1.3 wieder zu nutzen, verwende eine Sicherung von vor
dem Upgrade. [Upgrade und Sicherungen](#upgrading-and-backups)

#### Import a public video link

In **Downloads**, open **⋯** next to the URL field and choose **Import video link…**.
Enter one public YouTube video URL or X (Twitter) status URL, check the displayed
import folder, and choose **Download and import**. The finished video appears in
**Media**. Install yt-dlp separately and make it available on the PATH used by
MeowChan. Some videos also need FFmpeg available to yt-dlp.

The video must play without signing in. Playlist and channel links are not
supported. Pasting into the Downloads URL field, using **Add**, or enabling
clipboard monitoring does not start a video import. Single-video import via
`yt-dlp` is classified as **Beta**: supported websites depend on the installed
`yt-dlp` version.

### Moving from GChan

[Deutsch](user-guide/gchan-umstieg.md)

In GChan, choose **Copy all thread URLs**. The clipboard contains a
comma-separated list in this format:

```text
https://boards.4chan.org/g/thread/123,https://boards.4chan.org/g/thread/456
```

1. Open **Downloads** in MeowChan, paste your own copied URLs into the URL field
   and select **Add**. The addresses above illustrate the format.

2. Check the [result for each URL](#add-results-and-rejected-urls). **Added** means
   a new watch was created. **Already watched** means it was already in MeowChan.
   If the summary shows **rejected** entries, expand the report to see why. For
   example, an address with no supported source shows **Unsupported URL**.
   **Put rejected back into the field** lets you correct those entries and retry.
   If one URL is new, one is already watched and one is unsupported, the summary
   reads **1 added · 1 already watched · 1 rejected**.

3. Copy any board URLs separately. Paste a board address such as
   `https://boards.4chan.org/g/` and choose **Add**. For a new board, the
   [board preview](#board-admission-and-exclusions) opens by default. Review which
   threads are checked, then choose **Apply all boards and watch** when ready.

In **Downloads**, **Copy list URLs (n)** sits to the left of **View**
and moves into the list toolbar’s **…** menu in a narrow layout. It copies URLs
from the active **Threads** or **Boards** tab, each URL once and one per line.
With a filter active, **Copy result URLs (n)** copies only the matching entries.
You can also focus the **Threads** list, check or clear its filter, and use **Ctrl+A** then **Ctrl+C**
(**⌘A** then **⌘C** on macOS). The selection is scoped to the active tab and
filter. Adding a watch by URL starts from the source as it is now. GChan’s
download progress, already downloaded IDs and saved posts stay in GChan.

In Downloads, open **View** (**Alt+V**) to choose columns for the current table
under **Rows** and to place or lock the details panel under **Arrange**. The
**Details** button still opens and closes the panel. Its ⋯ menu offers placement,
**Lock layout** and **More view options…**. **Reset view** resets the current
table’s columns and, when layout is unlocked, the details panel’s placement and size.

**Deutsch:** **Ansicht** (**Alt+V**) bündelt die Spalten der aktiven Tabelle
unter **Zeilen** und die Position und Sperre des Detailbereichs unter
**Anordnen**. **Details** klappt den Bereich auf und zu. Sein ⋯ bietet die
Positionen, **Layout sperren** und **Weitere Ansichtsoptionen…**. **Ansicht
zurücksetzen** stellt die Spalten wieder her. Bei entsperrtem Layout setzt es auch Position und Größe des Detailbereichs zurück.

#### Bring over saved files

For example, suppose your old `GChan Downloads` folder contains `g/123/image.png`
and `g/123/clip.webm`. Try one of these paths:

- **Keep the files where they are.** In **Settings → Storage and limits →
  Media folders**, select **Add folder…** and choose `GChan Downloads`. Turn on
  **Include subfolders** for this example. Check **Media → Folders** for the two
  files. MeowChan reads the [folder](#read-only-media-folders) in place and leaves
  its contents untouched.
- **Import a named batch.** Choose **Import files…** from the app menu and add
  `image.png` and `clip.webm`. Review the SHA-256 duplicate check, name the batch,
  and start the [import](#importing-your-own-files). New files are copied into
  `meowchan-import/` under your MeowChan download folder. Exact matches already in
  the library are linked. If files were copied, **Show batch** opens them in
  **Media** under **Own imports**.

Both paths make files available in Media. Reader posts and their attachment
links require captured post data. Keep GChan’s HTML pages with their associated
files and subfolders so their relative links still work when opened in a browser.
Set your download path, check interval and parallel downloads manually in
MeowChan’s **Settings**.

### Clipboard URL monitor

**Scan clipboard for URLs** in Settings → **Session and window** is off by default. Enable it
and Save to opt into passive checks, approximately every two seconds while the
app is open, restored and ready. Blocking dialogs or imports defer scanning.
Manual Add, tray import and paste actions remain available without this opt-in.
When the setting was already on at startup, the first eligible read is only a
baseline: unchanged startup text is not offered, even if sources finish loading
later. Copy different text to start ordinary detection. Explicitly saving
OFF → ON instead evaluates the current clipboard value.
A hidden or tray-running app may continue checking. Suggestions are not shown
while the main window is hidden or minimized; some reader/gallery views also
suppress them. The monitor never forces the app to the foreground.

Supported board/thread URLs that are not already watched appear in a passive
banner, not an automatically opened popup. By default, texts larger than 64 KiB
(measured as UTF-8) and more than the first 32 HTTP(S) URL candidates are not
searched, but both limits are configurable in Settings → **Storage and limits**
(**Clipboard: text searched (KiB)** and **Clipboard: URLs checked per read**).
The allowed ranges are 4–4096 KiB and 1–500 URLs. Invalid or unsupported
candidates can use the URL budget. The platform clipboard read may already have
materialized the full text before the size check. A skipped text or truncated
URL batch has an explanatory notice. Detection alone adds no watches and starts
no downloads. Click **Add URLs (Enter)**, or focus that button and press
Enter/Space, to submit the offer through the normal Add flow. Enter in the
preview or another field does not accept the suggestion. **Dismiss**, or Escape
inside the suggestion panel, rejects it. The confirmed list is the displayed
frozen batch, without a second clipboard read. Saving new clipboard text or URL
limits withdraws any stale offer and re-evaluates the current clipboard under
the new limits while respecting deliberate dismissals for unchanged text and
active hosts.

The monitor does not keep a persistent clipboard history. This is not a blanket
claim that no URL can occur in diagnostics: if optional performance diagnostics
are active, classified URL targets may be retained in that bounded in-memory
diagnostic run even before confirmation. This is not a blanket no-logging
guarantee. See the [detailed clipboard and download limits guide (German)](user-guide/clipboard-and-download-limits.md).

### Close and minimize to tray

Settings provides independent **Close to tray** and **Minimize to tray** checkboxes
(German: **Beim Schließen in den Infobereich** and **In den Infobereich minimieren**).
Close controls whether closing the window sends it to the tray. Minimize controls
the minimize button. Both start off in new profiles. With an available tray, the
enabled action hides the window and removes its taskbar entry. Click the tray icon
or choose Open to restore it. Exit ends the application even when Close to tray is
enabled.

On Linux, hiding waits for a registered StatusNotifier host and this process's
registered icon. A missing or unresponsive tray keeps taskbar access. Losing the
host while hidden restores the window automatically. Existing profiles migrate
the old Minimize to tray setting to Close to tray and leave the new Minimize to
tray preference off, preserving the previous close behavior.

On macOS, **⌘W**, **File → Close window** and the red window button hide the main
window. MeowChan stays in the Dock and downloads continue. Click its Dock icon
or choose **Show MeowChan** in the Dock menu to return to the same page and
window state. You can also switch to MeowChan with **⌘Tab** and reopen it.
The Dock actions also restore a minimized window or one hidden by
**Close to tray**. To quit, press **⌘Q** or choose **Quit** in the application menu.

**Deutsch**

Unter macOS blenden **⌘W**, **Ablage → Fenster schließen** und der rote
Fensterknopf das Hauptfenster aus. MeowChan bleibt im Dock und Downloads laufen
weiter. Ein Klick auf das Dock-Symbol oder **MeowChan anzeigen** im Dock-Menü
bringt dieselbe Seite und denselben Fensterzustand zurück. Das gilt auch für ein
minimiertes Fenster oder eines, das im Infobereich verborgen ist. Du kannst auch
mit **⌘Tab** zu MeowChan wechseln und das Fenster wieder öffnen. Zum Beenden
drückst du **⌘Q** oder wählst **Beenden** im App-Menü.

### Board admission and exclusions

The board-admission wizard is enabled by default. Before adding a pasted batch,
it previews catalog threads and lets you filter literal, case-insensitive text in
the title, opening post or both, then adjust individual checkboxes. Includes match
any include rule; any exclude wins, with explicit per-thread choices overriding
text rules. Preview shows reasons and counts. It uses catalog metadata, without
fetching every thread or downloading media. Cancelling cancels the whole pasted
batch before any watch is added.

Removed board threads remain durably excluded until explicitly reactivated.
Editing a board's filters affects future admissions: existing watches continue
and are not silently removed. The wizard labels existing manual/discovered
watches. **Clear this board's text rules** (German: **Textregeln dieses Boards
entfernen**) only changes the active board's draft, retaining individual
exceptions, removed-thread exclusions and explicit reactivations. Other boards
keep their rules. The preview updates locally without another catalog request,
and the dialog stays open for review and tab switching.

Choose **Apply all boards and monitor** to commit the prepared choices together.
Every board's preview must load successfully and every text rule must contain
search text; an empty catalog is valid. If a preview fails, retry its catalog or
cancel. Retrying preserves prepared rules and individual choices. There is no
partial admission from the dialog; errors during subsequent admission are still
reported separately per URL. Cancel or Escape discards all dialog changes,
including the setting for bypassing future previews, before any watch is added.
Bypassing future previews remains a separate explicit setting. Policies/exclusions
persist independently of Save URLs on exit.

### Danbooru search and watchers

This section covers the Danbooru workflow. See [Set up Booru](#set-up-booru)
for 1.2.0 content rules and the other packaged sources.

Danbooru is a public, read-only post-search source, not a board source. Open
the **Booru** main page from the footer or **More**, with Ctrl+Shift+B (Command+Shift+B on macOS) or its digit, or use **Booru
search and watchers…** in the ⋯ app menu to reach the same page. To search Danbooru,
select the active Danbooru source. Merely opening the page sends no new search;
previously saved active watchers still follow their schedule.

Use the local download filter above the results to see **All results**, **To download**
or **Saved** on the current page. **To download** shows posts with an available
original and a confirmed absence of a local copy or pending request. Under **All results**, you
can see pending requests, failures and posts whose local state is still unknown.
Switching the filter keeps the current search and page. **Download all** still
applies to the whole search within its page limit.

The size beside a saved original in the result list comes from the confirmed
local download. The size in the result details comes from the provider and can
differ. Older saved originals without a recorded local download size show no
byte count in the saved status.

On sources that support watchers, use **Follow tag** in a result tag’s context menu
to watch that tag on the same source and instance. The first successful check records
the baseline without downloading existing originals. Later checks queue new matches
subject to the profile’s Booru content rules and the source’s watcher permissions.

#### Booru page and display switch

**English:** Booru is a main page after Tagging in the Work group. The footer, F1
help and **More** follow that order. From 1.1.1, Booru is shown by default for new
profiles and profiles that used the old default footer. Saved hide choices stay in
effect. You can also use **Booru search and watchers…** in the ⋯ app menu or
**Media → More → Open Booru**. Ctrl+Shift+B (Command+Shift+B on macOS) stays
fixed. With the default footer, Booru takes **Ctrl+5**. If you hide its footer
button in the layout, it moves to **More** and takes **Ctrl+8**.
[Page shortcuts and footer numbering](#page-shortcuts-and-footer-numbering) lists
the other digits. A saved binding of another command, for example a saved Plugins
binding on Ctrl+6 or Ctrl+8, takes precedence over the Booru default and keeps its meaning.
F1 can still list a hidden or unavailable page binding. Availability controls whether the shortcut opens the page.

**Show Booru actions** (Settings → **Interface → Footer**, on by default) is a saved,
profile-wide display switch for the Booru page and the Danbooru tools. It is offered
when Booru services are composed; without that composition the Booru destinations are
absent. The switch has no footer check box and no app-menu twin any more. Turning it off
hides the Booru entries in the footer, More and app menu, as well as Media → More →
**Open Booru**; its page shortcut does not open the hidden page. If Booru is selected,
the shell returns to Downloads. Turning it back on makes the page reachable again and
keeps the unsent draft while the same source composition remains. To hide only the footer button, use the footer list above the switch. This is
display only, not source authorization, plugin activation or a watcher pause. Sources,
watchers and downloads keep running under their existing pause, cooldown and
availability rules. Showing Booru does not automatically resume a paused watcher,
submit a search or bypass those rules.

**Deutsch:** **Booru** ist eine Hauptseite hinter Taggen in der Gruppe Arbeit.
Fußleiste, F1-Hilfe und **Mehr** folgen dieser Reihenfolge. Seit 1.1.1 wird Booru
in neuen Profilen und in Profilen mit der alten Standard-Fußleiste angezeigt.
Gespeicherte Ausblendungen bleiben wirksam. Du kannst die Seite auch über
**Booru-Suche und Suchbeobachtungen…** im ⋯-Appmenü oder über **Medien → Mehr →
Booru öffnen** öffnen. Strg+Umschalt+B (⌘⇧B auf macOS) bleibt fest. In der
Standard-Fußleiste hat Booru **Strg+5**. Blendest du den Fußleistenknopf in der
Liste aus, wandert Booru nach **Mehr** und erhält **Strg+8**. Die anderen Ziffern
stehen unter [Seitentasten und Fußleistenzählung](#page-shortcuts-and-footer-numbering).
Eine gespeicherte Belegung eines anderen Befehls, etwa Plugins auf Strg+6
oder Strg+8, hat Vorrang vor dem Booru-Standard und behält ihre Bedeutung.

**Booru-Aktionen anzeigen** (Einstellungen → **Oberfläche → Fußleiste**, standardmäßig
an) ist ein gespeicherter, profilweiter Anzeigeschalter für die Booru-Seite und die
Danbooru-Werkzeuge. Ohne eingebundene Booru-Dienste fehlen die Booru-Ziele. Den
Fußleisten-Haken und die Appmenü-Entsprechung gibt es nicht mehr. Ausschalten
blendet die Booru-Einträge in Fußleiste, Mehr und Appmenü sowie Medien → Mehr →
**Booru öffnen** aus; das Seitenkürzel öffnet keine ausgeblendete Seite. Von der
gewählten Booru-Seite geht es zu Downloads zurück. Wiederanzeigen macht sie erneut
erreichbar und bewahrt den ungesendeten Entwurf, solange dieselbe Quelleneinbindung
besteht. Wenn du nur den Fußleistenknopf ausblenden möchtest, nutze die Liste über dem Schalter. Das ist nur Anzeige, keine
Quellenautorisierung, Plugin-Aktivierung oder Suchbeobachtungspause. Quellen,
Suchbeobachtungen und Downloads laufen nach ihren bisherigen Pausen-, Cooldown- und
Verfügbarkeitsregeln weiter. Anzeigen setzt keine pausierte Suchbeobachtung automatisch
fort, sendet keine Suche und umgeht diese Regeln nicht.

**View** (**Alt+V**) opens the display options next to **Details**. In **Grid**,
use **Tiles** to change size, thumbnail fit and when tile information appears.
Right-click **List / Grid / Gallery** for the same choices. Tile information
set to **On hover** also appears when the tile has keyboard focus.

**Deutsch:** **Ansicht** (**Alt+V**) öffnet die Optionen neben **Details**. Im
**Raster** stellst du unter **Kacheln** Größe, Zuschnitt und Sichtbarkeit der
Kachel-Infos ein. Ein Rechtsklick auf **Liste / Raster / Galerie** führt zu
denselben Optionen. Bei **Überfahren** erscheinen Kachel-Infos auch am
Tastaturfokus.

#### Content profiles and preview privacy

In **Booru → Content rules → Content profiles**, duplicate the default profile
to keep a second rating ceiling, blacklist and preview setting. Choose **Show
previews**, **Blur previews** or **Hide previews** for allowed posts rated
sensitive or higher. Choose **Save and use selected profile**. With two or more
profiles, you can switch between them in the Booru header.

On the Booru toolbar, **Preview privacy** also blurs otherwise visible Booru
previews for this session. Hidden previews stay hidden. Hover over a blurred
preview or focus it and hold **V** to reveal it temporarily. When content rules
or preview permissions change, MeowChan withdraws loaded previews that are no
longer allowed and discards results from superseded loads. While the
switch is on, search history and pinned tags are hidden and new searches are
omitted from the local history. Switch it off to see your existing entries.
Searches you submit still contact the source.

Unter **Booru → Inhaltsregeln → Inhaltsprofile** kannst du das Standardprofil
duplizieren und eine andere Einstufungsgrenze, Tag-Sperrliste und
Vorschau-Einstellung speichern. Für erlaubte Posts ab „sensibel“ stehen
**Vorschauen anzeigen**, **Vorschauen weichzeichnen** und **Vorschauen
ausblenden** zur Wahl. Wähle **Speichern und ausgewähltes Profil verwenden**.
Ab zwei Profilen kannst du oben in Booru zwischen ihnen wechseln.

**Privatmodus für Vorschauen** in der Booru-Werkzeugleiste zeichnet für diese
Sitzung auch sonst sichtbare Booru-Vorschauen weich. Ausgeblendete Vorschauen
bleiben verborgen. Fahre zum vorübergehenden Anzeigen über eine weichgezeichnete
Vorschau oder fokussiere sie und halte **V**. Ändern sich Inhaltsregeln oder
Vorschaufreigaben, zieht MeowChan bereits geladene, nicht mehr erlaubte Vorschauen
zurück und verwirft veraltete Ladeergebnisse. Suchverlauf und Pins
bleiben bei aktivem Schalter verborgen, neue Suchen werden nicht im lokalen
Verlauf erfasst. Nach dem Ausschalten siehst du die bisherigen Einträge wieder.
Abgeschickte Suchen erreichen weiterhin die Quelle.

#### Booru accounts

**English:** MeowChan reads from Booru providers; it does not post, edit or vote
there. Whether you can read anonymously depends on the source.
Open **Settings → Sources / Accounts**, or select the source under
**Plugins → Sources** and choose **Manage account** when available. If a Booru
search or single-post lookup reports that an account is required, **Manage
account** in that message opens the account for the source and instance that
handled the request. **Save account** stores the credentials in the system keyring. **Test** shows the fields
and destination host before a one-time request. Use **Allow for search and
single posts** and, where offered, **Allow for watchers** for ongoing use.
**Remove access** revokes local use immediately. If the keyring is locked,
unlock it and choose **Remove access** again to finish deletion. **Manage API
key at provider** opens the provider page for managing or revoking the key.

- **AIBooru** works anonymously. An optional account takes a username and API
  key, as do the separate accounts for Danbooru, e621 and e926. AIBooru's test
  checks reachability. Both permissions apply only to `aibooru.online`.
- **Gelbooru (gelbooru.com)** starts disabled. In **Booru**, select
  **Gelbooru (gelbooru.com) · Disabled** in the source picker and click **Enable** in the tab.
  Then save an API key and numeric **User ID**. MeowChan
  sends DAPI requests for searches and single posts only after their approval.
  Gelbooru.com watchers are unavailable in 1.2.0 even with account approval.
  Safebooru.org is a separate, anonymous source that supports tag searches and
  single posts without watchers.
- **Derpibooru** supports **Tag search** and **Post link or ID**. It uses
  numbered result pages. The query limit is eight tags plus one `rating:` term.
  Guest requests use the site's default filter. With an approved optional API
  key, requests use the account's filter. MeowChan's content rules apply in
  both cases. The Booru page hides watcher controls for this source.

Profile transfers, backups and upgrade copies exclude account selections.
New manual and upgrade backups also discard Booru tab inputs containing pasted
Gelbooru account fields.

**Deutsch:** Öffne **Einstellungen → Quellen / Konten** oder wähle die Quelle
unter **Plugins → Quellen** und, sofern angeboten, **Konto verwalten**.
Meldet die Booru-Suche oder der Abruf eines Einzelposts, dass ein Konto erforderlich
ist, öffnet **Konto verwalten** direkt in der Meldung das Konto der Quelle und
Instanz, an die die Anfrage ging.
**Konto speichern** legt die Zugangsdaten im Systemschlüsselbund ab. **Testen**
zeigt vor einer einmaligen Anfrage die Felder und den Zielhost. Für die laufende
Nutzung wählst du **Für Suche und Einzelposts freigeben** und, sofern angeboten,
**Für Watcher freigeben**. **Zugang entfernen** widerruft die lokale Nutzung
sofort. Ist der Schlüsselbund gesperrt, entsperre ihn und wähle erneut
**Zugang entfernen**, um die Löschung abzuschließen. **API-Schlüssel beim Anbieter
verwalten** öffnet die Anbieterseite zur Verwaltung oder zum Widerruf des Schlüssels.

- **AIBooru** funktioniert anonym. Ein optionales Konto verwendet **Benutzername**
  und **API-Schlüssel**, ebenso die getrennten Konten für Danbooru, e621 und e926.
  Der AIBooru-Test prüft die Erreichbarkeit. Beide Freigaben gelten nur für
  `aibooru.online`.
- **Gelbooru (gelbooru.com)** startet deaktiviert. Wähle in der Quellenauswahl
  von **Booru** **Gelbooru (gelbooru.com) · Deaktiviert** und klicke im Tab auf **Aktivieren**.
  Speichere dann einen **API-Schlüssel** und die numerische **Benutzer-ID**.
  MeowChan sendet DAPI-Anfragen für Suchen und Einzelposts erst nach deren
  Freigabe. Watcher für Gelbooru.com sind in 1.2.0 auch mit Kontofreigabe
  nicht verfügbar.
  Safebooru.org ist eine eigene anonyme Quelle für Tag-Suchen und Einzelposts ohne Watcher.
- **Derpibooru** bietet **Tag-Suche** und **Post-Link oder ID**. Die Ergebnisse
  stehen auf nummerierten Seiten. Pro Abfrage sind bis zu acht Tags und ein
  `rating:`-Term möglich. Ohne Konto gilt der Standardfilter der Website, mit
  freigegebenem **API-Schlüssel** der Kontofilter. MeowChans Inhaltsregeln gelten
  in beiden Fällen. Bei dieser Quelle blendet Booru die Suchbeobachtungen aus.

Profiltransfers, Sicherungen und Upgrade-Kopien übernehmen keine Kontozuordnungen.
Neue manuelle Sicherungen und Upgrade-Sicherungen verwerfen auch Booru-Tab-Eingaben
mit eingefügten Gelbooru-Kontofeldern.

#### Search and one-shot originals

For Danbooru, choose **Tag search**, enter up to two tags and one optional `rating:` term, and
press **Search**. Positive and negative (`-tag`) occurrences both count toward the
two-tag limit. MeowChan normalizes separators to spaces but adds no hidden terms
or automatic `g,s` filter. A new search defaults to 5 pages of 20 posts. The Booru search page limit in Settings accepts 1 to 1000.
In 1.2.0 the profile's content rules still govern which posts are shown and can
be downloaded.
In the list or grid, use the arrows below the results or enter a page number and
press **Enter**. **Escape** restores the current page number. While the last
page is unknown, the next arrow loads another page. In Gallery, the arrows move
between posts. Open the **Page** menu to change the result page. Its tooltip and
accessible status name the query for the current results.

Unter der Liste oder dem Raster wechselst du mit den Pfeilen die Ergebnisseite.
Du kannst auch die Seitennummer eingeben und **Enter** drücken. **Esc** stellt
die aktuelle Seitennummer wieder her. Solange die letzte Seite unbekannt ist,
lädt der nächste Pfeil weitere Ergebnisse. In der Galerie blätterst du mit den
Pfeilen durch die Posts. Die Ergebnisseite wechselst du im Menü **Seite**.
The search field's tooltip explains the query syntax and how originals are queued.

In the Booru search toolbar, open **Search history** to reuse a recent
completed tag search, or **Pinned tags** to keep individual provider tags.
At narrow widths, both actions are in the toolbar’s **More**
menu. These lists belong to the current profile, source and instance. Choosing
a search or tag fills the search field. Press **Search** when ready. You can
remove individual entries or clear the history for this source instance.
In **Settings → Storage and limits → Archive, media index & export history**,
the three Booru limits default to 20 searches, 12 pins per source instance and
32 source instances per list. Each limit accepts 1–64. Lowering a limit shows
only the newest entries or most recently changed source lists. The next change
to that list saves the shortened version.

Öffne in der Booru-Suchleiste **Suchverlauf**, um eine kürzlich abgeschlossene
Tag-Suche zu übernehmen. Unter **Angeheftete Tags** kannst du einzelne
Quellen-Tags bereithalten. Bei wenig Platz findest du
beides unter **Mehr**. Die Listen gehören zum aktuellen Profil, zur Quelle und
zur Instanz. Deine Auswahl füllt das Suchfeld. Mit **Suchen** schickst du die
Anfrage ab. Du kannst einzelne Einträge entfernen oder den Verlauf dieser
Quelleninstanz löschen.
Unter **Einstellungen → Speicher und Grenzen → Archiv, Medienindex & Exporthistorie**
gelten standardmäßig 20 Suchen und 12 Pins je Quelleninstanz sowie 32 Quelleninstanzen
je Liste. Für jede Grenze sind 1–64 zulässig. Beim Senken bleiben die neuesten
Einträge oder die zuletzt geänderten Quellenlisten sichtbar. Die nächste
Änderung an der jeweiligen Liste speichert die gekürzte Fassung.

On the **Booru** page, choose **Post link or ID** and **Look up post**.
Looking up a single post shows provider metadata and available previews. It
does not create a watcher or queue the original. If the original is available,
choose **Download original** (**Download** in the compact list) to hand it to the normal download queue.
Submitting a supported post URL through **Downloads → Add** runs the lookup and
requests its original if available. A search URL or site URL only opens and
prefills the Booru page; it does not submit a search. In a batch with
several search addresses, only the last one prefills the page; the others are
reported as unused. When the URL belongs to a known disabled source, **Enable**
next to the Downloads URL field enables the source and submits the address.

`safebooru.donmai.us` links refer to Danbooru, not another shipped provider. A
Safebooru search visibly prefills `rating:g` when no rating term was supplied;
you can remove it before **Search**. This is an explicit address-derived term,
not a hidden filter on ordinary Danbooru searches. A post link refers to the
same post regardless of the alias or attached search context.

A card's **Open post in browser** and **Copy link** actions use its canonical
provider post page. Opening it in a browser can contact the provider.
A post loaded from a search records that search as
where it was found; a post loaded by link or number records no search provenance.
Preview and sample variants never silently replace a missing, restricted or
withdrawn original. The displayed reason explains why **Download original** is
unavailable. Provider size/hash verification still applies. Already queued or
saved posts are not admitted as a second active download; additional search,
one-shot and watcher findings retain their provenance.

#### Reopen a closed Booru tab

On the **Booru** page, press **Ctrl+Shift+T** (**Command+Shift+T** on macOS) to
bring back the last search tab you closed in this session. The tab keeps its
source, instance and search text. Its scroll position returns when the results
are available. Reopening applies the current content rules and account access.

Auf der Seite **Booru** öffnet **Strg+Umschalt+T** (**Befehlstaste+Umschalt+T**
unter macOS) den zuletzt in dieser Sitzung geschlossenen Such-Tab. Quelle,
Instanz und Suchtext bleiben erhalten. Sobald Ergebnisse verfügbar sind,
kehrt die Scrollposition zurück. Beim Wiederöffnen gelten die aktuellen
Inhaltsregeln und Kontofreigaben.

#### Browse result previews

In **Settings → Reading & media**, enable **Enlarge Media and Booru tiles on
hover** and choose **Save**. Rest the pointer on an image in **Media** or
**Booru → Grid** to enlarge the still preview already on its tile. A video
tile can show its existing poster. Hover enlargement is unavailable for blurred
or hidden Booru previews, even while you temporarily reveal a blurred image. Move
away, scroll or press **Esc** to close an enlarged preview.

Aktiviere unter **Einstellungen → Lesen & Medien** die Option **Medien- und
Booru-Kacheln beim Überfahren vergrößern** und speichere. Halte den Mauszeiger
in **Medien** oder **Booru → Raster** kurz über ein Bild. Das vorhandene
Vorschaubild erscheint größer, bei Videos das vorhandene Standbild. Für
weichgezeichnete oder ausgeblendete Booru-Vorschauen bleibt die Vergrößerung
gesperrt, auch wenn du ein weichgezeichnetes Bild kurz einblendest. Bewege
den Zeiger weg, scrolle oder drücke **Esc**, um die vergrößerte Vorschau zu schließen.

Choose **Gallery** above the results, or press **Enter** or double-click a
result to open it. In **Details**, the header summarizes the provider rating,
score, dimensions, format and file size when available. Choose **Save** on the
row under the preview to queue the original. During the download you can cancel
from the same spot. **Saved** opens the local copy in **Media** when it is
available. Use a saved result’s context menu to rate it, add your own tags or
mark it as a favorite.

**Source tags** are grouped by category below the actions. Click a tag to add
it to the search field. Hold **Shift** or **Alt** while clicking to exclude it.
Right-click for more actions. Use **Search** when the draft is ready. Expand
a long tag group with **+ n more**. **Info** holds the full file details and
opens by default in a top or bottom dock. At the ends of the result page, the
arrows in **Details** go to the last result of the previous page or the first
result of the next page. In **Gallery**, confirm on the end card to turn the page.

In the grid, a tile shows its provider rating and score while you hover over it
or focus it with the keyboard. Use **Tile info** in the view menu to show these
details all the time or hide them. **Open in new window** remembers its last
normal size and position.

Öffne einen Treffer mit **Enter**, einem Doppelklick oder über **Galerie**.
In **Details** stehen Anbieterbewertung, Punktzahl, Maße, Format und Dateigröße
im Kopf, soweit vorhanden. Mit **Speichern** unter der Vorschau legst du das
Original in die Download-Warteschlange. Während des Downloads kannst du dort
abbrechen. **Gespeichert** springt zur lokalen Datei in **Medien**, sofern sie
verfügbar ist. Über das Kontextmenü gespeicherter Treffer kannst du bewerten,
eigene Tags vergeben oder einen Favoriten setzen.

Unter der Aktionszeile stehen **Quelltags** nach Kategorie. Ein Klick fügt
einen Tag ins Suchfeld ein. Halte beim Klick **Umschalt** oder **Alt** gedrückt,
um ihn auszuschließen. Rechtsklick öffnet weitere Aktionen. Mit **Suchen**
schickst du den Entwurf ab. **+ n weitere** klappt lange Tag-Gruppen auf.
Unter **Info** stehen die ausführlichen Dateiangaben. Oben oder unten
angedockt ist dieser Abschnitt offen. Am Seitenrand blättern die Pfeile in
**Details** zum letzten Treffer der vorigen Seite oder zum ersten der nächsten.
In der **Galerie** bestätigst du den Seitenwechsel auf der Endkarte.

Im Raster zeigt eine Kachel Anbieterbewertung und Punktzahl beim Überfahren
oder wenn du sie per Tastatur fokussierst. Im Ansichtsmenü kannst du die
**Kachel-Infos** immer anzeigen oder ausschalten. **In neuem Fenster öffnen**
merkt sich die letzte normale Größe und Position.

In the gallery toolbar, the quiet navigation actions carry a label beside their
icon while the bar has room, like **Download original**: opening the post on the
source and opening the gallery in a new window. The full action names stay in
the tooltips and screen-reader names when a label no longer fits.

In der Galerieleiste tragen die stillen Navigationsaktionen eine
Beschriftung neben dem Symbol, solange die Leiste Platz hat, wie
**Original herunterladen**: das Öffnen des Posts auf der Quelle und das Öffnen
der Galerie in einem neuen Fenster. Die vollständigen Namen bleiben in Tooltips
und Screenreader-Namen, wenn eine Beschriftung nicht mehr passt.

Both viewers show the preview already fetched by Search when available. The gallery
may fetch the provider's larger, reduced-size **sample** for the currently open
result only. The gallery settings limit the download size (MiB), pixel count,
response time, and decoded image width. Moving to another result or closing the
viewer cancels the pending sample request. **Download original** or its keyboard
shortcut explicitly queues the original.

| Key or action | In the Booru result viewer |
| --- | --- |
| Left / Right, Up / Down, Previous / Next | Move within the current result page and stop at either end |
| Home / End | Jump to the first or last result on the page |
| Space / Enter on the picture | Select or deselect the displayed result |
| Selection checkbox | Share the same per-image selection with the result card; closing and reopening on the same result page keeps it |
| **Download original**, Ctrl+E (Command+E on macOS) | Queue or retry the displayed original |
| F11 (also Control+Command+F on macOS) | Toggle fullscreen |
| Escape in Details | Return focus to the result or gallery stage and keep Details open |
| Escape / Close | Return to the previous results view or close the popout |

The download key follows your customized **Export** shortcut for originals. Availability,
restrictions and queue deduplication still apply; selection alone never starts a
download. Tab and native Space/Enter activation remain available on the toolbar
controls. Local-media rating and tagging actions do not apply to these previews.

#### Saved watchers

On the **Booru** page, open **Watchers**. **Open search in MeowChan** opens or
reuses a search tab for that watcher's query, source and instance. **View
findings in Downloads** takes you to the same watcher under **Downloads → Booru
Watchers**.
On the watcher card, **Open post in browser** opens the provider page for the
latest available finding. **Copy link** copies its address.

**Downloads → Booru Watchers (n)** lists this profile's watchers across active
sources; the number in the tab title is the watcher count. **Show:** filters by
status (**All**, **Active**, **Checking**, **Paused** and **Blocked**, each with
its count). The filter stays hidden while there is at most one watcher and **All**
is chosen. **+ New watcher…** opens Booru search, where you start watching.

Select a row to see its source, last and next check, and findings. Downloads
shows check times in a compact local format; the card on the Booru page uses
relative times with the exact time in a tooltip. The details offer **Check
now**, **Pause** or **Resume**, **Open in Booru**, **Open latest saved file** and
a **⋯** (**More actions**) menu. Right-click a row, or focus it and press
**Shift+F10** or the **Menu key**, for the row's context menu. **Check now** and
**Open in Booru** use the watcher's source and instance; **Open in Booru** takes
you to its card. If available, **Account…** opens the account for that source.

Under **Settings → Storage and limits → Advanced: background, tray & pacing**,
set **Booru watcher interval** to change the time between regular automatic
checks (default: 60 minutes; range: 60–10,080 minutes). Saving updates **Next
check** immediately. For example, 360 minutes means about six hours after the
last check. Manual checks, pauses and provider cooldowns still apply as before.

MeowChan 1.2.0 does not run or create Gelbooru.com watchers. Existing watchers
remain listed, but **Check now** is disabled and **Account…** is not offered
for them. The API key and numeric user ID are still required for search and
individual post lookups; no account action unlocks watchers. While the global
session pause is on, both the Booru page and Downloads show automatic checks as
paused.

For a watcher that supports removal, choose **Remove** in the **⋯** menu or the
row's context menu, or press **Delete** on the focused row. MeowChan asks “Remove
the watcher for …?” in place; confirming ends only that watcher and updates the
tab count. Downloaded media, provider metadata, findings and your own tags stay.
If watchers are withheld for the source (as for Gelbooru.com), **Remove** is
blocked too, including via **Delete**.

**Pause for 1 hour** and **Pause until tomorrow** in the row menu set a
deadline, which the list shows in your local time. Tomorrow starts at local
midnight. After the deadline, automatic checks return to their schedule, even
if you close and reopen MeowChan. **Resume now** ends the pause early. Any
provider cooldown still applies. The regular **Pause** lasts until you choose
**Resume**.

Restoring a MeowChan profile backup keeps its saved pause deadlines. If an
older MeowChan version rewrites the watcher catalog, choose **Resume** for
watchers whose saved deadlines can no longer be matched.

**Findings (n)** lists posts recorded for this watcher that pass your content
rules. The newest findings appear first, eight per page, one line each (status,
post number and local time for today, or a short date for earlier finds). The
row tooltip shows the time in the compact local format. Use **Previous page** and **Next
page** to move through the list. The summary counts all findings allowed by your
content rules, across pages and regardless of the **n new** filter. It omits
zero values:
**saved**, **queued**, **cancelled** and **not downloaded**; originals whose file
cannot be found show as **unavailable locally**. When a saved link points to a
missing file, its row shows **Local link, file unavailable**.

A button labelled **n new** marks findings since your last visit. Select it to
show just those findings, and select it again to see all findings allowed by your content
rules. The first visit sets the starting point for all those findings, including
later pages. A finding previously hidden by your rules can count as new when
first allowed.

Select a finding and choose **Open post** to open or reuse a post tab
for its source, instance and post ID. A new search or post tab can make the
usual request to that source. For a finding marked **Saved**,
**Show in Media** takes you to the saved original.

Expand **Last check report** on the Booru card or at the end of the Downloads
watcher details. The report lists each visible new finding with its observed queue
result. A queued original shows as saved after its verified catalog link and
local file are available. For skipped posts, the report shows the reason
observed by the queue. The report covers one check, follows your current Booru
content rules and is retained after restart. An older profile can show an empty
report placeholder until a new check has been recorded.

**Deutsch:** Öffne auf der Seite **Booru** die **Suchbeobachtungen**. **Suche in
MeowChan öffnen** öffnet oder verwendet einen Suchtab mit der Abfrage, Quelle
und Instanz dieser Suchbeobachtung. **Funde in Downloads ansehen** öffnet
dieselbe Suchbeobachtung unter **Downloads → Booru-Suchbeobachtungen**. Auf der Karte öffnet
**Post im Browser öffnen** die Anbieterseite zum neuesten verfügbaren Fund.
**Link kopieren** kopiert dessen Adresse.

**Downloads → Booru-Suchbeobachtungen (n)** zeigt die Suchbeobachtungen dieses Profils über
aktive Quellen hinweg; die Zahl im Reitertitel ist die Anzahl der Suchbeobachtungen.
**Anzeigen:** filtert nach Status (**Alle**, **Aktiv**, **Wird geprüft**,
**Pausiert** und **Blockiert**, jeweils mit Anzahl). Bei höchstens einem Watcher
und gewähltem **Alle** bleibt der Filter ausgeblendet. **+ Neuer Watcher…** öffnet
die Booru-Suche, von der aus du beobachten kannst.

Wähle eine Zeile, um Quelle, letzte und nächste Prüfung sowie die Funde zu
sehen. Downloads zeigt Prüfzeiten in einem kompakten lokalen Format; auf der
Booru-Karte stehen relative Zeiten mit der genauen Zeit im Tooltip. Die Details
bieten **Jetzt prüfen**, **Pausieren** oder **Fortsetzen**, **In Booru öffnen**,
**Neueste gespeicherte Datei öffnen** und das Menü **⋯** (**Weitere Aktionen**).
Per Rechtsklick oder mit **Shift+F10** bzw. der **Menütaste** auf der fokussierten
Zeile öffnest du das Kontextmenü dieser Zeile. **Jetzt prüfen** und **In Booru
öffnen** verwenden Quelle und Instanz der Suchbeobachtung; **In Booru öffnen**
führt zu ihrer Karte. Falls vorhanden, öffnet **Konto…** das Konto dieser Quelle.

Unter **Einstellungen → Speicher und Grenzen → Erweitert: Hintergrund, Tray &
Taktung** stellst du das **Intervall der Booru-Suchbeobachtungen** für reguläre
automatische Prüfungen ein (Standard: 60 Minuten; Bereich: 60–10.080 Minuten).
Speichern aktualisiert **Nächste Prüfung** sofort. Bei 360 Minuten liegt sie
etwa sechs Stunden nach der letzten Prüfung. Manuelle Prüfungen, Pausen und
Anbieter-Wartezeiten gelten unverändert.

MeowChan 1.2.0 legt keine Watcher für Gelbooru.com an und führt keine aus.
Gespeicherte Watcher bleiben sichtbar, aber **Jetzt prüfen** ist deaktiviert und
**Konto…** wird für sie nicht angeboten. API-Schlüssel und numerische Nutzer-ID
sind weiterhin für Suche und Einzelpostabrufe nötig; keine Kontoaktion schaltet
Watcher frei. Solange die globale Sitzungspause aktiv ist, zeigen die Booru-Seite
und Downloads automatische Prüfungen als pausiert.

Wenn sich eine Suchbeobachtung entfernen lässt, wähle **Entfernen** im Menü
**⋯** oder im Kontextmenü der Zeile oder drücke **Entf** auf der fokussierten
Zeile. MeowChan fragt direkt an der Stelle „Suchbeobachtung für … entfernen?“;
mit der Bestätigung endet nur diese Suchbeobachtung und die Zahl im Reiter wird
aktualisiert. Geladene Medien, Metadaten, Funde und eigene Tags bleiben erhalten.
Bei Quellen, deren Watcher gesperrt sind (etwa Gelbooru.com), ist auch
**Entfernen** gesperrt, einschließlich **Entf**.

**1 Stunde pausieren** und **Bis morgen pausieren** im Zeilenmenü setzen eine
Frist. Die Liste zeigt sie in deiner Ortszeit. Morgen beginnt um Mitternacht
Ortszeit. Danach laufen automatische Prüfungen wieder nach Plan, auch wenn
du MeowChan zwischenzeitlich schließt. **Jetzt fortsetzen** beendet die Pause
vorzeitig. Eine Wartezeit des Anbieters gilt weiter. **Pausieren** ohne Frist
gilt bis **Fortsetzen**.

Eine MeowChan-Profilsicherung übernimmt beim Wiederherstellen die gespeicherten
Pausenfristen. Wenn eine ältere MeowChan-Version den Watcher-Katalog neu
schreibt, wähle für Suchbeobachtungen ohne zuordenbare Frist **Fortsetzen**.

**Funde (n)** zeigt die für diese Suchbeobachtung erfassten Posts, die deinen
Inhaltsregeln entsprechen. Die neuesten Funde stehen oben, acht pro Seite,
jeweils in einer Zeile (Status, Postnummer und für heutige Funde die Ortszeit,
sonst ein kurzes Datum). Der Tooltip zeigt den Zeitpunkt im kompakten lokalen
Format. Mit **Vorherige Seite** und **Nächste Seite** blätterst du durch
die Liste. Die Summenzeile zählt alle nach deinen Inhaltsregeln verfügbaren
Funde, über alle Seiten und unabhängig vom Filter **n neu**. Sie lässt
Nullwerte weg: **gespeichert**, **in
Warteschlange**, **abgebrochen** und **nicht geladen**; Originale, deren Datei
nicht auffindbar ist, erscheinen als **lokal nicht verfügbar**. Ist eine
verknüpfte Datei nicht erreichbar, steht in der Zeile **Lokal verknüpft, Datei
nicht verfügbar**.

Eine Schaltfläche mit der Beschriftung **n neu** kennzeichnet Funde seit dem
letzten Besuch. Wähle sie, um nur diese Funde zu sehen; erneutes Wählen zeigt
alle nach deinen Inhaltsregeln zulässigen Funde. Der erste Besuch setzt den
Ausgangspunkt für diese Funde einschließlich der Folgeseiten. Ein bisher
ausgefilterter Fund kann als neu zählen, wenn deine Regeln ihn erstmals zulassen.

Wähle einen Fund und dann **Post öffnen**, um einen Posttab für
Quelle, Instanz und Post-ID zu öffnen oder wiederzuverwenden. Ein neuer Such-
oder Posttab kann die übliche Anfrage an diese Quelle senden. Bei einem
als **Gespeichert** markierten Fund führt **In Medien zeigen** zum Original.

Klappe auf der Booru-Karte oder ganz unten in den Details unter Downloads den
**Bericht der letzten Prüfung** auf. Dort steht für jeden sichtbaren neuen Fund, wie die Warteschlange
ihn behandelt hat. Ein eingereihtes Original erscheint als gespeichert, sobald
der verifizierte Kataloglink und die lokale Datei verfügbar sind. Übersprungene
Funde zeigen den von der Warteschlange gemeldeten Grund. Die Fundbilanz umfasst
eine Prüfung, folgt deinen aktuellen Booru-Inhaltsregeln und bleibt nach dem
Neustart erhalten. In älteren Profilen erscheint bis zur nächsten erfassten
Prüfung ein Leerhinweis.

- **Watch** saves the query. The first successful check records the starting point
  without downloading existing originals. Later checks queue new matches.
  Automatic checks normally run once an hour while the app and source are ready.
- **Check now.** Requests one bounded check independent of that interval. On a
  paused watcher it leaves the watcher paused and schedules nothing further.
  One check can require more than one HTTP request because of paging and bounded
  retries, including on a paused watcher. Removed watchers and provider cooldowns
  send nothing.
- **Pause and Resume.** Pause stops automatic checks for this watcher; originals
  already admitted follow the ordinary queue rules. Resume enables the schedule
  again without bypassing a cooldown. While the global session pause is on,
  automatic watcher checks do not start. An automatic check already running only
  finishes the page it is reading. **Check now** still runs one manual check,
  without unpausing the session or bypassing provider cooldowns. After Resume,
  automatic checks continue below the saved cursor; individual pauses and cooldowns
  are kept.
- **More new posts than one check covers.** Each check reads no more than 5 pages
  of 20 posts. If its budget runs out, a saved post-ID cursor continues below the
  oldest post read on a later check. A partial check is not reported as complete.
  If the remaining new posts can no longer be reached, the watcher says so and
  offers **Restart from now**. That accepts the gap: it ends the watcher without
  deleting local data and creates a new one for the same search with a fresh
  baseline. Posts in the gap are not downloaded; files already downloaded stay.
- **Remove.** For sources that allow watcher commands, this ends the watcher
  but keeps downloaded media, provider metadata, findings and your own tags.
  Use the Booru card or **Downloads → Booru Watchers** (**⋯** menu, context menu
  or **Delete**). Creating a watcher later creates a new observation.
- **Plugin disabled or quitting.** While the Danbooru plugin is disabled or not
  running, new searches, lookups, **Download original** and watcher commands are
  refused with a notice that the plugin is not available, and no watcher check
  runs. A check still in flight when the plugin is disabled is discarded and
  establishes no baseline. Originals already accepted into the download queue
  stay there under the ordinary queue rules; saved watchers and the local
  catalog remain. Enabling the plugin again restarts watcher scheduling from the
  saved catalog. Once shutdown begins, watchers stop first and new Danbooru
  requests are refused.

When an automatic check finishes after adding originals to the download queue,
MeowChan shows one information notification titled **Booru watcher**. It names
the watcher and the number of originals added. This follows the information-popup
setting; it is not a notification for every provider hit.

#### Local links to Media

**English:** A saved result can offer **Show in Media**. For a watcher, select a
saved original in **Findings** to use the same action. It applies the
filters for the result’s source, instance and post and focuses the matching local media tile.
This does not fetch the post or download its original. A stale saved link or a
missing/filtered-out local tile is reported rather than replaced with another
post. In Media → **More**, **Open Booru** is available when a Booru source is active
or available to enable and **Show Booru actions** is on. It opens the Booru page without starting a search.
It uses the same main-page route as the footer and app menu, not a second window.

**Deutsch:** Ein gespeichertes Ergebnis kann **In Medien zeigen** anbieten. Wähle
bei einer Suchbeobachtung unter **Funde** ein gespeichertes Original, um
dieselbe Aktion zu nutzen. Sie filtert nach Quelle, Instanz und Post des Treffers
und fokussiert die passende lokale Medienkachel. Dabei wird weder
der Post abgerufen noch sein Original heruntergeladen. Ein veralteter Speicherlink
oder eine fehlende/ausgefilterte lokale Kachel wird gemeldet, nicht durch einen
anderen Post ersetzt. Unter Medien → **Mehr** öffnet **Booru öffnen** die Booru-Seite,
wenn eine Booru-Quelle aktiv oder aktivierbar und **Booru-Aktionen anzeigen** eingeschaltet ist,
ohne eine Suche zu starten. Das ist dieselbe Hauptseite wie über Fußleiste und
Appmenü, kein zweites Fenster.

#### Waiting, local data and offline use

Metadata sends start at least one second apart. HTTP 429 causes a provider-wide
pause of at least 60 seconds. The Retry-After maximum defaults to **24 hours** and
is configurable from **1 to 168 hours** in Settings as **Danbooru Retry-After
cooldown maximum (hours)**. A valid longer provider wait is capped at that setting;
missing, invalid, expired or shorter values keep the minimum. Date arithmetic
also saturates at the technical maximum representable date; this does not remove
the configured cap.

Lowering the setting can shorten an existing in-memory provider pause when the
host next checks it; it does not promise an immediate watcher check. It neither
resumes a paused watcher nor automatically replays a failed search or post lookup.
A 429 ends the current metadata job without retry. Later eligible work uses a new
job and still obeys pacing and pause state; it does not change the submitted query
or add a rating filter.

HTTP 502/503 permits at most one retry, no earlier than two seconds after the
failed response. A longer valid Retry-After is bounded by the live configured cap,
and the retry must fall strictly before the job deadline. Otherwise the job fails
with a budget notice rather than waiting beyond its lifetime. For a second 502/503
response returned to the plugin, a valid Retry-After beyond the live cap is bounded
too; it does not authorize another host retry. A metadata operation has at most 20 sends
including retries, a 120-second lifetime including waits and a 15-second deadline
per response. Metadata response limits are 2 MiB on the wire and 4 MiB decoded.
These are fixed transport safeguards, not a promise that a search always returns
100 posts.

The local Danbooru catalog of posts, findings and watchers has a configurable
write limit under Settings → **Storage and limits**. It defaults to 32 MiB and
can be set from 8 to 128 MiB. From 75 %, the watcher area of the Booru page
warns and names the setting. Lowering it does not delete data or prevent reading
an otherwise valid existing catalog; growth can be refused until you raise the
setting. Storage failures are distinct from provider cooldowns and must not be
dismissed by deleting the catalog.

After a successful original download, use **Media**, the gallery and favorites
offline. Provider, post ID/link, score, rating, source tags/categories and findings
remain available after restart. A new search or watcher check needs a connection;
a failed remote request does not erase the local library. Source tags stay separate
from your own tags and provider ratings from your local 1–5 rating.

Danbooru searches and watchers use the public, read-only API with bounded
search and watcher checks. An optional [API account](#booru-accounts) can authorize reads.
This workflow does not support uploads, remote voting or tag edits, pools, or HTML scraping. See the
[Danbooru guide (German)](user-guide/danbooru.md) for the same lifecycle in German.

### Sources and plugins

**English:** Open **Plugins** from the footer or **More**. The header has search,
the **Type** filter (**Sources**, **Image filters**, **Any type**) and the **Status**
filter (**Any status** by default). In narrow windows, the filters are in the
header’s **More** menu (⋯). **Sources** includes registered sources and
source plugins that are not active yet, grouped under **Imageboards**, **Boorus**
and, when applicable, **Other**. A row shows the name and a switch, which may
be unavailable. The status can be blank. When a step is needed, look for a
warning and a label such as **Review** for a bundled repair or SDK approval,
**Restart** for a change that takes effect at next start, or **Needs attention**
for a problem.

The **Source overview** groups warnings by the saved on/off state, not by the
list's runtime status. A switched-on source that isn't running yet can have a
warning in the upper group and still appear under **Inactive** in the list.
Each warning gives a reason and, where applicable, an action such as **Review
bundled repairs**, **Explicitly review SDK transition** or **Show details**.
A restart notice has no button. Warnings for switched-off sources are folded
below. With sources present and no warnings, the expanded overview says all is
well; without sources, the page shows its empty state. Search and status filters
narrow the list, not the overview. Opening a filtered-out source from the
overview can reset the filters.

Select a source for its capabilities,
observed watches, integrity permission and the plugin behind it. The plugin block
shows its activation steps and next action; a plugin shared by several sources
applies to them together. **Plugin details** opens the second level for settings,
repair, testing and technical information; **Back to source** returns to the source.
In narrow windows, the list and details appear one after the other. The
collapsed overview shows only a disclosure arrow and any warning counts.
Registration or a plugin's session status does not prove website availability.

**Any type** uses a grouped list, sorted within groups by localized name,
with a stable ID to break ties. Multiple builds of one plugin share a row.
The status card shows the selected build and any next step. If there are several
builds, open **Older builds** under **Builds** to inspect other versions.

There is no second plugins page: the former Sources & Plugins page is now simply
called Plugins, and the command IDs are unchanged (its digit follows the footer, see [Page shortcuts and footer numbering](#page-shortcuts-and-footer-numbering); its letter is Ctrl+Shift+X). The compatibility
command **Show all plugins** and previously saved plugin-navigation shortcuts open
**Any type** on the same page. Read-only media folders are not on this page;
manage them under Settings › **Storage and limits** › **Media folders** (see
[Read-only media folders](#read-only-media-folders)). **Add plugin…** still asks you for a trusted `.cs` source file;
adding a file is not permission to activate it or bypass a required review or
restart. Image-filter access is still granted per rule scope, not by opening
this page.

The plugin marketplace is not part of 1.2.0 and arrives with 1.4.0. Installing a
local `.cs` plugin and your existing plugins work as before.

Bundled source plugins can share one worker process: up to the configured
number of delivered source plugins run as separate slots in the same host and
reuse its runtime and protocol memory, while every plugin keeps its own context
and permissions. Own builds, installed packages, filters and taggers always
run in a process of their own. The limit **Bundled source plugins per worker**
(German: **Mitgelieferte Quell-Plugins je Worker-Prozess**) under
**Settings → Storage and limits → Advanced: plugin processes** sets how many may share one worker (default
**8**, range **1–32**; **1** gives every source plugin its own process). The
change applies after the next start of MeowChan.

If a plugin worker exits unexpectedly or loses its channel, the host restarts it
automatically in the background with shared backoff (**1 / 5 / 30 s**) and
restart limits instead of leaving an active source stalled until the next call.
Regular disable/unload and app shutdown never trigger restarts. When consecutive
failures exhaust the restart budget, the Plugins page offers an explicit
**Retry** action. When repeated crashes in a shared worker can be attributed
unambiguously to a single active plugin slot, that plugin build runs in its own
process for the rest of the session so sibling plugins in the shared worker stay
undisturbed (idle slots, overlapping calls and load/unload failures are not
blamed). **Shared worker crashes before isolation** under **Settings → Storage
and limits → Advanced: plugin processes** sets the threshold (default **2**,
range **2–10**; applies after restart). The Plugins page distinguishes live
isolation (**Runs in its own process after repeated crashes**) from pending
isolation (**Scheduled to use its own process at the next start**).

**Deutsch:** Öffne **Plugins** über die Fußleiste oder **Mehr**. In der Kopfzeile
findest du die Suche und die Filter für **Typ** (**Quellen**, **Bildfilter**, **Alle Typen**)
und **Status** (Standard **Jeder Status**). In schmalen Fenstern liegen die Filter
im Menü **Mehr** (⋯) der Kopfzeile. Unter **Quellen**
stehen registrierte Quellen und noch nicht aktive Quellenplugins in den Gruppen
**Imageboards**, **Boorus** und gegebenenfalls **Sonstige**. Der Statustext kann
leer und der Schalter nicht bedienbar sein. Steht ein Schritt aus, erscheint ein
Warnzeichen mit einem Hinweis wie **Prüfen** bei einer Bundle-Reparatur oder
SDK-Freigabe, **Neustart** bei einer Änderung für den nächsten Start oder
**Eingriff erforderlich** bei einem Problem.

Die **Quellenübersicht** gruppiert Hinweise nach dem gespeicherten Ein-/Aus-Zustand,
nicht nach dem Laufzeitstatus der Liste. Eine eingeschaltete, noch nicht laufende
Quelle kann oben in der Übersicht und zugleich unter **Inaktiv** in der Liste
stehen. Jeder Hinweis nennt den Grund und bietet gegebenenfalls eine Aktion wie
**Gebündelte Reparaturen prüfen**, **Übergang ausdrücklich freigeben** oder
**Details anzeigen**. Ein Neustarthinweis hat keine Schaltfläche. Hinweise zu
ausgeschalteten Quellen sind darunter eingeklappt. Gibt es Quellen, aber keine
Hinweise, meldet die ausgeklappte Übersicht, dass alles in Ordnung ist; ohne
Quellen erscheint der Leerzustand. Suche und Statusfilter schränken nur die
Liste ein. Öffnest du eine ausgefilterte Quelle aus der Übersicht, können die
Filter zurückgesetzt werden.

Wähle eine
Quelle für Fähigkeiten, Beobachtungen, Integritätserlaubnis und das zugehörige
Plugin. Der Plugin-Block zeigt Aktivierungsschritte und die nächste Aktion. Versorgt
ein Plugin mehrere Quellen, gilt seine Einstellung für sie zusammen.
**Plugin-Details** öffnet die zweite Ebene für Einstellungen, Reparatur, Tests und
technische Angaben; **Zurück zur Quelle** führt dich zur Quelle zurück. In schmalen
Fenstern folgen Liste und Details aufeinander. Die eingeklappte Übersicht zeigt
nur den Aufklapppfeil und gegebenenfalls Hinweiszähler. Registrierung und
Sitzungsstatus belegen nicht, dass die Website erreichbar ist.

Unter **Alle Typen** sind die Zeilen gruppiert und innerhalb der Gruppen nach
lokalisiertem Namen sortiert. Bei gleichen Namen entscheidet eine stabile ID.
Mehrere Fassungen desselben Plugins teilen sich eine Zeile. Die Statuskarte
zeigt den gewählten Build und gegebenenfalls den nächsten Schritt. Unter
**Fassungen** kannst du **Ältere Builds** aufklappen und einzeln ansehen.

Eine zweite Pluginseite gibt es nicht: Die frühere Seite Quellen & Plugins heißt
jetzt einfach Plugins; die Befehls-IDs bleiben unverändert (die Ziffer folgt der Fußleiste, siehe [Seitentasten und Fußleistenzählung](#page-shortcuts-and-footer-numbering); der Buchstabe ist Strg+Umschalt+X). Der
Kompatibilitätsbefehl **Alle Plugins anzeigen** und früher gespeicherte
Plugin-Navigationskürzel öffnen **Alle Typen** auf derselben Seite.
Schreibgeschützte Medienordner verwaltest du unter Einstellungen › **Speicher und
Grenzen** › **Medienordner**. Mit **Plugin hinzufügen…** wählst du weiterhin
eine vertrauenswürdige `.cs`-Quelldatei aus. Das Hinzufügen aktiviert nichts und
ersetzt weder Prüfung noch nötigen Neustart. Bildfilterzugriff erteilst du nach
wie vor je Regelbereich, nicht durch Öffnen der Seite.

Der Plugin-Marktplatz ist nicht Teil von 1.2.0 und kommt mit 1.4.0. Das
Installieren lokaler `.cs`-Plugins und deine vorhandenen Plugins funktionieren
wie bisher.

Mitgelieferte Quell-Plugins können sich einen Worker-Prozess teilen: Bis zur
eingestellten Zahl laufen mitgelieferte Quell-Plugins als getrennte Slots im
selben Host und nutzen dessen Laufzeit- und Protokollspeicher gemeinsam, während
jedes Plugin seinen eigenen Kontext und seine Berechtigungen behält. Eigene
Builds, installierte Pakete, Filter und Tagger laufen immer im eigenen Prozess.
Die Grenze **Mitgelieferte Quell-Plugins je Worker-Prozess** unter
**Einstellungen → Speicher und Grenzen → Erweitert: Pluginprozesse** legt fest, wie viele sich einen Worker
teilen dürfen (Standard **8**, Bereich **1–32**; **1** gibt jedem Quell-Plugin
einen eigenen Prozess). Die Änderung wirkt nach dem nächsten Start von
MeowChan.

Beendet sich ein Plugin-Worker unerwartet oder verliert seine Verbindung,
startet ihn der Host im Hintergrund mit gestaffelter Wartezeit (**1 / 5 / 30 s**)
und Neustartbudget selbstständig neu, statt eine aktive Quelle bis zum nächsten
Aufruf stillstehen zu lassen. Reguläres Deaktivieren, Entladen und das Beenden
der App lösen keinen Neustart aus. Ist das Neustartbudget nach wiederholten
Fehlstarts erschöpft, bietet die Pluginseite ausdrücklich **Wiederholen** an.
Lässt sich ein wiederholter Absturz im gemeinsamen Worker eindeutig einem
einzelnen aktiven Plugin-Slot zuordnen, startet dieses Plugin für den Rest der
Sitzung im eigenen Prozess, sodass die übrigen Plugins im gemeinsamen Worker
ungestört bleiben (Leerlauf, gleichzeitige Aufrufe und Lade-/Entladefehler
werden nicht angelastet). **Abstürze im gemeinsamen Worker bis zur Isolation**
unter **Einstellungen → Speicher und Grenzen → Erweitert: Pluginprozesse** legt
die Schwelle fest (Standard **2**, Bereich **2–10**; wirkt nach Neustart). Die
Pluginseite unterscheidet laufende Isolation (**Läuft nach wiederholten
Abstürzen im eigenen Prozess**) von vorgemerkter Isolation (**Eigener Prozess
für den nächsten Start vorgesehen**).

<!-- RELEASE-GALLERY-1.2.0:START:help-plugins -->
<!--
<table>
  <tr><th>Sources &amp; Plugins (English)</th><th>Pluginseite (Deutsch)</th></tr>
  <tr>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/plugins-en-dark.png"><img src="../Assets/screenshots/1.2.0/plugins-en-light.png" alt="MeowChan 1.2.0 — Sources and Plugins page (English)"></picture></td>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/plugins-de-dark.png"><img src="../Assets/screenshots/1.2.0/plugins-de-light.png" alt="MeowChan 1.2.0 — Quellen- und Pluginseite (Deutsch)"></picture></td>
  </tr>
</table>
-->
<!-- RELEASE-GALLERY-1.2.0:END -->

### Additional sources and image filters

For Dobrochan Refuge, add a board such as `https://rf.dobrochan.net/vichan/d/`
or a thread such as `https://rf.dobrochan.net/vichan/d/res/1307.html` under **Downloads → Add**.
If the site is disabled, enable it under **Plugins → Sources**. Updating an older
vichan bundle can require approval for the added source and host.

Once the profile is using the Endchan build that includes **Endchan Magrathea**,
add a board such as `https://magrathea.endchan.net/{board}/` or a thread link
under **Downloads → Add**. Submitting a URL does not switch plugin builds. If
Magrathea is missing after an upgrade, check the Endchan plugin's status under
**Plugins** before adding the URL.

Magrathea's watches, archive and files stay separate from `endchan.net`, even
when board names or thread numbers match. Both sources share the Endchan
plugin's on/off switch, so **Activate and allow differences** for Magrathea
can also turn on Endchan. The size/MD5 exception applies only to the source
whose URL you submitted.

For **2ch / Двач**, MeowChan accepts live and archive thread links from `2ch.su`,
`2ch.hk`, `2ch.life` and `2ch.org`, including dated archive pages such as
`https://2ch.life/media/arch/2022-09-23/res/471209.html` and dateless
`/<board>/arch/res/<id>.html`. **Wizchan** also accepts archived thread pages
under `https://wizchan.org/<board>/archive/res/<id>.html` (HTML archive with
originals under `/<board>/archive/src/`). Adding an archive thread URL captures
the finished thread once (**Archive thread once** behavior) without continuous
polling or a 404 false alarm. If the same thread already exists in your profile,
MeowChan maps it to the same `(source, board, thread)` identity and skips
re-downloading media files that are already saved on disk. Old 2ch archived
threads may no longer serve purged originals while posts, stickers and reply
links remain readable. When an original file in an archived thread returns HTTP
404, MeowChan treats it as permanently unavailable in the archive (no retry loop
and bundled diagnostics) while respecting per-host HTTP 429 rate-limit backoff.
With **Settings → Downloads → Save thumbnails when archived originals are
missing** enabled (on by default), MeowChan downloads the thread's thumbnail
instead, stores it clearly marked as preview-only (`~preview` filename and
manifest flag, **Preview** badge in Media/Reader views, subtle **Archived thread
– only thumbnails available** notice), and never exports it as an original. If
the original becomes available later, it replaces the saved preview. Updating an older 2ch bundle can require approval for the
added `2ch.su` metadata host grant. On Kohlchan, BBW-Chan and CapybaraChan,
archived threads keep their regular `/<board>/res/<id>.html` URL and stop
polling once `"archived": true` is reported; on 4chan and 8kun, archived threads
likewise use their regular thread URLs.

**Deutsch (Archivseiten):** Für **2ch / Двач** akzeptiert MeowChan Live- und
Archiv-Threadlinks auf `2ch.su`, `2ch.hk`, `2ch.life` und `2ch.org`, darunter
datierte Archivseiten wie `https://2ch.life/media/arch/2022-09-23/res/471209.html`
und `/<board>/arch/res/<id>.html`. **Wizchan** unterstützt zudem Archivseiten
unter `https://wizchan.org/<board>/archive/res/<id>.html` (HTML-Archiv mit
Originalen unter `/<board>/archive/src/`). Eine Archiv-Thread-URL wird einmalig
erfasst (**Thread einmal archivieren**), ohne Dauer-Watch und ohne
404-Fehlalarm. Ist derselbe Thread bereits im Profil vorhanden, ordnet MeowChan
ihn derselben `(Quelle, Board, Thread)`-Identität zu und lädt bereits lokal
gespeicherte Medien nicht doppelt herunter. Bei älteren 2ch-Archivthreads können
bereinigte Originaldateien auf dem Server fehlen, während Beiträge, Sticker und
Antwortverweise lesbar bleiben. Gibt ein Original in einem archivierten Thread
HTTP 404 zurück, wertet MeowChan dies endgültig als „Original im Archiv nicht
mehr verfügbar“ (ohne Retry-Zyklus und gebündelt in der Diagnose) und respektiert
bei HTTP 429 ein Backoff je Host. Mit der standardmäßig aktiven Einstellung
**Einstellungen → Downloads → Bei fehlenden Archiv-Originalen Vorschaubilder
speichern** lädt MeowChan stattdessen das Vorschaubild aus dem Thread herunter,
kennzeichnet es eindeutig als „nur Vorschau“ (`~preview`-Dateiname,
Manifest-Flag, Badge **Vorschau** in der Medien- und Reader-Ansicht sowie
dezenter Hinweis **Archivierter Thread – nur Vorschaubilder verfügbar**) und
gibt es nie als Original aus; wird das Original später doch noch verfügbar,
ersetzt es die Vorschau. Beim Aktualisieren eines älteren 2ch-Bundles
kann eine Bestätigung für die ergänzte Metadaten-Hostfreigabe von `2ch.su` nötig
sein. Kohlchan, BBW-Chan, CapybaraChan, 4chan und 8kun nutzen für archivierte
Threads ihre reguläre Thread-URL (Kohlchan, BBW-Chan, CapybaraChan und 4chan
beenden die Beobachtung bei gemeldetem Archivstatus automatisch).

Adding a matching URL for a disabled Beta or experimental imageboard source
offers activation (**Beta:** SushiChan, Uboachan, Dobrochan Refuge, ZZZchan,
BBW-Chan, CapybaraChan; **Experimental:** 2ch / Двач, Kohlchan, Leftypol,
Wizchan, Endchan, Magrathea, 7chan, 8chan.moe, Fchan).
For Kohlchan, Wizchan, Endchan, Magrathea, Leftypol, 7chan, BBW-Chan, CapybaraChan, 8chan.moe and Fchan,
**Activate and allow differences** also explicitly permits provider size/MD5
mismatches for that profile and source. 2ch, Uboachan, ZZZchan, SushiChan and Dobrochan Refuge have
strict checks and no mismatch permission (confirming uses **Activate source** only).
Manual **Enable plugin** or toggling a site switch grants no
exception. Review or revoke the permission in the source details of **Plugins**; retry earlier failed
media explicitly with **Retry missing media**. Where MeowChan replaces outdated
raw plugin text for a verified bundled build, the original wording remains
readable under **Developer details → Original declaration**. See the
[activation and integrity guide](plugins/using-plugins.md#experimental-sources-and-media-checks).

**Deutsch (Quellenstufen und Aktivierung):** Beim Einfügen einer passenden URL
für eine deaktivierte Beta- oder experimentelle Chan-Quelle bietet MeowChan die
Aktivierung an (**Beta:** SushiChan, Uboachan, Dobrochan Refuge, ZZZchan,
BBW-Chan, CapybaraChan; **Experimentell:** 2ch / Двач, Kohlchan, Leftypol,
Wizchan, Endchan, Magrathea, 7chan, 8chan.moe, Fchan). Für Kohlchan, Wizchan,
Endchan, Magrathea, Leftypol, 7chan, BBW-Chan, CapybaraChan, 8chan.moe und Fchan
erlaubt **Aktivieren und Abweichungen erlauben** zusätzlich ausdrücklich
abweichende Anbietergrößen/-MD5 in diesem Profil. 2ch, Uboachan, ZZZchan,
SushiChan und Dobrochan Refuge prüfen strikt ohne Abweichungsfreigabe (nur
**Quelle aktivieren**). Manuelles **Plugin aktivieren** oder der
Website-Schalter erteilt keine Ausnahme. Bestehende Profilentscheidungen bleiben
bei Stufenwechseln unverändert, und jede für einen geprüften Build ersetzte
Rohangabe bleibt unter **Entwicklerdetails → Originaldeklaration** einsehbar.

In **Rules**, choose an **Image filter**, set its parameters, grant the required
access for that scope and Save. The five supplied filters cover dimensions,
file-size/original-name rules, SHA-256 blocklists, animation/actual-format checks
and PNG metadata fields. One filter applies per effective rule to locally staged
files before archive admission; changing it does not re-filter saved originals.
See [filter settings and grants](plugins/filters-and-settings.md).

### Selection and shortcuts

Use mouse selection with Shift for a range and Ctrl (Command on macOS) to add or
remove individual entries. **Read posts** and Enter require exactly one selected
thread in Downloads or Archive. Shift+Enter opens the focused lead thread's gallery;
copy, removal and HTML export use the selection. Board entries open their details.
Removing a watch preserves its archive; removed board threads stay excluded from
discovery until reactivated. Disabled context actions explain why they are
unavailable; Archive also provides **Why are actions unavailable?**.

These shortcuts apply when the relevant list has focus. These are Windows/Linux defaults; Ctrl normally means Command on macOS.
The platform-specific exceptions are listed below:

| Key | Action |
| --- | --- |
| Enter / Shift+Enter | Read the single selected thread / open the lead thread's gallery |
| Alt+Enter | Show details |
| Ctrl+C / Ctrl+E | Copy selected links / export selected threads as HTML |
| Delete | Remove selected watches |
| Shift+Delete | Permanently delete selected Archive threads and their local media (confirmation required) |
| F5 / Shift+F5 | Check eligible selected watches / retry their missing media |
| Ctrl+R | Open the lead entry's **Media rules…** |
| Ctrl+T / Ctrl+Shift+T | Open the lead thread's **Tags…** in Archive or the reader / **Tag…** popover on Media, or the tag panel in the gallery |
| Ctrl+D | Favorite or unfavorite the thread in Archive or the reader |
| Ctrl+Shift+F | Open a board's **Thread filters…**; in the Archive, **Filters and sorting** |
| Ctrl+O / Ctrl+Shift+O | Open the lead entry's folder / open its source in the browser |
| Shift+F10 or the Menu key. On macOS, Control+Command+K | Open the list's context menu |
| Ctrl+A | Select all entries in the focused Downloads list, all entries on the current Archive results page, or all media |
| Alt+PageUp / Alt+PageDown | Previous / next results page, only with focus in the results list |

On the Media page, T (or **Show in thread** in the tile's menu) opens the selected
tile's post in the Archive; in the gallery, T does the same for the shown file.
After a jump from the Media page the Archive shows **Back to media**; that entry and
Alt+Left (Command+Left on macOS) return to the same Media view with its filters,
order, selection and scroll position. A tile that is no longer shown there is named
in a note, not replaced by another one. A file without a post offers no jump.

Favorites use the same keys everywhere (gallery, the Reader and its media sidebar, the
Archive's media and the Media page's grid and panel): **M** adds the medium to the favorites,
**U** removes it and **F** toggles it. In the gallery **Shift+D** starts or pauses the slideshow.
In the gallery and on the Media page, **I** opens the media
details, **R** the rating, **Ctrl+E** the export of the original and **Ctrl+O** the
file in its folder. In the Reader, **F3** and
**Ctrl+G** find the next hit, **Shift+F3** and **Ctrl+Shift+G** the previous one.

More defaults that are easy to miss (F1 lists every key of the current area):

| Key | Action |
| --- | --- |
| Ctrl+Shift+I | **Import files…** |
| Ctrl+Shift+R (macOS ⇧⌘R) | **Continue reading** |
| Ctrl+Shift+N / Ctrl+Shift+L | Reader: **Show new posts** / **Show new posts automatically** |
| Ctrl+Shift+M | Show or hide the media sidebar (Reader and Media page) |
| Ctrl+Plus / Ctrl+Minus / Ctrl+0 | Larger / smaller / medium tiles on the Media page, the Tagging grid and the Archive's media tiles; in the reader the same keys change the reading font size |
| Alt+M | **Show in Media** (thread or Tagging entry) |
| Q | Add the shown or selected medium to the tagging queue |
| Alt+Home / Alt+End | Tagging page: move the entry to the start / the end of the queue |
| Ctrl+Shift+C | Copy the file path of a medium, or the link of the selected reader post |
| H | Reader: hide the selected post |
| Alt+Left / Alt+Right | Video: back / forward 5 seconds; Ctrl+Shift+Left / Ctrl+Shift+Right seek 30 seconds |
| Shift+Up / Shift+Down | Video: increase / decrease volume |
| Ctrl+Alt+Enter | Open the current thread in the Reader |
| , / . | Video: back / forward by the seek step (default 5 seconds) |
| Shift+. | Video: next frame |
| [ / ] or X / C | Video: slower / faster; Shift+Backspace sets the normal speed |
| L / A / Shift+S | Video: repeat / A–B loop / save the frame as an image |
| Shift+M | Mute or unmute a video |
| Ctrl/⌘+0 / Z | Gallery: Fit / actual size (1:1) |
| 1–5 / 0 | Gallery: set a rating from one to five stars / clear the rating |
| Shift+H, Shift+Z, Shift+N, Shift+L, Shift+O, Shift+P, Shift+K, Shift+T | Gallery: toggle tools, info line, hints, filmstrip, controls overlay, post context, cards (Tagging mode), and View / Tag |
| Shift+A | Gallery: dock the post panel or show it over the picture |
| P | Media: open or close the selected image’s post and replies |
| Esc | Media post: fold the opened reply, then close the post, then focus the grid |
| Shift+I | Show or hide facts in the gallery or media sidebar |
| Ctrl/⌘+Shift+M | Show or hide the media sidebar in the Reader, Archive, Media, Tagging or Booru |
| F6 / Shift+F6 | Move focus to the next / previous visible area of the current page; hidden areas are skipped |
| Esc (in Media, Tagging or Booru sidebar) | Return focus to the grid, list or gallery stage and keep the sidebar open |

The video keys belong to the gallery; play/pause, mute, repeat, the step keys, speed and the next frame also act on the video of the reader and of the Media page's sidebar.

Text fields and embedded controls retain their own keys. Across the workspace,
Ctrl+L focuses the URL input, Ctrl+, opens Settings and Ctrl+F focuses the active
page's local search field. With the keyboard focus inside a thread reader (embedded or
large: its posts, toolbar or media sidebar), Ctrl+F (Command+F on macOS) finds text in
that thread instead.

#### Page shortcuts and footer numbering

Every main page has two default keys. The **digit** is Ctrl+digit (Command+digit on
macOS). It counts the footer buttons your work view shows, from left to right; the pages
under **More** follow in footer order, then come the pages you hid from the footer. A page's digit therefore moves when you reorder or hide footer pages or switch the
work view. The **letter** never moves: Ctrl+Shift+letter (⇧⌘letter on macOS) opens the
same page whatever the footer looks like. Footer tooltips, the F1 window and
Settings → **Interface → Footer** show both keys, and both can be rebound.

| Page | Letter | Digit in Simple (the start view of a new profile) | Digit in Barebones and Advanced |
| --- | --- | --- | --- |
| Downloads | Ctrl+Shift+D | Ctrl+1 | Ctrl+1 |
| Archive | Ctrl+Shift+A | Ctrl+2 | Ctrl+2 |
| Media | Ctrl+Shift+E | Ctrl+3 | Ctrl+3 |
| Tagging | Ctrl+Shift+K | Ctrl+4 | Ctrl+4 |
| Booru | Ctrl+Shift+B | Ctrl+5 | Ctrl+5 |
| Status | Ctrl+Shift+S | Ctrl+6 | Ctrl+8 |
| Rules | Ctrl+Shift+U | Ctrl+7 | Ctrl+6 |
| Plugins | Ctrl+Shift+X | Ctrl+8 | Ctrl+7 |

The table lists the pages in the order of the digits in Simple. These are the numbers
with the default footer. Simple moves Rules and Plugins under More, so Status
comes before them. Booru takes digit 5 in every work view. In Barebones it sits
under More. Ctrl+, opens **Settings** on
every platform. Diagnostics and Statistics are segments of Status, not pages: they have no
default key, and the Status digit opens the last-used segment. Ctrl+9 is unassigned by
default. Use Command instead of Ctrl on macOS. In German, tooltips and the F1 window write
**Strg** and **Umschalt** (for example **Strg+3** and **Strg+Umschalt+E**).

A binding you saved for another command always wins over a default; the page's default
then steps aside (the digit and the letter separately). A saved `navigation.plugins`
binding, for example on Primary+6, still opens **Any type** on the Plugins page. F1 can
still list an effective binding for a hidden or unavailable page, which does not make that
destination reachable. Every footer button names its effective shortcut in its tooltip.
Ctrl+Shift+P pauses and resumes like the header button; it remains
unavailable while a pause transition is in progress. These direct page and pause
shortcuts leave native inputs, dialogs and open overlays in control and retain
unsaved drafts. F1 shows the commands for the current context, including selection
scope and availability. Ctrl+V imports URLs only in Downloads outside native
controls; inside the URL field it pastes text normally. F11, or the fullscreen button
or menu action, toggles real window fullscreen (Control+Command+F on macOS). Escape dismisses the active
menu, help or dialog first, then leaves fullscreen, and only then closes a gallery or
reader. Modal dialogs retain their own input.

**Pointer.** A single click on a Downloads row, Archive thread/media item, Media
tile or Tagging entry selects it; Archive and Media also update their preview.
A double-click on the item body opens the Reader for a thread in Downloads
or Archive (a board row opens its details), the **gallery** for a saved-media row
or tile in Archive/Media or a media sidebar picture, or continues the walk for a
Tagging entry. Nested buttons, tag chips, text editors, column headers and empty
space keep their own behavior. Unsaved Booru cards instead open the
[Booru preview viewer](#browse-result-previews).

On Downloads rows, Archive thread/media items and Media tiles, right-clicking an
item outside the current selection selects that item before opening its menu;
right-clicking inside a multi-selection preserves the group. Keyboard focus is
placed on the clicked item or table cell before the menu opens. The gallery
viewport also takes focus before its context menu opens. On both the Reader and
Media page, a single click on the sidebar picture stays in the preview (play/pause
for an offered inline video); use a double-click or **Open in gallery** to open
the gallery. The reader's configurable [media click action](#reader-media-sidebar-and-inline-video)
applies to media in posts, not to single-clicks on the sidebar picture.

A double-click on the picture or video **inside the local-media gallery** toggles
window fullscreen, as do F11 and the explicit fullscreen action. Press **Ctrl/⌘+0**
for Fit and **Z** for 1:1.

If letter keys trigger actions by mistake, for example with speech input, turn off
**Standard single-key shortcuts (letters, digits, + and −)** under **Keyboard
shortcuts** in Settings. Shortcuts with Ctrl or ⌘, the F-keys, Enter, Space and the
arrow keys stay, and so do your own bindings.

#### Replies in the details panel

Open **Posts** in Downloads Details. The separate **Replies** tab is gone.
Use the [mini reader keys](#downloads-mini-reader) to navigate posts and their media.

**Quotes inside an opened reply.** Click a `>>N` reference to jump to the quoted
post in the list. A captured post outside the list opens in the Reader. Resting
the pointer on a reference shows the post's header, saved thumbnail and a text
excerpt. The card reports missing posts. The preview uses the Reader's quote
delay and line limit in both Downloads and the Reader media sidebar. Below the
text, **Replies** lists the posts that answer the opened reply as `>>N` buttons
(oldest first, then "+n more"). Click a button to open the answer compactly.
Esc closes the hover preview or folds the compact answer before folding the reply.
The details panel settings are **Lines of a quoted post** (2–20, default 6) for the
compact answer and **Replies listed per post** (4–48, default 12). The answers need
the complete thread, which is read once and shared with the Media tab.

**Deutsch:** Öffne **Posts** unter **Downloads → Details**. Der eigene Reiter
**Antworten** entfällt. Die [Tasten für den Mini-Reader](#downloads-mini-reader)
wechseln zwischen Posts und ihren Medien.

**Zitate im offenen Post.** Ein Klick auf einen `>>N`-Verweis springt zum
zitierten Post in der Liste. Ein erfasster Post außerhalb der Liste öffnet sich
im Reader. Ruht der Zeiger auf dem Verweis, zeigt die Vorschau Kopfzeile,
gespeichertes Vorschaubild und Textauszug. Sie weist auf fehlende Posts hin.
Verzögerung und Zeilenzahl folgen in Downloads und in der Medienseitenleiste
den Vorschau-Einstellungen des Readers. Unter dem Text listet **Antworten**
die Posts, die den offenen Post zitieren, als `>>N`-Schaltflächen (älteste zuerst,
danach „+n weitere“). Ein Klick öffnet die Antwort kompakt. **Esc** schließt
die Hover-Vorschau oder klappt die kompakte Antwort vor dem offenen Post zu.
In der Details-Leiste gelten **Zeilen eines zitierten Posts** (2–20, Standard 6)
für die kompakte Antwort und **Antworten pro Post in der Liste** (4–48, Standard
12). Die Antworten brauchen den vollständigen Thread, der einmal gelesen und
mit dem Medien-Tab geteilt wird.

### Header tagline and help notes

In Settings → **Interface → Header tagline**, choose a fixed line, one per day,
one per start, a new line whenever you restore a minimized window or bring it
back from the tray, timed-only rotation, combined rotation or Off. The default
combines a 15-minute interval with one change on restore if the last visible
line is at least two minutes old. While the window stays open, the two-minute
rule has no effect. A long absence produces a single change and starts a fresh
interval. Timed-only mode changes on restore only if its interval is already
due. Switching focus or maximizing a normal window does not count as restoring.
Rotation favors lines you have seen least
recently in this profile, with space between seasonal choices whenever
the pool allows it. **New every day** keeps its choice across restarts on the
same day. An unseen release highlight can become that day's choice on the first
start after an update. Right-click a visible tagline to choose another line for
the current session, hide it or open its settings. In narrow windows MeowChan
shows a shorter form or hides the line.

Unter Einstellungen → **Oberfläche → Tagline in der Kopfleiste** kannst du
einen festen Spruch, eine tägliche Wahl, eine Wahl beim Start oder Wiederanzeigen,
nur ein Zeitintervall, den kombinierten Modus oder **Aus** einstellen. Der
Standard wechselt bei sichtbarem Fenster alle 15 Minuten und beim
Wiederanzeigen nach Minimieren oder aus dem Infobereich, wenn der letzte
sichtbare Spruch mindestens zwei Minuten alt ist. Am offenen Fenster gelten
weiterhin die vollen 15 Minuten. Nach langer Abwesenheit erscheint beim
Wiederanzeigen genau ein neuer Spruch und das Intervall beginnt neu. Im
reinen Intervallmodus gibt es beim Wiederanzeigen nur einen Wechsel, wenn
das Intervall bereits fällig ist. Fokuswechsel und Maximieren eines normalen
Fensters zählen nicht als Wiederanzeigen. Die Rotation
bevorzugt Sprüche, die in diesem Profil
lange nicht zu sehen waren. Saisonale Sprüche bekommen Abstand, soweit die
Auswahl das erlaubt. **Täglich neu** behält seine Wahl bei Neustarts am selben
Tag. Beim ersten Start nach einem Update kann ein neuer Release-Spruch die Wahl
für diesen Tag übernehmen. Per Rechtsklick kannst du für die laufende Sitzung
eine **Andere Tagline** wählen, die Zeile ausblenden oder ihre Einstellungen
öffnen. In schmalen Fenstern erscheint eine kürzere Fassung oder die Zeile
wird ausgeblendet.

A round **?** beside a section opens a short explanation with paragraphs and
bullet points. Text and the further-help link wrap within the popup; help popups
and tooltips do not scroll sideways. Esc closes the help popup and returns focus
to the button.

### Command palette / Befehlspalette

Open **⋯ → App → Command palette** or press **Ctrl+K** (**⌘K** on macOS) in the main
workspace. Type a command name, choose a result with the arrow keys, and press
Enter to run it. The list depends on the active page and selection. Escape closes
the palette. Text fields keep their editing shortcuts.

Öffne **⋯ → App → Befehlspalette** oder drücke **Strg+K** (**⌘K** unter macOS)
im Hauptfenster. Tippe den Namen eines Befehls, wähle ihn mit den Pfeiltasten und
führe ihn mit der Eingabetaste aus. Die Liste richtet sich nach der offenen Seite
und der Auswahl. Esc schließt die Palette. Textfelder behalten ihre Bearbeitungstasten.

### Customizing shortcuts

**F1** opens the **Keyboard shortcuts** window (German: **Tastenkürzel**) at the
current area. The app/Help menu and Settings → **Keyboard shortcuts → Open keyboard
shortcuts…** open the same window, not another copy. It stays open while you use
the main window, reader or gallery. In the gallery it starts with Gallery, followed
by Tag panel. Search, filter by area or assigned bindings, and sort the table to
find an action. F1 again or Esc closes the window; Esc first cancels a recording
or local question, and unsaved changes prompt before closing.

Select an action to edit it. Choose **Record new shortcut** to replace its binding
or **Record additional shortcut** to add another. Press the desired combination,
then **Apply recording** to change the draft;
**Clear binding** leaves the action unbound; **Restore default** restores its
supplied keys. Finish with **Save** in the shortcuts window to activate and keep
the changes for this profile in every view. The window shares its draft with
Settings; **Discard** abandons unapplied shortcut changes. Conflicting bindings
are marked and prevent saving until resolved.

Review any conflict before saving. **Take over conflicting gesture** deliberately
removes that gesture from conflicting actions in the draft. **Reset all known
actions** restores defaults for the known actions in the draft. Escape cancels
recording and Tab leaves the capture field. Outside recording, Ctrl+F (Command+F
on macOS) focuses the search field and Ctrl+S (Command+S) saves the draft;
recording buttons stay disabled until a valid gesture is captured. Text editing, Tab and Escape retain
their normal roles; the operating system may intercept a combination. A custom
binding still needs the action's normal context and selection. Menus, tooltips
and F1 help show the active bindings; the table above lists defaults.

### Shortcuts and the menu bar on macOS

On macOS, MeowChan has a native menu bar: the application menu with **About**,
**Settings** and **Quit**, plus **File**, **Edit** (containing **Find**), **View**,
**Go**, **Window** and **Help**. **View** lists the main pages in footer order. The
menu bar shows only shortcuts with ⌘, Control or Option; single keys belong to the
page that owns them and do not appear there. Commands that mean something different
per page (find, back, paging) are a single entry: it triggers the gesture, and focus
decides what happens.

Some defaults differ from Windows and Linux because macOS expects them that way:
⌘⌫ (the delete key above Return) removes from the watch list, ⌘⇧⌫ deletes
permanently, ⌘I shows details, ⌘⌥R checks now, ⌘⌥⇧R retries missing media, ⌘⌥← and
⌘⌥→ page, ⌘← goes back, ⌘G and ⌘⇧G find next and previous, ⌘M minimizes, ⌘W
closes the window, ⌘Q quits MeowChan, and ⌃⌘F toggles fullscreen. The keyboard
help opens with ⌘⇧? or ⇧? as well as F1. The
Windows and Linux keys (⌦, F5, F11 …) stay as additional bindings, so no action is
reachable only through Fn; F-keys are shown as “F5 (Fn)”. Shortcuts are displayed in
Apple notation.

### Enter and Escape in dialogs and search fields

In an ordinary search field, Escape first clears the text. A second Escape in the
empty field leaves it or closes the search. In the Downloads search bar, Escape
closes the bar and keeps the query. Enter triggers the field's action, such as
search, find next or add.

In the dialogs described below, Enter invokes the available primary action and
Escape cancels or leaves the current edit. Multiline editors keep their own keys. In the first-run setup window, Enter inside an input accepts and
Escape chooses **Later**; both apply only while the window is idle, and Escape never
accepts anything. In **Saved searches**, Enter in the name field confirms creating
or renaming while that button is available; Escape cancels the edit first and closes
the dialog only after that. In the export dialog, Enter in the destination field
starts the export; in the SHA-256 search, Enter in the hash field starts the search
as soon as the button is available. These shortcuts never bypass a disabled action or confirm a destructive operation
without its required acknowledgement.

### Action glossary / Begriffe für Aktionen

| English / Deutsch | Effect / Wirkung |
| --- | --- |
| **Remove / Entfernen** | Takes an entry out of the current list, such as a watch or a favorite. Saved files stay in place. / Nimmt etwa eine Beobachtung oder einen Favoriten aus der aktuellen Liste. Gespeicherte Dateien bleiben erhalten. |
| **Delete / Löschen** | Permanently deletes the data named in the confirmation, such as saved media. / Löscht die in der Bestätigung genannten Daten dauerhaft, etwa gespeicherte Medien. |
| **Apply / Übernehmen** | Makes the displayed choice take effect, such as saving the colors shown in the color dialog. / Setzt die angezeigte Auswahl in Kraft, etwa indem die Farben aus dem Farbdialog gespeichert werden. |
| **Undo / Rückgängig** | Reverses the change named by the action, such as the latest tagging decision in the current pass. / Nimmt die bezeichnete Änderung zurück, etwa die letzte Tagging-Entscheidung im aktuellen Durchgang. |

### Back and Close

In a wide Archive window with the thread list hidden, choose **Continue in the
large reader** to read the current thread. Press **Esc** in the reader to return
to the same post in the Archive preview.

**Deutsch:** Ist die Threadliste im breiten Archivfenster ausgeblendet, öffnet
**Im großen Reader weiterlesen** den aktuellen Thread. Mit **Esc** kehrst du
zum selben Beitrag in der Archivvorschau zurück.

Back and **Back to …** for pages and overlays stand at the far left of their
header row, before the title, separated by a gap and thin divider, and come first
in the Tab order. The other buttons are right-aligned. This holds for the Archive
reader's header (**Back to thread list**, **Back to gallery**, **Back to media** and
**Close reader**; German: **Zurück zur Threadliste**, **Zurück zur Galerie**,
**Zurück zu Medien**, **Reader schließen**). Inline rows keep their × close action
at the far right, after the row's own actions, in the details panel (**Hide
details**, German **Details ausblenden**) and Archive preview (**Close preview**,
**Vorschau schließen**). The **Search** button or **Ctrl/⌘+F** toggles the Downloads
search bar. Closing it with the button, shortcut or **Esc** keeps the query and
result count on screen. Use **Clear** to remove the filter. In the Reader toolbar,
**Find** and **Tags** show a small × while their bar is open. Click the button
again, or press **Esc** from that bar to dismiss it. An open tag suggestion list
takes the first press.

The gallery keeps **Back to {target}** at the far left, followed by the favorite
heart and, when there is room, the rating stars. Tooltips and screen-reader names
keep the full action and target, including in narrow rows. **Esc** first dismisses
open controls such as a menu or help, then leaves fullscreen, and only then
closes the gallery or the large Reader. In the Downloads details panel, **Esc**
closes the gallery, then folds the opened reply, and closes the panel only when no
reply is open (see [Replies in the details panel](#replies-in-the-details-panel)).

Dialogs keep their title-bar × at the right; information windows such as media
details and About have no extra Close button. Esc first ends a local edit, recording
or question; it does not close while saving or deleting. Settings asks about unsaved
changes before closing. In the HTML export overlay, the top-right × and **Esc**
close the overlay when idle. They request cancellation instead of closing it
while an export is running. A separate folder picker handles its own Escape.

### Downloads mini reader

**English:** **Details** in **Downloads** shows the thread’s status, progress
and actions, with **Info**, **Problems**, **Posts** and **Media** tabs.
Use the title bar to pause downloads and checks for all threads.
**Problems** appears when there are issues. It lists affected files and offers
retry where available. Downloads is the only workspace with a post dock.
**Alt+Shift+P** toggles the preview. Under **Preview settings**, **Thread preview
by default** starts with **Last used** and remembers the preview state for each
work view. The first opening starts collapsed. Choose **Collapsed** or
**Expanded** to start each session in that state. The settings also offer **Lines per post** (default 3, range 1–8) and **Reading layout**.
The panel's edge cycles through 320, 560 and 880 DIP on double-click, within a
range of 288–1200 DIP as space permits.

Drag the details header or open its **⋯** menu to dock it on the left,
on the right, above, or below the list. **Automatic** puts it below the Downloads list
in narrow windows. A fixed side opens as an overlay in narrow windows. On the
left, the media stage sits at the outer edge, beside the posts or media grid.
Booru, Media, Archive, Reader, and Tagging offer the same directions.
A top dock stands at the very top of the page, above every tool row and side
list; this applies on every page. Resize it at its lower edge. The top and
bottom positions share the saved height.
Drag the bottom dock’s top grip to resize it, or use **↑/↓**, **Home/End**, and **Enter** to reset. Double-click also resets
the height. MeowChan remembers the height, starting at 300 DIP, with a minimum
pinned height of 160 DIP and a maximum of 70% of the available content height.
The dock leaves at least 240 DIP for the list when pinned and opens as an overlay
when the window is too short. Watcher details use their own panel.

With **Read + media**, the current medium appears large beside the post list,
with a thumbnail strip for additional media. Use the play button to watch a saved video here, and **Info** to see
file details and tags. **Automatic** uses this layout from 600 DIP of preview width. Choose
**Posts beside media** to use it from 546 DIP, or **Media inside the post** for the
stacked layout. Drag the divider to set **Post list width (%)** (default 42%,
range 30–70%). **←/→** on the divider change its share by two percentage points,
**Home/End** select the limits and **Enter** or double-click resets it.

In the post list, **↑/↓**, **Home** and **End** select a post. **←/→** switch
media and **Space** opens the gallery at the current medium, including videos.
In the stacked layout, **Space** first opens a closed post. **Enter** or a
double-click opens the post in the Reader. Click a `>>` quote to jump to its post
and use **Replies** to see who answered. **Esc** first closes a displayed preview or compact answer.
In the stacked layout, the next **Esc** closes the open post. **Esc** closes
Details once no inner step remains. In the **Media** grid, **←/→** move across
row breaks and **↑/↓** move by row; **Space** selects or deselects a tile for the
stage, and **Enter** or a double-click opens the gallery at that tile. On the
**Media** stage, **←/→** browse media, **Space** plays or pauses a video (it does
not open the gallery on a still image), **Enter** opens the gallery, and **Esc**
closes the stage.

| Key | Downloads Media grid | Downloads Media stage |
| --- | --- | --- |
| ← / → | Previous / next tile across row breaks | Previous / next medium |
| ↑ / ↓ | Previous / next row | — |
| Space | Select or deselect tile (open or close stage) | Play or pause video (no gallery on still image) |
| Enter | Open gallery at focused tile | Open gallery at staged medium |
| P | Enlarge tile preview | — |
| Esc | Close tile preview, then stage, then Details | Close stage and return focus to grid |

**Deutsch:** **Downloads → Details** zeigt Status, Fortschritt und Aktionen
sowie die Reiter **Infos**, **Probleme**, **Posts** und **Medien**. In der
Titelleiste pausierst du Downloads und Prüfungen für alle Threads. **Probleme**
erscheint bei Bedarf, listet betroffene Dateien auf und bietet, wo möglich,
eine Wiederholung an. Das Post-Dock gibt es nur in Downloads.
**Alt+Umschalt+P** klappt die Vorschau ein oder aus. Unter **Vorschau-Einstellungen**
steht **Thread-Vorschau standardmäßig** auf **Wie zuletzt** und merkt sich den
Zustand je Arbeitsansicht. Beim ersten Öffnen ist die Vorschau eingeklappt. Mit
**Eingeklappt** oder **Ausgeklappt** legst du den Zustand zu Beginn jeder Sitzung
fest. In den Einstellungen
findest du auch **Zeilen je Post** (Standard 3, Bereich 1–8) und **Leseaufbau**. Ein Doppelklick auf den Rand wechselt durch 320, 560 und
880 DIP im verfügbaren Bereich von 288–1200 DIP.

Ziehe am Detailkopf oder öffne dort **⋯**, um die Leiste links, rechts, oberhalb
oder unterhalb der Liste anzudocken. **Automatisch** platziert sie in schmalen Fenstern
unter der Downloadliste. Bei einer festen Seitenposition öffnet sie sich in
schmalen Fenstern als Überlagerung. Links steht die Medienbühne außen, neben
den Posts oder dem Medienraster. Booru, Medien, Archiv, Reader und Tagging
bieten dieselben Richtungen. Oben steht das Dock ganz oben auf der Seite, über
allen Werkzeugzeilen und Seitenlisten; das gilt auf allen Seiten. Ziehe am
unteren Rand, um seine Höhe zu ändern. Für oben und unten merkt sich MeowChan
dieselbe Höhe.
Ziehe für die Höhe des unteren Docks am
oberen Griff oder nutze **↑/↓** und **Pos1/Ende**.
**Enter** oder Doppelklick stellt die Standardhöhe wieder her. MeowChan
speichert die Höhe. Der Standard beträgt 300 DIP, angeheftet sind mindestens
160 DIP und höchstens 70 % der verfügbaren Inhaltshöhe möglich. Die Liste
behält dabei mindestens 240 DIP. Bei zu geringer Fensterhöhe öffnet das Dock
als Überlagerung. Details für Suchbeobachtungen haben ihren eigenen Bereich.

In **Lesen + Medien** erscheint das aktuelle Medium groß neben der Postliste.
Weitere Medien stehen im Vorschaustreifen.
Über die Wiedergabetaste spielst du gespeicherte Videos direkt ab. **Info**
zeigt Dateidaten und Tags. **Automatisch** verwendet diesen Aufbau ab 600 DIP Vorschaubreite. **Posts neben
Medien** ist ab 546 DIP möglich. **Medien im Post** verwendet den gestapelten
Aufbau. Am senkrechten Griff stellst du die **Breite der Postliste (%)** ein
(Standard 42 %, Bereich 30–70 %). **←/→** am Griff ändern den Anteil um zwei
Prozentpunkte, **Pos1/Ende** wählen die Grenzen und **Enter** oder Doppelklick
stellt den Standard wieder her.

In der Postliste wechseln **↑/↓**, **Pos1** und **Ende** den Post. **←/→** wechseln
das Medium, und **Leertaste** öffnet die Galerie beim aktuellen Medium, auch bei
Videos. Im gestapelten Aufbau öffnet **Leertaste** zuerst einen geschlossenen Post.
**Enter** oder Doppelklick öffnet den Post im Reader. Ein Klick auf ein `>>`-Zitat
springt zum zitierten Post. **Antworten** zeigt, wer darauf geantwortet hat. **Esc**
schließt zuerst eine Vorschau oder eine kompakte Antwort. Im gestapelten Aufbau schließt das nächste
**Esc** den geöffneten Post. Sind diese Schritte erledigt, schließt **Esc** die
Details. Im Raster unter **Medien** laufen **←/→** über Zeilenenden weiter und
**↑/↓** wechseln zeilenweise; **Leertaste** wählt eine Kachel für die Bühne an
oder ab, und **Enter** oder Doppelklick öffnet die Galerie bei dieser Kachel. Auf
der **Medien**-Bühne blättern **←/→**, **Leertaste** startet oder pausiert ein
Video (auf einem Standbild öffnet sie keine Galerie), **Enter** öffnet die Galerie
und **Esc** schließt die Bühne.

| Taste | Downloads-Medienraster | Downloads-Medienbühne |
| --- | --- | --- |
| ← / → | Vorige / nächste Kachel über Zeilenenden | Voriges / nächstes Medium |
| ↑ / ↓ | Vorige / nächste Zeile | — |
| Leertaste | Kachel für die Bühne an- oder abwählen | Video abspielen / pausieren (keine Galerie bei Standbild) |
| Enter | Galerie bei fokussierter Kachel öffnen | Galerie beim gezeigten Medium öffnen |
| P | Kachelvorschau vergrößern | — |
| Esc | Kachelvorschau, dann Bühne, dann Details schließen | Bühne schließen und Fokus ins Raster geben |

### Gallery filmstrip / Filmstreifen in der Galerie

**English:** Press **Shift+L** to show or hide the filmstrip. Open **View**
(**Alt+V**, or **More → View** in compact layouts). **Show** controls the
filmstrip, tools, info line and hints. **Arrange** places the filmstrip at the
top or bottom. **Show in thread** opens the current
medium’s post in the Reader. **Ctrl+Shift+T** (**⌘⇧T** on macOS) reopens the tag
input for the current medium after the tag panel has been collapsed.

**Deutsch:** **Umschalt+L** zeigt oder verbirgt den Filmstreifen. Öffne
**Ansicht** (**Alt+V**, in kompakten Leisten über **Mehr → Ansicht**).
**Anzeigen** steuert Filmstreifen, Werkzeuge, Infozeile und Hinweise.
Unter **Anordnen** platzierst du den Filmstreifen oben oder unten. **Im Thread anzeigen**
öffnet den Post des aktuellen Mediums im Reader. **Strg+Umschalt+T** (**⌘⇧T**
auf macOS) öffnet nach dem Einklappen des Tag-Panels wieder die Tag-Eingabe für
das aktuelle Medium.

### Rule templates

The Rules page opens on an overview of saved rules by scope, unsaved drafts and the
read-only built-in defaults (German: **Programmstandards**). **Create rule** (German:
**Regel erstellen**) guides you through Scope, Settings and Review; **Edit**
(**Bearbeiten**) opens the settings of a saved rule directly. Drafts stay on the
overview when you switch pages. After a successful **Save rule** (German: **Regel
speichern**) the page returns to the overview, shows “Rule for … saved. Applies to
new decisions.” and puts keyboard focus on the saved rule's row, or on the new row
for a new rule. If saving is refused or fails, for example because of an invalid
value, a conflicting change or a store error, you stay in the editor and see the
reason. **Discard draft** (German: **Entwurf verwerfen**) is unchanged.

In Rules, each effective media-type or size value names its own origin. **Open
rule** opens that exact Global, Source, Board or Thread scope. **Open parent
scope** moves up one scope. Unsaved drafts and conflicting edits remain available
when returning to their scope; navigation does not save or retry downloads.
Built-in defaults have no stored rule to open. Saving rules does not automatically
reconsider recorded media selections or exclusions, or delete previously saved files.

Maximum file sizes and rule values use binary units: **KiB, MiB and GiB** (1 MiB =
1,048,576 bytes). Provider sizes guide preselection; an unknown size is initially
eligible. Downloaded bytes must also stay within the effective limit for that
medium. Allowing provider size or MD5 differences for a source does not relax this
limit. Previously saved rule limits keep their stored byte value; changing the
unit label does not silently resize them.

In 1.0, open **Rule templates** in Rules. **Create from draft** opens a template
editor: name it, choose whether to include media selection, size limit and/or
image filter, then **Save template**. To reuse it, select the target rule scope
and template, choose **Preview for this scope**, inspect the before/after values,
then **Copy into draft**. Included groups replace their entire current input,
including unfinished text; other groups retain their input. Save the rule
explicitly to make the copied values active. A disabled target rule stays disabled.

**Undo template copy** restores the previous input while available; further edits
or rule/plugin changes can make it unavailable. **Discard draft** returns to the
saved rule. Editing or deleting a template does not update rules that already
received a copy. Plugin grants and runtime settings are excluded; an unavailable
or incompatible filter must be resolved before copying its template.

### Download scheduling

From **Downloads**, open **⋯** beside the URL field and choose **Recheck
timer…**. Settings opens at **Recheck timer (seconds)**, beside the adaptive
thread-check options. Save your changes, then choose **Back to Downloads** to
return to the same list and selection.

Öffne unter **Downloads** das Menü **⋯** neben dem URL-Feld und wähle
**Prüfintervall…**. Die Einstellungen öffnen sich beim Feld **Prüfintervall
(Sekunden)**. Dort findest du auch die **Adaptive Thread-Prüfung**. Speichere
deine Änderungen. **Zurück zu Downloads** bringt dich zu deiner Liste und
Auswahl zurück.

**Start window for restored watches.** After MeowChan starts, the first
automatic check of each restored watch is spread over this window, half a
second apart and never wider than the window. A short window makes a large
profile check all its watches within a few seconds, which costs a burst of
processor time and memory; a longer window checks the last watches later.
Under **Settings → Storage and limits**, **Start window for restored threads
(seconds)** (German: **Startfenster für wiederhergestellte Threads
(Sekunden)**) sets the window (default **120**, range **0–900**; **0** starts
all first checks at once). New watches and **Check now** always start
immediately, and the window applies from the next start of MeowChan.

**Startfenster für wiederhergestellte Threads.** Nach dem Start von MeowChan
wird die erste automatische Prüfung jedes wiederhergestellten Threads über
dieses Fenster verteilt, im Abstand von einer halben Sekunde und nie breiter
als das Fenster. Ein kurzes Fenster lässt ein großes Profil alle Threads
binnen weniger Sekunden prüfen, was eine Spitze bei Prozessorlast und
Arbeitsspeicher kostet; ein längeres Fenster prüft die letzten Threads später.
Unter **Einstellungen → Speicher und Grenzen** legt **Startfenster für
wiederhergestellte Threads (Sekunden)** das Fenster fest (Standard **120**,
Bereich **0–900**; **0** startet alle ersten Prüfungen sofort). Neue Threads
und **Jetzt prüfen** starten immer sofort; das Fenster gilt ab dem nächsten
Start von MeowChan.

New profiles default to **5 MiB/s** and **5 parallel downloads**. Existing profiles
keep their bandwidth limit. In Settings or the first-run setup, enter **0** for
**Unlimited**. MeowChan converts the displayed MiB/s to bytes per second.
Transfer speeds also depend on what the source can supply. Source admission,
server cooldowns, disk work and media verification still apply at any bandwidth
or concurrency setting.

**Parallel downloads per source.** Within the total limit, each source can use
at most this many transfer slots at once, so a single busy source cannot fill
the whole queue. Under **Settings → Downloads**, **Parallel downloads per
source** (German: **Parallele Downloads je Quelle**) sets the cap (default
**256**, range **1–256**; the default adds no cap beyond the total limit, so lower
it to stop one busy source from filling the queue). The total limit and the media
transfer resource limit still apply; watched threads and queued files are not limited by it.

**Parallele Downloads je Quelle.** Innerhalb der Gesamtgrenze kann jede Quelle
höchstens so viele Übertragungsplätze gleichzeitig nutzen, sodass eine einzige
beschäftigte Quelle nicht die ganze Warteschlange füllt. Unter
**Einstellungen → Downloads** legt **Parallele Downloads je Quelle** die
Grenze fest (Standard **256**, Bereich **1–256**; der Standard begrenzt keine Quelle
über die Gesamtgrenze hinaus, senke ihn also, damit eine Quelle nicht die Warteschlange
füllt). Gesamtgrenze und
Ressourcenobergrenze für Mediendownloads gelten weiterhin; beobachtete Threads
und wartende Dateien begrenzt sie nicht.

**Automatic media retries.** Under **Settings → Downloads**, set **Attempts per file**
(default **3**, range **1–10**, including the initial attempt) and the waits before
the first and later retries (defaults **1** and **5** minutes, each **1–1440**).
Changes apply from the next failure and do not move an already scheduled retry.
The special rules for HTTP 404 and 429 still apply.

**Automatische Wiederholung von Mediendownloads.** Unter **Einstellungen → Downloads**
lassen sich **Versuche pro Datei** (Standard **3**, Bereich **1–10**, einschließlich
des ersten Versuchs) und die Wartezeiten für die erste und weitere Wiederholungen
(Standard **1** und **5** Minuten, jeweils **1–1440**) einstellen. Änderungen gelten
ab dem nächsten Fehler; bereits geplante Wiederholungen behalten ihren Termin.
Die Sonderregeln für HTTP 404 und 429 gelten weiterhin.

**Recheck of saved files.** The download queue keeps a verification receipt
for a verified original in the work journal, so it can be reused after a restart.
When the receipt is fresh and the file stamp (including size, modification time,
file identity and drive) and media manifest still match, a thread recheck can skip
reading and hashing that original again. Under **Settings → Downloads**,
**Recheck saved files after (hours)** sets the receipt lifetime (default **72**,
range **1–720**). **Background rechecks (files per minute)** caps the recheck
rate while the download queue is idle and not paused (default **60**, range
**1–600**). Both values are part of the draft until you choose **Save**.

On a later media observation, an expired receipt can lead to a background
recheck; expiry alone does not schedule a check. If MeowChan notices a missing
original or a changed file stamp, it queues the original for repair without
waiting for the background recheck. An outside edit that preserves the stamp can
stay unnoticed until the contents are actually checked again.

**Ended threads.** **Check saved media from ended threads only when changed**
(German: **Gespeicherte Medien beendeter Threads nur bei Änderungen prüfen**)
under **Settings → Downloads** is on by default. For ended threads and paused,
unwatched or unreachable sources, MeowChan checks file metadata such as size
and modification time only occasionally. A detected change or an export
triggers a full check. Turn it off to restore the previous
background check schedule.

**Recheck read budget.** **Background recheck read budget (MiB per minute)**
(German: **Lesebudget der Nachprüfung im Hintergrund (MiB pro Minute)**) under
**Settings → Storage and limits** limits how much the background recheck of
saved files reads per minute, in addition to the files-per-minute rate. After
each file the recheck waits until its size fits this budget, so large videos no
longer drive up disk reads. Downloads, repairs and retries are not limited;
lower values spread the rechecks over a longer time (default **64 MiB**, range
**1–256 MiB**).

**Prüfung gespeicherter Dateien.** Für ein geprüftes Original speichert die
Download-Warteschlange eine Prüfquittung im Arbeitsjournal. Sie kann nach einem
Neustart wiederverwendet werden. Solange die Quittung gültig ist und sowohl der
Dateistempel (u. a. Größe, Änderungszeit, Dateikennung und Laufwerk) als auch das
Medienmanifest noch passen, kann eine Thread-Nachprüfung das erneute Lesen und
Hashen des Originals überspringen. Unter **Einstellungen → Downloads** legt
**Gespeicherte Dateien erneut prüfen nach (Stunden)** die Gültigkeitsdauer fest
(Standard **72**, Bereich **1–720**). **Nachprüfung im Hintergrund (Dateien pro
Minute)** begrenzt die Prüfrate, wenn die Download-Warteschlange frei und nicht
pausiert ist (Standard **60**, Bereich **1–600**). Beide Werte gehören bis zum
**Speichern** zum Entwurf.

Bei einer späteren Medienbeobachtung kann eine abgelaufene Quittung zur
Nachprüfung im Hintergrund führen; der Ablauf allein plant keine Prüfung ein.
Bemerkt MeowChan ein fehlendes Original oder einen geänderten Dateistempel, reiht
es das Original zur Reparatur ein, ohne auf die Hintergrundprüfung zu warten.
Eine Änderung von außen bei unverändertem Stempel kann bis zur nächsten
tatsächlichen Inhaltsprüfung unbemerkt bleiben.

**Beendete Threads.** **Gespeicherte Medien beendeter Threads nur bei
Änderungen prüfen** unter **Einstellungen → Downloads** ist standardmäßig an.
Bei beendeten Threads sowie pausierten, unbeobachteten oder nicht erreichbaren
Quellen prüft MeowChan Dateimetadaten wie Größe und Änderungszeit nur
gelegentlich. Eine erkannte Änderung oder ein Export führt zur vollständigen
Prüfung. Schalte die Option aus, um zum
bisherigen Prüfplan im Hintergrund zurückzukehren.

**Lesebudget der Nachprüfung.** Das **Lesebudget der Nachprüfung im Hintergrund
(MiB pro Minute)** unter **Einstellungen → Speicher und Grenzen** begrenzt, wie
viel die Nachprüfung gespeicherter Dateien pro Minute liest, zusätzlich zur
Rate in Dateien pro Minute. Nach jeder Datei wartet die Nachprüfung, bis deren
Größe in dieses Budget passt; große Videos treiben die Leselast so nicht mehr
hoch. Downloads, Reparaturen und Wiederholungen werden nicht begrenzt; kleinere
Werte verteilen die Nachprüfung auf längere Zeit (Standard **64 MiB**, Bereich
**1–256 MiB**).

**Confirm storage location.** A thread whose saved files MeowChan cannot yet
match to the confirmed download folder shows **Confirm storage location**. In
**Downloads**, choose **Confirm storage location (n)** (German: **Speicherort
bestätigen (n)**) in the **⋯** menu next to **Add**, or in the thread context
menu, to confirm the folder once for all affected threads or the selected ones.
The same action is available under **Status → Diagnostics**. MeowChan checks the
folder locally, counts files that are already there as saved, and queues only
missing files for download; existing files are never downloaded again. The
result line reports what was adopted, missing, scheduled and newly downloaded.
The status line shows progress, and **Cancel storage check** stops the check
between two threads; threads already checked stay confirmed. The check reads
within the background recheck read budget, and adding threads, saving settings,
the Tagging queue, retry and pause keep working while it runs. On Linux, files
that MeowChan had already verified receive a provisional receipt on the first
start after an upgrade, without being read; the real check follows over the
receipt lifetime.

**Speicherort bestätigen.** Ein Thread, dessen gespeicherte Dateien MeowChan noch
nicht dem bestätigten Download-Ordner zuordnen kann, zeigt **Speicherort
bestätigen**. Wähle unter **Downloads** im Menü **⋯** neben **Hinzufügen** den
Eintrag **Speicherort bestätigen (n)** oder den Eintrag im Kontextmenü des
Threads, um den Ordner einmal für alle betroffenen oder die ausgewählten Threads
zu bestätigen. Dieselbe Aktion gibt es unter **Status → Diagnose**. MeowChan
prüft den Ordner lokal, zählt vorhandene Dateien als gespeichert und plant nur
fehlende Dateien zum Download ein; vorhandene Dateien werden nie erneut geladen.
Die Ergebniszeile nennt, was übernommen, fehlend, eingeplant und neu geladen
wurde. Die Statuszeile zeigt den Fortschritt, und **Speicherort-Prüfung
abbrechen** stoppt die Prüfung zwischen zwei Threads; bereits geprüfte Threads
bleiben bestätigt. Die Prüfung liest innerhalb des Lesebudgets der
Hintergrund-Nachprüfung, und Hinzufügen, Einstellungen speichern, die
Tagging-Queue, Wiederholen und Pausieren funktionieren währenddessen weiter.
Unter Linux erhalten bereits geprüfte Dateien beim ersten Start nach einem
Upgrade eine vorläufige Quittung, ohne gelesen zu werden; die echte Prüfung
folgt über die Quittungsgültigkeit verteilt.

Settings → **Media transfer resource limit** configures the safety cap
(**1–256**, default **32**). Save to apply it immediately. Effective parallelism
is the smaller of **Parallel downloads** and this cap; raise both to allow more
than 32 transfers. Higher values use more resources, and source limits and
bandwidth still apply. The Downloads summary and its tooltip distinguish
configured and effective values; the saved parallel-download setting is not
rewritten. Reducing the limit lets existing transfers drain rather than restarting
them. This cap counts active/reserved media-transfer slots and indirectly limits
transfer/buffer resource use; it is not a measured or hard byte/RAM budget, a
file-size limit or a disk-space quota. It does not limit watched threads or count
queued files. The pending queue remains bounded; it is not a count of all media
still available in watched threads.

With **Adaptive thread checks** enabled, a 4chan or 8kun board watch can report
that a watched thread was on the last page of its latest fully numbered catalog. In Downloads,
**Endgame** shows the observation time. The tooltip and thread details show the
page and date. MeowChan uses the configured minimum interval for successful
checks and gives pending media priority. Server cooldowns and manually chosen
priorities still apply.

Ist die **Adaptive Thread-Prüfung** aktiv, kann eine Boardbeobachtung auf
4chan oder 8kun melden, dass ein beobachteter Thread auf der letzten Seite
ihres jüngsten vollständig nummerierten Katalogs stand. **Endspurt** zeigt unter Downloads die Beobachtungszeit. Im
Tooltip und in den Threaddetails stehen Seite und Datum. Für erfolgreiche
Prüfungen gilt dann das eingestellte Mindestintervall. Fällige Medien erhalten
Vorrang. Wartezeiten des Servers und manuell gewählte Prioritäten gelten weiter.

Select one or more thread watches and use **High priority** in the context menu to
favor their next runnable files. Multiple High watches share turns; ready Normal
work still gets a turn after at most three contended High reservations. This is
whole-file scheduling, not a guaranteed byte-rate split. Running files are not
preempted, paused work stays paused, and source limits still apply. **Normal
priority** removes the boost. Priority is session-local and belongs to the exact
watch, not to any later watch with the same URL.

**HTTP 429 backoff, browser challenges and watch-removal undo.** When a server
returns repeated HTTP `429` responses without a `Retry-After` header, MeowChan
escalates the host pause between **Initial download pause after HTTP 429**
(default **15 s**, range **1–60 s**) and **Maximum download pause after repeated
HTTP 429** (default **300 s**, range **60–3600 s**). The per-host error counter
is kept after a pause ends until the host stays quiet for **Quiet period for
resetting the HTTP 429 counter** (default **10 min**, range **1–60 min**); all
three limits sit under **Settings → Storage and limits → Advanced: background,
tray & pacing**. Marked Cloudflare and browser-challenge pages (including
CAPTCHA responses) are reported as browser checks, honor `Retry-After` and host
cooldowns, and avoid blind immediate retries. Moving a download folder on the
same volume also unbinds legacy journal entries whose stored SHA-256 cannot be
verified against a matching copy so they properly offer **Confirm storage
location**. Removing a watch shows **Undo** for 10 seconds, including at the
**Important only** notification level.

**HTTP-429-Backoff, Browser-Prüfungen und Rückgängig.** Antwortet ein Server
wiederholt mit HTTP `429` ohne `Retry-After`, steigert MeowChan die Host-Pause
zwischen **Erste Downloadpause nach HTTP 429** (Standard **15 s**, Bereich
**1–60 s**) und **Maximale Downloadpause nach wiederholtem HTTP 429** (Standard
**300 s**, Bereich **60–3600 s**). Der Fehlerzähler je Host bleibt nach Ablauf
einer Pause erhalten, bis der Host über die **Ruhezeit zum Zurücksetzen des
HTTP-429-Zählers** (Standard **10 Min.**, Bereich **1–60 Min.**) ruhig bleibt;
alle drei Werte stehen unter **Einstellungen → Speicher und Grenzen →
Erweitert: Hintergrund, Tray & Taktung**. Markierte Cloudflare- und
Browser-Prüfungen (einschließlich CAPTCHA-Seiten) werden ausdrücklich als
Browser-Prüfung gemeldet, beachten `Retry-After` sowie Host-Sperren und vermeiden
blinde Sofort-Wiederholungen. Beim Umzug eines Downloadordners innerhalb
desselben Laufwerks werden nicht eindeutig bestätigte Altbestandszeilen sauber
entbunden, sodass sie **Speicherort bestätigen** anbieten. Nach dem Entfernen
einer Beobachtung erscheint **Rückgängig** für 10 Sekunden, auch auf der
Meldungsstufe **Nur Wichtiges**.

### Storage and limits

Settings → **Storage and limits** contains configurable catalog, collection,
cache and import limits. Sizes use binary units (1 KiB = 1024 bytes, 1 MiB =
1024 KiB, 1 GiB = 1024 MiB). **Save** applies the draft. These limits are not a
quota for all media on disk; download file-size rules and free-space reserve are
separate.

Lowering a collection or catalog write limit does not delete stored data or make
an otherwise valid existing store unreadable. New entries or growth beyond the
limit are refused. Corrupt or newer stores can still block changes independently
of the limit; do not delete their files to get past an error.

Start MeowChan with `MEOWCHAN_ENABLE_LOCAL_TAGGER=1` to show the five local
image tagger settings below for manifest size, model weights, input tensor,
minimum confidence and the suggestion store limit.

| Setting | Default | Allowed |
| --- | --- | --- |
| Free-space reserve (GiB) | 1 | 0 to 65536 |
| Shutdown time limit (seconds) | 30 | 5 to 600 |
| Known profiles | 32 | 1 to 256 |
| Folder sources: files | 200000 | 1000 to 2000000 |
| Folder sources: roots | 8 | 1 to 64 |
| Folder sources: parallel hashing | 2 | 1 to 8 |
| Folder sources: largest file to hash (GiB) | 8 | 1 to 1024 |
| Folder sources: rescan interval (minutes) | 0 | 0 to 1440 |
| Folder sources: catalog size (MiB) | 256 | 16 to 4096 |
| Folder sources: gallery hash window | 16 | 0 to 200 |
| Local image tagger: manifest size (KiB) | 1024 | 64 to 8192 |
| Local image tagger: model weights (MiB) | 1024 | 64 to 2048 |
| Local image tagger: input tensor (MiB) | 64 | 1 to 256 |
| Minimum confidence for model tag suggestions (%) | 35 | 5 to 95 |
| Model tag suggestion store limit (MiB) | 32 | 4 to 256 |
| Danbooru catalog limit (MiB) | 32 | 8 to 128 |
| Own tag limit | 1024 | 256 to 20000 |
| Own tag file limit (MiB) | 32 | 8 to 128 |
| Favorites and ratings: entries per list | 50000 | 10000 to 500000 |
| Favorites and ratings: file size (MiB) | 8 | 1 to 128 |
| Post bookmarks | 10000 | 1000 to 100000 |
| Saved searches | 500 | 50 to 5000 |
| Reader groups | 500 | 50 to 5000 |
| Post filter rules | 200 | 20 to 2000 |
| Individually hidden posts | 10000 | 1000 to 100000 |
| Archive tag filters per list | 32 | 8 to 128 |
| URL text export size (MiB) | 1 | 1 to 64 |
| Slash-tag suggestions | 8 | 3 to 20 |
| Video scrub preview cache size (MiB) | 128 | 8 to 4096 |
| Sources page: watch rows per source | 8 | 3 to 200 |
| Ask before “Export all matches” above (files) | 500 | 10 to 100000 |
| Ask before “Export all matches” above (GiB) | 2 | 1 to 1024 |
| Video preview cache size (MiB) | 512 | 16 to 8192 |
| Video preview cache: files | 2048 | 32 to 50000 |
| Gallery image cache (MiB) | 256 | 0 to 4096 |
| Gallery images decoded ahead | 3 | 0 to 20 |
| Gallery images decoded behind | 2 | 0 to 20 |
| Image tile disk cache (MiB) | 128 | 0 to 2048 |
| Unused image memory released after (seconds) | 30 | 0 to 600 |
| Sound check cache: size (MiB) | 64 | 16 to 128 |
| Sound check cache: videos | 400000 | 50000 to 1000000 |
| Media previews kept in memory | 384 | 32 to 8192 |
| Media index cache limit (MiB) | 256 | 16 to 1024 |
| Media index cache: entries | 1000000 | 100000 to 5000000 |
| Media index cache: threads | 200000 | 20000 to 1000000 |
| Work journal startup cache (MiB) | 32 | 1 to 256 |
| Clipboard: URLs checked per read | 32 | 1 to 500 |
| Clipboard: text searched (KiB) | 64 | 4 to 4096 |
| Import: files per batch | 2000 | 1 to 20000 |
| Import: size per batch (GiB) | 50 | 1 to 16384 |
| Import: largest single file (MiB) | 4096 | 1 to 1048576 |
| Import: files in total | 50000 | 1 to 500000 |
| Import: number of batches | 100000 | 1000 to 1000000 |
| Import: tags per batch | 32 | 1 to 256 |
| Import: catalog file size (MiB) | 32 | 1 to 128 |
| Tag suggestions shown | 9 | 3 to 18 |
| Recently used tags remembered | 50 | 0 to 500 |
| Tag undo steps | 20 | 1 to 100 |
| Neighbouring media checked for tags | 2000 | 100 to 20000 |
| File name words used for tags | 8 | 0 to 32 |
| Source tags per medium | 24 | 0 to 200 |
| Media marked for tagging | 500 | 10 to 5000 |

At 75 % utilization, the relevant status line warns for favorites, thread
favorites, ratings, the Danbooru catalog or the saved media index. The message
names the setting that can be raised.

**English (additional limits):** **Archive tag filters per list** bounds each
include/exclude list independently; lowering it does not truncate stored filters.
**URL text export size (MiB)** limits new URL text output, not HTML or original-file
exports: it is the writer budget, not a larger file format. The URL text format
still has a fixed **1 MiB** ceiling, **4096 lines** and **8192 UTF-16 code units per
line**; the current archive plan exports exactly one thread page URL. Raising the
writer budget to 64 MiB does not enable a 64-MiB URL export. Separate identity and
target-path checks still apply. See the [settings and export limits reference
(German)](user-guide/settings-export-and-limits.md).
**Slash-tag suggestions** bounds detected slash-tag suggestions, not the number of
tags you can store or the separate quick-tag chip count. **Video scrub preview
cache size (MiB)** budgets derived timeline previews on disk, not original videos.
**Bundled source plugins per worker** caps how many delivered source plugins may
share one worker process; own builds, installed packages, filters and taggers
always run in their own process, and the value applies after a restart.
**Start window for restored threads (seconds)** spreads the first automatic
check of each restored watch after a start; **0** starts all first checks at
once, while new watches and **Check now** always start immediately. The two
read budgets cap how many MiB per minute the background recheck of saved files
and background folder hashing may read; gallery and manual folder requests read
at full speed, and downloads, repairs and retries are not limited by them.
**Contact sheet: maximum tiles** caps how many selected tiles a single PNG contact
sheet export accepts (default 100, range 1 to 500); higher values increase memory
use while rendering the sheet.
The table gives their defaults and minimum/maximum values from Config.

**Deutsch (zusätzliche Grenzen):** **Archiv-Tagfilter: Tags je Liste** begrenzt jede
Einschluss-/Ausschlussliste einzeln (Standard 32, 8 bis 128); ein niedrigerer Wert
kürzt gespeicherte Filter nicht. **Größe des URL-Textexports (MiB)** begrenzt neue
URL-Textausgaben (Standard 1 MiB, 1 bis 64 MiB), nicht HTML- oder Originaldatei-
Exporte; zusätzliche Schutzgrenzen je Eintrag und Format bleiben bestehen.
Der Wert ist das Writerbudget, keine Erweiterung des Dateiformats: Das URL-Textformat
bleibt auf **1 MiB**, **4096 Zeilen** und **8192 UTF-16-Codeeinheiten je Zeile**
begrenzt. Der heutige Archivplan exportiert genau eine Thread-Seiten-URL.
64 MiB Writerbudget ermöglichen keinen 64-MiB-URL-Export; Identitäts- und
Zielpfadprüfungen gelten weiterhin. Details findest du in der [Referenz zu
Einstellungen und Exportgrenzen](user-guide/settings-export-and-limits.md).
**Slash-Tagvorschläge** begrenzt erkannte Slash-Tagvorschläge (Standard 8, 3 bis 20),
nicht deine gespeicherten Tags oder die separate Zahl der Schnell-Taggen-Chips.
**Größe des Video-Scrub-Vorschau-Caches (MiB)** begrenzt abgeleitete Zeitleisten-
Vorschauen auf dem Datenträger (Standard 128 MiB, 8 bis 4096 MiB), nicht Originalvideos.
**Mitgelieferte Quell-Plugins je Worker-Prozess** begrenzt, wie viele
mitgelieferte Quell-Plugins sich einen Worker-Prozess teilen dürfen (Standard 8,
1 bis 32); eigene Builds, installierte Pakete, Filter und Tagger laufen immer im
eigenen Prozess, und der Wert wirkt nach einem Neustart. **Startfenster für
wiederhergestellte Threads (Sekunden)** verteilt die erste automatische Prüfung
jedes wiederhergestellten Threads nach einem Start (Standard 120, 0 bis 900;
**0** startet alle ersten Prüfungen sofort, neue Threads und **Jetzt prüfen**
starten immer sofort). Die beiden Lesebudgets begrenzen, wie viele MiB pro
Minute die Nachprüfung gespeicherter Dateien (Standard 64 MiB/min, 1 bis
256 MiB/min) sowie das Hashen im Hintergrund von Medienordnern und die lokale
Foto-Ähnlichkeitsindizierung (Standard 64 MiB/min, 1 bis 4096 MiB/min) lesen
dürfen; die Galerie und manuelle Ordneranfragen lesen mit voller Geschwindigkeit, und
Downloads, Reparaturen und Wiederholungen begrenzen sie nicht.
**Kontaktbogen: maximale Kachelzahl** begrenzt, wie viele ausgewählte Kacheln ein
einzelner Kontaktbogen-PNG-Export aufnehmen darf (Standard 100, 1 bis 500); höhere
Werte erhöhen den Speicherbedarf beim Erzeugen.
Alle Größen sind binär: 1 KiB = 1024 Byte, 1 MiB = 1024 KiB.

**English (archive list and reader find limits):** Under **Settings → Storage and limits**, **Archive list: threads per page** sets how many threads the archive results list loads per page (default 50, range 25 to 200; backlink lists keep their fixed 50-entry page size). Changing it aligns the current page and keeps the shown or selected thread reachable across paging, reveal and resume. Three settings bound **Find in thread** in the Reader: **Reader find: maximum posts scanned** (default 10000, range 1 to 100000), **Reader find: maximum hits** (default 10000, range 1 to 100000) and **Reader find: maximum text scanned (MiB)** (default 16 MiB, range 1 to 64 MiB). When a thread exceeds one of these limits, Reader find warns that results are incomplete and points to these settings.

**Deutsch (Archivliste und Reader-Suchgrenzen):** Unter **Einstellungen → Speicher und Grenzen** legt **Archivliste: Threads pro Seite** fest, wie viele Threads die Archiv-Ergebnisliste pro Seite lädt (Standard 50, Bereich 25 bis 200; Backlink-Listen behalten ihre feste Seitengröße von 50). Beim Ändern bleibt die aktuelle Seite sauber ausgerichtet und der gewählte Thread über Pager, Thread-Reveal und Wiederaufnahme erreichbar. Drei Einstellungen begrenzen **Im Thread suchen** im Reader: **Reader-Suche: maximale geprüfte Posts** (Standard 10000, Bereich 1 bis 100000), **Reader-Suche: maximale Treffer** (Standard 10000, Bereich 1 bis 100000) und **Reader-Suche: maximale Textmenge (MiB)** (Standard 16 MiB, Bereich 1 bis 64 MiB). Greift eine Grenze, weist die Reader-Suche auf unvollständige Ergebnisse und diese Einstellungen hin.

The last seven rows form the **Quick tagging** group (German: **Schnell-Taggen**).
They size the [gallery tag panel](#gallery-tag-panel): chips, remembered recent
tags, undo steps, the neighbouring media and file name words used to rank
suggestions, and offered source tags. A value of 0 switches off recent tags, file
name words or source tags where the range allows it. **Save** applies a new value
to panels you open afterwards; an already open panel keeps the limits it opened
with. The one exception is **Recently used tags remembered**: a lower saved value,
including 0, trims the remembered list at once, keeping the newest entries.
**Media marked for tagging** limits the [gallery marking selection](#gallery-tag-panel)
(default 500, 10–5000); its tag-store write limit stays fixed and separate.
The separate [Tagging settings](#tagging-queue-and-settings) control stamp size,
media per walk and decision cards, not the number of suggestion chips.

Cache and confirmation limits behave differently from collection limits. A full
video-preview cache evicts old **derived previews**, never saved originals; the
in-memory thumbnail cache drops least-recently-used previews. If a media index is
too large to save, Media rebuilds it after a restart. The **Export all matches**
thresholds ask before a large copy; confirming does not silently truncate its
selection, but missing files, errors or cancellation can still prevent copies.

The **Work journal startup cache (MiB)** reuses validated journal records while
restoring and starting the session. The budget estimates the memory used by
retained records; it does not cap the app’s total RAM usage. A smaller cache may
mean more repeated parsing, but it does not limit the journal file or discard
saved work. Changes apply at the next startup.

Der **Startcache des Arbeitsjournals (MiB)** hält geprüfte Journaleinträge zur
Wiederverwendung beim Start bereit. Das Budget beruht auf dem geschätzten
Speicherbedarf dieser Einträge und begrenzt nicht den gesamten RAM-Verbrauch.
Bei einem kleineren Cache müssen Einträge unter Umständen öfter eingelesen
werden. Die Journaldatei und gespeicherte Aufträge bleiben unverändert.
Änderungen gelten ab dem nächsten Start.

The sound-check cache remembers whether a video has sound for the Media filter.
Both its byte and entry limits apply. When it cannot keep every derived answer,
the rest is checked again when needed; lowering it does not delete video files.

Some fixed technical limits protect individual records and parsers: bookmark
notes hold at most 8000 Unicode codepoints; reader groups have at most 1000
threads each and 20000 memberships in total. Bookmark, saved-search and
reader-group files are bounded at 32, 8 and 16 MiB respectively. The post-filter
file has a fixed 32 MiB ceiling. Favorites, thread favorites and ratings are read up to 500000 entries and 128 MiB. The
Danbooru, own-tag and import catalogs are read up to 128 MiB even when the
configured write limit is lower; the saved media index is read up to 1 GiB.
A generated video poster is at most 4 MiB. The source-file limit for posters and
timeline hover previews is configurable (default: 512 MiB); it does not limit video playback.
A selected original export (favorites or selection) is bounded at 50000 entries.
The gallery's image/GIF decoder limits remain separate, as described below.

### Performance, photo similarity and plugin worker limits

MeowChan 1.2.0 adds background pacing, photo similarity and plugin worker limits
under **Settings → Storage and limits** (grouped under **Archive, media index &
export history**, **Advanced: background, tray & pacing** and **Advanced: plugin
processes**, each with **Reset group…**):

| Setting | Default | Allowed |
| --- | --- | --- |
| Bundled source plugins per worker process | 8 | 1 to 32 |
| Shared worker crashes before isolation | 2 | 2 to 10 |
| Start window for restored threads (seconds) | 120 | 0 to 900 |
| Background recheck read budget (MiB/min) | 64 | 1 to 256 |
| Folder sources: background read budget (MiB/min) | 64 | 1 to 4096 |
| Initial download pause after HTTP 429 (seconds) | 15 | 1 to 60 |
| Maximum download pause after repeated HTTP 429 (seconds) | 300 | 60 to 3600 |
| Quiet period for resetting the HTTP 429 counter (minutes) | 10 | 1 to 60 |
| Local photo similarity index | off | on / off |
| Photo similarity: maximum bit distance (bits) | 8 | 0 to 64 |
| Photo similarity: maximum results | 100 | 1 to 500 |
| Photo similarity: background CPU target (%) | 50 | 5 to 100 |
| Photo similarity: concurrent indexing jobs | 1 | 1 to 2 |
| Photo similarity: maximum file size (MiB) | 32 | 1 to 64 |
| Photo similarity: maximum source resolution (MP) | 24 | 1 to 40 |
| Photo similarity: decoder buffer budget (MiB) | 32 | 8 to 128 |
| Photo similarity: index cache limit (MiB) | 64 | 8 to 512 |

**Deutsch:** Diese 1.2.0-Grenzen stehen unter **Einstellungen → Speicher und
Grenzen** in den Gruppen **Archiv, Medienindex & Exporthistorie**, **Erweitert:
Hintergrund, Tray & Taktung** und **Erweitert: Pluginprozesse** (jeweils mit
**Gruppe zurücksetzen…**). **Mitgelieferte Quell-Plugins je Worker-Prozess**
(Standard 8, Bereich 1–32) und **Abstürze im gemeinsamen Worker bis zur
Isolation** (Standard 2, Bereich 2–10) gelten nach einem Neustart. Das
Lesebudget für Medienordner (Standard 64 MiB/min, Bereich 1–4096 MiB/min) gilt
gemeinsam für das Hintergrund-Hashing von Medienordnern und die optionale lokale
Foto-Ähnlichkeitsindizierung; das Lesebudget der Nachprüfung im Hintergrund
(Standard 64 MiB/min, Bereich 1–256 MiB/min) gilt gemeinsam für
Prüfquittungen und Speicherort-Bestätigung.

### Settings and session messages

If a number in `settings.json` is outside its allowed range, MeowChan uses the
nearest allowed value at startup. A value it cannot read as a number uses the
default for that setting. MeowChan saves a copy of the original file in the
profile folder before writing the corrections and displays the corrected keys
and their new values once.

Beim Start setzt MeowChan Zahlen außerhalb des erlaubten Bereichs in
`settings.json` auf die nächste Grenze. Für zahlenmäßig nicht lesbare Werte
gilt der Standard der jeweiligen Einstellung. MeowChan sichert die Originaldatei
vor der Korrektur im Profilordner und zeigt die betroffenen Schlüssel mit ihren
neuen Werten einmal an.

Settings shows one category at a time, with its navigation beside the content.
In narrow windows, open **Sections**, select a category and choose **Go to section**.
Switching categories keeps all drafts, including invalid text. **Save** applies
changes across every category; **Discard draft** reverts all unapplied edits.
Saving with an invalid field opens its category so you can correct it.

The search and the three-dot **More** menu sit above the actual settings content
column, outside the scrolling form. Their combined row aligns with the form below,
not with the title or category navigation. When
the category sidebar collapses in a narrow window, the row follows the content.
Ctrl+F (Command+F on macOS) focuses the search. It finds settings by name, hint or
key, including English terms in other languages. Results update as you type.
Up/Down selects a hit; Enter or a click jumps to it and opens its group. A screen
reader can receive the current hit's position and name, or the empty-result notice.

Under **Notifications** (German: **Benachrichtigungen**), independently enable or
disable **Success and information popups**, **Warning popups** and **Error popups**,
then Save. These control in-app popups. Warnings and errors remain at the affected
action and in **Status → Diagnostics → Messages this session**. Select an entry to inspect
or copy its details. **Clear session messages** clears that list; it does not fix
the underlying problem. The list ends with the app session. Field validation and
confirmation dialogs still apply when popups are disabled.

**New in 1.1.0:** the central banner and each popup have an
explicit **×**. Closing one acknowledges that occurrence for the current app
session, suppresses matching queued/repeated displays and leaves its diagnostic
entry/count intact. Another source or failure still has its own message. Clearing
Status → Diagnostics does not re-enable acknowledged messages. Passive popup expiry does
not acknowledge a failure. Unstructured provider errors still distinguish their
exact diagnostic text; changed error details can represent a separate occurrence.

<!-- RELEASE-GALLERY-1.2.0:START:help-settings -->
<!--
<table>
  <tr><th>Settings (English)</th><th>Einstellungen (Deutsch)</th></tr>
  <tr>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/settings-en-dark.png"><img src="../Assets/screenshots/1.2.0/settings-en-light.png" alt="MeowChan 1.2.0 — Settings editor (English)"></picture></td>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/settings-de-dark.png"><img src="../Assets/screenshots/1.2.0/settings-de-light.png" alt="MeowChan 1.2.0 — Einstellungen (Deutsch)"></picture></td>
  </tr>
</table>
-->
<!-- RELEASE-GALLERY-1.2.0:END -->

### App themes and colors

Open **Settings → Interface**. Under **Theme**, choose **Light**, **Dark**,
**System**, **Sepia**, **Classic (dark)** or **Classic (light)**, then select
**Save**. **Dark** starts with the soft surface-step palette (no pure black): page,
panels, fields and popups are told apart by lightness instead of outlines, and
fields are lighter than the page in **Light**. **System** uses your Light or Dark
colors according to the system setting. Profiles that previously used **OLED
Black** now use **Dark**. **Sepia** and the two **Classic** themes use fixed
colors; **Classic** keeps the earlier look (pure black page in the dark variant).

To edit the built-in palettes, select **Customize colors…**. Choose **Light** or
**Dark** in the editor and change the accent or individual colors. **Apply**
saves the colors and applies them without a restart. The color editor requires
a contrast of at least 4.5 : 1 for text. If your saved Dark colors fall below
that minimum with the new palette, MeowChan shows the built-in Dark colors.
Open **Customize colors…** to adjust your saved colors.

In the **Theme library** you can keep several named themes in the same profile.

1. Select **Light** or **Dark** under **Theme**, then choose **Create theme…**.
   The new theme starts with the saved colors for that base. Give it a name,
   choose an accent preset or edit the accent directly, and adjust colors
   such as the background and text. **Apply** saves and activates the theme.
2. To switch between themes, select a name under **Theme** and choose **Save**.
   For a selected named theme, **Edit colors…** opens its saved colors and
   **Save as theme…** opens a copy you can save under a new name. The light/dark
   button in the header switches between the built-in palettes.
3. Select a saved named theme and choose **Export theme…**. Save the
   `.theme.json` file to share its name, base and color changes.
4. In the receiving profile, choose **Import theme…** and open the file. Check
   the name and colors in the editor. If the name is already in use, enter a
   different one. Choose **Apply** to save and activate the imported theme or
   **Cancel** to leave the profile as it was.
5. The same picker opens KDE Plasma `.colors` and Base16 or Base24 `.yaml` or
   `.yml`. MeowChan imports colors only, never window frames or effects. Base16
   maps all 16 palette slots to background, panel, raised, hover, border, text,
   muted text, hover text, accent, status, tag and statistics colors; Base24
   maps all 24 slots and also fills cards, popups, selected chip outlines and
   hover accents. KDE fills the same core roles plus about nine more
   semantic roles when the scheme defines them. MeowChan builds every remaining
   color from its Light or Dark base. An import report in the preview lists, per
   role, what was taken directly, derived, adjusted for contrast or not used.
   The Reader keeps its own color scheme unless it is set to **App theme**.
   For Tinted Base16 and Base24, MeowChan uses the `variant` field when present.
   For KDE and files without a variant, it infers the base from
   the background and text. MeowChan can adapt link and muted text colors and
   derived surfaces for readable text, with a note in the preview. Check the
   base, preview and contrast messages before applying. Exports from the library use MeowChan's `.theme.json`.
6. The picker also opens VS Code color themes (`.json` or `.jsonc`, comments and
   trailing commas allowed) and Windows Terminal color schemes (a single scheme or
   a whole `settings.json`). MeowChan recognizes them by their content, not their
   name, and never reads one of its own `.theme.json` files as a foreign theme or
   the other way round. A `settings.json` with several schemes asks which one to
   import. For VS Code, the workbench and terminal colors fill the background,
   panel, text, muted text, accent, status, tag and statistics roles; semi-transparent
   colors are blended with the background. A referenced base theme (`include`) is
   never opened, only listed in the import report as not used, and code token colors
   are not imported. Windows Terminal fills the background, text, muted text, accent,
   status, tag and statistics roles from its 16 terminal colors. The largest foreign
   file the import opens is **Settings → Storage and limits → Advanced: background, tray & pacing → Foreign
   theme file: largest size (KiB)**: default 256, range 32 to 2048 KiB. A larger file is refused with a
   message. MeowChan's own `.theme.json` stays limited to 32 KiB.
7. Open a GTK or libadwaita `.css` palette in the same picker. MeowChan reads
   named colors and palette variables from the selected file. On Linux,
   **Import from desktop…** lists installed KDE and GTK palettes with the
   active ones first. A desktop palette can include CSS files from its theme
   directory. Adwaita may store its palette in GTK itself, in which case the
   dialog explains how to choose a palette on disk. Set the CSS read limit
   under **Storage and limits → Import**.

**Remove theme…** asks before removing the selected named theme from the profile.
If it was active, MeowChan uses its built-in Light or Dark base afterward.

### App-Farbschemata und eigene Themes

Öffne **Einstellungen → Oberfläche**. Wähle unter **Farbschema** **Hell**,
**Dunkel**, **System**, **Sepia**, **Klassisch (dunkel)** oder **Klassisch (hell)**
und klicke auf **Speichern**. **Dunkel** verwendet standardmäßig die weiche
Flächenleiter-Palette (kein reines Schwarz): Seite, Panels, Felder und Popups
unterscheiden sich durch Helligkeit statt durch Rahmen, und in **Hell** sind
Felder heller als die Seite. **System** wählt je nach Systemeinstellung deine
Farben für Hell oder Dunkel. Profile, die bisher **OLED-Schwarz** verwendeten,
nutzen jetzt **Dunkel**. **Sepia** und die beiden **Klassisch**-Themes haben feste
Farben; **Klassisch** behält den früheren Look (reines Schwarz in der dunklen
Variante).

Mit **Farben anpassen…** bearbeitest du die eingebauten Paletten. Wähle im
Editor **Hell** oder **Dunkel** und ändere den Akzent oder einzelne Farben.
**Übernehmen** speichert die Farben und wendet sie ohne Neustart an. Der Editor
verlangt für Text einen Kontrast von mindestens 4,5 : 1. Unterschreiten deine
gespeicherten Farben für Dunkel mit der neuen Palette diesen Mindestwert,
zeigt MeowChan die eingebauten Farben für Dunkel. Mit **Farben anpassen…**
kannst du die gespeicherten Farben bearbeiten.

Unter **Eigene Themes** kannst du mehrere Themes mit eigenen Namen im selben
Profil speichern.

1. Wähle unter **Farbschema** **Hell** oder **Dunkel** und dann
   **Theme erstellen…**. Das neue Theme startet mit den gespeicherten Farben
   dieser Basis. Gib ihm einen Namen, wähle eine Akzent-Vorlage oder ändere
   den Akzent direkt und passe Farben wie Hintergrund und Text an. Mit
   **Übernehmen** speicherst und aktivierst du das Theme.
2. Zum Wechseln wähle den Namen unter **Farbschema** und klicke auf
   **Speichern**. Mit **Farben bearbeiten…** öffnest du die gespeicherten
   Farben des ausgewählten Themes. **Als Theme speichern…** öffnet eine Kopie,
   die du unter einem neuen Namen speichern kannst. Die Hell-Dunkel-Schaltfläche
   in der Kopfleiste wechselt zwischen den eingebauten Paletten.
3. Wähle ein gespeichertes eigenes Theme und klicke auf **Theme exportieren…**.
   Gib die gespeicherte `.theme.json`-Datei weiter. Sie enthält den Namen, die
   Basis und die Farbänderungen des Themes.
4. Wähle im Zielprofil **Theme importieren…** und öffne die Datei. Prüfe den
   Namen und die Farben im Editor. Ist der Name bereits vergeben, gib einen
   anderen ein. Mit **Übernehmen** speicherst und aktivierst du das importierte
   Theme. Mit **Abbrechen** bleibt das Profil wie zuvor.
5. Dieselbe Dateiauswahl öffnet KDE-Plasma-`.colors` sowie Base16- oder
   Base24-`.yaml` und `.yml`. MeowChan übernimmt nur Farben, nie Fensterrahmen
   oder Effekte. Base16 ordnet alle 16 Palettenplätze Hintergrund, Fläche,
   Erhöhung, Hover, Rand, Text, gedämpftem Text, Hover-Text, Akzent sowie
   Status-, Tag- und Statistikfarben zu; Base24 ordnet alle 24 Plätze zu und
   füllt zusätzlich Karten, Popups, Auswahlränder für Chips und Akzent-Hover.
   KDE füllt dieselben
   Kernrollen und rund neun weitere semantische Rollen, wenn das Schema sie
   enthält. Alle übrigen Farben erzeugt MeowChan aus der hellen oder dunklen
   Basis. Ein Importbericht in der Vorschau nennt je Rolle, was direkt
   übernommen, abgeleitet, für den Kontrast angepasst oder nicht verwendet
   wurde. Der Reader behält sein eigenes Farbschema, außer er steht auf
   **App-Farbschema**. Bei Tinted Base16 und Base24 gilt das Feld `variant`,
   sofern es angegeben ist. Bei KDE und Dateien ohne Variante leitet
   MeowChan die Basis aus Hintergrund und Text ab. Für lesbaren Text kann
   MeowChan Linkfarben, gedämpfte Schriftfarben und abgeleitete Flächen anpassen.
   Die Vorschau weist darauf hin. Prüfe Basis und Kontrasthinweise vor dem Übernehmen. Die Bibliothek exportiert MeowChan-`.theme.json`.
6. Die Dateiauswahl öffnet auch VS-Code-Farbthemes (`.json` oder `.jsonc`,
   Kommentare und abschließende Kommas erlaubt) und Windows-Terminal-Farbschemata
   (ein einzelnes Schema oder eine ganze `settings.json`). MeowChan erkennt sie am
   Inhalt, nicht am Namen, und liest nie ein eigenes `.theme.json` als fremdes
   Theme oder umgekehrt. Enthält eine `settings.json` mehrere Schemata, fragt
   MeowChan, welches importiert werden soll. Bei VS Code füllen die Workbench-
   und Terminalfarben Hintergrund, Fläche, Text, gedämpften Text, Akzent sowie
   Status-, Tag- und Statistikrollen; halbtransparente Farben werden mit dem
   Hintergrund verrechnet. Ein referenziertes Basis-Theme (`include`) wird nie
   geöffnet, sondern im Importbericht nur als nicht verwendet aufgeführt;
   Code-Token-Farben werden nicht übernommen. Windows Terminal füllt Hintergrund,
   Text, gedämpften Text, Akzent sowie Status-, Tag- und Statistikrollen aus seinen
   16 Terminalfarben. Die größte fremde Datei, die der Import öffnet, stellst du
   unter **Einstellungen → Speicher und Grenzen → Erweitert: Hintergrund, Tray &
   Taktung → Fremde Theme-Datei: größte Größe (KiB)** ein:
   Standard 256, Bereich 32 bis 2048 KiB. Eine größere Datei wird mit einer
   Meldung abgelehnt. Das eigene `.theme.json` von MeowChan bleibt auf 32 KiB
   begrenzt.
7. Öffne eine GTK- oder libadwaita-Palette als `.css` in derselben Dateiauswahl.
   MeowChan liest benannte Farben und Palettenvariablen aus der gewählten Datei.
   Unter Linux listet **Vom Desktop importieren…** installierte KDE- und
   GTK-Paletten auf und zeigt aktive Paletten zuerst. Eine Desktop-Palette
   kann CSS-Dateien aus ihrem Theme-Verzeichnis einbinden. Wenn Adwaita seine
   Palette in GTK selbst speichert, erklärt der Dialog, wie du eine Palette
   als Datei auswählst. Das CSS-Leselimit findest du unter
   **Speicher und Grenzen → Import**.

**Theme entfernen…** fragt nach, bevor das ausgewählte eigene Theme aus dem
Profil entfernt wird. War es aktiv, verwendet MeowChan danach seine eingebaute
helle oder dunkle Basis.

### Window material and effects

**English:** Open **Settings → Interface → Effects**. **Window material** is **off by
default**; nothing runs until you choose a mode. **Automatic** tries Mica, then
Acrylic, then Blur and finally stays opaque; **Mica (Windows 11)**, **Acrylic**,
**Blur** and **Transparent** pick one effect with their own fallbacks, and **Mica
Alt (experimental)** needs Windows 11 build 22621 or later. The status line shows
which level is active. Modes the system cannot provide are greyed out with the
reason (macOS offers a system blur only; on Linux blur needs KWin and a
compositor; Mica needs Windows 11).

Material is an **accent only**. Under **Material zones**, tick the areas that may
use it: title bar, sidebar and navigation, docks and toolbars, and settings and
About (default: title bar and navigation). Content, the viewer, gallery grids,
video, menus and popups always stay opaque. **Material opacity (tint)**
defaults to 80% (range 50–100%; at 100% the material is off) and MeowChan raises
it when needed to keep text readable. **Grain** (on) adds a faint texture, and
**Material preview** shows a sample window before you save. Material pauses in
full screen, in high contrast, with system power saving or reduced transparency
and while a video is visible. **Pause material while scrolling or playing video**
is on by default. After scrolling stops, material returns after 300 ms by default
(range 150–1500 ms).

More effects, all optional: **Window border color** (Windows 11: default, accent
or none), **Viewer background** (**Solid**, **Blurred media** or **Ambient glow**,
intensity default 40%, range 0–100%; the viewer and video stay opaque),
**Accent color** (**System**, **From medium** or **Custom**; the accent from the
shown medium is limited so that text keeps a contrast of at least 4.5 : 1),
**Elevation shadows and focus glow** (off), **Overlay shadows**, and **Motion**
(**Auto**, **Full**, **Reduced**, **Off**) with **Animation duration** (default
100%, range 0–150%, at most 300 ms per transition) and **Animation curve**.
**Disable effects on battery or remote desktop** is on by default. High contrast
always switches the effects off. On Linux see
[Linux window effects and compositor recipes](#linux-window-effects-and-compositor-recipes).

**Deutsch:** Öffne **Einstellungen → Oberfläche → Effekte**. Das **Fenster-Material**
ist **standardmäßig aus**; ohne Auswahl läuft nichts. **Automatisch** versucht
Mica, dann Acryl, dann Weichzeichner und bleibt zuletzt deckend; **Mica (Windows
11)**, **Acryl**, **Weichzeichner** und **Transparent** wählen einen Effekt mit
eigener Rückfallkette, und **Mica Alt (experimentell)** braucht Windows 11 ab
Build 22621. Die Statuszeile zeigt die aktive Stufe. Modi, die das System nicht
bietet, sind mit Begründung ausgegraut (macOS bietet nur einen System-Weichzeichner;
unter Linux braucht der Weichzeichner KWin und einen Compositor; Mica braucht
Windows 11).

Das Material ist **nur ein Akzent**. Unter **Material-Zonen** wählst du die Flächen,
die es nutzen dürfen: Titelleiste, Seitenleiste und Navigation, Docks und
Werkzeugleisten sowie Einstellungen und Über (Standard: Titelleiste und
Navigation). Inhalte, Betrachter, Galerie-Raster, Videos, Menüs und Popups bleiben
immer deckend. Die **Material-Deckkraft (Tint)** steht auf 80 % (Bereich 50–100 %;
bei 100 % ist das Material aus); MeowChan erhöht sie bei Bedarf, damit Text lesbar
bleibt. Die **Körnung** (an) fügt eine feine Textur hinzu, und die
**Material-Vorschau** zeigt ein Beispielfenster vor dem Speichern. Das Material
pausiert im Vollbild, bei hohem Kontrast, bei System-Energiesparen oder reduzierter
Transparenz und solange ein Video sichtbar ist. **Material beim Scrollen und
Abspielen pausieren** ist standardmäßig an. Nach dem Scrollen kehrt das Material
standardmäßig nach 300 ms zurück (Bereich 150–1500 ms).

Weitere Effekte, alle optional: **Fensterrahmenfarbe** (Windows 11: Standard,
Akzent oder keine), **Betrachter-Hintergrund** (**Einfarbig**, **Unscharfes Medium**
oder **Ambient-Glühen**, Intensität Standard 40 %, Bereich 0–100 %; Betrachter und
Video bleiben deckend), **Akzentfarbe** (**System**, **Aus Medium** oder **Eigene**;
der Akzent aus dem gezeigten Medium wird so begrenzt, dass Text einen Kontrast von
mindestens 4,5 : 1 behält), **Höhenschatten und Fokus-Glow** (aus), **Schatten für
Überlagerungen** und **Bewegung** (**Auto**, **Voll**, **Reduziert**, **Aus**) mit
**Animationsdauer** (Standard 100 %, Bereich 0–150 %, höchstens 300 ms je Übergang)
und **Animationskurve**. **Effekte im Akkubetrieb/RDP aus** ist standardmäßig an.
Hoher Kontrast schaltet die Effekte immer ab. Unter Linux siehe
[Linux window effects and compositor recipes](#linux-window-effects-and-compositor-recipes).

### Theme studio, imports and theme packages

**English:** Open **Settings → Interface**. **Customize colors…** (or **Edit
colors…** for your own theme) opens the theme studio with tabs for **Colors**,
**Shape & density**, **Text**, **Depth & material**, **Motion**, **Icons &
mascot** and **Reader**. **Try in window** shows an unsaved draft across the whole
window; cancelling or closing restores everything. **Fix contrast** moves text
colors that are too weak to a contrast of 4.5 : 1, and **Apply** saves the draft.
Window frames and title bars always keep their fixed shape.

**Create theme…** / **Save as theme…** keep named themes in the **Theme library**.
Themes use format v2 (light and dark variants, palette aliases, shape, density,
type, motion, elevation and reader colors; see `docs/theming/README.md`, the
schema `docs/theming/theme-v2.schema.json` and the example
`docs/theming/theme-v2.example.json`). Version 1 files stay readable. **Export
theme…** writes a theme file; **Export theme pack…** writes a `.meowpack`.

**Import theme…** accepts MeowChan themes (`.json`, `.meowtheme.json`), packages
(`.meowpack`) and foreign formats, recognized by their content: **Base16** and
**Base24** (`.yaml`, `.yml`), **KDE** color schemes (`.colors`), **Visual Studio
Code** themes (`.json`, `.jsonc`), **Windows Terminal** schemes (one scheme or a
whole `settings.json`; you choose which scheme to import) and **GTK/libadwaita**
colors (`.css`). On Linux, **Import from desktop…** lists installed and active
KDE and GTK themes. A preview shows an **Import report** (directly imported,
derived, adjusted for contrast, not used); colors are always opaque and adjusted
for readable contrast, and nothing is saved until you choose **Apply**. Window
frames, window-manager themes and executable parts are never imported. Set
**Reader color scheme** to **App theme** to let an imported theme color the
Reader. Size limits for imports are under **Settings → Storage and limits**
(**Foreign theme file: largest size**, **GTK color import limit**, theme manifest
and entry limits).

A **`.meowpack`** is a ZIP file with a `manifest.json` and a `theme.json` (a
license is required) and optionally fonts (`.ttf`, `.otf`), icons, a mascot and a
license file. Before anything is installed, MeowChan checks the paths, file
types, compression ratio and the limits **Uncompressed theme pack size**, **Total
font size per theme pack**, **Size of one theme font file** and **Font files per
theme pack**; it runs no code from packages. The preview shows the license and
the author. Sharing a package means passing on the file; sharing through the
marketplace comes with 1.4.0 or later.

Further personal settings under **Settings → Interface** always win over the
theme and survive a theme change: **Interface font**, **Reader font** and
**Monospace font** (the chosen family is placed first; the bundled Inter and Noto
Sans and the symbol fallbacks stay behind it), **Use system font**, **Control
corner rounding** (default 100%, range 0–150%; window frames stay square),
**Control and row density** (default 100%, range 80–125%), **Interface text
scale** (default 100%, range 90–150%), **Overlay shadows** and the animation
settings. **Use system accent color** (off) follows the accent of Windows, macOS
or the Linux desktop portal for Light and Dark. Under **Mascot**, show the
built-in cats, **Own mascot** (a license of up to 200 characters is required; the
picture is scaled and stored without metadata) or none; the program icon stays
the orange cat. Limits for your own mascot are under **Settings → Storage and
limits**. **Reset shape**, **Reset density**, **Reset fonts** and **Reset
reader** return a personal setting to what the theme decides.

**Deutsch:** Öffne **Einstellungen → Oberfläche**. **Farben anpassen…** (bei einem
eigenen Theme **Farben bearbeiten…**) öffnet das Theme-Studio mit den Tabs
**Farben**, **Form & Dichte**, **Schrift**, **Tiefe & Material**, **Bewegung**,
**Icons & Maskottchen** und **Reader**. **Im Fenster ausprobieren** zeigt einen
ungespeicherten Entwurf im ganzen Fenster; Abbrechen oder Schließen stellt alles
wieder her. **Kontrast korrigieren** verschiebt zu schwache Textfarben auf einen
Kontrast von 4,5 : 1, **Übernehmen** speichert den Entwurf. Fensterrahmen und
Titelleisten behalten immer ihre feste Form.

**Theme erstellen…** / **Als Theme speichern…** legen benannte Themes in der
**Theme-Bibliothek** ab. Themes nutzen das Format v2 (helle und dunkle Varianten,
Palettenaliase, Form, Dichte, Schrift, Bewegung, Höhen und Reader-Farben; siehe
`docs/theming/README.md`, das Schema `docs/theming/theme-v2.schema.json` und das
Beispiel `docs/theming/theme-v2.example.json`). Dateien der Version 1 bleiben
lesbar. **Theme exportieren…** schreibt eine Theme-Datei, **Theme-Paket
exportieren…** eine `.meowpack`.

**Theme importieren…** nimmt MeowChan-Themes (`.json`, `.meowtheme.json`), Pakete
(`.meowpack`) und Fremdformate an, die am Inhalt erkannt werden: **Base16** und
**Base24** (`.yaml`, `.yml`), **KDE**-Farbschemata (`.colors`), **Visual Studio
Code**-Themes (`.json`, `.jsonc`), **Windows-Terminal**-Schemata (ein Schema oder
eine ganze `settings.json`; du wählst das Schema) und **GTK/libadwaita**-Farben
(`.css`). Unter Linux listet **Vom Desktop importieren…** installierte und aktive
KDE- und GTK-Themes. Eine Vorschau zeigt einen **Importbericht** (direkt
übernommen, abgeleitet, für Kontrast angepasst, nicht verwendet); Farben sind
immer deckend und für gute Lesbarkeit angepasst, und erst **Übernehmen**
speichert. Fensterrahmen, Fenstermanager-Themes und ausführbare Teile werden nie
importiert. Stelle das **Farbschema des Readers** auf **App-Farbschema**, damit ein
importiertes Theme auch den Reader färbt. Größengrenzen für Importe stehen unter
**Einstellungen → Speicher und Grenzen** (**Fremde Theme-Datei: größte Größe**,
**Größenlimit für GTK-Farbimport**, Grenzen für Theme-Manifest und Einträge).

Eine **`.meowpack`** ist eine ZIP-Datei mit `manifest.json` und `theme.json`
(Lizenz erforderlich) und optional Schriften (`.ttf`, `.otf`), Symbolen,
Maskottchen und einer Lizenzdatei. Vor der Installation prüft MeowChan Pfade,
Dateitypen, Kompressionsverhältnis und die Grenzen **Entpackte Größe eines
Theme-Pakets**, **Gesamtgröße der Schriften je Theme-Paket**, **Größe einer
Theme-Schriftdatei** und **Schriftdateien je Theme-Paket**; Code aus Paketen wird
nie ausgeführt. Die Vorschau zeigt Lizenz und Autor. Ein Paket teilst du, indem du
die Datei weitergibst; das Teilen über den Marktplatz kommt mit 1.4.0 oder später.

Weitere persönliche Einstellungen unter **Einstellungen → Oberfläche** haben immer
Vorrang vor dem Theme und bleiben beim Themewechsel erhalten: **Schrift der
Oberfläche**, **Schrift im Reader** und **Festbreitenschrift** (die gewählte Familie
steht an erster Stelle; das mitgelieferte Inter und Noto Sans und die
Symbol-Ersatzschriften bleiben dahinter), **Systemschrift verwenden**, **Rundung der
Bedienelemente** (Standard 100 %, Bereich 0–150 %; Fensterrahmen bleiben eckig),
**Dichte von Bedienelementen und Zeilen** (Standard 100 %, Bereich 80–125 %),
**Schriftgröße der Oberfläche** (Standard 100 %, Bereich 90–150 %), **Schatten für
Überlagerungen** und die Animationseinstellungen. **Systemakzentfarbe verwenden**
(aus) folgt dem Akzent von Windows, macOS oder dem Linux-Desktop-Portal für Hell
und Dunkel. Unter **Maskottchen** zeigst du die eingebauten Katzen, **Eigenes
Maskottchen** (eine Lizenz mit bis zu 200 Zeichen ist erforderlich; das Bild wird
skaliert und ohne Metadaten gespeichert) oder keines; das Programmsymbol bleibt die
orange Katze. Grenzen für dein Maskottchen stehen unter **Einstellungen → Speicher
und Grenzen**. **Form zurücksetzen**, **Dichte zurücksetzen**, **Schriften
zurücksetzen** und **Reader zurücksetzen** geben eine persönliche Einstellung an das
Theme zurück.

### Resetting and exporting settings

**English:** Use **Reset section…** beside one of the seven editable section headings
(Interface, Reading & media, Downloads, Storage and limits, Updates,
Notifications, Session and window), or **Reset all editable settings** in the
page’s **⋯ (More settings actions)** menu. Confirm
with **Reset draft** or choose **Cancel**. Reset changes only the unsaved draft;
it does not save settings, delete local data or revoke/grant source permissions.
You still need **Save** to apply the defaults; **Discard draft** returns to your
saved settings instead. Shortcut bindings have their own reset in the shortcut
editor and are not changed by these section/all-settings reset actions.

Under **More settings actions**, choose **Export saved settings…** and a destination.
The suggested filename is `meowchan-settings-yyyy-MM-dd_HH-mm-ss-fff.json`.
MeowChan replaces existing files only where it can publish the complete export in
one operation. If the destination cannot do that, choose a new file. The export uses the
saved settings, even if another category has an invalid or unsaved draft. It does
not save, discard or change that draft. The JSON includes `SchemaVersion` and
`ExportedBy` but omits window geometry, first-run/notice state, integrity consent,
session pause, the last export/frame directories and last-used Status segment.
Download paths and shortcut bindings are included: review the file before sharing
it. This is not an archive, plugin, credential or whole-profile backup. Canceling
the picker leaves the draft alone; an export error is shown on the settings page
without saving the draft.

To load a portable settings file, choose **Import settings into draft…** under
**More settings actions** and pick a JSON export. Import validates the schema
(schema version 1) and value ranges, ignores profile-local state, and loads
portable settings into the unsaved draft, including toolbar customizations,
custom themes, column layouts for each work view, sort orders and shortcut
bindings. If you have an unsaved draft, MeowChan shows a summary and asks before
replacing it. Absolute paths written for another operating system are skipped and
listed, while the other settings are loaded. Theme package files travel separately
as theme packages. Select **Save** to apply the imported settings or **Discard draft**
to return to your saved settings. Canceling the picker or selecting an invalid
or unsupported file leaves your existing draft unchanged.

**Deutsch:** Nutze **Abschnitt zurücksetzen…** neben einer der sieben bearbeitbaren
Abschnittsüberschriften (Oberfläche, Lesen & Medien, Downloads, Speicher und Grenzen,
Updates, Benachrichtigungen, Sitzung und Fenster) oder **Alle bearbeitbaren
Einstellungen zurücksetzen** im **⋯-Menü (Weitere Einstellungsaktionen)** oben. Bestätige mit **Entwurf zurücksetzen** oder wähle **Abbrechen**.
Zurücksetzen ändert nur den ungespeicherten Entwurf. Es speichert keine Einstellungen,
löscht keine lokalen Daten und ändert keine Quellenerlaubnis. Erst **Speichern**
übernimmt die Standards; **Entwurf verwerfen** kehrt dagegen zu deinen gespeicherten
Werten zurück. Tastenkürzel setzt du separat im Kürzel-Editor zurück; die
Abschnitts-/Gesamtaktionen ändern sie nicht.

Wähle unter **Weitere Einstellungsaktionen** den Eintrag **Gespeicherte Einstellungen
exportieren…** und ein Ziel. Der Dateivorschlag lautet
`meowchan-settings-yyyy-MM-dd_HH-mm-ss-fff.json`. MeowChan ersetzt eine vorhandene
Datei nur, wenn der vollständige Export in einem Schritt an ihre Stelle treten kann.
Andernfalls wähle eine neue Datei. Exportiert werden die gespeicherten Einstellungen,
auch bei einem ungültigen oder ungespeicherten Entwurf in einer anderen Kategorie.
Der Entwurf wird weder gespeichert noch verworfen oder verändert. Die JSON-Datei
enthält `SchemaVersion` und `ExportedBy`, aber keine Fenstergeometrie,
Ersteinrichtungs-/Hinweiszustände, Integritätserlaubnisse, Sitzungspause, zuletzt
benutzten Export-/Einzelbildordner oder zuletzt geöffneten Status-Bereich.
Downloadpfade und Tastenkürzel sind enthalten: Prüfe die Datei vor dem Weitergeben.
Sie ersetzt keine Archiv-, Plugin-, Zugangsdaten- oder vollständige Profilsicherung.
Brichst du die Dateiauswahl ab oder schlägt der Export fehl, bleibt dein Entwurf
unverändert; ein Exportfehler wird auf der Einstellungsseite angezeigt.

Um eine portable Einstellungsdatei zu laden, wähle unter **Weitere
Einstellungsaktionen** den Eintrag **Einstellungen in Entwurf importieren…** und
eine JSON-Exportdatei. Der Import prüft Schema (Schemaversion 1) und Wertebereiche,
ignoriert profil-lokale Zustände und lädt portable Einstellungen in den
Entwurf. Dazu gehören angepasste Werkzeugleisten, eigene Themes, Spaltenlayouts
pro Arbeitsansicht, Sortierungen und Tastenkürzel. Bei einem ungespeicherten
Entwurf zeigt MeowChan eine Zusammenfassung und fragt vor dem Ersetzen nach.
Absolute Pfade für ein anderes Betriebssystem werden ausgelassen und aufgelistet.
Die übrigen Einstellungen werden geladen. Dateien aus Theme-Paketen überträgst
du separat als Theme-Paket. **Speichern** übernimmt den Import. Mit **Entwurf
verwerfen** kehrst du zu den gespeicherten Werten zurück. Abbrechen oder
eine ungültige oder nicht unterstützte Datei lassen deinen Entwurf unverändert.

### Work-view overview and switch notice

**English:** Open **Settings → Work views** for a read-only comparison of
Barebones, Simple and Advanced. Filter by **Page** and **Find an element**; the
active column is marked. Cells distinguish **Direct**, **Under More**, **Collapsed
group**, **Hidden; via …** and **Always present**. Safety/required rows explain
why they cannot be hidden by a view. Column defaults distinguish **On**, **Off
(selectable)** and **Not offered**. These are policy defaults, not a live visibility
inventory: saved column choices, active filters and errors may override them.
The overview does not edit your view or draft and is not a custom-view editor.

After an applied view switch, a **Work view changed** toast summarizes changed
defaults and column defaults. **Undo** restores the previous view, not unrelated
settings or data; a newer switch invalidates the older notice's actions. The
notice requires information popups and an available session. Under **Settings →
Notifications**, **Work-view switch notice (seconds)** (`WorkViewSwitchNoticeSeconds`)
defaults to 8 seconds, allows 0 to 60, and 0 disables the toast including Undo/Details.
The duration stays in the draft until **Save**; **Discard draft** restores the saved
value, and resetting Notifications loads the default into the draft.

**Details** opens **Settings → Work views** through the normal protected Settings
route, without saving or discarding your existing settings draft. While the session
is restoring, closing or busy, the route cannot open. The overview shows only the
policy rows changed by that switch, across all pages; its active column follows the
currently applied view, not an unsaved view choice or a forced return to the old
view. Keyboard focus moves to **Find an element** (or the table if the field is
unavailable). Page/text filters narrow the changed rows further. **Reset filters**
removes the difference restriction too; entering Work views normally also clears
the previous difference, page and text filters for the full comparison. The one-time
notice for older profiles is separate from this switch toast.

| Setting | Default | Allowed |
| --- | --- | --- |
| Work-view switch notice (seconds) | 8 | 0 to 60 |

**Shrink the window when switching to Minimal** is on by default under Interface.
Turn it off and Save to keep the current size when switching to Barebones/Minimal.
Changing the unsaved view selection alone does not resize the window.

**Deutsch:** Öffne **Einstellungen → Arbeitsansichten** für den schreibgeschützten
Vergleich von Minimal, Einfach und Erweitert. Filtere nach **Seite** und **Element
suchen**; die aktive Spalte ist markiert. Zellen unterscheiden **Direkt**, **Unter
Mehr**, **Gruppe eingeklappt**, **Ausgeblendet; über …** und **Immer vorhanden**.
Sicherheits-/Pflichtzeilen erklären, warum die Ansicht sie nicht ausblenden darf.
Spaltenvorgaben unterscheiden **An**, **Aus (wählbar)** und **Nicht angeboten**.
Das sind Vorgaben, keine Liste der gerade sichtbaren Controls: Gespeicherte
Spaltenwahlen, aktive Filter und Fehler können davon abweichen. Du änderst hier
weder Ansicht noch Entwurf; eine eigene Ansicht kannst du damit nicht erstellen.

Nach einem angewandten Ansichtswechsel fasst **Arbeitsansicht gewechselt** geänderte
Vorgaben und Spaltenvorgaben zusammen. **Rückgängig** stellt die vorige Ansicht
wieder her, nicht andere Einstellungen oder Daten. Ein neuer Wechsel macht die
Aktionen des alten Hinweises ungültig. Der Hinweis braucht Informations-Popups und
eine verfügbare Sitzung. Unter **Einstellungen → Benachrichtigungen** findest du
**Hinweis beim Ansichtswechsel (Sekunden)** (`WorkViewSwitchNoticeSeconds`):
Standard 8 Sekunden und den Bereich 0 bis 60; 0 schaltet den Toast einschließlich
Rückgängig/Details aus. Die Dauer bleibt bis **Speichern** im Entwurf. Mit **Entwurf
verwerfen** holst du den gespeicherten Wert zurück; Zurücksetzen der
Benachrichtigungen lädt den Standard in den Entwurf.

**Details** öffnet **Einstellungen → Arbeitsansichten** über den normalen geschützten
Einstellungsweg, ohne deinen vorhandenen Einstellungsentwurf zu speichern oder zu
verwerfen. Während Wiederherstellung, Schließen oder einer laufenden geschützten
Aktion öffnet sich dieser Weg nicht. Die Übersicht zeigt nur die durch diesen
Wechsel geänderten Policy-Zeilen über alle Seiten. Die aktive Spalte folgt der
aktuell angewandten Ansicht, nicht einer ungespeicherten Ansichtswahl; sie schaltet
nicht zur alten Ansicht zurück. Der Tastaturfokus geht zu **Element suchen** (oder
zur Tabelle, falls das Feld nicht verfügbar ist). Seiten-/Textfilter schränken die
geänderten Zeilen weiter ein. **Filter zurücksetzen** entfernt auch die
Differenzeinschränkung. Öffnest du Arbeitsansichten normal, werden die vorherigen
Differenz-, Seiten- und Textfilter für den vollständigen Vergleich gelöscht. Der
Einmalhinweis für ältere Profile ist vom Wechsel-Toast unabhängig.

**Fenster beim Wechsel zu Minimal verkleinern** ist unter Oberfläche standardmäßig
an. Schalte es aus und speichere, wenn du beim Wechsel die Fenstergröße behalten
möchtest. Die ungespeicherte Ansichtsauswahl allein ändert die Fenstergröße nicht.

### Status page

**English:** **Status** combines **Statistics**, **Performance** and **Diagnostics** on one page.
The shared status line counts active transfers, waiting transfers and current
problems; while sampling is active it also shows download and disk-write rates.
Without fresh sampling it omits the rates, rather than presenting stale numbers.
The Diagnostics tab names the current problem count, groups similar entries
(including known classified failures such as HTTP 429 or 404 under localized
summaries while preserving individual details and text search), trims long
paths cleanly and confirms clipboard copies. The footer button and
the Status shortcut (Ctrl+Shift+S, and a digit that follows the footer: Ctrl+8 in Barebones and Advanced,
Ctrl+6 in Simple; Command instead of Ctrl on macOS) open the last-used segment; the header graph and tray
open Statistics. A source's Diagnostics action opens Status → Diagnostics with
that source selected. Recovery failure opens Diagnostics; Statistics becomes
available after session recovery, as does Performance. You can assign each segment a shortcut, and
previously saved segment shortcuts keep working. Booru is a separate main page,
not a Status segment. For the digits of Status, Plugins and Booru, and for how those digits follow
the footer, see [Page shortcuts and footer numbering](#page-shortcuts-and-footer-numbering);
for Booru visibility and the saved Plugins shortcut override, see
[Booru page and display switch](#booru-page-and-display-switch).

**Deutsch:** **Status** vereint **Statistik**, **Leistung** und **Diagnose** auf einer Seite.
Die gemeinsame Statuszeile zählt aktive und wartende Übertragungen und aktuelle
Probleme. Solange gemessen wird, zeigt sie auch Download- und Schreibrate; ohne
frische Messung lässt sie die Raten weg. Der Diagnose-Reiter nennt die Zahl der
aktuellen Probleme, fasst gleichartige Einträge einschließlich bekannter
klassifizierter Fehlerursachen (wie HTTP 429 oder 404) unter lokalisierten
Kurzformen zusammen (bei Erhalt von Einzeldetails und Textfilter), kürzt lange
Pfade sauber und bestätigt Kopiervorgänge. Der Fußleistenknopf und das Status-Kürzel (Strg+Umschalt+S sowie eine Ziffer, die der
Fußleiste folgt: in Minimal und Erweitert Strg+8, in Einfach Strg+6; ⌘ statt Strg auf macOS) öffnen den zuletzt
benutzten Bereich; Kopfleisten-Graph und Tray öffnen Statistik. Die Diagnose-Aktion
einer Quelle öffnet Status → Diagnose mit dieser Quelle als Filter. Nach einer
fehlgeschlagenen Wiederherstellung öffnet sich Diagnose; Statistik und Leistung sind nach der
Sitzungswiederherstellung verfügbar. Du kannst jedem Bereich ein Kürzel zuweisen;
früher gespeicherte Bereichskürzel funktionieren weiter. Booru ist eine eigene
Hauptseite, kein Status-Bereich. Die Ziffern von Status, Plugins und Booru und wie sie
der Fußleiste folgen, stehen in der Tabelle unter
[Seitentasten und Fußleistenzählung](#page-shortcuts-and-footer-numbering). Der
[Booru-Anzeigeschalter und der gespeicherte Plugins-Kürzelvorrang](#booru-page-and-display-switch)
sind davon getrennt; der Schalter pausiert keine Suchbeobachtungen.

#### System proxy / Systemproxy

Normal HTTP traffic, including source requests, downloads and update checks,
uses the system proxy settings. Booru requests that carry
account credentials (including account verification) connect directly, without
using the system proxy. If the HTTP client cannot establish a proxy tunnel,
**Status → Diagnostics** shows **Proxy tunnel failed**. Any HTTP status shown
for this error comes from the proxy.

Normale HTTP-Anfragen, etwa Quellenanfragen, Downloads und Updateprüfungen,
folgen den Systemproxy-Einstellungen. Booru-Anfragen mit
Kontozugangsdaten (einschließlich Kontoprüfungen) gehen direkt und nutzen den
Systemproxy nicht. Kann der HTTP-Client keinen Proxy-Tunnel aufbauen, zeigt
**Status → Diagnose** **Proxy-Tunnel fehlgeschlagen** an. Ein dabei
angezeigter HTTP-Status stammt vom Proxy.

<!-- RELEASE-GALLERY-1.2.0:START:help-status -->
<!--
<table>
  <tr><th>Status &amp; Performance (English)</th><th>Status &amp; Leistung (Deutsch)</th></tr>
  <tr>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/status-performance-en-dark.png"><img src="../Assets/screenshots/1.2.0/status-performance-en-light.png" alt="MeowChan 1.2.0 — Status and Performance page (English)"></picture></td>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/status-performance-de-dark.png"><img src="../Assets/screenshots/1.2.0/status-performance-de-light.png" alt="MeowChan 1.2.0 — Status- und Leistungsseite (Deutsch)"></picture></td>
  </tr>
</table>
-->
<!-- RELEASE-GALLERY-1.2.0:END -->

### Log files / Protokolldateien

**Open log folder** opens the folder with MeowChan's log files in your file manager. You find it under
**Status → Diagnostics**, in **About** and in the start-error window (together with **Open profile folder**
when the profile settings need recovery). The action is disabled when the session writes no log files.
Log files stay on your computer and are never sent anywhere.

| Platform | Log folder |
| --- | --- |
| Windows | `%LOCALAPPDATA%\MeowChan\Logs` |
| macOS | `~/Library/Logs/MeowChan` |
| Linux | `$XDG_STATE_HOME/MeowChan/logs` (fallback `~/.local/state/MeowChan/logs`) |

Each file (`meowchan-*.log`) holds up to **8 MiB**; MeowChan keeps up to **10** files and removes files older
than **14** days. Folder sessions (`folderSession`) write no log files.

**Protokollordner öffnen** öffnet den Ordner mit den Protokolldateien von MeowChan im Dateimanager. Die Aktion
steht unter **Status → Diagnose**, in **Über** und im Startfehlerfenster (dort zusammen mit **Profilordner öffnen**,
wenn die Profileinstellungen wiederhergestellt werden müssen). Schreibt die Sitzung keine Protokolldateien, ist sie
deaktiviert. Die Dateien bleiben auf Ihrem Rechner und werden nirgends hingeschickt.

Pfade: Windows `%LOCALAPPDATA%\MeowChan\Logs`, macOS `~/Library/Logs/MeowChan`, Linux
`$XDG_STATE_HOME/MeowChan/logs` (Ersatz `~/.local/state/MeowChan/logs`). Jede Datei (`meowchan-*.log`) umfasst bis
zu **8 MiB**; MeowChan behält bis zu **10** Dateien und löscht Dateien nach **14** Tagen. Ordner-Sitzungen
(`folderSession`) schreiben keine Protokolldateien.

### Statistics and disk traffic

Open **Status → Statistics** from the **Status** button (in **More** when the footer has no
room), the tray or the header graph, or from the Statistics segment on Status. The Status
shortcut (see [Page shortcuts and footer numbering](#page-shortcuts-and-footer-numbering)) opens Status
on its last-used segment; Ctrl+9 is unassigned by default. It shows measured Network I/O and Disk I/O,
history and rows per source. These are MeowChan's own application-payload and
media-I/O counters, not operating-system totals. **Network I/O** keeps
Down and Up as separate directions; **Disk I/O** keeps Read and Write
separate as well. Each category has its own scale, and retries or failed transfers
can contribute bytes without a saved file. The header uses the same directional
categories; **Auto** keeps both available in every work view where the layout fits.
These counters are separate from saved/selected media progress. The header uses a word/rate matrix: **Down** then **Up** for network traffic,
**Read** then **Write** for disk traffic;
the directions are never combined. Read is the solid, filled main disk series;
Write is the dashed second series, not a combined disk total. **Reset statistics**
is under More in Barebones and Simple and directly available in Advanced. It asks
for confirmation before clearing the counters, not media.

Rates use at most three digits with adaptive precision, for example **127 KiB/s**,
**1.27 MiB/s**, or **12.7 MiB/s** (decimal commas in languages that use them).
Units stay binary; values move to the next unit before the number needs four digits,
so a rate that would round to 1000 reads one unit higher (1000 B/s becomes **0.98 KiB/s**).
Below 1 KiB/s whole bytes are shown. This compact rate formatting also applies to the
statistics page and tray; it does not change file-size totals or the underlying
measurements.

**Use icons for header I/O labels** (German: **Symbole für I/O-Werte in der
Kopfleiste**) in **Settings → Session and window → Statistics** (German:
**Sitzung und Fenster → Statistik**) is optional and off by default. It replaces
the direction words with network/disk symbols and arrows in the corresponding
graph colours; Read keeps the solid line and Write the dashed one. Hovering a direction shows
its full name, current rate, and whether its series is solid or dashed. Clicking
still opens Status → Statistics; the button keeps its full screen-reader description.
This option also works when the graphs are hidden. Turning it off restores the words.

In the same Statistics section, **Header graph** offers **Automatic**, **Network
only**, **Disk only**, **Network and disk, stacked**, **Network and disk, side by
side**, **Text only, no graph**, and **Off, hide the display**. Save applies the
choice. Automatic adapts to width, not the work view. Network only or Disk only shows just that category's
rates and graph; stacked keeps both categories in rows. Side by side uses two
blocks when there is room and falls back to rows when narrower. Narrow windows
omit graphs but keep the selected rates. Text only keeps both categories' rates
without graphs; it does not turn off statistics collection. Off hides the header
display and withdraws only its own sampling claim, not downloads or other
statistics sampling.

**Deutsch (Kopfleiste):** Unter **Einstellungen → Sitzung und Fenster → Statistik**
bietet **Graph in der Kopfleiste** die Auswahl **Automatisch**, **Nur Netz**,
**Nur Datenträger**, **Netz und Datenträger, übereinander**, **Netz und Datenträger,
nebeneinander**, **Nur Text, kein Graph** und **Aus, Anzeige ausblenden**. Erst
**Speichern** übernimmt die Wahl.
Automatisch richtet sich nach der Fensterbreite, nicht nach der Arbeitsansicht.
Nur Netz bzw. Nur Datenträger zeigt nur die Werte und den Graphen dieser Kategorie.
Nebeneinander fällt bei weniger Platz auf Zeilen zurück; schmale Fenster lassen
die Graphen weg und behalten die gewählten Werte. Nur Text zeigt beide Kategorien
weiter an und schaltet die Statistikmessung nicht aus. Aus blendet die
Kopfleistenanzeige aus und nimmt nur deren eigenen Messanspruch zurück; Downloads
und andere Statistikmessungen bleiben davon unberührt.
Die Richtungen heißen **Download / Upload** und **Lesen / Schreiben**; Download
und Lesen sind durchgezogen mit Fläche, Upload und Schreiben gestrichelt.
**Symbole für I/O-Werte in der Kopfleiste** ist standardmäßig aus und ersetzt nur
die Wörter durch Richtungssymbole; Tooltip und Screenreader behalten die vollen
Beschreibungen. Die Raten nutzen höchstens drei Ziffern mit angepasster Genauigkeit
(zum Beispiel 127 KiB/s, 1,27 MiB/s und 12,7 MiB/s), keine neuen Dateigrößen oder
Messgrößen. Gemessen werden MeowChans Anwendungsnutzlast und eigene Medien-I/O,
nicht der gesamte Betriebssystemverkehr. Ein Klick öffnet **Status → Statistik**.

Settings → **Session and window → Statistics** controls the sampling and persistence:

| Setting | Default | Allowed |
| --- | --- | --- |
| Statistics update interval (milliseconds) | 1000 | 500 to 10000 |
| Graph length (readings) | 120 | 30 to 3600 |
| Update interval in the tray (milliseconds) | 5000 | 2000 to 60000 |
| Days of statistics kept | 30 | 1 to 365 |
| Statistics saving interval (minutes) | 5 | 1 to 60 |
| Most sources in the statistics | 64 | 8 to 256 |

At the defaults, 120 readings at one second cover two minutes. While the window
is hidden in the tray or minimized, MeowChan keeps recording the graph history
at the statistics update interval and only pauses drawing it; restoring the
window shows the collected history at once. The tray interval serves the tray
tooltip alone: counters are read at that pace only when the tooltip option is
on and downloads are active. The tray's statistics tooltip and its
two menu lines can each be disabled. Like the header, the tray reports MeowChan's
own I/O counters rather than operating-system totals. The menu lines open Statistics.

**Keep statistics on this computer** is on by default. It saves daily totals in
`io-stats.json` in the profile, at the configured interval when changed and at
exit. With it off, totals last for the session and an existing file remains
untouched. Retention includes today; older days are pruned on load and at midnight.
Further sources beyond the row limit are grouped as **Other sources**.
**Header graph → Auto** keeps both **Network I/O** and **Disk I/O** available in every work view where the layout fits. Down and Up remain
separate network directions; Read and Write remain separate disk directions. An
explicit layout can select Network, Disk or text without summing the categories or
claiming system-wide traffic. The visible header keeps **Down / Up** and **Read / Write** in solid-series / dashed-series order, with no Network or Disk headings, even when the graph layout
changes. The Statistics page keeps its directional histories regardless of this
setting.
Right-click the header display (or use the Menu key / Shift+F10, or Control+Command+K on macOS) to choose Auto,
Network, Disk, stacked, side-by-side, text only or **Off**, or open its settings or
Statistics. The display choice is saved. Off hides the display and stops its
own sampling claim, not downloads or other statistics sampling. The shared
network and disk history keeps recording on every page, minimized and in the
tray. Restore the display in
Settings or with the Statistics page’s header-display checkbox; the tray’s
Statistics entry can open that page even with the header display hidden.
These controls do not alter provider limits, download rules or the saved-media
progress count.

### Performance diagnostics

**English:** **Status → Performance** records live main-process CPU, memory
(RSS and managed heap), disk I/O per minute, background verification progress,
plugin worker memory, active downloads and process threads from session start.
The history and TSV minutes continue on other pages, minimized and in the tray.
The charts use elapsed time and show gaps when sampling is interrupted, for
example during standby. Older readings can be thinned to keep the graph window
within the memory limit.

Alongside MeowChan's own app-side disk-read accounting (covering storage,
manifests, media library, thumbnails, archive exports, native transfers and
plugins), **Disk I/O per minute** reads the operating system's process-wide
read counter — Linux `/proc/self/io` (`read_bytes`, fallback `rchar`), Windows
`GetProcessIoCounters` (`ReadTransferCount`) and macOS `proc_pid_rusage`
(`ri_diskio_bytesread`). The tab displays **App reads / min**, **Total disk
read (process)** and **Unattributed** (`max(0, process − app)`) over the same
rolling window in binary units (`KiB`/`MiB`/`GiB`). Cached reads may not appear
in Linux `read_bytes` or macOS disk counters, while Windows and the Linux
`rchar` fallback can include non-disk I/O; separate plugin worker processes are
not folded into the main-process total.

After two consecutive completed minute windows at or above **Unattributed read
warning threshold (MiB/min)**, the tab shows a calm diagnostic note in its
diagnostics area (no toast and no change to playback or throttling). Under
**Settings → Session and window → Statistics**, configure:

| Setting | Default | Allowed |
| --- | --- | --- |
| Performance sample interval (ms) | 2000 | 500 to 60000 |
| Record in background | On | On or off |
| Background sampling interval (s) | 10 | 2 to 60 |
| Performance graph history (samples) | 180 | 30 to 3600 |
| Performance TSV export history (minutes) | 180 | 10 to 1440 |
| Unattributed read warning threshold (MiB/min) | 64 | 1 to 16384 |

**Export TSV** and the opt-in `MEOWCHAN_PERF_MINUTES_FILE` minute log include
read sources, Linux logical read bytes and the latest UI phase. The minute log
has 78 columns. Existing 63- and 66-column log files remain byte-identical and
automatically continue in a `.schema-78` sibling file. Turning off background
recording pauses sampling when you leave Performance. If Performance stays
selected, sampling continues when the window is minimized or in the tray.
Partial rows (`final`) are kept separately from full minutes. **Clear history**
starts both histories again. See
the [per-minute performance format](development/performance-minutes.md).

**Deutsch:** **Status → Leistung** zeichnet Live-Messwerte zu Hauptprozess-CPU,
Speicher (RSS und Managed Heap), Datenträger-I/O pro Minute, Nachprüfung im
Hintergrund, Plugin-Workern, aktiven Downloads und Prozess-Threads ab
Sitzungsstart auf. Verlauf und TSV-Minuten füllen sich auf anderen Seiten,
minimiert und im Tray weiter. Auch die Netzwerk- und Datenträgerkurven in der
Titelleiste und unter **Statistik** sammeln dort weiter Messwerte. Die
Leistungsdiagramme folgen der tatsächlich verstrichenen Zeit. Unterbrechungen
wie Standby erscheinen als Lücken. Bei knappem Speicher werden ältere
Messpunkte ausgedünnt, damit das Zeitfenster erhalten bleibt.

Unter **Einstellungen → Sitzung und Fenster → Statistik** ist **Im Hintergrund
aufzeichnen** standardmäßig an. Der **Messabstand im Hintergrund** beträgt
standardmäßig 10 Sekunden und lässt sich auf 2 bis 60 Sekunden einstellen.

Neben MeowChans eigener App-Lesezählung (Speicher, Manifeste, Medienbibliothek,
Vorschauen, Archivexporte, native Transfers und Plugins) liest **Datenträger-I/O
pro Minute** den prozessweiten Lesezähler des Betriebssystems – unter Linux
`/proc/self/io` (`read_bytes`, ersatzweise `rchar`), unter Windows
`GetProcessIoCounters` (`ReadTransferCount`) und unter macOS `proc_pid_rusage`
(`ri_diskio_bytesread`). Der Reiter zeigt **Lesen (App) / Min.**, **Disk-Read
gesamt (Prozess)** und **Davon nicht zugeordnet** (`max(0, Prozess − App)`) im
selben rollierenden Fenster in binären Einheiten (`KiB`/`MiB`/`GiB`).
Cache-Treffer können bei Linux-`read_bytes` und macOS fehlen, während Windows
und der Linux-`rchar`-Fallback auch I/O ohne Datenträgerzugriff enthalten
können; separat laufende Plugin-Worker werden nicht eingerechnet.

Liegt der nicht zugeordnete Anteil zwei abgeschlossene Minutenfenster in Folge
mindestens bei der **Hinweisschwelle für nicht zugeordnete Lesezugriffe
(MiB/min)** (unter **Einstellungen → Sitzung und Fenster → Statistik**, Standard
**64 MiB/min**, Bereich **1–16 384 MiB/min**), zeigt der Reiter im
Diagnosebereich einen ruhigen Hinweis – ohne Popup und ohne Änderung an
Wiedergabe oder Drosselung. **TSV exportieren** und das optionale
Minutenprotokoll `MEOWCHAN_PERF_MINUTES_FILE` enthalten Lesequellen, logische
Lese-Bytes unter Linux und die letzte UI-Phase. Das Minutenprotokoll hat 78
Spalten. Vorhandene Dateien mit 63 oder 66 Spalten laufen automatisch in einer
`.schema-78`-Nachbardatei weiter. Bei ausgeschalteter Hintergrundaufzeichnung
pausiert die Messung beim Verlassen von **Leistung**. Bleibt **Leistung**
ausgewählt, läuft sie minimiert und im Tray weiter. Teilzeilen (`final`) bleiben
getrennt von vollen Minuten erhalten. **Verlauf löschen** setzt beide Verläufe zurück.

### Animations

The **Animations** setting decides whether short fades, hover transitions, chip and
overlay changes and the motion of notifications are played. **Follow system** uses
your operating system's reduced-motion setting, **On** always plays them, **Off**
shows everything immediately. Progress bars and loading indicators keep running in
every case. The environment variables `MEOWCHAN_MOTION=off` or `on` and
`MEOWCHAN_REDUCED_MOTION=1` or `0` take precedence over the setting.

### Accessibility

For screen readers, page titles are level-1 headings and section titles level-2
headings, so you can jump from heading to heading.

A hidden spoiler is announced only as **Spoiler, hidden**; its real text is read
only after you reveal it. Tiles on the Media page carry named values rather than
only a symbol: the media kind (**GIF**, **Video**, **File**), **Not saved**,
**No post** or **No media tags yet**; a rating is announced as “term: value”.
Dialog error strips expose live announcements to accessibility clients.

Keyboard focus is drawn as two rings, a colored one outside and one in the
background color inside, to help keep it distinguishable in both themes.
Selected chips, tiles and the chosen category in Settings are also recognizable
by shape, not only by color: chips get an outline, tiles a drawn check mark, the
category a bar.

These semantics do not establish screen-reader compatibility on every platform;
Windows, macOS and Linux accessibility acceptance remain separate checks.

## Installation channel

About, **Copy version** and the platform summary in Diagnostics show the version,
installation channel, build origin and short commit, for example
`1.2.0 · appimage · official · 3e826a6`.

| Channel ID | Installation |
|---|---|
| `windows-portable-zip` | Official portable Windows ZIP |
| `winget` | Installation in the WinGet packages directory |
| `macos-app` | Official macOS application bundle |
| `homebrew` | Homebrew formula |
| `appimage` | Official Linux AppImage |
| `linux-tarball-bundled-vlc` | Official Linux archive with bundled VLC |
| `linux-tarball-system-vlc` | Official Linux archive using system VLC |
| `aur` | Repackaged AUR binary |
| `distro` | Distribution-managed package |
| `flatpak` | Flatpak installation |
| `source` | Local build or publish |
| `ci-fork` | GitHub Actions build from another repository |
| `ci-acceptance` | Acceptance archive or test run |
| `notify` | Official package downgraded by an installation layout or write-access check |
| `none` | Update checks disabled with `MEOWCHAN_DISABLE_UPDATE_CHECK=1` |

Binary repackagers can put a UTF-8 file named `meowchan-distribution.json` next
to the apphost. Use exactly these two fields, with schema version 1 and a channel
ID from the table. The file can be at most 4 KiB. The IDs `notify` and `none`
are assigned at runtime.

```json
{"SchemaVersion":1,"Channel":"aur"}
```

Source packagers can set `-p:MeowChanDistributionChannel=distro` or
`-p:MeowChanDistributionChannel=homebrew`. The marker takes precedence over
this property, followed by runtime detection. Internal acceptance archives use
`-p:MeowChanAcceptancePublish=true`. GitHub Actions stamps the origin
(`official` or `fork-ci`), repository and run ID. Builds outside GitHub Actions
use `local`.

Official channels require an official build stamp. The marker is used for
routing. In 1.2.0 the app opens update links in your browser, and you install
updates yourself.

## Linux packages and startup

For either `linux-x64` or `linux-arm64`, choose a package from the [1.2.0 release](https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.0):

The archive suffixes below apply to either CPU.

- `MeowChan-1.2.0-<RID>-bundled-vlc.tar.gz` suffix: VLC and .NET included; extract everything and run `./MeowChan`.
- `MeowChan-1.2.0-<RID>-system-vlc.tar.gz` suffix: .NET included; install **LibVLC 3, at least 3.0.20**, with Matroska/WebM, VP8/VP9, Vorbis/Opus and audio/video output plugins through your distribution first.
- `.AppImage`: VLC and .NET included. On x64, run `chmod +x MeowChan-1.2.0-linux-x64.AppImage`, then `./MeowChan-1.2.0-linux-x64.AppImage`. If FUSE is unavailable, use `./MeowChan-1.2.0-linux-x64.AppImage --appimage-extract-and-run`. On ARM64, use `MeowChan-1.2.0-linux-arm64.AppImage` instead.

Bundled archives and AppImages avoid a separate VLC installation. Linux still needs a compatible glibc desktop with X11/XWayland and native graphics/font dependencies. Before any session starts, the application checks the selected VLC backend. Missing, unsupported or unusable system VLC opens a dismissible installation hint; closing it exits with code **2**. Install a supported VLC 3 runtime and plugins, then start again. On Debian-derived distributions, relevant package families include `libvlc5`, `libvlccore9`, `vlc-plugin-base` and `vlc-plugin-video-output`; distribution versions must meet the minimum. Development-package symlinks are not required.

A damaged bundled runtime or invalid package metadata shows a package repair hint instead: re-extract the complete archive or obtain a fresh AppImage. Bundled packages never silently switch to system VLC. Corrupt, unreadable or unsupported media files remain individual preview/playback errors and leave their originals intact.

Desktop packages contain the application, runtime, icon and legal notices. This guide, screenshots, release notes and developer documentation stay on GitHub; they are not extra files to look for inside the download.

### Linux window effects and compositor recipes

**English:** Window material defaults to **Off** on Linux (opt-in). When enabled, effects only tint or soften the application shell (title bar, sidebars, dialogs, settings, about): the media viewer and LibVLC video surface always remain **opaque** (under X11/XWayland, a transparent top-level window uses a 32-bit ARGB visual while the embedded LibVLC child window stays 24-bit opaque). Window material turns off automatically in fullscreen, high-contrast mode, and when the battery/RDP setting disables effects, falling back to an opaque theme surface with no extra cost when off and no impact on gallery scrolling. Where `org.freedesktop.portal.Settings` (`org.freedesktop.appearance` `accent-color`) is available, MeowChan reads the portal accent color with a silent fallback when no portal is present.

MeowChan sets its X11/XWayland `WM_CLASS` to **`MeowChan`**. **Blur** is offered only when **KWin** is detected, and **Transparent** without blur is never chosen automatically:

- **KDE / KWin:** Select **Blur** in MeowChan. KWin blurs behind the shell automatically via `_KDE_NET_WM_BLUR_BEHIND_REGION` (X11 and XWayland).
- **Hyprland:** Select **Transparent** with a tint, ensure `decoration:blur:enabled = true`, and match `WM_CLASS` `MeowChan` in `~/.config/hypr/hyprland.conf`:

```ini
windowrule = opacity 0.90 0.85, match:class ^(MeowChan)$
# Older Hyprland releases:
# windowrulev2 = opacity 0.90 0.85, class:^(MeowChan)$
```

- **SwayFX:** Select **Transparent** and configure blur in `~/.config/sway/config` (standard Sway without SwayFX has no blur):

```ini
blur enable
blur_xray disable
blur_passes 2
blur_radius 5
for_window [class="^MeowChan$"] opacity 0.92
```

- **niri (≥ 26.04):** Select **Transparent** and add a rule in `~/.config/niri/config.kdl`:

```kdl
window-rule {
    match app-id="^MeowChan$"
    background-effect {
        blur true
    }
}
```

- **Wayfire:** Select **Transparent** and enable the `blur` plugin (for example `kawase`) in `~/.config/wayfire.ini`.
- **picom (X11):** Select **Transparent** and enable Kawase blur in `~/.config/picom/picom.conf`:

```ini
blur-method = "dual_kawase";
blur-strength = 5;
blur-background = true;
# Optional exclusion if you want an opaque shell despite global blur:
# blur-background-exclude = [ "class_g = 'MeowChan'" ];
```

- **GNOME (Mutter) — warning (no blur):** Under X11/XWayland, GNOME/Mutter provides no background blur (native `ext-background-effect` is Wayland-only in GNOME 51+, otherwise only extensions such as Blur my Shell). Selecting **Transparent** shows unblurred desktop content behind the window and reduces readability; keep window material **Off**.

**Deutsch:** Fenstermaterial steht unter Linux standardmäßig auf **Aus** (Opt-in). Wenn aktiviert, betreffen Effekte nur die App-Oberfläche (Titelleiste, Seitenleisten, Dialoge, Einstellungen, Über): Medienbetrachter und LibVLC-Videofläche bleiben immer **opak** (unter X11/XWayland nutzt ein transparentes Top-Level-Fenster ein 32-Bit-ARGB-Visual, während das eingebettete LibVLC-Kindfenster 24-Bit-opak bleibt). Im Vollbild, im Hochkontrastmodus sowie bei aktivem „Effekte im Akkubetrieb/RDP aus“ wird das Material automatisch deaktiviert und fällt auf eine opake Theme-Fläche zurück — ohne Kosten im Zustand „Aus“ und ohne Auswirkung auf das Galerie-Scrolling. Steht das XDG-Desktop-Portal (`org.freedesktop.appearance` `accent-color`) bereit, liest MeowChan die Akzentfarbe aus dem Portal; ohne Portal greift ein stiller Rückfall.

MeowChan setzt unter X11/XWayland die `WM_CLASS` **`MeowChan`**. **Blur** wird unter Linux nur angeboten, wenn **KWin** erkannt wird; **Transparent** ohne Blur wird nie automatisch gewählt:

- **KDE / KWin:** Wähle in MeowChan **Blur**. KWin zeichnet den Hintergrund automatisch über `_KDE_NET_WM_BLUR_BEHIND_REGION` weich (X11 und XWayland).
- **Hyprland:** Wähle **Transparent** mit Tint, aktiviere `decoration:blur:enabled = true` und passe eine Regel für `WM_CLASS` `MeowChan` in `~/.config/hypr/hyprland.conf` an:

```ini
windowrule = opacity 0.90 0.85, match:class ^(MeowChan)$
# Ältere Hyprland-Versionen:
# windowrulev2 = opacity 0.90 0.85, class:^(MeowChan)$
```

- **SwayFX:** Wähle **Transparent** und konfiguriere Blur in `~/.config/sway/config` (normales Sway ohne SwayFX hat keinen Blur):

```ini
blur enable
blur_xray disable
blur_passes 2
blur_radius 5
for_window [class="^MeowChan$"] opacity 0.92
```

- **niri (≥ 26.04):** Wähle **Transparent** und ergänze eine Regel in `~/.config/niri/config.kdl`:

```kdl
window-rule {
    match app-id="^MeowChan$"
    background-effect {
        blur true
    }
}
```

- **Wayfire:** Wähle **Transparent** und aktiviere das `blur`-Plugin (z. B. `kawase`) in `~/.config/wayfire.ini`.
- **picom (X11):** Wähle **Transparent** und aktiviere Kawase-Blur in `~/.config/picom/picom.conf`:

```ini
blur-method = "dual_kawase";
blur-strength = 5;
blur-background = true;
# Optionale Ausnahme, falls das Fenster trotz globalem Blur opak bleiben soll:
# blur-background-exclude = [ "class_g = 'MeowChan'" ];
```

- **GNOME (Mutter) — Warnung (kein Blur):** Unter X11/XWayland bietet GNOME/Mutter keine Hintergrundunschärfe (`ext-background-effect` kommt erst mit GNOME 51 unter Wayland; sonst nur Erweiterungen wie Blur my Shell). Mit **Transparent** scheint der Desktop unweichgezeichnet durch und die Lesbarkeit leidet; belasse das Fenstermaterial auf **Aus**.

## Images, search and navigation

The [interface screenshots](screenshots/README.md) show the 0.9.0 workspace,
including Barebones and Advanced, the reader and gallery. Capture checkpoints,
provenance and limits are recorded with the images. For the curated 1.2.0
gallery (1600×1000, light/dark, English and German), see the
[1.2.0 screenshot inventory](../Assets/screenshots/1.2.0/README.md).

<!-- RELEASE-GALLERY-1.2.0:START:help-workspace -->
<!--
<table>
  <tr><th>Downloads with Details (English)</th><th>Downloads mit Details (Deutsch)</th></tr>
  <tr>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/downloads-details-en-dark.png"><img src="../Assets/screenshots/1.2.0/downloads-details-en-light.png" alt="MeowChan 1.2.0 — Downloads with Details inspector (English)"></picture></td>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/downloads-details-de-dark.png"><img src="../Assets/screenshots/1.2.0/downloads-details-de-light.png" alt="MeowChan 1.2.0 — Downloads mit Details-Leiste (Deutsch)"></picture></td>
  </tr>
  <tr><th>Thread Reader (English)</th><th>Thread-Leser (Deutsch)</th></tr>
  <tr>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/reader-en-dark.png"><img src="../Assets/screenshots/1.2.0/reader-en-light.png" alt="MeowChan 1.2.0 — Thread Reader (English)"></picture></td>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/reader-de-dark.png"><img src="../Assets/screenshots/1.2.0/reader-de-light.png" alt="MeowChan 1.2.0 — Thread-Leser (Deutsch)"></picture></td>
  </tr>
  <tr><th>Media &amp; Gallery (English)</th><th>Medien-Galerie (Deutsch)</th></tr>
  <tr>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/media-gallery-en-dark.png"><img src="../Assets/screenshots/1.2.0/media-gallery-en-light.png" alt="MeowChan 1.2.0 — Media and Gallery viewer (English)"></picture></td>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/media-gallery-de-dark.png"><img src="../Assets/screenshots/1.2.0/media-gallery-de-light.png" alt="MeowChan 1.2.0 — Medien-Galerie (Deutsch)"></picture></td>
  </tr>
</table>
-->
<!-- RELEASE-GALLERY-1.2.0:END -->

Choose **Read posts** to open the large thread reader across the work area, with
readable posts and embedded media. Up/Down moves exactly one post. Left/Right
moves through the frozen current thread list/search in its sort order, across
pages, without wrapping. A single thread opened without that scope has no global
thread sequence. The Posts tab scrolls continuously from the opening post to the
final reply. Input fields keep their native arrow-key behavior.

The large reader starts with the thread list hidden. Use **Thread list** in the reader
toolbar or page menu, or assign a shortcut to **Thread list** in Settings. The large
reader remembers its own choice. The Archive defaults to showing its list, and both
views share its dock position and width. In the large reader, **F6** visits the list
only while it is shown. **F6** and **Shift+F6** move focus forward and backward
between the visible areas of the current page; hidden areas are skipped.
Previous and next thread work with the list hidden.

In Archive and the large reader, **View → Arrange** can place the thread list as a
strip at the top or bottom: one row of cards with search, filters and sorting at its
start and the pager at its end. Drag the splitter to set 120–240 DIP. The wheel
scrolls sideways, and **←/→** step through the threads like **↑/↓** in the list.
The strip is offered for the card list; the table keeps its side.

**Deutsch:** Im großen Reader ist die **Threadliste** anfangs ausgeblendet. Über
den Schalter in der Werkzeugleiste, das Seitenmenü oder ein in den Einstellungen
zugewiesenes Kürzel lässt sie sich ein- und ausblenden. Der große Reader merkt sich
die Wahl getrennt vom Archiv. Dort ist die Liste standardmäßig sichtbar. Kante und
Breite gelten für beide Ansichten. **F6** wechselt im großen Reader nur zur Liste,
wenn sie sichtbar ist. **F6** und **Umschalt+F6** wechseln vorwärts und rückwärts
zwischen den sichtbaren Bereichen der aktuellen Seite; ausgeblendete Bereiche
werden übersprungen. Vorheriger und nächster Thread funktionieren auch ohne Liste.

Im Archiv und im großen Reader kannst du die Threadliste unter **Ansicht →
Anordnen** auch als Streifen oben oder unten platzieren: eine Reihe Karten mit
Suche, Filtern und Sortierung am Anfang und dem Pager am Ende. Ziehe am Teiler,
um 120–240 DIP einzustellen. Das Rad scrollt seitwärts, **←/→** wechseln die
Threads wie **↑/↓** in der Liste. Den Streifen gibt es für die Kartenliste; die
Tabelle bleibt an der Seite.

The lower-right navigation cross is an **auto-hiding overlay**. It reserves no
side lane, does not shorten the viewport and adds no extra scrollable tail after
the final post. It fades out while the pointer is idle, and reappears on pointer
movement over the reader or briefly after a navigation shortcut. It stays visible
while the pointer is over or near it, or it has keyboard focus. The scrollbar
remains usable with the navigation overlay visible.

In selected post content, **Enter** (the command **Open medium of the post**) does what a
click on the medium does under Settings → **Reading & media → Clicking a medium**:
show it in the media sidebar (the default; a second Enter on an image the sidebar
already shows opens the gallery), open it in the post (a video plays there, an image
expands) or open the gallery. **Space** plays or pauses the video that already has a player
and otherwise does the same as Enter. A double-click on a medium, or the sidebar's Open
button, always opens the gallery. The medium is chosen in this order: a video that is
playing, the sidebar's medium, the medium with focus, the first available one. Text
selections, editors, buttons, links and dialogs keep their native keys. Explicit Reader or
application shortcut bindings take precedence. The configurable **Open in gallery**
command remains separate.

Newly captured posts leave the open reader unchanged. A **Show new posts** notice
lets you load them and jump to the first newly appended post. **View → Show new
posts automatically** (Ctrl+Shift+L / Command+Shift+L) is
an explicit choice for a currently watched thread with post capture enabled; it
follows newly saved posts to the end without starting any network work. It waits
while a gallery or export dialog is open. Changing threads or removing the watch
turns following off. Repeated source polls without new posts show no notice.
The reader status line shows when
automatic display is active. **Thread**, beside **View**, groups post capture,
Check now, retry missing media, media rules, details, folder/source opening, link
copying and removing the watch. Unavailable entries are dimmed with a reason.

Settings → **Reading & media → Post width** selects **Fit to content** (the
default), **Centered column** or **Full width**. Fit makes each card only as wide
as its text and pictures need, up to the reading width; Centered column uses the
reading-width column, and Full width uses the available reader width. Saving the
choice applies it to the open reader.

The reader reserves space for previews so loading images do not keep shifting posts. Refreshing the same thread
retains the current reading position. If a preview cannot finish loading, it reports “The preview could not be loaded.”
instead of remaining at Loading.

Use **View** in the reader toolbar to switch on **Hide media** or **Only posts with media** for this session. The
switches apply to every thread in the reader. A deliberate jump to a hidden post (for example through a quote, find,
bookmark or reading position) shows it temporarily; **Hide again** hides it once more. **Show as conversation** places
replies beneath the most recent eligible earlier quoted post, with indentation; the opening post stays first and the separate reply
counter is omitted in this mode. A reply is nested only when its earlier non-opening-post quotes belong to one
ancestor chain; quotes across unrelated branches stay at the root level. Quotes of the opening post or later posts
do not choose a parent. The conversation switch is session-only. **Maximum conversation indentation depth** in
Settings controls indentation, not which posts are kept: deeper replies stay visible at the last indentation level.
This only reorders locally captured posts for display; it is not a provider conversation function and sends no requests.

The app header and window controls remain available above the Reader
and gallery.
The gallery uses the window's remaining work area. Left/Right or its navigation buttons
move between media. Use Fit, 1:1, +/− or wheel/touchpad gestures to zoom.
Fractional touchpad deltas produce finer zoom changes. Zooming out stops at Fit;
the image is then centered and pan resets. Drag a zoomed image or video to pan;
wheel zoom and double-click window fullscreen work on
videos too. **Shift+R** or **Rotate 90°** under More (also in the player menu)
rotates the shown image or video clockwise. Rotation changes only the view, never
the file, and resets for each new medium. See [Back and Close](#back-and-close)
for how Escape closes the gallery.
Photos with a stored rotation (EXIF orientation, such as phone photos) are shown
upright in the gallery, previews and tiles automatically; the file itself is never
changed (German: Fotos mit gespeicherter Drehung werden in Galerie, Vorschauen und
Kacheln automatisch aufrecht angezeigt; die Datei selbst wird nie verändert).
The play button on video previews scales with the picture and is always centred on
it. In the archive list the file line above the thumbnail is a single line; the
tooltip shows the full name.
The gallery keeps decoded images in memory and prepares the next three and previous two images in the background, so
moving either direction can show them immediately. The cache is 256 MiB by default; set it to 0 to keep nothing.
**Gallery image cache**, **Gallery images decoded ahead** and **Gallery images decoded behind** are under Settings →
**Storage and limits**; their allowed ranges are 0–4096 MiB, 0–20 and 0–20.
**Image tile disk cache** (default 128 MiB, 0–2048 MiB) is the disk space for image tiles already decoded for previews,
so a view opened again does not decode the images once more; 0 turns it off. **Unused image memory released after**
(default 30 seconds, 0–600) is how long decoded images of the gallery, the tiles and the booru preview stay in memory
once nothing uses them; 0 releases them at once. Images on screen and images still in use are always kept. Both are
under Settings → **Storage and limits** as well.
The optional filmstrip shows neighbouring media. Click a thumbnail to jump to
it or press **Shift+L** to show or hide the strip. It sits above the video bar
and tools by default. If docked at the top, it sits below **Back to …**, the
favorite heart and any rating stars. With auto-hidden controls it appears with
them, or when the pointer touches the top edge if docked there. Very short windows
leave it out. Its height and thumbnail preload are under **Gallery & playback**.
Use the gallery's optional **media focus** view to fold away tools and details
and give the current medium more room. Navigation remains available; restore the
controls when you want to use the gallery tools or read the saved-post context.
This changes the gallery layout independently of F11 window fullscreen. Close the
gallery with Esc or **Back to {target}** (German: **Zurück zu {Ziel}**) at the
far left of the header, before the title. The favorite heart and rating stars sit
beside it when space permits. The button names the return destination. While the tools are shown, the toolbar
keeps Previous, position, Next, Fit, 1:1, the post panel and the tools switch available.
**Shift+H** (or the tools switch) hides the tools: Previous, position, Next, **More** and the way back
to the tools stay on the bar, but Fit, 1:1, the post panel and the toolbar's favorite
button leave it. The corner heart and stars beside **Back to …** remain available,
as do **Ctrl/⌘+0**, **Z**, **Shift+P**, **F**, and double-click for fullscreen. Rating, media tags and slideshow controls move from
**⋯ (More gallery actions)** to the toolbar in Simple; Advanced also brings
shortcut help onto the bar. The slideshow's seconds per image and its playback
mode stay under More in every view; the slideshow button stays on the bar. Zoom
steps, original export, frame saving, video rules, overlays and
fullscreen stay under More in every view. Their shortcuts still work directly. In a narrow window the
toolbar uses icons and the post panel floats over the image.

**New in 1.1.0:** Settings → Reading & media → **Gallery &
playback** offers **Manual**, **Repeat current video**, and **Slideshow**. The same
mode is available in the gallery. Repeat applies to each video you select until
changed; its choice and media focus are remembered for the profile. Slideshow
must be started explicitly, even after reopening the gallery or restarting the
app. Images remain for the chosen duration (1–300 seconds, initially 5). Under
**Videos in the slideshow**, choose one pass, a minimum duration (initially 10
seconds, 1–600) or a repeat count (initially 2, 1–50). The pass that crosses the
minimum duration finishes before advancing; with reduced motion videos play once.
You can always move on manually. The last item finishes and stops. Explicit Pause
stops progression until you resume. Seeking, dialogs and temporary loss of active
interaction hold automatic advancement while the interaction is unsafe; they do
not pause the native video. Reading a hover-opened post stops slideshow progression
until you explicitly start it again. Decode or integrity failures stop progress
rather than silently skipping files. Video autoplay also applies to the first or
manually selected video with saved Slideshow mode, without starting automatic next.
Seeking and volume changes preserve whether the video was playing or paused.

In the gallery, **View → Playback** contains the slideshow settings. The arrow
beside the slideshow button opens the same flyout on **Playback**. Choose
**All settings…** for seconds per image, minimum video duration and repeat
count. **Order** offers **In order**,
**Reverse** and **Shuffle**. Shuffle starts with the current item and plays
each loaded item once. Enable **Picture only**, then start the slideshow to
hide the panels, controls and pointer. Press **Esc** or click the picture to
pause and bring the controls back.

In der Galerie stehen die Diashow-Einstellungen unter **Ansicht →
Wiedergabe**. Der Pfeil am Diashow-Knopf öffnet dasselbe Flyout bei
**Wiedergabe**. Sekunden pro Bild, Mindestdauer und Durchläufe erreichst du
über **Alle Einstellungen…**. **Reihenfolge** bietet **Der Reihe nach**,
**Rückwärts** und **Zufällig**. Die zufällige Wiedergabe
beginnt beim aktuellen Medium und spielt jedes geladene Medium einmal. Aktiviere
**Nur Bild** und starte die Diashow, um Seitenleisten, Bedienelemente und
Mauszeiger auszublenden. **Esc** oder ein Klick aufs Bild pausiert die Diashow
und bringt die Bedienelemente zurück.

**Auto-hide controls overlay** is independent of media focus. In View, the
gallery hides its overlay controls after the idle delay. Moving the pointer
over the picture, pressing Tab or using the bottom edge shows them again.
While you tag or keep the side panel open, the controls stay visible. A menu,
keyboard focus on a control, or an active drag also holds them open.
**Hide controls after** sets the delay for the gallery and Reader navigation.
The default is 2000 ms, with a range of 500–30000 ms. Turn off the overlay
option to keep the controls docked.

The toolbar places the mode switch on the left and the pager in the middle.
**Album…** adds the file to an album. **Collection…** checks the file against
a saved collection. At compact widths, the collection action is under **⋯**.
The rightmost control opens or closes the side panel, or returns to the tag
input in free Tag mode.

**Overlay-Bedienelemente automatisch ausblenden** blendet die Steuerung im
Ansichtsmodus nach der eingestellten Ruhezeit aus. Mausbewegung über dem Bild,
Tab oder der untere Rand blenden sie wieder ein. Beim Taggen oder mit offenem
Seitenpanel bleibt sie sichtbar. **Steuerung ausblenden nach** gilt auch für
die Reader-Navigation. Der Standardwert ist 2000 ms, der Bereich 500–30000 ms.
Bei ausgeschalteter Overlay-Option bleibt die Steuerung angedockt.

The post panel closes with its top-right × or Esc; Esc closes only the topmost
local layer first. Shortcut help uses the separate, modeless
[Keyboard shortcuts window](#customizing-shortcuts). **Post overlay** reveals at the right edge,
stays open while you read inside it and collapses after leaving; hover does not
save a new preference. It pauses slideshow without automatic resume when closed.
An explicitly opened/pinned context retains its normal toggle behavior. Its
background is translucent and its text stays opaque. Unsupported native-video
transparency uses the docked layout and explains the fallback. Existing profiles
start docked; later choices are remembered. F11 remains a separate window action.

Show context to read the associated saved post and available local references.
A media-only item can have no captured post. In the gallery, **Shift+P** toggles the saved-post context,
and **Shift+A** switches that panel between docked and overlay placement.
**Shift+I** toggles facts and **Shift+Z** toggles the info line.
**Ctrl/⌘+0** selects Fit, **Z** selects 1:1, and **1** through **5** set a star
rating. **0** clears the rating. Press **F1** or **?** for keyboard help. Gallery panel and playback keys follow one scheme: **Shift** plus a
letter shows or hides a panel or block; a plain letter acts on playback or the
shown medium. Thus **Shift+K** toggles **Card mode on / off** (German:
**Kartenmodus ein / aus**) in tagging mode, **Shift+D** starts or pauses **Start / pause
slideshow** (German: **Diashow starten / pausieren**), **Shift+P** performs **Show post
context** (German: **Post-Kontext anzeigen**) and **Shift+L** is the filmstrip key.
**Shift+S** saves a video frame as an image, **L** repeats a video, and **A** controls
the A–B loop. Favorites use one scheme everywhere: **M** adds the favorite
(German: **Favorit hinzufügen**), **U** removes it and **F** toggles it; there is no
**B** key any more. The explicit add/remove actions set the mark rather than
toggling it, and **F** on a saved favorite in the gallery asks before it removes
the mark. **Shift+M** mutes and unmutes a video because **M** is taken by the favorite.
It joins **Shift+R** (rotate), **Shift+S** (snapshot) and **Shift+D** (slideshow)
as shifted actions rather than panel switches. Click the heart beside **Back to …**
at the upper left to toggle the favorite. A filled heart marks a favorite, and
**…** indicates a pending save. Click a rating star beside the heart to rate the
current medium. These are
default bindings; customized shortcuts still apply. Space plays or pauses an active local video. **Shift+Up/Shift+Down** raises/lowers
available video volume without changing Playing/Paused; unmodified **Up/Down**
still navigate posts in the reader. Manual mute/unmute survives media changes within the same
open gallery. A user volume change to a positive value unmutes; reopening the
gallery uses the saved **Start videos muted** preference, not the last manual mute choice.

**Local reading continuation** is off by default. In Settings → Reading & media,
enable **Remember the last reading position locally** and Save. MeowChan then
keeps the last deliberately opened reader position and a local history with one
place per thread for this profile. Use the arrow beside **Continue reading** to
choose a recent thread. **Reading history entries** sets how many thread places the history
keeps (default 50, 10–500); **Threads in the Continue reading menu** separately
sets how many recent places the menu lists (default 10, 3–25). After restarting,
choose the **Continue reading** book button in the header, or the
labelled **Continue reading** entry in the app menu. The app keeps its normal
start page until you choose that action. Only locally captured posts are read; no
source request or download is started.

**Forget reading position** removes the position and history immediately and keeps
the setting on. It starts remembering again only with your next deliberate reader
action. Saving the setting as off also deletes the position and history. Missing local content is
explained without silently choosing another thread; if a saved post disappeared,
the next captured post is used when one exists, otherwise the last captured post,
and the replacement is explicitly identified. A missing saved post does not create
a new unread boundary.
Settings uses **Discard draft** to revert unapplied edits; forgetting is a separate,
immediate action.

Settings controls default context visibility, shortcut hints, video autoplay,
initial mute and volume.

When you open from reader post A, navigate to a medium associated with saved post
D and close the gallery, return to the Reader at D. If the current medium
has no saved post association, keep the previous reader anchor; do not infer a
post from its filename. Opening from a search/media list keeps a separate return
path: closing restores its query, filters, page, scroll and focus.

Archive offers separate **List** and **Table** thread layouts, plus
saved-media rows/tiles. Its chosen thread layout and draggable list/reader split
are saved. Wide windows show list and reader beside each other; narrower windows
switch between them, with a back action to return to the list. Table needs more
horizontal room before showing both panes. Double-click or
Enter on a focused media row/tile opens that exact item in the gallery, using the current media
sort and version filter. Text fields and action buttons retain their own keyboard
actions. Historical versions are labelled; they need not match the latest post.

Search operates on retained local titles, post text and identities. Source/board
filters work even without search text. **Media from matching threads** freezes the found
threads in their current sort order across **all result pages**, then opens their
available images, including images from posts that did not match the text.
Double-clicking one result thread opens only that thread. Changing filters or
new archive arrivals does not silently replace an already opened sequence;
close and reopen to take a new result snapshot.

On **Media**, the **Sort by** selector (German: **Sortieren nach**) offers
**Captured**, **Post time**, **Random**, **File name**, **Size**, **References**,
**Tag count**, **Rating** and **File name with numbers**. Every order except **Random**
has a direction toggle between its default and reversed order. **Captured** uses
capture time and breaks ties by thread and post. **Post time** falls back to
capture time when needed. **Random** has no direction toggle. **Shuffle again**
(German: **Neu mischen**) changes its stable shuffle seed.
The sort criterion and direction are saved for the next start. **Random** is not
remembered, and the next start returns to your last non-random criterion and
direction (initially **Captured**).

The **Image orientation** filter matches saved still images by their displayed
shape, including EXIF orientation. Choose **Unknown image dimensions** to find
saved still images whose dimensions could not be established.

**Deutsch:** **Bildausrichtung** filtert gespeicherte Standbilder nach ihrer
angezeigten Form einschließlich EXIF-Drehung. **Unbekannte Bildmaße** zeigt
gespeicherte Standbilder, deren Maße sich nicht ermitteln ließen.

Search and Filters sit on the left of the Media toolbar, Order on the right.
Refresh and Shuffle again are icon buttons beside the order, named in tooltips.

The Media page's **Media sidebar** is on by default and shows the selected medium large to
the right of the grid. It has no Previous/Next arrows and no counter: it follows the grid.
Click a tile to select it. **Right** and **Left** follow the current result order across row breaks
and stop at the last or first tile. **Up** and **Down** move by one row. The video keys (Space, **Shift+M**,
L, the step and speed keys) act on the sidebar's video. A single click on a
tile only selects it; a double-click or Enter opens the **gallery** at that tile, and the sidebar's
**Open in gallery** button (or a double-click on its picture) opens it at the shown medium. Use
**View → Show** or Ctrl/Cmd+Shift+M to switch the sidebar. **View** sits immediately
before the sidebar buttons. Under **Arrange**, choose the tag list's side and the media
sidebar's position (left, right, top, bottom or automatic). The sidebar's **⋯** menu
also offers placement, **Lock layout** and **More view options…**.
A position that needs more room states the required width or height. Drag the header
to move the sidebar and drag the divider to resize it. Press **Esc** to cancel a drag.
**Lock layout** holds placement and size fixed. Unlock it to use **Reset view**,
which restores the default Media layout, including automatic placement and the 280 DIP
bottom height. **Tiles** controls size, caption chips and presets.
**All media settings…** opens the settings page at the Media grid options.

Click the post line below the image or press **P** to read the saved post and its
incoming replies. Click a reply to expand it or click its thumbnail to select
its image in the grid. If the grid excludes that image, it opens on the stage.
Choose **Read in thread** or press **Enter** on the post to open the full Reader
at that post. Press **Esc** in the Reader to return to the same Media view.
The Gallery’s **Shift+P** post panel also shows incoming replies.

**Deutsch:** **Ansicht** steht rechts vor den Leistenknöpfen. Unter **Anzeigen**
schaltest du Tagliste, Medienleiste, Filter-Chips und Statuszeile ein oder aus.
Unter **Anordnen** wählst du die Seite der Tagliste und die Position der
Medienleiste. Das **⋯** am Leistenkopf bietet die Position, **Layout sperren**
und **Weitere Ansichtsoptionen…**. Eine ausgegraute Position nennt den Grund.
Ziehe am Leistenkopf zum Verschieben und am Teiler zur Größenänderung.
**Esc** bricht das Ziehen ab. Entsperre das Layout vor **Ansicht zurücksetzen**.
Unter **Kacheln** stellst du Größe, Beschriftung und Vorlage ein.
**Alle Medieneinstellungen…** öffnet die Einstellungen bei den Medienraster-Optionen.

The toolbar's **More** menu groups **Add all matches to the tagging queue…**,
**Tag all matches…**, **Stamp all matches…** and **Export all matches**. These
actions use the current filters, not the selection. The filter chip row shows
the result count and, where tagging is available, how many matches can be tagged.
While the matches are refreshed, that count reads **Updating matches…**.
Before stamping all matches, review the file and tag counts and choose **Apply
stamp now**. Cancel or Escape writes nothing. If the results or stamp change,
open the action again to review the new scope. Applying the stamp from **Tag all
matches…** also asks first. The result and **Undo**, when available, stay below
the header even when nothing is selected.

The selection has its own count and actions: **Edit tags…** and **Open in
gallery** for one item; **Tag together…** and **Selection as gallery** for several.
Use selection **More** for **Export**, **Copy as table…**, and actions that do not fit.
The table preview lists the row count and columns before copying the displayed
file name, bytes, stars and color label for each selected tile. An empty
stamp is disabled there with an explanation. In Media and Tagging, the selection
count is on the right. **Clear** in Media and the **Clear selection** × button
in Tagging are at the far right. In Tagging,
**Edit tags…** or **Tag together…** appears beside **Mark as finished**. Model
suggestions appear when one selected item has stored suggestions.

**Deutsch:** Unter **Mehr** in der Medien-Werkzeugleiste findest du
**Alle Treffer zur Tagging-Warteschlange hinzufügen…**, **Alle Treffer taggen…**,
**Alle Treffer stempeln…** und **Alle Treffer exportieren**. Die Aktionen gelten
für alle Treffer des aktuellen Filters, unabhängig von der Auswahl. Die
Filterzeile zeigt die Trefferzahl und, sofern verfügbar, die Zahl der taggbaren
Treffer. Bei einer Aktualisierung steht dort **Treffer werden aktualisiert…**.
Prüfe vor dem Stempeln die Datei- und Tag-Anzahl und bestätige mit
**Stempel jetzt anwenden**. Mit **Abbrechen** oder Esc verwirfst du die Aktion.
Ändern sich Treffer oder Stempel, prüfe den Umfang erneut. Ergebnis und
**Rückgängig** bleiben auch ohne Auswahl erreichbar.
Die Auswahlzeile unterscheidet **Tags bearbeiten…** und **In der Galerie öffnen**
für eine Datei von **Gemeinsam taggen…** und **Auswahl als Galerie** für mehrere.
**Exportieren** und **Als Tabelle kopieren…** stehen unter **Mehr** in der
Auswahlzeile. Die Tabellenvorschau nennt die Zeilenzahl und die Spalten für
Dateiname, Bytes, Sterne und Farblabel. Dort stehen auch die Aktionen,
die bei wenig Platz nicht direkt hineinpassen. In Medien und Taggen steht die
Anzahl der ausgewählten Dateien rechts. Ganz rechts stehen **Aufheben** in
Medien und die ×-Schaltfläche **Auswahl aufheben** unter Taggen.
Unter Taggen steht **Tags bearbeiten…** oder **Gemeinsam taggen…** neben
**Als erledigt markieren**. Modellvorschläge erscheinen, wenn für eine einzelne
ausgewählte Datei Vorschläge gespeichert sind.

In **Media → More → Formats and sizes**, the overview groups all results of the
current filter by their indexed filename extensions. Select a group to see up
to ten of its largest matching originals. Known originals with the same SHA-256
count once toward the byte total. If several extensions refer to that content,
look under **Multiple extensions**. Files with a known size but no confirmed
hash can appear in the detail list.

**Deutsch:** Unter **Medien → Mehr → Formate und Größen** sind alle Treffer des
aktuellen Filters nach den im Index erfassten Dateiendungen gruppiert. Wähle eine
Gruppe, um bis zu zehn ihrer größten passenden Originale zu sehen. Originale mit
demselben SHA-256 zählen nur einmal zur Bytessumme. Gehört derselbe Inhalt zu
verschiedenen Endungen, findest du ihn unter **Mehrere Endungen**. Dateien mit
bekannter Größe und unbestätigtem Hash können in der Detailliste erscheinen.

Open **Managed images…** (**Verwaltete Bilder…**) from the **⋯** page menu of Media to manage
saved copies; an empty library shows it as a button beside the menu. The **⋯** menu also has **Refresh**.
Search, filters, the sort criterion and its direction start the one header row.
The page menu, **View** and the sidebar switches stay at the right edge of the grid. **Show captured but missing
files** (**Erfasste, aber fehlende Dateien zeigen**) is in Filters, with the
active chip **Including missing files** (**Mit fehlenden Dateien**).

When the result view offers it, **Tag list** (German: **Tag-Liste**) shows the
tags of the current results beside the grid, separated into own tags and source
tags. It shows how many media carry each tag; click a tag to include it,
Alt+click or Shift+Enter to exclude it, and click it again to remove that filter.

### Media filters and focus mode

To reuse a filter combination, open the Media **Page menu** and choose
**Collections → Save current filters…**. Name the collection, for example “Red, four stars and up”.
**Open collection** applies those filters to your current library, including
newly matching media. Remove a temporary **these threads** filter before saving.
Deleting a collection removes its saved filters and keeps the files.

Möchtest du eine Filterkombination wiederverwenden, öffne das **Seitenmenü**
der Medienbibliothek und wähle **Sammlungen → Aktuelle Filter speichern…**. Vergib einen
Namen, etwa „Rot, ab vier Sternen“. **Sammlung öffnen** wendet die Filter
auf den aktuellen Bestand an, einschließlich neuer passender Medien. Entferne
den temporären Filter **diese Threads** vor dem Speichern. Beim Löschen einer
Sammlung bleiben die Mediendateien erhalten.

**Shift+F** or **View → Media focus mode** in the page menu hides the toolbar, filter chips and filter section
for more grid space. A slim row keeps the result count and active-filter count;
**Exit focus** (German: **Fokus beenden**) or Esc restores the tools. The grid and selection bar keep working.
Esc exits focus before clearing selection. Focus mode is not saved.

### Fixed media albums / Feste Medienalben

Select media tiles, then choose **Add to album…** under **Selection actions**.
Choose **Add selection** for an existing album or **New album…** to create a named
album with the selection. To browse or create an empty album, choose
**Albums…** in the Media **Page menu**. Select a member and use **Move up** or
**Move down** to set its position, or choose **Remove from album**. **Open in
gallery** opens available members in album order, starting at the selected
available member. Album membership and order are saved in the current profile.
The current Media filters and sort apply to the grid. An album can use another
available occurrence of the same file. Unavailable members stay in place until
removed. Removing a member or deleting the album leaves the media files in place.

Markiere Medienkacheln und wähle in der Auswahlleiste **Zu Album
hinzufügen…** (bei schmaler Leiste unter **Mehr**). Wähle **Auswahl hinzufügen** für ein vorhandenes Album oder
**Neues Album…**, um eines mit der Auswahl anzulegen. In der Medienleiste öffnet
**Mehr → Alben…** die vorhandenen Alben und bietet das Anlegen eines leeren Albums
an. Wähle ein Mitglied und ändere seine Position über **Nach oben** oder **Nach
unten**, oder wähle **Aus Album entfernen**. **In der Galerie öffnen** zeigt die
verfügbaren Mitglieder in Albumreihenfolge und beginnt beim ausgewählten
verfügbaren Mitglied. Inhalt und Reihenfolge werden im aktuellen Profil
gespeichert. Die aktuellen Filter und die Sortierung gelten für das Medienraster.
Ein Album kann eine andere verfügbare Fundstelle derselben Datei verwenden.
Nicht verfügbare Mitglieder bleiben bis zum Entfernen an ihrer Position. Beim
Entfernen eines Mitglieds und beim Löschen des Albums bleiben die Dateien erhalten.

### Contact sheet / Kontaktbogen

Select media tiles in **Media** and choose **Contact sheet…** in the selection bar
(under **More** when the bar is narrow). Optionally tick **Include file names in
the PNG**, then choose a destination folder and file name. The save dialog suggests
a timestamped name (`contact-sheet-YYYYMMDD-HHMMSS.png`); if a file already exists
at the chosen destination, MeowChan writes to a unique sibling name (`-2`, `-3`, …)
in the same folder without overwriting existing files. The selection bar also shows
the total size of the selected saved files and offers **Invert selection**
(`Ctrl+Shift+V`, macOS `⇧⌘V`). You can configure the maximum tile count per contact
sheet under **Settings → Storage and limits** (**Contact sheet: maximum tiles**,
default 100, range 1–500).

Markiere in **Medien** Kacheln und wähle in der Auswahlleiste **Kontaktbogen…**
(bei schmaler Leiste unter **Mehr**). Optional kannst du **Dateinamen ins PNG
übernehmen** aktivieren und anschließend Zielordner und Dateinamen wählen. Der
Speicherdialog schlägt einen Namen mit Zeitstempel vor
(`contact-sheet-YYYYMMDD-HHMMSS.png`); existiert am Ziel bereits eine Datei,
schreibt MeowChan im selben Ordner unter einem eindeutigen Namen (`-2`, `-3`, …),
ohne vorhandene Dateien zu überschreiben. Die Auswahlleiste zeigt zudem die
Gesamtgröße der ausgewählten gespeicherten Dateien und bietet **Auswahl umkehren**
(`Strg+Umschalt+V`, macOS `⇧⌘V`). Die maximale Kachelzahl pro Kontaktbogen lässt
sich unter **Einstellungen → Speicher und Grenzen** einstellen (**Kontaktbogen:
maximale Kachelzahl**, Standard 100, Bereich 1–500).

### Filter chips and focus mode

Active filters appear as chips. For tag, type, source and board chips, clicking
the body or its small toggle, or pressing Enter, switches include/exclude;
Delete or × removes the chip. The context menu offers include, exclude, remove
and editing. **+ Filter** searches across filter groups; Enter includes,
Shift+Enter or a leading minus excludes, and a comma adds without closing the
picker. With at least two included tags, choose **all** or **any** beside the tag
control. **Reset all** in the chip row clears the filters.

In the Media search field, you can write, for example,
`type:video -tag:wip board:g rating:>=3 sound:none fav`. Enter turns recognized
terms into filter chips; the rest remains file-name search text. A leading minus
excludes tags, types, sources or boards only. Quotes keep spaces together.
Unrecognized terms remain in the field with an explanation below the chips.
Localized field names work too, such as German `typ:`, `quelle:`, `bewertung:`
and `favorit`. **Copy filters as text** in the chip/row context menu copies the
active filters as query text. `queue:yes` and `queue:no` show media in or outside
the tagging queue (chip **In tagging queue**, German **In der Tagging-Warteschlange**);
`booru:tag` and `-booru:tag` filter downloaded Danbooru media by their source tags.

Tiles in the tagging queue carry a queue mark in the lower left corner, next to
the number of their own tags. The status line counts the open queue entries.
After adding media, a message offers **Go through now** (German: **Jetzt
durchgehen**); More (⋯) holds **Walk through tagging queue** and **Open the
Tagging page** (German: **Seite Taggen öffnen**).

**Deutsch:** Kacheln in der Tagging-Warteschlange tragen unten links ein
Warteschlangen-Zeichen neben der Zahl ihrer eigenen Tags. Die Statuszeile zählt die
offenen Einträge, der Filter **In der Tagging-Warteschlange** (oder `queue:yes` /
`queue:no` in der Suche) zeigt sie. Nach dem Hinzufügen bietet eine Meldung **Jetzt
durchgehen** an; unter Mehr (⋯) stehen **Tagging-Warteschlange durchgehen** und
**Seite Taggen öffnen**. In der Suche filtern `booru:tag` und `-booru:tag`
heruntergeladene Danbooru-Medien nach ihren Quell-Tags.

#### Tag list beside the media grid

**English:** The **tag list** (formerly called Booru mode; its toolbar button reads
**Booru mode (tag list)**, under More in Barebones) lists every tag of the current
results beside the grid, own tags and Danbooru tags in separate groups, with how
many media carry each. Click a tag to show only media with it, Alt+click or
Shift+Enter to hide them, and click again to take it out of the filter; Enter,
Delete and the Menu key work from the keyboard. Sort by **Count** or **Name** and
search the list. Each group shows its most frequent tags first; how many is set
under Settings › **Storage and limits** (tags shown per group), and **Show all**
lists the rest. The list stays visible in focus mode.

Under **View → Arrange**, the tag list can also stand at the top or bottom. There it
becomes a strip of columns that fill from top to bottom; drag its splitter to change
the height (Settings › **Storage and limits** › **Tag list height**).

**Deutsch:** Die **Tag-Liste** (früher Booru-Modus; der Knopf in der
Medien-Werkzeugleiste heißt **Booru-Modus (Tag-Liste)**, in Minimal unter Mehr)
listet neben dem Raster alle Tags der aktuellen Treffer, eigene Tags und
Danbooru-Tags getrennt, jeweils mit der Zahl der Medien. Klick auf ein Tag zeigt
nur Medien damit, Alt+Klick oder Umschalt+Enter blendet sie aus, ein erneuter Klick
nimmt das Tag aus dem Filter; Enter, Entf und die Menütaste gehen per Tastatur.
Sortierbar nach **Anzahl** oder **Name**, durchsuchbar; jede Gruppe zeigt zuerst die
häufigsten Tags (Anzahl unter Einstellungen › **Speicher und Grenzen**), **Alle
anzeigen** listet den Rest. Die Liste bleibt im Fokusmodus sichtbar.

Unter **Ansicht → Anordnen** kann die Tag-Liste auch oben oder unten stehen. Dort
wird sie zu einem Streifen aus Spalten, die von oben nach unten gefüllt werden;
die Höhe änderst du am Teiler (Einstellungen › **Speicher und Grenzen** › **Höhe
der Tag-Liste**).

### Reading posts as cards

The reader shows every post as a card; the opening post sits directly on the page.
A card's header is a single line with subject, name, date and number. Clicking the
number (**No. …**) copies `>>number` for quoting. Thumbnails lie flat under a file
line with name and size.

In the post text, lines starting with `>` are green. The reader recognizes
plain-text references such as `>>123` even if the source did not supply a link.
Clicking a reference to a captured post jumps to it, and the target flashes once. A quote of the opening post is followed by
“(OP)”; a quote into another thread is followed by “(other thread)”. Pointing at a
quote outlines its target when that post is visible on the current page. Quotes of
posts that were not captured are struck through. By default, spoilers stay hidden until you click them or press Enter or Space;
that reveals every spoiler of that post, and they stay revealed. The **Spoilers** setting also offers **Show on hover**
and **Always show**; a click in hover mode keeps the spoiler revealed. Code is shown in a
monospace font, external links are underlined. The portable HTML export remains a
separate offline rendering of saved posts.

Click an external link, or select it in the focused post text and press Enter,
to review its full address with the ASCII (punycode) host highlighted. The
confirmation initially focuses **Cancel**, so repeated Enter does not open the
browser by accident; choose **Open** deliberately. Only valid HTTP(S) addresses
without embedded user credentials become links. Addresses longer than 2048 UTF-16
code units stay plain text. **Do not ask again this session** skips subsequent
confirmations only for this app session, not after a restart. Opening a link
leaves local reading and can contact that website.

After following a quote in this thread, use **Back in quote history** and
**Forward in quote history** in the reader toolbar or its overflow menu.
The defaults are **Alt+Left/Right** or **⌘+Left/Right** on macOS. Following a
different quote after going back starts a new branch. Opening another thread
clears this thread’s history.

Nach einem Zitatsprung im Thread findest du **Im Zitatverlauf zurück** und
**Im Zitatverlauf vor** in der Reader-Werkzeugleiste oder ihrem Überlaufmenü.
Die Standardtasten sind **Alt+Links/Rechts**, unter macOS **⌘+Links/Rechts**.
Folgst du nach dem Zurückspringen einem anderen Zitat, beginnt dort ein neuer
Verlauf. Beim Threadwechsel wird der Zitatverlauf geleert.

When the pointer rests briefly on a quote, or a quote button has focus and you press
Space, a preview of the quoted post appears. The default pointer delay is 300 ms; the
preview shows at most eight lines or 420 characters by default. Its line limit and
pointer delay are configurable in Settings. Escape closes it, and Space on the
quote button closes it again; Enter
on the quote button jumps there instead. The preview shows only posts of this thread
that are captured locally; a quote into another thread or of an uncaptured post
shows none.

By default, a post with more than 24 lines is folded to 18 lines and fades out at the bottom.
**Fold long posts above (lines)** changes the threshold; the folded excerpt shows three quarters of that value, rounded.
**Show more (… lines)** unfolds it, **Show less** folds it again; MeowChan remembers
this per post for as long as the thread is open. The thread find unfolds a post with
a hit by itself.

The **Replies: …** counter in the header opens the replies as indented cards. By
default it shows five at a time; **Show more replies** loads another batch. Clicking the counter again closes
them, and reopening reuses what was already loaded. A post without replies shows no
counter. **Expand replies on post focus** opens the selected post’s replies and
closes them when you move to another post. Replies you open or close yourself keep
that state while the thread is open. Replies come from saved posts.
**Reply cards per step** changes the batch size,
and **Lines per reply card** limits each excerpt (four lines by default). The character
budgets scale with the line limits: quote previews allow about 52.5 characters per line,
reply cards 65. These are excerpts, not limits on the stored post text.

**View → Post filters…** can match post text, subject, file name or MD5 and then hide, replace with a placeholder or
highlight matching posts. You can also hide one post from its post menu, optionally with its replies, and show it again.
These filters never delete posts, and HTML export always includes every saved post.
Post-filter profile transfer and backup are host APIs only. They are not wired to a
product-facing command or the transfer-package workflow yet.

When you return to a thread through **Continue reading** and the saved post is
still captured, or load new posts with **Show new posts**, a thin line with
**… new posts since last time** marks the first new post. Once you have scrolled
past the line, **Back to last read** in the reader toolbar takes you back to it.
A missing saved post uses the explained replacement without inferring an unread
boundary. A thread you open from the list and a refresh through **Show new posts
automatically** start without a line. The reading line sits between the last-read
and first new card, across the full list width.

### Preparing a local reply draft

Open a post’s context menu with a right-click, **Shift+F10** or the Menu key.
Choose **Quote in reply draft** to add its `>>number` and quote the post text.
If you marked text in that post, the draft uses your selection. Repeat on other
posts in the same thread to collect more quotes. Choose **Open reply draft** in
the context menu to focus the editor, then edit the quotes or add your reply.
**Copy draft** puts the entire plain-text draft on the clipboard.

**Hide draft** or Esc while the editor has focus returns you to the posts. Each
thread keeps its own draft in this Reader session, including when you switch
threads and return. MeowChan keeps the draft in memory and sends nothing to the
source.

Im Beitragskontextmenü (**Umschalt+F10** oder Menütaste) fügt **Im
Antwortentwurf zitieren** die Postreferenz und den Text oder die markierte
Auswahl hinzu. Mit **Antwortentwurf öffnen** wechselst du in das Textfeld.
Dort kannst du Zitate bearbeiten und eine Antwort ergänzen. **Entwurf
kopieren** kopiert den gesamten Text in die Zwischenablage. **Entwurf
ausblenden** oder Esc im Textfeld bringt dich zurück zu den Posts. Der Entwurf
bleibt für seinen Thread im Reader verfügbar, solange die Sitzung läuft.

### Reader find, thread overview and jump to day

**English:** Press **Ctrl/Cmd+F** in the Reader (or choose **Find**) to open the
thread search. Choose **Match case**, **Whole word** or **Regular expression**
(a regular expression that takes too long is stopped), and narrow the posts with
**With media**, **With replies**, **Own tags** or **Author / post ID**; filters
work without search text. **Enter** or **F3** goes to the next hit, **Shift+Enter**
or **Shift+F3** to the previous one, and **Esc** closes the search. The result
list jumps straight to a post; hits inside spoilers do not count. **Search
history** remembers recent searches (**Find history size**, default 12, range
0–50, 0 turns it off). The bounds of very large threads are set by the Reader
find limits under **Settings → Storage and limits**.

**Thread overview** (button or command, no default shortcut) shows status,
period, counts of posts, media and web links, the capture state, the number of
posters and your own tags, and offers **Copy link**, **Open folder**, **Open in
browser** and **All details…**. Its **Media** and **External links** tabs filter
by type, file name or domain and jump to the post with **Go to post**.
**Jump to day…** (**Zu Tag springen…**, no default shortcut) opens a calendar of
the thread's posting days with five intensity steps by post count. Pick a day with
the mouse or the arrow keys, **Page Up/Down** (month), **Shift+Page Up/Down**
(year), **P** and **N** (previous or next day with posts), and confirm with
**Enter**. Threads without a subject show a readable title taken from the opening
post, in the Reader, history, bookmarks and exports.

**View** sits immediately before the Reader's sidebar switches. **Alt+V** opens View in the Reader and on Media. Use **Show** and
**Arrange** for the sidebars, **Posts** for text and media presentation and **Playback**
for video. **Reset view** restores the display choices. **Post filters…** contains
**Only posts with media**, **Hide media** and **Show as conversation** for this session.
Use **Reset view** there to clear all three.
Use **Tab** to move between controls, the arrow keys to select a segment, **Space** to
toggle a control and **Esc** to return to the View button.

**Deutsch:** Drücke im Reader **Strg/Cmd+F** (oder wähle **Suchen**), um die
Thread-Suche zu öffnen. Wähle **Groß-/Kleinschreibung beachten**, **Ganzes Wort**
oder **Regulärer Ausdruck** (ein zu langsamer Ausdruck wird abgebrochen) und
schränke die Posts mit **Mit Medien**, **Mit Antworten**, **Eigene Tags** oder
**Autor / Post-ID** ein; Filter wirken auch ohne Suchtext. **Enter** oder **F3**
springt zum nächsten Treffer, **Umschalt+Enter** oder **Umschalt+F3** zum vorigen,
**Esc** schließt die Suche. Die Trefferliste springt direkt zu einem Post;
Treffer in Spoilern zählen nicht. Der **Suchverlauf** merkt sich frühere Suchen
(**Größe des Suchverlaufs**, Standard 12, Bereich 0–50, 0 schaltet ihn aus). Die
Grenzen sehr großer Threads legen die Reader-Suchgrenzen unter **Einstellungen →
Speicher und Grenzen** fest.

Die **Thread-Übersicht** (Button oder Befehl, kein Standardkürzel) zeigt Status,
Zeitraum, Anzahl der Posts, Medien und Web-Links, den Erfassungsstatus, die Zahl
der Autoren und deine eigenen Tags und bietet **Link kopieren**, **Ordner öffnen**,
**Im Browser öffnen** und **Alle Details…**. Ihre Tabs **Medien** und **Externe
Links** filtern nach Typ, Dateiname oder Domain und springen mit **Zum Beitrag** zum
Post. **Zu Tag springen…** (an der Schaltfläche **Zum Datum…**, kein Standardkürzel)
öffnet einen Kalender der Posting-Tage des Threads mit fünf Intensitätsstufen nach
Postzahl. Wähle einen Tag mit der Maus oder den Pfeiltasten, **Bild↑/↓** (Monat),
**Umschalt+Bild↑/↓** (Jahr), **P** und **N** (voriger bzw. nächster Tag mit Posts) und
bestätige mit **Enter**. Threads ohne Betreff zeigen einen lesbaren Titel aus dem
ersten Post, im Reader, im Verlauf, bei Lesezeichen und in Exporten.

**Ansicht** steht direkt vor den Leistenknöpfen des Readers. **Alt+V** öffnet die Ansicht im Reader und auf der Medienseite. Unter **Anzeigen**
und **Anordnen** stellst du die Leisten ein, unter **Posts** die Darstellung und
unter **Wiedergabe** das Videoverhalten. **Ansicht zurücksetzen** stellt die
voreingestellte Darstellung wieder her. Unter **Postfilter…** findest du
**Nur Posts mit Medien**, **Medien ausblenden** und **Als Gespräch zeigen** für
diese Sitzung. **Ansicht zurücksetzen** schaltet dort alle drei aus. Mit **Tab**
wechselst du zwischen Bedienelementen, mit den Pfeiltasten
zwischen Segmenten, mit der **Leertaste** schaltest du um. **Esc** schließt die Ansicht
und setzt den Fokus zurück auf den Knopf.

### Reader display settings

Settings → **Reading & media** contains **Display** and **Long posts and previews**.
Changes stay in the Settings draft until **Save** succeeds; then they apply to the
open reader and are kept for this profile. **Discard draft** restores the saved
values. Changing categories or the interface language keeps the draft. Invalid
numeric input prevents saving and identifies the field to correct; a failed save
does not apply the draft. Applying a saved change keeps your place in the open
reader: it does not jump to another post, take keyboard focus or switch the
thread's tab.

Open **View → Posts** and choose **Reader color scheme**.
**Yotsuba**, **Yotsuba B**, **Futaba**, **Tomorrow** and **Photon** change the
post area and quote previews. View saves your choice immediately. The same
setting is under **Settings → Reading & media → Display**, where it uses **Save**.
From the full Reader, **All reader settings…** opens Settings at **Reader color scheme**.
**Back to post** returns to the same reading position.
Choose **App theme** to use the app's colors there again. The rest of the app,
including the gallery interface, follows **Settings → Interface → Theme**.
The gallery’s image background defaults to **Black**. Choose **Background → Theme**
in the gallery to use the app color behind images. See
[App themes and colors](#app-themes-and-colors) for customizing the app palette.

Wähle unter **Ansicht → Posts** das **Farbschema des Readers**. **Yotsuba**, **Yotsuba B**, **Futaba**, **Tomorrow**
und **Photon** färben die Beitragsfläche und die Zitatvorschau. Die Ansicht
speichert deine Auswahl sofort. Unter **Einstellungen → Lesen & Medien →
Darstellung** übernimmst du dieselbe Einstellung mit **Speichern**. Im großen
Reader führen **Alle Reader-Einstellungen…** zum **Farbschema des Readers**. Mit **Zurück zum Post**
liest du an derselben Stelle weiter.
Mit **App-Farbschema** verwendest du dort wieder die App-Farben. Für den Rest
der App einschließlich der Galerieoberfläche gilt **Einstellungen → Oberfläche →
Farbschema**. Der Bildhintergrund der Galerie ist standardmäßig **Schwarz**.
Wähle in der Galerie **Hintergrund → Design**, um hinter Bildern die App-Farbe
zu verwenden. Wie du die App-Farben änderst, steht unter
[App-Farbschemata und eigene Themes](#app-farbschemata-und-eigene-themes).

| Setting | Default | Allowed |
| --- | --- | --- |
| Preview image width (px) | 240 | 120 to 480 |
| Fold long posts above (lines) | 24 | 8 to 400 |
| Lines in quote previews | 8 | 3 to 40 |
| Quote preview delay (ms) | 300 | 0 to 2000 |
| Reply cards per step | 5 | 1 to 50 |
| Lines per reply card | 4 | 1 to 20 |
| Maximum conversation indentation depth | 6 | 1 to 16 |

Preview widths default to 240 pixels in the embedded reader and 360 pixels in the
Reader, which uses 1.5 times the configured width.

**Date and time format** offers **System format** (default), **Weekday and seconds**,
**Since opening post** and **Relative to now**. The exact local date remains in the
tooltip. If the opening post has no timestamp, **Since opening post** falls back to
System format; a post with no timestamp has no date text. Relative text is calculated
when the list is rendered. Quote previews use the same
format; their tooltip shows the full local date. A preview of a post from another
thread has no known opening post here, so **Since opening post** shows System
format for it.

**Spoilers** offers **Keep hidden** (default), **Show on hover** and **Always show**.
The conversation switch is in **Post filters…** and applies to the current session.
Post-filter rule and individually hidden-post limits are under **Storage and limits**,
not here; lowering them keeps existing entries and only prevents growth beyond the limit.

### Reader media sidebar and inline video

The Reader toolbar's **View** opens the display controls. Changes are saved and apply immediately.
**All reader settings…** opens the numeric settings for widths, delays and video limits.
The full Settings page still uses Save/Discard.

**Larger images in posts without text**, **Enlarge the focused post’s media** and
**Enlarge an image while the pointer rests on it** are under Settings → **Reading & media**,
along with their widths, scale and hover delay.

The reader toolbar groups the **Thread list** and **Media sidebar** icons.
Click the media sidebar icon or press **Ctrl/⌘+Shift+M** to toggle the saved
choice for the current view. The sidebar also has a close button. When a narrow
window hides an enabled sidebar, the sidebar returns when space is available.

**Media sidebar** is on by default. Under **Show the media sidebar in**,
**Reader only** is the default, so the sidebar toggle starts Off in the Archive view.
Choose **Reader and Archive view** to show the sidebar in both.
When enabled, it shows the selected post’s medium beside the posts, following
Up/Down navigation. A post without media shows its text and replies in the sidebar.
Scroll to read the details and use **Show more replies** to load the next page
without changing which replies are expanded under the post. Choose left or right.
A post with several media gets a thumbnail strip
under the picture (**Thumbnails in the media sidebar strip** sets how many show at once,
12 by default, 2–40; a larger post slides a window along); click a thumbnail or use
**Alt+Shift+Left** and **Alt+Shift+Right** to step through the post's media. The sidebar header holds the
post number, the favorite heart, **Open in gallery** and a close cross. Drag the divider to change its
saved width. The sidebar hides when the reader is too narrow and returns when
there is room; it does not replace the embedded reader with a second gallery. Videos in
the sidebar autoplay and repeat by default, with the sound following your remembered volume.
**Autoplay videos in the media sidebar**, **Repeat videos in the media sidebar** and
**Start videos in the media sidebar muted** are separate settings that also cover the
Archive view and the media sidebars on the Media and Tagging pages.

| Setting | Default | Allowed |
| --- | --- | --- |
| Media sidebar width (px) | 480 | 240 to 1200 |
| Hide the media sidebar below this reader width (px) | 1280 | 800 to 3840 |
| Video players kept in the reader | 2 | 1 to 4 |
| Largest video played in the reader (MiB) | 256 | 1 to 4096 |

**Clicking a medium** (Settings → **Reading & media**)
decides what a click on a picture or video in a post does:

- **Show in the sidebar** (the default) shows it in the media sidebar and plays a video
  there; while the sidebar is closed or too narrow, the gallery opens instead.
- **Open in the post** (formerly the separate opt-in **Play videos in the reader**, which
  an old profile with that switch on keeps as this choice) plays a video in its post and
  expands an image to the width of the post; click again to put it back, and Space
  pauses or resumes the video. It uses the same transport controls as the gallery. Only
  one inline video plays at a time. It pauses out of view, when the gallery covers the
  reader or the window is minimized; closing the reader, changing threads or choosing
  another click action releases the players. On Windows, a video not wholly inside the post
  viewport is released rather than drawn over the reader controls. Players kept ready
  are bounded as above; the least recently used is released first. A file above the
  inline size limit shows a reason and can still be opened in the gallery, subject to its
  normal playback checks.
- **Open in the gallery** opens the gallery at that medium.

A single click on the sidebar picture never opens the gallery, whatever this
preference is; it only plays or pauses an offered inline video. A double-click on
a medium (including the sidebar picture) and the sidebar's **Open in gallery**
button always open the gallery, whatever the choice is.

**Autoplay videos muted** is another opt-in, also off by default. It works with
**Open in the post** and starts the selected post's video without sound after
the selection rests briefly. Neither option fetches video from a source.

#### Post or medium: which keys act where

Keys act on what has the focus: a focused medium (the sidebar picture or video, a
thumbnail, a picture or video inside a post) gets the medium's commands, a focused post
the post's commands. There is no extra modifier key for this.

- **Media actions work from both.** Favorite (**F**, **M**, **U**), rating and tags
  (**R**, **1** to **5**, **0**, **Ctrl+Shift+T**) act on the focused
  medium or, from a post, on the post's medium. In the Reader the video keys do the
  same: **Space**, **Shift+M** (mute), **L** (repeat), **,** and **.** (seek step),
  **X** and **C** (speed), **Shift+Backspace** (normal speed) and **Shift+.** (next frame).
  They need a medium and, apart from Space, a player that is already running.
- **Movement belongs to the reader.** **Up/Down**, **PageUp/PageDown** and **Home/End**
  move through posts whatever is focused, even on a video. **Left/Right** seek only on a
  playing video and step through the media only in the thumbnail strip; otherwise they keep
  their reader meaning. **Alt+Shift+Left** and **Alt+Shift+Right** step the sidebar's
  medium from anywhere in the post.
- **Some keys follow the focus.** **Ctrl+E**, **Ctrl+O**, **Ctrl+Shift+C**, **T** and **I**
  mean the medium when a medium has the focus (export the file, show it in its folder, copy
  its path, show in the thread, details) and the post or thread when a post has it.
- **View keys stay in the gallery:** zoom, rotate, the **Shift+letter** panels, the
  slideshow (**Shift+D**), **Shift+S** (save frame), **A** (A–B loop), volume
  (**Shift+Up** / **Shift+Down**) and the **Alt+Left** / **Alt+Right** seek. The queue
  key **Q** and the video keys in the embedded reader are not available from the reader yet; use the context menu for the queue.

### Gallery Fit enlargement

Open **More gallery actions (⋯) → Fill gallery area** to center an image and
fill the viewport. The edges may be cropped. To keep the whole picture in
view, choose **Fit**. For **Fit**, **Fit to width** and **Fit to height**, the
same menu offers **Limit enlargement** and **Maximum enlargement (%)**.
Changes apply to the current fitted image immediately. The fit limit is unavailable in Fill mode
and during video playback.

Unter **Weitere Galerieaktionen (⋯) → Galeriefläche füllen** füllt das Bild
die Fläche bis zum Rand. Dabei können Bildränder abgeschnitten werden. Mit
**Einpassen** siehst du wieder das ganze Bild. Bei **Einpassen**, **An Breite
anpassen** und **An Höhe anpassen** kannst du im gleichen Menü **Vergrößerung
begrenzen** einschalten und **Höchstens vergrößern auf (%)** einstellen
(100–1600 %). Die Änderung wirkt sofort auf das eingepasste Bild. Bei
**Galeriefläche füllen** und bei Videos ist die Vergrößerungsgrenze inaktiv.

Under Settings → **Reading & media → Gallery & playback**, **Enlarge small images
when fitting** offers **No limit** (default) or **Up to a limit**. With no limit,
Fit may enlarge a small image to fill the available viewport. With a limit, Fit
stops at the configured percentage; manual zoom is not capped by this setting.

| Setting | Default | Allowed |
| --- | --- | --- |
| Maximum enlargement (%) | 200 | 100 to 1600 |
| Maximum zoom (%) | 1600 | 200 to 6400 |

**Maximum zoom (%)** limits manual enlargement of images and videos, not Fit.
It is independent of the Fit limit above.

The **Maximum enlargement (%)** field is available only with **Up to a limit**.
Choosing **No limit**
does not erase a valid percentage: **Save** keeps it for when you enable the limit
again, but does not use it to constrain Fit while **No limit** is selected. An invalid
hidden percentage does not block an unrelated save; the last saved valid value is
kept instead. **Discard draft** restores the saved choice and percentage.

### Archive filters and saved searches

In the Archive, open **Filters and sorting**. Source and board fields offer
bounded local suggestions and also accept values you type. Accepting a suggestion
changes the input only. Use **Add** for each source, board or source state, or clear
unfinished input before searching. Add several alternatives when needed: a thread
may match any value within one category, and must match every restricted category.
An empty category is unrestricted. **Board source (or all sources)** distinguishes
a board in one source from the same board name across all sources; accepting a
source-qualified board suggestion uses that source. A board outside the selected
sources cannot match until you adjust the source or board choices.

For own-tag filters, open **Add tag…** (German: **Tag hinzufügen…**) and type to
find an existing own tag. Enter includes it; Shift+Enter or a leading `-` excludes
it. **Add as** (**Hinzufügen als**) also offers **Include** (**Einschließen**) and
**Exclude** (**Ausschließen**) without a modifier key. The small toggle on a draft
chip switches between include and exclude; × removes it. Choose **All included
tags** or **At least one included tag** for the inclusion match; an excluded tag
rules a thread out. Text typed but not added is flagged when you search: add the
tag or clear the text first. Adding or toggling a draft tag waits for **Search**;
these are search filters, not changes to the tags assigned to a thread.

**First registered locally** filters the day a thread first entered the local
archive catalog, including threads without captured posts. Enter **From** and/or
**Through** as `YYYY-MM-DD`, or use the calendar. The end day is included; either
end can remain empty. This is separate from the post's publication date or latest
capture. The displayed time zone is captured from the device when entering a date;
**Use this device’s time zone** explicitly changes it, including for a saved search.

Choose **Search** to apply the draft. The tags beside the results describe the
last successfully applied filters, even with the editors collapsed. Removing an
applied tag searches again without that one restriction, from page 1, retaining
the applied sort. Other unsearched edits stay in the editors. While loading or
after a failed search, the old results and tags stay together; **Retry** repeats
the failed request. Result paging and [all-results HTML export](#export-every-matching-archive-thread)
use the applied search. Ctrl+A selects only the current results page.

Choose **Save applied search…**, enter a name and **Save search**. This saves the
applied text, filters, date zone and sort for this profile. Unsearched input,
selected rows and reading positions are excluded. Open **Saved searches…**, select
a definition and **Apply search** to run it against the current local archive,
starting on page 1. Confirm replacement if you have an unsearched draft. The same
definition may find different threads later. **Rename**, **Replace with applied
search…** and **Delete search…** manage definitions; deleting one keeps the archive.

In the name field, Enter confirms creating or renaming. When no search is saved
yet, the dialog says so and points to **Save applied search…**; when searches exist
but none is selected, it explains that you need to select one first. How many
searches you can save is set by the **Saved searches** setting.

### Reader groups

In 1.0, open **Reader groups** (German: **Readergruppen**) from the app menu or
Archive actions. Choose **Create group**, enter a name, find local threads by
title or source/board/thread, select candidates and **Add threads**. **Move thread up**
and **Move thread down** set the reading order; **Remove thread** changes membership. Choose
**Save group** to keep the name, members and order in this profile. Save edits
before **Read group**; otherwise the dialog asks whether to discard them.

The reader follows the saved member order with its previous/next thread actions.
Missing local posts are explained; **Read available** explicitly continues with
readable members. Missing members stay in the group until you remove them.
Closing the group reader returns to its manager. Groups organise local reading
and start or change no watches, captures or downloads. Deleting a group removes
its membership list. For the separate optional last reading position, see
[local reading continuation](#images-search-and-navigation).

### Post bookmarks and notes

In 1.0, open a saved reader post's context menu and choose **Add / edit post
bookmark…**. Enter an optional plain-text note and **Save bookmark**; an empty note
also creates a bookmark. There is one bookmark and one note per post. Notes allow
up to 8,000 Unicode codepoints; Enter inserts a line break. Closing or changing the
selection asks before discarding changed text.

Open **Post bookmarks** (German: **Post-Lesezeichen**) from the app menu or Archive,
select an entry and choose **Open exact local post**. It opens that post's current
local version; the bookmark does not keep a copy of its earlier text. Closing its
reader returns to the overview. If the exact post is missing, the reference and
your note remain editable, without a replacement post or a source request.
**Remove bookmark…** removes the reference and its note after confirmation, keeping
the archived post. [Permanent archive deletion](#permanently-deleting-archived-threads)
keeps bookmarks and notes but can make their posts unavailable. Forgetting the
last reading position does not remove bookmarks.

Built-in image views support PNG, JPEG, GIF, WebP and BMP when the decoder accepts
the file. In 1.0.2, **GIFs animate in the gallery**;
**Space** (or the effective Play/Pause binding) and the GIF control pause/resume them.
Encoded finite/infinite loops are respected; ending a GIF does not silently select
another medium. A selected GIF also animates in the Reader, Media and Tagging
sidebars when interface animations are enabled. The Booru sidebar animates GIFs
delivered as previews or samples. Thumbnails show a still frame. Open the
associated GIF in the gallery to use its playback controls.
The explicitly started slideshow still treats a GIF as an image for its selected
image duration; Repeat-video preferences do not rewrite a GIF's encoded loop count.
For an animated PNG saved locally, open the image from **Media** in the gallery.
Both `.png` and `.apng` files can contain an animation. Use the existing
Play/Pause control or **Space**. Playback follows the file’s loop count. If
the animation cannot play, the gallery can still show a valid default image.

Öffne ein lokal gespeichertes animiertes PNG (`.png` oder `.apng`) aus
**Medien** in der Galerie. Mit der Wiedergabetaste oder der **Leertaste**
pausierst du die Animation und setzt sie wieder fort. Die Datei bestimmt die
Anzahl der Wiederholungen. Kann die Animation nicht abgespielt werden, zeigt
die Galerie ein gültiges Standardbild an, sofern vorhanden.

**Settings → Storage and limits → Previews** has separate limits for the gallery
and local playback. The sizes refer to verified source files, not to the size of
the decoded bitmap or cache. Other animated image formats retain their
still-first-frame fallback; a sidebar keeps its still preview if playback fails.

| Decoder limit | Default | Range |
| --- | ---: | ---: |
| Gallery image file size (MiB) | 64 | 1–256 |
| Gallery image source resolution (MP) | 80 | 1–120 |
| Local animation file size (MiB) | 64 | 1–128 |
| Local animation canvas (MP) | 16 | 1–24 |
| Local animation frame count | 1024 | 1–2048 |
| Video source size for posters and timeline previews (MiB) | 512 | 1–2048 |

Fit decoding still caps its output at 16 million pixels. The decoder can need
substantially more memory, especially at 1:1 or with higher source limits.
Corrupt, missing, unsupported or unverifiable files show a reason.
The verified originals remain on disk even when preview is unavailable. These
viewer limits are separate from download rules and do not cap total archive size.
For the Reader, Media and Tagging sidebars, the profile setting
`SidebarPreviewMaximumPixels` defaults to 80 million source pixels and accepts
1 to 80 million. If the sidebar skips the preview because of its size, the
verified original can still be favorited, rated and tagged where supported.

Die Grenzen für Galeriebilder, lokale Animationen und die Quelldatei von
Videopostern und Zeitleistenvorschauen findest du unter **Einstellungen →
Speicher und Grenzen → Vorschauen**. Standardwerte und Einstellbereiche stehen
in der Tabelle oben. Das angepasste Galeriebild bleibt auf 16 Millionen Pixel
begrenzt. Höhere Quellgrenzen können mehr Speicher beanspruchen, besonders bei
1:1-Ansicht. Die Grenzen ändern weder Downloads noch gespeicherte Originale
oder die Videowiedergabe.

### Own tags and the shared media menu

Right-click a media tile, attachment or the shown gallery file to get the same
core menu: gallery, original export, show in folder, favorite, rating, media tags
and details, with source/post actions when that item has them. Disabled actions
explain their requirements instead of inventing a post for an unbound file.
Selection commands are marked separately from actions on the clicked file.

Your own tags can be attached to threads and to individual media, including
older loose media without a captured post. They stay local. A thread's tags and
a medium's tags are distinct; a matching tag filter may include media through
their thread, but **Without media tags** counts only tags assigned to the media
itself. Danbooru source tags do not count as your own tags. Click the untagged
count on Media, or use that filter, to start tagging those items.

In Archive, right-click a thread and choose **Tags…**, or use Ctrl+T (Command+T
on macOS), to open its own-tag editor beside the posts. The inline editor follows
the open thread until you close it. **Tag…** (German: **Tag…**, Ctrl+Shift+T /
Command+Shift+T) opens a small
anchored tag popover on Media, reader attachments and Archive media tiles; in the
gallery it opens the [tag panel](#gallery-tag-panel). The popover shares the panel’s
suggestion shortcuts, stamp and undo. Esc closes it after any draft or open list
has been dismissed. **Open tag editor**
(German: **Tag-Editor öffnen**) in either surface opens the full tag dialog. That dialog has a search field,
selection counts for
group tagging, and **Undo** for the last dialog edit. Tag-name suggestions put your
own tags first and Danbooru source tags in a separate group. Choosing a source tag as an
own tag creates a local tag; it does not edit Danbooru. Clicking a tag chip on a
media tile filters the view by that tag. In **Manage own tags** (German:
**Eigene Tags verwalten**), use the live search field to filter large tag
lists before renaming, merging or editing aliases.

Tagging an older loose file records that local occurrence/revision. Equal file
bytes alone do not merge tags between unrelated files. Back up the profile's
`private-tags.json` with its media; the one-time v1 backup described below is not
a replacement for a complete backup.

### Gallery tag panel

**English:** The **View | Tag** switch at the start of the gallery bar (German:
**Ansehen | Taggen**, Shift+T) turns tagging on in every gallery: the tag panel docks
beside the medium with favorite, rating and tags that apply directly to the shown
medium; nothing is added to the tagging queue. Only while walking the tagging queue
does the decision strip with Back, Skip, Done & next and Stamp & next appear as
well. Beside **Back to …**, the heart shows the favorite and the stars show the
rating when space permits. A slideshow may run
while tagging: it waits while the tag panel has focus or text in its field, then
continues with the shown medium.

**Deutsch:** Der Schalter **Ansehen | Taggen** am Anfang der Galerieleiste
(Umschalt+T) schaltet in jeder Galerie das Taggen ein: Das Tag-Panel dockt neben dem
Medium an, mit Favorit, Bewertung und Tags, die direkt für das gezeigte Medium
gelten; in die Tagging-Warteschlange kommt dabei nichts. Beim Durchgehen der
Tagging-Warteschlange erscheint zusätzlich die Entscheidungszeile mit Zurück,
Überspringen, Fertig & weiter und Stempel & weiter. Neben **Zurück zu …** zeigt
das Herz den Favoriten. Wenn genug Platz ist, zeigen die Sterne die Bewertung.
Eine Diashow darf beim Taggen laufen. Sie wartet,
solange das Tag-Panel den Fokus oder Text im Feld hat, und macht danach mit dem
gezeigten Medium weiter.

**Tags** on the gallery toolbar (under **More** in Barebones), **Tag…**
in the gallery's context menu and Ctrl+Shift+T (Command+Shift+T on macOS) open the
tag panel for the shown medium; a running slideshow pauses. The panel takes the
slot of the post panel and stays open while you page through the gallery. The same
command, **Esc** or its close button closes it; **Shift+P** switches to the post panel.
**Post | Tags** are on the left of the header, followed by the position pill and
the close button. Both tabs show the same position, including the queue position
in Tag mode. The counter updates as you navigate, with localized position text
and polite accessibility announcements. Rating and favorite come first, followed
by tags, post and file information, and full-width actions. The file name can be
copied from its context menu. When the switch has focus, Left/Right selects the
segment. Closing returns focus to the picture. Drag its left edge to resize it
(280–480 DIP). The layout profile remembers the width. Below 900 DIP the panel
overlays the picture.

**Deutsch:** Im Kopf stehen **Post | Tags**, der Positionszähler und der
Schließen-Knopf nebeneinander. Beide Tabs zeigen beim Taggen die Position in der
Warteschlange. Beim Blättern aktualisiert sich der lokalisierte Zähler.
Screenreader lesen die neue Position bei der nächsten Sprechpause vor. Auf
Bewertung und Favorit folgen Tags, Angaben zum Post und zur Datei und die
Aktionen. Über das Kontextmenü des Dateinamens lässt sich der vollständige Name
kopieren.

**Safe flow.** Nothing is assigned automatically. Type a name and press Enter to
give your own tag to the shown medium; a new name creates a local own tag. With an
empty field the panel offers suggestion chips; hover a chip, or read its accessible
name, for why it is offered: often used, recently used, from this thread, on nearby
media, same file elsewhere, from the file name, from the thread title or source tag.
Choosing a chip or pressing its displayed shortcut gives or takes off that tag at once. Each
change is written to the tag store immediately, for the shown medium or the
explicitly marked media described below.

**Autocomplete.** Clicking a dropdown suggestion accepts the chosen suggestion,
not just the typed prefix or another “New tag” row. Enter accepts a highlighted
suggestion too. Completion follows the token under the caret and preserves earlier
tags and quoted names with spaces; a middle-token completion edits that token in
place. Tab completes without writing, then Enter commits the completed draft.

**On this media file** lists what a single target carries; select a tag and press Delete
to remove it. A medium that cannot be tagged, for example without a bound version
or while the tag index is unavailable, shows the reason with a disabled field
instead of writing to the previous medium.

**Keys.** Alt+1 through Alt+9 (Control+1 through Control+9 on macOS) toggle the
numbered suggestions by default. The suggestion heading shows the effective
number shortcut, and any individually assigned shortcut appears on its chip.
Tab or Down from an empty field focuses the suggestions. The letter on a chip
toggles it while focus is in the strip. On macOS,
Option+number in the tag field goes to text input. Use Option+number on the
picture if Spaces uses Control+number. Some Linux window managers reserve
Alt+number. Change the suggestion shortcuts in **Keyboard shortcuts** if needed.
Page Down and Page Up show the next or previous medium and keep the current
keyboard layer; the counter reads “Medium 4 of 27” or “Medium 4 of at least 27” while
more threads are still being resolved. Ctrl+Enter (Command+Enter) adds the typed
tag and moves to the next medium. Undo is the **Undo** button or Ctrl+Z
(Command+Z); with text in the field Ctrl+Z edits that text instead. These
shortcuts are rebindable. While an input method is composing in the tag field,
it gets the keys for committing, stamping, closing or moving focus.
**Shift+Page Down** marks the shown medium and advances;
**Shift+Page Up** goes back and removes the mark from the medium it reaches.
With marks present, tag changes apply to all marked media, not an unmarked shown
medium. A tag carried by only some is under **On some**; one click gives it to
all, the next removes it from all. **Clear marks** clears the marking selection.
The **Media marked for tagging** setting bounds it (default 500, 10–5000).

**Undo.** The panel keeps a stack of changes up to the **Tag undo steps** setting
and drops older steps. The stack stays while you page, so an undo can reach a change
made on an earlier medium; it reverses exactly the media changed by that step
and the status line names it. A tag created by a step stays in your own tag list after its
undo. Closing the panel ends the stack. The favorite/rating row above the field
acts on the shown medium or all marked media. The gallery sidebar shows **Favorite**
as a heart on narrow panels and adds the label when there is room. **1** through **5** set
a rating and **0** removes it, as in Lightroom (**Shift+1** to **Shift+5** and **Shift+0** work too);
**R** opens **Rate and tag** from the normal gallery view. Inside the Tags panel,
Shift+0–5 uses the rating keys while the field is empty and the layout would type
a non-digit. Ordinary digits and letters remain available for tag names.
While tagging cards are shown, **1** to **5** choose an available card on the picture.

Enter on the picture focuses the tag field. Escape closes suggestions, clears the
draft, folds the thread section, and returns focus to the picture in successive
steps. Escape on the picture closes the Tags panel. In a queue walk, Alt+Enter (Option+Return on macOS) skips the current medium from either layer. The shortcuts
window (**F1**) shows the commands for each layer under **Tagging**.
In the gallery **Fit** now uses **Ctrl+0** (or the number pad's 0) and **1:1** the
number pad's 1, because the bare 0 and 1 belong to the rating.
Ctrl+Z undoes the newest tag, favorite or rating change made through the panel.
Tags, favorites and ratings remain distinct: adding a tag never changes a rating
or favorite by itself, and a favorite is not a tag.

**Medium, thread and source tags are different things.**
- **Medium tags** are your own tags on exact media revisions. The main list of
  the panel changes these on the shown medium or marked media, never thread tags.
- **Thread tags** mark the thread, not its media files. The **Thread** dock stays at
  the bottom of the gallery's Tags sidebar and shows tag, media and selection counts.
  When you switch from reading a thread to its gallery, open **Tags → Thread**
  to work with the thread's tags without opening a separate tag dialog.
  Click **Thread** or press Ctrl+T (Command+T) in the Tags sidebar to open the dock
  and focus **Add a thread tag** when available. Click a thread tag to remove it.
  Press Ctrl+T again to collapse the dock and return to the media tag field.
  Escape in the dock closes suggestions, clears a draft, then collapses the dock. The profile remembers
  whether the dock is expanded. Thread tags do not appear under **On this media file**.
- **Source tags** come from a source such as Danbooru. They are not your own tags;
  choosing one creates a local own tag and gives it to this medium, and Danbooru is
  not edited. **Source tags per medium** limits how many are offered.

**Open tag editor** (German: **Tag-Editor öffnen**) opens the full tag dialog for the same medium (occurrences, sorting
and long lists). When it closes, the panel reloads and shows what the dialog
changed. Outside the gallery, **Tag…** opens the small popover described above.

**Stamp.** Right-click an own-tag chip to add it to or remove it from the stamp.
The gallery panel, Media/reader/Archive popovers and Tagging page share the same
stamp for this profile, saved with its settings. Missing stamp tags come first
in suggestions, within the suggestion-chip limit. **Stamp** or Ctrl+Shift+Enter
(Command+Shift+Enter) gives all missing stamp tags to the current target. When
stamping a single medium, each tag is its own undo step.
The gallery's **Thread** dock shows the stamp and offers **Tag all media…**,
**Stamp all media** and **Select all media** for the gallery's eligible files.
**Apply stamp** uses the marked files. Ctrl+Shift+Enter (Command+Shift+Enter on
macOS) applies the stamp to those files even when the dock is collapsed. The dock
header shows the result until you move to another medium. **Undo** in the dock
reverses the batch as one step. In a tagging queue, the dock contains only thread
tags. The stamp never assigns tags automatically.

**Deutsch:** Öffne unten in der Galerie-Seitenleiste **Tags** den Bereich
**Thread** per Klick oder mit Strg+T (⌘T auf macOS). Der Kopf zeigt die Anzahl
der Thread-Tags, Medien und gegebenenfalls markierten Medien. **Thread-Tag
hinzufügen** bearbeitet den Thread. Ein Klick auf einen Thread-Tag entfernt ihn.
Erneutes Strg+T klappt den Bereich zu und bringt den Fokus ins Medien-Tag-Feld
zurück. Die Galerie merkt sich, ob der Bereich aufgeklappt war.

In der normalen Galerie bietet **Thread** für die bearbeitbaren Medien **Alle
Medien taggen…**, **Stempel auf alle Medien** und **Alle Medien auswählen**.
**Stempel setzen** wirkt auf die markierten Medien. Strg+Umschalt+Enter
(⌘⇧Enter auf macOS) stempelt diese Auswahl auch bei zugeklapptem Bereich.
Der Kopf zeigt das Ergebnis bis zum Medienwechsel. **Rückgängig** nimmt den
Stempelvorgang in einem Schritt zurück. Beim Durchgehen der Tagging-Warteschlange
enthält der Bereich **Thread** nur Thread-Tags.

The stamp holds nine tags by default; its separate size setting allows 1–18.
Lowering that size removes names from the end of the stamp, not tags from media.

### Tagging queue and settings

**Add to tagging queue** on Media, in Archive media and in the gallery saves media
for later work; it assigns no tags, favorites or ratings. **Q** is the default
shortcut for adding the current medium where that action is available. Queue
storage limits are under **Storage and limits**.

Open **Tagging** (German: **Taggen**) with its footer button right after Media (in Barebones under **More**) to see queue progress,
the shared stamp editor and entries marked **Open**, **Finished** or **Skipped**.
Open **View** (**Alt+V**) to show, place or lock the media sidebar. **Rows**
controls thumbnails in **List**. The **List / Grid** and media sidebar
buttons are available directly on the toolbar.

**Deutsch:** **Ansicht** (**Alt+V**) bietet die Medienleiste, ihre Position und
die Layoutsperre. Unter **Zeilen** schaltest du in der **Liste** die
Vorschaubilder ein oder aus. **Liste / Raster** und der Leistenknopf sind
direkt erreichbar.

**Start tagging** or **Continue tagging (no. n)** opens a gallery walk over open entries. It gives the picture room with a compact filmstrip
below it and the queue decisions in reach. The walk uses the open entries shown by the current group and filter.
Choose **Open** or **All entries** when reviewing finished or skipped entries and you want to start tagging open entries.
In a short window the filmstrip folds away and the keyboard shortcuts still work. Browsing in the walk marks nothing as finished.
Esc returns to your queue list or grid, with its filter and the selection still in that filter.

**Deutsch:** **Taggen starten** oder **Weiter taggen** öffnet die offenen Einträge mit großem Bild, kompaktem Filmstreifen und den
Entscheidungen für die Warteschlange. Der Durchgang umfasst die offenen Einträge der gewählten Gruppe und des aktiven Filters.
Wechsle von **Erledigt** oder **Übersprungen** zu **Offen** oder **Alle Einträge**, um offene Einträge zu taggen.
In niedrigen Fenstern bleibt der Filmstreifen verborgen. Die Tastenkürzel funktionieren weiter.
Esc bringt dich zur Liste oder zum Raster mit dem bisherigen Filter und den darin noch sichtbaren ausgewählten Einträgen.
In the list and grid, Enter or a double-click opens the item in the gallery. Ctrl+Enter (Command+Enter) runs **Continue here**.
Delete removes an entry, Alt+Up/Down moves it, and the context menu changes its state. **Remove finished** and
**Clear queue…** are both under **More** and change only the queue: media tags, favorites and ratings stay.
**Walk through tagging queue** in the app menu’s tools also resumes a walk. Missing
files stay in the queue and are reported rather than silently marked finished.

In a walk, the gallery opens in **tagging mode** with progress and decision
buttons. Outside the tag panel, **Ctrl+Enter** (Command+Enter) marks the medium finished
and advances to the next open one, **S** skips it and **Backspace** undoes the newest step;
undoing a queue decision returns to that medium. If there is no step, Backspace
only goes back. Inside the tag panel, typing and chip keys keep their normal
roles: Enter adds a typed tag without finishing the medium.
Ctrl+Enter adds the typed tag and finishes. Ctrl+Shift+Enter applies the stamp and
advances; an empty stamp or refused write leaves the medium open. **Space** plays/pauses
video outside the tag panel; **Shift+Space** also plays/pauses video or animation; Page Down/Page Up browse
without deciding. The next walk resumes at the last shown still-open entry.

In a focus walk, the decision strip lists the own tags added during the previous
image visit and still assigned there. **Copy tags** adds the missing tags to the
current image. One Undo takes back the tags added by that transfer. Clear media
marks before copying to the current image.

**Deutsch:** Im Fokus-Durchgang stehen bei den Entscheidungen die eigenen Tags,
die du am vorigen Bild hinzugefügt hast und die dort noch vergeben sind.
**Tags übernehmen** ergänzt die fehlenden Tags am aktuellen Bild. Einmal
**Rückgängig** nimmt die übernommenen Tags zurück. Hebe zum Übernehmen zuerst
die Medienmarkierungen auf.

**Shift+K** toggles **card mode** during a walk. Keys **1–5** choose the displayed cards
under the picture, outside the tag panel and text entry. The defaults, from left to right, are
**Back**, **Skip**, **Favorite & next**, **Stamp & next**, **Done & next**. Back
undoes; Skip leaves the item skipped; favorite, stamp, done or a configured rating
card apply their decision and advance. These keys replace ordinary gallery digit
keys only while card mode is active.

Settings → **Reading & media → Tagging** contains:

| Setting | Default | Allowed |
| --- | --- | --- |
| Stamp: tags it holds | 9 | 1 to 18 |
| Tagging queue: media per walk | 200 | 10 to 5000 |
| Tagging queue: decisions to take back | 20 | 1 to 100 |
| Cards in the card mode | 5 | 2 to 5 |

**Start walks in the card mode** is off by default; Shift+K also saves that preference.
**Decision cards** assigns the five slots: Back, Skip, Done, Favorite, Stamp or a
rating of 1–5. Choosing an action already in another slot swaps the two; the count
shows only the first configured slots. Card count and choices apply from the next
walk. Saving a smaller walk size does not remove queue entries.

**Tagging queue: decisions to take back** is an in-memory, newest-first history
of finish and skip decisions. Lowering it forgets older history but does not change
the queue. If an entry is removed from the queue during a walk, **Undo** skips
that decision and takes back the newest decision whose entry is still present.

**Deutsch:** Unter **Einstellungen → Lesen & Medien → Tagging** legt
**Tagging-Warteschlange: rücknehmbare Entscheidungen** fest, wie viele
Entscheidungen eines Durchgangs (Abschließen oder Überspringen) **Rückgängig**
zurücknehmen kann (Standard 20, 1–100). Eine kleinere Zahl vergisst ältere
Schritte, ohne die Warteschlange zu ändern. Wird ein Eintrag während des
Durchgangs aus der Warteschlange entfernt, nimmt **Rückgängig** die neueste
noch vorhandene Entscheidung zurück.

<!-- RELEASE-GALLERY-1.2.0:START:help-tagging -->
<!--
<table>
  <tr><th>Tagging (English)</th><th>Tagging (Deutsch)</th></tr>
  <tr>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/tagging-en-dark.png"><img src="../Assets/screenshots/1.2.0/tagging-en-light.png" alt="MeowChan 1.2.0 — Tagging queue and quick-tag panel (English)"></picture></td>
    <td><picture><source media="(prefers-color-scheme: dark)" srcset="../Assets/screenshots/1.2.0/tagging-de-dark.png"><img src="../Assets/screenshots/1.2.0/tagging-de-light.png" alt="MeowChan 1.2.0 — Tagging-Warteschlange und Schnell-Tagging (Deutsch)"></picture></td>
  </tr>
</table>
-->
<!-- RELEASE-GALLERY-1.2.0:END -->

### Several files in a thread's media tab

In a thread's media tab you select several files as on the Media page: Ctrl/Cmd+click
adds a file, Shift+click or Shift with the arrow keys selects a range, Ctrl/Cmd+A
selects all, Escape clears the selection. A status line says how many files are
selected.

With two or more files selected, **Tag together…**, **Selection as gallery**,
**Export originals** and **Clear selection** act on all of them. Every other
command still acts on exactly the file you clicked, and the gallery opens at it.
The context menu acts on the focused file; only its selection actions act on all
selected files.

### Favorites and original-file export

Use the heart on reader attachments, saved-media items or the gallery to mark a
saved original. Favorites persist in the profile and identify that exact media
revision; a later replacement does not inherit the mark. **Favorites only** filters
thread media. **Show favorites** opens a searchable overview scoped to the current
thread, selected threads, matching threads or all favorites. Missing originals
remain identified as unavailable.

In **Media**, hold the left mouse button on a tile’s image and drag it to an
application that accepts files. MeowChan offers a copy of the verified local
original for that occurrence. This also works for an original in a linked
folder while the folder is available. If the file or destination is unavailable,
refresh Media or use **Export original** if offered.

Halte in **Medien** die linke Maustaste auf dem Bild einer Kachel gedrückt und
ziehe es in eine Anwendung, die Dateien annimmt. MeowChan bietet eine Kopie
des geprüften lokalen Originals dieser Fundstelle an. Das gilt auch für eine
Datei in einem erreichbaren verknüpften Ordner. Ist die Datei oder das Ziel
nicht verfügbar, aktualisiere Medien oder wähle, falls angeboten,
**Original exportieren**.

Choose **Export original** for one item, or **Export favorite originals** for the
favorites in the chosen scope. Choose a local destination folder and start the
copy. It uses verified saved originals and fetches nothing remotely. Files are
organized by source, board and thread; existing files are not overwritten. The
result reports copied, already-existing, missing, failed and cancelled items.
This copies media files; use HTML export below when you want posts and a browser
reading interface too.

For protected Booru favorites, exports to another drive (such as a USB stick)
use a hidden temporary file. If MeowChan is forcibly stopped while the file is
being copied or before the final rename, the file can remain on the drive until
the next start or favorite export. Cleanup needs the drive at the same path.

**Deutsch:** Beim Export geschützter Booru-Favoriten auf ein anderes Laufwerk
(etwa einen USB-Stick) wird eine versteckte temporäre Datei verwendet. Wird
MeowChan während des Kopierens oder vor dem endgültigen Umbenennen hart beendet,
kann sie bis zum nächsten Start oder Favoritenexport auf dem Laufwerk bleiben.
Zum Aufräumen muss das Laufwerk unter demselben Pfad erreichbar sein.

### Media ratings

On **Media**, select one tile. Beside its stars in the preview sidebar, use
**Color label** to choose red, yellow, green or blue, or **Remove label** to
clear it. In a narrow window, open the tile’s context menu and choose **Rate
and tag…** to reach the same control beside the stars. The label belongs to
that saved media revision. Open **Filters → Color label** to find matching
media. **All media** includes unlabeled media. You can combine a color with a
minimum star rating.

**Deutsch:** Wähle in **Medien** eine Kachel. Neben den Sternen in der
Vorschau-Seitenleiste kannst du unter **Farblabel** Rot, Gelb, Grün oder Blau
vergeben oder **Farblabel entfernen** wählen. Im schmalen Fenster öffnest du
das Kontextmenü der Kachel und wählst **Bewerten und taggen…**. Auch dort
findest du das Farblabel neben den Sternen. Das Label gehört zur gewählten
Medienrevision. Unter **Filter → Farblabel** findest du die passenden Medien.
**Alle Medien** schließt Medien ohne Label ein. Du kannst die Farbe mit einer
Mindestbewertung kombinieren.

In 1.0, choose **Edit rating…** on a saved reader attachment, selected Archive
medium or the gallery. Choose a whole value from 1 to 5: clicking saves it;
with the keyboard, arrows choose and Enter saves. Escape closes without saving
a pending keyboard choice. **Remove rating** returns the item to **Unrated**.
The rating persists for that exact saved revision and is independent of its
[favorite mark](#favorites-and-original-file-export); a replacement revision does
not inherit it.

In a thread's Archive media view, **Rating filter** offers **All ratings**,
**Unrated** or **At least 1** through **At least 5**. A rating change can remove an
item from that filtered view. This filters media within the thread, separately
from the thread search above. Ratings do not alter saved files or download rules.
Open **Manage tags… → Manage saved ratings…** to inspect stored entries and
remove an individual rating, including one whose original is no longer available.
In the archive, the **Saved media** tab shows the thread's attachment count.
Select media to open them in the gallery or rate and tag them. The other selection
actions move under **More** as space runs out.

Unter **Tags verwalten… → Gespeicherte Bewertungen verwalten…** kannst du
auch Bewertungen zu nicht mehr verfügbaren Originalen entfernen. Im Archiv steht
die Anzahl der Thread-Anhänge am Tab **Gespeicherte Medien**. Bei einer Auswahl
führt die Leiste zur Galerie und zum Bewerten und Taggen. Bei wenig Platz findest
du die weiteren Auswahlaktionen unter **Mehr**.

### Tag kinds, parent tags and saved filters

**English:** Your own tags can have a **kind**: Artist, Character, Work / series,
General or Meta (a tag without a known kind is **Unassigned**, not General).
Kinds come from **Preview tag adoption…**, which you can open for the source tags
of a Booru medium and for tagger suggestions: mark source tags, review the
**Private target**, and choose **Add as private tags**, **Reject proposal** or
**Undo review**. Nothing is written before you confirm; unknown, synthetic or
contradictory categories never become kinds, and a tagger's rating never changes
your stars. Existing tags are not reclassified.

In **Manage own tags**, choose **Parents of …** to add or remove **parent tags**
(several are allowed; cycles are refused) and open **Artist overview…** for the
artists in your library, each with its media count and whether it is **Private** or
**Reported by source**. In the Reader tag bar, a tag chip filters the archive when
you click its name and is removed with the ×; **Undo** appears in the bar.
**Often used:** shows suggestions (**Quick tag suggestions**, default 8, range
0–24), and **Only tags of this thread** limits **Manage own tags** to the current
thread.

On the media page, type `kind:artist` (or another kind) to filter by your own tag
kind and `booru-artist:Name` (also `booru-character:`, `booru-copyright:`,
`booru-general:`, `booru-meta:`) to filter by the category a Booru reported; a
leading `-` excludes. Use **Saved filters** to keep the current filter by name
(**Saved media filter limit**, default 128, range 8–1,024); applying a saved filter
evaluates it again against the current library. The settings **Custom tag kind
limit** (default 16, range 1–128) and **Parent tags per tag** (default 8, range
1–64) are under **Settings → Storage and limits**. The first change of a kind or
parent link writes a newer tag file format and keeps a backup of the old file
(`private-tags.before-v5.bak`, `private-tags.before-v6.bak`); a profile with that
file cannot go back to 1.1.3 without a backup made before the upgrade.

**Deutsch:** Deine eigenen Tags können eine **Art** haben: Urheber, Figur, Werk /
Serie, Allgemein oder Meta (ein Tag ohne bekannte Art ist **Nicht zugeordnet**, nicht
Allgemein). Arten entstehen über **Tag-Übernahme prüfen…**, die du für die Quelltags
eines Booru-Mediums und für Tagger-Vorschläge öffnen kannst: Markiere Quelltags,
prüfe das **Private Ziel** und wähle **Als private Tags hinzufügen**, **Vorschlag
ablehnen** oder **Prüfung rückgängig machen**. Vor deiner Bestätigung wird nichts
geschrieben; unbekannte, synthetische oder widersprüchliche Kategorien werden nie zu
Arten, und die Bewertung eines Taggers ändert nie deine Sterne. Vorhandene Tags
werden nicht umklassifiziert.

In **Eigene Tags verwalten** fügst du unter **Übergeordnete Tags für …** übergeordnete
Tags hinzu oder entfernst sie (mehrere sind erlaubt; Zyklen werden abgelehnt) und
öffnest die **Urheber-Übersicht…** mit den Urhebern deiner Bibliothek, jeweils mit
Medienzahl und Herkunft **Privat** oder **Von Quelle gemeldet**. In der Tag-Leiste des
Readers filtert ein Klick auf den Namen eines Chips das Archiv, das × entfernt ihn,
und **Rückgängig** erscheint in der Leiste. **Oft genutzt:** zeigt Vorschläge
(**Tag-Schnellvorschläge**, Standard 8, Bereich 0–24), und **Nur Tags dieses Threads**
beschränkt **Eigene Tags verwalten** auf den aktuellen Thread.

Auf der Medienseite filterst du mit `kind:artist` (oder einer anderen Art) nach der Art
deiner eigenen Tags und mit `booru-artist:Name` (auch `booru-character:`,
`booru-copyright:`, `booru-general:`, `booru-meta:`) nach der Kategorie, die ein Booru
gemeldet hat; ein vorangestelltes `-` schließt aus. Mit **Gespeicherte Filter**
behältst du den aktuellen Filter unter einem Namen (**Grenze für gespeicherte
Medienfilter**, Standard 128, Bereich 8–1.024); ein gespeicherter Filter wird beim
Anwenden neu gegen die aktuelle Bibliothek ausgewertet. Die Einstellungen **Grenze
für eigene Tag-Arten** (Standard 16, Bereich 1–128) und **Übergeordnete Tags je Tag**
(Standard 8, Bereich 1–64) stehen unter **Einstellungen → Speicher und Grenzen**. Die
erste Änderung einer Art oder Verknüpfung schreibt ein neueres Format der Tag-Datei
und behält eine Sicherung der alten Datei (`private-tags.before-v5.bak`,
`private-tags.before-v6.bak`); mit dieser Datei kann ein Profil nur mit einer vor dem
Upgrade angelegten Sicherung zu 1.1.3 zurück.

### Mark for deletion

**English:** Choose **Mark for deletion** in the context menu of a single locally
saved original in the **Gallery** or the media library. The mark means "review
later": nothing is deleted, moved or hidden, and the file stays saved. Choose
**Remove deletion mark** to undo it. A **Marked for deletion** badge appears on
library tiles and in the gallery filmstrip, and **Marked only** in the media
library filter shows just the marked media so you can review or unmark them. The
mark follows the file by its thread, medium and checksum, survives restarts and is
part of profile backups. It is not offered for several selected files, preview-only
entries, missing files or media folders, and Booru media that are hidden by your
content rules never show up. The limits **Deletion marks** (default 4,096, range
256–100,000) and **Deletion marks file size (MiB)** (default 2, range 1–32) are under
**Settings → Storage and limits**; lowering them keeps existing marks.

**Deutsch:** Wähle **Zum Löschen vormerken** im Kontextmenü eines einzelnen lokal
gespeicherten Originals in der **Galerie** oder der Medienbibliothek. Die
Vormerkung heißt „später prüfen“: Nichts wird gelöscht, verschoben oder
ausgeblendet, die Datei bleibt gespeichert. **Löschvormerkung aufheben** macht sie
rückgängig. Ein Abzeichen **Zum Löschen vorgemerkt** erscheint auf Kacheln der
Bibliothek und im Filmstreifen der Galerie, und **Nur vorgemerkte** im Filter der
Medienbibliothek zeigt nur die vorgemerkten Medien, damit du sie prüfen oder die
Vormerkung aufheben kannst. Die Vormerkung folgt der Datei über Thread, Medium und
Prüfsumme, übersteht Neustarts und ist Teil von Profilsicherungen. Sie wird nicht
für mehrere ausgewählte Dateien, reine Vorschauen, fehlende Dateien oder
Medienordner angeboten, und durch deine Inhaltsregeln ausgeblendete Booru-Medien
erscheinen nie. Die Grenzen **Löschvormerkungen** (Standard 4.096, Bereich
256–100.000) und **Dateigröße der Löschvormerkungen (MiB)** (Standard 2, Bereich
1–32) stehen unter **Einstellungen → Speicher und Grenzen**; Absenken behält
vorhandene Vormerkungen.

### Drag and drop, color picker and system notifications

**English:** **Drag and drop.** Drop files or folders on MeowChan to start the
import dialog (up to **Import: files per batch**, default 2,000, range 1–20,000),
drop thread links to add the threads, or drop link files (`.url`, `.webloc`,
`.desktop`, `.txt`; **Dropped link file size limit**, default 256 KiB). Drag a media
tile into a file manager to copy the original there (never a move). Hold **Shift**
while dragging a tile onto the album target to choose an album, or onto **Check in
a collection…** for a read-only comparison with your saved filters. You can also
drag your own tag chips onto tiles and reorder the tagging queue and album members.
Importing by drop does not apply in the Booru workspace.

**Color picker.** Accent and theme colors use a picker with spectrum, palette,
components (hex, RGB, HSV) and a live contrast check against the background (text
needs 4.5 : 1); a color that is too weak cannot be applied.

**Notifications.** In-app notifications default to **Important only** for each
category. In **Settings → Notifications**, choose **Include successes** or **All**
to see more. System notifications for finished downloads, imports and exports
are opt-in. By default they appear only while MeowChan is in the background,
with a minimum interval of 10 minutes (1–120) and quiet hours off
(22:00–07:00 when enabled). Clicking brings the window forward. If the system
cannot show the notification, MeowChan uses an in-app notification.

**Deutsch:** **Drag & Drop.** Lege Dateien oder Ordner auf MeowChan, um den
Importdialog zu starten (bis **Import: Dateien je Stapel**, Standard 2.000, Bereich
1–20.000), lege Thread-Links ab, um die Threads hinzuzufügen, oder Linkdateien
(`.url`, `.webloc`, `.desktop`, `.txt`; **Größenlimit abgelegter Linkdateien**,
Standard 256 KiB). Ziehe eine Medienkachel in einen Dateimanager, um das Original
dorthin zu kopieren (nie zu verschieben). Halte beim Ziehen einer Kachel **Umschalt**
gedrückt und lege sie auf das Album-Ziel, um ein Album zu wählen, oder auf **In
Sammlung prüfen…** für einen nur lesenden Abgleich mit deinen gespeicherten Filtern.
Du kannst auch eigene Tag-Chips auf Kacheln ziehen und die Tagging-Warteschlange und
Albummitglieder umsortieren. Der Import per Drop gilt nicht im Booru-Arbeitsbereich.

**Farbwähler.** Akzent- und Theme-Farben nutzen einen Farbwähler mit Spektrum,
Palette, Komponenten (Hex, RGB, HSV) und einer Live-Kontrastprüfung gegen den
Hintergrund (Text braucht 4,5 : 1); eine zu schwache Farbe lässt sich nicht
übernehmen.

**Benachrichtigungen.** Meldungen im Fenster stehen je Kategorie auf
**Nur Wichtiges**. Unter **Einstellungen → Benachrichtigungen** kannst du
**Auch Erfolge** oder **Alles** wählen. Systembenachrichtigungen für fertige
Downloads, Importe und Exporte lassen sich einzeln einschalten. Standardmäßig
erscheinen sie nur im Hintergrund, mit mindestens 10 Minuten Abstand (1–120)
und ausgeschalteten Ruhezeiten (aktiviert von 22:00 bis 07:00). Ein Klick holt
das Fenster nach vorn. Kann das System die Meldung nicht anzeigen, verwendet
MeowChan eine Meldung im Fenster.

### Find similar photos

**English:** Right-click any locally saved original photo in **Media**
or the **Gallery** (including the filmstrip and context menus) and choose
**Find similar…** (**Alt+S**, **⌃⌘S** on macOS). The action is available for
single locally saved original photos — animated images, preview-only entries,
missing files and multi-selections are excluded. Saved videos take part only when
**Include saved video poster images** is on (off by default): MeowChan then uses
only poster images that already exist in the cache, never decodes a video and
skips videos without a poster. The window shows how many videos with a poster
image are indexed, and **Compare** opens a match next to your photo.

The non-modal **Similar photos** window compares verified 64-bit perceptual DCT
hashes (`photo-dct-v1`) offline and ranks matches by smallest Hamming bit
distance. Each row shows the bit distance, similarity percentage and grouped
occurrence count, with actions to **Open in gallery** or jump to the thread,
plus live index progress (`x of y photos indexed`).

The **Local photo similarity index** is **off by default**. Use **Enable the
local photo similarity index** in the Similar photos window to start searching
there. **Open settings…** closes the window and takes you to the switch under
**Settings → Storage and limits → Archive, media index & export history**.
Derived hashes are stored in a disposable per-profile SQLite cache
(`<profile>/media-phash.db`) created only after opt-in; original files and
manifests are never modified. Eight tuning settings sit beside the switch (see
[Performance, photo similarity and plugin worker limits](#performance-photo-similarity-and-plugin-worker-limits)):
maximum bit distance (default 8 bits, range 0–64), maximum results (default
100, range 1–500), background CPU target (default 50%, range 5–100%),
concurrent indexing jobs (default 1, range 1–2), maximum file size (default
32 MiB, range 1–64), maximum source resolution (default 24 MP, range 1–40),
decoder buffer budget (default 32 MiB, range 8–128) and index cache limit
(default 64 MiB, range 8–512).

Background indexing shares the **64 MiB/min** media-folder read budget,
respects the tray pause profile, and yields to user activity and foreground
gallery decodes. Booru content rules and preview privacy (`Show` / `Blur` /
`Hide`) are enforced before and after verification and decoding: a cached hash
never bypasses content rules, and any change to content rules, blacklist,
ratings or a held Booru page immediately cancels running searches/decodes and
withdraws displayed results and the source filename from the window title.

**Deutsch:** Klicke bei einem lokal gespeicherten Originalfoto unter
**Medien** oder in der **Galerie** (einschließlich Filmstreifen und
Kontextmenüs) mit der rechten Maustaste und wähle **Ähnliche finden…**
(**Alt+S**, **⌃⌘S** unter macOS). Die Aktion steht für einzelne lokal
gespeicherte Originalfotos zur Verfügung – Animationen, reine Vorschauen,
fehlende Dateien und Mehrfachauswahlen sind ausgeschlossen. Gespeicherte Videos
nehmen nur teil, wenn **Gespeicherte Video-Posterbilder einbeziehen** an ist
(standardmäßig aus): MeowChan nutzt dann nur Posterbilder, die schon im Cache
liegen, dekodiert nie ein Video und überspringt Videos ohne Posterbild. Das
Fenster zeigt, wie viele Videos mit Posterbild indiziert sind, und
**Vergleichen** öffnet einen Treffer neben deinem Foto.

Das nicht-modale Fenster **Ähnliche Fotos** vergleicht geprüfte
64-Bit-Wahrnehmungs-Hashes (`photo-dct-v1`) offline und sortiert Treffer nach
dem kleinsten Hamming-Bit-Abstand. Jede Zeile nennt Abstand, Ähnlichkeit in
Prozent und die gebündelten Fundstellen, öffnet Treffer auf Wunsch in der
Galerie oder im Thread und zeigt den laufenden Indexfortschritt (*x von y Fotos
indiziert*).

Der **Lokale Foto-Ähnlichkeitsindex** ist **standardmäßig aus**. Mit **Lokalen
Foto-Ähnlichkeitsindex einschalten** startest du die Suche direkt im Dialog.
**Einstellungen öffnen…** schließt den Dialog und springt zum Schalter unter
**Einstellungen → Speicher und Grenzen → Archiv, Medienindex & Exporthistorie**.
Abgeleitete Hashes liegen in einem wegwerfbaren Cache je Profil
(`<Profil>/media-phash.db`), der erst nach Aktivierung entsteht; Originale und
Manifeste bleiben unverändert. Die Hintergrund-Indizierung teilt sich das
Lesebudget von **64 MiB/min** mit dem Medienordner-Hashing, folgt dem
Tray-Pausenprofil und tritt bei Nutzeraktivität und Galerie-Decodes zurück.
Booru-Inhaltsregeln und Vorschauschutz (`Anzeigen` / `Weichzeichnen` /
`Ausblenden`) gelten durchgehend: Ein Cachetreffer umgeht keine Inhaltsregel,
und jede Regel- oder Bewertungsänderung sowie eine gehaltene Booru-Seite bricht
laufende Suchen und Decodes sofort ab und zieht angezeigte Treffer samt
Quelldateiname im Fenstertitel zurück.

### Saving a video frame

In the gallery, **Save frame as image** (German: **Einzelbild speichern**,
Shift+S) saves the displayed video frame as a PNG. On first use you choose a
folder for saved video frames. MeowChan remembers this dedicated folder, not the
archive export folder; if it no longer exists, or matches the remembered export
folder, you are asked again. You may explicitly select the export folder for
this save, but it is not remembered as the frames folder. Cancel saves nothing.
Existing files are never overwritten; a free numbered name is used instead.
The file is named after the video and the playback position. The command is
available only while a video is shown and ready, and it sits under **More** in
every work view. A notice **Frame saved** (German: **Einzelbild gespeichert**)
names the file; if nothing could be saved, a warning says so.
The frames folder can be changed or cleared any time under **Settings → Reading
and media** (German: **Einstellungen → Lesen und Medien**) with **Browse…** and
**Reset**.

Deutsch: Das Standbild eines Videos speichert die Galerie als PNG in einem beim
ersten Mal gewählten Ordner. Der eigene Standbildordner wird gemerkt; der
Exportordner wird nie stillschweigend übernommen. Ist der gemerkte Ordner nicht
mehr vorhanden oder inzwischen der Exportordner, wird erneut gefragt. Ein
bewusst gewählter Exportordner gilt nur für diesen Speichervorgang. Abbrechen
speichert nichts; vorhandene Dateien werden nie überschrieben. Der Dateiname
nennt das Video und die Abspielposition. Der Befehl ist nur verfügbar, solange
ein Video angezeigt wird und bereit ist, und steht in jeder Arbeitsansicht unter
**Mehr**. Eine Meldung nennt die gespeicherte Datei; scheitert das Speichern,
warnt eine Meldung. Der Standbildordner lässt sich jederzeit unter
**Einstellungen → Lesen und Medien** mit **Durchsuchen…** wählen oder mit
**Zurücksetzen** leeren.

### Local video

Video attachments in captured posts can show an offline
still preview generated from the verified saved video. These previews are reused
across restarts without fetching remote thumbnails. If a preview cannot be made,
the original stays available to open in the gallery. Reader playback is optional
as described under [inline video](#reader-media-sidebar-and-inline-video).
Preview generation needs a working
local VLC backend too.

The gallery includes a bounded LibVLC player for local video, including WebM.
Use its compact transport strip for **Play/Pause**, seeking, mute, volume and
repeat. In 1.0.2 the chosen repeat mode is retained as described above. At narrow widths the controls use
two rows. Audio controls show why they are unavailable when there is no track or
usable output. In 1.0.2, Left/Right on the gallery timeline or
volume control uses the effective previous/next-media bindings; Up/Down adjusts
available video volume. Timeline keyboard seeking is disabled; mouse seeking and
volume remain available and preserve Playing/Paused. Other native controls and
Reader arrows keep their own roles.

In the video transport, **A** sets the start of an A–B loop, a second press sets
its end and a third clears it. The endpoints must be at least 0.2 seconds apart.
**Shift+.** advances one frame, and **,** and **.** jump back and forward by the seek step (default 5 seconds, 1–60). Hover over the speaker for the volume slider; the wheel
changes volume by five percentage points. Right-click the speed for choices from
0.25× to 4×. The transport’s More menu includes speed, audio tracks when there are
several, saving a frame, repeat and rotation. These controls affect playback/view,
not the original file.

**New in 1.2.0:** **Hardware video decoding** under **Settings → Reading & media →
Gallery & playback** is **Automatic** by default: VLC uses the GPU when possible.
If a video does not start properly with it (decoder error, no first frame, or only
black frames while the CPU shows a picture), MeowChan restarts that video on the
CPU and keeps the CPU for that file and codec for the rest of the session. **Off**
always decodes on the CPU. A change applies when the next video opens. If the
previous session ended during playback with automatic hardware decoding, the next
session decodes on the CPU and says so once; the setting itself stays unchanged.
Still previews and timeline previews always decode on the CPU.

**Neu in 1.2.0:** **Hardware-Videodekodierung** unter **Einstellungen → Lesen &
Medien → Galerie & Wiedergabe** steht standardmäßig auf **Automatisch**: VLC nutzt
nach Möglichkeit die GPU. Startet ein Video damit nicht richtig (Decoderfehler,
kein erstes Bild oder nur schwarze Bilder, während die CPU ein Bild zeigt), startet
MeowChan dieses Video auf der CPU neu und bleibt für diese Datei und diesen Codec
bis zum Ende der Sitzung bei der CPU. **Aus** dekodiert immer auf der CPU. Eine
Änderung gilt ab dem nächsten geöffneten Video. Endete die vorige Sitzung während
einer Wiedergabe mit automatischer Hardware-Dekodierung, dekodiert die nächste
Sitzung auf der CPU und weist einmal darauf hin; die Einstellung selbst bleibt
unverändert. Standbild- und Zeitleistenvorschauen dekodieren immer auf der CPU.

Linux uses either the selected private bundled VLC or the supported system VLC
runtime, checked before startup as described above. Windows/macOS use official
VideoLAN native assets. All desktop variants include .NET; bundled Linux archives
and AppImages also include VLC. Individual decode failures remain per-file errors. See the [platform record](platform-support.md) for native package/playback
evidence and limits; audio, GPU and other OS coverage must be assessed there.

### Read-only media folders

Under Settings › **Storage and limits** › **Media folders** (German: Einstellungen ›
**Speicher und Grenzen** › **Medienordner**), choose **Add folder…** to add a media
folder without copying it. The settings search finds the group as well; the
Plugins page only points there. MeowChan only reads it: it never writes, moves or renames files there.
Its images/videos appear on Media under **Folders**. Choose whether to include
subfolders; folder links are not followed. Profile/download folders and overlapping
added folders are refused. Rename changes only the name shown in MeowChan.

A directory scan only lists eligible images and videos with their path, size,
modification time and media kind; it does not open or hash the files. Media tiles
and sound checks also never read a folder file in full just to learn its identity,
so a file that has not been read yet may have no preview until the gallery, an
explicit action or background work reads it. Exact content is recorded lazily as
SHA-256: opening a file in the gallery reads it within the automatic size limit,
while favoriting, rating or tagging may explicitly read even a larger file.
Background hashing reads eligible local files only while idle and pauses while you
work. **Pause reading** pauses that background work; **Look through again** checks
for new, changed and missing files. Cloud placeholders are listed, but background
hashing never reads an online-only placeholder because that could start a download;
the gallery or an explicit user action may try to read it. Limits for folders,
files, background reading and the catalog are under **Storage and limits → Folders**.
The profile’s `folder-sources.db` keeps the folder catalog; own tags, favorites and
ratings stay in the profile, not in the source files. If the folder catalog is full,
remove a folder to make catalog space available. Removing a folder leaves its files
alone and keeps saved tags, favorites and ratings as unavailable-file records.

**Deutsch:** Ein Ordnerdurchlauf listet geeignete Bilder und Videos nur mit Pfad,
Größe, Änderungszeit und Medienart; er öffnet und hasht die Dateien nicht. Kacheln
und Soundprüfung lesen eine Ordnerdatei ebenfalls nie vollständig nur für ihre
Identität. Eine noch nicht gelesene Datei kann deshalb zunächst ohne Vorschau
bleiben, bis Hintergrundarbeit, Galerie oder eine ausdrückliche Aktion sie gelesen
hat. Der genaue Inhalt wird bei Bedarf als SHA-256 erfasst: Beim Öffnen in der
Galerie gilt die automatische Größenbegrenzung; Favorisieren, Bewerten oder Taggen
kann auch eine größere Datei ausdrücklich lesen. Im Hintergrund werden nur geeignete
lokale Dateien gelesen, solange du nichts tust; **Lesen pausieren** hält diese Arbeit
an. Cloud-Platzhalter werden angezeigt, aber im Hintergrund nie gelesen, weil das
einen Download auslösen könnte; Galerie oder ausdrückliche Benutzeraktion dürfen
den Leseversuch machen. Die Grenzen stehen unter **Einstellungen → Speicher und
Grenzen → Ordner**. Ist der Ordnerkatalog voll, kannst du einen Ordner entfernen,
um Katalogplatz freizugeben. Tags, Favoriten und Bewertungen bleiben im Profil;
Entfernen lässt die Quelldateien unverändert und bewahrt diese Angaben als nicht
verfügbare Dateieinträge.

If a folder file changes after tagging, its tags stay with the previous exact
version. Selecting it on Media shows a hint; **All occurrences…** opens details
with **Copy tags from the previous version**. After confirmation, MeowChan verifies
the current file and copies the tags without removing them from the old version.
The offered **Undo** removes only the tags added by this copy from the new version.

### Profiles in separate windows

App menu **⋯ → Profile → New profile…** creates another profile with its own
settings, archive, tags, favorites and download folder in a separate window;
this window stays open. **Switch profile…** lists known profiles and opens the
chosen one rather than replacing this window’s data. An already open profile is
not started twice. **Open profile folder** opens the current profile’s folder.
You can also start one with `MeowChan --profile <folder>`.

A new profile can optionally receive an existing media folder. The dialog checks
the path and explains unsuitable choices without creating the folder. A valid
choice is added as a read-only folder source on the new window’s first start.
If adding it fails there, the new window still starts and explains the refusal.
The shared list of known profiles is outside the profiles and contains folder
references; removing a list entry deletes neither the profile nor its media.

Rows in **Switch profile…** appear immediately with **Checking…**. Their folder
state is filled in asynchronously; each folder gets up to two seconds to answer.
A folder that does not answer within that window is shown as **Status unknown: the
folder does not answer**. While a row is still being checked or its status is
unknown, **Open** is disabled; only a confirmed usable folder can be opened.

**Deutsch:** Im Dialog **Profil wechseln…** erscheinen die Zeilen sofort mit
**Wird geprüft…**. Der Zustand des Ordners wird danach asynchron nachgetragen; je
Ordner wird bis zu zwei Sekunden auf eine Antwort gewartet. Antwortet er bis dahin
nicht, steht dort **Status unbekannt: Der Ordner antwortet nicht**. Solange geprüft
wird oder der Status unbekannt ist, bleibt **Öffnen** deaktiviert; öffnen lässt sich
nur ein bestätigter nutzbarer Ordner.

## Missing media and finished threads

For a thread download, MeowChan can copy an original already verified for
another thread in the same profile when the requested file has a confirmed
SHA-256. This can restore a missing 4chan or 8kun original whose exact
revision was saved before. The destination gets its own file. If the identity
or local copy cannot be verified, the normal download runs. No setup is needed.

MeowChan kann für einen Thread ein bereits geprüftes Original aus einem
anderen Thread desselben Profils kopieren, wenn die angeforderte Datei durch
SHA-256 belegt ist. So kann etwa ein fehlendes Original eines 4chan- oder
8kun-Threads wiederbeschafft werden, dessen genaue Revision früher gespeichert
wurde. Am Ziel entsteht eine eigene Datei. Lässt sich die Identität oder die
lokale Kopie nicht bestätigen, läuft der gewöhnliche Download. Die
Wiederverwendung erfolgt automatisch.

**New in 1.1.0:** Download rows reuse known locally saved thread
titles on restart without waiting for the source website. When a thread truly
has no title, a short cleaned opening-post excerpt is shown; without available
content, its source/board/thread identity is used. Capture-off watches retain
observed real titles without enabling full-post capture. Legacy ambiguous text
such as a genuine title named “Unknown” is not deleted based on its spelling.

Full Pause applies globally to source checks, media transfers and manual retries.
It waits for active cancellation before reporting a settled pause. Verified files
remain saved. Resume requeues interrupted transfers and can reuse an eligible
partial already recorded in the work journal. Requested pause cancellation is
not a failure or new retry attempt. Pause does not reset failure history or
extend a terminal deadline.

**New in 1.2.0:** When a temporary network or server error interrupts a watched
thread or board's media download, MeowChan can keep the partial file in the
target folder and record its receipt in the work journal. An eligible partial
can be reused after Pause or after restarting MeowChan. The receipt requires a
known length and a strong ETag or reliable Last-Modified date. The retry requests
the missing bytes with HTTP `Range` and `If-Range`. MeowChan appends them only
when the server answers with a matching `206 Partial Content` for the expected
offset and total length. On `200` or a mismatch it downloads from the beginning.
Size and checksum checks cover the complete file before publication. A temporary
failure with additional reusable bytes leaves the retry count unchanged. A
failure without reusable progress follows the usual retry policy. Removing the
watch, a 404 or a terminal failure ends reuse of the partial. Media with an image
filter or an expected MIME type always download from the beginning.

**Neu in 1.2.0:** Bricht der Mediendownload eines beobachteten Threads oder Boards
wegen eines vorübergehenden Netzwerk- oder Serverfehlers ab, kann MeowChan die
Teildatei im Zielordner behalten und im Download-Journal vermerken. Eine
geeignete Teildatei kann nach einer Pause oder einem Neustart weiterverwendet
werden. Dafür braucht MeowChan eine bekannte Länge und einen starken ETag oder
ein verlässliches Last-Modified-Datum. Der Wiederholversuch fordert per HTTP
`Range` und `If-Range` die fehlenden Bytes an. MeowChan hängt sie nur an, wenn
der Server mit einem passenden `206 Partial Content` für den erwarteten
Startpunkt und die erwartete Gesamtlänge antwortet. Bei `200` oder einer
Abweichung beginnt der Download von vorn. Größen- und Prüfsummenkontrollen
erfassen vor der Veröffentlichung die vollständige Datei. Liefert ein Versuch
vor einem vorübergehenden Fehler weitere wiederverwendbare Bytes, bleibt der
Wiederholzähler unverändert. Ohne solchen Fortschritt gelten die üblichen
Wiederholregeln. Wird die Beobachtung entfernt, antwortet der Server mit 404
oder endet der Download mit einem endgültigen Fehler, wird die Teildatei nicht
weiterverwendet. Medien mit Bildfilter oder erwartetem MIME-Typ werden immer
von vorn geladen.

A media 404 pauses automatic retry for **15, 30, 60, 120, then 240 minutes** after
successive failures; subsequent pauses remain at least 240 minutes. The displayed
time is the earliest eligibility, not a guaranteed start: pause, queue capacity,
source limits and server cooldowns can delay it. Desktop work state survives a
restart. Ordinary **Check now** respects these pauses.

**Retry missing media** grants one outer attempt per selected missing item, not a
fresh automatic retry series. Repeated clicks coalesce. Pause, source limits and
`Retry-After` still apply. A successful verified save or genuinely new revision
resets failure history; a changed URL alone does not.

Once the source reports archived or its thread endpoint reports not found,
MeowChan enters a follow-up period. Automatic missing-404 attempts stop **12 hours
after the first durably recorded source end**. Restart, pause and manual retry do
not extend this period. Active transfers can finish. A thread can finish with
missing 404 media, which remain explained in Archive. Other exhausted failures,
post-capture or storage errors require intervention rather than claiming success.
A crash before the first end timestamp is committed cannot recover that lost time.

A manual media retry after completion repairs known media without restarting
source monitoring. Explicitly adding the thread again starts a new watch generation.
Removing monitoring retains captured posts and saved files. Disabling **Save URLs
on exit** prevents automatic watch restoration from both the URL list and retained
work state; it does not erase the archive.

## Importing your own files

You can bring your own files into your media library. Choose **Import files…** from
the menu or drop files and folders onto the window. In the dialog you collect the
selection with **Add files…** and **Add folder…**; **Include subfolders** and **Also
other files (PDF, ZIP, audio)** widen it. Other files are kept without a preview.

To bring in a video from a supported public link instead of a local file, use
[Import a public video link](#import-a-public-video-link) in Downloads.

MeowChan first looks through the selection and checks every file by SHA-256. The
list shows for each file whether it is new, already there, selected twice, not
supported, an other file that is switched off, too large, not readable or skipped (a
link, or already inside the download folder). When not all media could be read, the
dialog says that the duplicate check is incomplete. **Stop check** only stops the
looking through.

Give the batch a name (up to 200 characters) and, if you like, own tags, then start
the import. New files are copied into the `meowchan-import/` folder in your download
folder; files you already have are only linked. Your originals are never moved or
changed. **Stop after current file** ends the run; files already copied stay
imported. Afterwards, **Show batch** takes you to the Media page.

Imported files are ordinary local media: they appear on the Media page under
**Own imports**, in the gallery and among the favorites, and can be tagged and
rated like everything else. The import checks the required space and free-space
reserve before copying; changes in available space or other write failures can
still interrupt a run. When a selection hits a limit, the dialog names the
setting under **Storage and limits** that you can raise.

For backups, keep the profile (including `local-imports.json`), the
`meowchan-import/` folder, and any existing media to which the catalog links.

## Managed images and the trash

Open **Media → page menu (⋯) → Managed images…** and choose **Import as managed…** to store image
copies inside the profile. For an eligible image from **Own imports**, open the
tile’s context menu in Media and choose **Copy to managed images…**. The existing
file and its references stay in place. The managed copy takes additional space.
Using the same tile again does not create another copy: if the copy is in
**Trash**, restore it there. After permanent deletion, the tile action reports
an error. To make a new copy, select the same source file with **Import as managed…**.

- In **Managed images**, select an image and choose **Move to trash**. In the
  **Trash** tab, choose **Restore** to return it to the list, or confirm
  **Delete permanently…** or **Empty trash…**. Moving an image to Trash keeps
  its bytes in the profile database. Stopping a batch import or trash purge
  reports the exact confirmed count of images already processed.
- For a suitable 24-bit BMP, select **Compress losslessly…** and review the
  estimated net savings and temporary space before choosing **Compress**.
  **Export original…** delivers the original bytes. After compression or
  permanent deletion the dialog reports the measured change in database size
  when available.

In **Media**, select one or more files and choose **Move to trash** in the
selection bar or context menu. In the gallery, the trash button and the media
context menu act on the displayed or right-clicked file. With the grid or gallery
focused, press **Delete** or **⌘⌫** on macOS. The files still use space in a private folder on the same drive. Files shared
by multiple recorded occurrences and files in protected folders stay in place.

Use **Undo** in the notification, or open **Media → Page menu → Trash**. The list shows
where each file came from, its size and when it was moved. **Restore** returns
the file to its original path if the path is free. The thread shows **In trash**
until the file is restored or permanently deleted. **Previous entries to review**
contains entries carried over from older versions. Review and move each file,
or choose **Keep original** to remove its entry and leave the file in place.

On Linux and macOS, if a file is replaced during the move and the replacement
cannot be returned safely, MeowChan preserves both files. Select the conflict
to see the recorded paths. **Occupied return path** means MeowChan verified
that the path is in use. **File held for return** identifies the replacement.
Use **Check again** if offered. If **Choose a new name…** appears, enter an
unused name in the original folder and choose **Review destination**. Check
the verified source and full destination, then confirm **Return verified file**.
Once the original is back in place, **Check and
release original path…**, when offered, verifies the file and the empty parking
folder before releasing the reservation.

On Windows, Linux and macOS, select one or more files in the trash and choose
**Delete permanently**, or choose **Empty trash…** for all eligible files.
For a single image in **Media**, its context menu also offers **Delete
permanently…**. One confirmation shows the file name or count and the total size.
It lists favorites, ratings, private tags and album memberships. **Empty trash…** keeps these files unless you tick the box to include them.
**Cancel** has initial focus, Esc closes the dialog and Enter leaves the files
intact. The confirmation names any other known profile that uses or may use the folder.
The deleted file will also be missing from profiles that use it. The predecessor
of the current upgrade is excluded from that warning. If an
original path is occupied, the parked file stays in the trash. After permanent
deletion, the former path remains reserved. See
[what that means for deleting archived threads](#permanently-deleting-archived-threads).

Under **Settings → Storage and limits**, set the trash size limit (20 GiB by
default, 1–1024 GiB) and warning threshold (80% by default, 1–100%). The limit
stops further moves when there is too little space in the trash. On Windows,
enter a retention period of 1–365 days to remove expired, unprotected files.
The default of 0 keeps automatic deletion off.

**Settings → Storage and limits → Profile backups → Create a backup on next
startup** includes managed images, including their Trash. Back up downloads and
files parked on the original drive separately. The original profile retains
control of its trash for saved originals after a restore. An unfinished
move can defer the scheduled backup.

### Verwaltete Bilder und Papierkörbe

Öffne **Medien → Seitenmenü → Verwaltete Bilder** und wähle **Verwaltet importieren…**, um
Bildkopien im Profil zu speichern. Bei einem geeigneten Bild aus **Eigene
Importe** bietet das Kontextmenü der Kachel **In verwaltete Bilder kopieren…**.
Die vorhandene Datei und ihre Verweise bleiben erhalten. Die Kopie belegt
zusätzlichen Speicher. Dieselbe Kachel legt beim nächsten Mal keine weitere
Kopie an: Liegt die Kopie im **Papierkorb**, stelle sie dort wieder her. Nach
endgültiger Löschung meldet die Kachelaktion einen Fehler. Für eine neue Kopie
wähle dieselbe Quelldatei mit **Verwaltet importieren…** aus.

- Wähle unter **Verwaltete Bilder** ein Bild und **In den Papierkorb**. Im Tab
  **Papierkorb** holst du es mit **Wiederherstellen** zurück in die Liste. Du
  kannst dort auch **Endgültig löschen…** oder **Papierkorb leeren…** bestätigen.
  Im Papierkorb bleiben die Bilddaten in der Profildatenbank. Beim Anhalten
  eines Stapelimports oder beim Leeren des Papierkorbs nennt MeowChan die
  genaue bestätigte Anzahl bereits verarbeiteter Bilder.
- Wähle bei einem geeigneten 24-Bit-BMP **Verlustfrei komprimieren…**. Prüfe die
  geschätzte Nettoersparnis und den vorübergehend benötigten Speicherplatz,
  bevor du **Komprimieren** wählst. **Original exportieren…** liefert die
  unveränderten Originalbytes. Nach Kompression oder endgültiger Löschung
  meldet der Dialog die gemessene Änderung der Datenbankgröße, sofern verfügbar.

Wähle in **Medien** eine oder mehrere Dateien aus und dann **In den Papierkorb**
in der Auswahlzeile oder im Kontextmenü. In der Galerie gilt die Papierkorbtaste
für das gezeigte Medium und das Kontextmenü für das angeklickte Medium. Mit Fokus
auf dem Raster oder der Galerie geht es auch mit **Entf** beziehungsweise **⌘⌫**
unter macOS. Die Dateien belegen in einem
privaten Ordner auf demselben Datenträger weiterhin Speicherplatz. Gemeinsam
genutzte Dateien und Dateien in geschützten Ordnern bleiben am bisherigen Ort.

Nutze **Rückgängig** im Hinweis oder öffne **Medien → Seitenmenü → Papierkorb**. Die Liste
zeigt Herkunft, Größe und Löschdatum. Wähle eine oder mehrere Dateien aus und
klicke **Wiederherstellen**. Jede Datei kehrt an ihren ursprünglichen Ort
zurück, wenn der Pfad frei ist. Bei einem Konflikt bleibt die betroffene Datei
im Papierkorb, und die übrigen ausgewählten Dateien werden weiter geprüft.
Mit **Abbrechen** stoppst du den Stapel nach dem laufenden Schritt. Die
Ergebniszeile zählt wiederhergestellte, fehlgeschlagene und übersprungene Dateien.
Im Thread erscheint
**Im Papierkorb**, bis die Datei wiederhergestellt oder endgültig gelöscht
wurde. Unter **Frühere Einträge zur Prüfung** findest du Einträge aus älteren
Versionen. Prüfe und verschiebe die Datei oder entferne den Eintrag mit
**Original behalten**.

Wird die Datei unter Linux oder macOS beim Verschieben ausgetauscht und lässt
sich die Ersatzdatei nicht sicher zurückgeben, bleiben beide Dateien erhalten.
Wähle den Konflikt aus, um die erfassten Pfade zu sehen. **Belegter Rückgabepfad**
bedeutet, dass MeowChan die Belegung geprüft hat. **Datei für die Rückgabe**
bezeichnet die Ersatzdatei. Nutze **Erneut prüfen**, sofern angeboten. Wenn
**Neuen Namen wählen…** erscheint, gib einen freien Namen im ursprünglichen
Ordner ein und wähle **Ziel prüfen**. Vergleiche den geprüften Quellpfad und den
vollständigen Zielpfad und bestätige **Geprüfte Datei zurückgeben**.
Sobald das Original wieder am alten Pfad liegt, kann
**Ursprünglichen Pfad prüfen und freigeben…** angeboten werden. Die Aktion prüft
die Originaldatei und den leeren Ablageordner vor der Freigabe.

Unter Windows, Linux und macOS kannst du im Papierkorb eine oder mehrere
Dateien auswählen und **Endgültig löschen** wählen. **Papierkorb leeren…**
erfasst alle löschbaren Einträge. In **Medien** bietet das Kontextmenü
für ein einzelnes Bild ebenfalls **Endgültig löschen…**. Eine Rückfrage
nennt den Dateinamen oder die Anzahl sowie die Gesamtgröße. Sie weist auf
Favoriten, Bewertungen, eigene Tags und Alben hin. Beim Leeren bleiben solche
Dateien erhalten, solange du das Häkchen zum Einschließen nicht setzt.
**Abbrechen** hat den Anfangsfokus, Esc schließt die Rückfrage und Enter
lässt die Dateien unangetastet. Die Rückfrage nennt andere bekannte Profile,
die den Ordner ebenfalls benutzen oder möglicherweise benutzen. Dort fehlt die
Datei danach ebenfalls, wenn das andere Profil denselben Ordner verwendet.
Das Vorgängerprofil deiner Aktualisierung wird dabei ausgelassen. Ist der
ursprüngliche Pfad inzwischen belegt, bleibt die Datei erhalten. Nach
erfolgreicher Löschung bleibt der frühere Pfad reserviert.
Siehe [Auswirkungen auf das Löschen von Archivthreads](#permanently-deleting-archived-threads).

Unter **Einstellungen → Speicher und Grenzen** stehen die maximale
Papierkorbgröße (Standard 20 GiB, 1–1024 GiB) und die Warnschwelle (Standard
80 %, 1–100 %). Reicht der Platz bis zur Größenobergrenze nicht aus, wird
das weitere Verschieben gestoppt. Unter Windows aktivieren 1–365 Tage das
automatische Löschen abgelaufener Dateien ohne Schutzmerkmale. Bei 0 Tagen
bleibt das automatische Löschen aus. Das ist der Standard.

**Einstellungen → Speicher und Grenzen → Profilsicherungen → Sicherung beim
nächsten Start anlegen** sichert verwaltete Bilder samt ihrem Papierkorb.
Sichere Downloads und geparkte Dateien auf dem ursprünglichen Datenträger
separat. Das ursprüngliche Profil behält auch nach einer Wiederherstellung
die Kontrolle über seinen Papierkorb für gespeicherte Originale. Ein noch
ungeklärter Verschiebevorgang kann die Sicherung aufschieben.

## Clean up small archive threads

Open **Archive → Clean up archive…** (**Archiv → Archiv aufräumen…**).
The inventory covers the whole archive, including threads outside the current
results page. It offers verified, restorable media from threads with one or
two saved versions. Active work, open views, shared or uncertain storage, and
threads with bookmarks, reader groups or other archive protections are kept.

1. Tick threads individually or choose **Select shown candidates**. Search and
   filters narrow the list without clearing selections on other pages or filters.
2. Choose **Review selection**. The file list shows names, sizes and protections.
   Tick files individually or use **Select all**. Favorites and files protected
   by stars, a color label, private tags or album membership are unchecked by
   default. Use **Include protected files** to make them selectable.
3. Choose **Move to trash**. If a known profile uses or might use the same
   folder, review the profile warning before confirming. The archived posts
   and media records stay available. The moved files still take up space on
   the same drive.
4. Choose **Show in Trash** to see and restore the moved files. If you cancel
   during the move or a file cannot be moved, the result tells you how many
   files reached the trash. Use **Check again** before making another selection.

## Permanently deleting archived threads

In Archive, select one or more threads and choose **Delete from archive…** from
the context menu, or press **Shift+Delete**. Review the thread count, local file
count, size and paths before choosing **Delete archive entries and files**.
Cancel leaves everything unchanged.
This removes captured posts, indexed search data, manifest-owned originals and
versions, media favorites and cached video posters. Thread favorite marks stay
in the profile. Watched boards keep these threads excluded; you can explicitly
enable them again through board exclusions.

In 1.0, reader-group memberships and post bookmarks with your notes remain;
deleted posts become locally unavailable through them. Remove unwanted entries
under **Reader groups** or **Post bookmarks**. Ratings for deleted media are
cleaned up; if that fails, the deletion result offers **Retry rating cleanup**. Saved
rotations and named video time marks are also removed for deleted threads. If
that cleanup fails, use **Retry gallery cleanup** in the deletion result.

Exports and unrelated files remain available. Directories shared with unselected
archived threads or with unverifiable ownership block deletion. Changed files or
other failures are reported; affected archive records remain for another attempt.

A file still parked in the trash blocks **Delete from archive…** for its
thread. Once **Empty trash…** has permanently deleted the file,
only its former name in that folder stays reserved: archive deletion skips that
name. Unless something else blocks deletion, confirming **Delete from archive…**
can permanently remove the thread, its posts and its other archive files.
**Clean up archive…** still protects the thread in this case.

**Stop watching** (ordinary **Delete**) removes watches and keeps the archive and media.

Eine noch geparkte Datei blockiert **Aus Archiv löschen…** für ihren Thread.
Hat **Papierkorb leeren…** die Datei endgültig gelöscht, bleibt
nur ihr früherer Name in diesem Ordner reserviert: Die Archivlöschung lässt
diesen Dateinamen aus. Ohne weitere Sperre kann **Aus Archiv löschen…** nach
Bestätigung den Thread, seine Posts und seine übrigen Archivdateien endgültig
löschen. **Archiv aufräumen…** schützt den Thread auch dann.

## Portable HTML export

**English:** Choose **Export** in an Archive thread's context menu or in its
Reader toolbar (under **More** in Barebones). Set **Format** to **HTML page**,
choose the destination and set **Include matching saved original media**.
The export uses local data. It contains the captured posts and, with the box
checked, verified matching originals. A thread without captured posts has a
**Saved media** section on its page. With media included, it shows verified
current originals linked to that thread. Originals with no thread assignment
can also appear if they are in a media folder used only by that thread. For a
text-only export, clear the box.

Open `index.html` with a browser. When omissions are recorded, **Attachment
omissions** at the bottom of the page lists counts by reason and links to the
affected posts or gallery. Reasons include unavailable files, a different saved
version or failed verification. A text-only export counts omitted post
attachments under **Media omitted by export choice**. On a page without captured
posts, **Saved media** shows **Saved media omitted by export choice.** and the
page still reports `0 attachment omissions`.

For a known earlier export, **Create new folder** is the default and keeps the
earlier copy. To replace it, select it under **More options** and choose
**Update selected export**.
Even after restarting MeowChan, the media checkbox takes its value from the
selected export's local receipt. The box starts cleared when updating a text-only
export or one with an unrecorded media choice. You can change it before exporting.

The update rebuilds and replaces the entire folder. Modified or extra files,
an associated legacy export or a reduction in posts or media require confirmation
to retain the old folder as a backup. Allow space for both copies and check the
result for the backup path. If an earlier export is unavailable, create a new
folder or use **Associate export folder…** to locate the moved local export.
Older single-thread exports without a receipt require explicit association
through **Older exports without metadata**. Use **Find older exports in target
parent folder** there to search the parent of the chosen destination. **Open
previous export** opens the selected verified export. **Open folder** opens the
current result after a successful export. If the file manager fails to open, the
completed export is still valid. Keep a separate backup of your MeowChan profile.

**Deutsch:** Wähle **Exportieren** im Kontextmenü eines Archivthreads oder in
der Reader-Werkzeugleiste (in Minimal unter **Mehr**). Stelle **Format** auf
**HTML-Seite**, wähle das Ziel und setze **Passende gespeicherte Originalmedien
einschließen** nach Bedarf. Der Export verwendet lokale Daten. Er enthält die
erfassten Posts und bei gesetztem Haken die verifizierten passenden Originale.
Ein Thread ohne erfasste Posts hat auf seiner Seite den Abschnitt **Gespeicherte
Medien**. Bei gesetztem Haken zeigt er die verifizierten aktuellen Originale,
die diesem Thread zugeordnet sind. Aus einem ausschließlich von diesem Thread
genutzten Medienordner können auch Originale ohne ausdrückliche Zuordnung
erscheinen. Für einen reinen Textexport entferne den Haken.

Öffne `index.html` im Browser. Wenn Auslassungen erfasst wurden, zeigt
**Ausgelassene Anhänge** am Seitenende die Anzahl pro Grund und verlinkt die
betroffenen Posts oder die Galerie. Gründe sind etwa fehlende Dateien, eine
abweichende gespeicherte Fassung oder eine fehlgeschlagene Prüfung. Ein reiner
Textexport zählt ausgelassene Post-Anhänge unter **Medien gemäß Exportauswahl
ausgelassen**. Auf einer Seite ohne erfasste Posts steht unter **Gespeicherte
Medien** der Hinweis **Gespeicherte Medien gemäß Exportauswahl ausgelassen.**
Die Seite meldet dabei `0 ausgelassene Anhänge`.

Bei einem bekannten früheren Export ist **Neuen Ordner erstellen** vorausgewählt.
Damit bleibt die frühere Kopie erhalten.
Zum Ersetzen der lokalen Kopie wählst du sie unter **Weitere Optionen** aus und
klickst **Gewählten Export aktualisieren** an. Auch nach einem Neustart von
MeowChan übernimmt der Medienhaken die Wahl aus dem lokalen Beleg des gewählten
Exports. Bei einem Textexport bleibt der Haken leer. Du kannst ihn vor dem
Export bewusst setzen. Fehlt im Beleg die Medienwahl, beginnt der Dialog beim
Aktualisieren mit leerem Haken.

Die Aktualisierung erzeugt den gesamten Ordner neu und ersetzt ihn. Bei
geänderten oder zusätzlichen Dateien, einem zugeordneten Alt-Export oder
weniger Posts oder Medien bestätigst du, dass der bisherige Ordner als Sicherung
erhalten bleibt. Plane Platz für beide Kopien ein und prüfe den Sicherungspfad
im Ergebnis. Ist ein früherer Export nicht verfügbar, erstelle einen neuen Ordner
oder finde den verschobenen lokalen Export über **Exportordner zuordnen…** wieder.
Ältere Einzelthread-Exporte ohne Beleg ordnest du ausdrücklich
über **Ältere Exporte ohne Metadaten** zu. **Ältere Exporte im Ziel-Elternordner
suchen** prüft dort den übergeordneten Ordner des gewählten Ziels. **Früheren
Export öffnen** öffnet den gewählten geprüften Export. **Ordner öffnen** öffnet
das Ergebnis nach dem erfolgreichen Export. Falls sich der Dateimanager dabei
nicht öffnet, bleibt der fertige Export gültig. Sichere dein MeowChan-Profil
separat.

### Copy the web view to a static server

**English:** For a static HTTP copy, use the generated files below. The same
paths apply when you open the files locally.

- For a single thread, copy `index.html`, `style.css` and `meowchan-cats.png`
  together at the export root.
- For a collection, copy those same three files plus the generated `threads/*.html`
  pages in their `threads/` subdirectory.
- For either export, copy generated files in `media/` when files were exported.
  A text-only export needs only the HTML, CSS and logo.

Keep the relative paths. For example, from a collection's thread page,
`../index.html` leads back to the index and `../media/` leads to the shared media
directory. Quotes jump to captured posts in the same page or another exported
thread. References without an exported target appear as notes. You can place
or move the whole copy under a different URL subdirectory with its layout intact.

Keep the original export folder and its update receipt locally.
`meowchan-export.json` (single thread) and `meowchan-collection-export.json`
(collection) record source URLs, export identity and generation, the media
choice and the file inventory. Keep the profile's `export-history.json`,
`collection-export-history.json` and any backup folders local as well. Before
copying to a public server, check the exported text and media and make sure
you have permission to publish them. After a local update, assemble a fresh
web copy from the new output so older media do not linger there.

**Deutsch:** Für eine Kopie auf einem statischen HTTP-Server übernimmst du die
folgenden erzeugten Dateien. Dieselben Pfade gelten beim lokalen Öffnen.

- Einzelthread: `index.html`, `style.css` und `meowchan-cats.png` zusammen in
  der obersten Ebene des Exportordners.
- Sammlung: dieselben drei Dateien und die erzeugten `threads/*.html`-Seiten
  im Unterordner `threads/`.
- Bei beiden Exporten kommen erzeugte Dateien im Unterordner `media/` hinzu,
  sofern Medien kopiert wurden. Für einen reinen Textexport genügen HTML, CSS
  und Logo.

Erhalte die relativen Pfade. Von einer Threadseite der Sammlung führt
`../index.html` zum Index zurück und `../media/` zum gemeinsamen Medienordner.
Zitate springen zu erfassten Posts auf derselben Seite oder in einem anderen
exportierten Thread. Verweise ohne exportiertes Ziel erscheinen als Hinweis.
Die gesamte Kopie lässt sich mit derselben Ordnerstruktur in ein anderes
URL-Unterverzeichnis legen oder verschieben.

Behalte den ursprünglichen Exportordner samt Aktualisierungsbeleg lokal.
`meowchan-export.json` (Einzelthread) und `meowchan-collection-export.json`
(Sammlung) enthalten Quell-URLs, Export-ID und Generation, die Medienwahl und
die Dateiliste. Auch `export-history.json` und `collection-export-history.json`
aus dem Profil sowie Sicherungsordner bleiben lokal. Prüfe vor dem Kopieren auf
einen öffentlichen Server die exportierten Texte und Medien sowie deine
Berechtigung, sie zu veröffentlichen.
Stelle nach einer lokalen Aktualisierung die Webkopie frisch aus der neuen
Ausgabe zusammen, damit dort keine alten Mediendateien liegen bleiben.

Exported pages have a **Theme** switch (**System**, **Light**, **Dark**) in their
header. It works without scripts and returns to System after a reload. **About**
shows source/thread details, counts, timestamps, the exporting MeowChan version
and credits. Its credit panel contains the Simba-and-Mila logo pair and the photo
credit; this is separate from any single-cat artwork in the desktop header. These
HTML controls are independent of the desktop theme.

The export frame follows the app language and is translated for English, German,
Spanish, French, Russian, Czech, Italian, Japanese, Korean, Polish, Brazilian
Portuguese and Simplified Chinese. Unsupported languages use English. Captured
post text, source names and other saved content are not translated. Reader post
filters affect the app's display only; check the exported pages themselves before
sharing them.

### Combined export of selected threads

**English:** Select multiple threads on the current Archive results page and
right-click one of them. With three threads selected, choose **Export (3 threads)**.
The dialog shows **HTML page** as the fixed **Format**. Check **Selected threads
(3)** under **Scope**, choose the destination and click **Export**. The Archive
header's **Export archive** command creates a ZIP transfer package.

The collection has one `index.html`, thread pages under `threads/` and any
verified media in a shared `media/` folder. Each title in the index links to the
thread's own page, including for threads with only saved media. The index shows
each thread's last observed capture time when available. For a thread without a
capture time it shows **Last observed capture: No captured posts**.

The dialog recognizes an earlier export of the same ordered selection. Choose a
new folder or update an inspected result. A different ordered selection requires
a new folder. Before replacing a collection, MeowChan rechecks its export ID,
generation and the contents observed during inspection. The same
[web copy instructions](#copy-the-web-view-to-a-static-server)
apply to collections.

**Deutsch:** Markiere mehrere Threads auf der aktuellen Archiv-Ergebnisseite und
klicke mit der rechten Maustaste auf einen davon. Bei drei markierten Threads
wählst du **Exportieren (3 Threads)**. Im Dialog steht **HTML-Seite** als
**Format** fest. Prüfe unter **Umfang** den Eintrag **Ausgewählte Threads (3)**,
wähle das Ziel und klicke auf **Exportieren**. Der Befehl **Archiv exportieren**
im Archivkopf erstellt ein ZIP-Transferpaket.

Die Sammlung enthält eine `index.html`, die Threadseiten unter `threads/` und
gegebenenfalls verifizierte Medien im gemeinsamen Ordner `media/`. Über den
Threadtitel im Index öffnest du die zugehörige Seite, auch bei Threads mit
ausschließlich gespeicherten Medien. Der Index zeigt für jeden Thread den
Zeitpunkt der letzten beobachteten Erfassung, soweit vorhanden. Fehlt der
Zeitpunkt, steht dort **Letzte beobachtete Erfassung: Keine erfassten Posts**.

Der Dialog erkennt frühere Exporte derselben Auswahl in derselben Reihenfolge.
Erstelle einen neuen Ordner oder aktualisiere einen geprüften Export. Eine
andere Auswahl oder Reihenfolge braucht einen neuen Ordner. Vor dem Ersetzen
gleicht MeowChan Export-ID, Generation und den Ordnerinhalt mit dem zuvor
geprüften Stand ab. Für Sammlungen gelten dieselben
[Schritte zur Webkopie](#copy-the-web-view-to-a-static-server).

### Export every matching archive thread

Open **HTML…** beside the Archive results and choose **Export all N results as
HTML…**. This includes all pages of the applied search, including its source,
board, content and work filters. The dialog resolves the actual ordered targets
and shows their fixed count. Close or press Escape during resolution to cancel.

Later searches, sorting, new matches and work-state changes do not change that
dialog's targets. After **Export**, each target's current local content is read
separately. A deleted target fails the export; it is not replaced by another match.
Missing media retain the usual omission rules. Ctrl/Cmd+A and selection exports
still apply only to the current results page.

## Upgrading and backups

For a 1.1.3 profile, [follow the 1.2.0 upgrade steps](#upgrade-a-113-profile).
Before the first start of 1.2.0, close every writer and back up the profile and
all media folders separately, including external media folders. There is no
supported downgrade of a profile used by 1.2.0 to 1.1.3. To run 1.1.3 again,
use your own pre-upgrade backup or restore the verified pre-upgrade snapshot into
a separate folder as described under [Return to 1.1.3](#return-to-113); changes
made in 1.2.0 are not carried back.

Close every older application and library writer before upgrading. Back up the
complete profile and media directories, including manifests and any network-share
media. Preserve export folders separately. A fresh profile is
`%APPDATA%/.MeowChan` on Windows or `$HOME/.MeowChan` on macOS/Linux, with
`Downloads/MeowChan` as the default media root. An existing installation's profile
is reused when it is the only profile; its configured or implicit media destination
is preserved. If both profile directories exist, select the intended absolute
path with `MEOWCHAN_PROFILE`. The older environment-variable alias is accepted;
if both are set their resolved paths must agree.

The profile/media lease protocol introduced in 0.9.0 cannot coordinate with
older writers. Do not run 0.9.0 and 1.0 writers against the same data concurrently.
1.0 writes **archive schema 5 and media manifest 4** and reads older records,
including bindings without the new optional evidence. There is no supported
downgrade of data changed by 1.0. If you need the
[0.9.0 fallback](https://github.com/grassmann-it/MeowChan/releases/tag/v0.9.0), use
an untouched profile or restore a pre-upgrade backup to a separate location;
keep the 1.0 data for investigating the problem.

The 1.1.0 release introduced archive schema 13.
Schema 13 adds nullable provider-reported `width` and `height` columns to captured
attachments; old captures and non-image media retain null values. A 1.0.2 build refuses the
upgraded archive, so keep a complete pre-upgrade backup and do not use an upgraded profile
for a downgrade.

**Plugin-state transition introduced in 1.0.2:** 1.0.2 and later can write a v2
plugin-state envelope that 1.0.0/1.0.1 do not read. Before replacing an existing
validated v1 state—even during startup observation—it retains the original bytes
as `plugin-state/state.pre-v2.json` plus a `.sha256` digest. This is an immutable
plugin-state file, **not a full-profile backup or automatic recovery mechanism**.
Do not delete conflicting backup files merely to make an upgrade continue.
A profile already written as v2 without an earlier backup cannot reconstruct its
old v1 contents. For downgrade, close the application and restore a matching full
pre-upgrade profile backup to a separate location; never substitute plugin state
into an unrelated or actively running profile.

New durable work state records retries, source end and watch intent independently
of captured posts. Never delete its files to dismiss a failure; preserve a backup
and inspect the reported recovery error.

### Own-tag v1 backup and 1.1.0 local data

On the first write that actually upgrades an existing own-tag v1 document to v2
by committing local-media data, MeowChan keeps its exact previous bytes permanently
as `private-tags.v1.bak` in the profile. Merely reading v1 does not rewrite it.
The ordinary `private-tags.json.bak` is replaced by later tag changes; the v1 file
is never rotated, overwritten or deleted. A profile already created as v2 cannot
manufacture an old v1 copy. Keep `private-tags.v1.bak` with your profile backups.
This is **not a full-profile backup** and does not make downgrading a modified
profile supported.

Keep the Booru catalog, private tags, import catalog and imported media with
the rest of the profile and media roots when backing up an existing profile.
For a downgrade, close all writers and restore the matching full pre-upgrade
backup to a separate location.

### In-place bundled-plugin rebuilds

A normal in-place rebuild of an already selected, proven bundled plugin (including
`dotnet run`) is adopted at startup when its current delivered identity is verified,
its description is unchanged and the exact saved configuration remains valid.
You do not need another repair confirmation followed by a second application start
merely because the executable hash changed. Enabled/disabled choices and rollback
history remain intact. A previously confirmed same-identity in-place repair does
not force the confirmation loop again when another compatible rebuild occurs.
A reviewed new selection with complete saved configuration and genuine prior
bundle proof can also follow a compatible rebuild before its first activation;
its old selected build is not falsely recorded as previously runtime-activated.

This does not silently unpin code, transfer special permissions, select a different
installation/candidate, accept changed declarations or invent missing legacy
provenance. Those cases remain separate reviewed operations. Manual repair/new
selection in the running session is still saved for the next start; general live
plugin replacement is not currently implemented.

### Changed bundled-plugin capabilities or settings

If an update changes a bundled plugin's capabilities or settings (for example
Danbooru), choose **Repair…** in the startup warning. You can also open the
same wizard under **Plugins → Review bundled repairs**. Restarting alone does not
approve a build waiting for review. Expand **How the review works** for details
about permissions and backups.

1. Review the old and new capabilities. Technical identities and exact review
   data are available under **Technical details**.
2. Correct any settings directly in the dialog. Existing compatible values are
   prefilled. Removed fields require an explicit acknowledgement; their old
   values remain in the retained old plugin version.
3. Confirm the capability/settings changes. If existing special permissions
   are listed, confirm those separately for this exact new build. Editing a
   setting in the dialog, or using the acknowledgement for removed values,
   clears the change confirmation, even if you put the old value back; tick it
   again after your last edit. The separate permission confirmation is not
   cleared by edits.
4. Select the reviewed row for confirmation. Select any other repairs you have
   reviewed and use the confirm button at the bottom to save them together.
   **Save reviewed plugin for next start** confirms just that card.
   When the wizard confirms the save, close it and restart MeowChan to activate
   the approved builds.

The dialog validates the settings and rechecks the exact displayed update before
saving. If the files, permissions or profile changed meanwhile, reload and review
again. Existing enabled/disabled choices, source ownership and rollback data are
not silently replaced. A conflicting owner, pinned version, ambiguous candidate
or missing delivery proof cannot be overridden by this confirmation.

### Missing legacy plugin candidates

If an older profile reports **Candidate is missing from the startup inventory**,
choose **Repair…** in the startup warning. For supported, unambiguous entries,
**New selection** offers a currently delivered bundled build. Inspect the exact
target and saved configuration, acknowledge the new selection, then select the
row for confirmation. You can confirm it together with other reviewed repairs
before restarting the app. Enabled/disabled choices are preserved. This does
not establish where a legacy candidate came from or transfer permission grants
or source ownership. An eligible rebuild of a pinned bundle shows a separate
notice that confirming releases the pin. Conflicts and incompatible settings
leave the reselection blocked.

Before the first confirmed new selection, the actual current plugin state is
retained in `plugin-state/state.pre-reselection.json` with its digest and a binding
in the profile. Later rows do not refresh that first backup. This also works for
already-v2 profiles; it does not manufacture a missing historical pre-v2 backup.
Neither plugin-state backup replaces a full-profile/media backup for downgrade.

### Mitgelieferte Plugins reparieren

Klicke in der Startwarnung auf **Reparieren…**. Du kannst den Assistenten auch
über **Plugins → Gebündelte Reparaturen prüfen** öffnen. Die Karten zeigen
den Status und den nächsten Schritt. Unter **Wie die Prüfung funktioniert**
findest du Hinweise zu Freigaben und Sicherungen.

1. Prüfe die betroffenen Builds. Bei einer **Neuauswahl** findest du die genaue
   Build-Identität und die bisherige Konfiguration in den aufklappbaren Details.
   Bestätige die Neuauswahl ausdrücklich. Angezeigte Rechte und Änderungen
   brauchen ihre eigenen Bestätigungen. Die Karte zeigt an, wenn eine
   Neuauswahl die bisherige Anheftung aufhebt.
2. Wähle die geprüften Einträge aus und bestätige sie gemeinsam unten im
   Assistenten.
3. Sobald die Bestätigung gespeichert ist, schließe den Assistenten und starte
   MeowChan neu, um die freigegebenen Builds zu aktivieren.

Library users must migrate to the `libmeowchan` package/assembly and `MeowChan.*`
namespaces; there is no binary redirect. See the [session API](Registry.md) and
[package consumer sample](../samples/LibMeowChan.Consumer/README.md).
