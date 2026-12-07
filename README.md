<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="Assets/meowchan-dark.png">
    <img src="Assets/meowchan.png" alt="MeowChan cat logo" width="256">
  </picture>
</p>

<h1 align="center">MeowChan</h1>

<p align="center"><strong>1.2.0</strong></p>

<p align="center">Original media. Better viewing. Your archive, offline.</p>

<p align="center">
  <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-win-x64.zip"><img alt="Download for Windows x64" src="https://img.shields.io/badge/Windows-x64-0078D6?style=for-the-badge&logo=windows&logoColor=white"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-arm64.dmg"><img alt="Download for macOS Apple Silicon" src="https://img.shields.io/badge/macOS-Apple%20Silicon-000000?style=for-the-badge&logo=apple&logoColor=white"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-x64.dmg"><img alt="Download for macOS Intel" src="https://img.shields.io/badge/macOS-Intel-555555?style=for-the-badge&logo=apple&logoColor=white"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-x64.AppImage"><img alt="Download for Linux x64" src="https://img.shields.io/badge/Linux-x64-C2410C?style=for-the-badge&logo=linux&logoColor=white"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-arm64.AppImage"><img alt="Download for Linux arm64" src="https://img.shields.io/badge/Linux-arm64-9A3412?style=for-the-badge&logo=linux&logoColor=white"></a>
</p>

<p align="center">
  <a href="https://github.com/grassmann-it/MeowChan/releases/latest"><img alt="Version" src="https://img.shields.io/github/v/release/grassmann-it/MeowChan?style=for-the-badge&label=version&color=0a7bbb"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/grassmann-it/MeowChan/total?style=for-the-badge&label=downloads&color=238636"></a>
  <a href="https://github.com/grassmann-it/MeowChan/stargazers"><img alt="Stars" src="https://img.shields.io/github/stars/grassmann-it/MeowChan?style=for-the-badge&logo=github&color=f5c518"></a>
</p>

MeowChan is a desktop app that watches imageboard threads and boards and saves original media and posts on your computer. You can search and read captured threads offline, browse your media, or export a thread as a portable HTML folder.

