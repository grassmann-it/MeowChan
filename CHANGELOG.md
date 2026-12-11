# Changelog

## 1.2.0

### Highlights

- **Downloads dock and mini reader**
  Read replies inline in **Posts**. **Media** always shows a grid of saved
  files. Select a tile to open a resizable stage above or beside the grid for
  photos and video playback. Press **Esc** or select the same tile again to
  close the stage. **←** and **→** move across row boundaries. Right-click a
  tile or the stage for the full media menu, including rating and tagging,
  export, file and path copying, and opening the associated post when available.
  When docked left, the media stage sits outside the posts or media grid.
  Automatic placement moves the dock below Downloads in narrow windows.
  The redesigned **Info**
  tab shows watch status, source and storage details. Thread Info gives direct
  access to Gallery, Archive and HTML export. Board Info shows download rules,
  and Booru watcher Info shows findings and the last check report.

- **Details on any edge**
  Drag the details header or use its menu to dock left, right, above, or below
  the list in Downloads, Booru, Media, Archive, Reader, and Tagging. The top
  dock sits below the page toolbar and shares its remembered height with the
  bottom dock.

- **Booru sources and search watchers**
  AIBooru, e621, e926, Safebooru.org, Konachan, yande.re, Derpibooru and
  Gelbooru.com join Danbooru. Each search tab holds its source and instance.
  A new tab shows available sources and their instances. A separate
  Experimental template can be configured for a private HTTPS Szurubooru
  instance. Manage supported search watchers in Downloads.

- **Offline photo similarity**
  Find similar saved photos from Media or Gallery, with an optional local index.

  Find visually similar photos offline with **Find similar…** from the context
  menu of any locally saved original photo in **Media** or the
  **Gallery** (excluding animations, preview-only entries, missing files
  and multi-selections). **Similar photos** shows the selected match in a large
  preview. Press **Enter** to compare it alongside the original. Results show
  similarity, grouped occurrences and indexing progress, and can open in the
  Gallery or their thread. The **Local photo similarity index**
  starts off under **Settings → Storage and limits** alongside eight tuning
  limits (bit distance 0–64 / default 8, max results 1–500 / default 100,
  background CPU target 5–100% / default 50%, concurrent jobs 1–2 / default 1,
  max file size 1–64 MiB / default 32 MiB, max resolution 1–40 MP / default
  24 MP, decoder buffer budget 8–128 MiB / default 32 MiB, and disposable
  `media-phash.db` cache limit 8–512 MiB / default 64 MiB). Indexing shares the
  media-folder background read budget, respects the tray pause profile, yields
  to user activity and foreground gallery decodes, and enforces Booru content
  rules and preview privacy at every step (immediately cancelling and
  withdrawing displayed results and titles when rules change).

- **Fewer checks of unchanged media**
  Saved files on ended or paused threads are checked fully when a change is
  detected or the files are exported.

  **Check saved media from ended threads only when changed** (on by default)
  checks file metadata only occasionally for ended threads and paused,
  unwatched or unreachable sources. A detected change or an export triggers a
  full check. Turning it off restores the previous background check schedule.

