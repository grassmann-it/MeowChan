# Install, edit and activate plugins

These instructions describe plugin use in MeowChan. Extract
the complete application package before starting: its worker, compiler and reference files
are required for the corresponding plugin operations. See
[validation](validation.md) for the scope of packaging and native-platform checks.

## First session

1. Open **Plugins** from the app menu or footer (under **More** in compact views).
   The package contains **23 plugins**, including **18 source-plugin entries**
   and **5 image filters**, with **16 editable example/filter source files**.
   This includes seven prebuilt official plugins and 16 example/filter plugins.
   The editable examples, filters and [Szurubooru instance template](../../plugins/Official/Szurubooru/README.md)
   are delivered under `plugins/sources/`. See the [packaging split](README.md#packaged-inventory)
   and [official authoring steps](../../plugins/Official/README.md#authoring-and-local-builds).
   **Danbooru**, **AIBooru**, **e621**, **e926**, **Safebooru.org**,
   **Gelbooru.com**, **Konachan**, **yande.re** and **Derpibooru** provide Booru post search.
   In 1.2.2, **Danbooru**, **AIBooru**, **e621** and **e926** are classified as
   **Stable** (alongside **4chan**, **8kun** and **Lainchan**, which remain
   without a Beta/Experimental badge). **Konachan**, **yande.re**, **Safebooru.org**,
   **Gelbooru.com** and **Derpibooru** are classified as **Beta** with a short
   scope hint: Safebooru.org and Gelbooru.com DAPI omit original file sizes
   (preventing strict original verification), Derpibooru originals additionally
   require an MD5 checksum, and Gelbooru.com requires an API key and numeric
   user ID for searches and individual post lookups while watchers are withheld
   in 1.2.2 (no account action unlocks them). The separate **Szurubooru**
   instance template stays **Experimental** (requires your own HTTPS instance
   with an anonymous API). Filters include **Image dimensions (example)**
   and the four [local media filters](local-media-filters.md).
   Use **Show** to switch between sources, image filters and all plugins.
   **Sources** groups sites under **Imageboards**, **Boorus** and, when applicable,
   **Other**. A row's status can be blank and its switch may not be available.
   A warning can say **Review** for a repair or SDK approval, **Restart** for a
   pending restart, or **Needs attention** for a problem. With no source selected,
   the **Source overview** groups warnings by the saved on/off state; the list's
   status filter instead uses runtime activity. Warnings for switched-off sources
   are folded below. Each warning gives a reason, but only some offer an action
   (such as **Show details**); a restart notice has no button. The overview is
   independent of list filters. In a narrow window, it folds to a disclosure arrow
   and any warning counts. Select a source and choose **Plugin details** for its
   plugin, then **Back to source** to return.
2. Choose **Enable plugin** or **Disable plugin** to change availability now.
   These actions use the already selected valid build; manual enablement grants
   no provider-size/MD5 exception. Check each site's switch under **Plugins → Sources**. See
   [experimental activation](#experimental-sources-and-media-checks) for the checks that apply to each source.
   **Source and watches**
   opens the related source and its watched entries when available.
3. Use **Actions** → **Open settings** to reach available plugin/source options.
   Review your changes and choose **Save for next start**, then restart MeowChan
   to use them.
4. To start acquiring media, add a supported board or thread URL in
   **Downloads**. If its source is disabled, review the activation dialog and the
   checks below.
5. To try the supplied dimensions filter, open Media rules for one intended
   source/thread, choose it under **Image filter**, set its width/height or
   orientation criteria, and **Grant required access for this scope**. Save the
   rule. It examines supported JPEG/PNG originals for new decisions; previously
   saved originals remain available. See [filter settings and grants](filters-and-settings.md).

Use a separate profile and media folder when experimenting with edited code. Only run plugin
code you trust: a separate process still has your user permissions. A successful
test leaves the active production build unchanged; saved plugin/source settings
and candidate selections take effect at the next app start.

## Purpose, status and actions

The overview puts the plugin's purpose and status first, with its type and a
compact version. Read any unavailable or attention message before acting.
Descriptions labelled **Last known description** can come from an earlier saved
build; they do not establish a successful current start. Plugin status describes
local availability. It does not establish website reachability or successful
downloads. The [dated live-source results](live-sources-2026-10-24.md) retain
unresolved metadata conflicts for Kohlchan, Wizchan and Endchan.

Right-click a plugin entry, or focus it and use the context-menu key (normally
Shift+F10), for its actions. The **Actions** buttons offer the same choices.
**Show details**, **Open settings**, **View permissions** and **Show developer
details** take you to the relevant part of that plugin. Unavailable actions show
their reason. Enable/disable does not save a settings draft; candidate selection
and rollback remain choices for the next start.

**Any type** shows one row per plugin, grouped by type and sorted within each
group by localized name, with a stable ID to break ties. A plugin with multiple
builds still has one row. Its details list the builds under **Builds (n)**
(**Files (n)** in earlier builds). In **Builds (n)**, earlier candidates are
folded under **Older builds (n)**. Select a build to see its details and settings;
inspecting it does not change which build runs. To change the
build for the next start, choose **Use this version next start**.

The status card shows whether the plugin is active, off or needs attention,
with the build, version, date and origin where available. It shows a next step
only when one is needed, for example when a change takes effect after a restart.
A pending update alone is not a warning. Expand **Older builds (n)** to inspect
other builds without changing the active one.

Bundled source plugins can share worker processes to save memory (configured
under **Settings → Storage and limits → Advanced: plugin processes**, default
**8**, range **1–32**; own builds, installed packages, filters and taggers
always run in their own process). If a worker exits unexpectedly or loses its
channel, the host restarts it automatically in the background with shared
backoff (**1 / 5 / 30 s**) and restart limits; regular disable/unload and
shutdown never trigger restarts. When consecutive failures exhaust the restart
budget, the status card offers an explicit **Retry** action. When repeated
crashes in a shared worker can be attributed unambiguously to one active plugin
slot, that build runs in its own process for the rest of the session so sibling
entries stay undisturbed (**Shared worker crashes before isolation**, default
**2**, range **2–10**; applies after restart). The Plugins page distinguishes
live isolation (**Runs in its own process after repeated crashes**) from
pending isolation (**Scheduled to use its own process at the next start**).

Expand **Developer details** for technical information (including the verbatim
**Original declaration** whenever the UI shows localized text for a known
bundled build), **Copy technical details**
and source editing/testing tools. Ordinary plugin use does not require opening
this section. To add or edit a trusted `.cs` source, follow the next sections.

## Experimental sources and media checks

### Source maturity tiers (Stable, Beta, Experimental)

MeowChan distinguishes three presentation tiers for verified bundled builds
(see [source-stability.md](source-stability.md) for the full criteria):

- **Stable:** Danbooru, AIBooru, e621 and e926 (4chan, 8kun and Lainchan continue without a maturity badge).
- **Beta:** Konachan, yande.re, Safebooru.org, Gelbooru.com and Derpibooru (Boorus), plus **SushiChan**, **Uboachan**, **Dobrochan Refuge**, **ZZZchan**, **BBW-Chan** and **CapybaraChan** (imageboards). Each Beta source displays a localized short hint naming its boundary (for example, no archive retrieval on SushiChan/ZZZchan, per-file hash checks on Uboachan, `/vichan` path on Dobrochan Refuge, `.link` host and partial catalog pages on BBW-Chan, direct board input without webring on CapybaraChan, or missing original size/MD5 on DAPI/Derpibooru).
- **Experimental:** the 30 sites in **Experimental imageboards**, **2ch / Двач**, **Kohlchan**, **Leftypol**, **Wizchan**, **Endchan**, **Magrathea** (`magrathea.endchan.net`, a source of the Endchan plugin with its own source ID), **7chan**, **8chan.moe**, **Fchan**, and the separate **Szurubooru** instance template.

Display tiers do **not** rewrite existing profiles, disable active sources,
override saved on/off switches, or relax size/MD5 integrity checks. Outdated
raw plugin strings (such as “disabled by default” on Moebooru/Safebooru.org or
fixed English status lines) are replaced from localized catalogs only for exact
verified bundled builds, while the raw text stays readable under **Developer
details → Original declaration**.

Setup lists the bundled sites under **Bundled sources**. MeowChan 1.2 skips the old Anon Imageboards and Guro.cx registrations
at startup when their bundles are absent.
Existing profiles keep their saved enable/disable and permission choices; an
upgrade does not reset them. Registration does not establish live service health;
see the source-specific notes and dated validation evidence for tested behavior.

### Endchan Magrathea

Once the profile is using the Endchan build that includes **Endchan Magrathea**,
submit a Magrathea board or thread link under **Downloads → Add**. Submitting a
URL does not install or select that build. Supported older declarations of the
bundled Endchan plugin can migrate to the new build. If Magrathea is missing
after an upgrade, check the Endchan plugin's status. If MeowChan offers a
bundled repair for your profile, review the proposed change before confirming
it for the next start. Migration is not guaranteed for manual or differing
builds. See [updates of bundled plugins](#updates-of-bundled-plugins).

Magrathea and `endchan.net` have separate watches, archives and attachment
identities, but share the Endchan plugin's on/off switch. Choosing **Activate
and allow differences** for Magrathea can also turn on Endchan. The size/MD5
permission applies only to the submitted source and does not carry over from
Endchan to Magrathea.

### Family plugins and source switches

The new Experimental imageboards plugin supports board and thread links for 30 sites, including Kissu Legacy, TVchan, Rainchan and Wapchan. New profiles enable them by default. After an upgrade, enable individual sites in **Sources**. [List of supported sites](../../plugins/Examples/ExperimentalImageboards/README.md)

Wizchan, Leftypol, Uboachan, SushiChan and Dobrochan Refuge (with Lainchan) are sites of the
**vichan family** plugin, ZZZchan of the **jschan family** plugin. A family
plugin is on by default and is the master switch for all of its sites; each site
also has its own switch (**Turn this site on/off** on the Sources page, saved in
`chan-sources.json` in the profile). Profiles using bundled defaults start with
these sites on; otherwise a Beta or experimental site without a saved choice starts off.
The activation confirmation below turns on only the submitted site
(and its plugin, if that was off). When a profile from 1.0.x is first opened, sites
with a former single-site plugin take over its on/off state; the source IDs
are unchanged, so watches, archives and rules keep working. The old single-site plugins then leave the plugin
list for good: their state is kept as the site switch and in a backup file `plugin-state/state.pre-retirement-*.json`,
and their cached builds are removed from `plugin-cache`. A bundled plugin whose build changed and that waits for a
repair review is not running; its plugin detail and its sources show **Review bundled repairs**, which opens the review. A size/MD5 difference
permission belongs to the plugin that owns a source, so after that upgrade a site
starts strict again until you allow it once more on the Sources page.

| Sources | Activation confirmation | Integrity behavior |
| --- | --- | --- |
| Kohlchan, Wizchan, Endchan, Magrathea, Leftypol, 7chan, BBW-Chan, CapybaraChan, 8chan.moe, Fchan | **Activate and allow differences** | Explicit profile/source permission can allow provider size/MD5 differences. Raw provider values and measured local values remain separate. |
| 2ch / Двач, Uboachan, ZZZchan, SushiChan, Dobrochan Refuge and all sites in Experimental imageboards | **Activate source** | Exact provider hashes/sizes remain strict. There is no size/MD5 exception checkbox or automatic grant for these sources. 2ch is the one source here that reports no checksum expectation: its MD5 and size describe a different file than the one it serves (checked in live runs on 11.11.2026), so the MD5 is validated for format but not compared, and the size is kept only as a rounded annotation, never an exact byte expectation or a byte-limit substitute. After an update that dropped the 2ch MD5, the first re-check of an already archived 2ch thread downloads each original once more into the same files (no duplicate tile), and your tags on those media move to the new revision; favorites and ratings are unaffected. |

Beta and Experimental describe the current support status. Neither grants an exception.
For the strict sources in the second row, confirming enables the source only. URLs continue
after successful activation; closing or retrying never adds a mismatch grant.
Provider SHA-1 always remains strict, including Uboachan SHA-1 metadata; it is
compared separately from any MD5 metadata.

The following combined permission flow applies to the sources in the first table
row (Kohlchan, Wizchan, Endchan, Magrathea, Leftypol, 7chan, BBW-Chan, CapybaraChan,
8chan.moe and Fchan):

When you explicitly submit a matching URL for a disabled source, a warning appears
before that URL is fetched. Choose **Activate and allow differences**
(**Aktivieren und Abweichungen erlauben**) only if you intend to activate the
source and allow provider size/MD5 differences in this profile. Cancel activates
nothing and grants nothing. In a mixed batch, canceled URLs for that source are
skipped while independent URLs can proceed; the input is kept when the batch is
not fully accepted. Typing, passive clipboard reading and startup do not ask for
this permission.

Activation and permission are saved in two steps. Existing watches can resume
immediately after activation; the newly submitted URLs proceed only after both
steps succeed. If only activation succeeds, the source can remain active with
strict checking. Review the displayed saved/running state, then use **Retry
permission** (**Freigabe erneut speichern**) explicitly or close and manage it
in Sources/Plugins. Closing does not undo an activation already saved. If the
source owner changes or the saved state is unknown, follow the dialog's recheck
instructions. There is no global pause of existing work until permission saves.

Open **Sources**, select the source and use **Allow provider size and MD5
mismatches** to review, grant or revoke permission. It is off by default and
belongs to that profile, plugin owner and source. Updates from the same plugin
owner retain it; another owner or profile does not inherit it. A successful save
takes effect immediately for new media acceptance by the active source. This is
separate from plugin/source settings saved for the next start. Manual **Enable
plugin** grants no new exception. An already active source uses its current
permission: another URL does not restore a revoked grant or grant it again.
An inactive source's saved permission does not allow it to save new media.

Enabling this permission does not automatically retry earlier failed downloads.
After a successful save, open **Downloads**, select the affected thread and choose
**Retry missing media** (**Fehlende Medien erneut versuchen**) in its details.
This action is also available for eligible **Completed** (**Abgeschlossen**) work;
queue and source limits still apply.

The exception permits only provider size and MD5 differences. Any supplied
provider SHA-1 or SHA-256, local integrity verification, complete HTTP transfer, byte/pixel
and temporary-storage limits, cancellation and filter decisions remain strict.
For each accepted attachment revision, the original provider metadata, measured
local length/hashes and acceptance record remain distinct and refer to that
concrete medium.

Clear the checkbox to revoke permission. Once the change succeeds, new
acceptance requiring the exception is blocked. Already accepted archived media
remains usable when its local length and SHA256 verify. An earlier acceptance
record does not authorize a new attachment revision or reference.

The [dated live-source report](live-sources-2026-10-24.md) retains the historical
integrity failures for these three sources. Their deployed cause, including any
EXIF processing, has not been established. The later [three-source consent
follow-up](live-sources-2026-10-24.md#experimental-source-consent-follow-up-freeze09)
passed for the selected originals after explicit permission and manual retry.

## Install a source file

1. Open **Plugins** from the application menu or footer (under **More** in compact views). From **Sources**, you can also open **Plugin details** for the selected source.
2. Select **Add plugin…** and choose one `.cs` file. MeowChan copies it into
   `<active profile>/plugins` after the same per-file checks the folder scan applies:
   a single `.cs` source file that is a regular file (not a folder or link), not empty
   and not larger than 4 MiB. It never overwrites an existing file of the same name and
   runs nothing; the new entry is selected, and its steps say what comes next.
   Alternatively select **Open plugin folder** and place the file there yourself (the
   displayed directory is `<active profile>/plugins`, independent of the media download
   directory): the result is identical, because **Add plugin…** is only a checked copy.
3. The file must be one complete `.cs` file directly in that directory. Include all needed
   `using` directives and exactly one public, concrete plugin entry with a public
   parameterless constructor. A project file or a directory of partial sources is
   not the drop-in format.
4. Restart MeowChan to build, describe and activate a valid new candidate. A failed
   candidate remains visible with its path and diagnostic. Refreshing the catalog
   during a session does not activate newly discovered code.

The bundled compiler targets C# 14/.NET 10. It does not run user MSBuild projects,
NuGet restores, analyzers, source generators or plugin initializers. Implicit
usings are not generated. The drop-in build has no `#load` or arbitrary dependency
resolution and does not allow `unsafe`. See the [compiler implementation
notes](../../MeowChan.PluginCompiler/README.md) for its delivered reference set.

A prebuilt plugin uses a verified `.plugin.json` bundle, not a loose DLL alone;
see [bundles and resources](hosting-and-resources.md#prebuilt-bundles).

If you copy a supplied example to edit it, its IDs still identify the same plugin
and source. The local file must not silently displace the supplied candidate.
Select the intended candidate explicitly when the catalog reports a conflict.
Changing IDs creates a different plugin/source identity; do that for a genuinely
new source, not as a way to bypass an update or recover existing watches.

## Edit and test

In the selected source-file candidate, expand **Developer details** and use
**Source, editor and test**. **Open in editor**
opens the saved source externally; MeowChan does not contain an embedded code
editor. Editor preferences accept an executable and one argument per line, with
`{file}`, `{line}` and `{column}` placeholders. A custom argument template must
include `{file}`. These are literal process arguments, not shell commands. Leave
the executable empty for the default application; the folder action remains a
fallback if editor handoff fails.

Save the file in the editor, then choose **Build and test**. The compiler reads
the saved bytes. The separate test worker validates the entry/description and
settings; its successful result does not replace the active production worker.
The delivered compiler needs no installed .NET SDK.
Compiler diagnostics retain the source path, line and column when available.

For a source plugin, enter a supported thread or board URL and choose **Fetch test
URL**. This is a metadata probe in a test worker: it creates no watch, archive
entry or original-media download. The normalized result distinguishes posts,
attachments, catalog entries, provider waits and failures. A preview of the first
100 entries is a UI limit; it is not permission for a parser to truncate results.
The probe uses the same host HTTP policy and may consume provider request capacity.
Use small local fixtures while developing.

To use the tested build for downloads, explicitly choose **Use this build next
start**, restart MeowChan, then add the supported URL in Downloads. A test or
**Refresh status** does not activate the tested build.

**Cancel operation** cancels the test; late results are ignored. For downloads and
persistence across restarts, follow the [full source validation path](validation.md#source-and-filter-validation).

## Understand the selected version

| State/action | Meaning |
| --- | --- |
| Active | The build and matching configuration currently selected for production |
| Unsaved draft | Edits in the settings form; active values are unchanged |
| Save for next start | Persist validated plugin/source settings for the next app start |
| Use this build next start | Explicitly select a candidate for startup; does not hot-swap it now |
| Saved for next app start | A pending build/configuration selection |
| Use last good saved build next start | Select a retained good build with its matching configuration and pin the rollback |
| Last good saved build pinned | Startup keeps that selected fallback until another candidate is explicitly chosen |
| Enable plugin / Disable plugin | Change availability now, using the already selected valid build; do not activate a pending test build or pending settings |

A selected update that fails at startup leaves the plugin unavailable with a
reason. The host retains the last good version for an explicit rollback; it does
not quietly execute old code after a broken update. A successful build is not an
activation decision. Changing source bytes, compiler/framework/SDK references or
compile options changes the compilation fingerprint; editing ordinary settings
or a file's timestamp alone does not.

Duplicate plugin/source IDs and overlapping URL ownership are conflicts, not a
filename priority rule. Missing or disabled plugins keep saved configuration,
grants and references. Their absence does not delete captured posts or saved
images. Existing offline reading and export should remain available; restoring
work does not grant a source a new watch lifetime or reset media retry deadlines.

Plugin and source settings take effect at the next app start. Image-filter
parameters belong to their media rule and affect new decisions after that rule is
saved. See [settings and grants](filters-and-settings.md) before enabling a filter.

## Updates of bundled plugins

An app update or rebuild replaces the bytes of bundled plugins. At startup the host
compares each new bundled build with the last approved one. An **in-place update** is
taken over automatically, without **Review bundled repairs**: the new build is the same
manifest file in the running app's own `plugins` folder (same path, so the same
identity), it matches the app's delivery record (checked again under the profile
write lock), the plugin already ran there before, it is the only candidate and not
pinned. Such an update keeps the plugin's existing rights: filter grants, the
size/MD5 difference permission of its sources, source owner choices, settings and a
confirmed repair. Its description may change as long as it adds nothing: no new
source, host, host purpose, route, capability, filter, data access or file type, the
same plugin ID, SDK version and settings forms, and no switch from blocked to
available. Removing or narrowing is fine; names, version label, descriptions, author
and documentation links and information texts may change. The description is
compared field by field; anything the comparison does not recognise needs a review.
The log records one line per update that carried rights or a description change
over this way.

Previously enabled official Booru plugins can also follow a verified compatible
build across installation folders, including Release and Debug. This works on an
ordinary start when both builds match their delivery records and the existing
sources keep their settings and access declarations. The supported additions
of AIBooru to Danbooru and Gelbooru.com to Gelbooru 0.2 start disabled on upgrade.
Changed code requires renewed approval before it can use an existing account.

Outside these automatic updates, review is required for a build from another
folder, a user-installed plugin, a first activation, and a description change
that expands access. A build
from another folder that would keep existing rights stays off until you review it in
**Review bundled repairs** and explicitly authorize those rights for that exact new
execution revision. A description change that adds capabilities, routes, hosts,
filters or changes settings forms requires a separate, explicit decision. For a uniquely proven
bundled target with the same source identities, **Review bundled repairs** now
shows that review in the same dialog: compare the old and new declaration, correct
settings in the embedded form, and acknowledge the changes. Any existing special
rights require their own confirmation; ordinary repair cannot bypass either decision.
The host can also offer a change review for the verified Endchan bundle that
adds Magrathea. That exception is specific to the recognized source split; it
does not make arbitrary source-ID changes reviewable.

**Save reviewed plugin for next start** records the exact reviewed build and
validated settings without live activation. Restart the app after saving. The old
release/configuration and the pre-selection backup remain available; nothing in
this dialog deletes or resets the profile. Paths, execution hashes and exact JSON
are under **Technical details** rather than obscuring the review.

Missing delivery proof, conflicting source ownership, ambiguous candidates, changed
source identities or a pinned rollback remain blockers. A stale preview must be
reloaded; it never silently changes the build or permissions being approved.

If MeowChan cannot verify a compatible replacement for the Danbooru build
from your 1.1.0 profile, the last good selection remains available for recovery.
If the old build file is still intact in the profile cache, open **More → Plugins → Any type
→ Danbooru**, then open **…** in the plugin details and choose **Use last good
saved build next start · 1.0.0**. The label shows the plugin version (1.0.0)
shipped with app and SDK version 1.1.0. Restart MeowChan to restore only the
old Danbooru adapter with its saved settings, without enabling AIBooru or
granting account access.

### SDK 1.0.0 to 1.1.0 transition

SDK 1.1.0 adds the booru post-search contract and the metadata-only
`PluginDescription.DeclarationStatus`; both are additive, so a bundled build that
changes nothing but its declared SDK version from exactly `1.0.0` to exactly
`1.1.0` is treated as follows.

At startup it is activated automatically, keeping its enable state, settings, filter
grants, restricted sources and source ownership, and without a new rights review,
when all of these hold:

- the description is byte-identical to the approved one except for `sdkVersion`
  `1.0.0` → `1.1.0`;
- it is the same candidate at the same path in the same delivered slot, it is the
  only present candidate of the plugin, and the plugin is not pinned to a rollback;
- the active or last good release is exactly the approved 1.0.0 predecessor, and no
  different build or settings choice is pending;
- the app's delivery record matches the current bytes, checked again under the
  profile write lock;
- no other plugin claims its sources, and the settings that will be activated are
  valid for the new build;
- if the plugin has a confirmed repair, that repair targets the 1.0.0 predecessor,
  and a saved rights authorization (if any) still matches the current rights; the
  saved authorization is cleared when the repair moves to the new build;
- no 1.1.0 build has been activated for this plugin before.

Without a confirmed repair, nobody reviews the rights again in this case: the new
bytes keep existing filter grants and restricted sources. This is accepted because
the bytes are checked against the delivery record of the same app and the
description is otherwise unchanged.

The exception applies only to this exact change and only once per plugin. Reverse
(`1.1.0` → `1.0.0`) and unknown versions, an SDK change combined with any other
description difference, and any later rebuild after a 1.1.0 build was activated
(also when that build later failed to load) follow the ordinary rules above: an
SDK version change is never accepted again without review. If the startup check refuses an
SDK-only build, **Review bundled repairs** shows the ordinary reason (source owner
conflict, incompatible settings or existing rights) and its confirm or authorize
action, not a blocked description change.

## English and German labels

The labels below come from the implemented [plugin localization
catalog](../../Desktop/Localization/PluginCatalog.cs) and [Sources
catalog](../../Desktop/Localization/SourcesCatalog.cs).

| English | Deutsch |
| --- | --- |
| Actions | Aktionen |
| Open settings | Einstellungen öffnen |
| Source and watches | Quelle und Watches |
| Developer details | Entwicklerdetails |
| Show developer details | Entwicklerdetails anzeigen |
| Copy technical details | Technische Details kopieren |
| Open plugin folder | Pluginordner öffnen |
| Show details | Details anzeigen |
| Plugin details | Plugin-Details |
| Back to source | Zurück zur Quelle |
| Show in Plugins | In Plugins zeigen |
| Source, editor and test | Source, Editor und Test |
| Open in editor | Im Editor öffnen |
| Build and test | Bauen und testen |
| Fetch test URL | Test-URL abrufen |
| Cancel operation | Vorgang abbrechen |
| Save for next start | Für nächsten Start speichern |
| Use this build next start | Diese Fassung beim nächsten Start verwenden |
| Use last good saved build next start | Letzte gute gespeicherte Fassung beim nächsten Start verwenden |
| Enable plugin / Disable plugin | Plugin aktivieren / Plugin deaktivieren |
| Revoke access | Zugriff widerrufen |
| Stable | Stabil |
| Beta | Beta |
| Experimental | Experimentell |
| Original declaration | Originaldeklaration |
| Allow provider size and MD5 mismatches | Abweichende Anbietergröße und MD5 zulassen |
| Shared worker crashes before isolation | Abstürze im gemeinsamen Worker bis zur Isolation |
| Runs in its own process after repeated crashes | Läuft nach wiederholten Abstürzen im eigenen Prozess |
| Scheduled to use its own process at the next start | Eigener Prozess für den nächsten Start vorgesehen |