[**Get MeowChan 1.2.0 →**](https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.0) · [Quick start](#quick-start) · [User guide](docs/Help.md) · [Release notes](docs/releases/v1.2.0.md)

## Downloads

| Platform | Download 1.2.0 |
| --- | --- |
| Windows x64 | [ZIP](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-win-x64.zip) |
| macOS — Apple Silicon | [DMG](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-arm64.dmg) |
| macOS — Intel | [DMG](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-x64.dmg) |
| Linux x64 | [AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-x64.AppImage) |
| Linux ARM64 | [AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-arm64.AppImage) |

[All 1.2.0 packages, including Linux archives](https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.0) · [SHA256 checksums](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/SHA256SUMS)

### Platform requirements and upgrades

All desktop packages include .NET. Linux requires glibc, an X11 or XWayland session and native graphics and font libraries. AppImages and bundled-VLC archives include VLC. For a system-VLC archive, install LibVLC 3 (3.0.20 or newer) and its media and output plugins. The macOS app is ad-hoc signed and may need approval in Privacy & Security on first launch. [Platform requirements](docs/platform-support.md#upstream-requirements-checked-on-2026-10-10) · [Linux startup](docs/Help.md#linux-packages-and-startup) · [macOS first launch](docs/macos-signing.md)

Before upgrading, close MeowChan and any other writers, then back up the complete profile and media folders. Keep that copy separate so you can restore it if you need to go back. A profile used by 1.2.0 cannot be downgraded to 1.1.3; only a backup made before the upgrade runs with 1.1.3 again. [Backup guide](docs/Help.md#upgrading-and-backups) · [1.1.1 upgrade notes](docs/releases/v1.1.1.md#upgrading-from-110) · [1.1.0 upgrade notes](docs/releases/v1.1.0.md#upgrading-from-102)

## What you can do with MeowChan

- **Watch threads and boards.** Follow a thread on a supported source such as 4chan or 8kun, or watch a board to discover new threads automatically. Preview the board’s threads and filter by title or opening post to choose which ones to follow. [Board watches](docs/Help.md#board-admission-and-exclusions)
- **Control your downloads.** Choose media types and size limits for all downloads or for a particular source, board or thread. Set a bandwidth limit, cap how many parallel transfers a single source may use, give a thread priority, or pause and resume unfinished transfers. After a brief network or server error, an automatic retry can continue an interrupted file with an HTTP byte range when the server supports it. Expired verification receipts can lead to background rechecks at a pace you set under **Settings → Downloads**. [Rules](docs/Help.md#rule-templates) · [Download scheduling](docs/Help.md#download-scheduling)
- **Read and search your archive.** Search captured posts, save a search, and follow quotes and replies in the Reader. Resume at a saved reading position, bookmark a post with a note, or arrange threads into a reading group. Export selected threads and their saved media as one offline HTML collection. [Archive searches](docs/Help.md#archive-filters-and-saved-searches) · [HTML export](docs/Help.md#portable-html-export)
- **Browse the Gallery and Media page.** Zoom in on a photo or play a saved clip in the Gallery. On the Media page, filter your collection by tag, type or rating, see which threads share an identical file, find visually similar local photos with **Find similar…** (opt-in perceptual-hash index), and export matching originals. You can also import your own files or browse read-only media folders. [Media filters](docs/Help.md#media-filters-and-focus-mode) · [Find similar photos](docs/Help.md#find-similar-photos) · [Importing files](docs/Help.md#importing-your-own-files)
- **Tag and rate what you save.** Give a thread or an exact media revision private tags. Work through untagged files in the tagging queue, apply a set of tags with a stamp, mark favourites with a heart and rate media from one to five stars. [Tagging queue](docs/Help.md#tagging-queue-and-settings) · [Media ratings](docs/Help.md#media-ratings)
- **Search Booru sources.** Browse tag searches as a list, grid or gallery and restore saved search tabs at startup. Choose **Download original** to save an available original. Gelbooru.com requires an API key and numeric user ID for searches and single posts. Watchers for Gelbooru.com are unavailable in 1.2.0; account approval does not enable them. The **Booru Watchers** tab in Downloads counts and filters your watchers and offers actions for supported watchers. [Booru setup](docs/Help.md#set-up-booru) · [Booru accounts](docs/Help.md#booru-accounts) · [Booru Watchers](docs/Help.md#saved-watchers)
- **Manage plugins and sources.** Choose the bundled sites for a new profile during setup or change them later under **Plugins → Sources**. The Plugins page groups sources by type and shows notices by saved on/off state, with next steps where available. Bundled source plugins can share worker processes, restart automatically after unexpected exits and isolate repeatedly crashing plugins into their own process for the session. Five local filters cover dimensions, file size and names, SHA-256 blocklists, animation and file formats, and PNG metadata. [Plugin guide and inventory](docs/plugins/README.md)
- **Make the interface yours.** New profiles start in Simple view. Choose Barebones for a compact layout or Advanced for more controls. Pick a light, dark, system, sepia or classic theme, choose one of six colour presets (each with its own heart and star colours), import a theme from Base16, KDE, VS Code, Windows Terminal or GTK, set fonts, rounding and density, and customise keyboard shortcuts and toolbars. The interface offers 12 languages, including ten preview translations that are stored compressed in the app and load when you choose them. Toolbars move actions that can change places into **More** when space runs out. Some actions always stay in that menu. [Desktop views](docs/Help.md#desktop-view-defaults) · [Toolbars](docs/Help.md#toolbar-layout) · [Language packs](docs/Help.md#language-packs) · [Keyboard shortcuts](docs/Help.md#customizing-shortcuts)
- **Run quietly in the tray.** Staggered watch startup, verification receipts, read budgets and process-wide disk-read diagnostics under **Status → Performance** keep background work calm and visible. Bundled source plugins can share worker processes to save memory. The network history graph keeps recording while the window is hidden. [Performance details](docs/releases/v1.2.0.md#performance)

## New in 1.2.0

- **Downloads Details and mini reader.** Use **Info**, **Problems**, **Posts** and **Media** to check a watch, retry failed files or read captured posts. **Read + media** plays saved video alongside the post. The post dock is exclusive to Downloads. The separate **Replies** tab is gone. Replies open inline in **Posts**. [Downloads mini reader](docs/Help.md#downloads-mini-reader)
- **Compact workspace headers.** Actions and tabs replace repeated page titles. View controls sit on the right, and space-sensitive actions move to **More**. The title bar shows download counts, problems and transfer rates. Mila and Simba appear in empty states. In-app notifications default to **Important only**. [Toolbar layout](docs/Help.md#toolbar-layout)
- **Redesigned Booru workspace.** Browser tabs have their own row, and **Details** keeps facts, tags and actions beside the selected result. Changes to content rules or preview privacy withdraw loaded previews immediately. [Booru setup](docs/Help.md#set-up-booru) · [Preview privacy](docs/Help.md#content-profiles-and-preview-privacy)
- **A new look and your own themes.** Soft surface steps instead of outlines, a calmer type scale, one slim bottom band, and the earlier look as the themes **Classic (dark)** and **Classic (light)**. **Window material** (Mica, Acrylic or Blur, as an accent only) is opt-in. Theme format v2, imports from Base16/Base24, KDE, Visual Studio Code, Windows Terminal and GTK/libadwaita, `.meowpack` theme packages, a theme studio, your own fonts and mascot, and adjustable rounding, density, text size and motion. [Themes and colors](docs/Help.md#app-themes-and-colors) · [Window material and effects](docs/Help.md#window-material-and-effects) · [Theme studio and packages](docs/Help.md#theme-studio-imports-and-theme-packages)
- **A stronger reader.** Search with options and filters, a thread overview, **Jump to day…**, customizable toolbars and tags with kinds, parents and saved filters. The tagging walk has shortcuts to finish, skip, undo and copy tags from the previous item. [Reader find and thread overview](docs/Help.md#reader-find-thread-overview-and-jump-to-day) · [Tag kinds and saved filters](docs/Help.md#tag-kinds-parent-tags-and-saved-filters) · [Tagging keys](docs/Help.md#tagging-queue-and-settings)
- **Review and workflow.** **Mark for deletion** flags files for later review, drag and drop moves files, folders and links in and originals out, a color picker checks contrast, and system notifications report finished background work. [Mark for deletion](docs/Help.md#mark-for-deletion) · [Drag and drop, color picker and notifications](docs/Help.md#drag-and-drop-color-picker-and-system-notifications)
- **Find similar photos offline.** Right-click any locally saved original photo in **Media** or the **Gallery** and choose **Find similar…**. Saved video poster images can take part when you turn on **Include saved video poster images**. Turn on the opt-in **Local photo similarity index** under **Settings → Storage and limits**; background indexing shares the media-folder read budget, yields to user activity and enforces all Booru content rules. [Details](docs/Help.md#find-similar-photos)
- **Resilient shared plugin workers.** Bundled source plugins can share worker processes (default 8 per worker, range 1–32; own builds, installed packages, filters and taggers always run in their own process), keep concurrent requests tied to their active plugin slots, restart automatically with backoff after unexpected exits, and isolate a repeatedly crashing plugin into its own process for the session (**Shared worker crashes before isolation**, default 2, range 2–10). [Details](docs/Help.md#sources-and-plugins)
- **Process-wide disk-read diagnostics.** **Status → Performance** compares comprehensive app-side disk reads with operating-system process read counters in binary units, warns on sustained unattributed reads (default 64 MiB/min, range 1–16 384), and exports minute samples as TSV. The minute log has 78 columns. [Details](docs/Help.md#performance-diagnostics)
- Open **Plugins** to see sources in groups and which ones need attention. Plugin details show the selected build and the next step when one is needed. The plugin marketplace arrives with 1.4.0.
- Use the **Booru Watchers** tab in Downloads, with a count in its title, a status filter and a **Remove** action for supported watchers. Non-secret Booru account fields display in plain text with undo, and Booru content boundaries apply consistently across restored tabs, ratings, audio probes and imports.
- With the new bundled Endchan build, watch and download from `magrathea.endchan.net` as a separate experimental source. Endchan and Magrathea keep separate watches and files but share the plugin switch. [Magrathea setup and upgrade notes](docs/plugins/using-plugins.md#endchan-magrathea)
- **Media index and receipts.** The on-disk media index can present cached rows while it checks for updates. The download queue can skip rereading unchanged originals using verification receipts kept across restarts (including local Linux filesystems and provisional post-upgrade receipts). Under **Settings → Downloads**, set their lifetime (default 72 hours, range 1–720) and the idle recheck rate cap (default 60 files/min, range 1–600). **Check local files…** works independently of receipts.
- Threads that wait for **Confirm storage location** can be confirmed together from the **⋯** menu in Downloads or from **Status → Diagnostics**. MeowChan adopts files that are already there, queues only the missing ones, shows progress and can be cancelled. Same-volume download folder moves unbind unverified legacy entries so they can be confirmed cleanly. [Details](docs/Help.md#download-scheduling)
- Add 2ch archive thread pages such as `https://2ch.life/media/arch/2022-09-23/res/471209.html`. If 2ch no longer serves the originals, MeowChan can save preview images instead and marks the thread accordingly.
- **Missing media and network backoff.** HTTP 404 media retries follow an increasing delay and stop automatically twelve hours after the recorded source end. A manual retry gives each selected missing file one attempt. Repeated HTTP 429 responses escalate across cooldown expirations until the configurable **Quiet period for resetting the HTTP 429 counter** elapses (default 10 min, range 1–60 min), and marked Cloudflare/browser challenges are recognized explicitly while honoring `Retry-After`.
- Two read budgets cap background disk reads in binary units: **64 MiB/min** (range 1–256) for background rechecks, archive file checks and storage confirmation, and **64 MiB/min** (range 1–4096) for media-folder hashing and local photo similarity indexing.
- Cap how many parallel transfers a single source may use within the total limit (**Settings → Downloads**, range 1–256; the default of 256 adds no cap beyond the total limit). Restored watches start spread over a configurable start window (default 120 seconds; 0 starts all first checks at once), and saved media of ended threads is checked only when something changed (on by default).
- Follow plain-text replies such as `>>123` to captured posts in the Reader, even if the original post did not include a link, and edit thread tags from the **Thread** section of the Gallery's Tags sidebar.
- In **Settings → Reading & media**, automatic hardware video decoding uses the GPU when possible and falls back to the CPU on failure. Turn it off to force CPU decoding.
- Technical settings are grouped into collapsible **Advanced** sections with a **Reset group…** button for each.
- Everyday usability and accessibility polish across pages and dialogs: watch-removal **Undo** notification, live search in **Manage own tags** and **Reading history**, calmer yt-dlp import dialog, batch-only cancel in Download link collection, confirmed stop counts in Managed images, `Ctrl/Cmd+F/S` in Keyboard shortcuts, grouped known failure summaries in Diagnostics, localized error handling in folder pickers, archive tiles and **About → Licenses**, and selectable/copyable paths and SHA-256 hashes.
- Open the interface in one of ten preview languages that ship compressed and load on demand, read the installed version's notes offline under **About → What's new**, and restore a hidden or minimized window on macOS by clicking the Dock icon.

[Full 1.2.0 changes](CHANGELOG.md#120) · [Upgrading and backups](docs/Help.md#upgrading-and-backups)

Earlier highlights: 1.1.3 added side-by-side reading of text-only posts, animated GIFs in the media sidebars, picture look-ups with SauceNAO, IQDB or Google Lens, and background cycling with **B** in the Gallery. [1.1.3 release notes](docs/releases/v1.1.3.md)

## Take a look around · 1.1.3 captures

In the **Gallery**, the heart and five stars mark this cat portrait as a favourite. Choose another photo from the filmstrip below. [All 12 screenshots and capture notes](docs/screenshots/1.1.3/README.md)

[![Five-star favourite beneath pink flowers, with a filmstrip of saved photos below](docs/screenshots/1.1.3/gallery-overview.png)](docs/screenshots/1.1.3/gallery-overview.png)

| Reader · meet Pirate | Media · sort by rating |
| --- | --- |
| [![Pirate curled up in a blanket, with the original post beside the photo](docs/screenshots/1.1.3/reader-pirate.png)](docs/screenshots/1.1.3/reader-pirate.png) | [![Cat photos sorted by rating with the selected portrait in the light sidebar](docs/screenshots/1.1.3/media-rating-sort-de.png)](docs/screenshots/1.1.3/media-rating-sort-de.png) |

| Booru · resize the sidebar | Tagging · queue and ratings |
| --- | --- |
| [![A widened Danbooru preview beside the search results, with a tooltip on the divider](docs/screenshots/1.1.3/booru-sidebar-divider.png)](docs/screenshots/1.1.3/booru-sidebar-divider.png) | [![A five-star favourite selected in a grid of cat photos queued for tagging](docs/screenshots/1.1.3/tagging-grid.png)](docs/screenshots/1.1.3/tagging-grid.png) |

| Archive · favourite threads | Gallery · transparency |
| --- | --- |
| [![Hearts beside saved threads with Pirate’s post open in the Reader](docs/screenshots/1.1.3/archive-favourite-hearts.png)](docs/screenshots/1.1.3/archive-favourite-hearts.png) | [![A checkerboard behind the cat’s ears and whiskers with the background menu open](docs/screenshots/1.1.3/gallery-checkerboard.png)](docs/screenshots/1.1.3/gallery-checkerboard.png) |

[Earlier captures](docs/screenshots/) · [1.2.0 gallery plan](Assets/screenshots/1.2.0/README.md) · [1.1.2](docs/screenshots/1.1.2/README.md) · [1.1.1](docs/screenshots/1.1.1/README.md) · [1.1.0](docs/screenshots/v1.1.0/README.md) · [1.0.1](docs/screenshots/v1.0.1/README.md) · [1.0.0](docs/screenshots/v1.0.0/README.md) · [0.9.0 layout and screenshots](docs/history/0.9.0-layout.md)

<!-- RELEASE-GALLERY-1.2.0:START:readme -->
<!--
## Take a look around · 1.2.0

All 1.2.0 captures use a fixed 1600×1000 window over a neutral SFW demo profile in light and dark themes. [All 1.2.0 screenshots and capture notes](Assets/screenshots/1.2.0/README.md)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/downloads-details-en-dark.png">
  <img src="Assets/screenshots/1.2.0/downloads-details-en-light.png" alt="MeowChan 1.2.0 — Downloads workspace with docked Details inspector">
</picture>

| Thread Reader | Media & Gallery |
| --- | --- |
| <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/reader-en-dark.png"><img src="Assets/screenshots/1.2.0/reader-en-light.png" alt="MeowChan 1.2.0 — Offline Thread Reader with quotes, replies, and media sidebar"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/media-gallery-en-dark.png"><img src="Assets/screenshots/1.2.0/media-gallery-en-light.png" alt="MeowChan 1.2.0 — Media and Gallery viewer with filmstrip and ratings"></picture> |

| Tagging | Booru Gallery |
| --- | --- |
| <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/tagging-en-dark.png"><img src="Assets/screenshots/1.2.0/tagging-en-light.png" alt="MeowChan 1.2.0 — Tagging queue with stamp set and quick-tag panel"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/booru-gallery-en-dark.png"><img src="Assets/screenshots/1.2.0/booru-gallery-en-light.png" alt="MeowChan 1.2.0 — Booru search and inline gallery over SFW demo posts"></picture> |

| Booru Watchers | Sources & Plugins |
| --- | --- |
| <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/booru-watchers-en-dark.png"><img src="Assets/screenshots/1.2.0/booru-watchers-en-light.png" alt="MeowChan 1.2.0 — Booru watchers overview and status indicators"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/plugins-en-dark.png"><img src="Assets/screenshots/1.2.0/plugins-en-light.png" alt="MeowChan 1.2.0 — Merged Sources and Plugins page"></picture> |

| Settings | Status & Performance |
| --- | --- |
| <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/settings-en-dark.png"><img src="Assets/screenshots/1.2.0/settings-en-light.png" alt="MeowChan 1.2.0 — Settings editor with category navigation and search"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/status-performance-en-dark.png"><img src="Assets/screenshots/1.2.0/status-performance-en-light.png" alt="MeowChan 1.2.0 — Status page with Statistics, Performance diagnostics, and Diagnostics"></picture> |
-->
<!-- RELEASE-GALLERY-1.2.0:END -->

## Quick start

1. Choose your package under [Downloads](#downloads). On Windows, extract the whole ZIP and run `MeowChan.exe`. On macOS, open the DMG and drag `MeowChan.app` to Applications. On Linux, make the AppImage executable and run it, or extract a Linux archive and run `./MeowChan`.
2. Open **Settings**, choose a download folder and save. In **Downloads**, paste a supported thread or board URL and choose **Add**. For a board, review the threads you want to watch.
3. Open **Archive** after posts and media have been saved. Double-click a thread to read it, or right-click and choose **Open in gallery** or **Export as HTML**.

Moving from GChan? [Import your watches and saved files](docs/Help.md#moving-from-gchan) · [Deutsche Anleitung](docs/user-guide/gchan-umstieg.md)

## Build and run

From a source checkout, use the .NET 10 SDK specified in [global.json](global.json). Restore the locked dependencies, build the solution and start the desktop app.

```sh
dotnet restore MeowChan.sln -p:Configuration=Release --locked-mode
dotnet build MeowChan.sln -c Release --no-restore
dotnet run --project MeowChan.csproj -c Release --no-build --no-restore
```

To use the downloader in your own .NET application, build the library package locally with `dotnet pack libmeowchan/libmeowchan.csproj -c Release -o artifacts/packages`. [Library guide](libmeowchan/README.md) · [Package consumer sample](samples/LibMeowChan.Consumer/README.md)

## Contributing

To report a problem, include your MeowChan version, operating system, package and the steps that reproduce it. Corrections to the preview translations are welcome. [Open an issue](https://github.com/grassmann-it/MeowChan/issues/new) · [Language pack guide](Desktop/Localization/Packs/README.md)

For code changes, run `dotnet test MeowChan.sln -c Release`. For desktop changes, the smoke harness also exercises the interface with local fixtures. [Desktop smoke instructions](tests/MeowChan.DesktopSmoke/README.md) · [Dependency updates](docs/platform-support.md#dependency-restores-and-updates)

You can also support development through the About window or [donate via PayPal](https://www.paypal.com/donate/?hosted_button_id=5BR4MK748PDSQ).

## Use and sources

When downloading, storing or sharing content, respect the source’s access rules and the permissions for that content.

## License

MeowChan uses the Artistic License 2.0. The bundled Inter and Noto Sans fonts use the SIL Open Font License 1.1. [License](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)

Cat photos of Mila (grey) and Simba (orange) by Alexander Huxel. [Webentwicklung Huxel](https://webentwicklung-huxel.de/) · [Flickr](https://flickr.com/people/204852984@N05/)