- **Measured performance**
  In a retest on a Linux development machine with 800 threads and
  50,000 media entries, the first visible Media tile appeared 585 ms after
  navigation. The window accepted keyboard input 65 ms after restore. After
  restarting with a populated cache, the Archive list appeared after 719 ms
  and the first Media tile after 736 ms. During
  development on Linux, background CPU use dropped by about 90% compared with
  an earlier internal 1.2.0 build. In internal daily use, memory use was about
  1.3–1.8 GiB, down from 2.7–3.6 GiB in earlier internal builds. These figures
  do not compare 1.2.0 with 1.1.3. [Performance details](docs/releases/v1.2.0.md#performance)

### Added

- **Customizable toolbars**
  Choose, order and pin actions in Reader, Archive, Downloads, Media and
  Gallery.

  Customize the toolbars of the reader, the archive results, Downloads, the media library header and the gallery: right-click a bar (or press the menu
  key) and choose **Customize toolbar…**. Choose which actions stand on the bar and which always sit under **More (⋯)**, pin actions so they leave the
  bar last when the window is narrow, reorder them by dragging the handle or with Alt+↑/↓ (⌥ on macOS), and show icons only or icons with text.
  **Restore defaults** brings back the work view's layout. The choice is saved per profile and included in the settings export.

- **Window materials**
  Choose a translucent material, tint and opacity for app chrome under
  **Settings → Interface → Effects**.

  **Window material** under **Settings → Interface → Effects** is off by
  default and does nothing until you choose a mode: **Automatic** (Mica, then
  Acrylic, then Blur, then opaque), **Mica (Windows 11)**, **Mica Alt
  (experimental, Windows 11 build 22621 or later)**, **Acrylic**, **Blur** or
  **Transparent**. Material is an accent only: choose which chrome areas use it
  (title bar, sidebar and navigation, docks and toolbars, settings and About);
  content, the viewer, gallery grids, video, menus and popups stay opaque. Set the
  opacity (default 80%, range 50–100%) and a subtle grain. Effects pause in
  full screen, high contrast, system power saving, reduced transparency and
  while a video is visible, and optionally on battery or in remote sessions.
  macOS offers a system blur only; on Linux blur needs KWin. Unsupported modes
  are greyed out with the reason.

- **Optional visual effects**
  Set the viewer background, media-based accent, motion and elevation under
  **Effects**.

  Optional effects, all off or neutral by default: a **Viewer background** from
  the shown medium (**Blurred media** or **Ambient glow**, intensity 0–100%,
  default 40%), **Accent color from medium** (System, From medium or Custom),
  a **Motion** setting (Auto, Full, Reduced, Off) with animation duration and
  curve, **Elevation shadows and focus glow**, a Windows 11 **window border
  color**, and **Disable effects on battery or remote desktop** (on by default).

- **Theme Studio and theme packs**
  Import color schemes, preview and adjust themes, and share fonts, icons and
  mascots in a theme pack.

  **Theme format v2, imports and theme packs.** Themes can describe both light
  and dark variants with palette aliases, shape, density, type, motion,
  elevation and reader colors (see `docs/theming/README.md`); version 1 files
  keep working. **Import theme…** reads Base16 and Base24 (`.yaml`), KDE color
  schemes (`.colors`), Visual Studio Code themes (`.json`, `.jsonc`), Windows
  Terminal schemes and GTK/libadwaita colors (`.css`), shows an import report
  and fits colors for readable contrast before you apply them. On Linux,
  **Import from desktop…** lists installed KDE and GTK themes. **Export theme
  pack…** and **Import theme…** also handle `.meowpack` packages that bundle a
  theme with fonts, icons and a mascot; a license is required, and packages are
  checked against size limits before anything is installed. The theme studio
  (**Customize colors…**) previews drafts live with **Try in window** and has a
  **Fix contrast** action. Choose the interface, reader and monospace fonts,
  control rounding (default 100%, range 0–150%), row density (80–125%), text
  scale (90–150%), overlay shadows, animation duration and curve in
  **Settings → Interface**, and use your own mascot (with a required license) in
  the header and tray. Limits sit under **Settings → Storage and limits**.
  Theme sharing through the marketplace comes later.

- **Recoverable trash for Gallery and Media**
  Move eligible originals to a private trash folder on the same volume. Undo
  the move or restore files when the original path is free. Windows, Linux and
  macOS support confirmed permanent deletion from Trash and for a selected
  image in Media. Emptying Trash keeps favorites, ratings, tags and album
  members by default. Windows automatic deletion starts disabled.

- **Compare duplicate and conflicting imports**
  Review the active file and the import candidate in a large image comparison
  with linked zoom and pan. Dimensions, file size and date appear when available.

- **Media Privacy for local previews**
  Turn on **Blur local media previews** under **Settings → Reading & media**
  and choose the areas to cover. Hover or hold **V** to reveal a preview
  temporarily. The open Gallery image stays clear.

- **Drag and drop across the app**
  Import files and links, copy originals out, and organize albums, tags or the
  tagging queue by dragging.

  Drag and drop: drop files, folders and thread links onto MeowChan to import
  them or add threads, drag a tile out to copy the original into a file manager,
  Shift-drag a tile to the album target or **Check in a collection…**, drag
  your own tags onto tiles, and reorder the tagging queue and album members.
  Link files (`.url`, `.webloc`, `.desktop`, `.txt`) can be dropped too.

- **Color picker**
  A color picker with spectrum, palette, hex, RGB and HSV and a live contrast
  check replaces the plain color fields for the accent and theme colors.

- **System notifications**
  Get download, import and export notifications in the background, with optional
  quiet hours.

  System notifications report finished downloads, imports and exports while
  MeowChan is in the background, with a per-minute cap and optional quiet hours
  under **Settings → Notifications**. Where the system backend is unavailable,
  MeowChan falls back to in-window notifications.

- **Offline release notes**
  Open What's new from the About window to read the installed version's changes offline.

- **Unified source and plugin search**
  Search and filter sources and plugins in one place, and open their details
  from the results.

- **Edit thread tags in Gallery**
  Open the Thread section at the bottom of the gallery's Tags sidebar to add
  or remove thread tags.

- **Source maturity in Plugins**
  Danbooru, AIBooru, e621 and e926 are Stable. Safebooru.org, Konachan, yande.re,
  Derpibooru and Gelbooru.com are Beta. Source details explain partial support
  and account requirements. Upgrades keep saved enable and permission choices.
  See [source maturity tiers](docs/plugins/using-plugins.md#source-maturity-tiers-stable-beta-experimental).

- **Header taglines**
  New localized taglines rotate in the header according to your preferences.

- **Gelbooru.com searches and posts**
  Approve account access to search Gelbooru.com and open individual posts.

  Enable Gelbooru.com in Sources and approve access for searches and single posts
  using an API key and numeric user ID. Gelbooru.com watchers are unavailable in
  1.2.0; account approval does not enable them.

- **Derpibooru support**
  Search Derpibooru by tags or look up a single post by link or ID. An API key
  is optional.

- **Experimental Magrathea source**
  Follow Magrathea boards and threads and save originals with the bundled
  Endchan build.

  With the new bundled Endchan build, follow boards and threads and save originals
  from Magrathea as a separate experimental source. Supported older bundled
  Endchan declarations can migrate to the new build; this is not guaranteed for
  manually installed or differing builds.

- **Process and app disk-read counters**
  Compare app reads against the operating-system total and track sustained
  unattributed reads.

  **Status → Performance** pairs comprehensive app-side disk-read accounting
  (across storage, manifests, media library, archive exports, native transfers
  and plugins) with operating-system process read counters (Linux `/proc/self/io`,
  Windows `GetProcessIoCounters`, macOS `proc_pid_rusage`), showing app reads,
  total process disk reads and unattributed reads in binary units. A diagnostic
  note appears after consecutive completed minutes (default 2, range 1–60,
  **Sustained unattributed disk read duration**) at or above
  **Unattributed read warning threshold (MiB/min)** under
  **Settings → Session and window → Statistics** (default 64 MiB/min, range
  1–16384). Performance TSV exports and `MEOWCHAN_PERF_MINUTES_FILE` now write
  66 columns (`proc_disk_read_mib`, `disk_read_unattributed_mib`,
  `proc_disk_read_source`), keep existing 63-column log files intact by
  continuing in a `.schema-66` sibling file, and preserve sub-minute `final`
  rows separately across Performance tab switches.

- **Per-source download limits**
  Give a busy source its own transfer cap within the global limit.

  Under **Settings → Downloads**, **Parallel downloads per source** caps how
  many transfer slots a single source may use within the total limit (default
  256, range 1–256). The default adds no cap beyond the total limit; lower it
  so that a busy source cannot fill the whole queue.

### Improved

- **First-frame navigation and Downloads warm start**
  Open any main page from the first main-window frame. Downloads can show
  cached rows while the profile is verified and live state is restored.
  It retries when the profile is briefly busy, can use the previous valid
  snapshot and keeps the preview until the live list appears. Controls that
  need verified profile data become available when verification finishes.

- **Redesigned startup dialog**
  A theme-aware mascot sits beside the app name, version and tagline. The
  dialog follows the startup phases, shows highlights from this changelog
  and offers **Report a bug** and **Support development** (via PayPal).

- **Calmer workspace layout**
  A clearer hierarchy for surfaces, type and bars leaves more room for content.

  A new design direction: soft surface steps instead of outlines, a calmer
  typography scale, slimmer bars, icon-only footer buttons on request, a denser
  media grid with a configurable gap (default 8, range 0–32 dip) and optional
  extra caption lines, empty states with Mila and Simba, one page header across
  pages, and platform-aware dialog button order (primary action left of
  Cancel on Windows and KDE, right elsewhere). **Use system accent color** and
  **Use system font** are opt-in.

- **Live watch status in the Reader**
  The header shows the current status, such as **Watching**, **Checking…** or **Saving n of m**. Open
  the status to see the last and next check, run **Check now**, retry missing
  media or jump to Downloads.

- **Video hover in the Reader**
  Hover over a saved video in the full or mini reader to play a muted loop
  when motion, access and playback settings allow it. Larger clips or
  disabled autoplay can use a sequence of stills when available. Explicit
  playback has priority over hover previews.

- **Adaptive media bottom dock across Media, Reader, Tagging and Booru**
  The sidebar docks below the content in narrow windows. File details such
  as dimensions, size and duration appear next to the preview when available,
  with tags and actions close at hand. Each page remembers its dock height.

- **Booru image and page navigation**
  Step between results or change pages independently in the shared Booru
  toolbar. Enter a page number to jump directly to it. In Gallery, the
  resizable **Posts** dock under **Details** can show the current page as a
  grid or a list. Choosing an item moves the large view to that post.

- **Booru video and post info**
  Use **Play video** to play supported clips in the preview when source access
  and content rules allow it. Expand the **Info** dock in **Details** to see
  the selected post’s facts.

- **Booru preview privacy**
  The profile remembers whether preview privacy is on. Hover over a blurred
  preview or hold **V** to reveal it temporarily. The thumbnail and large
  preview of the same result reveal together.

- **Reader search and navigation**
  Filter posts, refine and revisit searches, and jump to a day or open the
  thread overview.

  Reader find has options for case, whole word and regular expressions,
  post filters (with media, with replies, own tags, author or post ID), F3 and
  Shift+F3, a result list and a search history (**Find history size**, default
  12, range 0–50). **Thread overview** shows counts, media and external links,
  and **Jump to day…** opens a calendar of the thread's posting days. Threads
  without a subject get a readable title from the opening post. The Reader
  settings popover has View & Text, Media and Videos tabs.

- **Thread favorites in Reader and Downloads**
  The heart before the thread title in the Reader and the Downloads dock
  toggles the thread’s favorite state. Both views show the same state.

- **Manage own tags in Reader**
  Apply frequent tags from the joined tag bar and filter the archive from a tag.

  Own tags in the Reader sit in a joined-pill bar: click a tag to filter the
  archive, remove it with × and undo. **Often used** suggestions
  (**Quick tag suggestions**, default 8, range 0–24) speed up tagging, and
  **Manage own tags** can show only the tags of the current thread.

- **Tag kinds and parent tags**
  Organize own tags and review source-tag or tagger suggestions before adopting
  them.

  Own tags can have a **kind** (Artist, Character, Work / series, General, Meta)
  and **parent tags** (default up to 8 per tag), and are managed in **Manage own
  tags** with an **Artist overview…**. **Preview tag adoption…** lets you review
  Booru source tags and tagger suggestions before they become private tags.
  Filter the media page with `kind:artist` or `booru-artist:name`, and keep
  searches with **Saved filters** (default 128, range 8–1,024). Source
  categories that a Booru does not really provide are shown as unknown.

- **Find similar saved video posters**
  Compare a saved video’s cached poster with visually similar images.

  **Find similar…** (Alt+S, ⌃⌘S on macOS) also works for saved videos when
  **Include saved video poster images** is on. It uses only poster images
  that already exist in the cache and never decodes a video. The Similar photos
  window shows file size and dimensions and can **Compare** a match with the
  original.

- **Quick tagging in Gallery**
  Keep quick tagging active with the Tags panel collapsed and use shortcuts to
  continue.

  The quick-tag mode of the gallery stays active when the Tags panel is
  collapsed; **Tag input** returns to the field. New default shortcuts cover
  starting tagging, the next untagged medium and copying tags from the previous
  medium.

- **Shared page headers**
  Archive, Media, Plugins and Status put the title, main action and **More** on
  one row.

  Archive, Media, Plugins and Status share one page header: the title, one primary
  action and a "More" menu on a single row. Under Interface, set how much room the
  title keeps before the actions move below it.

- **Slim footer and status line**
  The status line and navigation share a 40 px band, with an icon-only option.

  The status line and the footer buttons now share one slim 40 px bottom band. Under
  **Settings → Appearance** you can show the footer buttons as icons only (names and
  shortcuts stay in the tooltips) and set how much width the status text keeps
  before the buttons shrink (default 144, from 80 to 480).

- **Light, Dark and Classic themes**
  Light and Dark distinguish surfaces by tone. The earlier palette is available
  as Classic.

  The Light and Dark themes have a new surface ladder: page, panels, fields and
  popups are told apart by lightness instead of outlines, Dark no longer uses pure
  black, and fields are lighter than the page in Light. The earlier look stays
  available as **Classic (dark)** and **Classic (light)** under **Settings →
  Interface → Theme**.

- **Theme-aware Gallery and media controls**
  The Gallery, filmstrip, video controls and media overlays follow Light,
  Dark and custom themes, including high-contrast settings. Classic Light
  keeps status text readable on hover.

- **Quieter borders**
  Icon buttons and surrounding surfaces use fewer outlines.

  Icon buttons no longer carry an outline, and panels, sections and the title and
  footer bars are set apart by their surface instead of a frame. Buttons that
  say something keep their outline.

- **One accent action per view**
  The main action uses the filled accent style. Empty-state actions use the
  standard button style.

  The accent colour is used more sparingly: the empty-state buttons in
  Downloads, Boards, Archive, Sources and Plugins are normal buttons, so a view
  has one filled primary action, and "Chan" in the title bar is no longer
  accent-coloured.

- **Consistent typography**
  The interface uses one type scale, two weights and tabular digits for
  counters.

  Typography now follows one scale: only the regular and semi-bold weights, tabular
  figures on counters and tables, and the title-bar tagline is no longer italic.

- **Source setup and repair**
  Choose bundled sources during setup and review any startup repair before it is
  applied.

  Choose which bundled sources to enable during setup. If a bundled plugin needs
  repair, review it from the startup warning and confirm it for the next start.

- **Clearer plugin status**
  Find plugins by type, see their saved state and open relevant next steps.

  The Plugins page groups sources by type. Its overview groups notices by the
  saved on/off state and offers a next-step button where available. Plugin details
  show the selected build and any next step.

- **Manage Booru watchers**
  Count, filter and remove watchers from Downloads and see clearer check
  reports.

  Open **Downloads → Booru Watchers** to see how many watchers you have, filter
  them by status and remove supported watchers from the details menu, the context
  menu or with Delete. Findings and the last check report use plainer wording.

- **Persistent verification receipts**
  Reuse local file verification across restarts and tune receipt lifetime and
  idle checks.

  The download queue keeps verification receipts in the work journal across
  restarts. A fresh receipt can skip rereading an unchanged original. Under
  **Settings → Downloads**, set the receipt lifetime (default 72 hours, range
  1–720) and the idle recheck rate cap (default 60 files/minute, range 1–600).
  Expiry alone does not schedule a check. On Linux, receipts are issued for files
  on local filesystems with fine-grained timestamps and only while no process holds the
  file open for writing; network and FUSE filesystems and macOS keep hashing.
  On the first start after an upgrade, files MeowChan has already verified and
  whose size matches the manifest get a provisional receipt without being read;
  the full check follows spread over the receipt lifetime, within the read
  budget, and replaces it.

- **Background disk-read budgets**
  Limit disk reads for background verification, folder hashing and similarity
  indexing.

  Background rechecks of saved files are capped by a read budget in MiB per
  minute in addition to the files-per-minute rate (default 64 MiB/min, range
  1–256). Receipt checks and the storage check share this budget. It applies
  within large files too. Background folder hashing
  of media folders and optional local photo similarity indexing share their own
  budget (default 64 MiB/min, range 1–4096); gallery and manual folder requests
  read at full speed. Downloads, repairs and retries are not limited by either
  budget.

- **Staggered watch restoration**
  Spread the first automatic checks after startup across a configurable window.

  Restored watches spread their first automatic check over a configurable
  start window (default 120 seconds, range 0–900; 0 starts all first checks at
  once), so a large profile no longer checks everything in the first seconds.
  New watches and **Check now** still start immediately.

- **Shared source plugin workers**
  Bundled sources share worker resources while keeping their contexts and
  permissions separate.

  Bundled source plugins can share worker processes: each runs in its own
  isolated slot in a shared host and reuses its runtime and protocol memory,
  while plugin contexts and permissions stay separate. Plugins and Sources show
  which plugins share a worker. Under
  **Settings → Storage and limits**, set how many delivered source plugins may
  share one worker (default 8, range 1–32; 1 gives every source plugin its own
  process). Own builds, installed packages, filters and taggers always run
  in their own process. The change applies after a restart.

- **Archived 2ch and Wizchan threads**
  Capture archived threads once and use a preview if 2ch no longer serves the
  original.

  2ch / Двач accepts archive thread pages on 2ch.su, 2ch.hk, 2ch.life and
  2ch.org, such as `https://2ch.life/media/arch/2022-09-23/res/471209.html`,
  and Wizchan accepts its archived thread pages. An archive thread is captured
  once, without continuous polling or a false alarm for a missing page, and
  already saved media is not downloaded again. Where 2ch no longer serves an
  original, MeowChan can save the preview image instead and marks the thread as
  archived with previews only; a preview is never shown as the original and
  the original replaces it if it becomes available. A setting turns this off.

- **Grouped advanced limits**
  Related technical settings now open together and can be reset as a group.

  Technical limits in Settings are grouped: **Advanced: storage & performance**
  (Downloads), **Advanced: background, tray & pacing** and **Advanced: plugin
  processes** (Storage and limits). They start collapsed in Barebones and
  Simple, open in Advanced, and open on their own for changes, errors or
  search hits. Each group has **Reset group…**; labels name their units.

- **Plain-text Reader replies**
  The Reader recognizes plain-text replies such as `>>123` and can link to
  captured posts even when the source did not provide a hyperlink.

- **Predictable toolbar overflow**
  Adaptive toolbars hide labels in stages as space tightens. Higher-priority
  actions keep their labels longer. Toolbars move eligible actions into
  **More** in a fixed order, and some actions always stay in the menu.

- **Labels in Downloads and Booru**
  Toolbar actions show labels while space permits. The next watch check keeps
  its full accessible name.

  The Downloads details bar shows labels beside its action icons while the row
  has room; **Check** names the next watch check in its short form, with the
  full wording in the tooltip and screen-reader name. Optional actions such as
  **Export** and **Retry missing media** move into **More** first when space
  runs out, then labels give way from right to left; the details column can be
  widened up to 1200 pixels. The Booru gallery toolbar likewise labels its
  open-post and new-window actions while the bar has room.

- **On-demand language packs**
  The ten preview languages are stored compressed in the app and load only when
  you choose them.

- **Usability and accessibility**
  Includes searchable lists, clearer focus and keyboard actions, and more
  readable status and progress displays.

  Cross-app usability and accessibility polish: non-secret Booru account fields
  (usernames and Gelbooru numeric user ID) display in plain text with undo and
  Danbooru user-agent input trims spaces and submits on Enter; live search and
  filtered empty states in **Manage own tags** and **Reading history**; calmer
  footer progress and clipboard paste button in the **yt-dlp** import dialog;
  `Ctrl/Cmd+F` (search) and `Ctrl/Cmd+S` (save) plus clean button gating in
  **Keyboard shortcuts**; aligned compact headers and `Ctrl/Cmd+C` copy support
  in **Statistics**; version-copy confirmation and link tooltips in **About**;
  two-stage Escape and focus handoff in **First-run setup**; keyboard-selectable
  paths, SHA-256 hashes and occurrences in **Download storage**, **Profiles**,
  **Media occurrences** and **Media size overview**; filter previews and
  double-click activation in **Media collections**; IME-safe Enter in the
  **Person editor**; selection count and progress in the **Contact sheet**;
  consistent Sparkline axes and disabled-button tooltips on **Performance** and
  across dialogs; safer destructive-button placement away from Close/Cancel; and
  platform- and locale-aware shortcut tooltips (`⎋` on macOS).

- **Download bandwidth for new profiles**
  New profiles start with a combined download bandwidth limit of 5 MiB/s.

### Fixed

- **Confirm moved download folders**
  Relink affected threads to saved files in a confirmed folder and see grouped
  diagnostic summaries.

  Threads whose saved files MeowChan cannot yet match to the confirmed download
  folder show **Confirm storage location**. Choose **Confirm storage location
  (n)** in the **⋯** menu next to **Add** in Downloads, or in a thread's context
  menu, to confirm the folder once for all affected or all selected threads;
  the same action is on **Status → Diagnostics**. MeowChan checks locally, counts
  files that are already there as saved, queues only missing ones and never
  downloads existing files again. The status line shows progress, and
  **Cancel storage check** stops between two threads. Adding threads, saving
  settings, the Tagging queue, retry and pause keep working during the check.
  On restart, matching files at their expected path are adopted from file
  metadata and a valid receipt. Moving a download folder on the same volume
  also unbinds legacy journal rows whose stored SHA-256 cannot be verified
  against a matching copy so they properly offer **Confirm storage location**.
  Diagnostics groups entries of the same kind — including known classified
  failures such as HTTP 429 or 404 — under localized summaries while keeping
  individual details, text filtering and table sizing intact.

- **Plugin worker recovery**
  Workers retry after crashes and can isolate a repeatedly failing plugin build.

  Plugin workers recover automatically in the background after an unexpected
  exit or lost channel using shared backoff (1/5/30 s) and restart limits,
  instead of leaving an active source stalled until the next call. Regular
  disable/unload and shutdown never trigger restarts; when consecutive failures
  exhaust the budget, **Plugins** offers an explicit **Retry** action. When
  repeated crashes in a shared worker can be attributed unambiguously to one
  active plugin slot, that plugin build runs in its own process for the rest of
  the session while sibling plugins remain in the shared worker (conservative
  attribution excludes idle slots, concurrent calls and load/unload errors).
  Configure the threshold via **Shared worker crashes before isolation** under
  **Settings → Storage and limits → Advanced: plugin processes** (default 2,
  range 2–10; applies after restart). The Plugins page distinguishes live
  isolation from pending isolation for the next start.

- **Missing media retries**
  Automatic HTTP 404 and 410 retries have a limit even for active watches.
  A manual retry requests each selected missing file once.

- **Rate limits and browser checks**
  Downloads honor cooldowns across repeated HTTP 429 responses and validate
  saved media.

  Repeated HTTP 429 responses without `Retry-After` now keep escalating across
  host cooldown expirations until the host has stayed quiet for **Quiet period
  for resetting the HTTP 429 counter** (default 10 min, range 1–60 min),
  alongside **Initial download pause after HTTP 429** (default 15 s, range
  1–60 s) and **Maximum download pause after repeated HTTP 429** (default 300 s,
  range 60–3600 s) under **Settings → Storage and limits → Advanced: background,
  tray & pacing**. Marked Cloudflare and browser-challenge pages (including
  CAPTCHA responses on 429/503/200) are identified as browser checks, honor
  `Retry-After` and host cooldowns, and avoid blind immediate retries. Chan
  download workers reject non-media HTTP successes and validate media
  signatures before publishing files.

- **Network history in the background**
  Hidden or minimized windows keep collecting network history for the next time
  they are shown.

  The network history graph keeps recording while the window is hidden in the
  tray or minimized; only drawing pauses, and restoring the window shows the
  collected history. The tray update interval now serves the tray tooltip
  alone.

- **Undo and hidden media panels**
  Watch-removal Undo stays available and hidden panels stop playback and pending
  media work.

  Watch-removal **Undo** notifications use a dedicated stack so regular toasts
  cannot push the 10-second Undo card out early, even when info popups are off.
  Hidden or minimized Media panels cleanly cancel pending decodes, timers and
  video autoplay.

- **Reliability and workflow fixes**
  Includes original-file retries, safer Booru previews, batch cancellation and
  clearer error feedback.

  Reliability and everyday workflow fixes: retrying available originals from
  metadata-only Booru search rows; stricter Booru content boundaries across
  restored tabs, ratings, audio probes, manual import deduplication, tag
  suggestions and Danbooru posts with incomplete tags; batch-only cancel in
  **Download link collection** (even during pending native clipboard reads);
  confirmed counts when stopping batch imports or trash purges in **Managed
  images**; localized error feedback in folder pickers, archive media tiles
  (separating checksum errors from decode errors) and **About → Licenses** (with
  in-place **Retry**); immediate offer refresh when clipboard limits change
  while preserving dismissals; preserving commas in dropped `file:` URIs without
  blocking on UNC shares; clearing bookmark-note validation banners as soon as
  notes become valid; dismissing the Reader changes dialog directly on Escape;
  clearing stuck `"Loading…"` backlink headers on error; and preventing future
  clock timestamps from delaying automatic 24-hour update checks after clock
  correction.

### Platforms

- **Windows and macOS validation**
  Release validation on Windows and macOS uses automated checks. The macOS
  packages are ad-hoc signed and require first-launch approval on some systems.

- **Windows download read timeout and plugin restart delay**
  The first stalled download read honors its timeout. Plugin workers honor
  the restart delay after a failure.

- **Avalonia 12.2**
  The Avalonia update brings loading shimmer and a clearer shortcut recorder.

  MeowChan 1.2.0 runs on Avalonia 12.2 (with Semi 12.1 and Ursa 2.3 themes).
  Tiles show a calm loading shimmer, and the shortcut recorder shows key caps,
  held modifiers and a **Clear recorded shortcut** button.

- **macOS Dock restore**
  On macOS, clicking the Dock icon restores a main window hidden in the tray
  or minimized, keeping its previous state such as maximized.

- **Hardware video decoding**
  Use GPU decoding where available, with a CPU fallback and an option to force
  it.

  Automatic hardware video decoding uses the GPU when possible. MeowChan can
  retry playback on the CPU after a detected failure. If a crash leaves an
  automatic attempt unfinished, the next session uses the CPU. To force CPU
  decoding, choose **Off** under **Settings → Reading & media**; this takes effect
  when you next open a video.

- **Plugin marketplace timing**
  The marketplace is planned for 1.4.0. Local plugin installation is available
  in 1.2.0.

  The plugin marketplace is not part of 1.2.0 and arrives with 1.4.0. Local
  plugin installation and existing plugins are unchanged; saved marketplace
  settings are kept.

- **Upgrade from 1.1.x**
  Close all writers and back up your profile and media folders before opening
  1.2.0. Migration creates a working profile and a verified snapshot next to
  the old profile. Downloaded files remain in place. To return to 1.1.3, use
  a pre-upgrade copy.

- **Upgrade notes and downloads**
  See the [1.2.0 release notes](docs/releases/v1.2.0.md) for upgrade details
  and downloads.

## 1.1.3 — 2026-11-26

- Play selected GIFs in the Reader, Media and Tagging sidebars when interface
  animations are enabled. Booru plays animated previews and samples from the source.
- Look up a public media URL with SauceNAO, IQDB or Google Lens from the media
  context menu. Use **Copy tags as Booru text** to copy the item’s tags in one line.
- Combine **g**, **s**, **q** and **e** ratings in a Danbooru search draft, open
  the last submitted search at its current page in the browser, or open a source
  tag’s wiki page. Hidden Booru tabs and drafts survive a lower opening limit,
  within the saved-tab limit. Restored searches remember the last known result page.
- Press **B** in the gallery to cycle picture backgrounds through Black, Theme,
  White and Checkerboard. Flip the current image or video horizontally from the
  gallery menu. Saving a video frame cancels if you change videos during folder selection.
- Read text-only posts and their saved replies in the Reader sidebar. Replies load
  when the post details become visible. Automatic expansion follows the selected
  post and keeps your reading position. Returning from the gallery restores keyboard
  focus to the Archive results, with the search, page and selected thread intact.
- Open a supported 4chan thread in a third-party archive via a browser link in
  Archive, Reader or Downloads. Repeat checks of 4chan and 8kun catalogs can use
  `If-Modified-Since` to save bandwidth, as can the 4chan board list and board archive.
- Follow the light theme in the media sidebar, give sidebar header buttons a
  consistent appearance and slim down the thread favourite hearts in Archive
  lists and the toolbar. Show a smaller close icon on the active Reader **Find**
  and **Tags** buttons and the destination theme’s icon in the main **⋯** menu.
- Give Media and Tagging tile contents and the reading history dialog more room.
  Update progress more smoothly while checking and copying files on import,
  and preserve commas in existing file and folder paths dropped as text.
- Share sidebar facts with Booru and reach video playback settings from the
  Reader, Media and Tagging sidebar gear. The sidebar preview menu acts on the
  displayed Booru result or Tagging queue entry. Keep quick-tag chips clickable
  during suggestions and cancel pending Tagging playback when minimized.
- Keep the Downloads selection when a right-click on blank space dismisses the
  row menu. An assigned **Choose columns…** shortcut works in narrow windows too.
- Edit the sidebar preview limit in MP and preserve existing pixel values until
  edited. Reset the limit, Reader top spacing and sidebar facts individually.
  Tab through sidebar switches separately, see row focus in Archive, Diagnostics
  and the work views overview, and hear a changed sidebar rating after it is saved.
- Clarify first-run deferral, new-board watch intervals, Booru tag limits and the
  **Stamp** action. Use installed languages for settings recovery and the system
  language, when available, for a failed Linux video startup check.
- Give the Booru media sidebar a drag handle and the shared media panel width.
- Refresh the header taglines.
  A removed fixed choice falls back to `cats`.
- See the [1.1.3 release notes](docs/releases/v1.1.3.md) for upgrade details and downloads.

## 1.1.2

- Use a heart for favorites and five stars for ratings in the gallery. Click the
  selected star again to clear the rating. Keep your position when switching
  between Post and Tags, and load more media from the end of the filmstrip.
- **Changed shortcuts.** In the gallery, Shift+I now toggles facts and Shift+Z
  toggles the info line. In the Booru search field, Enter always searches the
  current tab and Shift+Enter opens a new tab. The 1.1.1 setting **New search
  opens in** has been retired.
- Read past post 50 in an archived thread and jump to distant posts by quote or
  navigator. The thread search shows the current match between the arrows.
  The Saved media sidebar follows the selected revision. The table shows sizes
  in KiB, MiB or GiB and offers the full SHA-256 checksum.
- Share video autoplay, loop and mute settings across Reader, Media and
  Tagging. Rate, favorite or tag saved originals beyond the preview pixel limit
  and see why a preview was skipped in the sidebar or tile. The preview limit
  defaults to 80 MP and ranges from 1 to 80 MP. Remove the **Minimum free height**
  setting from Settings and the Reader’s quick settings.
- Preview and edit tags on the current file in Tagging List or Grid. Continue
  from the next unfinished file, revisit skipped files and see which decision
  **Back** will undo.
- Keep Booru pagination visible, jump directly to a page and move search actions
  into **More** on narrow screens. Edit searches from result tags and retain draft
  searches when restoring tabs. Toggle the Booru media sidebar with Ctrl+Shift+M
  on Windows and Linux or ⇧⌘M on macOS.
- Close Booru **Watchers** and **More**, Reader and Archive popups, and plugin
  action menus with a second click on their opening buttons.
- Preview a thread from a supported 4chan board archive before watching it.
  Name board watchers, set their check interval and use suggested title patterns
  from your local archive. Downloads indicates matches on the other tab and
  shows how many selected entries can be checked or retried.
- Save a rating or tag change on the newly selected medium even while an earlier
  save is in progress. Copy the full filename from the sidebar or gallery, and
  retain the Archive table width across view changes and restarts.
- Keep saved shortcuts on upgrade and refresh shortcut labels when the language
  changes. Update Help and README for the current gallery shortcuts and favorite
  heart.
- Keep the KDE Plasma tray menu steady during transfer updates and open live
  rates from **Statistics**. Windows refreshes the rates in the open menu and
  macOS refreshes them when the menu opens.
- See the [1.1.2 release notes](docs/releases/v1.1.2.md) for more fixes and limits.

## 1.1.1

- Show Booru in the default navigation, including profiles that used the 1.1.0
  default footer. Migrate eligible 1.1.0 profiles to the verified bundled Danbooru
  build across install directories, retain the previous build record for rollback
  and offer repair review from the startup warning when needed.
- Group the Reader’s thread-list and media-sidebar switches, and the Media page’s
  tag-list and media-sidebar switches. Give the Reader, Archive and Media page
  a shared sidebar header and use consistent icons for panel switches and workspace
  actions. Show the active state of the Reader’s **Find** and **Tags** toggles.
- Hide the title bar in Reader fullscreen and reveal it at the top edge. Keep
  **Full screen** beside the sidebar switches at narrow widths.
- Open Danbooru searches in new tabs by default, with an alternate shortcut for the
  current tab. Reopen saved searches and bounded results on startup. Retain the
  current and marked results when switching tabs and open the Watchers overview
  from a dedicated button beside the tabs.
- Browse the current Danbooru result page in List, Grid or Gallery view. Share
  controls, shortcuts, tags and larger previews between the inline gallery and the
  separate viewer. Queue available originals from a search up to the source’s page limit.
- Align the Downloads toolbar with the Threads and Boards tabs. Keep keyboard focus
  on the whole row as you move between cells.
- Restore Reader previews when returning to an archived thread and retry failed
  attachment previews in place. Fix links and post references on later lines.
- Put the start or continue action, **0 of N results** progress and a stamp editor
  in the compact Tagging header. Show the matching count beside the filters. With a
  selection, keep editing tags and marking entries as finished within reach and put
  additional actions under **More**. Space toggles the focused entry in the list or grid.
- Keep the gallery footer open while its controls are in use, restore auto-hide when
  idle, and stop tooltips from intercepting the pointer. Rate local media with 1–5,
  clear ratings with 0, assign colour labels with 6–9 and zoom to 1:1 with Z.
- Tag counts in the tagging queue use the media index. **Without tags** includes only media
  with a known count of zero. Opening a v1, v2 or dogfood v3 queue leaves its files untouched.
  The first edit to a v3 queue saves the previous revision in `tag-queue.json.bak` and the
  edited revision in `tag-queue.json`, both as v2. Older v2 builds can then continue the walk
  with its groups, cursor and stamps. Attachment revision keys are kept in memory only.
- Add a filename template and live preview to original exports. Verify existing
  copies before skipping them on import and report added and missing tags.
- Show readable platform labels for release downloads and keep desktop filenames
  ordered with `01`–`09` prefixes.
- See the [1.1.1 release notes](docs/releases/v1.1.1.md) for more fixes and limits.

## 1.1.0 — 2026-11-19 — Media page, own tags, Danbooru and plugin SDK 1.1.0

- See the [1.1.0 release notes](docs/releases/v1.1.0.md) for upgrade warnings and known
  limitations. The packages were built without the full validation sweep being green.
- Keep primary toolbar actions left and presentation controls right in Archive, Downloads
  and Tagging, with consistent spacing, a compact Archive List/Table pair and no empty
  overflow button.
- Place Settings search and the three-dot **More** menu above the actual content
  column, aligned with the form even when the category navigation collapses;
  wrap help-popup text and links without sideways scrolling in help or tooltips.
- Move the gallery's live medium counter beside **Post | Tags** in the side-panel
  header, retaining localized position text and polite accessibility announcements.
- Enlarge the **Favorite** control in the gallery tag panel and **Rate and tag**
  popover to match the five-star row width, with its rating caption below.
- Fix clicking a tag autocomplete suggestion so it accepts the chosen suggestion,
  not the typed prefix or a different “New tag” row; preserve token-aware completion.
- Add an always-visible **Media sidebar: On/Off** reader-toolbar toggle, sharing the
  saved View/shortcut/close choice. Keep the large-reader-only default and retain the
  choice while a narrow window hides the sidebar; stabilize its header and full-height layout.
- Sort plugin cards by current/recent request activity (held for ten seconds), then
  status and name. Give every card the same Sources, Filters, Running and Files footer;
  inactive plugins show zeros and active counts use the effective release.
- Browse Booru results in a larger preview-only viewer: Open in gallery, or Enter/double-click
  on an unsaved card, opens it without downloading an original. Left/Right stays on the
  current result page without wrapping; Space/Enter on the picture marks it, and Escape
  closes it and returns focus. Cards and viewer share the selection; **Load original** or
  Ctrl/Cmd+E queues only the displayed original, never the whole marked set.
- Right-click Downloads rows, Archive thread/media items and Media tiles with the clicked
  target selected and focused; keep a multi-selection only when it contains that target.
  A single click on the Reader or Media page's sidebar stays in preview/play-pause,
  never opening the gallery; double-click or **Open in gallery** opens it explicitly.
  The gallery viewport takes focus before opening its context menu. Clarify the
  existing local-media gallery gesture: double-click toggles window fullscreen;
  0 and 1 select Fit and 1:1 separately.
- Continue independent desktop smoke modes after failures and keep failed results in the
  final workflow aggregates and summaries; unsafe cleanup and interruption still block.
  This hardens CI reporting, not a claim of all-platform release acceptance.
- Add a Media page over every saved file with filters, duplicate grouping by SHA-256,
  multi-select tagging, gallery and original export, and a way back from the thread.
  Tiles show favorite, rating, own tags and the video poster, and tags can be edited on
  the tile.
- Add the Media page's **Media sidebar**: the selected medium is shown large beside the
  grid, with the gallery's video keys; it has no previous/next buttons (Up/Down in the grid
  moves the shown medium). It is on by default, can be switched in **Layout** or with Ctrl/Cmd+Shift+M, and hides
  below a configurable page width without losing the choice. Its width defaults to 360 dip
  (240–900), and the hide threshold to 1000 dip (600–3000).
- Share one right-click menu across the Media page, Archive table, tiles, inline
  attachments, gallery and video overlay (same order, labels and reasons; also via
  Shift+F10 and the Menu key); the gallery menu now offers own tags.
- Add private own tags for threads and exact media versions, with Reader and gallery
  editing, Archive tag filters, a Tag manager, cleanup protection and tag hand-over
  when a source changes an attachment key. Loose and legacy files that no captured post
  binds can be tagged too, with orphan check and retryable cleanup; own tags are not
  exported.
- Rework the media tag dialogs around search: one field filters a single list of toggle rows
  with use counts, the tags on the file first, then the most used, then A to Z (or sort by
  most used), with one-step undo from the footer. Tagging several files together shows for each
  tag whether all, some or none of the ticked files carry it ("3 of 5"). A vocabulary of 20000
  tags opens and filters smoothly, and the tag manager gets the same sort choice.
- Give tags, filter values and badges one chip look: own tags are filled, thread tags carry a
  house mark, Danbooru source tags have a dashed outline and a category mark, so they differ by
  shape and not only by colour. Every active Media page filter shows as a removable chip under the
  toolbar, even while the filter area is closed, with **Reset all** and a count on the button
  ("Filters (3)"). Tiles show their state in fixed corners (type, provider, not saved,
  no media tags yet, favorite star on hover or focus).
- Select several files in a thread's Media tab, as on the Media page: Ctrl/Cmd+click,
  Shift+click, Shift+arrows, Ctrl/Cmd+A, Esc. With two or more selected, **Tag together**,
  **Selection as gallery**, **Export originals** and **Clear selection** act on all of them, also
  from the right-click menu.
- Add **Import files…** (menu, or drop files and folders on the window) for your own files.
  MeowChan checks each file by SHA-256, copies new ones to `meowchan-import/` in the download
  folder and only links files it already has; your originals are never moved or changed. You can
  add own tags for the new files, stop after the current file, and open the batch on the Media
  page; imported files are loose, taggable media in the index and gallery. The dialog names the
  settings row when a limit stops a selection.
- Show reader posts as cards on the page tone, with the opening post directly on the page. The
  header is one line (subject, name, date, number); a click on the number copies `>>number` for
  quoting. Thumbnails sit flat under a file line with name and size, lines starting with `>` are
  green, and `>>number` in the text jumps to that post (the quote buttons stay as the keyboard
  path). Post bodies are set in a bundled Noto Sans subset (Latin, Greek, Cyrillic; CJK uses the
  system fonts), credited in About and the README next to Inter; the interface stays in Inter. The
  HTML export follows the same cards, colours and greentext.
- Reader: rest the pointer on a quote, or focus it and press Space, to preview the quoted post
  (Esc closes it, Enter jumps there) and see the target flash after a jump. A line marks where new
  posts begin ("N new posts since your last visit", a divider across the card width) and **Back to last read** returns to it. Posts over
  24 lines fold to 18 with **Show more** (remembered per post; find opens them). The reply counter
  in the header opens the replies as nested cards, five more at a time. References to posts that
  were not captured are struck through, spoilers stay hidden until you click them or press
  Enter or Space, code is monospace, external links are underlined; the HTML export shows the same.
  An external link opens in your browser only after a confirmation that shows the address with its
  host in ASCII form; the confirmation starts on Cancel, and "Don't ask again this session" lasts
  until you quit. Only http and https addresses of at most 2048 characters without user
  information or hidden Unicode format characters count as links; anything else stays text.
- Add the setting **Animations** (Follow system, On, Off): short fades, hover and chip transitions
  and toast changes follow the system reduced-motion setting or stay off. Progress bars and
  spinners always stay.
- Draw the keyboard focus ring in two shells so it stays visible on any background, and show the
  selected state by shape on chips, tiles, thread media tiles (drawn check mark) and the settings
  sidebar (a bar), not only by colour.
- Give every window and dialog the app's own title bar. Windows and Linux keep Snap, resize and
  shadow; Windows 11 gets square corners; macOS keeps its native traffic lights, full screen and
  rounded corners with the app caption beneath. `MEOWCHAN_WINDOW_CHROME=system` brings back the
  platform title bar everywhere.
- Announce a found update with a quiet toast (**Release notes**, **Later**, **Skip this version**)
  and a tray entry; the footer notice stays as the indicator. Each version is announced once per
  start, never for a skipped version, with automatic checks off, or when information notifications
  are off. Nothing is downloaded automatically.
- Downloads: removing from the watch list offers **Undo**, retries state the reason and the next
  step in plain language, the tray menu can pause and resume, the search also matches the status
  text, a link to **Show in list** appears for addresses that are already watched, and toasts last
  by category.
- Gallery and Media page: a saved file without a viewer shows **Open with default program** and
  **Show in folder** (runnable types such as scripts are never handed to the default program),
  **Copy file path** joins the shared menu, the gallery export button reads **Original…**, the
  slideshow duration is a dropdown next to the playback mode, the reader post menu copies text,
  number and (4chan) link, and the archive media footer has **Manage saved ratings**.
- Make German and the counted texts consistent: always "du", one wording per action
  (Reader, Downloads, Beobachtung, Post), correct singular forms (also Russian 2 to 4), and
  one file-size format that never shows 0 MB for a small file.
- Add the Danbooru source, read-only and enabled by default (it sends nothing until you
  search or a watcher checks): tag search with restricted previews, single posts, watchers
  that continue below a post id cursor without a page limit, a one-time check of a paused
  watcher, readable errors in all twelve languages, provenance and offline use. It is
  a main page (**Booru**) that is not in the default footer: open it from **More**, the ⋯ app
  menu (**Danbooru search and watchers…**), **Media → More → Open Booru** or Ctrl/Cmd+Shift+B. The
  source is bundled with the plugin package. Downloaded
  Danbooru originals show in the Media page, gallery and favorites; own tags on them are
  not available.
- Danbooru page: a search shows at most 5 pages of 20 results; every result and watcher
  card offers **Open post in browser** and **Copy link**; a **Danbooru watcher**
  notification reports originals that a check added to the download queue; the detail
  dialog copies source tags and uses up to two of them as a search; pending originals
  are picked up in the background at start. Result cards list rating, score, favorites,
  date and original file as facts with the same rating and tag-category names as the detail
  dialog, and every source tag is a button that adds it to the search (up to two; nothing is
  requested until you press Search). Several Danbooru search addresses in one Add input open the
  Booru page with the last one and report the unused ones once; words after a space stay part of
  an address; a dropped board name such as `/g/` counts as a link, not as a file. Any text
  that mentions a Danbooru host is redacted from logs and feedback context.
- Add the settings **Danbooru catalog limit (MiB)** (default 32, 8 to 128), **Own tag
  limit** (default 1024, 1024 to 20000) and **Own tag file limit (MiB)** (default 32, 8 to
  128). The Danbooru limit warns in the watcher list from 75 %; a refused new tag or write
  names the setting in the user's language. Lowering a limit deletes nothing and never makes
  a saved file unreadable; removing, renaming and cancelling keep working above a lowered
  limit. They sit on the renamed settings page **Storage and limits** (formerly named after
  the plugin-process expander) next to the free-space reserve. The first-run text and the
  Danbooru warning now point to that page, Downloads shows the effective parallel limit live
  with a short hint, and plugin settings say that they apply at the next start.
- Make the remaining amount and size limits settings under **Storage and limits**:
  entries per favorite/thread-favorite/rating list (default 50000) and their file size
  (8 MiB), post bookmarks (10000), saved searches (500), reader groups (500), the question
  before "Export all matches" (500 files or 2 GiB), the video preview cache (512 MiB,
  2048 files), the seven import limits (including 32 tags per batch and 100000 batches) and
  the media index cache (256 MiB, 1000000 entries, 200000 threads). Lowering a limit deletes
  nothing; a full list names the setting in the user's language, and the status bar warns
  from 75 % of the favorites, thread favorites and ratings limits and of the media index
  cache. Fixed technical limits are listed in the help.
- Raise the minimum height of the archive metadata, gallery details, media occurrences,
  reader-group prompt, saved searches, experimental activation and startup error windows so
  the footer stays visible below the title bar.
- Widen the Archive list pane by default (270 to 330 dip, still 180 to 1200) so the whole search
  placeholder fits next to the scope chip and the search button. A width you dragged to stays.
- Add plugin SDK 1.1.0 (booru post search, blocked-declaration status), reviewed and
  moved to Shipped, with a one-time automatic transition for bundled plugins that only
  change the declared SDK version. The booru post identity is `BooruPostId` (renamed before
  the freeze; JSON shape unchanged).
- Bundle five further experimental chan sources (disabled by default) and two documented
  technical blocks; stop passing the 2ch provider MD5 as an integrity expectation, so archived
  2ch originals are fetched once more on re-check.
- Add **Inspect transfer package…** in the Archive header: packages are verified and staged
  before any write, planned as a new thread or a merge, applied only on confirmation;
  several threads apply one after another with a receipt; **Check again** re-reads a
  package changed on disk.
- Record byte-level merge conflicts and review them under **Manage conflicts** (keep,
  discard, or use as the active version, each after confirmation); reclaim unreferenced
  discarded alternatives after a confirmation.
- Offer to discard an import or merge that stopped before its commit, in a two-step
  question at startup.
- Accept picked or typed Archive source/board/state filters immediately; show archive status
  as an overlay; open filters over the results; keep the Reader toolbar on one row.
- Show the orange cat in the light theme and the grey cat in the dark theme; soften the light theme
  (the palette corrections follow below).
- Show the theme-appropriate cat in the header and both cats side by side in the About window for documentation
  and credits (window, tray and dialog icons keep following the theme), and credit the photographer of both cats (Simba, orange; Mila, grey),
  Alexander Huxel · Webentwicklung Huxel, in THIRD-PARTY-NOTICES, the README and About > Credits.
- Keep Archive, Downloads and Settings usable while the session is still starting; writes
  wait for Ready.
- Write a rolling per-user log file outside the profile and show unexpected UI-thread
  errors as a banner instead of crashing.
- Restore every readable watch past an unreadable work journal row, restart failed
  download loops on the next signal, and open Ctrl/Cmd+F find in the large Reader.
- Return focus to the export button or **More** after closing export, scroll the settings
  validation error into view in small windows, and keep secondary windows at normal size
  after a title-bar restore on Linux/X11.
- Rework the default keyboard shortcuts. **Downloads, Archive, Media and Tagging** are
  **Ctrl/Cmd+1 to 4**; the other page digits follow the footer buttons of your work view (default
  footer, Booru hidden: Simple has **Status 5, Rules 6, Plugins 7, Booru 8**, Barebones and
  Advanced **Rules 5, Plugins 6, Status 7, Booru 8**), and every page has a fixed
  **Ctrl/Cmd+Shift+letter** (D, A, E, K, U, X, S, B). The Help has one table for them; the footer,
  More and the F1 help list the pages in the same order. New defaults: **Ctrl+T** thread tags, **Ctrl+Shift+T** media tags, **Ctrl+D** thread favorite,
  **Ctrl+Shift+F** filters (also for board filters, which moved from Ctrl+Shift+R), **F3** and
  **Ctrl+G** for find next and **Shift+F3** and **Ctrl+Shift+G** for find previous in the large Reader,
  **D** slideshow, **I** details, **R** rating, **Ctrl+E** export original and **Ctrl+O** show in folder
  in the gallery and Media page, **Ctrl+A** select all media, the Menu key for the context menu, one
  **Alt+Left** Back and one **Alt+PageUp/PageDown** page gesture for the commands that never apply
  together. macOS gets its own defaults (Cmd for Ctrl, no Fn-only keys, Cmd+Delete, Cmd+Left, Option+Cmd+R
  to refresh, Control+Cmd+F for full screen), Apple glyph notation, and a native menu bar. **Settings,
  Keyboard shortcuts** can turn the single-character shortcuts off. Saved shortcuts are never changed:
  a new default yields to a saved binding of another command instead of silencing it, and the startup
  warning appears only for bindings that are really blocked.
- Use one set of keys and pointer rules across the gallery, the reader and its media sidebar,
  the Archive's media and the Media page: **M** adds a favorite, **U** removes it and **F** toggles
  it (the gallery asks before **F** removes a saved favorite), **Shift+M** mutes a video,
  **D** starts the slideshow and **Shift+P** (was **P**) toggles the post context; **Ctrl+Shift+R**
  is now **Continue reading**. A double-click on an item opens it (a thread opens the reader; an
  Archive media row or tile, a Media page tile and the picture of a media sidebar open the
  gallery at that item); a double-click on the picture inside the gallery toggles window
  fullscreen, like F11 or the explicit fullscreen action. Use 0 for Fit and 1 for 1:1.
- Speed up large collections: the saved media index loads in the background with a status
  instead of freezing the window, is written only when it changed, and unchanged threads and
  imported batches are reused without opening their manifests; the own tag store and the import catalog are
  indexed and skip re-parsing an unchanged backup; the tag list lays out again only when the filter
  text really changed; finding the reading line no longer walks the visual tree on every scroll;
  the download speed timer stops while the window is hidden or minimized; opening a folder on an
  unresponsive network share no longer freezes the window (2 s limit); chan plugins now ask for
  compressed responses.
- Fix write and queue problems found in review: pausing, resuming, removing and cancelling in the
  Danbooru catalog keep working above a lowered limit (only growth is refused), a failing
  acknowledgement can no longer fail an original already accepted into the queue, and leftover
  temporary catalog files from a crash are cleaned up at the next start.
- Improve screen reader and keyboard use: hidden spoilers get a neutral name until revealed,
  tiles and Danbooru facts have named values (type, untagged state, "term: value"), the quote
  buttons stay reachable with Tab after the post text.
- Show every file size in binary units (KiB, MiB, GiB, TiB; 1 MiB = 1024 KiB), matching the
  limit and bandwidth settings: tiles, export, import, the gallery file plate, attachments and
  the Danbooru window now use one format ("1,5 MiB" in German, "1.5 MiB" in English). The size
  limit of a Rules editor is entered in MiB; saved rules keep their exact byte count, so an old
  "10 MB" rule now shows as 9.537 MiB (rounded to three decimals for display only; an unedited
  field keeps its exact byte count). A language pack may be 2 MiB.
- Add seven bundled UI languages next to English, German, Spanish, French and Russian: Simplified
  Chinese (简体中文), Japanese (日本語), Korean (한국어), Brazilian Portuguese (Português (Brasil)),
  Czech (Čeština), Italian (Italiano) and Polish (Polski). They are AI-authored translation
  previews with text, plural and terminology reviews, but no native-speaker acceptance, so the
  chooser marks each one **(Untested)**; missing texts fall back to English, and the saved language
  is never changed on its own. Counted
  texts follow each language's plural rules (Czech and Polish have separate forms for 2 to 4).
  Chinese, Japanese and Korean use the fonts of your system, with the regional glyph shapes of the
  chosen language first; nothing is bundled, so **Linux needs Noto Sans CJK installed**
  (`noto-fonts-cjk`, `fonts-noto-cjk`). The ten packs beyond English and German include corrected
  media sort labels and board-watch, **Show details** and pause wording; these corrections do not
  replace native-speaker or real-display review.
- Correct the colour palettes (Light and Dark) against measured contrast: Dark buttons, text and
  combo boxes get an outline of at least 3:1; error and success colours stay apart for red-green
  colour vision (Dark error is coral, Light success a clear green); the empty progress track is
  visible in Light, and the Dark progress fill is the accent blue again; the gallery overlay and
  the export backdrop follow the theme (the Light export backdrop is 40 percent dark, so the
  dialog card stands out). Contrast of the key pairs is pinned by a unit test; a measurement of
  the whole app on a real display is still open.
- Redesign the Sources page: maturity, maintenance and status show as chips on the list instead of
  a chain of words (only where a source deviates, for example **Experimental**), the list is sorted
  stable, unclassified, experimental, then by name, and the selection is a bar. A source's watches
  are listed in two lines each (address, then status) without an inner scroll area; the list shows
  8 by default and **Show all n in Downloads** continues (setting **Sources page: watch rows per source**, 3 to
  200). The URL field is gone from the page: **Add in Downloads** opens Downloads with its URL
  field focused.
- Fill the remaining gaps in the settings under **Storage and limits**: the clipboard monitor's
  URL count (default 32, 1 to 500) and text size (default 64 KiB, 4 to 4096 KiB) are settings, and
  the suggestion says when URLs were skipped or a text was too large to search; bandwidth
  (up to 100000 MiB/s), parallel downloads (up to 256) and the free-space reserve (up to
  65536 GiB) have a maximum, and a larger value saved by an older version is reduced instead of
  marking the file damaged; the favorite file limit can go down to 1 MiB and the own tag limit down
  to 256. The page says once that a lower limit deletes nothing; hints, errors and the waiting
  line of the free-space reserve name the setting, and the preview cache hint states its real
  memory cost. A 33rd archive filter tag is refused with a sentence in your language.
- Polish the interface in a second review round: Archive filter fields carry a label above them
  and short placeholders; the favorite button shows a filled star for a marked file and puts a
  failed write in its tooltip; the board wizard shows one count line per board; Diagnostics turns
  off watch actions for a removed result; the Plugins page header moves under the title in narrow
  windows and a failed plugin step shows a sentence with the next step; the URL-format example for
  a mistyped link uses a neutral 4chan address; the German tooltips and F1 window say Strg and Umschalt in shortcuts,
  "experimentell" and "Anker"; the empty Downloads boards state offers the clipboard import; saved
  searches, the date field (which shows its pattern in your language) and the SHA-256 search
  explain themselves in plain words; the cleanup, board admission, filename search, import and
  reader group windows fit small screens; screen readers get names for the license list, the URL
  import report and the board preview. Reader cards with media are one block (their width follows the **Post width** setting),
  and the navigation cross floats over the content (see the Reader overlay entry below). Danbooru results and watchers are
  cards, dialog headings and counters use one type step and tabular figures, and popups share
  one shadow and corner radius.
- Make external links in a reader post clickable: a link opens only after a confirmation shows its
  full address (the host in its ASCII form, highlighted); hover, focus, a text selection or a hidden
  spoiler never open it, and "Don't ask again this session" is not saved. The HTML export keeps
  plain links.
- **Animations: Off** now also reaches menus, flyouts and popups, and a theme change no longer
  cross-fades colours.
- Speed up more starts and returns: the plugin pipeline begins reading the profile and describing
  plugins while the window comes up (the plugin start probe), the plugin profile file is no longer
  rewritten by a start that changes nothing, the Media page shows stored sound results at once
  and keeps its place when you return while the list is still being filled, post lookup in an
  archived thread uses a cached index, and a verified file is remembered by its full file identity,
  so a swapped file of the same size and date is checked again.
- Add a **Statistics** view (a segment of the **Status** page, opened with the Status shortcut) that counts the network and disk traffic of
  MeowChan's own media: a history graph, a table per source (network now, this session, today
  and the kept days, disk read and written, requests, errors) and a **Reset** that asks first.
  Network counts the response data MeowChan receives and, as upload, the request payload that the
  application writes to the connection once a write has completed (both without headers or
  encryption; the number of requests is shown as well); disk counts the media files MeowChan itself
  writes or reads back, not thumbnails, previews, archive or index files. The header download graph
  is now a button that opens the page. It shows the two directions of the network (download
  solid with a filled area, upload dashed) and of the disk (read solid with a filled area, write
  dashed) as two blocks **without** the headings Network and Disk: the only words in the header
  are **Down** and **Up** and **Read** and **Write** in your language (German: Download, Upload,
  Lesen, Schreiben), read before write, with no arrows or letters. The values are set in one size
  and right-aligned in equal-width columns across both blocks. **Network** and **Disk** appear
  only in the button's name and tooltip, in the tray, in the **Header graph** choices and on the
  Statistics page, not as header titles. Each block has its own scale that
  steps by 1, 1.5, 2, 3 and so on and a decaying maximum; the page shows network download, disk write
  and disk read as three separate graphs and counts download only (upload is shown in the header,
  the tray and the accessible name). The setting **Header graph** has six choices: Automatic
  (network and disk, each with its own graph, in every work view), Network only, Disk only, Network
  and disk stacked, Network and disk side by side, and Text only. Graphs need a window of at least
  1000 dip and side by side one of 1280 dip; narrower windows keep the values with their direction
  words and drop the graphs. The tray tooltip shows the current rates and the number of active
  downloads, the tray menu starts with the two lines "Network ↓ … ↑ …" and "Disk R … W …" while
  downloads run (the tray names them, the header does not; a click opens the page), and nothing is measured while the window is hidden and nothing downloads. A
  **Statistics** block on the Behavior page holds nine settings: update interval
  (default 1000 ms, 500 to 10000), graph length (120 readings, 30 to 3600), update interval in the
  tray (5000 ms, 2000 to 60000), tray tooltip and tray menu (on), keep statistics on this computer
  (on), days kept (30, 1 to 365), saving interval (5 minutes, 1 to 60) and most sources (64, 8 to
  256). Daily totals are kept in `io-stats.json` in your profile (upload is an optional field, so
  files from before stay valid); with the switch off they last only until you close MeowChan.
- Rework the Rules page layout: the footer lines up with the 880 dip content column and is the
  only place for the status; an invalid field shows its error at the field, **Save** stays
  available, the footer names the invalid field and offers **Go to field**; the subtitle is one
  sentence and gives way to the form below 600 dip window height; the template buttons are
  grouped, and the actions for a selection appear only while something is selected.
- Share one behaviour between the Archive and Media filter panels: **Esc** closes the panel and
  returns focus to its toggle button in both.
- Add the setting **Post width** under Reading & media: **Fit to content** (default) sizes every
  post card to its header, text and media, up to a reading width of 1120 dip, left-aligned like a
  post on an imageboard; **Centered column** gives every card the full reading width in the middle;
  **Full width** stretches every card across the whole Reader. The open
  Reader follows a change at once.
- Make the limits of the saved sound check of videos settings under **Storage and limits**:
  **Sound check cache: size** (default 64 MiB, 16 to 128) and **Sound check cache: videos**
  (400000, 50000 to 1000000). Lowering one never makes an existing file unreadable; above the
  limit only the answers that fit are saved and the rest is checked again when the Media page
  opens.
- Make the HTML export read like the Reader: reply posts are cards that fit their content up to
  52 rem, the opening post sits on the page, each post has one header line, and files float beside
  the text; narrow screens stack them and printing uses the light palette. Every exported page has
  a switch **System / Light / Dark** that needs no script (nothing is stored, so a reload returns
  to the system default) and an **About** button that opens a dialog with the thread facts the
  export already knows, the MeowChan version, a link to grassmann-it.de (the one external
  link; captured addresses stay inert) and the cats Simba and Mila with the photographer's
  credit; the picture is copied as `meowchan-cats.png` next to `index.html`. The export still has
  no script, no external load and the same strict content policy; its texts follow the export
  language, in all 12 interface languages (the preview packs have text/plural reviews but no
  native-speaker acceptance).
- Explain an unusable settings file at startup in your language instead of an English technical
  sentence: the window says what happened (a usable backup exists, the file is from a newer
  version, it is damaged without a backup, or the profile has data but no settings file), that
  nothing was changed or deleted, the profile folder and the way out.
- Stop a damaged backup (`.bak`) from blocking every save of reader groups, saved searches and
  ratings: the damaged copy is moved to `.bak.bad` (a numbered name if that exists, nothing is
  overwritten or deleted) and the good file becomes the backup. A backup from a newer version or
  one that cannot be opened still refuses the save before any file changes, now with a sentence
  that names the file and the way out. A settings file is no longer written when it would exceed
  the 4 MiB that the next start can read, and the stores treat an undecodable property name as
  damage instead of failing the check.
- Harden the external link confirmation: it starts on **Cancel**, so a held Enter cannot open the
  link; screen readers hear the full address, Tab stays inside the dialog, and reader shortcuts do
  nothing while it is open; addresses with hidden Unicode format characters (direction overrides,
  zero-width characters) and hosts that cannot be written in ASCII stay plain text; a link that
  could not be started (no default browser) is reported in your language. Saving settings no
  longer cuts running transitions short when the theme did not change.
- Add a **View** menu to the large Reader. **Hide media** and **Only posts with media** apply to
  every thread for the session; a deliberate jump to a hidden post (a quote, find, a bookmark or
  the reading position) shows it temporarily, and **Hide again** hides it once more. The reader now
  cuts its pages from one projection of the thread, so Up and Down, paging, the reading mark and
  the retained position follow the order that is shown. A reference to the opening post or to
  another thread gets a "(OP)" or "(other thread)" marker behind it (with a screen reader name), and
  the quoted post is outlined while the pointer rests on its reference.
- Add **Post filters** (View, **Post filters…**): rules on post text, subject, file name or MD5 (hex
  or base64) hide a matching post, shorten it to a placeholder or highlight it, optionally together
  with its replies. **Hide post** and **Show post again** in the post menu (and as shortcuts) hide a
  single post; reply cards and quote previews of a filtered post say so. Nothing is deleted, and
  the HTML export always contains every saved post. Rules and hidden posts are kept in the new
  profile file `post-filters.json` with one backup and an explicit recovery of a damaged file. The
  lists hold 200 rules (20 to 2000) and 10000 hidden posts (1000 to 100000) by default; both limits
  are settings under **Storage and limits** (lowering one keeps existing entries and only stops
  growth). A rule's **Edit** button loads it into the form and **Save changes** replaces it in
  place; rules from a newer version stay read-only.
- Keep decoded gallery images in a memory-bounded cache and decode the neighbours in the
  background: after an image is shown, the next and the previous images (3 and 2 by default, 0 to
  20) are decoded behind it and dropped as soon as you move on; videos and GIFs are skipped, and a
  kept image is shown only while its file is unchanged since it was verified. New settings under
  **Storage and limits**: **Gallery images kept in memory (MiB)** (default 256, 0 turns it off, up
  to 4096) and the two preload counts. The preload works from a copy of only the shown image and
  its configured neighbours, taken on the interface thread, never from the live gallery list, so
  a long gallery is not copied for each step. Archive tiles and reader attachments now share the
  Media page's preview cache instead of decoding again each time they scroll back into view.
- Verify the plugin toolchain at startup outside the build gate and in parallel with reading the
  profile and scanning the plugin inventory, and re-check every verified file's identity right
  before the toolchain is used.
- Move the rarer gallery controls into a labelled "⋯" menu. Back and forward with position, close,
  fit, 1:1, the post panel, favorite, the reader toggle and play or pause stay on the bar; zoom,
  rating, tags, export original, slideshow settings, overlay options, full screen and shortcut help
  move into the menu with the same commands, shortcuts and tooltips (it opens from the keyboard,
  Escape returns focus). The primary buttons go icon-only below 1100 dip, and below 900 dip the
  post panel floats over the picture so that at least 280 dip of the image stays visible. The
  gallery file plate shows sizes in binary units with the exact byte count in brackets
  ("63 KiB (64,624 bytes)").
- Make secondary actions on cards quiet ghost buttons (Danbooru watcher and post cards, the
  Downloads inspector's navigation actions, the reader capture toggle): the label alone at rest,
  the 3:1 outline on hover, the accent when pressed. **Check now** and **Remove** keep their
  outline.
- Keep **Enter** as the media key on a post that has media; a reader jump now ends when you take
  over and reports the position it reached. The seven new language packs went through a
  terminology review (one term per concept in each language); they stay untested previews.
- Redraw the **Plugins** page in the style of Sources: one card per plugin with chips only where a
  described source deviates (the same wording rule and texts as Sources), the plugin count in the
  header ("Plugins: n"), a 280 dip list that switches to one pane below 886 dip, and the plugin's
  details in one card. The actions menus of the category and of the selected plugin are square
  "⋯" buttons (tooltip **Actions**, same commands, keyboard access and focus order); generated
  plugin setting fields have the workspace input height, and a setting's label, **Set value**
  box and field sit 8 dip apart. A check box that sits directly in a horizontal row now centres on
  the row's line, so the Diagnostics filter row and the Reader status line line up with their
  32 dip controls.
- Fit the Reader attachment to the drawn picture: it is as wide as the thumbnail (the file line
  keeps a 140 dip minimum, wraps to two lines, then trims), and the click and focus frame, the
  play button and the star sit on the picture. The 16:9 slot is reserved only until the thumbnail
  has loaded. Archive and Media page tiles keep their uniform cell but letterbox the picture and
  anchor the type badge, star, check mark and state mark to the picture's corners.
- Make the Reader's navigation cross a pure overlay: it reserves no side lane, content uses the
  full width, and its backdrop is not hit-tested (only the four buttons take clicks). It rests at
  60 percent and fades out after 2 seconds without pointer movement; pointer movement over the
  Reader, the pointer over or within 64 dip of it, keyboard focus and a navigation shortcut bring
  it back (the fade is off under reduced motion). The extra margin after the last post is gone: it
  made a jump to the last post of a page overshoot by thousands of dip.
- Show the tagline "Open-source imageboard downloader — now with 100% more cats" in the title bar
  again, in the muted italic style between the brand and the header graph, translated in all 12
  languages. It disappears when its column is narrower than 200 dip and never pushes the graph or
  the window controls.
- Group the footer into work, set-up and observe pages: **Downloads, Archive, Media, Tagging**
  (and **Booru**, which the default footer hides), then **Rules, Plugins**, then **Status**,
  then **More** and **Settings**, with a separator only between two groups that both show a
  button. The former **Tools** menu is **More** in all 12 languages; the ⋯ app menu no longer lists
  the pages, and Settings → **Interface → Footer** chooses, hides and orders the footer pages
  (and holds **Show Booru actions**). The former Sources and Plugins pages are one page, **Plugins**,
  with a selector for sources, image filters and all plugins; Diagnostics and Statistics are
  segments of one **Status** page.
- Make the work views reduce each page for real. **Barebones**, **Simple** and **Advanced** decide
  which tools stay on a page and which sit under a page-local **More** (⋯) button, with their
  label, shortcut and disabled reason; the shortcut of a tool under More keeps working. Data,
  state, errors, active filters, approvals and safety questions stay in every view, and a block
  that needs attention (a validation error, an active filter, a probe result) opens itself. This
  covers the header and app menu (a **View** group and the new **Switch work view** command, which
  has no default shortcut), the Downloads toolbar, columns and inspector, the Archive (header
  tools, filter fields under **More filters**, results bar, columns), the Media page (header tools,
  filter fields, selection bar), the large Reader (a narrow window moves tools under **More** from
  the end of the order Gallery, Read, Find, Tags, Export, Full screen, View, History, Capture, so
  the HTML export outranks the rarely used actions) and the Rules, Sources and Plugins pages. Diagnostics,
  Statistics, Settings (four of six groups stay direct in Simple), the dialogs and the Gallery (curating
  tools under **More** in Barebones) follow the view as well. Existing Barebones and Simple profiles see
  a one-time notice.
- Search with one field and a scope. Archive and the Reader's find bar share one search field with
  a scope chip (**Text**, **File name**, **SHA-256**) inside it; File name and SHA-256 open their
  existing result dialogs with the draft already searched, and SHA-256 keeps its exact 64-digit
  check inline. Ctrl/Cmd+F opens the Text scope; Alt+Down or F4 in the field opens the scope menu.
  The Media page's file name search sits at the head of its tools with the same chip, the scope
  menus carry the query between Archive, the open thread and Media (a different query in the target
  is offered with **Use it** and **Keep current**), and an empty Archive or Media offers "Search
  “x” in Media/Archive". **Save applied search…** and **Saved searches…** are one split button.
  Diagnostics, About licences, reader groups, favorites, cleanup, the ratings manager and the
  shortcut editor use the same search box, and Diagnostics gets Ctrl/Cmd+F.
- Add a settings search at the top of the Settings page (Ctrl/Cmd+F): typo tolerant, accepts
  abbreviations and word parts, ignores accents and case, knows English and German synonyms for
  each setting and always matches the English label too. The arrow keys move between hits; Enter
  opens the group, unfolds collapsed sections and marks and focuses the setting, Escape clears
  first and then leaves the field; a polite live line announces the hit reached ("n of m: label,
  group") and an empty result.
- Offer one **Export…** dialog. Format (HTML page or link list) and scope (this thread, selected
  threads, all matches) are chosen in its header, and every entry (Archive menus, keyboard,
  results toolbar, Reader, Downloads, gallery) opens it with its choice preselected; a single
  option shows as text. The originals dialog shows the same header, and after a successful export
  **Close** becomes the primary action. The entry labels read **Export…** in all 12 languages.
- Curate in one way. Media tags are **Ctrl/Cmd+Shift+T** (media page and gallery), thread tags stay
  **Ctrl/Cmd+T**, and saved shortcuts win. The favorite mark is one star drawing everywhere (outline
  star unmarked, filled star in the favorite colour marked) on Archive and Reader tiles and cards,
  the thread list and header, Media tiles and the gallery toolbar. **Manage saved ratings…** opens
  from the Media page, the Archive rating row and the gallery menu; the Diagnostics button is gone.
- Add **Add plugin…** to the Plugins page: it copies one `.cs` file into the plugin folder through
  the inventory's own per-file check (before and after the copy), never overwrites and runs
  nothing, so the file is judged as if you had placed it by hand and is built at the next start.
  A step indicator (**Installed**, **Enabled**, **Active**, or active after restart) names the one
  next action; approvals, consent, activation and migration keep their buttons and confirmations.
  Barebones and Simple keep **Add plugin…** under More.
- Word failures once. Rows, the Downloads inspector, Diagnostics and Sources share one short
  failure headline ("Refused (HTTP 403)", "Throttled (HTTP 429)", "Name resolution failed",
  "Storage error" and so on); a next step names the button that performs it, and the banner label
  is shorter. All 12 packs carry the texts.
- Add small flow aids: after the first successful **Add** of a profile one dismissible line says
  that threads are read in the Archive (**Open in Archive**, shown once); one back-label pattern
  ("Back to …") everywhere; **Media rules…** is also offered from the Reader and the Media tile
  menu; and new default shortcuts exist for **Continue reading** (Ctrl/Cmd+Shift+R), **Import
  files…** (Ctrl/Cmd+Shift+I), **Follow live** (Ctrl/Cmd+Shift+L), **Show new posts**
  (Ctrl/Cmd+Shift+N) and Diagnostics **Retry selected targets** (Shift+F5, Ctrl/Cmd+Alt+Shift+R on
  macOS).
- Settle the design system: buttons are 32 dip high like inputs (title-bar icon buttons keep 30),
  controls, sections and message surfaces share the 5 dip corner radius, pages have a 12 dip inset,
  text uses the type scale tokens (SemiBold instead of Bold), links are accent text without an
  outline, secondary actions are **ghost** buttons, and the Ursa banner is replaced by one message
  surface for error, warning, information and success. Downloads, Archive and Media share one
  empty-state layout, drawn icons replace font glyphs (close, more, star, check, chevrons; the
  Reader toolbar actions carry icons), and toasts and the shell message close with an icon button.
  A design lint test keeps new font sizes, colour literals and off-grid spacing out.
- Fix hover and contrast: one hover signal (a hover fill and a 1 px outline that is reserved at rest,
  so nothing moves), pressed and selected rows use the accent surface, and selected rows, tabs and
  footer pages carry an accent bar. Menus, drop-downs, suggestions, toasts and tooltips take the
  palette instead of the old Semi greys; the remaining Semi blue (field focus, selection, check
  and radio, slider, pagination) uses the palette accent. The Light interactive outline is darker
  (3.37:1 on hover fill), the decorative border is `#948A7D` (also in the HTML export), and the Light
  progress bar is the dark accent brown `#4A2203` (3.41:1 on its track), 4 dip high; the Dark track
  no longer equals the hover fill. The ratios are calculated from the palette and pinned by unit
  tests; a measurement of the rendered app is not recorded.
- Tidy the Rules and Settings pages: Rules is three cards (scope picker with its editor, filter
  and templates, effective preview) with the origin link beside the origin text and **Delete** red
  only while it asks for confirmation; the Settings footer actions end on the field edge and lone
  buttons sit beside their control (**Forget reading position**, **Check folder**, **About**).
- Improve screen reader use in the new surfaces: the saved searches split button opens with
  Alt+Down or F4 and is named after every refresh, the priority and favorite badges keep their state
  as hidden text, plugin step chips carry the spoken step name, and dialog footers stay inside the
  window at the minimum size in long languages.
- Add Booru watcher lifecycle rules. Shutdown retires watchers first and keeps the transports until
  the queue has drained; disabling the Danbooru plugin revokes the watcher's ports at once, and
  enabling it again builds a fresh watcher over the same original queue. While MeowChan takes the
  profile exclusively for a maintenance step, watcher checks and commands report that the profile is
  busy, a running check ends with its recorded result, a late 429 is still kept, and watchers resume
  afterwards unless recovery is required. The global pause now stops automatic checks only (a check
  already reading a page finishes it and stops before the next); **Check now** still runs once,
  without unpausing the session or bypassing a provider cooldown. **Danbooru Retry-After cooldown
  maximum (hours)** in Settings caps the provider-requested wait (default 24 hours, range 1 to 168 hours),
  retaining the 60-second floor. **Reset Danbooru cooldown** uses a controlled local barrier across
  transport, scheduler and saved watcher state; the reset itself sends no HTTP request and keeps
  global and individual pauses. It refuses a running watcher check, preserves a late HTTP 429
  and keeps the transport fence if saving fails.
- Add directional upload metering. The request payload that MeowChan's application writes counts as
  network upload per source (see the Statistics entry). The header shows the words Down and Up and
  Read and Write; the tray, the accessible name and the tooltip name download and upload, disk read and
  disk write separately.
- Add reader display settings under **Settings, Reading & media** (**Display** and **Long posts and
  previews**). Changes stay in the Settings draft until **Save** succeeds and then apply to the open
  Reader at once without losing the reading position; **Discard draft** restores the saved values,
  and an invalid number blocks the save and names the field. They are the preview image width (default
  240 px, 120 to 480; the large Reader uses 1.5 times), folding long posts above (24 lines, 8 to
  400), lines in quote previews (8, 3 to 40), the quote preview delay (300 ms, 0 to 2000), reply
  cards per step (5, 1 to 50), lines per reply card (4, 1 to 20), **Posts per reader page** (50, 20
  to 200), the maximum conversation indentation depth (6, 1 to 16), **Spoilers** (Keep hidden, Show
  on hover, Always show) and **Date and time format** (System format, Weekday and seconds, Since
  opening post, Relative to now; the exact date stays in the tooltip). **Enlarge small images when
  fitting** (No limit, or up to 100 to 1600 %, default 200 %) limits only Fit in the gallery.
- Show the Reader's posts as a conversation: **View, Show as conversation** nests a reply beneath
  the most recent earlier post it quotes, but only when its other earlier quotes lie on that
  post's ancestor line (otherwise it stays at the top level); the opening post stays first, the
  separate reply counter is omitted, and deeper replies stay visible at the last indentation level.
  It reorders saved posts only, sends no request, and the switch lasts for the session.
- Sort the Media page by more than thread, newest or random: **Captured**, **File name**,
  **Size**, **References** (saved occurrences of the same bytes), **Tag count** (own media tags
  plus the thread's tags) and **Rating**, with a direction button next to the choice. Files without
  a value (no name, never saved, unrated) stay last in both directions, and a group of identical
  files counts its highest tag count or rating. The criterion and direction are saved and restored;
  **Random** returns to **By thread** on the next start.
- Complete quick tagging across the gallery and the other media surfaces. **Tags** in the
  gallery (also **Ctrl/Cmd+Shift+T**) opens a quick tag panel in the slot of the post panel instead
  of the tag dialog; the two panels exclude each other (**Shift+P** returns to the post panel) and the
  placement rules of the post panel apply. The panel follows the gallery from medium to medium with
  a fresh target frozen to exactly the shown file ("Medium 4 of 27", announced politely), keeps its
  undo steps and the text of the field, and says why a medium cannot be tagged instead of keeping
  the previous file's target. It offers numbered suggestions ranked from the context (tags used
  often and recently, from the thread, on nearby media, same file elsewhere, file name, thread
  title, and Danbooru source tags as new own tags), the tags on the file, **Undo** (which names
  another medium when it reaches back to one) and a **Thread tags** section that is a separate
  list, because thread tags mark the thread and not its files. Default keys, rebindable and
  yielding to saved bindings: **Page Down** and **Page Up** for next and previous medium
  (**Cmd+Down** and **Cmd+Up** on macOS), **Ctrl/Cmd+Enter** to add the typed tag and go on,
  **Ctrl/Cmd+T** for the thread section, **Ctrl/Cmd+Z** to undo and **Alt+1** to **Alt+9** for the
  suggestions. **Advanced…** opens the full tag dialog (occurrences, sorting, long lists) and
  the panel reloads afterwards. The panel texts are in all 12 languages, with text/plural reviews
  but no native-speaker acceptance. The right-click popovers on Media, Reader attachments and
  Archive tiles and marking several media for one tag change (**Shift+Page Down/Up**) are integrated;
  native interaction acceptance remains open.
- Add the seven quick tagging limits under **Storage and limits**, group **Quick tagging**:
  suggestions shown (default 9, 3 to 18), recently used tags remembered (50, 0 to 500), undo steps
  (20, 1 to 100), neighbouring media checked for tags (2000, 100 to 20000), file name words used
  for tags (8, 0 to 32), source tags per medium (24, 0 to 200) and media marked for tagging (500,
  10 to 5000, never above what the tag file accepts). A value outside its range is refused when
  saved and reduced when a settings file is read; the search finds each row. The saved limits apply
  when the gallery panel is opened again. The recent-tag limit also updates immediately on save:
  zero forgets the remembered tags, and re-enabling it does not restore them. The marked-media limit has
  bounds the integrated gallery marking selection. The texts are in all 12 languages, with
  text/plural reviews but no native-speaker acceptance.
- Prepare a lazy scrub preview for videos (positional thumbnails in 5 % slots keyed by the verified
  content, with a bounded disk budget): the code is in, but no control, setting or screen uses it
  yet.
- Keep a decoded gallery image only while its file is still the same file: the check uses the
  file's identity and not only length and time, so a same-length rewrite with restored time and a
  rename over the file are caught, and a second copy of the same bytes in another folder is
  verified before it shares the decoded image.
- Show verified local video posters in the Archive thread list, Reader attachments, Reader media
  and the Media page. A poster is shown only after the local original has been checked, no source
  thumbnail address is fetched, and a cached poster never stands in for a missing original.
  Making a poster is bounded: when the decoder or the 12-second limit stops it, the video simply
  has no poster this time, the failure is not remembered, and a later view tries again; a request
  that you cancel still counts as cancelled, and the caller never waits longer than 14 seconds.
- Open the Rules page on an overview of saved rules, drafts and the built-in defaults; **Create
  rule** and **Edit** open an in-page wizard (scope, settings, review). A successful **Save** in
  the wizard returns to the overview, says "Rule for … saved. Applies to new decisions." in a polite
  status and focuses the saved rule's row (a new rule: its new row). A refused or failed save
  (invalid input, a rule changed meanwhile, a store error) stays in the wizard with its field
  error; **Discard** is unchanged. The text is in all 12 languages, with text/plural reviews
  but no native-speaker acceptance.
- Upgrade: archive schema 5 to 13 (schema 13 adds nullable provider-reported attachment
  width and height), media manifest 4 to 5 (6 for imported representations), work journal pruning
  with one backup and a `user_version` stamp, new `private-tags.json`,
  media index cache (version 4; version 3 files are still read, so there is no cold rebuild
  after the update), `booru-catalog.json`, `local-imports.json` with the `meowchan-import/`
  folder, and the new limit and animation settings.
  `private-tags.json` becomes version 2 at the first tag on a loose file; the exact version
  1 file is kept permanently as `private-tags.v1.bak`. Back up the whole profile first;
  there is no supported downgrade.

## 1.0.2 — 2026-10-31 — stability, media controls and startup recovery

- Automatically activate compatible in-place rebuilds of already established bundled
  plugins at startup, including local `dotnet run` builds and an explicitly selected
  bundle rebuilt before its first activation. Preserve exact settings,
  enabled/disabled choices and rollback history, without another confirmation/restart
  loop. Current delivered and cached bytes are reverified; pins, changed declarations,
  special rights, ambiguous targets and unproven legacy history remain guarded.
- Automatically continue restored watches after proven initial source admission waits,
  retaining real failure diagnostics and check intervals after attempted requests.
  Correlate metadata history through host-owned worker contexts and retire it safely.
- Offer explicitly reviewed NEW selections of currently delivered bundled plugins
  for unproven missing legacy candidates, with exact settings and immutable actual-
  state backup. Preserve enabled choices; never silently transfer pins, permissions
  or source ownership. Conflicting and incompatible entries remain blocked.
- Preserve the first validated v1 plugin-state envelope and its digest before startup
  mutations; do not fabricate historical backups for profiles already written as v2.

- Schedule multiple user-prioritized thread watches without preempting active files
  or starving runnable Normal work. Keep the original manual/board origin policy
  for Normal downloads and the existing bandwidth/default settings.
- Bound effective transfer concurrency at 32 while retaining larger saved settings;
  distinguish configured and effective values in the Downloads summary. Healthy
  initial media admission no longer consumes the shared network-header deadline.
- Keep callback-backed silent MP4 playback progressing through the verified handle;
  include the required avformat demuxer in Linux bundles. Hide only covered Reader
  pagination adorners so they cannot intercept gallery-close input.

- Animate GIFs through bounded verified frame decoding, preserving encoded loops,
  transparency/disposal, pause/resume, zoom and safe retirement on media changes.
  Reader posters open the actual associated gallery animation; no audio is invented.

- Keep the selected repeat mode and media-focus/layout choices across gallery
  openings and application restarts. Existing profiles retain the docked layout.
- Add Manual, Repeat and mixed image/video Slideshow modes. Slideshow is started
  explicitly; images use a configurable display period and videos advance after
  their actual end. Pausing, reading context or losing interaction stops progress.
- Reveal transport at the bottom edge and post context at the right edge, without
  reopening controls for movements in the middle of the image. Pointer focus on
  slideshow Start no longer pins controls; keyboard focus, gestures and menus stay protected.
  Hover changes no saved preference. Keep opaque text and a native docked fallback.
- Pair controls overlay and auto-hide in one option. Replace permanent boxed edge
  indicators with subtle borderless chevrons shown briefly on mouse motion.
  Hidden controls no longer consume the first navigation shortcut.
- Honor autoplay for the first/manual video even with saved Slideshow mode,
  without starting automatic next. Preserve native play/pause intent across
  seeking, volume changes and panel interaction.
- Resume timeline tracking after seek even with pointer hover or keyboard focus;
  route effective media navigation after timeline/volume input, use gallery Up/Down
  for available video volume, and disable timeline keyboard seeks without changing pointer seek.
- Keep the narrow thread reader full-height: its navigation cross overlays the
  posts instead of reserving a bottom strip. Scrollable last-post clearance keeps
  the final content readable; the scrollbar and pagination remain unobstructed.
- Preserve newer gallery volume changes when saving an unrelated Settings draft.
- Restore known thread titles from local metadata, including media-only watches;
  use a cleaned opening-post excerpt only when no real title exists.
- Make central banners and notification toasts explicitly dismissible. Dismissal
  suppresses matching repeats for the session without removing diagnostic history;
  passive toast expiry is not acknowledgement.
- Record clearer plugin-startup failure phases while retaining explicit activation
  choices. The historical Windows/Leftypol incident has not been reproduced.

- Stabilize Windows native-overlay clipping to break redundant clip/focus-adorner
  layout feedback, without claiming a general framework subscription-retention fix.
  Retire overlay controls terminally without cross-root return; reject late pointer
  and timer callbacks after stop/detach and avoid detached coordinate conversion.
  Hide the separate video overlay on image/Reader transitions so an empty owned
  window does not block image slideshow progress as a false dialog.
- Preserve observed macOS fullscreen-entry frames across exit so delayed native
  callbacks do not overwrite the restored window size; unknown user resizes still win.

See the [1.0.2 release notes](docs/releases/v1.0.2.md) for the exact-source
publication gate and evidence limits. Native output checks do not establish
physical-speaker output; the manual Windows field test follows publication.

## 1.0.1 — 2026-10-26

- Keep UI queries independent of slow download commits through background state
  projection, with bounded interactive work and coalesced preference updates.
- Reduce repeated view work through coalesced progress, incremental download rows
  and deferred refreshes for covered archive and reader views.
- Replace repeated filter staging scans with conservative temporary-storage
  accounting, preserving recovery and cancellation handling.
- Reduce gallery context and thumbnail work while retaining full original-media
  verification, including before cached video posters are used.
- Coordinate video switching and shutdown with actual native cleanup completion;
  stale operations cannot control newer playback.
- Preserve the visible reader post after delayed reply counts, guard archive
  favorites during shutdown, and honor later macOS Normal-window requests during
  fullscreen restoration.

See the [release notes and downloads](docs/releases/v1.0.1.md). Early user feedback
reports better responsiveness; the original Windows/external-USB hang has not
been formally demonstrated fixed. No universal speedup is promised.

## 1.0.0

MeowChan keeps its compact Barebones view and existing download, archive and
reader workflows while moving the desktop to Semi + Ursa and adding editable
source and image-filter plugins.

### What's new

- **Plugin sources.** The desktop runs 4chan and 8kun through isolated workers;
  the standalone library still offers explicit provider registration. Lainchan,
  Kohlchan, Wizchan, Endchan, 2ch, Leftypol, Uboachan, ZZZchan and SushiChan
  extend the delivery to eleven sources. Five local filters cover dimensions,
  file rules, SHA-256 blocklists, animation/format and PNG metadata presence.
  Fourteen editable examples are included.
  The bundled compiler builds local C# files without an installed .NET SDK or
  runtime package downloads.
- **Plugin management.** Inspect candidates, edit files, validate settings and
  run an isolated test without creating watches or archive entries. Activation,
  pending changes, pinned releases and explicit last-good selection are stored
  per profile. Image access requires the applicable rule and source grants.
- **Bounded work.** Separate metadata admission, worker limits and target-space
  checks keep unrelated downloads moving. A blocked target retains its work and
  can be checked explicitly. Image filters inspect the same original bytes that
  are subsequently committed; exclusions and technical failures remain distinct.
- **Desktop and reader refinements.** Local download search, explicit action
  counts, clearer errors, keyboard navigation, accessible field labels and
  optional last-reading-position resume accompany the theme migration. Reader
  navigation sits at the lower right without covering posts, and video captions
  stay clear of the post context. Barebones remains a complete persistent view.
- **Archive counts and video controls.** Saved media counts no longer depend on
  the current download generation. Video uses one Play/Pause control, per-media
  repeat and audio controls that explain missing tracks or output.
- **Update checks.** Settings and About expose version checking, a small update
  notice and platform download links. Checks do not install updates.

### Source integrity additions

- Provider SHA-1 is verified against the original bytes, including before image
  filters receive access. Size/MD5 exceptions never bypass SHA-1 or SHA-256.
- Rounded provider sizes use a separate raw hint and do not become exact byte
  expectations or rule limits. Saved file sizes still describe measured bytes.
- Archive schema 5 and media manifest 4 preserve these fields. Current readers
  retain support for earlier schemas/manifests; older applications cannot write
  these new formats. Existing revision keys without the new metadata stay stable.
  Library/SDK positional constructors are unchanged; providers opt in through
  `ExpectedSha1` and `ProviderSizeHint` initializers. SHA-1 uses Base64 of 20 bytes;
  local asset identity and integrity continue to use SHA-256.

### Breaking (Library/SDK)

`libmeowchan` and `MeowChan.PluginSdk` are not stable APIs in 1.x; minor releases
may contain breaking changes. Recompile library consumers against this version.
`CapturedPost.Ordinal` and its constructor parameter now use `long` to retain
the full order value supplied by a source. Consumers with explicitly typed
ordinal variables should use `long`; existing persisted integer values remain
readable. Plugin SDK references remain independent of the desktop and library;
the optional Host package supplies compiler and worker integration.

The draft-only `ArchiveSearchSpec.WorkFilterFromIndex` / `WorkFilterToIndex` and
`MediaRatingProjection` UI helpers are now internal. Consumers should use
`ArchiveWorkFilter` and rating values 1–5 / null, mapping their own UI filter
indices and sort order. Stored search and rating formats are unchanged.

New `ArchiveCatalog.CaptureAsync` observations now receive exact attachment
revision keys, even when a caller omits the key. A custom provider that downloads
without acquisition/attachment references and later captures only a matching
media ID/size/MD5 no longer gets an implicit gallery/export association. A local
historical unchanged consumer binary passed with its original Core DLL and
failed its gallery association check after the DLL was replaced; preserved
call signatures do not preserve that earlier behavior. Recompiling alone does
not migrate the old logic: freeze the complete provider metadata, compute
`MediaRevisionKeys` acquisition and post/position references, supply them in
`DownloadItem` before enqueueing, and capture the same observation afterward.
The [updated package consumer](samples/LibMeowChan.Consumer/README.md) demonstrates
this path. Genuinely old stored null-key attachments retain strict legacy
matching; new observations do not receive an unsafe legacy fallback.

### Upgrade and validation

Existing source identities, original media paths, archives and watch state are
retained. Archive and work-journal migrations preserve source ordering and keep
media variants separate. Extract the complete desktop payload, including its
`plugin-worker`, `plugin-compiler` and `plugins` directories. Authoring and
hosting instructions are in the [plugin guide](docs/plugins/README.md).

Package source, automated validation run and checksums are recorded in the release
inventory. Physical hardware, accessibility and everyday-use coverage retain
the limitations in the [release notes](docs/releases/v1.0.0.md).

## 0.9.0

The first stable release under the **MeowChan** name introduces a redesigned Avalonia desktop interface, with Barebones as the simple default for new profiles and Simple and Advanced views for more detail. The 4chan/8kun download engine and durable sessions remain; the independently usable library is renamed to `libmeowchan`.

### What's new

- **Shared local gallery.** Thread context actions, saved-media tables/tiles and inline images open one viewer with Left/Right, Fit/1:1, zoom/pan and saved-post context. Gallery navigation from search includes every found thread in current sort order across result pages, including images from nonmatching posts; saved-media navigation follows its sort/version filter. Animated images show a first frame. Preview safety limits are 64 MiB and 80 million source pixels.
- **Full-window reader and video.** Double-click a thread row/card to read captured posts; Shift+Enter or the context menu opens its gallery. Reader/gallery navigation retains the originating selection and search. Closing the gallery returns to the post associated with the currently shown medium. Saved videos have offline poster previews and play through LibVLC in the gallery. F11 toggles fullscreen across the workspace, reader and gallery.
- **Durable media follow-up.** Consecutive 404s pause 15/30/60/120/240 minutes, then at least 240. A terminal source gets a fixed 12-hour follow-up from its first durably recorded end. Restart/pause do not extend it; completion can retain missing 404 media. Other exhausted/capture/storage failures require intervention. Check-now respects media pauses; manual retry grants one outer attempt, including after completion, without a new watch or end window.
- **Compact repeat export.** Known export targets survive restart. Choose a new folder or explicitly update an inspected earlier export; Open folder opens the current successful result. Modified or reduced output preserves the previous folder after confirmation.
- **Selection and archive cleanup.** Multi-select watches and archived threads for copy, removal and portable combined HTML export. Permanent archive deletion previews the files and requires confirmation; ordinary Delete removes watches while keeping their archive. Favorites track exact saved-media revisions and verified originals can be exported without a new download.
- **Board admission.** A preview wizard filters discovered threads by literal title/opening-post text and shows reasons and individual choices before adding a batch. Removed board threads remain excluded until reactivated; filter changes affect future admissions.

- **Check now and separate media retry.** Downloads and Diagnostics can request a check on the exact watch. Checks coalesce, obey provider limits and respect media due times. The separate media retry grants one outer attempt without changing previous rule decisions; completed-thread repair does not restart source monitoring.
- **Persistent Pause/Resume.** Header and menu stop running transfers and source requests as well as queued work; completed files remain intact, and interrupted transfers restart after Resume. Pause survives desktop restarts.

- **Local archive search and navigation.** Search retained post text, titles and identities, filter by source/board/state/capture preference and sort results. Captured quote targets open on the correct post page; local backlinks and reading-position history work across threads. Missing and external references remain explicit without remote fetching.
- **Portable HTML thread export.** Archive writes a new independent folder with captured posts, its own CSS and verified matching saved originals. Retained older media revisions remain selectable by captured checksum; missing media and preserved rule exclusions are explained. Known earlier exports can be explicitly updated or kept by choosing a new folder. Updates stage a complete new result; changed/extra files, associated legacy exports and reduced output require preserving the old folder as a backup. Media-only archives export a current-original gallery.

- **New cat icon.** The selected photographic cat-head cutout now identifies the app, its windows and tray across the desktop packages.
- **Three desktop views.** Barebones is the default, with a smaller, denser window. Simple and Advanced offer more detail. Each view keeps its own density, reading size, archive layout and table column visibility, width and order. Column menus let you choose or reset the displayed columns. Switching views preserves the running session, selection and input.
- **Downloads and Settings pages.** Both remain in the same shell, with navigation at the bottom. Switching pages retains URL input, selection, details, invalid settings drafts and running downloads. Save and Cancel stay on Settings; About opens from the application menu or the cat logo in the header.
- **Compact workspace.** The footer selector lists Barebones, Simple and Advanced. Grouped table cells and initially closed details give downloads more space; import results expand within the intake panel. Menu icons adapt to their theme. Shared button states, readable primary labels, keyboard focus and aligned Settings actions follow the same Dark/Light styling.
- **Appearance and language preferences.** Dark/Light themes, normal/compact density and built-in English/German are saved in the profile. Optional data-only JSON language packs load at startup, with English fallback and visible warnings for invalid or missing packs.
- **Batch URL admission.** Add or Enter accepts comma- and newline-separated thread/board URLs through the existing provider registry. Each entry receives a result, including duplicates and failures; valid later entries still run. Failed lists remain editable, and edits made during an import are preserved.
- **Details for threads and boards.** A side panel, or an overlay in narrow windows, shows the selected URL, actual assigned folder, status and current errors. Thread details also show saved/known media and queued/active media counts. Folder, browser, copy and remove actions remain accessible.
- **Reusable URL copying.** Copy a single URL or all watched thread and board URLs as a newline-separated list. Empty Add, the tray action and the main-window paste shortcut import the clipboard once when explicitly invoked.
- **Updated desktop dialogs.** About and startup errors use the new appearance and localization while retaining profile/tray recovery paths.
- **Linux tray lifecycle fix.** Avalonia 12.1.4 includes the upstream correction for asynchronous registration continuing after tray disposal. Matching Actipro/DataGrid packages, native graphics dependencies, package locks and notices are updated.

### Upgrade and behavior notes

- Existing profiles, watched URLs and assigned download paths remain usable. Stop all older application/library writers and back up the full profile and media manifests before upgrading. New profile/media leases do not coordinate with older writers; concurrent old/new access and downgrades are unsupported. Fresh profiles use the MeowChan name, while an existing installation's selected profile/destinations remain in place. `MEOWCHAN_PROFILE` selects an absolute profile path. New profiles default to **Barebones, Dark and English**, with the view’s default density. Main-window theme/view changes save immediately; pending Settings changes require a successful **Save**. Cancel reloads confirmed settings; neither action leaves the page.
- **Double-click a thread row/card to open its reader**; Shift+Enter or the context menu opens its gallery. Archive context actions also include HTML export. Board double-click retains details. Open folder and thread details remain explicit actions. Escape closes details; Ctrl+L/Cmd+L switches to Downloads and focuses URL input, and Shift+Enter inserts a newline.
- Progress is **saved / selected media**, with rule exclusions shown separately; it is not bytes or a final thread size. Monitoring continues at 100%. “Archived” describes the source, not a local HTML archive. The import report describes the latest import, not a persistent history.
- View/theme/language preferences and normal/maximized window geometry persist. Startup fits the default window to the available work area; leaving fullscreen restores the previous window state. Density, reading size, column visibility/width/order, archive layout and reader split are saved separately for Barebones, Simple and Advanced.
- .NET 10 and the existing platform targets are retained. Library consumers must use the `libmeowchan` package/assembly and `MeowChan.*` namespaces. No binary redirect is provided. Durable retry/lifecycle state requires explicitly passing `WorkStateStore`; the default is in memory.

### Release status

Release downloads are ordered as a self-contained Windows x64 ZIP with VLC; self-contained, ad-hoc-signed macOS Apple Silicon and Intel DMGs with VLC; Linux x64 and ARM64 AppImages with VLC; then Linux bundled-VLC and system-VLC tar archives and their corresponding source archives. The macOS apps have no Developer ID signature or notarization, so first launch may need manual approval in Privacy & Security. The 13 binary and source assets have a `SHA256SUMS` companion. See the [package-to-offline guide](docs/Help.md), [0.9.0 release notes](docs/releases/v0.9.0.md) and [platform validation record](docs/platform-support.md).

### Download engine and archive

The desktop also contains live Diagnostics, a persistent Archive with an offline post/media reader, and inherited media rules.

- Media admission is bounded (256 pending reservations by default), cancellable and fair between manual and board-discovered work; revision successors share that pending budget. Board origins survive restart, and explicit URL admission promotes a tracked thread to manual priority.
- Sources shows registered adapter capabilities and actual watch observations, with shared URL admission, canonical source rules and exact-watch navigation. Registration does not indicate site availability; external providers may optionally declare capabilities without an interface-breaking change.
- Diagnostics shows current watch failures, request/cooldown state, content-storage failures and session warnings, with copy and exact-watch navigation.
- Archived posts embed verified local image thumbnails. Visible images load asynchronously with bounded concurrency; clicking opens the shared gallery. Compact posts stack images above wrapped text, while wider readers put images beside text. Unsupported, missing or mismatched attachments remain explicit.
- The local SQLite catalog retains observed posts for 4chan/8kun. Media may remain on NAS drives; slow media discovery does not block local reading. Removing monitoring preserves captured content. New watches capture posts; restored older watches start media-only until explicitly enabled.
- Rules resolve allowed extensions and maximum metadata file size through Global → Source → Board → Thread, with visible origins and durable first decisions. Existing decisions and files survive later changes. Unknown sizes remain allowed; this is not a transfer-byte cap.
- Manifests retain saved media versions, and the independent library reader verifies selected bytes. Changed size/hash during an active download schedules the latest revision afterward.

Progress now uses **saved / selected media**, with exclusions shown separately. The additive `ThreadContentRuntime`, `ArchiveReader`, rules and media-reader APIs remain independent of Avalonia. Back up the profile and media manifests before upgrading: v1 manifests are accepted, but the new v2 history is not a downgrade format for older binaries. The writer also migrates schema-1 archive catalogs atomically to schema 2 for indexed search and quotes; old schema-1-only readers cannot read the upgraded catalog. The current passive reader can still read schema 1 without migrating it.

Sources, persistent pause, local search/quote navigation and both single-thread and combined HTML export are implemented. Structured packages/import, TUI/daemon clients and dynamic plugin loading remain later work.

## 0.8.0 (released as oChan)

This update rebuilds download and session handling for 4chan and 8kun and makes `libochan` usable independently of the desktop app.

### What's new

- **More reliable source checks.** Updated 8kun media URLs, canonical URL handling and conditional thread requests reduce broken or duplicate work. Archived or missing sources remain distinguishable from unfinished media downloads.
- **Controlled HTTP requests.** Shared request pacing, bounded retries, server cooldowns and request/body deadlines handle rate limits and temporary failures. Stopping a watch cancels its requests and waits for cleanup.
- **Verified downloads.** Size and checksum checks, atomic file publication and manifests prevent partial files from appearing complete. Existing unrelated files are preserved. Rechecks retry failed media and repair missing or changed files even when the thread response is unchanged; cached verification reduces repeated disk reads.
- **One shared download queue.** Parallel-download and bandwidth limits apply across all watched threads. Duplicate jobs are suppressed, and removal waits for the affected downloads to stop. Removing a board leaves its admitted threads running; removing a thread prevents automatic rediscovery until it is explicitly added again.
- **Durable sessions and settings.** With session restore enabled, watch changes are saved as they happen. Saved sessions retain removed-thread suppression and assigned download roots. Settings are validated before use, save failures are visible, and recovery preserves damaged files. Changing the output root keeps existing watches in their assigned directories.
- **Desktop fixes.** Thread rows show source state, media progress and queued/active counts. Sorting handles numeric values correctly, context actions target the clicked row, and folder actions open the assigned destination. Clipboard import, settings dialogs and tray fallback are more reliable; Exit remains accessible without a working tray.
- **Standalone library.** `libochan` is a separate library project with local NuGet packaging, without Avalonia or desktop configuration. It provides explicit provider registration, asynchronous session control, typed snapshots and isolated state notifications. Logging is optional and silent by default. A package consumer sample verifies download and reuse through public APIs.

### Upgrade notes

- **.NET 10 replaces .NET 8.** Source builds use the SDK pinned in `global.json`; library consumers require .NET 10. Self-contained desktop packages include the runtime.
- **Download paths now separate providers:** `<root>/<source>/<board>/<thread>/<media ID>.<extension>`. The default root is now `Downloads/oChan` under the user home directory; existing settings retain their configured root. Legacy files discovered through current provider metadata are imported only when size and MD5 match, leaving the originals untouched. Old completion markers alone are not trusted; interrupted transfers restart from the beginning.
- **Profiles keep their existing locations:** `%APPDATA%/.oChan` on Windows and `$HOME/.oChan` on macOS/Linux. Older saved URL lists are accepted when session restore is enabled. Only one application instance may own a profile; use an absolute `OCHAN_PROFILE` directory for a separate instance.
- **Library integration changes are breaking.** Source integrations must adopt explicit dependencies, asynchronous session operations and snapshot notifications. Desktop configuration is no longer part of the library. See the [session API](docs/Registry.md) and [package consumer sample](samples/LibMeowChan.Consumer/README.md).

### Packages and validation

Packaging targets Windows x64, Linux x64/Arm64 and macOS Intel/Apple Silicon. Release builds use a pinned SDK and reviewed dependency locks, with expanded offline tests, graphical checks and package validation. Extract the complete archive, including its native libraries and notices.

Final native acceptance of the extracted packages is still outstanding across the target matrix. macOS bundles are unsigned and not notarized; native launch and Gatekeeper validation remain open. Linux requires glibc and an X11 or XWayland desktop. The [platform validation record](docs/platform-support.md) lists prerequisites and the evidence available for each target.
